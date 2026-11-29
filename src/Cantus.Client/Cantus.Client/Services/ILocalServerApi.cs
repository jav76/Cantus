using System.Threading.Tasks;
using System.Threading;

namespace Cantus.Client.Services;

public interface ILocalServerApi
{
    /// <summary>The version of the Cantus server answering at the base URL, or null when none answers.</summary>
    Task<string?> GetVersionAsync(string baseUrl, CancellationToken cancellationToken = default);

    /// <summary>Asks a server this app started to stop. False when it refuses or does not answer.</summary>
    Task<bool> RequestShutdownAsync(string baseUrl, string controlToken, CancellationToken cancellationToken = default);
}
