using SpotifyAPI.Web;

namespace Cantus.Infrastructure.Spotify;

public sealed class SpotifyTokenClient : ISpotifyTokenClient
{
    private readonly OAuthClient _oauth = SpotifyApiClients.CreateOAuthClient();

    public Task<PKCETokenResponse> RequestTokenAsync(PKCETokenRequest request, CancellationToken cancellationToken) =>
        _oauth.RequestToken(request, cancellationToken);

    public Task<PKCETokenResponse> RefreshTokenAsync(PKCETokenRefreshRequest request, CancellationToken cancellationToken) =>
        _oauth.RequestToken(request, cancellationToken);

    public Task<PrivateUser> GetCurrentUserAsync(string accessToken, CancellationToken cancellationToken) =>
        SpotifyApiClients.ForToken(accessToken).UserProfile.Current(cancellationToken);
}
