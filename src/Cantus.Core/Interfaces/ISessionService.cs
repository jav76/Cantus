using Cantus.Core.Logging;
using Cantus.Core.Models;

namespace Cantus.Core.Interfaces;

/// <summary>
/// Looks up, caches and revokes Sessions of every kind. The Sessions it returns say who the
/// owner is and never carry tokens for an outside service.
/// </summary>
[TraceLog]
public interface ISessionService
{
    /// <summary>
    /// Resolves a request credential (cookie, query or header value) to a session. Matches the
    /// exact session id only, so a Spotify user id is never accepted as a credential.
    /// </summary>
    Task<UserSession?> GetSessionByIdAsync(
        [Redact] string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Revokes the session with this exact session id. A Spotify user id does not match.
    /// Returns the revoked session's kind, or null when no session had this id.
    /// </summary>
    Task<SessionKind?> RevokeSessionAsync([Redact] string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Drops a Session from the shared cache. Call it after changing or deleting a stored Session
    /// outside this service, so the change applies, or the id stops working as a credential, at once.
    /// </summary>
    void EvictCachedSession([Redact] string sessionId);
}
