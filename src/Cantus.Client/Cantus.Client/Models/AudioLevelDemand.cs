using System;

namespace Cantus.Client.Models;

/// <summary>
/// Who wants live audio levels right now. The capture runs while any flag is
/// set and stops when the last one is released.
/// </summary>
[Flags]
public enum AudioLevelDemand
{
    None = 0,

    /// <summary>The seek bar VU meter effect.</summary>
    SeekBar = 1,

    /// <summary>The stage visualizer, which also asks for the faster frame rate.</summary>
    Visualizer = 2,
}
