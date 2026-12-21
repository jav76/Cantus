namespace Cantus.Client.ViewModels;

/// <summary>
/// Everything besides the bands that <see cref="VisualizerComposer"/> turns into one
/// frame. There is no clock in here: the only time is <paramref name="DeltaSeconds"/>,
/// which scenes multiply by an audio feature or use to fade the trail.
/// </summary>
/// <param name="Features">The features at this frame.</param>
/// <param name="DeltaSeconds">Seconds since the previous frame.</param>
/// <param name="FlowDelta">Loudness summed over the ticks since the previous frame.</param>
/// <param name="SpinDelta">The signed turn summed over the ticks since the previous frame, in radians.</param>
/// <param name="Events">Everything heard since the previous frame.</param>
/// <param name="Aspect">Buffer width divided by its height.</param>
/// <param name="IsDetailed">Whether scenes add their optional detail.</param>
/// <param name="FlashAlpha">The alpha of a risen peak's flash: 1, or less while <see cref="FlashLimiter"/> limits flashes.</param>
public readonly record struct VisualizerFrameInput(
    AudioFeatures Features,
    float DeltaSeconds,
    float FlowDelta,
    float SpinDelta,
    AudioEvents Events,
    float Aspect,
    bool IsDetailed,
    float FlashAlpha = 1f);
