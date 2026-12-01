namespace Cantus.Client.Models;

/// <summary>A scene the visualizer can draw. <see cref="VisualizerStyle.Auto"/> resolves to one of these.</summary>
public enum VisualizerScene
{
    /// <summary>A feedback tunnel around a ring of the spectrum.</summary>
    Vortex,

    /// <summary>An eight-fold kaleidoscope of spectrum arcs.</summary>
    Prism,

    /// <summary>Spectrum bars with rising trails.</summary>
    Skyline,
}
