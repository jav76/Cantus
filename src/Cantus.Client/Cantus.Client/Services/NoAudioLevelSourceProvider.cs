using System.Collections.Generic;
using Cantus.Client.Models;

namespace Cantus.Client.Services;

public sealed class NoAudioLevelSourceProvider : IAudioLevelSourceProvider
{
    public static NoAudioLevelSourceProvider Instance { get; } = new();

    public IReadOnlyList<VuMeterSource> AvailableSources { get; } = [VuMeterSource.None];

    public VuMeterSource DefaultSource => VuMeterSource.None;

    public IAudioLevelSource? Create(VuMeterSource source) => null;
}
