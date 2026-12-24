using Cantus.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cantus.Server.BackgroundServices;

/// <summary>
/// Deletes database backups that hold Spotify data on time, even when the server is never restarted.
/// Stops as soon as none is left.
/// </summary>
public sealed class SpotifyBackupCleanup : BackgroundService
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly string _connectionString;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SpotifyBackupCleanup> _logger;

    public SpotifyBackupCleanup(
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<SpotifyBackupCleanup> logger)
    {
        _connectionString = configuration.GetConnectionString("CantusDatabase") ?? "Data Source=cantus.db";
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(CheckInterval, _timeProvider);
        while (!IsDone() && await timer.WaitForNextTickAsync(stoppingToken))
        {
        }
    }

    private bool IsDone()
    {
        try
        {
            return SpotifyDataRemoval.DeleteExpiredBackups(_connectionString, _timeProvider, _logger);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not check for database backups that hold Spotify data");
            return false;
        }
    }
}
