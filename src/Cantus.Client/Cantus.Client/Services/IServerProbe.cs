using System.Threading.Tasks;
using System.Threading;

namespace Cantus.Client.Services;

public interface IServerProbe
{
    /// <summary>Whether a Cantus server answers its health check at the base URL. Never throws for an unreachable server.</summary>
    Task<bool> IsReachableAsync(string baseUrl, CancellationToken cancellationToken = default);
}
