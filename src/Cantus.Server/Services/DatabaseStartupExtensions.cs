using Cantus.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cantus.Server.Services;

public static class DatabaseStartupExtensions
{
    // Off while the server can still sign in to Spotify. The change that removes Spotify (#187) turns it on.
    private static readonly bool _removeSpotifyData = false;

    /// <summary>
    /// Creates the SQLite database's directory when it does not exist yet, then applies
    /// pending migrations and one-time data changes. Runs before anything reads the database.
    /// </summary>
    public static void MigrateCantusDatabase(this IServiceProvider services)
    {
        using IServiceScope scope = services.CreateScope();
        IConfiguration config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        string dbConnStr = config.GetConnectionString("CantusDatabase") ?? "Data Source=cantus.db";
        EnsureDatabaseDirectoryExists(dbConnStr);

        CantusDbContext dbContext = scope.ServiceProvider.GetRequiredService<CantusDbContext>();
        bool backupBeforeMigrating = config.GetValue("Database:BackupBeforeMigrations", true);
        ILogger migrationLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Cantus.Database");
        DatabaseMigrator.Migrate(dbContext, backupBeforeMigrating, migrationLogger);

        if (_removeSpotifyData)
        {
            TimeProvider timeProvider = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            SpotifyDataRemoval.Run(dbConnStr, backupBeforeMigrating, timeProvider, migrationLogger);
        }
    }

    private static void EnsureDatabaseDirectoryExists(string dbConnStr)
    {
        SqliteConnectionStringBuilder connBuilder = new(dbConnStr);
        string dbPath = connBuilder.DataSource;
        if (string.IsNullOrWhiteSpace(dbPath) || dbPath.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string? dbDir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dbDir) && !Directory.Exists(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }
    }
}
