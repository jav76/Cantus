namespace Cantus.Client.Models;

/// <summary>
/// Whether the visualizer uses GPU hardware acceleration automatically, forces it on,
/// or forces the software renderer.
/// </summary>
public enum VisualizerRenderMode
{
    Auto,
    Hardware,
    Software,
}

public static class VisualizerRenderModeExtensions
{
    public static string GetDisplayName(this VisualizerRenderMode mode) => mode switch
    {
        VisualizerRenderMode.Auto => "Auto",
        VisualizerRenderMode.Hardware => "Hardware",
        VisualizerRenderMode.Software => "Software",
        _ => mode.ToString(),
    };
}
