using System;
using System.Collections.Generic;
using System.Linq;
using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class VisualizerComposerTests
{
    private const int BAND_COUNT = AudioFeatureExtractor.BAND_COUNT;
    private const int RING_POINTS = 2 * BAND_COUNT;
    private const float FRAME_SECONDS = 0.016f;
    private const float SLOW_FRAME_SECONDS = 0.033f;
    private const float WIDE_ASPECT = 16f / 9f;
    private const float TOLERANCE = 1e-5f;
    private const float FULLY_VISIBLE_RADIUS = 0.67f;
    private const float HALF_VISIBLE_RADIUS = 0.80f;
    private const ulong ALL_BANDS = (1UL << BAND_COUNT) - 1;
    private const int SNARES_PER_SECOND = 8;
    private const float FLASH_RISE = 0.02f;

    private static readonly VisualizerPalette PALETTE = new(0xFF2DD4BF, 0xFF8B5CF6, 0xFFFDE68A, 0xFFFFFFFF);

    [Theory]
    [InlineData(VisualizerScene.Vortex)]
    [InlineData(VisualizerScene.Prism)]
    [InlineData(VisualizerScene.Skyline)]
    public void Compose_AtRest_EmitsNoPrimitivesAndIdentityFeedback(VisualizerScene scene)
    {
        // Arrange: nothing is heard, but the positions audio left behind are not zero.
        AudioFeatures features = Features() with { Centroid = 0.8f, Flow = 12.5, Spin = -3.25 };

        // Act
        VisualizerDrawList list = Draw(scene, Input(features), new float[BAND_COUNT], new float[BAND_COUNT]);

        // Assert
        list.Items.Length.Should().Be(0);
        list.Xs.Length.Should().Be(0);
        list.Feedback.ScaleX.Should().Be(1f);
        list.Feedback.ScaleY.Should().Be(1f);
        list.Feedback.Rotation.Should().Be(0f);
        list.Feedback.TranslateX.Should().Be(0f);
        list.Feedback.TranslateY.Should().Be(0f);
        list.Feedback.Retain.Should().BeInRange(0.5f, 0.999f, "the trail that is left only fades");
        list.Feedback.FloorFade.Should().BeGreaterThan(0f);
    }

    [Theory]
    [InlineData(VisualizerScene.Vortex)]
    [InlineData(VisualizerScene.Prism)]
    [InlineData(VisualizerScene.Skyline)]
    public void Compose_SameInputs_ProducesIdenticalDrawList(VisualizerScene scene)
    {
        // Arrange
        float[] bands = Slope(0.1f, 0.9f);
        float[] holds = Slope(0.3f, 1f);
        VisualizerFrameInput input = Input(BusyFeatures(), events: BusyEvents());

        // Act
        VisualizerDrawList first = Draw(scene, input, bands, holds);
        VisualizerDrawList second = Draw(scene, input, bands, holds);

        // Assert
        second.Items.ToArray().Should().Equal(first.Items.ToArray());
        second.Xs.ToArray().Should().Equal(first.Xs.ToArray());
        second.Ys.ToArray().Should().Equal(first.Ys.ToArray());
        second.Feedback.Should().Be(first.Feedback);
        second.TrailGain.Should().Be(first.TrailGain);
        second.BloomStrength.Should().Be(first.BloomStrength);
        (second.RampLow, second.RampMid, second.RampHot).Should().Be((first.RampLow, first.RampMid, first.RampHot));
        first.Items.Length.Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData(VisualizerScene.Vortex)]
    [InlineData(VisualizerScene.Prism)]
    [InlineData(VisualizerScene.Skyline)]
    public void Compose_AnyScene_FullScaleInput_StaysWithinCapacity(VisualizerScene scene)
    {
        // Arrange: every optional shape at once (caps above every band, every peak, every onset).
        float[] bands = Flat(0.5f);
        float[] holds = Flat(1f);
        VisualizerFrameInput input = Input(BusyFeatures(), events: new AudioEvents(1f, 1f, 1f, ALL_BANDS));

        // Act
        VisualizerDrawList list = Draw(scene, input, bands, holds);

        // Assert: strictly below capacity, so nothing was silently dropped.
        list.Items.Length.Should().BeInRange(1, VisualizerDrawList.MAX_PRIMITIVES - 1);
        list.Xs.Length.Should().BeLessThanOrEqualTo(VisualizerDrawList.MAX_POINTS);
    }

    [Fact]
    public void Compose_Vortex_RingIsMirrorSymmetric()
    {
        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Vortex, Input(BusyFeatures()), Slope(0.1f, 0.9f));

        // Assert
        list.Xs.Length.Should().Be(RING_POINTS);
        for (int k = 0; k < RING_POINTS / 2; k++)
        {
            list.Xs[RING_POINTS - 1 - k].Should().BeApproximately(-list.Xs[k], TOLERANCE);
            list.Ys[RING_POINTS - 1 - k].Should().BeApproximately(list.Ys[k], TOLERANCE);
            list.Xs[k].Should().BeGreaterThan(0f, "the first half is the right side");
        }
    }

    [Fact]
    public void Compose_Vortex_BassIsAtTheBottom()
    {
        // Arrange: only the lowest band is raised.
        float[] bands = Flat(0f);
        bands[0] = 1f;

        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Vortex, Input(BusyFeatures()), bands);

        // Assert: y points down, so the largest radius is also the lowest point.
        int farthest = 0;
        int lowest = 0;
        for (int k = 1; k < RING_POINTS; k++)
        {
            if (Radius(list, k) > Radius(list, farthest))
            {
                farthest = k;
            }

            if (list.Ys[k] > list.Ys[lowest])
            {
                lowest = k;
            }
        }

        farthest.Should().Be(0);
        lowest.Should().Be(0);
        list.Ys[0].Should().BeGreaterThan(0f);
        list.Ys[BAND_COUNT - 1].Should().BeLessThan(0f, "the highest band is at the top");
    }

    [Fact]
    public void Compose_Vortex_KickOnset_AddsOneTrailRing()
    {
        // Arrange
        VisualizerFrameInput input = Input(BusyFeatures(), events: new AudioEvents(0.8f, 0f, 0f, 0UL));

        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Vortex, input, Flat(0.5f));

        // Assert
        VisualizerPrimitive[] rings = Shapes(list, VisualizerShape.Ring);
        rings.Should().ContainSingle();
        rings[0].Layer.Should().Be(VisualizerLayer.Trail);
        (rings[0].ColorA >> 24).Should().Be(204, "the ring is as strong as the kick");
    }

    [Fact]
    public void Compose_Vortex_CoreIsNeverFedBack()
    {
        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Vortex, Input(BusyFeatures()), Flat(0.5f));

        // Assert: a glow fed back every frame piles up in the trail and washes the picture out.
        VisualizerPrimitive[] core = Shapes(list, VisualizerShape.Circle);
        core.Should().HaveCount(2, "a glow and a smaller, hotter heart");
        core.Should().OnlyContain(p => p.Fill == VisualizerFill.RadialFade && p.Layer == VisualizerLayer.Front);
        core[1].X1.Should().BeLessThan(core[0].X1);
    }

    [Fact]
    public void Compose_Vortex_RingingKick_BrightensTheHeart()
    {
        // Arrange
        AudioFeatures quiet = BusyFeatures();
        AudioFeatures ringing = quiet with { KickPulse = 0.9f };

        // Act
        VisualizerDrawList without = Draw(VisualizerScene.Vortex, Input(quiet), Flat(0.5f));
        VisualizerDrawList with = Draw(VisualizerScene.Vortex, Input(ringing), Flat(0.5f));

        // Assert
        uint heartWithout = Shapes(without, VisualizerShape.Circle)[1].ColorA >> 24;
        uint heartWith = Shapes(with, VisualizerShape.Circle)[1].ColorA >> 24;
        heartWith.Should().BeGreaterThan(heartWithout);
    }

    [Fact]
    public void Compose_Vortex_NoKick_AddsNone()
    {
        // Arrange: a kick is still ringing, but no new one was heard on this frame.
        VisualizerFrameInput input = Input(BusyFeatures() with { KickPulse = 0.9f });

        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Vortex, input, Flat(0.5f));

        // Assert
        Shapes(list, VisualizerShape.Ring).Should().BeEmpty();
        list.Items.ToArray().Should().NotContain(p => p.Layer == VisualizerLayer.Trail);
    }

    [Fact]
    public void Compose_Vortex_HatOnset_AddsSparksAtTheTopOnly()
    {
        // Arrange
        VisualizerFrameInput input = Input(BusyFeatures(), events: new AudioEvents(0f, 0f, 0.7f, 0UL));

        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Vortex, input, Flat(0.5f));

        // Assert: six top bands, mirrored.
        VisualizerPrimitive[] sparks = list.Items.ToArray()
            .Where(p => p.Shape == VisualizerShape.Circle && p.Layer == VisualizerLayer.Trail)
            .ToArray();
        sparks.Should().HaveCount(2 * (BAND_COUNT - AudioFeatureExtractor.HAT_FIRST));
        sparks.Should().OnlyContain(p => p.Y0 < 0f && MathF.Abs(p.X0) < -p.Y0);
        sparks.Sum(p => p.X0).Should().BeApproximately(0f, TOLERANCE);
    }

    [Fact]
    public void Compose_Vortex_LouderInput_ZoomsFaster()
    {
        // Act
        VisualizerDrawList quiet = Draw(VisualizerScene.Vortex, Input(Features() with { Loudness = 0.2f }), Flat(0.2f));
        VisualizerDrawList loud = Draw(VisualizerScene.Vortex, Input(Features() with { Loudness = 0.9f }), Flat(0.2f));

        // Assert
        quiet.Feedback.ScaleX.Should().BeGreaterThan(1f);
        loud.Feedback.ScaleX.Should().BeGreaterThan(quiet.Feedback.ScaleX);
        loud.Feedback.ScaleY.Should().Be(loud.Feedback.ScaleX);
    }

    [Fact]
    public void Compose_Vortex_OppositeSpinDeltas_RotateOppositeWays()
    {
        // Act
        VisualizerDrawList one = Draw(VisualizerScene.Vortex, Input(BusyFeatures(), spinDelta: 0.02f), Flat(0.5f));
        VisualizerDrawList other = Draw(VisualizerScene.Vortex, Input(BusyFeatures(), spinDelta: -0.02f), Flat(0.5f));

        // Assert
        one.Feedback.Rotation.Should().BeGreaterThan(0f);
        other.Feedback.Rotation.Should().Be(-one.Feedback.Rotation);
    }

    [Fact]
    public void Compose_Prism_OneArcPrimitivePerActiveBand_WithRepeatEight()
    {
        // Arrange: every third band sounds.
        float[] bands = Flat(0f);
        int active = 0;
        for (int i = 0; i < BAND_COUNT; i += 3)
        {
            bands[i] = 0.6f;
            active++;
        }

        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Prism, Input(BusyFeatures()), bands, bands);

        // Assert
        VisualizerPrimitive[] arcs = Shapes(list, VisualizerShape.Arc);
        arcs.Should().HaveCount(active);
        arcs.Should().OnlyContain(p => p.Repeat == 8 && p.Layer == VisualizerLayer.Glow);
        arcs.Should().OnlyContain(p => p.Sweep > 0f && p.Sweep < MathF.PI / 4f, "dark gaps stay between the sectors");
        arcs.Select(p => p.X1).Should().BeInAscendingOrder("bass is at the hub and treble at the rim");
        list.Items.Length.Should().Be(active);
    }

    [Fact]
    public void Compose_Prism_HoldTicks_OnlyWhenDetailed()
    {
        // Arrange: caps sit above every band.
        float[] bands = Flat(0.3f);
        float[] holds = Flat(0.8f);
        AudioFeatures busy = BusyFeatures();

        // Act
        VisualizerDrawList plain = Draw(VisualizerScene.Prism, Input(busy, isDetailed: false), bands, holds);
        VisualizerDrawList detailed = Draw(VisualizerScene.Prism, Input(busy, isDetailed: true), bands, holds);

        // Assert
        plain.Items.Length.Should().Be(BAND_COUNT);
        detailed.Items.Length.Should().Be(3 * BAND_COUNT);
        detailed.Items.ToArray().Count(p => p.Layer == VisualizerLayer.Front).Should().Be(2 * BAND_COUNT);
    }

    [Fact]
    public void Compose_Prism_SpinTurnsTheFigure()
    {
        // Act
        VisualizerDrawList still = Draw(VisualizerScene.Prism, Input(BusyFeatures() with { Spin = 0 }), Flat(0.5f));
        VisualizerDrawList turned = Draw(VisualizerScene.Prism, Input(BusyFeatures() with { Spin = 1 }), Flat(0.5f));

        // Assert
        (turned.Items[0].Start - still.Items[0].Start).Should().BeApproximately(0.8f, TOLERANCE);
        turned.Items[0].Sweep.Should().Be(still.Items[0].Sweep);
    }

    [Fact]
    public void Compose_Prism_FullScaleInput_StaysInsideTheSoftEdge()
    {
        // Arrange: the painter starts fading the picture out at about 0.67 of the half height
        // and has it half gone at 0.80, so the figure has to end between the two.
        VisualizerFrameInput input = Input(BusyFeatures(), events: new AudioEvents(1f, 1f, 1f, ALL_BANDS));

        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Prism, input, Flat(1f), Flat(1f));

        // Assert
        float reach = list.Items.ToArray().Max(p => p.X1 + (p.Size / 2f));
        reach.Should().BeInRange(FULLY_VISIBLE_RADIUS, HALF_VISIBLE_RADIUS);
    }

    [Fact]
    public void Compose_Skyline_BarHeightIsMonotonicInLevel()
    {
        // Arrange: levels rise from left to right.

        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Skyline, Input(BusyFeatures()), Slope(0.05f, 1f));

        // Assert: bars are the tall gradient rects that stand on the baseline.
        VisualizerPrimitive[] bars = Bars(list);
        bars.Should().HaveCount(BAND_COUNT);
        bars.Select(p => p.X0).Should().BeInAscendingOrder("bass is on the left");
        bars.Select(p => p.Y1 - p.Y0).Should().BeInAscendingOrder();
        bars.Select(p => p.Y1).Distinct().Should().ContainSingle("every bar stands on the same baseline");
    }

    [Fact]
    public void Compose_Skyline_OnlyTheTipSlabsFeedTheTrail()
    {
        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Skyline, Input(BusyFeatures()), Flat(0.6f));

        // Assert
        VisualizerPrimitive[] fedBack = list.Items.ToArray().Where(p => p.Layer != VisualizerLayer.Front).ToArray();
        fedBack.Should().HaveCount(BAND_COUNT);
        fedBack.Should().OnlyContain(p => p.Layer == VisualizerLayer.Glow && p.Y1 - p.Y0 < 4f * VisualizerComposer.PX);
    }

    [Fact]
    public void Compose_Skyline_TipSlabOfADyingBand_IsNoTallerThanItsBar()
    {
        // Act: levels so low that every bar is shorter than a full tip slab.
        VisualizerDrawList list = Draw(VisualizerScene.Skyline, Input(BusyFeatures()), Flat(0.02f));

        // Assert
        VisualizerPrimitive[] bars = Bars(list);
        VisualizerPrimitive[] slabs = list.Items.ToArray().Where(p => p.Layer == VisualizerLayer.Glow).ToArray();
        bars.Should().HaveCount(BAND_COUNT);
        slabs.Should().HaveCount(BAND_COUNT);
        for (int band = 0; band < BAND_COUNT; band++)
        {
            float barHeight = bars[band].Y1 - bars[band].Y0;
            barHeight.Should().BeLessThan(VisualizerComposer.PX);
            (slabs[band].Y1 - slabs[band].Y0).Should().BeApproximately(barHeight, TOLERANCE);
        }
    }

    [Fact]
    public void Compose_Skyline_HasNoRotation()
    {
        // Arrange
        VisualizerFrameInput input = Input(BusyFeatures(), spinDelta: 0.05f, aspect: WIDE_ASPECT);

        // Act
        VisualizerDrawList list = Draw(VisualizerScene.Skyline, input, Flat(0.6f));

        // Assert
        list.Feedback.Rotation.Should().Be(0f);
        list.Feedback.ScaleY.Should().Be(1f);
        list.Feedback.TranslateY.Should().BeLessThan(0f, "the trail rises");
        list.Feedback.TranslateX.Should().Be(0f);
    }

    [Theory]
    [InlineData(VisualizerScene.Vortex, VisualizerComposer.VORTEX_TRAIL_GAIN)]
    [InlineData(VisualizerScene.Prism, VisualizerComposer.PRISM_TRAIL_GAIN)]
    [InlineData(VisualizerScene.Skyline, VisualizerComposer.SKYLINE_TRAIL_GAIN)]
    public void Compose_TrailGain_ScalesWithOneMinusRetain(VisualizerScene scene, float sceneGain)
    {
        // Act
        VisualizerDrawList fast = Draw(scene, Input(BusyFeatures(), deltaSeconds: FRAME_SECONDS), Flat(0.5f));
        VisualizerDrawList slow = Draw(scene, Input(BusyFeatures(), deltaSeconds: SLOW_FRAME_SECONDS), Flat(0.5f));

        // Assert: what a frame adds matches what it loses, so the steady trail is as bright at any rate.
        (fast.TrailGain / (1f - fast.Feedback.Retain)).Should().BeApproximately(sceneGain, TOLERANCE);
        (slow.TrailGain / (1f - slow.Feedback.Retain)).Should().BeApproximately(sceneGain, TOLERANCE);
        slow.Feedback.Retain.Should().BeLessThan(fast.Feedback.Retain);
        slow.Feedback.FloorFade.Should().BeGreaterThan(fast.Feedback.FloorFade);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1f, 1f)]
    [InlineData(-0.5f, 0f)]
    [InlineData(2f, 1f)]
    public void Punch_AtAndBeyondTheEnds_IsClamped(float level, float expected)
    {
        // Act / Assert
        VisualizerComposer.Punch(level).Should().Be(expected);
    }

    [Fact]
    public void Punch_MidLevel_IsPushedDown()
    {
        // Act / Assert
        VisualizerComposer.Punch(0.5f).Should().BeApproximately(MathF.Pow(0.5f, 1.8f), TOLERANCE);
    }

    [Fact]
    public void Compose_TooFewBands_Throws()
    {
        // Arrange
        VisualizerDrawList list = new();

        // Act
        Action act = () => VisualizerComposer.Compose(
            VisualizerScene.Vortex,
            Input(Features()),
            new float[BAND_COUNT - 1],
            new float[BAND_COUNT],
            PALETTE,
            list);

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(VisualizerScene.Vortex)]
    [InlineData(VisualizerScene.Prism)]
    [InlineData(VisualizerScene.Skyline)]
    public void Compose_WithFlashLimiter_SnareTrain_CapsFlashAlphaAndRate(VisualizerScene scene)
    {
        // Act
        SnareTrainResult limited = DrawSnareTrain(scene, isLimited: true);
        SnareTrainResult unlimited = DrawSnareTrain(scene, isLimited: false);

        // Assert
        limited.PeakAlpha.Should().BeLessThanOrEqualTo(FlashLimiter.MAX_FLASH_ALPHA + (0.5f / 255f));
        FlashLimiterTests.MaxInAnySecond(limited.FlashTimes).Should().BeLessThanOrEqualTo(FlashLimiter.MAX_FLASHES_PER_SECOND);
        limited.FlashTimes.Should().NotBeEmpty();
        unlimited.PeakAlpha.Should().BeGreaterThan(FlashLimiter.MAX_FLASH_ALPHA, "the train flashes brightly without the limiter");
        FlashLimiterTests.MaxInAnySecond(unlimited.FlashTimes).Should().BeGreaterThanOrEqualTo(SNARES_PER_SECOND);
    }

    [Theory]
    [InlineData(VisualizerScene.Prism)]
    [InlineData(VisualizerScene.Skyline)]
    public void Compose_WithFlashLimiter_PeakHoldThatJumpsOnEverySnare_DrawsNoCaps(VisualizerScene scene)
    {
        // Act
        int limited = CountHotCapFrames(scene, isLimited: true);
        int unlimited = CountHotCapFrames(scene, isLimited: false);

        // Assert
        limited.Should().Be(0);
        unlimited.Should().BeGreaterThan(0, "the raw hold stands above the bars between hits");
    }

    [Fact]
    public void WithCalmFlash_MixesTheFlashTowardsMid_AndKeepsTheRest()
    {
        // Act
        VisualizerPalette calm = PALETTE.WithCalmFlash();

        // Assert
        calm.Flash.Should().Be(VisualizerPalette.Lerp(PALETTE.Flash, PALETTE.Mid, 0.5f));
        (calm.Low, calm.Mid, calm.Hot).Should().Be((PALETTE.Low, PALETTE.Mid, PALETTE.Hot));
    }

    /// <summary>
    /// Five seconds of loud snares at <see cref="SNARES_PER_SECOND"/>, drawn at 60 frames a second. Returns the
    /// brightest flash-coloured shape and the times the flash brightened (a new flash).
    /// </summary>
    private static SnareTrainResult DrawSnareTrain(VisualizerScene scene, bool isLimited)
    {
        const float frameSeconds = 1f / 60f;
        const float pulseDecaySeconds = AudioFeatureExtractor.PULSE_DECAY_MS / 1000f;
        VisualizerPalette palette = isLimited ? PALETTE.WithCalmFlash() : PALETTE;
        uint flashRgb = palette.Flash & 0x00FFFFFF;
        FlashLimiter limiter = new();
        VisualizerDrawList list = new();
        float[] bands = Flat(0.5f);
        List<double> flashTimes = [];
        float peakAlpha = 0f;
        float previous = 0f;
        double lastSnare = double.NegativeInfinity;
        double nextSnare = 0;
        for (int frame = 0; frame < 300; frame++)
        {
            double time = frame * frameSeconds;
            AudioEvents events = default;
            if (time >= nextSnare)
            {
                events = new AudioEvents(0f, 1f, 0f, 0UL);
                lastSnare = time;
                nextSnare += 1.0 / SNARES_PER_SECOND;
            }

            float pulse = (float)Math.Exp(-(time - lastSnare) / pulseDecaySeconds);
            VisualizerFrameInput input = Input(BusyFeatures() with { SnarePulse = pulse }, frameSeconds, events: events);
            if (isLimited)
            {
                input = limiter.Apply(in input, bands);
            }

            ReadOnlySpan<float> drawn = isLimited ? limiter.Bands : bands;
            VisualizerComposer.Compose(scene, in input, drawn, new float[BAND_COUNT], in palette, list);
            float level = 0f;
            foreach (VisualizerPrimitive primitive in list.Items)
            {
                if ((primitive.ColorA & 0x00FFFFFF) == flashRgb)
                {
                    level = Math.Max(level, (primitive.ColorA >> 24) / 255f);
                }
            }

            if (level > previous + FLASH_RISE)
            {
                flashTimes.Add(time);
            }

            peakAlpha = Math.Max(peakAlpha, level);
            previous = level;
        }

        return new SnareTrainResult(peakAlpha, flashTimes);
    }

    /// <summary>
    /// Five seconds of bands that jump to full on every snare and fall back, with a peak hold that jumps with them.
    /// Returns how many frames drew a solid Hot-coloured cap or tick in front of the bars.
    /// </summary>
    private static int CountHotCapFrames(VisualizerScene scene, bool isLimited)
    {
        const float frameSeconds = 1f / 60f;
        VisualizerPalette palette = isLimited ? PALETTE.WithCalmFlash() : PALETTE;
        uint hotRgb = palette.Hot & 0x00FFFFFF;
        FlashLimiter limiter = new();
        VisualizerDrawList list = new();
        float[] hold = Flat(1f);
        int framesWithCaps = 0;
        double lastSnare = 0;
        double nextSnare = 0;
        for (int frame = 0; frame < 300; frame++)
        {
            double time = frame * frameSeconds;
            if (time >= nextSnare)
            {
                lastSnare = time;
                nextSnare += 1.0 / SNARES_PER_SECOND;
            }

            float[] bands = Flat(0.2f + (0.8f * (float)Math.Exp(-(time - lastSnare) / 0.05)));
            VisualizerFrameInput input = Input(BusyFeatures(), frameSeconds);
            ReadOnlySpan<float> drawn = bands;
            ReadOnlySpan<float> peakHold = hold;
            if (isLimited)
            {
                input = limiter.Apply(in input, bands);
                drawn = limiter.Bands;
                peakHold = limiter.PeakHold;
            }

            VisualizerComposer.Compose(scene, in input, drawn, peakHold, in palette, list);
            foreach (VisualizerPrimitive primitive in list.Items)
            {
                if (primitive.Layer == VisualizerLayer.Front
                    && primitive.Fill == VisualizerFill.Solid
                    && (primitive.ColorA & 0x00FFFFFF) == hotRgb)
                {
                    framesWithCaps++;
                    break;
                }
            }
        }

        return framesWithCaps;
    }

    private sealed record SnareTrainResult(float PeakAlpha, List<double> FlashTimes);

    private static AudioFeatures Features() => new(
        Loudness: 0f,
        Intensity: 0f,
        Bass: 0f,
        Mid: 0f,
        Treble: 0f,
        Centroid: 0.5f,
        KickPulse: 0f,
        SnarePulse: 0f,
        HatPulse: 0f,
        Flow: 0,
        Spin: 0,
        FlowDelta: 0f,
        SpinDelta: 0f);

    private static AudioFeatures BusyFeatures() => Features() with
    {
        Loudness = 0.7f,
        Intensity = 0.6f,
        Bass = 0.8f,
        Mid = 0.6f,
        Treble = 0.5f,
        Centroid = 0.4f,
        Spin = 0.5,
    };

    private static AudioEvents BusyEvents() => new(0.9f, 0.6f, 0.4f, 0x0000_F0F0_0F0F_F00FUL);

    private static VisualizerFrameInput Input(
        AudioFeatures features,
        float deltaSeconds = FRAME_SECONDS,
        float spinDelta = 0f,
        AudioEvents events = default,
        float aspect = 1f,
        bool isDetailed = true)
        => new(features, deltaSeconds, features.Loudness * deltaSeconds, spinDelta, events, aspect, isDetailed);

    private static VisualizerDrawList Draw(
        VisualizerScene scene,
        VisualizerFrameInput input,
        float[] bands,
        float[]? peakHold = null)
    {
        VisualizerDrawList list = new();
        VisualizerComposer.Compose(scene, in input, bands, peakHold ?? new float[BAND_COUNT], in PALETTE, list);
        return list;
    }

    private static float[] Flat(float level)
    {
        float[] bands = new float[BAND_COUNT];
        Array.Fill(bands, level);
        return bands;
    }

    private static float[] Slope(float first, float last)
    {
        float[] bands = new float[BAND_COUNT];
        for (int i = 0; i < BAND_COUNT; i++)
        {
            bands[i] = first + ((last - first) * i / (BAND_COUNT - 1));
        }

        return bands;
    }

    private static float Radius(VisualizerDrawList list, int point)
        => MathF.Sqrt((list.Xs[point] * list.Xs[point]) + (list.Ys[point] * list.Ys[point]));

    private static VisualizerPrimitive[] Shapes(VisualizerDrawList list, VisualizerShape shape)
        => list.Items.ToArray().Where(p => p.Shape == shape).ToArray();

    /// <summary>The bars themselves: the gradient rects that end on the baseline, not their reflections.</summary>
    private static VisualizerPrimitive[] Bars(VisualizerDrawList list)
    {
        List<VisualizerPrimitive> bars = [];
        VisualizerPrimitive[] gradients = list.Items.ToArray()
            .Where(p => p.Shape == VisualizerShape.Rect && p.Fill == VisualizerFill.VerticalPair)
            .ToArray();
        float baseline = gradients.Min(p => p.Y1);
        foreach (VisualizerPrimitive primitive in gradients)
        {
            if (primitive.Y1 == baseline)
            {
                bars.Add(primitive);
            }
        }

        return bars.ToArray();
    }
}
