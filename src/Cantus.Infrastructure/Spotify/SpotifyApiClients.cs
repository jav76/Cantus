using SpotifyAPI.Web;
using SpotifyAPI.Web.Http;

namespace Cantus.Infrastructure.Spotify;

/// <summary>
/// Spotify SDK clients that all share one HTTP connection pool. The SDK's own defaults
/// build a new <see cref="HttpClient"/> for every client, so creating one per playback
/// poll would open a new TLS connection each time and leave the old one for the finalizer.
/// </summary>
internal static class SpotifyApiClients
{
    // A bounded connection lifetime lets the shared pool pick up Spotify DNS changes.
    private static readonly TimeSpan ConnectionLifetime = TimeSpan.FromMinutes(5);

    private static readonly SpotifyClientConfig SharedConfig = SpotifyClientConfig
        .CreateDefault()
        .WithHTTPClient(new NetHttpClient(new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = ConnectionLifetime,
        })));

    public static SpotifyClient ForToken(string accessToken) => new(SharedConfig.WithToken(accessToken));

    public static OAuthClient CreateOAuthClient() => new(SharedConfig);
}
