using System.Collections.Generic;
using Cantus.Client.Models;
using Cantus.Client.Services;

namespace Cantus.Client.Tests.ViewModels;

internal sealed class FakeAudioLevelSourceProvider : IAudioLevelSourceProvider
{
    public FakeAudioLevelSourceProvider(VuMeterSource defaultSource)
    {
        DefaultSource = defaultSource;
    }

    public IReadOnlyList<VuMeterSource> AvailableSources { get; init; } =
        [VuMeterSource.None, VuMeterSource.SystemAudio, VuMeterSource.Microphone, VuMeterSource.SharedAudio];

    public VuMeterSource DefaultSource { get; }

    public AudioLevelSourceStartResult StartResult { get; init; } = AudioLevelSourceStartResult.Started;

    public bool ThrowOnStart { get; init; }

    public bool HoldStart { get; set; }

    public List<FakeAudioLevelSource> Created { get; } = [];

    public IAudioLevelSource? Create(VuMeterSource source)
    {
        FakeAudioLevelSource created = new(StartResult, ThrowOnStart, HoldStart);
        Created.Add(created);
        return created;
    }
}
