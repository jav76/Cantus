using System.CommandLine;
using System.Net;
using Cantus.Core.Logging;
using Cantus.Infrastructure;
using Cantus.Infrastructure.Logging;
using Cantus.Infrastructure.Persistence;
using Cantus.Server.BackgroundServices;
using Cantus.Server.Endpoints;
using Cantus.Server.Hubs;
using Cantus.Server.Middleware;
using Cantus.Server.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scalar.AspNetCore;

// 1. CLI Parsing via System.CommandLine
Option<string> logConfigOption = new("--log-configuration", "-l")
{
    Description = "Specify logging configuration level (none, debug, trace)."
};

RootCommand rootCommand = new("Cantus - Real-Time Spotify Synced Lyrics Server")
{
    logConfigOption
};
rootCommand.TreatUnmatchedTokensAsErrors = false;

ParseResult parseResult = rootCommand.Parse(args);
string? logConfigValue = parseResult.GetValue(logConfigOption);

string? logConfigRaw = !string.IsNullOrWhiteSpace(logConfigValue)
    ? logConfigValue
    : Environment.GetEnvironmentVariable("CANTUS_LOG_CONFIGURATION");

LoggingConfiguration loggingConfig = CantusLoggingManager.ParseConfiguration(logConfigRaw);

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// 2. Logging Framework Configuration (log4net & Microsoft.Extensions.Logging)
string connStr = builder.Configuration.GetConnectionString("CantusDatabase") ?? "Data Source=cantus.db";
CantusLoggingManager.InitializeServer(loggingConfig, connStr);

LogLevel minLogLevel = loggingConfig switch
{
    LoggingConfiguration.None => LogLevel.Information,
    LoggingConfiguration.Debug => LogLevel.Debug,
    LoggingConfiguration.Trace => LogLevel.Trace,
    _ => LogLevel.Information
};

builder.Logging.ClearProviders();
builder.Logging.SetMinimumLevel(minLogLevel);
builder.Services.Configure<LoggerFilterOptions>(options =>
{
    options.MinLevel = minLogLevel;
    options.Rules.Clear();
    if (loggingConfig is LoggingConfiguration.None)
    {
        options.Rules.Add(new LoggerFilterRule(null, null, LogLevel.Information, null));
        options.Rules.Add(new LoggerFilterRule(null, "Microsoft", LogLevel.Warning, null));
        options.Rules.Add(new LoggerFilterRule(null, "System", LogLevel.Warning, null));
    }
    else if (loggingConfig is LoggingConfiguration.Debug)
    {
        options.Rules.Add(new LoggerFilterRule(null, null, LogLevel.Debug, null));
        options.Rules.Add(new LoggerFilterRule(null, "Microsoft", LogLevel.Information, null));
        options.Rules.Add(new LoggerFilterRule(null, "System", LogLevel.Information, null));
    }
    else if (loggingConfig is LoggingConfiguration.Trace)
    {
        options.Rules.Add(new LoggerFilterRule(null, null, LogLevel.Trace, null));
    }
});
builder.Logging.AddProvider(new Log4NetLoggerProvider());

// 3. Exception Handling Services
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

// 4. Data Directory & Data Protection Key Persistence
string? dataDir = Environment.GetEnvironmentVariable("DATA_DIR")
    ?? (Directory.Exists("/app/data") ? "/app/data" : null);

IReadOnlyList<string> inaccessiblePaths = DataDirectoryAccessCheck.FindInaccessiblePaths(dataDir, connStr);
if (inaccessiblePaths.Count > 0)
{
    using ILoggerFactory startupLoggerFactory = LoggerFactory.Create(logging => logging.AddProvider(new Log4NetLoggerProvider()));
    startupLoggerFactory.CreateLogger("Cantus.Startup").LogCritical(
        "{Message}",
        DataDirectoryAccessCheck.BuildFixMessage(
            inaccessiblePaths,
            dataDir,
            DataDirectoryAccessCheck.GetCurrentUserId(),
            builder.Configuration.GetValue<bool>("DOTNET_RUNNING_IN_CONTAINER")));
    Environment.ExitCode = 1;
    return;
}

if (!string.IsNullOrEmpty(dataDir))
{
    Directory.CreateDirectory(dataDir);
    string keysDir = Path.Combine(dataDir, "keys");
    Directory.CreateDirectory(keysDir);

    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keysDir))
        .SetApplicationName("Cantus");
}
else
{
    builder.Services.AddDataProtection()
        .SetApplicationName("Cantus");
}

// 5. Core & Infrastructure Services
builder.Services.AddCantusInfrastructure(builder.Configuration);

// 6. Server Options, URL Resolver & In-Memory Registry
builder.Services.Configure<PlaybackPollerOptions>(
    builder.Configuration.GetSection(PlaybackPollerOptions.SECTION_NAME));
builder.Services.AddSingleton<IPlaybackSessionRegistry, PlaybackSessionRegistry>();
builder.Services.AddSingleton<IVuLevelRelay, VuLevelRelay>();
builder.Services.AddSingleton<IHostUrlResolver, HostUrlResolver>();
builder.Services.AddSingleton<ISessionTokenResolver, SessionTokenResolver>();
builder.Services.AddScoped<ICredentialResolver, CredentialResolver>();
builder.Services.AddDisplayPairing(builder.Configuration);
builder.Services.AddLocalSessions(builder.Configuration);
builder.Services.AddSongLookup();
builder.Services.AddScoped<SongPlaybackService>();
builder.Services.AddScoped<ISongPlaybackService>(sp =>
    new TraceLoggingSongPlaybackServiceDecorator(
        sp.GetRequiredService<SongPlaybackService>(),
        sp.GetRequiredService<ILogger<TraceLoggingSongPlaybackServiceDecorator>>()));

