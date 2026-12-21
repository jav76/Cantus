using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// The flagship scene: a glowing bass core, whose heart flashes on kicks, inside a mirrored
/// ring of the spectrum, bass at 6 o'clock and treble at 12. The trail zooms outward with loudness and turns with
/// the bass to treble balance, so kicks leave shock rings and peaks leave sparks.
/// </summary>
internal static class VortexScene
{
    internal const int RING_POINTS = 2 * VisualizerComposer.BAND_COUNT;
    internal const int FIRST_SPARK_BAND = 24;
    internal const float BASE_RADIUS = 0.18f;
    internal const float BAND_REACH = 0.42f;

    private const float TRAIL_SECONDS = 0.70f;
    private const float ZOOM_LOUDNESS = 0.6f;
    private const float ZOOM_BASS = 1.2f;
    private const float ZOOM_KICK = 2.4f;
    private const float SPIN_RATE = 1.0f;
    private const float RADIUS_BASS = 0.14f;
    private const float RADIUS_KICK = 0.05f;
    private const float CORE_RADIUS = 0.05f;
    private const float CORE_BASS = 0.22f;
    private const float CORE_EXPONENT = 1.5f;
    private const float HEART_SCALE = 0.5f;
    private const float HEART_BASS = 0.5f;
    private const float RING_STROKE = 1.5f * VisualizerComposer.PX;
    private const float RING_STROKE_LOUDNESS = 3f * VisualizerComposer.PX;
    private const float RING_ALPHA_LOUDNESS = 2.2f;
    private const float SNARE_FLASH_STROKE = 2f * VisualizerComposer.PX;
    private const float SNARE_FLASH_ALPHA = 0.8f;
    private const float SNARE_STAMP_STROKE = 2.5f * VisualizerComposer.PX;
    private const float KICK_RING_STROKE = 5f * VisualizerComposer.PX;
    private const float SPARK_RADIUS = 1.5f * VisualizerComposer.PX;
    private const float SPARK_OFFSET = 0.02f;
    private const uint OPAQUE_WHITE = 0xFFFFFFFF;

    internal static FeedbackTransform Build(
        in VisualizerFrameInput input,
        ReadOnlySpan<float> bands,
        in VisualizerPalette palette,
        float gain,
        VisualizerDrawList target)
    {
        AudioFeatures features = input.Features;
        AudioEvents events = input.Events;
        float deltaSeconds = input.DeltaSeconds;
        float loudness = features.Loudness;
        float bass = features.Bass;
        float kick = features.KickPulse;
        float baseRadius = BASE_RADIUS + (RADIUS_BASS * bass * bass) + (RADIUS_KICK * kick);

        // The core is not fed back: its glow would pile up in the trail and wash the whole picture out.
        float coreAlpha = gain * MathF.Pow(bass, CORE_EXPONENT);
        float coreRadius = CORE_RADIUS + (CORE_BASS * bass);
        if (VisualizerComposer.TryShade(palette.Low, coreAlpha, out uint coreColor))
        {
            AddCore(target, coreRadius, coreColor);
        }

        float heartAlpha = Math.Min(1f, gain * ((HEART_BASS * MathF.Pow(bass, CORE_EXPONENT)) + kick));
        if (VisualizerComposer.TryShade(palette.Hot, heartAlpha, out uint heartColor))
        {
            AddCore(target, HEART_SCALE * coreRadius, heartColor);
        }

        // With a sweep ramp the colour only carries the alpha; the hues come from the list's ramp.
        bool hasRing = VisualizerComposer.TryShade(
            OPAQUE_WHITE,
            gain * Math.Min(1f, RING_ALPHA_LOUDNESS * loudness),
            out uint ringColor);
        bool hasFlash = VisualizerComposer.TryShade(
            palette.Flash,
            SNARE_FLASH_ALPHA * features.SnarePulse,
            out uint flashColor);
        bool hasStamp = VisualizerComposer.TryShade(palette.Flash, events.SnareStrength, out uint stampColor);
        if (hasRing || hasFlash || hasStamp)
        {
            int pointStart = AddRingPoints(bands, baseRadius, target);
            if (hasRing)
            {
                float stroke = RING_STROKE + (RING_STROKE_LOUDNESS * loudness);
                AddRingPath(target, pointStart, VisualizerFill.SweepRamp, VisualizerLayer.Glow, ringColor, stroke);
            }

            if (hasFlash)
            {
                AddRingPath(
                    target,
                    pointStart,
                    VisualizerFill.Solid,
                    VisualizerLayer.Front,
                    flashColor,
                    SNARE_FLASH_STROKE);
            }

            if (hasStamp)
            {
                AddRingPath(
                    target,
                    pointStart,
                    VisualizerFill.Solid,
                    VisualizerLayer.Trail,
                    stampColor,
                    SNARE_STAMP_STROKE);
            }
        }

        if (VisualizerComposer.TryShade(palette.Hot, events.KickStrength, out uint kickColor))
        {
            target.Add(new VisualizerPrimitive
            {
                Shape = VisualizerShape.Ring,
                Fill = VisualizerFill.Solid,
                Layer = VisualizerLayer.Trail,
                X1 = baseRadius,
                Size = KICK_RING_STROKE,
                ColorA = kickColor,
            });
        }

        if (VisualizerComposer.TryShade(palette.Hot, input.FlashAlpha, out uint sparkColor))
        {
            AddSparks(events, bands, baseRadius, sparkColor, target);
        }

        float zoomRate = (ZOOM_LOUDNESS * loudness) + (ZOOM_BASS * bass * bass) + (ZOOM_KICK * kick);
        float zoom = MathF.Exp(zoomRate * deltaSeconds);
        return FeedbackTransform.Identity with
        {
            ScaleX = zoom,
            ScaleY = zoom,
            Rotation = SPIN_RATE * input.SpinDelta,
            Retain = VisualizerComposer.Retain(deltaSeconds, TRAIL_SECONDS),
        };
    }

