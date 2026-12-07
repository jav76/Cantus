using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.Tests.Services;
using Cantus.Client.ViewModels;
using Cantus.Core.Models;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

[Collection(StaticClientStateCollection.NAME)]
public sealed class VisualizerGpuGovernorTests : IDisposable
{
    private const long START_MS = 10_000;
    private const double CHEAP_SUBMIT_MS = 1.2;
    private const double SLOW_SUBMIT_MS = 12.0;
    private const double HOPELESS_SUBMIT_MS = 40.0;
    private const double SMOOTH_60HZ_MS = 16.67;
    private const double STALLED_GPU_MS = 42.0;

    public VisualizerGpuGovernorTests()
    {
        ClientStartupOptions.ResetForTesting();
    }

    public void Dispose()
    {
        ClientStartupOptions.ResetForTesting();
    }

    [Theory]
    [InlineData(1920, 1080, 1.0, VisualizerTier.High, false, 1920, 1080)]
    [InlineData(1920, 1080, 2.0, VisualizerTier.High, false, 3840, 2160)]
    [InlineData(1920, 1080, 2.0, VisualizerTier.High, true, 1920, 1080)]
    [InlineData(1280, 720, 1.0, VisualizerTier.High, false, 1280, 720)]
    [InlineData(1920, 1080, 1.0, VisualizerTier.Medium, false, 1920, 1080)]
    [InlineData(1920, 1080, 1.0, VisualizerTier.Medium, true, 1280, 720)]
    [InlineData(1920, 1080, 1.0, VisualizerTier.Low, false, 1280, 720)]
    [InlineData(1920, 1080, 1.0, VisualizerTier.Low, true, 960, 540)]
    public void GetBufferSize_GpuHiDpi_RespectsNativeAndBudget(
        double width,
        double height,
        double dpiScale,
        VisualizerTier tier,
        bool isBrowser,
        int expectedWidth,
        int expectedHeight)
    {
        // Act
        (int w, int h) = VisualizerQuality.GetBufferSize(
            width,
            height,
            dpiScale,
            tier,
            isHardwareAccelerated: true,
            isBrowser: isBrowser);

        // Assert
        w.Should().Be(expectedWidth);
        h.Should().Be(expectedHeight);
        (w % 2).Should().Be(0);
        (h % 2).Should().Be(0);
    }

    [Fact]
    public void GetBufferSize_BrowserHighTier_ClampsDprTo2()
    {
        // Act
        (int w, int h) = VisualizerQuality.GetBufferSize(
            800,
            600,
            dpiScale: 3.0,
            VisualizerTier.High,
            isHardwareAccelerated: true,
            maxTextureSize: 4096,
            isBrowser: true);

        // Assert: 800x600 * 2.0 = 1600x1200 (1,920,000 <= 2,073,600)
        w.Should().Be(1600);
        h.Should().Be(1200);
    }

    [Fact]
    public void GetBufferSize_SmallMaxTextureSize_ClampsToEvenTextureLimit()
    {
        // Act
        (int w, int h) = VisualizerQuality.GetBufferSize(
            1920,
            1080,
            dpiScale: 1.0,
            VisualizerTier.High,
            isHardwareAccelerated: true,
            maxTextureSize: 1024);

        // Assert
        w.Should().Be(1024);
        h.Should().Be(576);
    }

    [Fact]
    public void GpuLadder_SustainedOverload_StepsDownThroughAllRungsThenFallbackThenTooSlow()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(
            isBrowser: false,
            isDisplay: false,
            isHardwareAccelerated: true,
            maxSampleCount: 4,
            VisualizerQualityPreference.Auto,
            VisualizerFrameRateCap.Auto);
        long nowMs = START_MS;

        // Assert initial High Full
        governor.Tier.Should().Be(VisualizerTier.High);
        governor.SampleCount.Should().Be(4);
        governor.BloomPasses.Should().Be(2);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
        governor.ShouldFallbackToSoftware.Should().BeFalse();
        governor.IsTooSlow.Should().BeFalse();

