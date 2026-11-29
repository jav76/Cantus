using SpotifyAPI.Web;

namespace Cantus.Infrastructure.Spotify;

public sealed class SpotifyTokenClient : ISpotifyTokenClient
{
    private readonly OAuthClient _oauth = new();

    public Task<PKCETokenResponse> RequestTokenAsync(PKCETokenRequest request, CancellationToken cancellationToken) =>
        _oauth.RequestToken(request, cancellationToken);

    public Task<PKCETokenResponse> RefreshTokenAsync(PKCETokenRefreshRequest request, CancellationToken cancellationToken) =>
        _oauth.RequestToken(request, cancellationToken);

    public Task<PrivateUser> GetCurrentUserAsync(string accessToken, CancellationToken cancellationToken) =>
        new SpotifyClient(accessToken).UserProfile.Current(cancellationToken);
}
