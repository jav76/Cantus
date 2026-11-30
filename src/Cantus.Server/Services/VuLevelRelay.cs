namespace Cantus.Server.Services;

/// <summary>
/// One publisher per owner, so two capturing desktops never interleave frames on a listener's
/// meter. Another connection takes over once the publisher has sent nothing for
/// <see cref="PUBLISHER_HANDOVER_MS"/>. Each publisher gets a token bucket of
/// <see cref="BURST_FRAMES"/> refilled at <see cref="MAX_FRAMES_PER_SECOND"/>, which absorbs
/// frames bunched up by the network without letting a client flood its listeners.
/// </summary>
public sealed class VuLevelRelay : IVuLevelRelay
{
    public const int MAX_FRAMES_PER_SECOND = 30;
    public const int BURST_FRAMES = 10;
    public const long PUBLISHER_HANDOVER_MS = 1000;

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _listenerOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _listenersByOwner = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Publisher> _publishers = new(StringComparer.Ordinal);

    public VuLevelRelay(TimeProvider time)
    {
        _time = time;
    }

    public bool SetListening(string connectionId, string ownerId, bool isListening)
    {
        lock (_gate)
        {
            bool hadListeners = HasListenersLocked(ownerId);
            RemoveListenerLocked(connectionId);
            if (isListening)
            {
                _listenerOwners[connectionId] = ownerId;
                if (!_listenersByOwner.TryGetValue(ownerId, out HashSet<string>? listeners))
                {
                    listeners = new HashSet<string>(StringComparer.Ordinal);
                    _listenersByOwner[ownerId] = listeners;
                }

                listeners.Add(connectionId);
            }

            return hadListeners != HasListenersLocked(ownerId);
        }
    }

    public bool RemoveConnection(string connectionId, out string? ownerId)
    {
        lock (_gate)
        {
            foreach (KeyValuePair<string, Publisher> entry in _publishers)
            {
                if (entry.Value.ConnectionId == connectionId)
                {
                    _publishers.Remove(entry.Key);
                    break;
                }
            }

            ownerId = RemoveListenerLocked(connectionId);
            return ownerId is not null && !HasListenersLocked(ownerId);
        }
    }

    public bool HasListeners(string ownerId)
    {
        lock (_gate)
        {
            return HasListenersLocked(ownerId);
        }
    }

    public IReadOnlyList<string> GetListeners(string ownerId, string excludeConnectionId)
    {
        lock (_gate)
        {
            if (!_listenersByOwner.TryGetValue(ownerId, out HashSet<string>? listeners))
            {
                return [];
            }

            List<string> result = new(listeners.Count);
            foreach (string listener in listeners)
            {
                if (listener != excludeConnectionId)
                {
                    result.Add(listener);
                }
            }

            return result;
        }
    }

    public bool TryAcceptFrame(string connectionId, string ownerId)
    {
        long nowMs = _time.GetUtcNow().ToUnixTimeMilliseconds();
        lock (_gate)
        {
            if (!_publishers.TryGetValue(ownerId, out Publisher? publisher)
                || (publisher.ConnectionId != connectionId && nowMs - publisher.LastFrameMs >= PUBLISHER_HANDOVER_MS))
            {
                publisher = new Publisher(connectionId, nowMs);
                _publishers[ownerId] = publisher;
            }
            else if (publisher.ConnectionId != connectionId)
            {
                return false;
            }

            double refill = (nowMs - publisher.LastFrameMs) * MAX_FRAMES_PER_SECOND / 1000.0;
            publisher.Tokens = Math.Min(BURST_FRAMES, publisher.Tokens + Math.Max(0, refill));
            publisher.LastFrameMs = nowMs;
            if (publisher.Tokens < 1)
            {
                return false;
            }

            publisher.Tokens -= 1;
            return true;
        }
    }

    private bool HasListenersLocked(string ownerId) =>
        _listenersByOwner.TryGetValue(ownerId, out HashSet<string>? listeners) && listeners.Count > 0;

    private string? RemoveListenerLocked(string connectionId)
    {
        if (!_listenerOwners.Remove(connectionId, out string? ownerId))
        {
            return null;
        }

        if (_listenersByOwner.TryGetValue(ownerId, out HashSet<string>? listeners))
        {
            listeners.Remove(connectionId);
            if (listeners.Count == 0)
            {
                _listenersByOwner.Remove(ownerId);
            }
        }

        return ownerId;
    }

    private sealed class Publisher
    {
        public Publisher(string connectionId, long nowMs)
        {
            ConnectionId = connectionId;
            LastFrameMs = nowMs;
            Tokens = BURST_FRAMES;
        }

        public string ConnectionId { get; }

        public long LastFrameMs { get; set; }

        public double Tokens { get; set; }
    }
}
