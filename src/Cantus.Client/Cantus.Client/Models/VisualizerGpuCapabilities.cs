namespace Cantus.Client.Models;

/// <summary>
/// Platform-neutral description of the visualizer surface's graphics capabilities.
/// </summary>
public readonly record struct VisualizerGpuCapabilities(
    VisualizerBackendKind Backend,
    bool IsHardwareAccelerated,
    int MaxTextureSize,
    int MaxSampleCount,
    bool SupportsFloat16,
    string DeviceName,
    string FallbackReason)
{
    public const int DEFAULT_SOFTWARE_MAX_TEXTURE_SIZE = 4096;
    private const int SOFTWARE_SAMPLE_COUNT = 1;

    /// <summary>Capabilities before any surface has reported in.</summary>
    public static VisualizerGpuCapabilities Unknown { get; } = new(
        VisualizerBackendKind.None,
        IsHardwareAccelerated: false,
        MaxTextureSize: 0,
        MaxSampleCount: SOFTWARE_SAMPLE_COUNT,
        SupportsFloat16: false,
        DeviceName: string.Empty,
        FallbackReason: string.Empty);

    /// <summary>Creates capabilities representing a software rendering surface.</summary>
    public static VisualizerGpuCapabilities Software(
        VisualizerBackendKind backend = VisualizerBackendKind.SkiaSoftware,
        string? deviceName = null,
        string? fallbackReason = null,
        int maxTextureSize = DEFAULT_SOFTWARE_MAX_TEXTURE_SIZE)
        => new(
            backend,
            IsHardwareAccelerated: false,
            MaxTextureSize: maxTextureSize,
            MaxSampleCount: SOFTWARE_SAMPLE_COUNT,
            SupportsFloat16: false,
            DeviceName: deviceName ?? "Software",
            FallbackReason: fallbackReason ?? string.Empty);
}
