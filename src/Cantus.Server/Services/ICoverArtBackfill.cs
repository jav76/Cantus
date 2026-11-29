using Cantus.Core.Models;

namespace Cantus.Server.Services;

/// <summary>A cover the catalogue found for a track that was broadcast without one.</summary>
public sealed record CoverArtResolved(string TrackId, string ArtUrl);

/// <summary>
/// Looks up covers in the background for tracks that are already on screen without one, so the
/// catalogue never delays a playback or lyrics broadcast.
/// </summary>
public interface ICoverArtBackfill
{
    /// <summary>False when the operator turned catalogue lookups off.</summary>
    bool IsEnabled { get; }

    /// <summary>Raised on the lookup thread when a cover was found. Handlers must not block.</summary>
    event EventHandler<CoverArtResolved>? Resolved;

    /// <summary>
    /// Queues a lookup and returns at once. Call it after the track's playback state is in the
    /// registry: a track no Session is showing when its turn comes is skipped.
    /// </summary>
    void Request(TrackInfo track);
}
