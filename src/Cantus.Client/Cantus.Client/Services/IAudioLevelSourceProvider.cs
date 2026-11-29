using System.Collections.Generic;
using Cantus.Client.Models;

namespace Cantus.Client.Services;

/// <summary>The live sources this platform offers.</summary>
public interface IAudioLevelSourceProvider
{
    /// <summary>Always starts with <see cref="VuMeterSource.None"/>.</summary>
    IReadOnlyList<VuMeterSource> AvailableSources { get; }

    /// <summary>The source to use before the user picks one.</summary>
    VuMeterSource DefaultSource { get; }

    IAudioLevelSource? Create(VuMeterSource source);
}
