using Cantus.Infrastructure.Persistence;
using Cantus.Server.BackgroundServices;
using Cantus.Server.Tests.TestSupport;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Cantus.Server.Tests.BackgroundServices;

public sealed class SpotifyBackupCleanupTests
{
    [Fact]
    public async Task ARunningServer_DeletesTheBackupOnceItExpires_ThenStops()
    {
        using CantusWebApplicationFactory factory = new();
        using HttpClient client = factory.CreateClient();
        string connectionString = $"Data Source={factory.DatabasePath}";
        FakeTimeProvider time = new(new DateTimeOffset(2027, 1, 3, 12, 0, 0, TimeSpan.Zero));
        InsertSpotifySession(connectionString);
        SpotifyDataRemoval.Run(connectionString, backupFirst: true, time, NullLogger.Instance);
        string backup = $"{factory.DatabasePath}.pre-{SpotifyDataRemoval.BACKUP_NAME}.bak";
        File.Exists(backup).Should().BeTrue();

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:CantusDatabase"] = connectionString })
            .Build();
        using SpotifyBackupCleanup cleanup = new(configuration, time, NullLogger<SpotifyBackupCleanup>.Instance);
        await cleanup.StartAsync(CancellationToken.None);
        cleanup.ExecuteTask!.IsCompleted.Should().BeFalse("the backup is not due yet");
        File.Exists(backup).Should().BeTrue();

        time.Advance(TimeSpan.FromDays(SpotifyDataRemoval.BACKUP_LIFETIME_DAYS));

        await cleanup.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(10));
        File.Exists(backup).Should().BeFalse();
    }

    [Fact]
    public async Task Startup_LeavesSpotifySessionsAlone_WhileSpotifySignInExists()
    {
        using CantusWebApplicationFactory factory = new();
        using (HttpClient first = factory.CreateClient())
        {
            InsertSpotifySession($"Data Source={factory.DatabasePath}");
        }

        await using Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> restarted =
            factory.WithWebHostBuilder(_ => { });
        using HttpClient second = restarted.CreateClient();

        using SqliteConnection connection = new($"Data Source={factory.DatabasePath}");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Kind FROM UserSessions";
        command.ExecuteScalar().Should().Be("Spotify");
    }

    private static void InsertSpotifySession(string connectionString)
    {
        using SqliteConnection connection = new(connectionString);
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO UserSessions (Id, Kind, SpotifyUserId, DisplayName, ExpiresAtUtc, CreatedAtUtc, UpdatedAtUtc) "
            + "VALUES ('s', 'Spotify', 'u', 'Someone', '2026-06-01 01:00:00+00:00', '2026-06-01 00:00:00+00:00', "
            + "'2026-06-01 00:00:00+00:00')";
        command.ExecuteNonQuery();
    }
}
