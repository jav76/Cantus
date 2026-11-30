using System;
using System.Collections.Generic;
using Cantus.Client.Models;

namespace Cantus.Client.Services.Audio;

/// <summary>
/// The meter sources this device offers. Desktop and WinUI capture system
/// audio (Linux monitor or Windows loopback) and use it by default, since it
/// needs no permission. The browser offers the microphone and shared tab or
/// screen audio, each behind a browser prompt. With a hub client, every
/// platform also offers levels relayed from another of the owner's devices,
/// which the browser uses by default because it needs no prompt.
/// </summary>
public sealed class PlatformAudioLevelSourceProvider : IAudioLevelSourceProvider
{
    private readonly ISignalRPlaybackClient? _relay;

    public PlatformAudioLevelSourceProvider(ISignalRPlaybackClient? relay = null)
    {
        _relay = relay;
        List<VuMeterSource> sources = [VuMeterSource.None];
        VuMeterSource localDefault = VuMeterSource.None;
#if __WASM__
        foreach (VuMeterSource source in new[] { VuMeterSource.Microphone, VuMeterSource.SharedAudio })
        {
            if (BrowserAudioLevelSource.IsSupported(source))
            {
                sources.Add(source);
            }
        }
#else
        if (OperatingSystem.IsWindows() || MonitorCaptureLevelSource.IsSupported())
        {
            sources.Add(VuMeterSource.SystemAudio);
            localDefault = VuMeterSource.SystemAudio;
        }
#endif
        if (relay is not null)
        {
            sources.Add(VuMeterSource.Remote);
        }

        DefaultSource = localDefault != VuMeterSource.None || relay is null
            ? localDefault
            : VuMeterSource.Remote;
        AvailableSources = sources;
    }

    public IReadOnlyList<VuMeterSource> AvailableSources { get; }

    public VuMeterSource DefaultSource { get; }

    public IAudioLevelSource? Create(VuMeterSource source)
    {
        if (!Contains(source) || source == VuMeterSource.None)
        {
            return null;
        }

        if (source == VuMeterSource.Remote)
        {
            return _relay is null ? null : new RemoteAudioLevelSource(_relay);
        }

#if __WASM__
        return new BrowserAudioLevelSource(source);
#else
        if (OperatingSystem.IsWindows())
        {
            return new WasapiLoopbackLevelSource();
        }

        return new MonitorCaptureLevelSource();
#endif
    }

    private bool Contains(VuMeterSource source)
    {
        foreach (VuMeterSource available in AvailableSources)
        {
            if (available == source)
            {
                return true;
            }
        }

        return false;
    }
}
