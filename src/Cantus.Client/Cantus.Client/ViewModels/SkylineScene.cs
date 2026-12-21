using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// The classic bars: 48 gradient bars from bass on the left to treble on the right, each
/// with a falling peak cap and a faint reflection. Only the bar tips feed the trail,
/// which rises with loudness.
/// </summary>
internal static class SkylineScene
{
    internal const float BASELINE = 0.28f;

    private const float TRAIL_SECONDS = 0.35f;
    private const float SPAN_FILL = 0.86f;
    private const float BAR_INSET = 0.15f;
    private const float BAR_FILL = 0.70f;
    private const float EDGE_BANDS = 4f;
    private const float EDGE_MIN_ALPHA = 0.4f;
    private const float BAR_BASE_ALPHA = 0.25f;
    private const float BAR_LEVEL_ALPHA = 0.75f;
    private const float BAR_FOOT_ALPHA = 0.55f;
    private const float TIP_HOT_MIX = 0.5f;
    private const float TIP_HEIGHT = 3f * VisualizerComposer.PX;
    private const float REFLECTION_GAP = 2f * VisualizerComposer.PX;
    private const float REFLECTION_HEIGHT = 0.45f;
    private const float REFLECTION_ALPHA = 0.3f;
    private const float CAP_MARGIN = 0.01f;
    private const float CAP_HEIGHT = 2f * VisualizerComposer.PX;
    private const float CAP_ALPHA = 0.9f;
    private const float STAMP_HEIGHT = 3f * VisualizerComposer.PX;
    private const float KICK_LINE_HEIGHT = 2f * VisualizerComposer.PX;
    private const float KICK_GLOW_HEIGHT = 1.5f * VisualizerComposer.PX;
    private const float WIDEN_BASS = 0.10f;
    private const float RISE_LOUDNESS = 0.36f;
    private const float RISE_KICK = 0.50f;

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
        float halfWidth = Math.Max(1f, input.Aspect);
        float halfHeight = Math.Max(1f, 1f / input.Aspect);
        float baseY = BASELINE * halfHeight;
        float span = SPAN_FILL * 2f * halfWidth;
        float pitch = span / VisualizerComposer.BAND_COUNT;
        float left = -span / 2f;
        float maxHeight = halfHeight;

        for (int band = 0; band < VisualizerComposer.BAND_COUNT; band++)
        {
            float level = bands[band];
            float x0 = left + (band * pitch) + (BAR_INSET * pitch);
            float x1 = x0 + (BAR_FILL * pitch);
            float edge = Math.Clamp(Math.Min(band, VisualizerComposer.BAND_COUNT - 1 - band) / EDGE_BANDS, 0f, 1f);
            float edgeAlpha = EDGE_MIN_ALPHA + ((1f - EDGE_MIN_ALPHA) * edge);
            float top = baseY - (maxHeight * VisualizerComposer.Punch(level));
            uint ramp = palette.Ramp(band / (float)(VisualizerComposer.BAND_COUNT - 1));

            if (level > 0f)
            {
                float alpha = gain * edgeAlpha * (BAR_BASE_ALPHA + (BAR_LEVEL_ALPHA * level));
                AddBar(target, x0, x1, top, baseY, ramp, palette.Hot, alpha);
            }

            float hold = peakHold[band];
            if (hold > level + CAP_MARGIN
                && VisualizerComposer.TryShade(palette.Hot, CAP_ALPHA * edgeAlpha, out uint capColor))
            {
                float capY = baseY - (maxHeight * VisualizerComposer.Punch(hold));
                AddRect(target, VisualizerLayer.Front, x0, capY - CAP_HEIGHT, x1, capY, capColor);
            }

            float stamp = StampStrength(events, band, input.FlashAlpha) * edgeAlpha;
            if (VisualizerComposer.TryShade(palette.Flash, stamp, out uint stampColor))
            {
                AddRect(target, VisualizerLayer.Trail, x0, top - STAMP_HEIGHT, x1, top, stampColor);
            }
        }

