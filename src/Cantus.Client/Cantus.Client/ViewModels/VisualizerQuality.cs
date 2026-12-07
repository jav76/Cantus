using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// What the visualizer draws at one quality step: the buffer dimensions,
/// MSAA/bloom/color-precision settings, and which scene extras are enabled.
/// </summary>
/// <param name="Tier">The quality step.</param>
/// <param name="Width">Buffer width in pixels.</param>
/// <param name="Height">Buffer height in pixels.</param>
/// <param name="HasBloom">Whether the bloom pass runs.</param>
/// <param name="UseNearestUpscale">Whether the buffer is scaled up without filtering.</param>
/// <param name="IsDetailed">Whether scenes add their optional detail.</param>
/// <param name="DpiScale">Effective display scale applied when sizing the buffer.</param>
/// <param name="SampleCount">MSAA sample count for offscreen GPU rendering.</param>
/// <param name="BloomPasses">Number of separable bloom passes.</param>
/// <param name="UsesLinearF16">Whether half-float linear color buffers are used.</param>
/// <param name="IsHardwareAccelerated">Whether the active surface is GPU-accelerated.</param>
public readonly record struct VisualizerQuality(
    VisualizerTier Tier,
    int Width,
    int Height,
    bool HasBloom,
    bool UseNearestUpscale,
    bool IsDetailed,
    double DpiScale = 1.0,
    int SampleCount = 1,
    int BloomPasses = 0,
    bool UsesLinearF16 = false,
    bool IsHardwareAccelerated = false)
{
    public const int HIGH_PIXELS = 129_600;
    public const int MEDIUM_PIXELS = 57_600;
    public const int LOW_PIXELS = 32_400;

    public const int GPU_HIGH_PIXELS = 2_073_600;
    public const int GPU_MEDIUM_PIXELS = 921_600;
    public const int GPU_LOW_PIXELS = 518_400;

    public const int DESKTOP_GPU_HIGH_PIXELS = 8_294_400;
    public const int DESKTOP_GPU_MEDIUM_PIXELS = 2_073_600;
    public const int DESKTOP_GPU_LOW_PIXELS = 921_600;

    public const double MIN_ASPECT = 0.5;
    public const double MAX_ASPECT = 3.0;
    public const double MIN_DPI_SCALE = 1.0;
    public const double MAX_BROWSER_HIGH_DPI_SCALE = 2.0;
    public const double MAX_DPI_SCALE = 4.0;
    public const int DEFAULT_MAX_TEXTURE_SIZE = 4096;

    private const double DEFAULT_ASPECT = 16.0 / 9.0;
    private const double ASPECT_EPSILON = 1e-6;
    private const int SOFTWARE_STEP = 4;
    private const int EVEN_STEP = 2;
    private const int MIN_SIZE = 16;

    /// <summary>
    /// Returns the software buffer size for an element: the element's aspect ratio
    /// (clamped to <see cref="MIN_ASPECT"/>..<see cref="MAX_ASPECT"/>, 16:9 while the
    /// element has no size) at the tier's software pixel budget, each side a multiple of 4.
    /// </summary>
    public static (int Width, int Height) GetBufferSize(double elementWidth, double elementHeight, VisualizerTier tier)
    {
        bool hasSize = double.IsFinite(elementWidth)
            && double.IsFinite(elementHeight)
            && elementWidth >= 1
            && elementHeight >= 1;
        double aspect = hasSize
            ? Math.Clamp(elementWidth / elementHeight, MIN_ASPECT, MAX_ASPECT)
            : DEFAULT_ASPECT;
        int pixels = GetSoftwarePixels(tier);
        double height = Math.Sqrt(pixels / aspect);
        return (Snap(height * aspect, SOFTWARE_STEP), Snap(height, SOFTWARE_STEP));
    }

    /// <summary>
    /// Returns the HiDPI-aware buffer size for either GPU or software rendering,
    /// clamping browser DPR to <see cref="MAX_BROWSER_HIGH_DPI_SCALE"/> on High tier,
    /// capping by <paramref name="maxTextureSize"/>, and rounding to even dimensions.
    /// </summary>
    public static (int Width, int Height) GetBufferSize(
        double logicalWidth,
        double logicalHeight,
        double dpiScale,
        VisualizerTier tier,
        bool isHardwareAccelerated,
        int maxTextureSize = DEFAULT_MAX_TEXTURE_SIZE,
        bool isBrowser = false)
    {
        int maxDimension = Math.Max(MIN_SIZE, maxTextureSize & ~1);
        if (!isHardwareAccelerated)
        {
            (int swWidth, int swHeight) = GetBufferSize(logicalWidth, logicalHeight, tier);
            return ScaleAndSnap(swWidth, swHeight, maxDimension, SOFTWARE_STEP);
        }

        double effectiveDpi = NormalizeDpiScale(dpiScale, tier, isBrowser);
        int budget = GetGpuPixels(tier, isBrowser);
        bool hasSize = double.IsFinite(logicalWidth)
            && double.IsFinite(logicalHeight)
            && logicalWidth >= 1
            && logicalHeight >= 1;

        if (!hasSize)
        {
            double fallbackHeight = Math.Sqrt(budget / DEFAULT_ASPECT);
            double fallbackWidth = fallbackHeight * DEFAULT_ASPECT;
            return ScaleAndSnap(fallbackWidth, fallbackHeight, maxDimension, EVEN_STEP);
        }

        double rawAspect = logicalWidth / logicalHeight;
        double clampedAspect = Math.Clamp(rawAspect, MIN_ASPECT, MAX_ASPECT);
        double physicalWidth = logicalWidth * effectiveDpi;
        double physicalHeight = logicalHeight * effectiveDpi;

        if (Math.Abs(rawAspect - clampedAspect) > ASPECT_EPSILON)
        {
            double area = physicalWidth * physicalHeight;
            physicalHeight = Math.Sqrt(area / clampedAspect);
            physicalWidth = physicalHeight * clampedAspect;
        }

        double totalPixels = physicalWidth * physicalHeight;
        if (totalPixels > budget)
        {
            double budgetScale = Math.Sqrt(budget / totalPixels);
            physicalWidth *= budgetScale;
            physicalHeight *= budgetScale;
        }

        return ScaleAndSnap(physicalWidth, physicalHeight, maxDimension, EVEN_STEP);
    }

    public static double NormalizeDpiScale(double dpiScale, VisualizerTier tier, bool isBrowser)
    {
        double clamped = double.IsFinite(dpiScale)
            ? Math.Clamp(dpiScale, MIN_DPI_SCALE, MAX_DPI_SCALE)
            : MIN_DPI_SCALE;

        if (isBrowser && tier == VisualizerTier.High)
        {
            return Math.Min(clamped, MAX_BROWSER_HIGH_DPI_SCALE);
        }

        return clamped;
    }

    private static int GetSoftwarePixels(VisualizerTier tier) => tier switch
    {
        VisualizerTier.High => HIGH_PIXELS,
        VisualizerTier.Medium => MEDIUM_PIXELS,
        _ => LOW_PIXELS,
    };

    private static int GetGpuPixels(VisualizerTier tier, bool isBrowser) => isBrowser
        ? tier switch
        {
            VisualizerTier.High => GPU_HIGH_PIXELS,
            VisualizerTier.Medium => GPU_MEDIUM_PIXELS,
            _ => GPU_LOW_PIXELS,
        }
        : tier switch
        {
            VisualizerTier.High => DESKTOP_GPU_HIGH_PIXELS,
            VisualizerTier.Medium => DESKTOP_GPU_MEDIUM_PIXELS,
            _ => DESKTOP_GPU_LOW_PIXELS,
        };

    private static (int Width, int Height) ScaleAndSnap(double width, double height, int maxDimension, int step)
    {
        double longest = Math.Max(width, height);
        if (longest > maxDimension)
        {
            double scale = maxDimension / longest;
            width *= scale;
            height *= scale;
        }

        return (Snap(width, step, maxDimension), Snap(height, step, maxDimension));
    }

    private static int Snap(double size, int step, int maxDimension = int.MaxValue)
    {
        int snapped = (int)Math.Round(size / step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(snapped, MIN_SIZE, maxDimension);
    }
}
