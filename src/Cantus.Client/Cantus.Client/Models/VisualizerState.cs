namespace Cantus.Client.Models;

/// <summary>Why the visualizer is or is not drawing. Only <see cref="Live"/>, and <see cref="Paused"/> or <see cref="Waiting"/> while the last picture fades out, produce frames.</summary>
public enum VisualizerState
{
    /// <summary>Turned off, or the stage is showing something else.</summary>
    Off,

    /// <summary>This build has no surface to draw on.</summary>
    Unsupported,

    /// <summary>No audio source is picked or available on this device.</summary>
    NoSource,

    /// <summary>The source needs a click before it can start, or was denied or stopped.</summary>
    NeedsAction,

    /// <summary>A source is running but has not heard sound yet.</summary>
    Waiting,

    /// <summary>Playback is paused; the picture fades out and then holds still.</summary>
    Paused,

    /// <summary>Real audio is driving the picture.</summary>
    Live,

    /// <summary>The device could not keep up even at the lowest quality.</summary>
    TooSlow,
}
