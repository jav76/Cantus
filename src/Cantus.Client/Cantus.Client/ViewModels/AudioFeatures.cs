namespace Cantus.Client.ViewModels;

/// <summary>
/// What the visualizer knows about the sound at one render tick. Every value
/// comes from real audio frames and falls to zero when the sound stops.
/// </summary>
/// <param name="Loudness">Overall level, 0..1.</param>
/// <param name="Intensity">Loudness averaged over a few seconds, 0..1.</param>
/// <param name="Bass">Level of the low bands, 0..1.</param>
/// <param name="Mid">Level of the middle bands, 0..1.</param>
/// <param name="Treble">Level of the high bands, 0..1.</param>
/// <param name="Centroid">Where the energy sits, 0 (lowest band) to 1 (highest).</param>
/// <param name="KickPulse">Decaying trace of the last kick, 0..1.</param>
/// <param name="SnarePulse">Decaying trace of the last snare, 0..1.</param>
/// <param name="HatPulse">Decaying trace of the last hi-hat, 0..1.</param>
/// <param name="Flow">Running sum of <paramref name="FlowDelta"/>: it advances only while sound plays.</param>
/// <param name="Spin">Running sum of <paramref name="SpinDelta"/>, in radians.</param>
/// <param name="FlowDelta">Loudness times the seconds since the last tick.</param>
/// <param name="SpinDelta">Signed turn for this tick: treble heavy one way, bass heavy the other.</param>
public readonly record struct AudioFeatures(
    float Loudness,
    float Intensity,
    float Bass,
    float Mid,
    float Treble,
    float Centroid,
    float KickPulse,
    float SnarePulse,
    float HatPulse,
    double Flow,
    double Spin,
    float FlowDelta,
    float SpinDelta);
