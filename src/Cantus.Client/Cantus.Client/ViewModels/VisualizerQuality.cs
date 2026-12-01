using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// What the visualizer draws at one quality step: the size of its low resolution
/// buffer and which extras are on.
/// </summary>
/// <param name="Tier">The quality step.</param>
/// <param name="Width">Buffer width in pixels.</param>
/// <param name="Height">Buffer height in pixels.</param>
/// <param name="HasBloom">Whether the bloom pass runs.</param>
/// <param name="UseNearestUpscale">Whether the buffer is scaled up without filtering.</param>
/// <param name="IsDetailed">Whether scenes add their optional detail.</param>
public readonly record struct VisualizerQuality(
    VisualizerTier Tier,
    int Width,
    int Height,
    bool HasBloom,
    bool UseNearestUpscale,
    bool IsDetailed)
{
    public const int HIGH_PIXELS = 129_600;
    public const int MEDIUM_PIXELS = 57_600;
    public const int LOW_PIXELS = 32_400;
    public const double MIN_ASPECT = 0.5;
    public const double MAX_ASPECT = 3.0;

    private const double DEFAULT_ASPECT = 16.0 / 9.0;
    private const int SIZE_STEP = 4;
    private const int MIN_SIZE = 16;

    /// <summary>
    /// The buffer for an element of the given size: the element's aspect ratio
    /// (clamped to <see cref="MIN_ASPECT"/>..<see cref="MAX_ASPECT"/>, 16:9 while the
    /// element has no size) at the tier's pixel budget, each side a multiple of 4.
    /// </summary>
    public static (int Width, int Height) GetBufferSize(double elementWidth, double elementHeight, VisualizerTier tier)
    {
        bool hasSize = elementWidth >= 1 && elementHeight >= 1;
        double aspect = hasSize
            ? Math.Clamp(elementWidth / elementHeight, MIN_ASPECT, MAX_ASPECT)
            : DEFAULT_ASPECT;
        int pixels = tier switch
        {
            VisualizerTier.High => HIGH_PIXELS,
            VisualizerTier.Medium => MEDIUM_PIXELS,
            _ => LOW_PIXELS,
        };

        double height = Math.Sqrt(pixels / aspect);
        return (Snap(height * aspect), Snap(height));
    }

    private static int Snap(double size)
        => Math.Max(MIN_SIZE, (int)Math.Round(size / SIZE_STEP, MidpointRounding.AwayFromZero) * SIZE_STEP);
}
