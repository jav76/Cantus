using System.Collections.Generic;

namespace Cantus.Client.Services;

/// <summary>What the bundled server is started with.</summary>
/// <param name="BaseUrl">The loopback address the server listens on.</param>
/// <param name="ControlToken">The secret that lets this app stop the server later.</param>
public sealed record LocalServerLaunch(LocalServerBundle Bundle, string BaseUrl, string ControlToken)
{
    public IReadOnlyList<string> Arguments => new[] { "--contentRoot", Bundle.ServerDirectory };

    /// <summary>
    /// The server's settings for a per-user install: loopback only, data under the user's profile,
    /// and this computer's players allowed without a join code, since nothing off this computer can
    /// reach the server.
    /// </summary>
    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>
    {
        ["ASPNETCORE_URLS"] = BaseUrl,
        ["ASPNETCORE_ENVIRONMENT"] = "Production",
        ["DATA_DIR"] = Bundle.DataDirectory,
        ["ConnectionStrings__CantusDatabase"] = $"Data Source={Bundle.DatabasePath}",
        ["LocalServer__ControlToken"] = ControlToken,
        ["LocalSessions__Enabled"] = "true",
        ["LocalSessions__AllowWithoutJoinCode"] = "true",
    };
}

public interface ILocalServerProcess
{
    /// <summary>False when another program already listens on the server's address, so starting it would fail.</summary>
    bool IsAddressFree(string baseUrl);

    /// <summary>Starts the server so that it outlives this app. Throws when it cannot be started.</summary>
    void StartDetached(LocalServerLaunch launch);
}
