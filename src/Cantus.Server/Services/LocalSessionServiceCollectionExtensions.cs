using System.Threading.RateLimiting;
using Cantus.Infrastructure.Persistence;
using Cantus.Infrastructure.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cantus.Server.Services;

public static class LocalSessionServiceCollectionExtensions
{
    /// <summary>
    /// Registers Local Session settings, the publish ingest, applier and cover art backfill, and
    /// the creation rate limit: a fixed window per client address, which never uses the request path.
    /// </summary>
    /// <param name="dataDirectory">Where a generated join code is kept. Null means beside the database.</param>
    public static IServiceCollection AddLocalSessions(
        this IServiceCollection services,
        IConfiguration configuration,
        string? dataDirectory)
    {
        services.AddSingleton(sp => new GeneratedJoinCode(
            string.IsNullOrEmpty(dataDirectory)
                ? GetDatabaseDirectory(sp.GetRequiredService<IConfiguration>())
                : dataDirectory));
        services.AddSingleton<IPostConfigureOptions<LocalSessionOptions>, GeneratedJoinCodeSetup>();
        services.AddOptions<LocalSessionOptions>()
            .Bind(configuration.GetSection(LocalSessionOptions.SECTION_NAME))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IPlaybackUpdateApplier, PlaybackUpdateApplier>();
        services.AddSingleton<ICoverArtBackfill, CoverArtBackfill>();
        services.AddSingleton<ILocalPlaybackIngest, LocalPlaybackIngest>();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(LocalSessionOptions.RATE_LIMIT_POLICY, GetClientAddressPartition);
        });

        return services;
    }

    /// <summary>
    /// Tells the operator how people can create a Local Session. Runs at every start, because a new
    /// container starts with an empty log.
    /// </summary>
    public static void LogLocalSessionAccess(this IServiceProvider services)
    {
        LocalSessionOptions options = services.GetRequiredService<IOptions<LocalSessionOptions>>().Value;
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Cantus.LocalSessions");
        if (!options.Enabled)
        {
            logger.LogWarning(
                "LocalSessions__Enabled is false, so nobody can sign in with their computer's players, or send "
                + "playback from them. With Spotify support removed, that is the only way to sign in to this "
                + "server. Remove the setting to turn Local Sessions on");
            return;
        }

        if (!options.RequiresJoinCode)
        {
            logger.LogWarning(
                "LocalSessions__AllowWithoutJoinCode is true, so anyone who can reach this server can create a Local Session");
            return;
        }

        GeneratedJoinCode generated = services.GetRequiredService<GeneratedJoinCode>();
        if (generated.IsUsedBy(options))
        {
            logger.LogInformation(
                "Join code: {JoinCode} (needed to use this computer's players with this server; saved in {Path})",
                options.JoinCode,
                generated.FilePath ?? "memory only");
        }
    }

    private static string? GetDatabaseDirectory(IConfiguration configuration) =>
        Path.GetDirectoryName(DatabaseMigrator.GetDatabaseFilePath(
            configuration.GetConnectionString("CantusDatabase") ?? "Data Source=cantus.db"));

    private static RateLimitPartition<string> GetClientAddressPartition(HttpContext httpContext)
    {
        LocalSessionOptions localOptions = httpContext.RequestServices
            .GetRequiredService<IOptions<LocalSessionOptions>>()
            .Value;
        string partitionKey = ClientAddressPartition.GetKey(httpContext.Connection.RemoteIpAddress);

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = localOptions.RateLimitPermitLimit,
            Window = TimeSpan.FromSeconds(localOptions.RateLimitWindowSeconds),
            QueueLimit = 0
        });
    }
}
