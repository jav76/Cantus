using System.CommandLine;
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
using Microsoft.AspNetCore.StaticFiles;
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

builder.Logging.AddCantusServerLogging(loggingConfig);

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
builder.Services.AddLocalSessions(builder.Configuration, dataDir);
builder.Services.AddSongLookup();
builder.Services.AddScoped<SongPlaybackService>();
builder.Services.AddScoped<ISongPlaybackService>(sp =>
    new TraceLoggingSongPlaybackServiceDecorator(
        sp.GetRequiredService<SongPlaybackService>(),
        sp.GetRequiredService<ILogger<TraceLoggingSongPlaybackServiceDecorator>>()));

// 7. Reverse Proxy & Forwarded Headers
builder.Services.AddTrustedForwardedHeaders(builder.Configuration);

// 8. SignalR & Background Services
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
});

builder.Services.AddHostedService<ActiveUsersPlaybackMonitor>();
builder.Services.AddHostedService<SpotifyBackupCleanup>();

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
app.Services.MigrateCantusDatabase();
app.Services.LogLocalSessionAccess();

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
