using Cantus.Core.Models;
using Cantus.Server.Models;

namespace Cantus.Server.Services;

/// <summary>The result of a publish, sent to the client as an int.</summary>
public enum LocalPublishResult
{
    Accepted = 0,
    NotLocalSession = 1,
    NotPublisher = 2,
    RateLimited = 3,
    Invalid = 4
}

public interface ILocalPlaybackIngest
{
    /// <summary>
    /// Validates, rate-limits and queues one publish. Never waits on a lyrics fetch, because
    /// SignalR runs one invocation per connection at a time and the client's clock sync shares it.
    /// </summary>
    LocalPublishResult Submit(string connectionId, UserSession session, LocalPlaybackUpdateDto? update);

    /// <summary>Drops a closed connection's state and releases its publisher claim.</summary>
    void ReleaseConnection(string connectionId);

    /// <summary>
    /// Drops everything held for a Session that ended, refuses publishes for it that were already
    /// in flight, and completes once its worker has stopped, so a caller that then tells clients
    /// the Session ended cannot be overtaken by a broadcast from an apply that was still running.
    /// </summary>
    Task ForgetAsync(string sessionId);

    /// <summary>
    /// True once a Session's publisher left and the grace period ended with no new one, until a
    /// connection publishes again.
    /// </summary>
    bool IsPublisherOffline(string sessionId);
}
