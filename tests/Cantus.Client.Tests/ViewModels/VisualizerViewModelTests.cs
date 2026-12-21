using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.Tests.Services;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

[Collection(StaticClientStateCollection.NAME)]
public sealed class VisualizerViewModelTests
{
    private const long START_MS = 10_000;
    private const long TICK_MS = 16;
    private const long ONE_SECOND_MS = 1_000;
    private const float LOUD = 0.6f;
    private const float QUIET = 0.2f;
    private const string TRACK_ID = "spotify:track:4uLU6hMCjMI75M1A2tKUQC";
    private const string STYLE_KEY = "cantus_visualizer_style";

    private static readonly IReadOnlyList<VuMeterSource> ALL_SOURCES =
    [
        VuMeterSource.None,
        VuMeterSource.SystemAudio,
        VuMeterSource.Microphone,
        VuMeterSource.SharedAudio,
        VuMeterSource.Remote,
    ];

    [Fact]
    public async Task Update_NoSource_NeverRaisesFrameReady_StateIsNoSource()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.None);

        // Act
        rig.Run(5 * ONE_SECOND_MS);

        // Assert
        rig.Frames.Should().BeEmpty();
        rig.Visualizer.State.Should().Be(VisualizerState.NoSource);
        rig.Visualizer.HintText.Should().Be("Visualizer: no audio source picked.");
        rig.Visualizer.CanPickSource.Should().BeTrue();
        rig.Visualizer.IsCanvasActive.Should().BeFalse();
    }

    [Fact]
    public async Task Update_SilentSource_NeverRaisesFrameReady_StateIsWaiting()
    {
        // Arrange: a source that runs and delivers frames, all of them silent.
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);

        // Act
        rig.Run(5 * ONE_SECOND_MS);

        // Assert
        rig.Frames.Should().BeEmpty();
        rig.Feed.FrameSerial.Should().BeGreaterThan(0);
        rig.Visualizer.State.Should().Be(VisualizerState.Waiting);
        rig.Visualizer.HintText.Should().Be("Visualizer: waiting for sound from system audio.");
        rig.Visualizer.CanPickSource.Should().BeTrue();
        rig.Visualizer.IsCanvasActive.Should().BeFalse();
    }

    [Theory]
    [InlineData(AudioLevelSourceStartResult.Denied, "System audio access was denied.")]
    [InlineData(AudioLevelSourceStartResult.Unavailable, "System audio is not available on this device.")]
    [InlineData(AudioLevelSourceStartResult.NeedsUserAction, "Pick system audio to share audio with the visualizer.")]
    public async Task Update_SourceThatDidNotStart_NeverRaisesFrameReady_StateIsNeedsAction(
        AudioLevelSourceStartResult result,
        string expectedHint)
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio, startResult: result);

        // Act
        rig.Run(5 * ONE_SECOND_MS);

        // Assert
        rig.Frames.Should().BeEmpty();
        rig.Visualizer.State.Should().Be(VisualizerState.NeedsAction);
        rig.Visualizer.HintText.Should().Be(expectedHint);
        rig.Visualizer.CanPickSource.Should().BeTrue();
    }

    [Fact]
    public async Task Update_SourceEnded_StateIsNeedsActionWithAStoppedHint()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SharedAudio);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);

        // Act: the listener stops the browser share.
        rig.Source.IsActive = false;
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Visualizer.State.Should().Be(VisualizerState.NeedsAction);
        rig.Visualizer.HintText.Should().Be("Tab or screen audio stopped. Pick it again to see the visualizer.");
    }

    [Fact]
    public async Task Update_RemoteSourceWithoutLevels_WaitsForAnotherDevice()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.Remote);

        // Act
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Frames.Should().BeEmpty();
        rig.Visualizer.State.Should().Be(VisualizerState.Waiting);
        rig.Visualizer.HintText.Should().Be("Visualizer: waiting for levels from another device.");
        rig.Visualizer.SourceName.Should().Be("Another device");
    }

    [Fact]
    public async Task Update_LiveAudio_RaisesFramesWithPrimitives_StateIsLive()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);

        // Act
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Frames.Should().NotBeEmpty();
        rig.Frames[^1].PrimitiveCount.Should().BeGreaterThan(0);
        rig.Frames.Should().OnlyContain(frame => !frame.IsResting);
        rig.Visualizer.DrawList.Items.Length.Should().BeGreaterThan(0);
        rig.Visualizer.State.Should().Be(VisualizerState.Live);
        rig.Visualizer.HintText.Should().BeEmpty();
        rig.Visualizer.IsCanvasActive.Should().BeTrue();
        rig.Visualizer.FrameTimeMs.Should().Be(rig.Frames[^1].TimeMs);
    }

    [Fact]
    public async Task Update_LocalSource_RendersOnEveryTick()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);
        int before = rig.Frames.Count;

        // Act
        rig.Run(ONE_SECOND_MS);

        // Assert
        (rig.Frames.Count - before).Should().Be((int)Math.Ceiling(ONE_SECOND_MS / (double)TICK_MS));
    }

    [Fact]
    public async Task Update_Paused_FadesThenRaisesOneRestingFrameThenStops()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        rig.Run(2 * ONE_SECOND_MS);
        int liveFrames = rig.Frames.Count;
        long pausedAtMs = rig.NowMs;

        // Act: the source keeps hearing sound, but playback is paused.
        rig.Run(5 * ONE_SECOND_MS, isPlaying: false);

        // Assert
        Frame[] afterPause = rig.Frames.Skip(liveFrames).ToArray();
        Frame[] fading = afterPause.Where(frame => frame.PrimitiveCount == 0 && !frame.IsResting).ToArray();
        afterPause.Count(frame => frame.IsResting).Should().Be(1);
        afterPause[^1].IsResting.Should().BeTrue("nothing is raised after the picture is cleared");
        (afterPause[^1].TimeMs - pausedAtMs).Should().BeLessThanOrEqualTo(2_500);
        afterPause[0].PrimitiveCount.Should().BeGreaterThan(0, "the shapes shrink away, they do not vanish");
        fading.Should().NotBeEmpty();
        fading.Should().OnlyContain(frame =>
            frame.Feedback.ScaleX == 1f
            && frame.Feedback.ScaleY == 1f
            && frame.Feedback.Rotation == 0f
            && frame.Feedback.TranslateX == 0f
            && frame.Feedback.TranslateY == 0f);
        afterPause.Select(frame => frame.PrimitiveCount).Should().BeInDescendingOrder("a paused picture never grows");
        rig.Visualizer.State.Should().Be(VisualizerState.Paused);
        rig.Visualizer.IsResting.Should().BeTrue();
    }

    [Fact]
    public async Task Update_ResumedAfterResting_DrawsAgain()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);
        rig.Run(4 * ONE_SECOND_MS, isPlaying: false);
        int before = rig.Frames.Count;

        // Act
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Frames.Count.Should().BeGreaterThan(before);
        rig.Frames[^1].IsResting.Should().BeFalse();
        rig.Frames[^1].PrimitiveCount.Should().BeGreaterThan(0);
        rig.Visualizer.State.Should().Be(VisualizerState.Live);
    }

    [Fact]
    public async Task Update_PointerOverSeekBar_StillLive()
    {
        // Arrange: the seek bar meter and the visualizer share one feed.
        MeterRig rig = await MeterRig.CreateAsync();
        rig.Run(ONE_SECOND_MS);
        int before = rig.Frames.Count;

        // Act
        rig.Meter.SetPointerOver(true);
        rig.Run(2 * ONE_SECOND_MS);

        // Assert
        rig.Meter.Levels.ToArray().Should().OnlyContain(level => level < 0.01f, "the pointer makes the seek bar plain");
        rig.Visualizer.State.Should().Be(VisualizerState.Live);
        rig.Frames.Count.Should().BeGreaterThan(before + 100);
        rig.Frames[^1].PrimitiveCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Update_SeekBarEffectOff_StillLive()
    {
        // Arrange
        MeterRig rig = await MeterRig.CreateAsync();
        rig.Run(ONE_SECOND_MS);
        int before = rig.Frames.Count;

        // Act
        rig.Meter.IsEnabled = false;
        rig.Run(2 * ONE_SECOND_MS);

        // Assert
        rig.Meter.Feed.Demand.Should().Be(AudioLevelDemand.Visualizer);
        rig.Provider.Created.Should().ContainSingle("the source keeps running for the visualizer");
        rig.Visualizer.State.Should().Be(VisualizerState.Live);
        rig.Frames.Count.Should().BeGreaterThan(before + 100);
        rig.Frames[^1].PrimitiveCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Update_OnsetBetweenRenderFrames_IsCarriedIntoTheNextFrame()
    {
        // Arrange: a relayed source renders every 33 ms on a 16 ms clock, so some ticks draw nothing.
        Rig rig = await Rig.CreateAsync(VuMeterSource.Remote, style: VisualizerStyle.Vortex);
        rig.Play(QUIET);
        rig.Run(3 * ONE_SECOND_MS);
        while (rig.Frames[^1].TimeMs != rig.NowMs - TICK_MS)
        {
            rig.Run(TICK_MS);
        }

        int before = rig.Frames.Count;

        // Act: the bass jumps on a tick that raises no frame.
        Array.Fill(rig.Source.Bands, 0.9f, 0, AudioFeatureExtractor.KICK_LAST + 1);
        rig.Run(TICK_MS);
        int afterKickTick = rig.Frames.Count;
        rig.Run(ONE_SECOND_MS);

        // Assert
        afterKickTick.Should().Be(before, "the kick fell between two frames");
        rig.Frames[before].HasKickRing.Should().BeTrue("the next frame still shows it");
        rig.Frames.Skip(before).Count(frame => frame.HasKickRing).Should().Be(1);
    }

    [Fact]
    public async Task Update_RemoteSource_RendersAtMost30Fps()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.Remote);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);
        int before = rig.Frames.Count;

        // Act
        rig.Run(ONE_SECOND_MS);

        // Assert: 30 or 31 frames fall in any one second at 33 ms; the clock ticks 63 times.
        (rig.Frames.Count - before).Should().BeInRange(29, 31);
    }

    [Fact]
    public async Task Update_QuietGapUnderLinger_KeepsCanvasActive()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);

        // Act: the feed stays live for 1.5 s of silence, and the canvas lingers 2 s after that.
        rig.Play(0f);
        rig.Run(AudioLevelFeed.SILENCE_FALLBACK_MS + VisualizerViewModel.LINGER_MS - 200);

        // Assert
        rig.Visualizer.State.Should().Be(VisualizerState.Waiting);
        rig.Visualizer.IsCanvasActive.Should().BeTrue();
    }

    [Fact]
    public async Task Update_QuietGapOverLinger_ReleasesCanvas()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);

        // Act
        rig.Play(0f);
        rig.Run(AudioLevelFeed.SILENCE_FALLBACK_MS + VisualizerViewModel.LINGER_MS + 200);

        // Assert
        rig.Visualizer.State.Should().Be(VisualizerState.Waiting);
        rig.Visualizer.IsCanvasActive.Should().BeFalse();
    }

    [Fact]
    public async Task Update_PausedOverLinger_ReleasesCanvas()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);

        // Act / Assert
        rig.Run(VisualizerViewModel.LINGER_MS - 200, isPlaying: false);
        rig.Visualizer.IsCanvasActive.Should().BeTrue();
        rig.Run(400, isPlaying: false);
        rig.Visualizer.IsCanvasActive.Should().BeFalse();
        rig.Visualizer.State.Should().Be(VisualizerState.Paused);
    }

    [Fact]
    public async Task SetStage_NotEligible_ReleasesFeedDemand()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        FakeAudioLevelSource source = rig.Source;

        // Act: a track with lyrics takes the stage.
        rig.Visualizer.SetStage(isEligible: false, "another-track");

        // Assert
        rig.Feed.Demand.Should().Be(AudioLevelDemand.None);
        source.IsDisposed.Should().BeTrue();
        rig.Visualizer.State.Should().Be(VisualizerState.Off);
        rig.Visualizer.HintText.Should().BeEmpty();
    }

    [Fact]
    public async Task SetStage_NotEligibleWithRunningSharedAudio_KeepsDemand()
    {
        // Arrange: a browser share can only be started from a click, so it is kept.
        Rig rig = await Rig.CreateAsync(VuMeterSource.SharedAudio);
        FakeAudioLevelSource source = rig.Source;

        // Act
        rig.Visualizer.SetStage(isEligible: false, "another-track");

        // Assert
        rig.Feed.Demand.Should().Be(AudioLevelDemand.Visualizer);
        source.IsDisposed.Should().BeFalse();
        rig.Visualizer.State.Should().Be(VisualizerState.Off);
    }

    [Fact]
    public async Task IsEnabled_TurnedOffWithRunningSharedAudio_ReleasesDemand()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SharedAudio);
        FakeAudioLevelSource source = rig.Source;

        // Act
        rig.Visualizer.IsEnabled = false;

        // Assert
        rig.Feed.Demand.Should().Be(AudioLevelDemand.None);
        source.IsDisposed.Should().BeTrue();
        rig.Visualizer.State.Should().Be(VisualizerState.Off);
    }

    [Fact]
    public async Task SetStage_NotEligibleWhileLive_ClearsThePictureOnceAndForgetsTheSound()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SharedAudio);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);
        int before = rig.Frames.Count;

        // Act: lyrics take the stage for a while, then a track without lyrics returns in silence.
        rig.Visualizer.SetStage(isEligible: false, "another-track");
        rig.Run(ONE_SECOND_MS);
        int afterLeaving = rig.Frames.Count;
        rig.Play(0f);
        rig.Run(2 * ONE_SECOND_MS);
        rig.Visualizer.SetStage(isEligible: true, TRACK_ID);
        rig.Run(5 * ONE_SECOND_MS);

        // Assert: one clearing frame on leaving, and no replay of the old sound on coming back.
        (afterLeaving - before).Should().Be(1);
        rig.Frames[^1].IsResting.Should().BeTrue();
        rig.Frames.Count.Should().Be(afterLeaving);
    }

    [Fact]
    public async Task SetHost_Unsupported_StateIsUnsupportedAndNoDemand()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        List<string?> changed = [];
        rig.Visualizer.PropertyChanged += (s, e) => changed.Add(e.PropertyName);

        // Act
        rig.Visualizer.SetHost(isRenderingSupported: false, isBrowser: false);
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Visualizer.IsRenderingSupported.Should().BeFalse();
        rig.Visualizer.State.Should().Be(VisualizerState.Unsupported);
        rig.Feed.Demand.Should().Be(AudioLevelDemand.None);
        rig.Frames.Should().BeEmpty();
        changed.Should().Contain(nameof(VisualizerViewModel.IsRenderingSupported));
        changed.Should().Contain(nameof(VisualizerViewModel.State));
    }

    [Fact]
    public async Task SetHost_Browser_StartsAtMediumWithoutBloom()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        VisualizerQuality desktop = rig.Visualizer.Quality;

        // Act
        rig.Visualizer.SetHost(isRenderingSupported: true, isBrowser: true);

        // Assert
        desktop.Tier.Should().Be(VisualizerTier.High);
        desktop.HasBloom.Should().BeTrue();
        desktop.IsDetailed.Should().BeTrue();
        rig.Visualizer.Quality.Tier.Should().Be(VisualizerTier.Medium);
        rig.Visualizer.Quality.HasBloom.Should().BeFalse();
        rig.Visualizer.Quality.IsDetailed.Should().BeFalse();
    }

    [Fact]
    public async Task ApplyDeviceRole_Display_StartsOneTierLower()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);

        // Act
        rig.Visualizer.ApplyDeviceRole(isDisplay: true);

        // Assert
        rig.Visualizer.Quality.Tier.Should().Be(VisualizerTier.Medium);
        rig.Visualizer.Quality.HasBloom.Should().BeFalse();
    }

    [Fact]
    public async Task SetViewport_PortraitStage_GivesAPortraitBuffer()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);

        // Act
        rig.Visualizer.SetViewport(628, 820);

        // Assert
        rig.Visualizer.Quality.Height.Should().BeGreaterThan(rig.Visualizer.Quality.Width);
    }

    [Fact]
    public async Task SetViewport_WhileAPictureIsUp_WaitsForTheSizeToSettle()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Visualizer.SetViewport(1280, 720);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);
        VisualizerQuality landscape = rig.Visualizer.Quality;

        // Act / Assert: a window edge being dragged. Every rebuild would wipe the trail.
        rig.Visualizer.SetViewport(900, 820);
        rig.Run(100);
        rig.Visualizer.SetViewport(628, 820);
        rig.Visualizer.Quality.Should().Be(landscape);
        rig.Run(100);
        rig.Visualizer.Quality.Should().Be(landscape, "the last size has not lasted yet");

        rig.Run(VisualizerViewModel.VIEWPORT_SETTLE_MS);
        rig.Visualizer.Quality.Height.Should().BeGreaterThan(rig.Visualizer.Quality.Width);
    }

    [Fact]
    public async Task SetViewport_SettledWhileAPictureIsUp_CountsAtOnce()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Visualizer.SetViewport(1280, 720);
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);

        // Act: a layout that has painted nothing yet takes over.
        rig.Visualizer.SetViewport(628, 820, isSettled: true);

        // Assert
        rig.Visualizer.Quality.Height.Should().BeGreaterThan(rig.Visualizer.Quality.Width);
    }

    [Fact]
    public async Task ReportPaint_RemoteSourceOnADisplay_BudgetsAgainstTheDrawnInterval()
    {
        // Arrange: relayed levels are drawn every 33 ms, of which 10 ms is within the budget.
        Rig rig = await Rig.CreateAsync(VuMeterSource.Remote);
        rig.Visualizer.ApplyDeviceRole(isDisplay: true);
        rig.Play(LOUD);
        rig.Visualizer.FrameReady += (s, e) => rig.Visualizer.ReportPaint(10);

        // Act
        rig.Run(5 * ONE_SECOND_MS);

        // Assert
        rig.Visualizer.State.Should().Be(VisualizerState.Live);
        rig.Visualizer.Quality.Tier.Should().Be(VisualizerTier.Medium);
    }

    [Fact]
    public async Task ReportPaint_HopelesslySlow_EndsInTooSlowWithOneClearingFrame()
    {
        // Arrange: every frame is reported as far too dear, whatever the quality.
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        rig.Visualizer.FrameReady += (s, e) => rig.Visualizer.ReportPaint(40);

        // Act
        rig.Run(30 * ONE_SECOND_MS);
        int atTheEnd = rig.Frames.Count;
        rig.Run(2 * ONE_SECOND_MS);

        // Assert
        rig.Visualizer.State.Should().Be(VisualizerState.TooSlow);
        rig.Visualizer.HintText.Should().Be("Visualizer paused: this device is too slow.");
        rig.Visualizer.Quality.Tier.Should().Be(VisualizerTier.Low);
        rig.Frames[^1].IsResting.Should().BeTrue();
        rig.Frames.Count(frame => frame.IsResting).Should().Be(1);
        rig.Frames.Count.Should().Be(atTheEnd, "a device that is too slow is left alone");
    }

    [Fact]
    public async Task ApplyDeviceRole_AfterTooSlow_DoesNotReplayWhatWasHeardMeanwhile()
    {
        // Arrange: too slow, then bass hits it hears but never draws, then a steady tone.
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio, style: VisualizerStyle.Vortex);
        rig.Play(LOUD);
        bool isSlow = true;
        rig.Visualizer.FrameReady += (s, e) => rig.Visualizer.ReportPaint(isSlow ? 40 : 1);
        rig.Run(30 * ONE_SECOND_MS);
        rig.Visualizer.State.Should().Be(VisualizerState.TooSlow);
        isSlow = false;
        for (int hit = 0; hit < 6; hit++)
        {
            rig.Play(QUIET);
            rig.Run(400);
            Array.Fill(rig.Source.Bands, 0.95f, 0, AudioFeatureExtractor.KICK_LAST + 1);
            rig.Run(100);
        }

        rig.Play(QUIET);
        rig.Run(3 * ONE_SECOND_MS);
        int before = rig.Frames.Count;

        // Act
        rig.Visualizer.ApplyDeviceRole(isDisplay: true);
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Frames.Count.Should().BeGreaterThan(before);
        rig.Frames.Skip(before).Should().NotContain(frame => frame.HasKickRing);
    }

    [Fact]
    public async Task IsEnabled_OffAndOnAfterTooSlow_TriesAgain()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        bool isSlow = true;
        rig.Visualizer.FrameReady += (s, e) => rig.Visualizer.ReportPaint(isSlow ? 40 : 1);
        rig.Run(30 * ONE_SECOND_MS);
        rig.Visualizer.State.Should().Be(VisualizerState.TooSlow);
        isSlow = false;

        // Act
        rig.Visualizer.IsEnabled = false;
        rig.Visualizer.IsEnabled = true;
        await rig.Feed.PendingStart!;
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Visualizer.State.Should().Be(VisualizerState.Live);
        rig.Visualizer.Quality.Tier.Should().Be(VisualizerTier.High);
        rig.Frames[^1].PrimitiveCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Retry_AfterTooSlowWhileStillEnabled_TriesAgain()
    {
        // Arrange: the visualizer stays enabled when only one kind of track is switched off and on.
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        rig.Play(LOUD);
        bool isSlow = true;
        rig.Visualizer.FrameReady += (s, e) => rig.Visualizer.ReportPaint(isSlow ? 40 : 1);
        rig.Run(30 * ONE_SECOND_MS);
        rig.Visualizer.State.Should().Be(VisualizerState.TooSlow);
        isSlow = false;

        // Act
        rig.Visualizer.Retry();
        rig.Play(LOUD);
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Visualizer.State.Should().Be(VisualizerState.Live);
        rig.Visualizer.Quality.Tier.Should().Be(VisualizerTier.High);
    }

    [Fact]
    public async Task CycleStyle_WrapsAndPersistsByName()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        List<string> stored = [];
        List<VisualizerStyle> styles = [];

        // Act
        for (int press = 0; press < 4; press++)
        {
            rig.Visualizer.CycleStyle();
            styles.Add(rig.Visualizer.Style);
            stored.Add((string)rig.Store.Values[STYLE_KEY]);
        }

        // Assert
        styles.Should().Equal(
            VisualizerStyle.Vortex,
            VisualizerStyle.Prism,
            VisualizerStyle.Skyline,
            VisualizerStyle.Auto);
        stored.Should().Equal("Vortex", "Prism", "Skyline", "Auto");
    }

    [Theory]
    [InlineData(VisualizerStyle.Vortex, VisualizerScene.Vortex)]
    [InlineData(VisualizerStyle.Prism, VisualizerScene.Prism)]
    [InlineData(VisualizerStyle.Skyline, VisualizerScene.Skyline)]
    public async Task Style_Fixed_DrawsThatScene(VisualizerStyle style, VisualizerScene expected)
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);
        List<string?> changed = [];
        rig.Visualizer.PropertyChanged += (s, e) => changed.Add(e.PropertyName);

        // Act
        rig.Visualizer.Style = style;

        // Assert
        rig.Visualizer.ActiveScene.Should().Be(expected);
        changed.Should().Contain(nameof(VisualizerViewModel.Style));
    }

    [Fact]
    public async Task Constructor_StoredStyle_IsRead()
    {
        // Act
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio, style: VisualizerStyle.Skyline);

        // Assert
        rig.Visualizer.Style.Should().Be(VisualizerStyle.Skyline);
        rig.Visualizer.ActiveScene.Should().Be(VisualizerScene.Skyline);
    }

    [Fact]
    public async Task SetStage_AutoStyle_StartsOnTheSceneOfTheTrack()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);

        // Act / Assert
        rig.Visualizer.SetStage(isEligible: true, "hello");
        rig.Visualizer.ActiveScene.Should().Be(VisualizerScene.Vortex);
        rig.Visualizer.SetStage(isEligible: true, "abc");
        rig.Visualizer.ActiveScene.Should().Be(VisualizerScene.Skyline);
        rig.Visualizer.SetStage(isEligible: true, "foobar");
        rig.Visualizer.ActiveScene.Should().Be(VisualizerScene.Prism);
    }

    [Fact]
    public async Task Feed_SourceChanged_UpdatesTheSourceName()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio);

        // Act
        rig.Feed.SelectSource(VuMeterSource.Microphone);
        await rig.Feed.PendingStart!;

        // Assert
        rig.Visualizer.SourceName.Should().Be("Microphone");
    }

    [Fact]
    public async Task IsEnabled_Off_StateIsOffAndNothingIsAnalysed()
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio, isEnabled: false);

        // Act
        rig.Run(ONE_SECOND_MS);

        // Assert
        rig.Visualizer.State.Should().Be(VisualizerState.Off);
        rig.Feed.Demand.Should().Be(AudioLevelDemand.None);
        rig.Provider.Created.Should().BeEmpty();
        rig.Frames.Should().BeEmpty();
    }

    [Fact]
    public async Task Update_IdenticalInputAndTimes_ProducesIdenticalDrawLists()
    {
        // Arrange
        Rig first = await Rig.CreateAsync(VuMeterSource.SystemAudio, style: VisualizerStyle.Vortex);
        Rig second = await Rig.CreateAsync(VuMeterSource.SystemAudio, style: VisualizerStyle.Vortex);

        // Act: the same moving spectrum with a bass hit every half second, then a pause.
        foreach (Rig rig in new[] { first, second })
        {
            for (int tick = 0; tick < 250; tick++)
            {
                for (int band = 0; band < AudioLevelFeed.BAND_COUNT; band++)
                {
                    bool isHit = tick % 31 < 4 && band <= AudioFeatureExtractor.KICK_LAST;
                    rig.Source.Bands[band] = isHit ? 0.95f : 0.25f + (0.2f * (((tick * 7) + (band * 3)) % 11) / 11f);
                }

                rig.Run(TICK_MS);
            }

            rig.Run(3 * ONE_SECOND_MS, isPlaying: false);
        }

        // Assert
        second.Frames.Should().HaveCount(first.Frames.Count);
        for (int i = 0; i < first.Frames.Count; i++)
        {
            second.Frames[i].TimeMs.Should().Be(first.Frames[i].TimeMs);
            second.Frames[i].IsResting.Should().Be(first.Frames[i].IsResting);
            second.Frames[i].Feedback.Should().Be(first.Frames[i].Feedback);
            second.Frames[i].Items.Should().Equal(first.Frames[i].Items);
            second.Frames[i].Xs.Should().Equal(first.Frames[i].Xs);
            second.Frames[i].Ys.Should().Equal(first.Frames[i].Ys);
        }

        first.Frames.Should().Contain(frame => frame.HasKickRing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IsReduceFlashesEnabled_KickTrain_AtMostThreeKickRingsInAnySecond(bool isReduced)
    {
        // Arrange
        Rig rig = await Rig.CreateAsync(VuMeterSource.SystemAudio, style: VisualizerStyle.Vortex);
        rig.Visualizer.IsReduceFlashesEnabled = isReduced;
        rig.Play(QUIET);
        rig.Run(3 * ONE_SECOND_MS);
        int before = rig.Frames.Count;

        // Act: a bass hit about eight times a second for four seconds.
        for (int tick = 0; tick < 4 * ONE_SECOND_MS / TICK_MS; tick++)
        {
            float level = tick % 8 < 2 ? 0.95f : QUIET;
            Array.Fill(rig.Source.Bands, level, 0, AudioFeatureExtractor.KICK_LAST + 1);
            rig.Run(TICK_MS);
        }

        // Assert
        List<double> ringTimes = rig.Frames.Skip(before)
            .Where(frame => frame.HasKickRing)
            .Select(frame => frame.TimeMs / 1000.0)
            .ToList();
        int maxInAnySecond = FlashLimiterTests.MaxInAnySecond(ringTimes);
        if (isReduced)
        {
            maxInAnySecond.Should().BeInRange(1, FlashLimiter.MAX_FLASHES_PER_SECOND);
        }
        else
        {
            maxInAnySecond.Should().BeGreaterThan(FlashLimiter.MAX_FLASHES_PER_SECOND, "the train is faster than the limit");
        }
    }

    private sealed record Frame(
        long TimeMs,
        bool IsResting,
        FeedbackTransform Feedback,
        VisualizerPrimitive[] Items,
        float[] Xs,
        float[] Ys)
    {
        public int PrimitiveCount => Items.Length;

        public bool HasKickRing
            => Items.Any(p => p.Shape == VisualizerShape.Ring && p.Layer == VisualizerLayer.Trail);

        public static Frame Of(VisualizerViewModel visualizer) => new(
            visualizer.FrameTimeMs,
            visualizer.IsResting,
            visualizer.DrawList.Feedback,
            visualizer.DrawList.Items.ToArray(),
            visualizer.DrawList.Xs.ToArray(),
            visualizer.DrawList.Ys.ToArray());
    }

    /// <summary>A feed with a fake source and the visualizer on it, driven on a 16 ms clock.</summary>
    private sealed class Rig
    {
        private Rig(
            InMemorySettingsStore store,
            FakeAudioLevelSourceProvider provider,
            AudioLevelFeed feed,
            VisualizerViewModel visualizer)
        {
            Store = store;
            Provider = provider;
            Feed = feed;
            Visualizer = visualizer;
            visualizer.FrameReady += (s, e) => Frames.Add(Frame.Of(visualizer));
        }

        public InMemorySettingsStore Store { get; }

        public FakeAudioLevelSourceProvider Provider { get; }

        public AudioLevelFeed Feed { get; }

        public VisualizerViewModel Visualizer { get; }

        public List<Frame> Frames { get; } = [];

        public long NowMs { get; private set; } = START_MS;

        public FakeAudioLevelSource Source => Provider.Created[^1];

        public static async Task<Rig> CreateAsync(
            VuMeterSource source,
            VisualizerStyle? style = null,
            bool isEnabled = true,
            AudioLevelSourceStartResult startResult = AudioLevelSourceStartResult.Started)
        {
            InMemorySettingsStore store = new();
            ClientPreferences preferences = new(store);
            if (style is VisualizerStyle stored)
            {
                preferences.VisualizerStyle = stored;
            }

            FakeAudioLevelSourceProvider provider = new(source)
            {
                AvailableSources = ALL_SOURCES,
                StartResult = startResult,
            };
            AudioLevelFeed feed = new(preferences, provider);
            VisualizerViewModel visualizer = new(feed, preferences)
            {
                IsEnabled = isEnabled,
            };
            visualizer.SetStage(isEligible: true, TRACK_ID);
            if (feed.PendingStart is Task start)
            {
                await start;
            }

            return new Rig(store, provider, feed, visualizer);
        }

        /// <summary>Sets every band of the running source.</summary>
        public void Play(float level) => Array.Fill(Source.Bands, level);

        public void Run(long durationMs, bool isPlaying = true)
        {
            for (long elapsed = 0; elapsed < durationMs; elapsed += TICK_MS)
            {
                Feed.Advance(NowMs, isPlaying);
                Visualizer.Update(NowMs);
                NowMs += TICK_MS;
            }
        }
    }

    /// <summary>The seek bar meter and the visualizer on the meter's feed, as the app wires them.</summary>
    private sealed class MeterRig
    {
        private long _nowMs = START_MS;

        private MeterRig(FakeAudioLevelSourceProvider provider, VuMeterViewModel meter, VisualizerViewModel visualizer)
        {
            Provider = provider;
            Meter = meter;
            Visualizer = visualizer;
            visualizer.FrameReady += (s, e) => Frames.Add(Frame.Of(visualizer));
        }

        public FakeAudioLevelSourceProvider Provider { get; }

        public VuMeterViewModel Meter { get; }

        public VisualizerViewModel Visualizer { get; }

        public List<Frame> Frames { get; } = [];

        public static async Task<MeterRig> CreateAsync()
        {
            ClientPreferences preferences = new(new InMemorySettingsStore());
            FakeAudioLevelSourceProvider provider = new(VuMeterSource.SystemAudio);
            VuMeterViewModel meter = new(preferences, provider);
            VisualizerViewModel visualizer = new(meter.Feed, preferences)
            {
                IsEnabled = true,
            };
            visualizer.SetStage(isEligible: true, TRACK_ID);
            await meter.ActivateAsync();
            Array.Fill(provider.Created[^1].Bands, LOUD);
            return new MeterRig(provider, meter, visualizer);
        }

        public void Run(long durationMs)
        {
            for (long elapsed = 0; elapsed < durationMs; elapsed += TICK_MS)
            {
                Meter.Update(_nowMs, isPlaying: true);
                Visualizer.Update(_nowMs);
                _nowMs += TICK_MS;
            }
        }
    }
}
