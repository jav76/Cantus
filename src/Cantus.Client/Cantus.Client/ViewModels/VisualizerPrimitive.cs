using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// One shape of a visualizer frame, in scene units: origin at the centre, y down,
/// 1 unit = half the shorter side. Plain fields so a frame is built without allocating.
/// </summary>
public struct VisualizerPrimitive
{
    public VisualizerShape Shape;
    public VisualizerFill Fill;
    public VisualizerLayer Layer;

    /// <summary>Rect: one corner. Circle, Ring, Arc: the centre.</summary>
    public float X0;

    /// <summary>Rect: one corner. Circle, Ring, Arc: the centre.</summary>
    public float Y0;

    /// <summary>Rect: the opposite corner. Circle, Ring, Arc: the radius.</summary>
    public float X1;

    /// <summary>Rect: the opposite corner. Unused by the other shapes.</summary>
    public float Y1;

    /// <summary>Stroke width (Ring, Arc, Path).</summary>
    public float Size;

    /// <summary>Arc: the start angle in radians.</summary>
    public float Start;

    /// <summary>Arc: the sweep in radians.</summary>
    public float Sweep;

    /// <summary>Arc: the number of copies, spaced 2*pi/Repeat apart.</summary>
    public int Repeat;

    /// <summary>The main colour, 0xAARRGGBB, not premultiplied.</summary>
    public uint ColorA;

    /// <summary>The second colour of a <see cref="VisualizerFill.VerticalPair"/>.</summary>
    public uint ColorB;

    /// <summary>Path: the index of its first point in the draw list.</summary>
    public int PointStart;

    /// <summary>Path: how many points it has.</summary>
    public int PointCount;

    /// <summary>Path: whether the last point joins the first.</summary>
    public bool IsClosed;
}