        // Step 1: High Full -> High Reduced (2x MSAA, 1 bloom)
        FeedSubmit(governor, SLOW_SUBMIT_MS, VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.High);
        governor.SampleCount.Should().Be(2);
        governor.BloomPasses.Should().Be(1);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);

        // Step 2: High Reduced -> Medium (1x MSAA, 1 bloom)
        FeedSubmit(governor, SLOW_SUBMIT_MS, VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.Medium);
        governor.SampleCount.Should().Be(1);
        governor.BloomPasses.Should().Be(1);

        // Step 3: Medium -> Low (60 fps, 0 bloom)
        FeedSubmit(governor, SLOW_SUBMIT_MS, VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.BloomPasses.Should().Be(0);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);

        // Step 4: Low 60fps -> Low 30fps (33 ms)
        FeedSubmit(governor, SLOW_SUBMIT_MS, VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);
        governor.ShouldFallbackToSoftware.Should().BeFalse();

        // Step 5: Low 30fps -> ShouldFallbackToSoftware
        FeedSubmit(
            governor,
            HOPELESS_SUBMIT_MS,
            VisualizerQualityGovernor.WINDOW_FRAMES + VisualizerQualityGovernor.GPU_FALLBACK_FRAMES - 1,
            ref nowMs);
        governor.ShouldFallbackToSoftware.Should().BeTrue();
        governor.IsTooSlow.Should().BeFalse();

        // Step 6: If host ignores software fallback and frames remain hopeless -> TooSlow
        FeedSubmit(
            governor,
            HOPELESS_SUBMIT_MS,
            VisualizerQualityGovernor.WINDOW_FRAMES + VisualizerQualityGovernor.TOO_SLOW_FRAMES - 1,
            ref nowMs);
        governor.IsTooSlow.Should().BeTrue();
    }

    [Fact]
    public void ReportFramePresented_CheapCpuSubmitWithAsyncGpuStall_StepsDownAndRequestsFallback()
    {
        // Arrange: simulates SwiftShader / Mesa llvmpipe where CPU submit is 1.2ms but presented frames take 42ms.
        VisualizerQualityGovernor governor = new();
        governor.Configure(
            isBrowser: true,
            isDisplay: false,
            isHardwareAccelerated: true,
            maxSampleCount: 4,
            VisualizerQualityPreference.Auto,
            VisualizerFrameRateCap.Auto);
        long nowMs = START_MS;

        // Act
        for (int i = 0; i < 400 && !governor.ShouldFallbackToSoftware; i++)
        {
            governor.ReportFramePresented(CHEAP_SUBMIT_MS, STALLED_GPU_MS, nowMs);
            nowMs += (long)STALLED_GPU_MS;
        }

        // Assert
        governor.ShouldFallbackToSoftware.Should().BeTrue();
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.MeanPresentedMs.Should().BeApproximately(STALLED_GPU_MS, 0.1);
        governor.P95PresentedMs.Should().BeApproximately(STALLED_GPU_MS, 0.1);
        governor.CurrentFps.Should().BeApproximately(1000.0 / STALLED_GPU_MS, 0.5);
    }

    [Fact]
    public void CompositionTarget60Hz_Alternating16And17MsTicks_DoesNotFalseTriggerDowngrade()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(
            isBrowser: false,
            isDisplay: false,
            isHardwareAccelerated: true,
            maxSampleCount: 4,
            VisualizerQualityPreference.Auto,
            VisualizerFrameRateCap.Vsync);
        long nowMs = START_MS;

        for (int i = 0; i <= VisualizerQualityGovernor.IDLE_BASELINE_TICKS; i++)
        {
            governor.ReportTick(nowMs, isPainting: false);
            nowMs += i % 2 == 0 ? 16 : 17;
        }

        // Act
        bool anyChange = false;
        for (int frame = 0; frame < 500; frame++)
        {
            long gap = frame % 3 == 0 ? 16 : 17;
            nowMs += gap;
            anyChange |= governor.ReportTick(nowMs, isPainting: true);
            anyChange |= governor.ReportFramePresented(CHEAP_SUBMIT_MS, SMOOTH_60HZ_MS, nowMs);
        }

        // Assert
        anyChange.Should().BeFalse();
        governor.Tier.Should().Be(VisualizerTier.High);
        governor.SampleCount.Should().Be(4);
        governor.BloomPasses.Should().Be(2);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.VSYNC_INTERVAL_MS);
        governor.UseNearestUpscale.Should().BeFalse();
        governor.CurrentFps.Should().BeApproximately(60.0, 0.2);
    }

    [Fact]
    public void GpuStepUp_SustainedHeadroomAtLow30_Restores60FpsBeforeRaisingTier()
    {
        // Arrange: step all the way down to Low 30fps.
        VisualizerQualityGovernor governor = new();
        governor.Configure(
            isBrowser: false,
            isDisplay: false,
            isHardwareAccelerated: true,
            maxSampleCount: 4,
            VisualizerQualityPreference.Auto,
            VisualizerFrameRateCap.Auto);
        long nowMs = START_MS;

        FeedSubmit(governor, SLOW_SUBMIT_MS, 4 * VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);

        int stepFrames = VisualizerQualityGovernor.WINDOW_FRAMES + VisualizerQualityGovernor.STEP_UP_FRAMES;

        // Act 1: first promotion restores 60fps at Low before raising resolution tier.
        FeedPresented(governor, CHEAP_SUBMIT_MS, SMOOTH_60HZ_MS, stepFrames + 400, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
        governor.Tier.Should().Be(VisualizerTier.Low);

        // Act 2: next promotions raise Low -> Medium -> High Reduced -> High Full.
        FeedPresented(governor, CHEAP_SUBMIT_MS, SMOOTH_60HZ_MS, 700, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.Medium);

        FeedPresented(governor, CHEAP_SUBMIT_MS, SMOOTH_60HZ_MS, 700, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.High);
        governor.SampleCount.Should().Be(2);

        FeedPresented(governor, CHEAP_SUBMIT_MS, SMOOTH_60HZ_MS, 700, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.High);
        governor.SampleCount.Should().Be(4);
        governor.BloomPasses.Should().Be(2);
    }

    [Theory]
    [InlineData(VisualizerFrameRateCap.Auto, VisualizerQualityGovernor.BASE_INTERVAL_MS)]
    [InlineData(VisualizerFrameRateCap.Fps30, VisualizerQualityGovernor.BROWSER_INTERVAL_MS)]
    [InlineData(VisualizerFrameRateCap.Fps60, VisualizerQualityGovernor.BASE_INTERVAL_MS)]
    [InlineData(VisualizerFrameRateCap.Vsync, VisualizerQualityGovernor.VSYNC_INTERVAL_MS)]
    public void Configure_FrameRateCap_SetsExpectedInitialInterval(VisualizerFrameRateCap cap, long expectedMs)
    {
        // Arrange
        VisualizerQualityGovernor governor = new();

        // Act
        governor.Configure(
            isBrowser: false,
            isDisplay: false,
            isHardwareAccelerated: true,
            maxSampleCount: 4,
            VisualizerQualityPreference.Auto,
            cap);

        // Assert
        governor.RenderIntervalMs.Should().Be(expectedMs);
    }

    [Fact]
    public async Task VisualizerViewModel_ReportCapabilitiesAndFramePresented_UpdatesQualityTelemetryAndHud()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(VuMeterSource.SystemAudio);
        InMemorySettingsStore store = new();
        ClientPreferences preferences = new(store);
        AudioLevelFeed feed = new(preferences, provider);
        VisualizerViewModel vm = new(feed, preferences) { IsEnabled = true };
        vm.SetStage(isEligible: true, "track-1");
        vm.SetViewport(1920, 1080, dpiScale: 2.0, isSettled: true);
        await feed.PendingStart!;
        Array.Fill(provider.Created[^1].Bands, 0.5f);

        // Act
        vm.ReportCapabilities(new VisualizerGpuCapabilities(
            VisualizerBackendKind.SkiaOpenGL,
            IsHardwareAccelerated: true,
            MaxTextureSize: 8192,
            MaxSampleCount: 4,
            SupportsFloat16: true,
            DeviceName: "Test GPU",
            FallbackReason: string.Empty));

        long serialBefore = vm.FrameSerial;
        for (int i = 0; i < 4; i++)
        {
            long tickMs = START_MS + (i * 16);
            feed.Advance(tickMs, isPlaying: true);
            vm.Update(tickMs);
        }

        long serialAfterFourTicks = vm.FrameSerial;
        feed.Advance(START_MS + 64, isPlaying: true);
        vm.Update(START_MS + 64);
        vm.ReportFramePresented(1.5, 16.67, START_MS + 300);

        // Assert
        serialAfterFourTicks.Should().BeGreaterThan(serialBefore);
        vm.FrameSerial.Should().BeGreaterThan(serialAfterFourTicks);
        vm.Quality.IsHardwareAccelerated.Should().BeTrue();
        vm.Quality.Width.Should().Be(3840);
        vm.Quality.Height.Should().Be(2160);
        vm.Quality.DpiScale.Should().Be(2.0);
        vm.Quality.SampleCount.Should().Be(4);
        vm.Quality.BloomPasses.Should().Be(2);
        vm.Quality.UsesLinearF16.Should().BeTrue();
        vm.Telemetry.Backend.Should().Be(VisualizerBackendKind.SkiaOpenGL);
        vm.Telemetry.IsHardwareAccelerated.Should().BeTrue();
        vm.GpuSummary.Should().Contain("Skia OpenGL").And.Contain("Test GPU");
        vm.FrameMetricsSummary.Should().Contain("fps").And.Contain("CPU");
        vm.RenderResolutionSummary.Should().Contain("3840x2160").And.Contain("4x MSAA").And.Contain("F16");
    }

    [Fact]
    public void VisualizerViewModel_StartupOverrides_WinOverPreferences()
    {
        // Arrange
        ClientStartupOptions.ApplyGpuModeOverride("software", null);
        ClientStartupOptions.ApplyVisualizerQualityOverride("low", null);
        ClientStartupOptions.ApplyVisualizerFpsOverride("30", null);

        InMemorySettingsStore store = new();
        ClientPreferences preferences = new(store)
        {
            VisualizerRenderMode = VisualizerRenderMode.Hardware,
            VisualizerQuality = VisualizerQualityPreference.High,
            VisualizerFrameRateCap = VisualizerFrameRateCap.Fps60,
        };
        AudioLevelFeed feed = new(preferences, new FakeAudioLevelSourceProvider(VuMeterSource.SystemAudio));

        // Act
        VisualizerViewModel vm = new(feed, preferences);
        vm.ReportCapabilities(new VisualizerGpuCapabilities(
            VisualizerBackendKind.SkiaOpenGL,
            IsHardwareAccelerated: true,
            MaxTextureSize: 4096,
            MaxSampleCount: 4,
            SupportsFloat16: true,
            DeviceName: "Test GPU",
            FallbackReason: string.Empty));

        // Assert
        vm.RenderMode.Should().Be(VisualizerRenderMode.Software);
        vm.QualityPreference.Should().Be(VisualizerQualityPreference.Low);
        vm.FrameRateCap.Should().Be(VisualizerFrameRateCap.Fps30);
        vm.Quality.IsHardwareAccelerated.Should().BeFalse();
        vm.Quality.Tier.Should().Be(VisualizerTier.Low);
    }

    [Fact]
    public async Task VisualizerViewModel_GpuOverload_RaisesSoftwareFallbackRequestedOnceOnAutoMode()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(VuMeterSource.SystemAudio);
        InMemorySettingsStore store = new();
        ClientPreferences preferences = new(store);
        AudioLevelFeed feed = new(preferences, provider);
        VisualizerViewModel vm = new(feed, preferences) { IsEnabled = true };
        vm.SetStage(isEligible: true, "track-1");
        await feed.PendingStart!;
        Array.Fill(provider.Created[^1].Bands, 0.7f);

        vm.ReportCapabilities(new VisualizerGpuCapabilities(
            VisualizerBackendKind.WebGL2,
            IsHardwareAccelerated: true,
            MaxTextureSize: 4096,
            MaxSampleCount: 4,
            SupportsFloat16: true,
            DeviceName: "SwiftShader",
            FallbackReason: string.Empty));

        int fallbackEvents = 0;
        vm.SoftwareFallbackRequested += (_, _) => fallbackEvents++;

        // Act
        long nowMs = START_MS;
        for (int i = 0; i < 300; i++)
        {
            feed.Advance(nowMs, isPlaying: true);
            vm.Update(nowMs);
            vm.ReportFramePresented(1.0, STALLED_GPU_MS, nowMs);
            nowMs += (long)STALLED_GPU_MS;
        }

        // Assert
        fallbackEvents.Should().Be(1);
    }

    [Fact]
    public void LyricsViewModel_OnRenderFrameAndNeedsHighRateTicks_TrackPlaybackState()
    {
        // Arrange
        SignalRPlaybackClient client = new();
        ThemeManager theme = new(new AlbumArtColorService(new System.Net.Http.HttpClient()));
        ResponsiveLayoutManager layout = new();
        ClientPreferences preferences = new(new InMemorySettingsStore());
        FakeTimeProvider clock = new();
        LyricsViewModel vm = new(client, theme, layout, preferences, timeProvider: clock);
        List<bool> highRateEvents = new();
        vm.NeedsHighRateTicksChanged += (_, needs) => highRateEvents.Add(needs);

        // Act 1: idle without track
        vm.OnRenderFrame(START_MS);
        vm.NeedsHighRateTicks.Should().BeFalse();

        // Act 2: start playback
        PlaybackStatePayload playing = new()
        {
            IsPlaying = true,
            ProgressMs = 10_000,
            TimestampUtc = clock.GetUtcNow(),
            CurrentTrack = new TrackInfoPayload { Id = "t1", Title = "Song", Artist = "Artist", DurationMs = 120_000 },
        };
        client.RaisePlaybackStateReceived(playing);
        vm.OnRenderFrame(START_MS + 16);

        // Assert playing
        vm.NeedsHighRateTicks.Should().BeTrue();
        highRateEvents.Should().Contain(true);

        // Act 3: pause playback
        PlaybackStatePayload paused = new()
        {
            IsPlaying = false,
            ProgressMs = 10_500,
            TimestampUtc = clock.GetUtcNow(),
            CurrentTrack = playing.CurrentTrack,
        };
        client.RaisePlaybackStateReceived(paused);
        vm.OnRenderFrame(START_MS + 32);

        // Assert paused
        vm.NeedsHighRateTicks.Should().BeFalse();
        highRateEvents[^1].Should().BeFalse();
    }

    [Fact]
    public void ReportFramePresented_VsyncWithStalledGpu_StepsDownWithoutBudgetInflation()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(
            isBrowser: false,
            isDisplay: false,
            isHardwareAccelerated: true,
            maxSampleCount: 4,
            VisualizerQualityPreference.Auto,
            VisualizerFrameRateCap.Vsync);
        long nowMs = START_MS;

        // Act: 50ms presented interval (~20 fps) with cheap 2ms CPU submit in Vsync mode.
        for (int i = 0; i < 400 && !governor.ShouldFallbackToSoftware; i++)
        {
            governor.ReportFramePresented(2.0, 50.0, nowMs);
            nowMs += 50;
        }

        // Assert
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.RenderIntervalMs.Should().BeGreaterThanOrEqualTo(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);
        governor.ShouldFallbackToSoftware.Should().BeTrue();
    }

    [Fact]
    public async Task VisualizerViewModel_ReportCapabilitiesWithIdenticalValue_DoesNotResetSteppedDownQuality()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(VuMeterSource.SystemAudio);
        InMemorySettingsStore store = new();
        ClientPreferences preferences = new(store);
        AudioLevelFeed feed = new(preferences, provider);
        VisualizerViewModel vm = new(feed, preferences) { IsEnabled = true };
        vm.SetStage(isEligible: true, "track-1");
        await feed.PendingStart!;
        Array.Fill(provider.Created[^1].Bands, 0.7f);

        VisualizerGpuCapabilities capabilities = new(
            VisualizerBackendKind.SkiaOpenGL,
            IsHardwareAccelerated: true,
            MaxTextureSize: 4096,
            MaxSampleCount: 4,
            SupportsFloat16: true,
            DeviceName: "Test GPU",
            FallbackReason: string.Empty);
        vm.ReportCapabilities(capabilities);

        long nowMs = START_MS;
        for (int i = 0; i < VisualizerQualityGovernor.WINDOW_FRAMES + 5; i++)
        {
            feed.Advance(nowMs, isPlaying: true);
            vm.Update(nowMs);
            vm.ReportFramePresented(SLOW_SUBMIT_MS, SMOOTH_60HZ_MS, nowMs);
            nowMs += 16;
        }

        int reducedSamples = vm.Quality.SampleCount;
        int reducedBloom = vm.Quality.BloomPasses;
        reducedSamples.Should().Be(2);
        reducedBloom.Should().Be(1);

        // Act: re-reporting identical capabilities must be idempotent.
        vm.ReportCapabilities(capabilities);

        // Assert
        vm.Quality.SampleCount.Should().Be(reducedSamples);
        vm.Quality.BloomPasses.Should().Be(reducedBloom);
        vm.Telemetry.SubmitMs.Should().BeGreaterThan(0);
    }

    [Fact]
    public void ReportFramePresented_IsolatedCompositorHiccups_DoesNotFalseTriggerDowngrade()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(
            isBrowser: false,
            isDisplay: false,
            isHardwareAccelerated: true,
            maxSampleCount: 4,
            VisualizerQualityPreference.Auto,
            VisualizerFrameRateCap.Auto);
        long nowMs = START_MS;

        // Act: 60Hz frames with periodic 120ms OS/compositor hiccups (Mean > 24ms, Median stays ~16.67ms).
        bool anyChange = false;
        for (int frame = 0; frame < 180; frame++)
        {
            double presentedMs = frame % 12 == 5 ? 120.0 : SMOOTH_60HZ_MS;
            anyChange |= governor.ReportFramePresented(CHEAP_SUBMIT_MS, presentedMs, nowMs);
            nowMs += (long)Math.Round(presentedMs);
        }

        // Assert
        anyChange.Should().BeFalse();
        governor.Tier.Should().Be(VisualizerTier.High);
        governor.SampleCount.Should().Be(4);
        governor.BloomPasses.Should().Be(2);
        governor.MedianPresentedMs.Should().BeApproximately(SMOOTH_60HZ_MS, 0.2);
    }

    [Fact]
    public async Task VisualizerViewModel_Jittery60HzTicks_EmitsEveryFrameWithoutSkippingOrDowngrading()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(VuMeterSource.SystemAudio);
        InMemorySettingsStore store = new();
        ClientPreferences preferences = new(store);
        AudioLevelFeed feed = new(preferences, provider);
        VisualizerViewModel vm = new(feed, preferences) { IsEnabled = true };
        vm.SetStage(isEligible: true, "track-jitter");
        vm.SetViewport(1920, 1080, dpiScale: 1.0, isSettled: true);
        await feed.PendingStart!;
        Array.Fill(provider.Created[^1].Bands, 0.6f);

        vm.ReportCapabilities(new VisualizerGpuCapabilities(
            VisualizerBackendKind.SkiaOpenGL,
            IsHardwareAccelerated: true,
            MaxTextureSize: 8192,
            MaxSampleCount: 4,
            SupportsFloat16: false,
            DeviceName: "Test OpenGL",
            FallbackReason: string.Empty));

        long[] jitterDeltas = [14, 18, 15, 17, 19, 16];
        long nowMs = START_MS;
        feed.Advance(nowMs, isPlaying: true);
        vm.Update(nowMs);

        int framesEmitted = 0;
        vm.FrameReady += (_, _) => framesEmitted++;

        // Act: 120 ticks averaging 16.5 ms (60Hz with +/- 2-3 ms timer jitter).
        for (int i = 0; i < 120; i++)
        {
            long delta = jitterDeltas[i % jitterDeltas.Length];
            nowMs += delta;
            feed.Advance(nowMs, isPlaying: true);
            vm.Update(nowMs);
            vm.ReportFramePresented(0.5, delta, nowMs);
        }

        // Assert: every 60Hz tick produced a frame without skipping or dropping quality.
        framesEmitted.Should().Be(120);
        vm.Quality.Tier.Should().Be(VisualizerTier.High);
        vm.Quality.SampleCount.Should().Be(4);
        vm.Quality.BloomPasses.Should().Be(2);
    }

    private static void FeedSubmit(VisualizerQualityGovernor governor, double submitMs, int frames, ref long nowMs)
    {
        for (int i = 0; i < frames; i++)
        {
            governor.ReportPaint(submitMs, nowMs);
            nowMs += Math.Max(1, governor.RenderIntervalMs);
        }
    }

    private static void FeedPresented(
        VisualizerQualityGovernor governor,
        double submitMs,
        double presentedMs,
        int frames,
        ref long nowMs)
    {
        for (int i = 0; i < frames; i++)
        {
            governor.ReportFramePresented(submitMs, presentedMs, nowMs);
            nowMs += (long)Math.Round(presentedMs);
        }
    }
}
