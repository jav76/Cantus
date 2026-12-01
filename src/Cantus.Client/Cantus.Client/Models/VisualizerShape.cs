namespace Cantus.Client.Models;

/// <summary>The geometry of one visualizer primitive.</summary>
public enum VisualizerShape
{
    /// <summary>A filled rectangle between two corners.</summary>
    Rect,

    /// <summary>A filled disc.</summary>
    Circle,

    /// <summary>A stroked circle.</summary>
    Ring,

    /// <summary>A stroked arc, optionally repeated around its centre.</summary>
    Arc,

    /// <summary>A stroked polyline through points of the draw list.</summary>
    Path,
}
