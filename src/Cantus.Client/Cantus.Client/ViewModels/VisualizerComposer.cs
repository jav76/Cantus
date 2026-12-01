using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Turns one tick of audio features into the shapes of a visualizer frame. It is pure:
/// the same inputs give the same draw list, and it has no clock, counter or random
/// generator, so nothing can move unless the audio made it. With every feature at zero
/// the list is empty and the feedback leaves the old trail in place, only fading it.
/// </summary>
/// <remarks>
/// Scene units: origin at the buffer centre, y down, 1 unit = half the shorter side.
/// </remarks>
public static class VisualizerComposer
{
    /// <summary>One pixel of a 270-line buffer, in scene units.</summary>
    public const float PX = 1f / 135f;

    /// <summary>
    /// Alpha removed from the trail per second on top of its exponential fade, so it reaches exactly zero.
    /// </summary>
    public const float FLOOR_FADE_PER_SECOND = 0.30f;

    public const float VORTEX_TRAIL_GAIN = 4.0f;
    public const float PRISM_TRAIL_GAIN = 0.6f;
    public const float SKYLINE_TRAIL_GAIN = 2.0f;

    internal const int BAND_COUNT = AudioFeatureExtractor.BAND_COUNT;

    private const float PUNCH_EXPONENT = 1.8f;
    private const float MIN_FLOOR_FADE = 1f / 255f;
    private const float BASE_GAIN = 0.6f;
    private const float INTENSITY_GAIN = 0.4f;
    private const float CENTROID_CENTRE = 0.5f;
    private const float RAMP_SHIFT = 0.6f;
    private const float BLOOM_BASE = 0.35f;
    private const float BLOOM_KICK = 0.4f;

    /// <summary>
    /// Spreads a level so quiet bands stay small and loud ones stand out: level^1.8, clamped to 0..1.
    /// </summary>
    public static float Punch(float level) => MathF.Pow(Math.Clamp(level, 0f, 1f), PUNCH_EXPONENT);

    /// <summary>Replaces everything in <paramref name="target"/> with the frame for these inputs.</summary>
    /// <param name="scene">The scene to draw.</param>
    /// <param name="input">Features, events and frame timing.</param>
    /// <param name="bands">The 48 normalised bands.</param>
    /// <param name="peakHold">The 48 falling peak caps.</param>
    /// <param name="palette">The theme colours.</param>
    /// <param name="target">The list to fill.</param>
    public static void Compose(
        VisualizerScene scene,
        in VisualizerFrameInput input,
        ReadOnlySpan<float> bands,
        ReadOnlySpan<float> peakHold,
        in VisualizerPalette palette,
        VisualizerDrawList target)
    {
        if (bands.Length < BAND_COUNT || peakHold.Length < BAND_COUNT)
        {
            throw new ArgumentException($"A frame holds {BAND_COUNT} bands.", nameof(bands));
        }

        target.Clear();
        AudioFeatures features = input.Features;
        float shift = (features.Centroid - CENTROID_CENTRE) * RAMP_SHIFT;
        target.RampLow = shift >= 0f ? VisualizerPalette.Lerp(palette.Low, palette.Mid, shift) : palette.Low;
        target.RampMid = shift >= 0f
            ? VisualizerPalette.Lerp(palette.Mid, palette.Hot, shift)
            : VisualizerPalette.Lerp(palette.Mid, palette.Low, -shift);
        target.RampHot = palette.Hot;

        float gain = BASE_GAIN + (INTENSITY_GAIN * features.Intensity);
        float trailGain;
        FeedbackTransform feedback;
        switch (scene)
        {
            case VisualizerScene.Vortex:
                feedback = VortexScene.Build(in input, bands, in palette, gain, target);
                trailGain = VORTEX_TRAIL_GAIN;
                break;
            case VisualizerScene.Prism:
                feedback = PrismScene.Build(in input, bands, peakHold, in palette, gain, target);
                trailGain = PRISM_TRAIL_GAIN;
                break;
            case VisualizerScene.Skyline:
                feedback = SkylineScene.Build(in input, bands, peakHold, in palette, gain, target);
                trailGain = SKYLINE_TRAIL_GAIN;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scene), scene, "Unknown visualizer scene.");
        }

        target.Feedback = feedback with
        {
            FloorFade = Math.Max(MIN_FLOOR_FADE, FLOOR_FADE_PER_SECOND * input.DeltaSeconds),
        };

        // Scaling by what the trail loses per frame keeps its steady brightness the same at any frame rate.
        target.TrailGain = trailGain * (1f - feedback.Retain);
        target.BloomStrength = BLOOM_BASE + (BLOOM_KICK * features.KickPulse);
    }

    /// <summary>
    /// The colour at <paramref name="alpha"/>, or false when that alpha rounds to nothing:
    /// such shapes are left out, which is what keeps a silent frame empty.
    /// </summary>
    internal static bool TryShade(uint color, float alpha, out uint shaded)
    {
        shaded = VisualizerPalette.WithAlpha(color, alpha);
        return shaded >> 24 != 0;
    }

    /// <summary>How much of the trail's alpha survives a frame of <paramref name="deltaSeconds"/>.</summary>
    internal static float Retain(float deltaSeconds, float trailSeconds) => MathF.Exp(-deltaSeconds / trailSeconds);

    internal static bool HasBit(ulong mask, int band) => (mask & (1UL << band)) != 0;
}
