namespace Cantus.Client.Models;

/// <summary>
/// The visualizer style a listener picks, listed in the order the style button cycles.
/// <see cref="Auto"/> lets the music choose between the scenes.
/// </summary>
public enum VisualizerStyle
{
    Auto,
    Vortex,
    Prism,
    Skyline,
}

public static class VisualizerStyleExtensions
{
    public static string GetDisplayName(this VisualizerStyle style) => style switch
    {
        VisualizerStyle.Auto => "Auto",
        VisualizerStyle.Vortex => "Vortex",
        VisualizerStyle.Prism => "Prism",
        VisualizerStyle.Skyline => "Skyline",
        _ => style.ToString(),
    };
}
