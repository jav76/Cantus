namespace Cantus.Client.Models;

/// <summary>
/// Snapshot of visualizer rendering performance and active surface configuration
/// for diagnostics and adaptive quality telemetry.
/// </summary>
public readonly record struct VisualizerFrameTelemetry(
    VisualizerBackendKind Backend,
    double Fps,
    double MeanFrameMs,
    double P95FrameMs,
    double SubmitMs,
    int RenderWidth,
    int RenderHeight,
    double DpiScale,
    int SampleCount,
    bool UsesLinearF16,
    VisualizerTier Tier,
    long TargetIntervalMs,
    bool IsHardwareAccelerated,
    string FallbackReason)
{
    private const double DEFAULT_DPI_SCALE = 1.0;
    private const int DEFAULT_SAMPLE_COUNT = 1;

    /// <summary>Telemetry before any frame has been presented.</summary>
    public static VisualizerFrameTelemetry Empty { get; } = new(
        VisualizerBackendKind.None,
        Fps: 0,
        MeanFrameMs: 0,
        P95FrameMs: 0,
        SubmitMs: 0,
        RenderWidth: 0,
        RenderHeight: 0,
        DpiScale: DEFAULT_DPI_SCALE,
        SampleCount: DEFAULT_SAMPLE_COUNT,
        UsesLinearF16: false,
        Tier: VisualizerTier.High,
        TargetIntervalMs: 0,
        IsHardwareAccelerated: false,
        FallbackReason: string.Empty);
}
