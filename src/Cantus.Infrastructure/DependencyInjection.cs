using System.ComponentModel.DataAnnotations;
using Cantus.Core.Interfaces;
using Cantus.Infrastructure.CoverArt;
using Cantus.Infrastructure.Displays;
using Cantus.Infrastructure.Lyrics;
using Cantus.Infrastructure.Lyrics.Lookup;
using Cantus.Infrastructure.Persistence;
using Cantus.Infrastructure.Security;
using Cantus.Infrastructure.Sessions;
using Cantus.Infrastructure.Spotify;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Cantus.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCantusInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // 1. Configure Options
        services.Configure<SpotifyOptions>(
            configuration.GetSection(SpotifyOptions.SECTION_NAME));

        // Configuration binding APPENDS to collection defaults instead of
        // replacing them, so every scope listed in both SpotifyOptions.Scopes
        // and appsettings.json ends up in the authorize URL twice. Dedupe once
        // here so every consumer sees a clean list.
        services.PostConfigure<SpotifyOptions>(options =>
        {
            options.Scopes = options.Scopes.Distinct(StringComparer.Ordinal).ToList();
        });

        services.Configure<LrclibOptions>(
            configuration.GetSection(LrclibOptions.SECTION_NAME));
        services.Configure<NeteaseOptions>(
            configuration.GetSection(NeteaseOptions.SECTION_NAME));
        services.Configure<LyricsCacheOptions>(
            configuration.GetSection(LyricsCacheOptions.SECTION_NAME));
        services.Configure<CoverArtOptions>(
            configuration.GetSection(CoverArtOptions.SECTION_NAME));
        services.AddOptions<SongLookupOptions>()
            .Bind(configuration.GetSection(SongLookupOptions.SECTION_NAME))
            .Validate(
                options => Validator.TryValidateObject(
                    options,
                    new ValidationContext(options),
                    validationResults: null,
                    validateAllProperties: true),
                $"{SongLookupOptions.SECTION_NAME} values are outside their allowed ranges.")
            .ValidateOnStart();

        // 2. Persistence (SQLite EF Core)
        string connectionString = configuration.GetConnectionString("CantusDatabase")
            ?? "Data Source=cantus.db";

        // The interceptor keeps the in-memory lyrics search index in step with
        // every cache and override write.
        services.AddSingleton<LyricsSearchIndex>();
        services.AddSingleton<LyricsCorpusChangeInterceptor>();
        services.AddDbContext<CantusDbContext>((sp, options) =>
            options
                .UseSqlite(connectionString)
                .AddInterceptors(sp.GetRequiredService<LyricsCorpusChangeInterceptor>()));

        // 3. Security & Data Protection
        services.AddDataProtection();
        services.AddSingleton<ITokenEncryptionService, DataProtectionTokenEncryptionService>();

        // 4. Clock
        services.AddSingleton(TimeProvider.System);

        // 5. Lyrics Services
        services.AddScoped<SqliteLyricsCacheRepository>();
        services.AddScoped<ILyricsCacheRepository>(sp =>
            new TraceLoggingLyricsCacheRepositoryDecorator(
                sp.GetRequiredService<SqliteLyricsCacheRepository>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingLyricsCacheRepositoryDecorator>>()));

        // The gate state is shared; each pipeline gets a new handler from the
        // factory, because a reused handler already has an InnerHandler when
        // IHttpClientFactory rebuilds the pipeline.
        services.AddSingleton<ProviderRateGate>();

        services.AddHttpClient<LrclibLyricsProvider>((sp, client) =>
        {
            LrclibOptions options = sp.GetRequiredService<IOptions<LrclibOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        })
        .AddHttpMessageHandler(sp => new ProviderRateGateHandler(
            LrclibLyricsProvider.PROVIDER_NAME,
            sp.GetRequiredService<ProviderRateGate>()));

        services.AddHttpClient<NeteaseLyricsProvider>((sp, client) =>
        {
            NeteaseOptions options = sp.GetRequiredService<IOptions<NeteaseOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl);
            // NetEase's unofficial endpoints expect browser-like headers.
            client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", options.BaseUrl);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        })
        .AddHttpMessageHandler(sp => new ProviderRateGateHandler(
            NeteaseLyricsProvider.PROVIDER_NAME,
            sp.GetRequiredService<ProviderRateGate>()));

        // Ordered lyrics fallback chain: LRCLIB first, then any enabled
        // fallback providers. CachedLyricsService walks this list in order.
        services.AddScoped<IReadOnlyList<ILyricsFetchProvider>>(sp =>
        {
            List<ILyricsFetchProvider> providers = new()
            {
                sp.GetRequiredService<LrclibLyricsProvider>()
            };

            NeteaseOptions neteaseOptions = sp.GetRequiredService<IOptions<NeteaseOptions>>().Value;
            if (neteaseOptions.Enabled)
            {
                providers.Add(sp.GetRequiredService<NeteaseLyricsProvider>());
            }

            return providers;
        });

        services.AddScoped<LyricsCandidateService>();
        services.AddScoped<CachedLyricsService>();
        services.AddScoped<ILyricsProvider>(sp =>
            new TraceLoggingLyricsProviderDecorator(
                sp.GetRequiredService<CachedLyricsService>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingLyricsProviderDecorator>>()));
        services.AddScoped<LyricsOverrideService>();

        services.AddScoped<SqliteLyricsCorpusReader>();
        services.AddScoped<ILyricsCorpusReader>(sp =>
            new TraceLoggingLyricsCorpusReaderDecorator(
                sp.GetRequiredService<SqliteLyricsCorpusReader>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingLyricsCorpusReaderDecorator>>()));

        services.AddSingleton<SongLookupQueryCache>();
        services.AddSingleton<SongLookupBudget>();
        services.AddScoped<SongLookupService>();
        services.AddScoped<ISongLookupService>(sp =>
            new TraceLoggingSongLookupServiceDecorator(
                sp.GetRequiredService<SongLookupService>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingSongLookupServiceDecorator>>()));

        // 6. Cover art from the open catalogue
        services.AddKeyedSingleton(
            MusicBrainzClient.PROVIDER_NAME,
            (sp, _) => new RequestPacer(sp.GetRequiredService<TimeProvider>(), MusicBrainzClient.MinimumRequestInterval));

        // The gate is added first so a request refused during a pause does not wait for a turn.
        services.AddHttpClient<MusicBrainzClient>((sp, client) =>
        {
            CoverArtOptions options = sp.GetRequiredService<IOptions<CoverArtOptions>>().Value;
            client.BaseAddress = new Uri(options.MusicBrainzBaseUrl);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        })
        .AddHttpMessageHandler(sp => new ProviderRateGateHandler(
            MusicBrainzClient.PROVIDER_NAME,
            sp.GetRequiredService<ProviderRateGate>()))
        .AddHttpMessageHandler(sp => new RequestPacingHandler(
            sp.GetRequiredKeyedService<RequestPacer>(MusicBrainzClient.PROVIDER_NAME)));

        services.AddHttpClient<CoverArtArchiveClient>((sp, client) =>
        {
            CoverArtOptions options = sp.GetRequiredService<IOptions<CoverArtOptions>>().Value;
            client.BaseAddress = new Uri(options.CoverArtArchiveBaseUrl);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        })
        .AddHttpMessageHandler(sp => new ProviderRateGateHandler(
            CoverArtArchiveClient.PROVIDER_NAME,
            sp.GetRequiredService<ProviderRateGate>()));

        services.AddScoped<ICoverArtCacheRepository, SqliteCoverArtCacheRepository>();
        services.AddScoped<ICoverArtCatalog, MusicBrainzCoverArtCatalog>();
        services.AddScoped<CachedCoverArtService>();
        services.AddScoped<ICoverArtService>(sp =>
            new TraceLoggingCoverArtServiceDecorator(
                sp.GetRequiredService<CachedCoverArtService>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingCoverArtServiceDecorator>>()));

        // 7. Spotify Services
        services.AddScoped<SpotifyAuthService>();
        services.AddScoped<ISpotifyAuthService>(sp =>
            new TraceLoggingSpotifyAuthServiceDecorator(
                sp.GetRequiredService<SpotifyAuthService>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingSpotifyAuthServiceDecorator>>()));

        services.AddSingleton<SpotifyRateLimitGate>();
        services.AddScoped<SpotifyPlayerClient>();
        services.AddScoped<ISpotifyPlayerClient>(sp =>
            new TraceLoggingSpotifyPlayerClientDecorator(
                sp.GetRequiredService<SpotifyPlayerClient>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingSpotifyPlayerClientDecorator>>()));
        services.AddScoped<SpotifyCatalogClient>();
        services.AddScoped<ISpotifyCatalogClient>(sp =>
            new TraceLoggingSpotifyCatalogClientDecorator(
                sp.GetRequiredService<SpotifyCatalogClient>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingSpotifyCatalogClientDecorator>>()));
        services.AddScoped<SpotifyTrackResolver>();

        // 8. Displays
        services.AddScoped<DisplayService>();
        services.AddScoped<IDisplayService>(sp =>
            new TraceLoggingDisplayServiceDecorator(
                sp.GetRequiredService<DisplayService>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingDisplayServiceDecorator>>()));

        // 9. Sessions of every kind
        services.AddScoped<SessionService>();
        services.AddScoped<ISessionService>(sp =>
            new TraceLoggingSessionServiceDecorator(
                sp.GetRequiredService<SessionService>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TraceLoggingSessionServiceDecorator>>()));

        // 10. Local Sessions (options are bound by the server's AddLocalSessions)
        services.AddScoped<ILocalSessionService, LocalSessionService>();

        return services;
    }
}
