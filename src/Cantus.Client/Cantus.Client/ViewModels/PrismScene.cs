using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// An eight-fold kaleidoscope: every band is an arc at its own radius (bass at the hub,
/// treble at the rim), repeated in eight sectors and widening with its level, with dark
/// gaps left between the sectors. The whole figure turns with the bass to treble balance.
/// </summary>
internal static class PrismScene
{
    internal const int FOLDS = 8;
    internal const int SNARE_RING_BAND = 28;
    internal const float HUB_RADIUS = 0.10f;
    internal const float RADIUS_SPAN = 0.64f;

    private const float TRAIL_SECONDS = 0.30f;
    private const float ZOOM_LOUDNESS = 0.25f;
    private const float ZOOM_KICK = 0.8f;
    private const float FEEDBACK_SPIN_RATE = -0.5f;
    private const float ANGLE_PER_SPIN = 0.8f;
    private const float SECTOR = MathF.PI / 4f;
    private const float SECTOR_FILL = 0.92f;
    private const float STROKE_FILL = 0.8f;
    private const float ARC_STROKE = STROKE_FILL * RADIUS_SPAN / VisualizerComposer.BAND_COUNT;
    private const float ARC_BASE_ALPHA = 0.15f;
    private const float ARC_LEVEL_ALPHA = 0.85f;
    private const float ARC_ALPHA_EXPONENT = 1.5f;
    private const float HOLD_MARGIN = 0.01f;
    private const float HOLD_TICK_LENGTH = 2f * VisualizerComposer.PX;
    private const float HOLD_TICK_ALPHA = 0.6f;
    private const float KICK_HUB_RADIUS = 0.14f;
    private const float SNARE_RING_STROKE = 2f * VisualizerComposer.PX;
    private const float SNARE_RING_ALPHA = 0.7f;
    private const float HAT_RIM_RADIUS = 0.78f;
    private const float HAT_RIM_STROKE = 1.5f * VisualizerComposer.PX;

    internal static FeedbackTransform Build(
        in VisualizerFrameInput input,
        ReadOnlySpan<float> bands,
        ReadOnlySpan<float> peakHold,
        in VisualizerPalette palette,
        float gain,
        VisualizerDrawList target)
    {
        AudioFeatures features = input.Features;
        AudioEvents events = input.Events;
        float deltaSeconds = input.DeltaSeconds;
        float angle = ANGLE_PER_SPIN * (float)features.Spin;

        for (int band = 0; band < VisualizerComposer.BAND_COUNT; band++)
        {
            float level = bands[band];
            float radius = BandRadius(band);
            float alpha = gain * (ARC_BASE_ALPHA + (ARC_LEVEL_ALPHA * MathF.Pow(level, ARC_ALPHA_EXPONENT)));
            if (level > 0f && VisualizerComposer.TryShade(palette.Ramp(BandPosition(band)), alpha, out uint arcColor))
            {
                float sweep = SECTOR_FILL * SECTOR * VisualizerComposer.Punch(level);
                AddArcs(target, VisualizerLayer.Glow, radius, angle - (sweep / 2f), sweep, arcColor);
            }

            float hold = peakHold[band];
            if (input.IsDetailed
                && hold > level + HOLD_MARGIN
                && VisualizerComposer.TryShade(palette.Hot, HOLD_TICK_ALPHA * hold, out uint tickColor))
            {
                float heldSweep = SECTOR_FILL * SECTOR * VisualizerComposer.Punch(hold);
                float tick = HOLD_TICK_LENGTH / radius;
                AddArcs(target, VisualizerLayer.Front, radius, angle - (heldSweep / 2f), tick, tickColor);
                AddArcs(target, VisualizerLayer.Front, radius, angle + (heldSweep / 2f) - tick, tick, tickColor);
            }
        }

        if (VisualizerComposer.TryShade(palette.Hot, events.KickStrength, out uint hubColor))
        {
            target.Add(new VisualizerPrimitive
            {
                Shape = VisualizerShape.Circle,
                Fill = VisualizerFill.RadialFade,
                Layer = VisualizerLayer.Trail,
                X1 = KICK_HUB_RADIUS,
                ColorA = hubColor,
            });
        }

        if (VisualizerComposer.TryShade(palette.Flash, SNARE_RING_ALPHA * events.SnareStrength, out uint snareColor))
        {
            AddRing(target, BandRadius(SNARE_RING_BAND), SNARE_RING_STROKE, snareColor);
        }

        if (VisualizerComposer.TryShade(palette.Hot, events.HatStrength, out uint hatColor))
        {
            AddRing(target, HAT_RIM_RADIUS, HAT_RIM_STROKE, hatColor);
        }

        float zoom = MathF.Exp(((ZOOM_LOUDNESS * features.Loudness) + (ZOOM_KICK * features.KickPulse)) * deltaSeconds);
        return FeedbackTransform.Identity with
        {
            ScaleX = zoom,
            ScaleY = zoom,
            Rotation = FEEDBACK_SPIN_RATE * input.SpinDelta,
            Retain = VisualizerComposer.Retain(deltaSeconds, TRAIL_SECONDS),
        };
    }

    /// <summary>The radius of a band's arc: bass at the hub, treble at the rim.</summary>
    internal static float BandRadius(int band) => HUB_RADIUS + (RADIUS_SPAN * BandPosition(band));

    private static float BandPosition(int band) => band / (float)(VisualizerComposer.BAND_COUNT - 1);

    private static void AddArcs(
        VisualizerDrawList target,
        VisualizerLayer layer,
        float radius,
        float start,
        float sweep,
        uint color)
    {
        target.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Arc,
            Fill = VisualizerFill.Solid,
            Layer = layer,
            X1 = radius,
            Size = ARC_STROKE,
            Start = start,
            Sweep = sweep,
            Repeat = FOLDS,
            ColorA = color,
        });
    }

    private static void AddRing(VisualizerDrawList target, float radius, float stroke, uint color)
    {
        target.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Ring,
            Fill = VisualizerFill.Solid,
            Layer = VisualizerLayer.Trail,
            X1 = radius,
            Size = stroke,
            ColorA = color,
        });
    }
}