        if (VisualizerComposer.TryShade(palette.Hot, events.KickStrength, out uint kickColor))
        {
            AddRect(target, VisualizerLayer.Trail, left, baseY - KICK_LINE_HEIGHT, -left, baseY, kickColor);
        }

        if (VisualizerComposer.TryShade(palette.Mid, features.KickPulse, out uint glowColor))
        {
            AddRect(target, VisualizerLayer.Front, left, baseY, -left, baseY + KICK_GLOW_HEIGHT, glowColor);
        }

        float riseRate = (RISE_LOUDNESS * features.Loudness) + (RISE_KICK * features.KickPulse);
        float rise = riseRate * halfHeight * deltaSeconds;
        return FeedbackTransform.Identity with
        {
            PivotY = baseY,
            ScaleX = MathF.Exp(WIDEN_BASS * features.Bass * deltaSeconds),
            TranslateY = -rise,
            Retain = VisualizerComposer.Retain(deltaSeconds, TRAIL_SECONDS),
        };
    }

    /// <summary>How bright the stamp on a band's tip is: its own peak, or a snare or hi-hat that covers it.</summary>
    private static float StampStrength(AudioEvents events, int band, float peakStrength)
    {
        float strength = VisualizerComposer.HasBit(events.PeakRisenMask, band) ? peakStrength : 0f;
        if (band >= AudioFeatureExtractor.SNARE_FIRST && band <= AudioFeatureExtractor.SNARE_LAST)
        {
            strength = Math.Max(strength, events.SnareStrength);
        }
        else if (band >= AudioFeatureExtractor.HAT_FIRST)
        {
            strength = Math.Max(strength, events.HatStrength);
        }

        return strength;
    }

    private static void AddBar(
        VisualizerDrawList target,
        float x0,
        float x1,
        float top,
        float baseY,
        uint ramp,
        uint hot,
        float alpha)
    {
        uint tip = VisualizerPalette.Lerp(ramp, hot, TIP_HOT_MIX);
        if (!VisualizerComposer.TryShade(tip, alpha, out uint tipColor))
        {
            return;
        }

        target.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Rect,
            Fill = VisualizerFill.VerticalPair,
            Layer = VisualizerLayer.Front,
            X0 = x0,
            Y0 = top,
            X1 = x1,
            Y1 = baseY,
            ColorA = tipColor,
            ColorB = VisualizerPalette.WithAlpha(ramp, BAR_FOOT_ALPHA * alpha),
        });

        // Only this slab feeds the trail: whole bars would flood the buffer. It is never taller
        // than its bar, so a band that is dying away shrinks to nothing instead of leaving a dash.
        AddRect(target, VisualizerLayer.Glow, x0, top, x1, Math.Min(top + TIP_HEIGHT, baseY), tipColor);

        float reflectionTop = baseY + REFLECTION_GAP;
        target.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Rect,
            Fill = VisualizerFill.VerticalPair,
            Layer = VisualizerLayer.Front,
            X0 = x0,
            Y0 = reflectionTop,
            X1 = x1,
            Y1 = reflectionTop + (REFLECTION_HEIGHT * (baseY - top)),
            ColorA = VisualizerPalette.WithAlpha(ramp, REFLECTION_ALPHA * alpha),
            ColorB = VisualizerPalette.WithAlpha(ramp, 0f),
        });
    }

    private static void AddRect(
        VisualizerDrawList target,
        VisualizerLayer layer,
        float x0,
        float y0,
        float x1,
        float y1,
        uint color)
    {
        target.Add(new VisualizerPrimitive
        {
            Shape = VisualizerShape.Rect,
            Fill = VisualizerFill.Solid,
            Layer = layer,
            X0 = x0,
            Y0 = y0,
            X1 = x1,
            Y1 = y1,
            ColorA = color,
        });
    }
}
