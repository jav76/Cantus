using System.Threading.Tasks;
using System.Threading;

namespace Cantus.Client.Services;

public enum LocalServerStartResult
{
    /// <summary>This build ships no server, or the address is not this computer's default one.</summary>
    NotManaged,

    /// <summary>A Cantus server was already answering and was left alone.</summary>
    AlreadyRunning,

    /// <summary>The bundled server was started and answers.</summary>
    Started,

    /// <summary>The bundled server was started but did not answer in time, or could not be started.</summary>
    Failed,
}

public interface ILocalServer
{
    /// <summary>True when this app ships a server and would run it for the given address.</summary>
    bool Manages(string baseUrl);

    Task<LocalServerStartResult> EnsureRunningAsync(string baseUrl, CancellationToken cancellationToken = default);

    /// <summary>Stops the server this app started. False when none answers its control token.</summary>
    Task<bool> StopAsync(string baseUrl, CancellationToken cancellationToken = default);
}
