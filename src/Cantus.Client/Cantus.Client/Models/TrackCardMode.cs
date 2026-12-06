namespace Cantus.Client.Models;

/// <summary>How the Track card sits beside the lyrics on Medium and Large layouts.</summary>
public enum TrackCardMode
{
    /// <summary>The card keeps its own column.</summary>
    Pinned,

    /// <summary>The card shrinks to a handle at the window edge and slides over the lyrics when revealed.</summary>
    AutoHide,
}
