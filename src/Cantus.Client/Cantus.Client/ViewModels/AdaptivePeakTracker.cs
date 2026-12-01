using System;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Follows the recent maximum of every band. A ceiling jumps up to a louder level
/// at once and falls slowly, so a band can be scaled against how loud it has been
/// lately. Also reports the moment a band climbs back to its ceiling.
/// </summary>
public sealed class AdaptivePeakTracker
{
    /// <summary>The lowest a ceiling falls, so quiet noise is never scaled up to full.</summary>
    public const float MIN_CEILING = 0.45f;

    private const long MAX_STEP_MS = 250;
    private const long NEVER = long.MinValue;

    private readonly float[] _ceilings;
    private readonly bool[] _wasAtCeiling;
    private readonly float _margin;
    private readonly float _fallPerSecond;
    private long _lastMs = NEVER;

    /// <summary>Creates a tracker for a fixed number of bands.</summary>
    /// <param name="bandCount">How many bands every frame holds.</param>
    /// <param name="margin">How far below its ceiling a band still counts as reaching it.</param>
    /// <param name="fallPerSecond">How fast a ceiling falls, in level per second.</param>
    public AdaptivePeakTracker(int bandCount, float margin, float fallPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bandCount);
        _ceilings = new float[bandCount];
        _wasAtCeiling = new bool[bandCount];
        _margin = margin;
        _fallPerSecond = fallPerSecond;
        Reset();
    }

    /// <summary>The current ceiling of every band.</summary>
    public ReadOnlySpan<float> Ceilings => _ceilings;

    /// <summary>Puts every ceiling back to <see cref="MIN_CEILING"/> and forgets the last frame time.</summary>
    public void Reset()
    {
        Array.Fill(_ceilings, MIN_CEILING);
        Array.Clear(_wasAtCeiling);
        _lastMs = NEVER;
    }

    /// <summary>
    /// Takes one frame of raw band levels. Sets <paramref name="peaked"/> for each
    /// band that reached its ceiling on this frame and was below it on the last.
    /// </summary>
    /// <returns>True when at least one band peaked.</returns>
    public bool Update(ReadOnlySpan<float> rawBands, long nowMs, Span<bool> peaked)
    {
        float dt = _lastMs == NEVER ? 0f : Math.Clamp(nowMs - _lastMs, 0, MAX_STEP_MS) / 1000f;
        _lastMs = nowMs;

        bool hasPeak = false;
        for (int i = 0; i < _ceilings.Length; i++)
        {
            float ceiling = Math.Max(MIN_CEILING, _ceilings[i] - (_fallPerSecond * dt));
            bool isAtCeiling = rawBands[i] >= ceiling - _margin;
            peaked[i] = isAtCeiling && !_wasAtCeiling[i];
            _wasAtCeiling[i] = isAtCeiling;
            hasPeak |= peaked[i];
            _ceilings[i] = Math.Max(ceiling, rawBands[i]);
        }

        return hasPeak;
    }
}
