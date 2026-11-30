namespace Cantus.Server.Services;

/// <summary>
/// Tracks who relays seek bar VU meter levels for an owner. Listeners are connections showing
/// levels from another device; the publisher is the one Session connection whose frames are
/// forwarded to them. Holds no audio, only connection ids and rate-limit state.
/// </summary>
public interface IVuLevelRelay
{
    /// <summary>The most bands a frame may carry.</summary>
    const int MAX_BANDS = 64;

    /// <summary>Returns true when the owner went from no listeners to some, or back.</summary>
    bool SetListening(string connectionId, string ownerId, bool isListening);

    /// <summary>Forgets a closed connection. Returns true when its owner lost their last listener.</summary>
    bool RemoveConnection(string connectionId, out string? ownerId);

    bool HasListeners(string ownerId);

    /// <summary>The owner's listeners other than <paramref name="excludeConnectionId"/>.</summary>
    IReadOnlyList<string> GetListeners(string ownerId, string excludeConnectionId);

    /// <summary>
    /// True when a frame from this connection should be forwarded: it is the owner's current
    /// publisher (or takes over from one that went quiet) and is within the frame rate limit.
    /// </summary>
    bool TryAcceptFrame(string connectionId, string ownerId);
}
