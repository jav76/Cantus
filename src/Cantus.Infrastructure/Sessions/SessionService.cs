using System.Collections.Concurrent;
using Cantus.Core.Interfaces;
using Cantus.Core.Models;
using Cantus.Infrastructure.Persistence;
using Cantus.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cantus.Infrastructure.Sessions;

public sealed class SessionService : ISessionService
{
    /// <summary>
    /// How long a cached Session is trusted before it is read from the database again. A reader
    /// that loaded the row just before a revoke or prune deleted it can cache it again after the
    /// eviction, and the recheck bounds how long that stale entry keeps working as a credential.
    /// </summary>
    private static readonly TimeSpan CacheRecheckInterval = TimeSpan.FromMinutes(1);

    // Scoped per request, so the cache is static.
    private static readonly ConcurrentDictionary<string, CachedSession> _sessionCache = new();

    private readonly CantusDbContext _dbContext;
    private readonly TimeProvider _timeProvider;

    public SessionService(CantusDbContext dbContext, TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _timeProvider = timeProvider;
    }

    public async Task<UserSession?> GetSessionByIdAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (_sessionCache.TryGetValue(sessionId, out CachedSession? cached)
            && now - cached.CachedAtUtc < CacheRecheckInterval)
        {
            return cached.Session;
        }

        UserSessionEntity? entity = await _dbContext.UserSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == sessionId, cancellationToken);

        if (entity is null)
        {
            EvictCachedSession(sessionId);
            return null;
        }

        UserSession session = entity.ToModel();
        _sessionCache[session.Id] = new CachedSession(session, now);
        return session;
    }

    public async Task<SessionKind?> RevokeSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        UserSessionEntity? entity = await _dbContext.UserSessions
            .FirstOrDefaultAsync(u => u.Id == sessionId, cancellationToken);

        EvictCachedSession(sessionId);
        if (entity is null)
        {
            return null;
        }

        _dbContext.UserSessions.Remove(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);

        // A reader that loaded the row before the delete committed may have cached it again.
        EvictCachedSession(sessionId);
        return entity.Kind;
    }

    public void EvictCachedSession(string sessionId)
    {
        _sessionCache.TryRemove(sessionId, out _);
    }

    public static void ClearCache()
    {
        _sessionCache.Clear();
    }

    private sealed record CachedSession(UserSession Session, DateTimeOffset CachedAtUtc);
}
