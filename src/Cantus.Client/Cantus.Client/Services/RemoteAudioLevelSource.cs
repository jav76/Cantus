using System;
using System.Threading;
using System.Threading.Tasks;

namespace Cantus.Client.Services;

/// <summary>
/// Levels captured on another of the owner's devices and relayed by the server. Starting tells
/// the server this connection is listening (again after every reconnect, since a new
/// connection starts unregistered); only the newest frame is kept, so a late burst never
/// replays old audio.
/// </summary>
public sealed class RemoteAudioLevelSource : IAudioLevelSource
{
    private readonly ISignalRPlaybackClient _client;
    private readonly object _gate = new();
    private byte[]? _latest;
    private bool _hasNewFrame;
    private bool _isStarted;
    private bool _isDisposed;

    public RemoteAudioLevelSource(ISignalRPlaybackClient client)
    {
        _client = client;
    }

    public bool IsActive => !_isDisposed;

    public async Task<AudioLevelSourceStartResult> StartAsync(bool isUserInitiated, CancellationToken cancellationToken)
    {
        if (_isDisposed)
        {
            return AudioLevelSourceStartResult.Unavailable;
        }

        if (!_isStarted)
        {
            _isStarted = true;
            _client.VuLevelsReceived += OnLevels;
            _client.Connected += OnConnected;
        }

        await _client.SetVuMeterListeningAsync(true);
        return AudioLevelSourceStartResult.Started;
    }

    public bool TryReadBands(Span<float> bands)
    {
        lock (_gate)
        {
            if (!_hasNewFrame || _latest is null)
            {
                return false;
            }

            _hasNewFrame = false;
            byte[] frame = _latest;
            for (int i = 0; i < bands.Length; i++)
            {
                bands[i] = frame[(int)((long)i * frame.Length / bands.Length)] / 255f;
            }

            return true;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        if (_isStarted)
        {
            _client.VuLevelsReceived -= OnLevels;
            _client.Connected -= OnConnected;
            _ = _client.SetVuMeterListeningAsync(false);
        }
    }

    private void OnLevels(byte[] bands)
    {
        if (bands.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _latest = bands;
            _hasNewFrame = true;
        }
    }

    private void OnConnected() => _ = _client.SetVuMeterListeningAsync(true);
}
