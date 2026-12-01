namespace Cantus.Client.Models;

/// <summary>How a visualizer primitive is coloured.</summary>
public enum VisualizerFill
{
    /// <summary>The first colour throughout.</summary>
    Solid,

    /// <summary>The first colour at the centre, fading to transparent at the edge.</summary>
    RadialFade,

    /// <summary>The first colour at the top, the second at the bottom.</summary>
    VerticalPair,

    /// <summary>The draw list's colour ramp swept around the centre, at the first colour's alpha.</summary>
    SweepRamp,
}