// 7. Reverse Proxy & Forwarded Headers
// Forwarded headers are only honoured from proxies the operator trusts.
// Trusting every remote address (the previous KnownProxies/KnownIPNetworks
// clear) lets any client spoof X-Forwarded-For and X-Forwarded-Proto, which
// feed host URL resolution and request logging. The ASP.NET default trusts
// loopback only; proxies elsewhere (containers, another host) are opted in
// by address or network, or wholesale via TrustAllProxies when the server
// is not directly reachable by clients.
bool trustAllProxies = builder.Configuration.GetValue<bool>("ForwardedHeaders:TrustAllProxies");
string[] knownProxies = builder.Configuration
    .GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? Array.Empty<string>();
string[] knownNetworks = builder.Configuration
    .GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? Array.Empty<string>();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.All;

    if (trustAllProxies)
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        return;
    }

    foreach (string proxy in knownProxies)
    {
        if (IPAddress.TryParse(proxy, out IPAddress? address))
        {
            options.KnownProxies.Add(address);
        }
    }

    foreach (string network in knownNetworks)
    {
        if (System.Net.IPNetwork.TryParse(network, out System.Net.IPNetwork parsedNetwork))
        {
            options.KnownIPNetworks.Add(parsedNetwork);
        }
    }
});

// 8. SignalR & Background Services
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
});

builder.Services.AddHostedService<ActiveUsersPlaybackMonitor>();

// 9. CORS Policy
// Cross-origin callers are opt-in. The bundled web client is served from this
// same origin and so needs no CORS grant at all; the previous policy combined
// AllowCredentials with SetIsOriginAllowed(_ => true), which reflects back any
// requesting origin and let any site a user happened to visit call this server
// with their session credentials and read the responses. Operators hosting the
// client separately list those origins in Cors:AllowedOrigins.
string[] allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// 10. OpenAPI & Documentation
builder.Services.AddOpenApi();

WebApplication app = builder.Build();

// 11. Exception Handler & Reverse Proxy Middleware
app.UseExceptionHandler();
app.UseForwardedHeaders();

// 12. Ensure Database Directory Exists & Run Migrations
using (IServiceScope scope = app.Services.CreateScope())
{
    IConfiguration config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
    string dbConnStr = config.GetConnectionString("CantusDatabase") ?? "Data Source=cantus.db";
    SqliteConnectionStringBuilder connBuilder = new(dbConnStr);
    string dbPath = connBuilder.DataSource;
    if (!string.IsNullOrWhiteSpace(dbPath) && !dbPath.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
    {
        string? dbDir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dbDir) && !Directory.Exists(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }
    }

    CantusDbContext dbContext = scope.ServiceProvider.GetRequiredService<CantusDbContext>();
    bool backupBeforeMigrating = config.GetValue("Database:BackupBeforeMigrations", true);
    ILogger migrationLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Cantus.Database");
    DatabaseMigrator.Migrate(dbContext, backupBeforeMigrating, migrationLogger);
}

// 13. OpenAPI Endpoints
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(options =>
    {
        options.Title = "Cantus Real-Time Lyrics API";
        options.Theme = ScalarTheme.Purple;
    });
}

// 14. Static Files & Routing
app.UseCors();
app.UseRateLimiter();
app.UseDefaultFiles();

FileExtensionContentTypeProvider contentTypeProvider = new();
contentTypeProvider.Mappings[".dat"] = "application/octet-stream";
contentTypeProvider.Mappings[".wasm"] = "application/wasm";
contentTypeProvider.Mappings[".dll"] = "application/octet-stream";
contentTypeProvider.Mappings[".pdb"] = "application/octet-stream";
contentTypeProvider.Mappings[".uprimarker"] = "text/plain";
contentTypeProvider.Mappings[".manifest"] = "text/plain";
contentTypeProvider.Mappings[".blat"] = "application/octet-stream";
contentTypeProvider.Mappings[".woff"] = "font/woff";
contentTypeProvider.Mappings[".woff2"] = "font/woff2";
contentTypeProvider.Mappings[".ttf"] = "font/ttf";

StaticFileOptions CreateStaticFileOptions() => new()
{
    ContentTypeProvider = contentTypeProvider,
    ServeUnknownFileTypes = true,
    DefaultContentType = "application/octet-stream"
};

app.UsePrecompressedStaticFiles(app.Environment.WebRootFileProvider, CreateStaticFileOptions());

// 15. SignalR Hub Mapping
app.MapHub<PlaybackHub>("/hubs/playback");

// 16. REST API Route Groups
app.MapAuthEndpoints();
app.MapLyricsEndpoints();
app.MapDisplayEndpoints();
app.MapSongLookupEndpoints();
app.MapHealthEndpoints();
app.MapLocalServerEndpoints(app.Configuration);

// 17. SPA Fallback
app.MapPrecompressedFallbackToFile("index.html", app.Environment.WebRootFileProvider, CreateStaticFileOptions());

await app.RunAsync();

// Make Program accessible to WebApplicationFactory in tests
public partial class Program { }
