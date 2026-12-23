using Cantus.Core.Interfaces;
using Cantus.Core.Logging;
using Cantus.Core.Models;
using Cantus.Infrastructure.Persistence;
using Cantus.Infrastructure.Persistence.Entities;
using Cantus.Infrastructure.Security;
using Cantus.Infrastructure.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpotifyAPI.Web;

namespace Cantus.Infrastructure.Spotify;

public sealed class SpotifyAuthService : ISpotifyAuthService
{
    private const int TOKEN_REFRESH_WINDOW_MINUTES = 2;

    private readonly CantusDbContext _dbContext;
    private readonly ISessionService _sessions;
    private readonly ITokenEncryptionService _encryptionService;
    private readonly SpotifyOptions _options;
    private readonly ILogger<SpotifyAuthService> _logger;
    private readonly ISpotifyTokenClient _tokenClient;
    private readonly TimeProvider _timeProvider;

    public SpotifyAuthService(
        CantusDbContext dbContext,
        ISessionService sessions,
        ITokenEncryptionService encryptionService,
        IOptions<SpotifyOptions> options,
        ILogger<SpotifyAuthService> logger,
        ISpotifyTokenClient? tokenClient = null,
        TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext;
        _sessions = sessions;
        _encryptionService = encryptionService;
        _options = options.Value;
        _logger = logger;
        _tokenClient = tokenClient ?? new SpotifyTokenClient();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Uri GetAuthorizationUri(
        string state,
        string codeChallenge,
        string? redirectUri = null,
        string? userClientId = null)
    {
        string effectiveRedirectUri = !string.IsNullOrWhiteSpace(redirectUri) ? redirectUri : _options.RedirectUri;
        LoginRequest loginRequest = new(
            new Uri(effectiveRedirectUri),
            ResolveClientId(userClientId),
            LoginRequest.ResponseType.Code)
        {
            CodeChallenge = codeChallenge,
            CodeChallengeMethod = "S256",
            State = state,
            Scope = _options.Scopes
        };

        return loginRequest.ToUri();
    }

    public async Task<UserSession> ExchangeCodeAsync(
        string code,
        string codeVerifier,
        string? redirectUri = null,
        string? userClientId = null,
        CancellationToken cancellationToken = default)
    {
        string effectiveRedirectUri = !string.IsNullOrWhiteSpace(redirectUri) ? redirectUri : _options.RedirectUri;
        string clientId = ResolveClientId(userClientId);
        string? storedClientId = string.IsNullOrWhiteSpace(userClientId) ? null : clientId;
        PKCETokenRequest tokenRequest = new(clientId, code, new Uri(effectiveRedirectUri), codeVerifier);
        PKCETokenResponse tokenResponse = await _tokenClient.RequestTokenAsync(tokenRequest, cancellationToken);

        PrivateUser me = await _tokenClient.GetCurrentUserAsync(tokenResponse.AccessToken, cancellationToken);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset expiresAt = now.AddSeconds(tokenResponse.ExpiresIn);

        string encAccessToken = _encryptionService.Encrypt(tokenResponse.AccessToken);
        string encRefreshToken = _encryptionService.Encrypt(tokenResponse.RefreshToken);

        UserSessionEntity? sessionEntity = await _dbContext.UserSessions
            .FirstOrDefaultAsync(u => u.SpotifyUserId == me.Id, cancellationToken);

        if (sessionEntity is null)
        {
            sessionEntity = new UserSessionEntity
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = SessionKind.Spotify,
                SpotifyUserId = me.Id,
                DisplayName = me.DisplayName ?? me.Id,
                Email = me.Email,
                ProfileImageUrl = me.Images?.FirstOrDefault()?.Url,
                EncryptedAccessToken = encAccessToken,
                EncryptedRefreshToken = encRefreshToken,
                SpotifyClientId = storedClientId,
                ExpiresAtUtc = expiresAt,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            await _dbContext.UserSessions.AddAsync(sessionEntity, cancellationToken);
        }
        else
        {
            sessionEntity.DisplayName = me.DisplayName ?? me.Id;
            sessionEntity.Email = me.Email;
            sessionEntity.ProfileImageUrl = me.Images?.FirstOrDefault()?.Url;
            sessionEntity.EncryptedAccessToken = encAccessToken;
            sessionEntity.EncryptedRefreshToken = encRefreshToken;
            sessionEntity.SpotifyClientId = storedClientId;
            sessionEntity.ExpiresAtUtc = expiresAt;
            sessionEntity.UpdatedAtUtc = now;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        _sessions.EvictCachedSession(sessionEntity.Id);

        return WithTokens(sessionEntity, tokenResponse.AccessToken, tokenResponse.RefreshToken);
    }

    public async Task<UserSession> RefreshTokenAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        UserSessionEntity? sessionEntity = await _dbContext.UserSessions
            .FirstOrDefaultAsync(u => u.Id == userId || u.SpotifyUserId == userId, cancellationToken);

        if (sessionEntity is null)
        {
            throw new InvalidOperationException($"User session {SessionLogRef.For(userId)} not found.");
        }

        if (sessionEntity.Kind == SessionKind.Local)
        {
            throw new InvalidOperationException(
                $"Session {SessionLogRef.For(sessionEntity.Id)} is a Local Session and has no Spotify token to refresh.");
        }

        if (sessionEntity.EncryptedRefreshToken is null)
        {
            throw new InvalidOperationException(
                $"Session {SessionLogRef.For(sessionEntity.Id)} has no stored refresh token.");
        }

        string rawRefreshToken = _encryptionService.Decrypt(sessionEntity.EncryptedRefreshToken);
        PKCETokenRefreshRequest refreshRequest = new(ResolveClientId(sessionEntity.SpotifyClientId), rawRefreshToken);
        PKCETokenResponse refreshResponse = await _tokenClient.RefreshTokenAsync(refreshRequest, cancellationToken);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        sessionEntity.EncryptedAccessToken = _encryptionService.Encrypt(refreshResponse.AccessToken);
        if (!string.IsNullOrEmpty(refreshResponse.RefreshToken))
        {
            sessionEntity.EncryptedRefreshToken = _encryptionService.Encrypt(refreshResponse.RefreshToken);
        }
        sessionEntity.ExpiresAtUtc = now.AddSeconds(refreshResponse.ExpiresIn);
        sessionEntity.UpdatedAtUtc = now;

        await _dbContext.SaveChangesAsync(cancellationToken);
        _sessions.EvictCachedSession(sessionEntity.Id);

        return WithTokens(
            sessionEntity,
            refreshResponse.AccessToken,
            string.IsNullOrEmpty(refreshResponse.RefreshToken) ? rawRefreshToken : refreshResponse.RefreshToken);
    }

    public async Task<UserSession?> GetSessionForUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        UserSessionEntity? sessionEntity = await _dbContext.UserSessions
            .FirstOrDefaultAsync(u => u.Id == userId || u.SpotifyUserId == userId, cancellationToken);

        if (sessionEntity is null)
        {
            return null;
        }

        if (sessionEntity.Kind == SessionKind.Local)
        {
            return sessionEntity.ToModel();
        }

        DateTimeOffset refreshThreshold = _timeProvider.GetUtcNow().AddMinutes(TOKEN_REFRESH_WINDOW_MINUTES);
        if (sessionEntity.ExpiresAtUtc <= refreshThreshold)
        {
            try
            {
                return await RefreshTokenAsync(sessionEntity.Id, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to auto-refresh expired token for Spotify user {SpotifyUserId} (Session: {SessionRef})",
                    sessionEntity.SpotifyUserId,
                    SessionLogRef.For(sessionEntity.Id));
            }
        }

        return ToModelDecrypted(sessionEntity);
    }

