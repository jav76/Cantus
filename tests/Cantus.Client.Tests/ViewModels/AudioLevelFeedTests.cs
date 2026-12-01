using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.Tests.Services;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class AudioLevelFeedTests
{
    private const long START_MS = 1_000;
    private const long TICK_MS = 1;
    private const long ONE_SECOND_MS = 1_000;
    private const float LOUD = 0.7f;

    [Fact]
    public void Constructor_InitialDemand_RecordsItWithoutStarting()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);

        // Act
        AudioLevelFeed feed = new(Preferences(), provider, initialDemand: AudioLevelDemand.SeekBar);

        // Assert
        feed.Demand.Should().Be(AudioLevelDemand.SeekBar);
        feed.PendingStart.Should().BeNull();
        provider.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task ActivateAsync_NoDemand_StartsNothing()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = new(Preferences(), provider);

        // Act
        await feed.ActivateAsync();

        // Assert
        provider.Created.Should().BeEmpty();
        feed.IsSourceRunning.Should().BeFalse();
    }

    [Fact]
    public async Task SetDemand_FirstConsumer_StartsTheSource()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = new(Preferences(), provider);

        // Act
        feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: true);
        await feed.PendingStart!;

        // Assert
        provider.Created.Should().ContainSingle();
        provider.Created[0].StartedByUser.Should().BeFalse();
        feed.IsSourceRunning.Should().BeTrue();
        feed.StartResult.Should().Be(AudioLevelSourceStartResult.Started);
        feed.Demand.Should().Be(AudioLevelDemand.Visualizer);
    }

    [Fact]
    public async Task SetDemand_FirstConsumerFromAClick_StartsUserInitiated()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SharedAudio);
        AudioLevelFeed feed = new(Preferences(), provider);

        // Act
        feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: true, isUserInitiated: true);
        await feed.PendingStart!;

        // Assert
        provider.Created[0].StartedByUser.Should().BeTrue();
        feed.IsSourceGestureGated.Should().BeTrue();
    }

    [Fact]
    public async Task SetDemand_LastConsumerReleased_DisposesTheSource()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.SeekBar | AudioLevelDemand.Visualizer);
        feed.Advance(START_MS, isPlaying: true);
        bool wasLive = feed.IsLive;

        // Act
        feed.SetDemand(AudioLevelDemand.SeekBar, isWanted: false);
        bool isDisposedWhileOneRemains = provider.Created[0].IsDisposed;
        feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: false);

        // Assert
        wasLive.Should().BeTrue();
        isDisposedWhileOneRemains.Should().BeFalse();
        provider.Created[0].IsDisposed.Should().BeTrue();
        feed.IsLive.Should().BeFalse();
        feed.IsSourceRunning.Should().BeFalse();
        feed.Demand.Should().Be(AudioLevelDemand.None);
    }

    [Fact]
    public async Task SetDemand_SecondConsumer_DoesNotRestartTheSource()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.SeekBar);

        // Act
        feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: true);
        feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: true);

        // Assert
        provider.Created.Should().ContainSingle();
        provider.Created[0].IsDisposed.Should().BeFalse();
        feed.Demand.Should().Be(AudioLevelDemand.SeekBar | AudioLevelDemand.Visualizer);
    }

    [Fact]
    public async Task SetDemand_Changes_RaiseDemandOncePerChange()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.SeekBar);
        List<string?> changed = [];
        feed.PropertyChanged += (s, e) => changed.Add(e.PropertyName);

        // Act
        feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: true);
        feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: true);
        feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: false);

        // Assert
        changed.Should().Equal(nameof(AudioLevelFeed.Demand), nameof(AudioLevelFeed.Demand));
    }

    [Fact]
    public async Task Advance_NoDemand_ReadsNothing()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = new(Preferences(), provider);
        await feed.ActivateAsync();

        // Act
        bool processed = feed.Advance(START_MS, isPlaying: true);

        // Assert
        processed.Should().BeFalse();
        feed.FrameSerial.Should().Be(0);
        feed.IsLive.Should().BeFalse();
    }

    [Fact]
    public async Task Advance_SeekBarDemand_GatesAt33Ms()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.SeekBar);

        // Act
        int processed = CountProcessedFrames(feed, ONE_SECOND_MS);

        // Assert
        processed.Should().Be(31, "frames land at 0, 33, 66 ... 990 ms");
        feed.FrameSerial.Should().Be(processed);
    }

    [Fact]
    public async Task Advance_VisualizerDemand_GatesAt15Ms()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.SeekBar | AudioLevelDemand.Visualizer);

        // Act
        int processed = CountProcessedFrames(feed, ONE_SECOND_MS);

        // Assert
        processed.Should().Be(67, "frames land at 0, 15, 30 ... 990 ms");
        feed.FrameSerial.Should().Be(processed);
    }

    [Fact]
    public async Task Advance_NoNewAudio_KeepsFrameSerial()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.Visualizer);
        feed.Advance(START_MS, isPlaying: true);
        provider.Created[0].HasData = false;
        provider.Created[0].Bands.AsSpan().Fill(0.1f);

        // Act
        bool processed = feed.Advance(START_MS + AudioLevelFeed.FAST_INTERVAL_MS, isPlaying: true);

        // Assert
        processed.Should().BeTrue();
        feed.FrameSerial.Should().Be(1);
        feed.IsLive.Should().BeTrue();
        feed.Bands.ToArray().Should().OnlyContain(level => level == LOUD, "the last real frame is held");
    }

    [Fact]
    public async Task Advance_VisualizerDemandOnly_OffersFramesToSink()
    {
        // Arrange
        RecordingVuLevelSink sink = new();
        ClientPreferences preferences = Preferences();
        preferences.IsVuMeterEnabled = false;
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        VuMeterViewModel meter = new(preferences, provider, levelSink: sink);
        meter.Feed.SetDemand(AudioLevelDemand.Visualizer, isWanted: true);
        await meter.Feed.PendingStart!;
        provider.Created[0].Bands.AsSpan().Fill(LOUD);

        // Act
        meter.Update(START_MS, isPlaying: true);

        // Assert
        meter.IsEnabled.Should().BeFalse();
        meter.Mode.Should().Be(VuMeterMode.Static);
        sink.Frames.Should().ContainSingle();
        sink.Frames[0].Should().OnlyContain(level => level == LOUD);
        sink.Times.Should().Equal(START_MS);
    }

    [Fact]
    public async Task Advance_CaptureStalls_DoesNotOfferTheHeldFrameAgain()
    {
        // Arrange
        RecordingVuLevelSink sink = new();
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.Visualizer, sink);
        feed.Advance(START_MS, isPlaying: true);
        provider.Created[0].HasData = false;

        // Act: well inside the time the feed still counts as live.
        bool isLive = true;
        for (long elapsed = 20; elapsed <= 400; elapsed += 20)
        {
            feed.Advance(START_MS + elapsed, isPlaying: true);
            isLive &= feed.IsLive;
        }

        // Assert
        isLive.Should().BeTrue();
        sink.Times.Should().Equal(START_MS);
    }

    [Fact]
    public async Task Advance_Paused_OffersNothingToSink()
    {
        // Arrange
        RecordingVuLevelSink sink = new();
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.Visualizer, sink);

        // Act
        feed.Advance(START_MS, isPlaying: false);

        // Assert
        feed.IsLive.Should().BeTrue();
        sink.Frames.Should().BeEmpty();
    }

    [Fact]
    public async Task Advance_RemoteSource_NeverOffersToSink()
    {
        // Arrange
        RecordingVuLevelSink sink = new();
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.Remote)
        {
            AvailableSources = [VuMeterSource.None, VuMeterSource.Remote],
        };
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.Visualizer, sink);

        // Act
        int processed = CountProcessedFrames(feed, ONE_SECOND_MS);

        // Assert
        processed.Should().BePositive();
        feed.IsLive.Should().BeTrue();
        sink.Frames.Should().BeEmpty();
    }

    [Fact]
    public async Task Advance_StalledFor500Ms_IsNotLive()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.Visualizer);
        feed.Advance(START_MS, isPlaying: true);
        provider.Created[0].HasData = false;

        // Act
        feed.Advance(START_MS + AudioLevelFeed.STALL_MS - 1, isPlaying: true);
        bool isLiveJustBefore = feed.IsLive;
        feed.Advance(START_MS + AudioLevelFeed.STALL_MS + AudioLevelFeed.FAST_INTERVAL_MS, isPlaying: true);

        // Assert
        isLiveJustBefore.Should().BeTrue();
        feed.IsLive.Should().BeFalse();
        feed.IsSourceRunning.Should().BeTrue();
    }

    [Fact]
    public async Task Advance_SilentFor1500Ms_IsNotLive()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.Visualizer);
        feed.Advance(START_MS, isPlaying: true);
        provider.Created[0].Bands.AsSpan().Fill(AudioLevelFeed.SILENCE_LEVEL / 2);

        // Act
        bool isLiveJustBefore = true;
        for (long now = START_MS + AudioLevelFeed.FAST_INTERVAL_MS; now < START_MS + AudioLevelFeed.SILENCE_FALLBACK_MS; now += AudioLevelFeed.FAST_INTERVAL_MS)
        {
            feed.Advance(now, isPlaying: true);
            isLiveJustBefore &= feed.IsLive;
        }

        feed.Advance(START_MS + AudioLevelFeed.SILENCE_FALLBACK_MS + AudioLevelFeed.FAST_INTERVAL_MS, isPlaying: true);

        // Assert
        isLiveJustBefore.Should().BeTrue();
        feed.IsLive.Should().BeFalse();
    }

    [Fact]
    public async Task Advance_Paused_StillReportsIsPlayingFalse()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.SeekBar);
        feed.Advance(START_MS, isPlaying: true);
        bool wasPlaying = feed.IsPlaying;

        // Act
        bool processed = feed.Advance(START_MS + TICK_MS, isPlaying: false);

        // Assert
        wasPlaying.Should().BeTrue();
        processed.Should().BeFalse("the frame gate is still closed");
        feed.IsPlaying.Should().BeFalse();
    }

    [Fact]
    public void Advance_NoDemand_StillRecordsIsPlaying()
    {
        // Arrange
        AudioLevelFeed feed = new(Preferences());

        // Act
        feed.Advance(START_MS, isPlaying: true);

        // Assert
        feed.IsPlaying.Should().BeTrue();
    }

    [Fact]
    public async Task Advance_SourceEnds_DisposesItAndRaisesSourceEnded()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SharedAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.Visualizer);
        feed.Advance(START_MS, isPlaying: true);
        List<string?> changed = [];
        feed.PropertyChanged += (s, e) => changed.Add(e.PropertyName);

        // Act
        provider.Created[0].IsActive = false;
        feed.Advance(START_MS + AudioLevelFeed.FAST_INTERVAL_MS, isPlaying: true);

        // Assert
        provider.Created[0].IsDisposed.Should().BeTrue();
        feed.SourceEnded.Should().BeTrue();
        feed.IsSourceRunning.Should().BeFalse();
        changed.Should().Equal(nameof(AudioLevelFeed.IsLive), nameof(AudioLevelFeed.SourceEnded));
    }

    [Fact]
    public async Task SelectSource_PersistsAndRestartsFromAClick()
    {
        // Arrange
        ClientPreferences preferences = Preferences();
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = new(preferences, provider, initialDemand: AudioLevelDemand.Visualizer);
        await feed.ActivateAsync();
        List<string?> changed = [];
        feed.PropertyChanged += (s, e) => changed.Add(e.PropertyName);

        // Act
        feed.SelectSource(VuMeterSource.Microphone);
        await feed.PendingStart!;

        // Assert
        feed.SelectedSource.Should().Be(VuMeterSource.Microphone);
        preferences.VuMeterSource.Should().Be(VuMeterSource.Microphone);
        provider.Created.Should().HaveCount(2);
        provider.Created[0].IsDisposed.Should().BeTrue();
        provider.Created[1].StartedByUser.Should().BeTrue();
        changed.Should().Contain(nameof(AudioLevelFeed.SelectedSource));
        changed.Should().Contain(nameof(AudioLevelFeed.StartResult));
    }

    [Fact]
    public async Task Dispose_StopsTheSource()
    {
        // Arrange
        FakeAudioLevelSourceProvider provider = new(defaultSource: VuMeterSource.SystemAudio);
        AudioLevelFeed feed = await LiveFeedAsync(provider, AudioLevelDemand.SeekBar);

        // Act
        feed.Dispose();

        // Assert
        provider.Created[0].IsDisposed.Should().BeTrue();
    }

    private static ClientPreferences Preferences() => new(new InMemorySettingsStore());

    private static async Task<AudioLevelFeed> LiveFeedAsync(
        FakeAudioLevelSourceProvider provider,
        AudioLevelDemand demand,
        IVuLevelSink? sink = null)
    {
        AudioLevelFeed feed = new(Preferences(), provider, levelSink: sink, initialDemand: demand);
        await feed.ActivateAsync();
        provider.Created[0].Bands.AsSpan().Fill(LOUD);
        return feed;
    }

    private static int CountProcessedFrames(AudioLevelFeed feed, long durationMs)
    {
        int processed = 0;
        for (long elapsed = 0; elapsed < durationMs; elapsed += TICK_MS)
        {
            if (feed.Advance(START_MS + elapsed, isPlaying: true))
            {
                processed++;
            }
        }

        return processed;
    }
}
