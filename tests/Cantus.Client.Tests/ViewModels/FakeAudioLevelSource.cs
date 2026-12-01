using System;
using System.Threading;
using System.Threading.Tasks;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;

namespace Cantus.Client.Tests.ViewModels;

internal sealed class FakeAudioLevelSource : IAudioLevelSource
{
    private readonly AudioLevelSourceStartResult _result;
    private readonly bool _throwOnStart;
    private readonly bool _holdStart;

    public FakeAudioLevelSource(AudioLevelSourceStartResult result, bool throwOnStart, bool holdStart)
    {
        _result = result;
        _throwOnStart = throwOnStart;
        _holdStart = holdStart;
    }

    public float[] Bands { get; } = new float[AudioLevelFeed.BAND_COUNT];

    public bool HasData { get; set; } = true;

    public bool IsActive { get; set; } = true;

    public bool IsDisposed { get; private set; }

    public bool? StartedByUser { get; private set; }

    public async Task<AudioLevelSourceStartResult> StartAsync(bool isUserInitiated, CancellationToken cancellationToken)
    {
        StartedByUser = isUserInitiated;
        if (_throwOnStart)
        {
            throw new InvalidOperationException("no device");
        }

        if (_holdStart)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return _result;
    }

    public bool TryReadBands(Span<float> bands)
    {
        if (!HasData)
        {
            return false;
        }

        Bands.CopyTo(bands);
        return true;
    }

    public void Dispose()
    {
        IsDisposed = true;
    }
}
