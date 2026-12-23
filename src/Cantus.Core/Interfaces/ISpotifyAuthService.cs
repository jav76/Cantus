using Cantus.Core.Logging;
using Cantus.Core.Models;

namespace Cantus.Core.Interfaces;

[TraceLog]
public interface ISpotifyAuthService
{
    /// <summary>
    /// Builds the Spotify authorize URL. <paramref name="userClientId"/> is the user's own
    /// Spotify app; null uses the server's. Throws <see cref="Models.SpotifyNotConfiguredException"/>
    /// when neither is set.
    /// </summary>
    Uri GetAuthorizationUri(
        string state,
        string codeChallenge,
        string? redirectUri = null,
        string? userClientId = null);

    /// <summary>
    /// Exchanges the callback code for tokens and stores the Session. Pass the same
    /// <paramref name="userClientId"/> the authorize URL was built with: it is saved on the
    /// Session so later refreshes use the app that issued the tokens.
    /// </summary>
    Task<UserSession> ExchangeCodeAsync(
        [Redact] string code,
        [Redact] string codeVerifier,
        string? redirectUri = null,
        string? userClientId = null,
        CancellationToken cancellationToken = default);
    Task<UserSession> RefreshTokenAsync([Redact] string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Looks up a session for a user id the server already trusts, such as a registry
    /// subscription. Matches the session id or the Spotify user id. Never pass a request
    /// credential here; use <see cref="ISessionService.GetSessionByIdAsync"/> instead. A Spotify
    /// Session comes with its tokens, refreshed first when they are about to expire.
    /// </summary>
    Task<UserSession?> GetSessionForUserAsync([Redact] string userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UserSession>> GetAllSessionsAsync(CancellationToken cancellationToken = default);
}
