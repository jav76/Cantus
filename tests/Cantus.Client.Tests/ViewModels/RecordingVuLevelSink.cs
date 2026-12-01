using System;
using System.Collections.Generic;
using Cantus.Client.Services;

namespace Cantus.Client.Tests.ViewModels;

internal sealed class RecordingVuLevelSink : IVuLevelSink
{
    public List<float[]> Frames { get; } = [];

    public List<long> Times { get; } = [];

    public void Offer(ReadOnlySpan<float> bands, long nowMs)
    {
        Frames.Add(bands.ToArray());
        Times.Add(nowMs);
    }
}
