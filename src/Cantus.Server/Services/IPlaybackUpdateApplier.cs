using Cantus.Core.Interfaces;
using Cantus.Core.Models;

namespace Cantus.Server.Services;

/// <summary>One playback state to apply to a Session's snapshot and broadcast to its viewers.</summary>
/// <param name="AllowLyricsFetch">False when the Session is over its lyric budget: a track change
/// then broadcasts empty lyrics instead of calling a provider.</param>
/// <param name="ClaimedSpotifyTrackId">A validated Spotify track id a local player reported. Carried
/// for the track identity guard; the track key is still the derived local key.</param>
public sealed record PlaybackUpdate(
    string SessionId,
    string DisplayName,
    PlaybackState State,
    bool AllowLyricsFetch = true,
    string? ClaimedSpotifyTrackId = null);

/// <summary>
/// Applies a playback state to a Session: detects a track change, fetches lyrics and the saved
/// offset for a new track, writes the registry and broadcasts state, lyrics and offset to the
/// owner and their Displays. Owns the last applied track per Session.
/// </summary>
public interface IPlaybackUpdateApplier
{
    Task ApplyAsync(
        PlaybackUpdate update,
        ILyricsProvider lyricsProvider,
        ILyricsCacheRepository lyricsCache,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Shows a Session's playback paused at its projected position, keeping track and lyrics,
    /// because the connection publishing it went away.
    /// </summary>
    Task MarkPublisherOfflineAsync(string sessionId, string displayName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetches lyrics for a track that was broadcast without them because the Session was over
    /// its lyric budget, and broadcasts them with the saved offset. Does nothing once the Session
    /// has moved on to another track. Playback state is left as it is.
    /// </summary>
    Task RefetchLyricsAsync(
        string sessionId,
        string trackId,
        ILyricsProvider lyricsProvider,
        ILyricsCacheRepository lyricsCache,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives the cover the catalogue found to a track that was broadcast without one, and
    /// broadcasts the playback state again. Does nothing once the Session has moved on to
    /// another track or the track has a cover. Lyrics, offset and position are left as they are.
    /// </summary>
    Task ApplyCoverArtAsync(
        string sessionId,
        string trackId,
        string artUrl,
        CancellationToken cancellationToken = default);

    void Forget(string sessionId);
}
