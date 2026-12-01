using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class AudioFeatureExtractorTests
{
    private const int BAND_COUNT = AudioFeatureExtractor.BAND_COUNT;
    private const long TICK_MS = 16;
    private const long FRAME_30_FPS_MS = 33;
    private const float QUIET = 0.2f;
    private const float LOUD = 0.7f;

    /// <summary>The raw level of one band at a time in milliseconds.</summary>
    private delegate float Signal(int band, long nowMs);

    [Fact]
    public void Tick_ZeroInput_AllOutputsExactlyZero()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();

        // Act
        AudioEvents events = Run(extractor, (_, _) => 0f, FRAME_30_FPS_MS, 0, 3000);

        // Assert
        AudioFeatures features = extractor.Features;
        extractor.Bands.ToArray().Should().OnlyContain(band => band == 0f);
        extractor.PeakHold.ToArray().Should().OnlyContain(hold => hold == 0f);
        features.Loudness.Should().Be(0f);
        features.Intensity.Should().Be(0f);
        features.Bass.Should().Be(0f);
        features.Mid.Should().Be(0f);
        features.Treble.Should().Be(0f);
        features.KickPulse.Should().Be(0f);
        features.SnarePulse.Should().Be(0f);
        features.HatPulse.Should().Be(0f);
        features.Flow.Should().Be(0d);
        features.Spin.Should().Be(0d);
        features.FlowDelta.Should().Be(0f);
        features.SpinDelta.Should().Be(0f);
        extractor.IsAtRest.Should().BeTrue();
        events.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Tick_StepInput_NeverOvershootsTarget()
    {
        // Arrange: a loud start lifts the ceiling to 0.9, so the later 0.5 step has a target below 1.
        const float step = 0.5f;
        AudioFeatureExtractor extractor = new();
        Run(extractor, (_, _) => 0.9f, FRAME_30_FPS_MS, 0, 500);
        Run(extractor, (_, _) => 0f, FRAME_30_FPS_MS, 500, 2000);
        float lowestCeiling = 0.9f - (AudioFeatureExtractor.CEILING_FALL_PER_SECOND * 4f);
        float highestTarget = (step - AudioFeatureExtractor.NOISE_FLOOR)
            / (lowestCeiling - AudioFeatureExtractor.NOISE_FLOOR);
        float previous = 0f;
        float highest = 0f;
        bool isMonotonic = true;

        // Act
        Run(
            extractor,
            (_, _) => step,
            FRAME_30_FPS_MS,
            2000,
            3500,
            onTick: _ =>
            {
                float band = extractor.Bands[20];
                isMonotonic &= band >= previous;
                previous = band;
                highest = Math.Max(highest, Max(extractor.Bands));
            });

        // Assert
        isMonotonic.Should().BeTrue();
        highest.Should().BeLessThanOrEqualTo(highestTarget);
        highest.Should().BeLessThan(0.6f);
        extractor.Bands[20].Should().BeGreaterThan(0.5f);
    }

    [Fact]
    public void Tick_SameSignalAt15And30And60Fps_EnvelopesAgreeWithinTolerance()
    {
        // Arrange
        AudioFeatureExtractor slow = new();
        AudioFeatureExtractor medium = new();
        AudioFeatureExtractor fast = new();

        // Act
        Run(slow, Swell, 66, 0, 1000);
        Run(medium, Swell, 33, 0, 1000);
        Run(fast, Swell, 16, 0, 1000);

        // Assert
        medium.Features.Loudness.Should().BeGreaterThan(0.2f);
        slow.Features.Loudness.Should().BeApproximately(medium.Features.Loudness, 0.05f);
        fast.Features.Loudness.Should().BeApproximately(medium.Features.Loudness, 0.05f);
        slow.Features.Bass.Should().BeApproximately(medium.Features.Bass, 0.05f);
        fast.Features.Bass.Should().BeApproximately(medium.Features.Bass, 0.05f);
    }

    [Fact]
    public void PushFrame_JitterBelowTheNoiseFloor_RaisesNoOnsetAndStaysAtRest()
    {
        // Arrange: live noise that never reaches the floor the bands are cut at.
        AudioFeatureExtractor extractor = new();
        bool leftRest = false;

        // Act
        AudioEvents events = Run(
            extractor,
            (band, now) => (now / FRAME_30_FPS_MS) % 10 == 9 ? 0.079f : 0.03f,
            FRAME_30_FPS_MS,
            0,
            10_000,
            onTick: now => leftRest |= !extractor.IsAtRest);

        // Assert
        events.KickStrength.Should().Be(0f);
        events.SnareStrength.Should().Be(0f);
        events.HatStrength.Should().Be(0f);
        leftRest.Should().BeFalse();
    }

    [Fact]
    public void PushFrame_BassStepAfterWarmUp_RaisesOneKick()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();
        int kicks = 0;
        int others = 0;

        // Act
        Run(
            extractor,
            (band, now) => now >= 2000 && band <= AudioFeatureExtractor.KICK_LAST ? LOUD : QUIET,
            FRAME_30_FPS_MS,
            0,
            3000,
            onEvents: events =>
            {
                kicks += events.KickStrength > 0f ? 1 : 0;
                others += events.SnareStrength > 0f || events.HatStrength > 0f ? 1 : 0;
            });

        // Assert
        kicks.Should().Be(1);
        others.Should().Be(0);
    }

    [Fact]
    public void PushFrame_BassStepAt60FpsFrames_RaisesExactlyOneKick()
    {
        // Arrange: the level climbs over three 16 ms frames.
        AudioFeatureExtractor extractor = new();
        int kicks = 0;

        // Act
        Run(
            extractor,
            (band, now) => band <= AudioFeatureExtractor.KICK_LAST
                ? QUIET + ((LOUD - QUIET) * Math.Clamp((now - 2000) / 48f, 0f, 1f))
                : QUIET,
            TICK_MS,
            0,
            3008,
            onEvents: events => kicks += events.KickStrength > 0f ? 1 : 0);

        // Assert
        kicks.Should().Be(1);
    }

    [Fact]
    public void PushFrame_BroadMidStep_RaisesSnareNotKick()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();

        // Act
        AudioEvents events = Run(
            extractor,
            (band, now) => now >= 2000
                && band >= AudioFeatureExtractor.SNARE_FIRST
                && band <= AudioFeatureExtractor.SNARE_LAST ? LOUD : QUIET,
            FRAME_30_FPS_MS,
            0,
            3000);

        // Assert
        events.SnareStrength.Should().BeGreaterThan(0f);
        events.KickStrength.Should().Be(0f);
        events.HatStrength.Should().Be(0f);
    }

    [Fact]
    public void PushFrame_TopBandStep_RaisesHat()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();

        // Act
        AudioEvents events = Run(
            extractor,
            (band, now) => now >= 2000 && band >= AudioFeatureExtractor.HAT_FIRST ? LOUD : QUIET,
            FRAME_30_FPS_MS,
            0,
            3000);

        // Assert
        events.HatStrength.Should().BeGreaterThan(0f);
        events.KickStrength.Should().Be(0f);
        events.SnareStrength.Should().Be(0f);
    }

    [Fact]
    public void PushFrame_SteadyTone_RaisesNoOnset()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();

        // Act
        AudioEvents events = Run(extractor, (_, _) => LOUD, FRAME_30_FPS_MS, 0, 6000);

        // Assert: the first frame reaches the ceiling during warm-up, so not even a peak is reported.
        events.IsEmpty.Should().BeTrue();
        extractor.Features.Loudness.Should().BeGreaterThan(0.9f);
    }

    [Fact]
    public void PushFrame_AfterGapOver250Ms_RaisesNoOnset()
    {
        // Arrange: live and warm, then no frame for 300 ms, then the level comes back louder.
        AudioFeatureExtractor gapped = new();
        AudioFeatureExtractor continuous = new();
        Run(gapped, (_, _) => QUIET, FRAME_30_FPS_MS, 0, 2000);
        Run(continuous, (_, _) => QUIET, FRAME_30_FPS_MS, 0, 2000);
        for (long now = 2000; now < 2300; now += TICK_MS)
        {
            gapped.Tick(now, true);
        }

        Run(continuous, (_, _) => QUIET, FRAME_30_FPS_MS, 2000, 2300);
        gapped.TakeEvents();
        continuous.TakeEvents();

        // Act
        AudioEvents afterGap = Run(gapped, (_, _) => LOUD, FRAME_30_FPS_MS, 2300, 3000);
        AudioEvents withoutGap = Run(continuous, (_, _) => LOUD, FRAME_30_FPS_MS, 2300, 3000);

        // Assert
        afterGap.KickStrength.Should().Be(0f);
        afterGap.SnareStrength.Should().Be(0f);
        afterGap.HatStrength.Should().Be(0f);
        withoutGap.KickStrength.Should().BeGreaterThan(0f);
    }

    [Fact]
    public void PushFrame_DuringWarmUp_RaisesNoOnsetOrPeak()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();

        // Act: the step lands 1 s after going live, inside the 1.5 s warm-up.
        AudioEvents events = Run(
            extractor,
            (_, now) => now >= 1000 ? LOUD : QUIET,
            FRAME_30_FPS_MS,
            0,
            AudioFeatureExtractor.WARMUP_MS - TICK_MS);

        // Assert
        events.IsEmpty.Should().BeTrue();
        extractor.Features.KickPulse.Should().Be(0f);
        extractor.Features.Loudness.Should().BeGreaterThan(0.5f);
    }

    [Fact]
    public void PushFrame_PeakAfterWarmUp_SetsTheBandBit()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();

        // Act
        AudioEvents events = Run(
            extractor,
            (band, now) => now >= 2000 && band == 5 ? LOUD : QUIET,
            FRAME_30_FPS_MS,
            0,
            2500);

        // Assert
        events.PeakRisenMask.Should().Be(1UL << 5);
    }

    [Fact]
    public void Tick_NoFrameFor200Ms_TargetsFallToZero()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();
        Run(extractor, (_, _) => LOUD, FRAME_30_FPS_MS, 0, 1000);
        const long lastFrameMs = 1000;
        extractor.PushFrame(Filled(LOUD), lastFrameMs);
        extractor.Tick(lastFrameMs, true);
        float atLastFrame = extractor.Bands[10];
        float previous = atLastFrame;
        bool isHeld = true;
        bool isFalling = true;

        // Act: still live, but no more frames.
        for (long now = 1016; now <= 4000; now += TICK_MS)
        {
            extractor.Tick(now, true);
            float band = extractor.Bands[10];
            if (now - lastFrameMs <= AudioFeatureExtractor.HOLD_MS)
            {
                isHeld &= band >= atLastFrame;
            }
            else if (previous > 0f)
            {
                isFalling &= band < previous;
            }

            previous = band;
        }

        // Assert
        atLastFrame.Should().BeGreaterThan(0.9f);
        isHeld.Should().BeTrue();
        isFalling.Should().BeTrue();
        extractor.Bands.ToArray().Should().OnlyContain(band => band == 0f);
        extractor.Features.Loudness.Should().Be(0f);
    }

    [Fact]
    public void Tick_NotLive_FlowAndSpinDoNotChange()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();
        Run(extractor, Swell, FRAME_30_FPS_MS, 0, 3000);
        AudioFeatures before = extractor.Features;

        // Act: frames keep arriving, but the sound is not live (paused, or the source went quiet).
        Run(extractor, Swell, FRAME_30_FPS_MS, 3000, 4000, isLive: false);

        // Assert
        AudioFeatures after = extractor.Features;
        before.Flow.Should().BeGreaterThan(0d);
        before.Spin.Should().NotBe(0d);
        after.Flow.Should().Be(before.Flow);
        after.Spin.Should().Be(before.Spin);
        after.FlowDelta.Should().Be(0f);
        after.SpinDelta.Should().Be(0f);
    }

    [Fact]
    public void Tick_NotLive_IsExactlyAtRestWithin1000Ms()
    {
        // Arrange: long enough at full scale for the slow Intensity envelope to fill up.
        AudioFeatureExtractor extractor = new();
        Run(extractor, (band, now) => band <= 10 && now % 500 < 100 ? 1f : 0.95f, FRAME_30_FPS_MS, 0, 12_000);
        AudioFeatures full = extractor.Features;
        long restAfterMs = -1;

        // Act
        for (long now = 12_000; now <= 14_000; now += TICK_MS)
        {
            extractor.Tick(now, false);
            if (extractor.IsAtRest)
            {
                restAfterMs = now - 12_000;
                break;
            }
        }

        // Assert
        full.Intensity.Should().BeGreaterThan(0.95f);
        full.KickPulse.Should().BeGreaterThan(0f);
        restAfterMs.Should().BeInRange(1, 1000);
        extractor.Bands.ToArray().Should().OnlyContain(band => band == 0f);
        extractor.PeakHold.ToArray().Should().OnlyContain(hold => hold == 0f);
        extractor.Features.Intensity.Should().Be(0f);
        extractor.Features.KickPulse.Should().Be(0f);
    }

    [Fact]
    public void Tick_SilenceWhileLive_SpinDeltaIsZero()
    {
        // Arrange: music first, so the balance is not neutral when the silence starts.
        AudioFeatureExtractor extractor = new();
        Run(extractor, Swell, FRAME_30_FPS_MS, 0, 2000);
        double spinBefore = double.NaN;

        // Act
        Run(
            extractor,
            (_, _) => 0f,
            FRAME_30_FPS_MS,
            2000,
            8000,
            onTick: now =>
            {
                if (now >= 7000 && double.IsNaN(spinBefore))
                {
                    spinBefore = extractor.Features.Spin;
                }
            });

        // Assert
        extractor.Features.Loudness.Should().Be(0f);
        extractor.Features.SpinDelta.Should().Be(0f);
        extractor.Features.FlowDelta.Should().Be(0f);
        extractor.Features.Spin.Should().Be(spinBefore);
    }

    [Fact]
    public void Tick_SameInputAndTimes_IsDeterministic()
    {
        // Arrange
        AudioFeatureExtractor first = new();
        AudioFeatureExtractor second = new();

        // Act
        AudioEvents firstEvents = Run(first, Beat, FRAME_30_FPS_MS, 0, 5000);
        AudioEvents secondEvents = Run(second, Beat, FRAME_30_FPS_MS, 0, 5000);

        // Assert
        firstEvents.KickStrength.Should().BeGreaterThan(0f);
        secondEvents.Should().Be(firstEvents);
        second.Features.Should().Be(first.Features);
        second.Bands.ToArray().Should().Equal(first.Bands.ToArray());
        second.PeakHold.ToArray().Should().Equal(first.PeakHold.ToArray());
    }

    [Fact]
    public void TakeEvents_ClearsPendingEvents()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();
        Run(extractor, (_, _) => QUIET, FRAME_30_FPS_MS, 0, 2000, onEvents: _ => { });
        extractor.PushFrame(Filled(LOUD), 2000);

        // Act
        AudioEvents first = extractor.TakeEvents();
        AudioEvents second = extractor.TakeEvents();

        // Assert
        first.KickStrength.Should().BeGreaterThan(0f);
        first.PeakRisenMask.Should().NotBe(0UL);
        first.IsEmpty.Should().BeFalse();
        second.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Tick_NotLive_DropsEventsThatWereNeverTaken()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();
        Run(extractor, (_, _) => QUIET, FRAME_30_FPS_MS, 0, 2000, onEvents: _ => { });
        extractor.PushFrame(Filled(LOUD), 2000);

        // Act
        extractor.Tick(2000, false);

        // Assert
        extractor.TakeEvents().IsEmpty.Should().BeTrue();
        extractor.Features.KickPulse.Should().Be(0f);
    }

    [Fact]
    public void Reset_AfterAudio_ReturnsToTheStartingState()
    {
        // Arrange
        AudioFeatureExtractor extractor = new();
        Run(extractor, Beat, FRAME_30_FPS_MS, 0, 5000, onEvents: _ => { });

        // Act
        extractor.Reset();

        // Assert
        extractor.IsAtRest.Should().BeTrue();
        extractor.Features.Should().Be(new AudioFeatureExtractor().Features);
        extractor.TakeEvents().IsEmpty.Should().BeTrue();
        extractor.Bands.ToArray().Should().OnlyContain(band => band == 0f);
    }

    [Fact]
    public void Merge_KeepsTheStrongerOnsetAndEveryPeak()
    {
        // Arrange
        AudioEvents first = new(0.4f, 0f, 0.9f, 0b0101UL);
        AudioEvents second = new(0.7f, 0.3f, 0.5f, 0b0011UL);

        // Act
        AudioEvents merged = first.Merge(second);

        // Assert
        merged.Should().Be(new AudioEvents(0.7f, 0.3f, 0.9f, 0b0111UL));
        default(AudioEvents).IsEmpty.Should().BeTrue();
        merged.IsEmpty.Should().BeFalse();
    }

    /// <summary>A slow swell whose bass and treble move against each other.</summary>
    private static float Swell(int band, long nowMs)
    {
        float phase = MathF.Sin(MathF.Tau * 0.5f * (nowMs / 1000f));
        float tilt = ((band / (float)(BAND_COUNT - 1)) - 0.5f) * 0.3f;
        return 0.5f + (0.1f * phase) + (tilt * phase);
    }

    /// <summary>A steady bed with a kick every 500 ms.</summary>
    private static float Beat(int band, long nowMs)
        => band <= AudioFeatureExtractor.KICK_LAST && nowMs % 500 < 100 ? 0.8f : 0.3f + (band * 0.002f);

    /// <summary>
    /// Ticks every 16 ms from <paramref name="fromMs"/> up to but not including
    /// <paramref name="toMs"/>, pushing a frame on the first tick at or after each due time. Returns the
    /// merged events, or passes each tick's events to <paramref name="onEvents"/>.
    /// </summary>
    private static AudioEvents Run(
        AudioFeatureExtractor extractor,
        Signal signal,
        long frameIntervalMs,
        long fromMs,
        long toMs,
        bool isLive = true,
        Action<AudioEvents>? onEvents = null,
        Action<long>? onTick = null)
    {
        float[] raw = new float[BAND_COUNT];
        AudioEvents merged = default;
        long nextFrameMs = fromMs;
        for (long now = fromMs; now < toMs; now += TICK_MS)
        {
            if (now >= nextFrameMs)
            {
                for (int band = 0; band < BAND_COUNT; band++)
                {
                    raw[band] = signal(band, now);
                }

                extractor.PushFrame(raw, now);
                nextFrameMs += frameIntervalMs;
            }

            extractor.Tick(now, isLive);
            AudioEvents events = extractor.TakeEvents();
            merged = merged.Merge(events);
            onEvents?.Invoke(events);
            onTick?.Invoke(now);
        }

        return merged;
    }

    private static float[] Filled(float level)
    {
        float[] bands = new float[BAND_COUNT];
        Array.Fill(bands, level);
        return bands;
    }

    private static float Max(ReadOnlySpan<float> values)
    {
        float max = 0f;
        foreach (float value in values)
        {
            max = Math.Max(max, value);
        }

        return max;
    }
}