    private static void AddCore(VisualizerDrawList target, float radius, uint color)
    {
        target.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Circle,
            Fill = VisualizerFill.RadialFade,
            Layer = VisualizerLayer.Front,
            X1 = radius,
            ColorA = color,
        });
    }

    /// <summary>The angle of a band on the right half: bass at the bottom, treble at the top.</summary>
    internal static float BandAngle(int band)
        => (MathF.PI / 2f) - (MathF.PI * (band + 0.5f) / VisualizerComposer.BAND_COUNT);

    /// <summary>The right half from bass up to treble, then the left half back down, mirrored in x.</summary>
    private static int AddRingPoints(ReadOnlySpan<float> bands, float baseRadius, VisualizerDrawList target)
    {
        int pointStart = target.Xs.Length;
        for (int k = 0; k < RING_POINTS; k++)
        {
            bool isRightHalf = k < VisualizerComposer.BAND_COUNT;
            int band = isRightHalf ? k : RING_POINTS - 1 - k;
            float angle = BandAngle(band);
            float radius = baseRadius + (BAND_REACH * VisualizerComposer.Punch(bands[band]));
            float x = radius * MathF.Cos(angle);
            target.AddPoint(isRightHalf ? x : -x, radius * MathF.Sin(angle));
        }

        return pointStart;
    }

    private static void AddRingPath(
        VisualizerDrawList target,
        int pointStart,
        VisualizerFill fill,
        VisualizerLayer layer,
        uint color,
        float stroke)
    {
        target.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Path,
            Fill = fill,
            Layer = layer,
            Size = stroke,
            ColorA = color,
            PointStart = pointStart,
            PointCount = RING_POINTS,
            IsClosed = true,
        });
    }

    /// <summary>
    /// A dot just outside the ring for every upper band that reached its recent peak, and
    /// for the top bands on a hi-hat. Each sits at its band's own angle, on both sides.
    /// </summary>
    private static void AddSparks(
        AudioEvents events,
        ReadOnlySpan<float> bands,
        float baseRadius,
        uint color,
        VisualizerDrawList target)
    {
        bool hasHat = events.HatStrength > 0f;
        if (events.PeakRisenMask == 0UL && !hasHat)
        {
            return;
        }

        for (int band = FIRST_SPARK_BAND; band < VisualizerComposer.BAND_COUNT; band++)
        {
            bool isSparking = VisualizerComposer.HasBit(events.PeakRisenMask, band)
                || (hasHat && band >= AudioFeatureExtractor.HAT_FIRST);
            if (!isSparking)
            {
                continue;
            }

            float angle = BandAngle(band);
            float radius = baseRadius + (BAND_REACH * VisualizerComposer.Punch(bands[band])) + SPARK_OFFSET;
            float x = radius * MathF.Cos(angle);
            float y = radius * MathF.Sin(angle);
            AddSpark(target, x, y, color);
            AddSpark(target, -x, y, color);
        }
    }

    private static void AddSpark(VisualizerDrawList target, float x, float y, uint color)
    {
        target.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Circle,
            Fill = VisualizerFill.Solid,
            Layer = VisualizerLayer.Trail,
            X0 = x,
            Y0 = y,
            X1 = SPARK_RADIUS,
            ColorA = color,
        });
    }
}
