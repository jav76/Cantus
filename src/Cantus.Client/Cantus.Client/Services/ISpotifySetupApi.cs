using System.Threading.Tasks;
using System.Threading;

namespace Cantus.Client.Services;

/// <summary>How the server signs in to Spotify, from <c>GET /api/auth/spotify/setup</c>.</summary>
public sealed class SpotifySetupInfoPayload
{
    public bool ServerClientIdConfigured { get; set; }
    public bool UserClientIdsAllowed { get; set; }
    public string RedirectUri { get; set; } = string.Empty;
    public bool RedirectUriAccepted { get; set; }
    public string DashboardUrl { get; set; } = string.Empty;

    /// <summary>The server lets this computer's players be used without a Spotify account.</summary>
    public bool LocalSessionsEnabled { get; set; }

    /// <summary>Creating a Local Session needs the operator's join code.</summary>
    public bool LocalSessionJoinCodeRequired { get; set; }
}

public interface ISpotifySetupApi
{
    /// <summary>Returns null when the server cannot be reached or predates the setup endpoint.</summary>
    Task<SpotifySetupInfoPayload?> GetSetupInfoAsync(CancellationToken cancellationToken = default);
}