    public async Task<IReadOnlyList<UserSession>> GetAllSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        List<UserSessionEntity> entities = await _dbContext.UserSessions
            .ToListAsync(cancellationToken);

        List<UserSession> list = new(entities.Count);
        foreach (UserSessionEntity entity in entities.OrderByDescending(u => u.UpdatedAtUtc))
        {
            list.Add(ToModelDecrypted(entity));
        }

        return list;
    }

    private string ResolveClientId(string? userClientId)
    {
        string clientId = string.IsNullOrWhiteSpace(userClientId) ? _options.ClientId : userClientId;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new SpotifyNotConfiguredException();
        }

        return clientId;
    }

    private static UserSession WithTokens(UserSessionEntity entity, string? accessToken, string? refreshToken) =>
        entity.ToModel() with { AccessToken = accessToken, RefreshToken = refreshToken };

    private UserSession ToModelDecrypted(UserSessionEntity entity)
    {
        if (entity.Kind == SessionKind.Local)
        {
            return entity.ToModel();
        }

        return WithTokens(entity, DecryptOrNull(entity.EncryptedAccessToken), DecryptOrNull(entity.EncryptedRefreshToken));
    }

    private string? DecryptOrNull(string? cipherText) =>
        cipherText is null ? null : _encryptionService.Decrypt(cipherText);
}
