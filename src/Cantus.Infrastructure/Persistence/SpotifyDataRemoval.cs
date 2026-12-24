using System.Buffers.Binary;
using System.Globalization;
using Cantus.Core.Models;
using Cantus.Core.Search;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Cantus.Infrastructure.Persistence;

/// <summary>
/// One-time startup step for the release that removes Spotify: turns Spotify Sessions into Local
/// Sessions, so people stay signed in and Displays stay paired, and clears what came from Spotify.
/// </summary>
/// <remarks>
/// Progress is kept in SQLite's <c>user_version</c>, which commits with the data and is carried into
/// backups: 0 means not converted, a negative date (-yyyyMMdd, UTC) means converted but not compacted,
/// and a positive date means finished. Raw SQL, because the model may no longer know the
/// <c>Spotify</c> kind stored in old rows.
/// </remarks>
public static class SpotifyDataRemoval
{
    public const string PLACEHOLDER_NAME = "Owner";
    public const string BACKUP_NAME = "spotify-removal";

    /// <summary>
    /// Backups that hold Spotify data go on this day after the conversion. Spotify allows five days;
    /// only the date is stored, so this leaves room for the time of day and the cleanup interval.
    /// </summary>
    public const int BACKUP_LIFETIME_DAYS = 4;

    private const string MARKER_DATE_FORMAT = "yyyyMMdd";
    private const int USER_VERSION_HEADER_OFFSET = 60;

    private const string STALE_LYRICS_FILTER =
        $"""
        "TrackId" NOT GLOB '{TrackIdentity.LOCAL_KEY_PREFIX}*'
        AND "TrackId" NOT IN (SELECT "TrackId" FROM "TrackOffsets")
        AND "TrackId" NOT IN (SELECT "TrackId" FROM "LyricsOverrides")
        """;

    /// <summary>Does nothing once finished, unless a Spotify Session appears again after a downgrade.</summary>
    public static void Run(string connectionString, bool backupFirst, TimeProvider timeProvider, ILogger logger)
    {
        string? databasePath = DatabaseMigrator.GetDatabaseFilePath(connectionString);
        if (databasePath is null)
        {
            return;
        }

        using (SqliteConnection connection = Open(connectionString))
        {
            long spotifySessions = CountSpotifySessions(connection);
            if (ReadMarker(connection) == 0 || spotifySessions > 0)
            {
                if (backupFirst && (spotifySessions > 0 || CountStaleLyrics(connection) > 0))
                {
                    Backup(connectionString, databasePath, logger);
                }

                Convert(connection, timeProvider.GetUtcNow(), logger);
            }

            if (ReadMarker(connection) < 0)
            {
                TryCompact(connection, logger);
            }
        }

        DeleteExpiredBackups(connectionString, timeProvider, logger);
    }

    /// <summary>
    /// Deletes every backup that still holds Spotify data once <see cref="BACKUP_LIFETIME_DAYS"/> have
    /// passed. Returns true when none is left to watch, or the conversion has not run.
    /// </summary>
    public static bool DeleteExpiredBackups(string connectionString, TimeProvider timeProvider, ILogger logger)
    {
        string? databasePath = DatabaseMigrator.GetDatabaseFilePath(connectionString);
        if (databasePath is null)
        {
            return true;
        }

        int marker;
        using (SqliteConnection connection = Open(connectionString))
        {
            marker = ReadMarker(connection);
        }

        if (marker == 0)
        {
            return true;
        }

        List<string> backups = DatabaseMigrator.FindBackups(databasePath)
            .Where(path => !IsBackupFreeOfSpotifyData(path))
            .ToList();
        DateOnly convertedOn = DateOnly.ParseExact(
            Math.Abs(marker).ToString(CultureInfo.InvariantCulture),
            MARKER_DATE_FORMAT,
            CultureInfo.InvariantCulture);
        DateOnly today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        if (today < convertedOn.AddDays(BACKUP_LIFETIME_DAYS))
        {
            return backups.Count == 0;
        }

        bool allDeleted = true;
        foreach (string path in backups)
        {
            if (DatabaseMigrator.TryDelete(path, logger))
            {
                logger.LogInformation("Deleted {BackupPath}, which held Spotify sign-in data", path);
            }
            else
            {
                allDeleted = false;
            }
        }

        return allDeleted;
    }

