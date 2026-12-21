using System;
using Windows.UI;

namespace Cantus.Client.Models;

/// <summary>
/// The visualizer's colours, taken from the active theme. Each is a 0xAARRGGBB
/// value, not premultiplied, with alpha 255.
/// </summary>
/// <param name="Low">The bass end of the ramp.</param>
/// <param name="Mid">The middle of the ramp.</param>
/// <param name="Hot">The treble end of the ramp and the colour of peaks.</param>
/// <param name="Flash">The colour of one-shot events.</param>
public readonly record struct VisualizerPalette(uint Low, uint Mid, uint Hot, uint Flash)
{
    private const uint WHITE = 0xFFFFFFFF;
    private const uint OPAQUE = 0xFF000000;
    private const float HOT_WHITENING = 0.55f;
    private const float CALM_FLASH_MIX = 0.5f;

    public static VisualizerPalette From(ColorPalette palette) => new(
        Low: ToArgb(palette.SecondaryAccent),
        Mid: ToArgb(palette.PrimaryAccent),
        Hot: Lerp(ToArgb(palette.ActiveLyricColor), WHITE, HOT_WHITENING),
        Flash: ToArgb(palette.TextPrimary));

    /// <summary>
    /// For Reduce flashes: the flash colour mixed halfway to <see cref="Mid"/>, so a flash stands out less from
    /// the picture around it (the theme's text colour is near white on dark themes).
    /// </summary>
    public VisualizerPalette WithCalmFlash() => this with { Flash = Lerp(Flash, Mid, CALM_FLASH_MIX) };

    /// <summary>The ramp colour at <paramref name="t"/>: Low at 0, Mid at 0.5, Hot at 1.</summary>
    public uint Ramp(float t) => t < 0.5f
        ? Lerp(Low, Mid, t * 2)
        : Lerp(Mid, Hot, (t - 0.5f) * 2);

    /// <summary>Mixes every channel, alpha included, from <paramref name="a"/> to <paramref name="b"/>. <paramref name="t"/> is clamped to 0..1.</summary>
    public static uint Lerp(uint a, uint b, float t)
    {
        float amount = Math.Clamp(t, 0, 1);
        return LerpChannel(a, b, amount, 24)
            | LerpChannel(a, b, amount, 16)
            | LerpChannel(a, b, amount, 8)
            | LerpChannel(a, b, amount, 0);
    }

    /// <summary>Replaces the alpha of <paramref name="color"/>. <paramref name="alpha"/> is clamped to 0..1.</summary>
    public static uint WithAlpha(uint color, float alpha)
        => (color & ~OPAQUE) | ((uint)MathF.Round(Math.Clamp(alpha, 0, 1) * 255) << 24);

    private static uint ToArgb(Color color)
        => OPAQUE | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private static uint LerpChannel(uint a, uint b, float t, int shift)
    {
        float from = (a >> shift) & 255;
        float to = (b >> shift) & 255;
        return (uint)MathF.Round(from + (to - from) * t) << shift;
    }
}
