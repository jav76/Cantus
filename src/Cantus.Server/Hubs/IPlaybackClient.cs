using Cantus.Server.Models;

namespace Cantus.Server.Hubs;

public interface IPlaybackClient
{
    Task ReceivePlaybackState(PlaybackStateDto state);
    Task ReceiveLyrics(LyricsDto lyrics);
    Task ReceiveTrackOffset(TrackOffsetDto offset);
    Task ReceiveSessions(IReadOnlyList<AuthorizedSessionDto> sessions);
    Task ReceiveAuthSession(AuthorizedSessionDto session);
    Task ReceiveSessionRevoked(string userId);
    Task ReceiveDiagnostics(DiagnosticsDto diagnostics);
    Task ReceiveClockSync(ClockSyncResponse response);

    /// <summary>Delivers a new Display token to the connection that requested the pairing.</summary>
    Task ReceiveDisplayPaired(DisplayPairedDto pairing);

    /// <summary>Tells a Display connection its token was revoked, just before it is closed.</summary>
    Task ReceiveDisplayRevoked(string displayId);

    /// <summary>
    /// Tells a new connection that the credential it presented matches no Session or Display,
    /// so the client can discard it. Never sent when the server failed to check the credential.
    /// </summary>
    Task ReceiveCredentialRejected();

    /// <summary>
    /// Tells an owner's Session connections that their Display list changed: a Display was
    /// paired, renamed, revoked or connected. Carries no payload; the owner fetches the list.
    /// </summary>
    Task ReceiveDisplaysChanged();

    /// <summary>One frame of seek bar VU meter levels, 0..255 per band, from another of the owner's devices.</summary>
    Task ReceiveVuLevels(byte[] bands);

    /// <summary>
    /// Tells the owner's Session connections whether any device is showing relayed VU meter
    /// levels, so a capturing client uploads only while someone is watching.
    /// </summary>
    Task ReceiveVuLevelsDemand(bool hasListeners);
}
