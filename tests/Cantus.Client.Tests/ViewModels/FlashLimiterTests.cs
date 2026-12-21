using System;
using System.Collections.Generic;
using System.Linq;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class FlashLimiterTests
{
    private const float FRAME_SECONDS = 1f / 60f;
    private const float TOLERANCE = 1e-6f;

    private static readonly float[] BANDS = new float[AudioFeatureExtractor.BAND_COUNT];

    [Fact]
    public void Apply_FirstOnset_PassesScaledToTheAlphaCap()
    {
        // Arrange
        FlashLimiter limiter = new();
        VisualizerFrameInput input = Frame(new AudioEvents(0.9f, 0.8f, 0.5f, 0b1010UL), Pulses(0.9f, 0.8f, 0.5f));

        // Act
        VisualizerFrameInput limited = limiter.Apply(in input, BANDS);

        // Assert
        limited.Events.KickStrength.Should().BeApproximately(FlashLimiter.MAX_FLASH_ALPHA * 0.9f, TOLERANCE);
        limited.Events.SnareStrength.Should().BeApproximately(FlashLimiter.MAX_FLASH_ALPHA * 0.8f, TOLERANCE);
        limited.Events.HatStrength.Should().BeApproximately(FlashLimiter.MAX_FLASH_ALPHA * 0.5f, TOLERANCE);
        limited.Events.PeakRisenMask.Should().Be(0b1010UL);
        limited.FlashAlpha.Should().Be(FlashLimiter.MAX_FLASH_ALPHA);
        limited.Features.SnarePulse.Should().BeLessThanOrEqualTo(FlashLimiter.MAX_FLASH_ALPHA * 0.8f + TOLERANCE);
        limited.Features.SnarePulse.Should().BeGreaterThan(0f);
    }

    [Fact]
    public void Apply_OnsetSoonerThanTheInterval_IsDropped_WithItsRisenPeaks()
    {
        // Arrange
        FlashLimiter limiter = new();
        Limit(limiter, Frame(new AudioEvents(0f, 1f, 0f, 0UL), Pulses(0f, 1f, 0f)));

        // Act: a tenth of a second later.
        VisualizerFrameInput limited = Limit(limiter, Frame(new AudioEvents(1f, 1f, 1f, ulong.MaxValue), Pulses(1f, 1f, 1f), 0.1f));

        // Assert
        limited.Events.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Apply_DroppedOnset_DoesNotRelightThePulses()
    {
        // Arrange
        FlashLimiter limiter = new();
        float first = Limit(limiter, Frame(new AudioEvents(0f, 1f, 0f, 0UL), Pulses(0f, 1f, 0f))).Features.SnarePulse;
        VisualizerFrameInput quiet = Limit(limiter, Frame(default, Pulses(0f, 0.7f, 0f), 0.08f));

        // Act: the extractor's pulse jumps back to full on an onset that is dropped.
        VisualizerFrameInput dropped = Limit(limiter, Frame(new AudioEvents(0f, 1f, 0f, 0UL), Pulses(0f, 1f, 0f), 0.08f));

        // Assert
        quiet.Features.SnarePulse.Should().BeLessThan(first);
        dropped.Features.SnarePulse.Should().BeLessThan(quiet.Features.SnarePulse);
    }

    [Fact]
    public void Apply_ExtractorPulseBelowOwn_FollowsTheExtractor()
    {
        // Arrange: a stale feed makes the extractor fade its pulse faster than the limiter's own copy.
        FlashLimiter limiter = new();
        Limit(limiter, Frame(new AudioEvents(1f, 0f, 0f, 0UL), Pulses(1f, 0f, 0f)));

        // Act
        VisualizerFrameInput limited = Limit(limiter, Frame(default, Pulses(0f, 0f, 0f)));

        // Assert
        limited.Features.KickPulse.Should().Be(0f);
    }

    [Fact]
    public void Apply_OnsetAfterTheInterval_Passes()
    {
        // Arrange
        FlashLimiter limiter = new();
        Limit(limiter, Frame(new AudioEvents(0f, 1f, 0f, 0UL), Pulses(0f, 1f, 0f)));

        // Act
        VisualizerFrameInput limited = Limit(
            limiter,
            Frame(new AudioEvents(0f, 1f, 0f, 0UL), Pulses(0f, 1f, 0f), FlashLimiter.MIN_FLASH_INTERVAL_SECONDS));

        // Assert
        limited.Events.SnareStrength.Should().BeApproximately(FlashLimiter.MAX_FLASH_ALPHA, TOLERANCE);
    }

    [Fact]
    public void Apply_RisenPeaksAlone_AreDroppedAndDoNotUseTheBudget()
    {
        // Arrange
        FlashLimiter limiter = new();

        // Act
        VisualizerFrameInput peaks = Limit(limiter, Frame(new AudioEvents(0f, 0f, 0f, 0xFFUL), Pulses(0f, 0f, 0f)));
        VisualizerFrameInput kick = Limit(limiter, Frame(new AudioEvents(1f, 0f, 0f, 0UL), Pulses(1f, 0f, 0f)));

        // Assert
        peaks.Events.IsEmpty.Should().BeTrue();
        kick.Events.KickStrength.Should().BeGreaterThan(0f);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(30)]
    public void Apply_DrumTrain_PassesAtMostThreeFlashesInAnySecond(int onsetsPerSecond)
    {
        // Arrange
        FlashLimiter limiter = new();
        List<double> passedAt = [];
        double nextOnset = 0;
        double time = 0;

        // Act: ten seconds of kicks and snares, alternating.
        for (int frame = 0; frame < 600; frame++)
        {
            bool isOnset = time >= nextOnset;
            if (isOnset)
            {
                nextOnset += 1.0 / onsetsPerSecond;
            }

            AudioEvents events = isOnset
                ? (frame % 2 == 0 ? new AudioEvents(1f, 0f, 0f, 0UL) : new AudioEvents(0f, 1f, 0f, 0UL))
                : default;
            VisualizerFrameInput limited = Limit(limiter, Frame(events, Pulses(1f, 1f, 1f)));
            if (!limited.Events.IsEmpty)
            {
                passedAt.Add(time);
            }

            time += FRAME_SECONDS;
        }

        // Assert
        passedAt.Should().NotBeEmpty();
        MaxInAnySecond(passedAt).Should().BeLessThanOrEqualTo(FlashLimiter.MAX_FLASHES_PER_SECOND);
    }

    [Fact]
    public void Reset_LetsTheNextOnsetThroughAtOnce()
    {
        // Arrange
        FlashLimiter limiter = new();
        Limit(limiter, Frame(new AudioEvents(0f, 1f, 0f, 0UL), Pulses(0f, 1f, 0f)));

        // Act
        limiter.Reset();
        VisualizerFrameInput limited = Limit(limiter, Frame(new AudioEvents(0f, 1f, 0f, 0UL), Pulses(0f, 1f, 0f)));

        // Assert
        limited.Events.SnareStrength.Should().BeGreaterThan(0f);
    }

    [Fact]
    public void Apply_FirstFrame_LeavesEverythingButTheFlashesAlone()
    {
        // Arrange
        FlashLimiter limiter = new();
        VisualizerFrameInput input = Frame(default, Pulses(0f, 0f, 0f)) with
        {
            Features = Pulses(0f, 0f, 0f) with { Loudness = 0.7f, Bass = 0.6f, Spin = 2.0 },
            FlowDelta = 0.01f,
            SpinDelta = -0.02f,
            Aspect = 1.5f,
        };

        // Act
        VisualizerFrameInput limited = limiter.Apply(in input, BANDS);

        // Assert
        limited.Should().Be(input with { FlashAlpha = FlashLimiter.MAX_FLASH_ALPHA });
    }

    [Fact]
    public void Apply_LevelsSwingingEightTimesASecond_KeepLittleOfTheSwing()
    {
        // Arrange: loudness, bass and every band jump between 0.1 and 0.9 eight times a second.
        FlashLimiter limiter = new();
        float[] bands = new float[AudioFeatureExtractor.BAND_COUNT];
        List<float> loudness = [];
        List<float> bass = [];
        List<float> band = [];

        // Act
        for (int frame = 0; frame < 300; frame++)
        {
            float level = (frame / 4) % 2 == 0 ? 0.9f : 0.1f;
            Array.Fill(bands, level);
            AudioFeatures features = Pulses(0f, 0f, 0f) with { Loudness = level, Bass = level, Mid = level, Treble = level };
            VisualizerFrameInput limited = limiter.Apply(Frame(default, features), bands);
            if (frame >= 120)
            {
                loudness.Add(limited.Features.Loudness);
                bass.Add(limited.Features.Bass);
                band.Add(limiter.Bands[10]);
            }
        }

        // Assert: the raw swing is 0.8.
        (loudness.Max() - loudness.Min()).Should().BeLessThan(0.15f);
        (bass.Max() - bass.Min()).Should().BeLessThan(0.15f);
        (band.Max() - band.Min()).Should().BeLessThan(0.15f);
        loudness.Average().Should().BeApproximately(0.5f, 0.05f);
    }

    [Fact]
    public void Apply_LevelThatStays_IsReachedWithinASecond()
    {
        // Arrange
        FlashLimiter limiter = new();
        float[] bands = new float[AudioFeatureExtractor.BAND_COUNT];
        limiter.Apply(Frame(default, Pulses(0f, 0f, 0f)), bands);
        Array.Fill(bands, 0.8f);
        VisualizerFrameInput limited = default;

        // Act
        for (int frame = 0; frame < 60; frame++)
        {
            limited = limiter.Apply(Frame(default, Pulses(0f, 0f, 0f) with { Loudness = 0.8f }), bands);
        }

        // Assert
        limited.Features.Loudness.Should().BeGreaterThan(0.75f);
        limiter.Bands[0].Should().BeGreaterThan(0.75f);
    }

    [Fact]
    public void Apply_TooFewBands_Throws()
    {
        // Arrange
        FlashLimiter limiter = new();

        // Act
        Action act = () => limiter.Apply(Frame(default, Pulses(0f, 0f, 0f)), new float[3]);

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    internal static int MaxInAnySecond(IReadOnlyList<double> times)
    {
        int max = 0;
        for (int i = 0; i < times.Count; i++)
        {
            max = Math.Max(max, times.Skip(i).Count(t => t - times[i] <= 1.0));
        }

        return max;
    }

    private static VisualizerFrameInput Limit(FlashLimiter limiter, VisualizerFrameInput input) => limiter.Apply(in input, BANDS);

    private static VisualizerFrameInput Frame(AudioEvents events, AudioFeatures features, float deltaSeconds = FRAME_SECONDS)
        => new(features, deltaSeconds, 0f, 0f, events, 1f, true);

    private static AudioFeatures Pulses(float kick, float snare, float hat) => new(
        Loudness: 0f,
        Intensity: 0f,
        Bass: 0f,
        Mid: 0f,
        Treble: 0f,
        Centroid: 0.5f,
        KickPulse: kick,
        SnarePulse: snare,
        HatPulse: hat,
        Flow: 0,
        Spin: 0,
        FlowDelta: 0f,
        SpinDelta: 0f);
}