    private static void Backup(string connectionString, string databasePath, ILogger logger)
    {
        string backupPath =
            $"{databasePath}{DatabaseMigrator.BACKUP_INFIX}{BACKUP_NAME}{DatabaseMigrator.BACKUP_SUFFIX}";
        try
        {
            // The conversion is one transaction, so the database is always whole here and a copy
            // left by an interrupted attempt is never the better one.
            File.Delete(backupPath);
            DatabaseMigrator.CopyDatabase(connectionString, backupPath);
        }
        catch (Exception ex)
        {
            DatabaseMigrator.TryDelete(backupPath, logger);
            throw new InvalidOperationException(
                $"Could not back up the database to {backupPath} before removing Spotify data. "
                + "Free some disk space, or set Database__BackupBeforeMigrations=false to continue without a backup.",
                ex);
        }

        logger.LogInformation(
            "Backed up the database to {BackupPath} before removing Spotify data. It holds sign-in tokens and is deleted after {Days} days",
            backupPath,
            BACKUP_LIFETIME_DAYS);
    }

    private static void Convert(SqliteConnection connection, DateTimeOffset now, ILogger logger)
    {
        // Overwrites the old values with zeros instead of leaving them in free space until VACUUM.
        Execute(connection, null, "PRAGMA secure_delete = ON;");

        using SqliteTransaction transaction = connection.BeginTransaction();

        int sessions = Execute(
            connection,
            transaction,
            $"""
            UPDATE "UserSessions" SET
                "Kind" = '{nameof(SessionKind.Local)}',
                "DisplayName" = '{PLACEHOLDER_NAME}',
                "SpotifyUserId" = NULL,
                "Email" = NULL,
                "ProfileImageUrl" = NULL,
                "EncryptedAccessToken" = NULL,
                "EncryptedRefreshToken" = NULL,
                "SpotifyClientId" = NULL,
                "ExpiresAtUtc" = @never,
                "UpdatedAtUtc" = @now
            WHERE "Kind" <> '{nameof(SessionKind.Local)}';
            """,
            new SqliteParameter("@never", DateTimeOffset.MaxValue),
            new SqliteParameter("@now", now));

        // Tracks with an offset or a lyric fix keep their row: moving those to a local key needs
        // the title, artist and length it holds.
        int lyrics = Execute(connection, transaction, $"DELETE FROM \"CachedLyrics\" WHERE {STALE_LYRICS_FILTER};");
        Execute(connection, transaction, "DELETE FROM \"LogEntries\";");

        string date = now.UtcDateTime.ToString(MARKER_DATE_FORMAT, CultureInfo.InvariantCulture);
        Execute(connection, transaction, $"PRAGMA user_version = -{date};");
        transaction.Commit();

        logger.LogInformation(
            "Removed Spotify data: converted {Sessions} Session(s) to Local Sessions and deleted {Lyrics} cached lyrics",
            sessions,
            lyrics);
    }

    /// <summary>
    /// Rewrites the file so that no deleted value stays in it. The data is already converted, so a
    /// failure (a full disk, for example) does not stop the server; the next start tries again.
    /// </summary>
    private static void TryCompact(SqliteConnection connection, ILogger logger)
    {
        try
        {
            Execute(connection, null, "VACUUM;");
            if (Scalar(connection, "PRAGMA wal_checkpoint(TRUNCATE);") != 0)
            {
                logger.LogWarning("The database was busy, so its write-ahead log is cleared at the next start");
                return;
            }

            Execute(connection, null, $"PRAGMA user_version = {-ReadMarker(connection)};");
        }
        catch (SqliteException ex)
        {
            logger.LogWarning(ex, "Could not compact the database after removing Spotify data. The next start tries again");
        }
    }

    /// <summary>
    /// Reads <c>user_version</c> from the file header, because opening a copy of a write-ahead log
    /// database creates files beside it. Unreadable files count as holding Spotify data.
    /// </summary>
    private static bool IsBackupFreeOfSpotifyData(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            stream.Position = USER_VERSION_HEADER_OFFSET;
            Span<byte> value = stackalloc byte[sizeof(int)];
            stream.ReadExactly(value);
            return BinaryPrimitives.ReadInt32BigEndian(value) > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static SqliteConnection Open(string connectionString)
    {
        // Unpooled, so secure_delete does not outlive the step on a connection others reuse.
        SqliteConnection connection = new(
            new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static int ReadMarker(SqliteConnection connection) =>
        (int)Scalar(connection, "PRAGMA user_version;");

    private static long CountSpotifySessions(SqliteConnection connection) =>
        Scalar(connection, $"SELECT COUNT(*) FROM \"UserSessions\" WHERE \"Kind\" <> '{nameof(SessionKind.Local)}';");

    private static long CountStaleLyrics(SqliteConnection connection) =>
        Scalar(connection, $"SELECT COUNT(*) FROM \"CachedLyrics\" WHERE {STALE_LYRICS_FILTER};");

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static int Execute(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        params SqliteParameter[] parameters)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        return command.ExecuteNonQuery();
    }
}
