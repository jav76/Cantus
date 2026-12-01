namespace Cantus.Client.Models;

/// <summary>Where a visualizer primitive is drawn relative to the feedback trail.</summary>
public enum VisualizerLayer
{
    /// <summary>Drawn into the feedback buffer only, at its own alpha (one-shot events).</summary>
    Trail,

    /// <summary>Drawn on the presented frame only and never fed back.</summary>
    Front,

    /// <summary>Drawn in both; the feedback copy is scaled by the draw list's trail gain.</summary>
    Glow,
}
