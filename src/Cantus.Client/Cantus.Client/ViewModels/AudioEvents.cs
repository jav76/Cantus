using System;

namespace Cantus.Client.ViewModels;

/// <summary>
/// The things heard since the events were last taken: drum onsets and the bands
/// that climbed back to their recent peak. A strength of 0 means no onset.
/// </summary>
/// <param name="KickStrength">Strength of the strongest kick, 0 when none.</param>
/// <param name="SnareStrength">Strength of the strongest snare, 0 when none.</param>
/// <param name="HatStrength">Strength of the strongest hi-hat, 0 when none.</param>
/// <param name="PeakRisenMask">Bit i is set when band i reached its recent peak.</param>
public readonly record struct AudioEvents(
    float KickStrength,
    float SnareStrength,
    float HatStrength,
    ulong PeakRisenMask)
{
    /// <summary>Whether nothing was heard.</summary>
    public bool IsEmpty => KickStrength == 0f && SnareStrength == 0f && HatStrength == 0f && PeakRisenMask == 0UL;

    /// <summary>Both sets of events as one: the stronger onset of each kind and every risen band.</summary>
    public AudioEvents Merge(AudioEvents other)
        => new(
            Math.Max(KickStrength, other.KickStrength),
            Math.Max(SnareStrength, other.SnareStrength),
            Math.Max(HatStrength, other.HatStrength),
            PeakRisenMask | other.PeakRisenMask);
}
