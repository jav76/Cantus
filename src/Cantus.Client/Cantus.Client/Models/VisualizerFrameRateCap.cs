namespace Cantus.Client.Models;

/// <summary>
/// The frame-rate target or cap applied to the visualizer render loop.
/// </summary>
public enum VisualizerFrameRateCap
{
    Auto,
    Fps30,
    Fps60,
    Vsync,
}

public static class VisualizerFrameRateCapExtensions
{
    public static string GetDisplayName(this VisualizerFrameRateCap cap) => cap switch
    {
        VisualizerFrameRateCap.Auto => "Auto",
        VisualizerFrameRateCap.Fps30 => "30 fps",
        VisualizerFrameRateCap.Fps60 => "60 fps",
        VisualizerFrameRateCap.Vsync => "Vsync",
        _ => cap.ToString(),
    };
}
