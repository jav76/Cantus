using System.Text;
using Cantus.Core.Models;
using Cantus.Infrastructure.Persistence;
using Cantus.Infrastructure.Persistence.Entities;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Cantus.Infrastructure.Tests.Persistence;

/// <summary>Runs the step on a file database with the v0.8.0 schema, filled the way v0.8.0 fills it.</summary>
public sealed class SpotifyDataRemovalTests : IDisposable
{
    private const string V0_8_0_MIGRATION = "AddCoverArtCache";
    private const string SERVER_APP_SESSION = "session-server-app";
    private const string OWN_APP_SESSION = "session-own-app";
    private const string LOCAL_SESSION = "session-local";
    private const string LOCAL_TRACK = "local:0123456789abcdef0123456789abcdef";
    private const string PLAIN_TRACK = "1111111111111111111111";
    private const string OFFSET_TRACK = "2222222222222222222222";
    private const string FIXED_TRACK = "3333333333333333333333";

    // Everything that identifies a Spotify account carries this text, so one search finds any leak.
    private const string SECRET = "SPOTIFYSECRET";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"cantus-removal-{Guid.NewGuid():N}");
    private readonly string _databasePath;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2027, 1, 3, 22, 30, 0, TimeSpan.Zero));

    public SpotifyDataRemovalTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "cantus.db");
    }

    private string ConnectionString => $"Data Source={_databasePath}";

    private string RemovalBackupPath => BackupPathFor(SpotifyDataRemoval.BACKUP_NAME);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Run_TurnsSpotifySessionsIntoLocalSessionsWithTheSameIds()
    {
        SeedV080Database();

        Run();

        await using CantusDbContext context = CreateContext();
        List<UserSessionEntity> sessions = await context.UserSessions.OrderBy(s => s.Id).ToListAsync();
        sessions.Select(s => s.Id).Should().Equal(LOCAL_SESSION, OWN_APP_SESSION, SERVER_APP_SESSION);
        sessions.Should().OnlyContain(s => s.Kind == SessionKind.Local);

        foreach (UserSessionEntity session in sessions.Where(s => s.Id != LOCAL_SESSION))
        {
            session.DisplayName.Should().Be(SpotifyDataRemoval.PLACEHOLDER_NAME);
            session.SpotifyUserId.Should().BeNull();
            session.Email.Should().BeNull();
            session.ProfileImageUrl.Should().BeNull();
            session.EncryptedAccessToken.Should().BeNull();
            session.EncryptedRefreshToken.Should().BeNull();
            session.SpotifyClientId.Should().BeNull();
            session.ExpiresAtUtc.Should().Be(DateTimeOffset.MaxValue);
            session.UpdatedAtUtc.Should().Be(_time.GetUtcNow(), "an old last-used date would expire it at once");
        }
    }

    [Fact]
    public async Task Run_KeepsExistingLocalSessionsAsTheyAre()
    {
        SeedV080Database();

        Run();

        await using CantusDbContext context = CreateContext();
        UserSessionEntity session = await context.UserSessions.SingleAsync(s => s.Id == LOCAL_SESSION);
        session.DisplayName.Should().Be("desk");
        session.UpdatedAtUtc.Year.Should().Be(2026);
    }

    [Fact]
    public async Task Run_KeepsDisplaysPaired()
    {
        SeedV080Database();

        Run();

        await using CantusDbContext context = CreateContext();
        List<DisplayEntity> displays = await context.Displays.OrderBy(d => d.Id).ToListAsync();
        displays.Select(d => (d.OwnerSessionId, d.TokenHash)).Should().Equal(
            (SERVER_APP_SESSION, "hash-1"),
            (OWN_APP_SESSION, "hash-2"));
    }

    [Fact]
    public async Task Run_DeletesSpotifyLyricsExceptWhereAFixOrOffsetNeedsThem()
    {
        SeedV080Database();

        Run();

        await using CantusDbContext context = CreateContext();
        (await context.CachedLyrics.Select(c => c.TrackId).ToListAsync())
            .Should().BeEquivalentTo(LOCAL_TRACK, OFFSET_TRACK, FIXED_TRACK);
        (await context.TrackOffsets.SingleAsync()).OffsetMs.Should().Be(250);
        (await context.LyricsOverrides.SingleAsync()).TrackId.Should().Be(FIXED_TRACK);
        (await context.LogEntries.CountAsync()).Should().Be(0);
    }

    [Fact]
    public void Run_BacksUpTheOldDatabaseFirst()
    {
        SeedV080Database();

        Run();

        using SqliteConnection backup = Open(RemovalBackupPath);
        Scalar(backup, "SELECT COUNT(*) FROM UserSessions WHERE Kind = 'Spotify'").Should().Be(2);
        Scalar(backup, "SELECT COUNT(*) FROM CachedLyrics").Should().Be(4);
    }

    [Fact]
    public void Run_WhenTheBackupFails_ChangesNothing()
    {
        SeedV080Database();
        Directory.CreateDirectory(RemovalBackupPath);

        Action run = () => Run();

        run.Should().Throw<InvalidOperationException>().WithMessage("*Database__BackupBeforeMigrations*");
        SpotifySessionCount().Should().Be(2);
    }

    [Fact]
    public void Run_WithBackupsTurnedOff_ConvertsWithoutOne()
    {
        SeedV080Database();

        Run(backupFirst: false);

        SpotifySessionCount().Should().Be(0);
        Backups().Should().BeEmpty();
    }

    [Fact]
    public void Run_ASecondTime_ChangesNothing()
    {
        SeedV080Database();
        Run();
        Execute($"UPDATE UserSessions SET DisplayName = 'renamed' WHERE Id = '{OWN_APP_SESSION}';"
            + "INSERT INTO LogEntries (TimestampUtc, Level, Logger, Message) VALUES ('2027-01-03', 'INFO', 'x', 'new');");
        byte[] database = ReadShared(_databasePath);
        byte[] backup = ReadShared(RemovalBackupPath);
        _time.Advance(TimeSpan.FromHours(1));

        Run();

        ReadShared(_databasePath).Should().Equal(database);
        ReadShared(RemovalBackupPath).Should().Equal(backup);
    }

    [Fact]
    public void Run_WhenInterrupted_LeavesTheOldDataWholeAndTheNextStartFinishes()
    {
        SeedV080Database();
        // The log table is cleared last, after the Sessions and lyrics have already changed.
        Execute("CREATE TRIGGER fail BEFORE DELETE ON LogEntries BEGIN SELECT RAISE(ABORT, 'interrupted'); END;");

        Action run = () => Run();

        run.Should().Throw<SqliteException>().WithMessage("*interrupted*");
        SpotifySessionCount().Should().Be(2);
        Scalar($"SELECT COUNT(*) FROM UserSessions WHERE EncryptedRefreshToken LIKE '%{SECRET}%'").Should().Be(2);
        Scalar("SELECT COUNT(*) FROM CachedLyrics").Should().Be(4);
        Scalar("PRAGMA user_version").Should().Be(0);

        Execute("DROP TRIGGER fail;");
        Run();

        SpotifySessionCount().Should().Be(0);
    }

    [Fact]
    public void Run_WhenStoppedBeforeCompacting_CompactsAtTheNextStart()
    {
        SeedV080Database();
        Run();
        Execute("PRAGMA user_version = -20270103;");

        Run();

        Scalar("PRAGMA user_version").Should().Be(20270103);
    }

    [Fact]
    public void Run_LeavesNoSpotifyTextInTheDatabaseFiles()
    {
        SeedV080Database();
        FilesContainingSecret().Should().NotBeEmpty("the search has to be able to find the text");

        Run();

        FilesContainingSecret().Should().Equal(RemovalBackupPath);

        _time.Advance(TimeSpan.FromDays(5));
        DeleteExpiredBackups().Should().BeTrue();

        FilesContainingSecret().Should().BeEmpty();
    }

    [Fact]
    public void DeleteExpiredBackups_KeepsThemForAWhileThenDeletesAllThatHoldSpotifyData()
    {
        SeedV080Database();
        string olderBackup = BackupPathFor("20261124003224_AddSessionKind");
        File.Copy(_databasePath, olderBackup);
        Run();

        _time.Advance(TimeSpan.FromDays(3));
        DeleteExpiredBackups().Should().BeFalse("they are still there to go back to");
        Backups().Should().BeEquivalentTo(olderBackup, RemovalBackupPath);

        _time.Advance(TimeSpan.FromDays(1));
        DeleteExpiredBackups().Should().BeTrue();
        Backups().Should().BeEmpty();
    }

    [Fact]
    public void DeleteExpiredBackups_KeepsABackupTakenAfterTheConversion()
    {
        SeedV080Database();
        Run();
        string laterBackup = BackupPathFor("20270301000000_SomeLaterMigration");
        DatabaseMigrator.CopyDatabase(ConnectionString, laterBackup);

        _time.Advance(TimeSpan.FromDays(60));
        DeleteExpiredBackups().Should().BeTrue();

        Backups().Should().Equal(laterBackup);
    }

    [Fact]
    public void DeleteExpiredBackups_BeforeTheConversion_DeletesNothing()
    {
        SeedV080Database();
        string backup = BackupPathFor("20261124003224_AddSessionKind");
        File.Copy(_databasePath, backup);
        _time.Advance(TimeSpan.FromDays(60));

        DeleteExpiredBackups().Should().BeTrue();

        File.Exists(backup).Should().BeTrue();
    }

    [Fact]
    public void Run_OnANewDatabase_TakesNoBackup()
    {
        MigrateTo(null);

        Run();

        Backups().Should().BeEmpty();
        Scalar("PRAGMA user_version").Should().Be(20270103);
    }

    [Fact]
    public void Run_WhenADowngradeAddedASpotifySession_ConvertsItToo()
    {
        SeedV080Database();
        Run();
        InsertSpotifySession("session-after-downgrade", "NULL");

        Run();

        SpotifySessionCount().Should().Be(0);
    }

    private void Run(bool backupFirst = true) =>
        SpotifyDataRemoval.Run(ConnectionString, backupFirst, _time, NullLogger.Instance);

    private bool DeleteExpiredBackups() =>
        SpotifyDataRemoval.DeleteExpiredBackups(ConnectionString, _time, NullLogger.Instance);

    private void SeedV080Database()
    {
        MigrateTo(V0_8_0_MIGRATION);
        InsertSpotifySession(SERVER_APP_SESSION, "NULL");
        InsertSpotifySession(OWN_APP_SESSION, $"'{SECRET}-client-id'");

        const string DATE = "'2026-06-01 00:00:00+00:00'";
        StringBuilder sql = new();
        sql.Append("INSERT INTO UserSessions (Id, Kind, DisplayName, ExpiresAtUtc, CreatedAtUtc, UpdatedAtUtc) ")
            .Append($"VALUES ('{LOCAL_SESSION}', 'Local', 'desk', '9999-12-31 23:59:59.9999999+00:00', {DATE}, {DATE});")
            .Append("INSERT INTO Displays (Id, OwnerSessionId, Name, TokenHash, CreatedAtUtc) VALUES ")
            .Append($"('display-1', '{SERVER_APP_SESSION}', 'TV', 'hash-1', {DATE}),")
            .Append($"('display-2', '{OWN_APP_SESSION}', 'Kiosk', 'hash-2', {DATE});")
            .Append($"INSERT INTO TrackOffsets (TrackId, OffsetMs, UpdatedAtUtc) VALUES ('{OFFSET_TRACK}', 250, {DATE});")
            .Append("INSERT INTO LyricsOverrides (TrackId, Kind, IsSynced, IsInstrumental, UpdatedAtUtc) ")
            .Append($"VALUES ('{FIXED_TRACK}', '{LyricsOverrideKind.Candidate}', 1, 0, {DATE});");
        foreach (string trackId in new[] { LOCAL_TRACK, PLAIN_TRACK, OFFSET_TRACK, FIXED_TRACK })
        {
            sql.Append("INSERT INTO CachedLyrics (TrackId, TrackName, ArtistName, DurationMs, IsSynced, IsInstrumental, ")
                .Append("IsNotFound, FetchedAtUtc, LastAccessedAtUtc, WordTimingUpgradeAttempts) ")
                .Append($"VALUES ('{trackId}', 'Song', 'Artist', 200000, 1, 0, 0, {DATE}, {DATE}, 0);");
        }

        // Enough rows to span many pages, so the deleted values would survive in free space.
        for (int i = 0; i < 500; i++)
        {
            sql.Append("INSERT INTO LogEntries (TimestampUtc, Level, Logger, Message) ")
                .Append($"VALUES ({DATE}, 'DEBUG', 'Poller', 'Polled user {SECRET}-{i}');");
        }

        Execute(sql.ToString());
    }

    private void InsertSpotifySession(string id, string clientId) => Execute(
        "INSERT INTO UserSessions (Id, Kind, SpotifyUserId, DisplayName, Email, ProfileImageUrl, EncryptedAccessToken, "
        + "EncryptedRefreshToken, SpotifyClientId, ExpiresAtUtc, CreatedAtUtc, UpdatedAtUtc) "
        + $"VALUES ('{id}', 'Spotify', '{SECRET}-{id}', '{SECRET}-name', '{SECRET}@example.com', 'https://{SECRET}/me.jpg', "
        + $"'{SECRET}-access', '{SECRET}-refresh', {clientId}, "
        + "'2026-06-01 01:00:00+00:00', '2026-06-01 00:00:00+00:00', '2026-06-01 00:00:00+00:00');");

    private void MigrateTo(string? targetMigration)
    {
        using CantusDbContext context = CreateContext();
        context.GetService<IMigrator>().Migrate(targetMigration);
    }

    private CantusDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<CantusDbContext>().UseSqlite(ConnectionString).Options);

    private long SpotifySessionCount() => Scalar("SELECT COUNT(*) FROM UserSessions WHERE Kind = 'Spotify'");

    private string BackupPathFor(string name) =>
        $"{_databasePath}{DatabaseMigrator.BACKUP_INFIX}{name}{DatabaseMigrator.BACKUP_SUFFIX}";

    private string[] Backups() => DatabaseMigrator.FindBackups(_databasePath);

    private List<string> FilesContainingSecret() => Directory.GetFiles(_directory)
        .Where(path => Encoding.Latin1.GetString(ReadShared(path)).Contains(SECRET, StringComparison.Ordinal))
        .ToList();

    private static byte[] ReadShared(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private void Execute(string sql)
    {
        using SqliteConnection connection = Open(_databasePath);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private long Scalar(string sql)
    {
        using SqliteConnection connection = Open(_databasePath);
        return Scalar(connection, sql);
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static SqliteConnection Open(string path)
    {
        SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}
