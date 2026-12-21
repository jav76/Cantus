namespace Cantus.Client.Models;

/// <summary>
/// The active rendering backend reported by the visualizer host surface.
/// </summary>
public enum VisualizerBackendKind
{
    None,
    SkiaOpenGL,
    SkiaMetal,
    SkiaSoftware,
    WebGL2,
    Canvas2D,
}

public static class VisualizerBackendKindExtensions
{
    public static string GetDisplayName(this VisualizerBackendKind backend) => backend switch
    {
        VisualizerBackendKind.None => "None",
        VisualizerBackendKind.SkiaOpenGL => "Skia OpenGL",
        VisualizerBackendKind.SkiaMetal => "Skia Metal",
        VisualizerBackendKind.SkiaSoftware => "Skia Software",
        VisualizerBackendKind.WebGL2 => "WebGL2",
        VisualizerBackendKind.Canvas2D => "Canvas 2D",
        _ => backend.ToString(),
    };
}
