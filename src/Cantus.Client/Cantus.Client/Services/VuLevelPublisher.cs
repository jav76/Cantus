using System;

namespace Cantus.Client.Services;

/// <summary>Receives the live bands of a meter that is capturing audio on this device.</summary>
public interface IVuLevelSink
{
    /// <param name="bands">Unsmoothed levels 0..1, valid only during the call.</param>
    /// <param name="nowMs">The meter's monotonic clock.</param>
    void Offer(ReadOnlySpan<float> bands, long nowMs);
}

/// <summary>
/// Uploads this device's live meter bands so the owner's other devices can show them. Sends
/// only while the server reports a listener, and at most one frame per
/// <see cref="MIN_INTERVAL_MS"/> (about 21 to 25 a second, under the 30 a second the server
/// relays). Each band travels as one byte; listeners smooth the frames themselves.
/// </summary>
public sealed class VuLevelPublisher : IVuLevelSink, IDisposable
{
    public const long MIN_INTERVAL_MS = 40;

    private readonly ISignalRPlaybackClient _client;
    private volatile bool _hasListeners;
    private long _lastSentMs = long.MinValue;

    public VuLevelPublisher(ISignalRPlaybackClient client)
    {
        _client = client;
        _client.VuLevelsDemandChanged += OnDemandChanged;
        _client.ConnectionStateChanged += OnConnectionStateChanged;
    }

    public bool HasListeners => _hasListeners;

    public void Offer(ReadOnlySpan<float> bands, long nowMs)
    {
        if (!_hasListeners)
        {
            return;
        }

        if (_lastSentMs != long.MinValue && nowMs >= _lastSentMs && nowMs - _lastSentMs < MIN_INTERVAL_MS)
        {
            return;
        }

        _lastSentMs = nowMs;
        _ = _client.PublishVuLevelsAsync(Quantize(bands));
    }

    public void Dispose()
    {
        _client.VuLevelsDemandChanged -= OnDemandChanged;
        _client.ConnectionStateChanged -= OnConnectionStateChanged;
    }

    internal static byte[] Quantize(ReadOnlySpan<float> bands)
    {
        byte[] frame = new byte[bands.Length];
        for (int i = 0; i < bands.Length; i++)
        {
            frame[i] = (byte)Math.Clamp(MathF.Round(bands[i] * 255f), 0f, 255f);
        }

        return frame;
    }

    private void OnDemandChanged(bool hasListeners) => _hasListeners = hasListeners;

    /// <summary>A new connection is told the demand again by the server, so forget the old one.</summary>
    private void OnConnectionStateChanged(string state)
    {
        if (state != "Connected")
        {
            _hasListeners = false;
        }
    }
}
