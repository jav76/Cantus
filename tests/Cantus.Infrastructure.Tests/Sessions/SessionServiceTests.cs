using Cantus.Core.Models;
using Cantus.Infrastructure.Persistence;
using Cantus.Infrastructure.Persistence.Entities;
using Cantus.Infrastructure.Sessions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Cantus.Infrastructure.Tests.Sessions;

[Collection(SessionCacheCollection.NAME)]
public sealed class SessionServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly CantusDbContext _dbContext;
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly SessionService _sessions;

    public SessionServiceTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new CantusDbContext(new DbContextOptionsBuilder<CantusDbContext>()
            .UseSqlite(_connection)
            .Options);
        _dbContext.Database.EnsureCreated();
        _sessions = new SessionService(_dbContext, _time);
    }

    public void Dispose()
    {
        SessionService.ClearCache();
        _dbContext.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task GetSessionByIdAsync_ForSpotifySession_ReturnsTheOwnerWithoutTokens(int tokenExpiresInHours)
    {
        await SeedSessionAsync("session_owner", "spotify_owner", _time.GetUtcNow().AddHours(tokenExpiresInHours));

        UserSession? session = await _sessions.GetSessionByIdAsync("session_owner");

        session.Should().NotBeNull();
        session!.Id.Should().Be("session_owner");
        session.Kind.Should().Be(SessionKind.Spotify);
        session.SpotifyUserId.Should().Be("spotify_owner");
        session.DisplayName.Should().Be("Seeded User");
        session.AccessToken.Should().BeNull("tokens stay with the service they belong to");
        session.RefreshToken.Should().BeNull();
    }

    [Fact]
    public async Task GetSessionByIdAsync_WhenSessionNotFound_ReturnsNull()
    {
        UserSession? session = await _sessions.GetSessionByIdAsync("nonexistent_user");
        session.Should().BeNull();
    }

    [Fact]
    public async Task GetSessionByIdAsync_CachesSessionInMemory_AndInvalidatesOnRevoke()
    {
        UserSessionEntity entity = new()
        {
            Id = "user_cache_test",
            SpotifyUserId = "sp_user_cache",
            DisplayName = "Cached User",
            Email = "cached@example.com",
            EncryptedAccessToken = "encrypted-access",
            EncryptedRefreshToken = "encrypted-refresh",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        await _dbContext.UserSessions.AddAsync(entity);
        await _dbContext.SaveChangesAsync();

        // First call populates cache
        UserSession? session1 = await _sessions.GetSessionByIdAsync("user_cache_test");
        session1.Should().NotBeNull();

        // Second call should return cached instance even if database entity is removed behind the scenes
        _dbContext.UserSessions.Remove(entity);
        await _dbContext.SaveChangesAsync();

        UserSession? session2 = await _sessions.GetSessionByIdAsync("user_cache_test");
        session2.Should().NotBeNull();
        session2!.Id.Should().Be("user_cache_test");

        // Revoke should clear cache
        await _sessions.RevokeSessionAsync("user_cache_test");
        UserSession? session3 = await _sessions.GetSessionByIdAsync("user_cache_test");
        session3.Should().BeNull();
    }

    [Fact]
    public async Task GetSessionByIdAsync_WithSpotifyUserId_ReturnsNull()
    {
        await SeedSessionAsync("session_by_id", "spotify_by_id");

        UserSession? session = await _sessions.GetSessionByIdAsync("spotify_by_id");

        session.Should().BeNull();
    }

    [Fact]
    public async Task GetSessionByIdAsync_WithSpotifyUserIdAfterSessionIsCached_ReturnsNull()
    {
        await SeedSessionAsync("session_cached", "spotify_cached");
        (await _sessions.GetSessionByIdAsync("session_cached")).Should().NotBeNull();

        UserSession? session = await _sessions.GetSessionByIdAsync("spotify_cached");

        session.Should().BeNull();
    }

    [Fact]
    public async Task RevokeSessionAsync_WithSpotifyUserId_ReturnsFalseAndKeepsSession()
    {
        await SeedSessionAsync("session_revoke", "spotify_revoke");
        (await _sessions.GetSessionByIdAsync("session_revoke")).Should().NotBeNull();

        SessionKind? revoked = await _sessions.RevokeSessionAsync("spotify_revoke");

        revoked.Should().BeNull();
        (await _dbContext.UserSessions.AnyAsync(u => u.Id == "session_revoke")).Should().BeTrue();
        (await _sessions.GetSessionByIdAsync("session_revoke")).Should().NotBeNull();
    }

    [Fact]
    public async Task GetSessionByIdAsync_ForLocalSessionPastExpiry_StillReturnsIt()
    {
        string id = await SeedLocalAsync(expiresAtUtc: DateTimeOffset.UtcNow.AddDays(-1));

        UserSession? session = await _sessions.GetSessionByIdAsync(id);

        session.Should().NotBeNull();
        session!.Kind.Should().Be(SessionKind.Local);
        session.SpotifyUserId.Should().BeNull();
        session.AccessToken.Should().BeNull();
        session.RefreshToken.Should().BeNull();
    }

    [Fact]
    public async Task GetSessionByIdAsync_ForCachedLocalSessionPastExpiry_ServesTheCacheWithoutReload()
    {
        string id = await SeedLocalAsync(expiresAtUtc: DateTimeOffset.UtcNow.AddDays(-1));
        (await _sessions.GetSessionByIdAsync(id)).Should().NotBeNull();
        await _dbContext.UserSessions.Where(u => u.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DisplayName, "Renamed"));

        UserSession? session = await _sessions.GetSessionByIdAsync(id);

        session!.DisplayName.Should().Be("Desktop", "an expired Local Session is still a cache hit");
    }

    [Fact]
    public async Task GetSessionByIdAsync_ForCachedLocalSessionDeletedBehindTheCache_StopsWorkingWithinAMinute()
    {
        // Stands in for a reader that loaded the row just before a revoke and cached it again
        // after the eviction: the row is gone but the cache still holds it.
        string id = await SeedLocalAsync();
        (await _sessions.GetSessionByIdAsync(id)).Should().NotBeNull();
        await _dbContext.UserSessions.Where(u => u.Id == id).ExecuteDeleteAsync();

        _time.Advance(TimeSpan.FromSeconds(61));
        UserSession? session = await _sessions.GetSessionByIdAsync(id);

        session.Should().BeNull("a Local cache entry is rechecked against the database once a minute");
    }

    [Fact]
    public async Task RevokeSessionAsync_ForLocalSession_DeletesItAndEvictsTheCache()
    {
        string id = await SeedLocalAsync();
        (await _sessions.GetSessionByIdAsync(id)).Should().NotBeNull();

        SessionKind? revoked = await _sessions.RevokeSessionAsync(id);

        revoked.Should().Be(SessionKind.Local);
        (await _sessions.GetSessionByIdAsync(id)).Should().BeNull();
    }

    private async Task<string> SeedLocalAsync(string displayName = "Desktop", DateTimeOffset? expiresAtUtc = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string id = "local_" + Guid.NewGuid().ToString("N");
        await _dbContext.UserSessions.AddAsync(new UserSessionEntity
        {
            Id = id,
            Kind = SessionKind.Local,
            DisplayName = displayName,
            ExpiresAtUtc = expiresAtUtc ?? DateTimeOffset.MaxValue,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();
        return id;
    }

    private async Task SeedSessionAsync(string sessionId, string spotifyUserId, DateTimeOffset? expiresAtUtc = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _dbContext.UserSessions.AddAsync(new UserSessionEntity
        {
            Id = sessionId,
            SpotifyUserId = spotifyUserId,
            DisplayName = "Seeded User",
            EncryptedAccessToken = "encrypted-access",
            EncryptedRefreshToken = "encrypted-refresh",
            ExpiresAtUtc = expiresAtUtc ?? now.AddHours(1),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        await _dbContext.SaveChangesAsync();
    }
}
