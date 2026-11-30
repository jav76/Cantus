using System.Threading;
using System.Threading.Tasks;
using Cantus.Core.Logging;

namespace Cantus.Client.Services;

/// <summary>Outcome of asking the server for a pairing code.</summary>
public enum DisplayPairingRequestStatus
{
    Created,
    RateLimited,
    Unavailable,
    Failed,
}

/// <summary>Outcome of a Display asking the server to remove it.</summary>
public enum DisplayLeaveStatus
{
    Left,

    /// <summary>The token no longer works: the Display was already removed.</summary>
    AlreadyGone,

    /// <summary>The server could not be reached or refused for another reason.</summary>
    Failed,
}

public sealed record DisplayPairingRequestResult(
    DisplayPairingRequestStatus Status,
    DisplayPairingCodePayload? Pairing = null);

/// <summary>
/// The REST side of pairing a Display: <c>POST /api/displays/pairings</c>, and
/// <c>DELETE /api/displays/self</c> for a Display leaving.
/// </summary>
[TraceLog]
public interface IDisplayPairingApi
{
    /// <summary>Starts a pairing for a live, unauthenticated hub connection.</summary>
    Task<DisplayPairingRequestResult> RequestPairingAsync(
        string connectionId,
        CancellationToken cancellationToken = default);

    /// <summary>Removes the Display that holds <paramref name="displayToken"/>.</summary>
    Task<DisplayLeaveStatus> LeaveAsync(
        [Redact] string displayToken,
        CancellationToken cancellationToken = default);
}
