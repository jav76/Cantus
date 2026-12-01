using System;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Hears the start of a hit in one range of bands: the level rising faster than
/// it has lately. It only reacts to what it is given. There is no tempo tracking
/// and no predicted beat.
/// </summary>
public sealed class OnsetDetector
{
    /// <summary>How far back the recent rise is remembered.</summary>
    public const long HISTORY_MS = 1500;

    /// <summary>How many standard deviations above the recent mean a rise must be.</summary>
    public const float THRESHOLD_DEVIATIONS = 1.6f;

    /// <summary>The rise in one band that counts towards the breadth of a hit.</summary>
    public const float RISE_LEVEL = 0.03f;

    /// <summary>The weakest strength an onset reports.</summary>
    public const float MIN_STRENGTH = 0.3f;

    private const int HISTORY_CAPACITY = 128;
    private const long NEVER = long.MinValue;

    private readonly int _firstBand;
    private readonly int _lastBand;
    private readonly float _fluxFloor;
    private readonly long _refractoryMs;
    private readonly float _minBreadth;
    private readonly float _noiseFloor;
    private readonly float[] _fluxHistory = new float[HISTORY_CAPACITY];
    private readonly long[] _timeHistory = new long[HISTORY_CAPACITY];
    private int _head;
    private int _count;
    private long _lastOnsetMs = NEVER;

    /// <summary>Creates a detector for the bands from first to last, both included.</summary>
    /// <param name="firstBand">The first band it listens to.</param>
    /// <param name="lastBand">The last band it listens to.</param>
    /// <param name="fluxFloor">The smallest mean rise that can ever be an onset.</param>
    /// <param name="refractoryMs">The shortest time between two onsets.</param>
    /// <param name="minBreadth">The share of the bands (0..1) that must rise together.</param>
    /// <param name="noiseFloor">The raw level treated as silence: nothing that moves below it is a rise.</param>
    public OnsetDetector(
        int firstBand,
        int lastBand,
        float fluxFloor,
        long refractoryMs,
        float minBreadth,
        float noiseFloor = 0f)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(firstBand);
        ArgumentOutOfRangeException.ThrowIfLessThan(lastBand, firstBand);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fluxFloor);
        _firstBand = firstBand;
        _lastBand = lastBand;
        _fluxFloor = fluxFloor;
        _refractoryMs = refractoryMs;
        _minBreadth = minBreadth;
        _noiseFloor = noiseFloor;
    }

    /// <summary>Forgets the remembered rise and the last onset.</summary>
    public void Reset()
    {
        _head = 0;
        _count = 0;
        _lastOnsetMs = NEVER;
    }

    /// <summary>
    /// Compares a frame with an earlier one and reports whether a hit started.
    /// The rise is remembered either way, so a frame pushed with
    /// <paramref name="canFire"/> false still raises the bar for the next ones.
    /// </summary>
    /// <param name="raw">The newest raw band levels.</param>
    /// <param name="reference">The earlier raw band levels to compare with.</param>
    /// <param name="nowMs">The time of the newest frame.</param>
    /// <param name="canFire">False to listen without reporting.</param>
    /// <param name="strength">The onset strength, <see cref="MIN_STRENGTH"/>..1, or 0 when none.</param>
    /// <returns>True when an onset was heard.</returns>
    public bool Push(
        ReadOnlySpan<float> raw,
        ReadOnlySpan<float> reference,
        long nowMs,
        bool canFire,
        out float strength)
    {
        strength = 0f;
        int bandCount = _lastBand - _firstBand + 1;
        float riseSum = 0f;
        int roseCount = 0;
        for (int i = _firstBand; i <= _lastBand; i++)
        {
            float rise = Math.Max(raw[i], _noiseFloor) - Math.Max(reference[i], _noiseFloor);
            if (rise > 0f)
            {
                riseSum += rise;
            }

            if (rise >= RISE_LEVEL)
            {
                roseCount++;
            }
        }

        float flux = riseSum / bandCount;
        float threshold = GetThreshold(nowMs);

        _fluxHistory[_head] = flux;
        _timeHistory[_head] = nowMs;
        _head = (_head + 1) % HISTORY_CAPACITY;
        _count = Math.Min(_count + 1, HISTORY_CAPACITY);

        bool isRefractoryOver = _lastOnsetMs == NEVER || nowMs - _lastOnsetMs >= _refractoryMs;
        if (!canFire || !isRefractoryOver || flux <= threshold || roseCount < _minBreadth * bandCount)
        {
            return false;
        }

        _lastOnsetMs = nowMs;
        strength = Math.Clamp((flux - threshold) / threshold, MIN_STRENGTH, 1f);
        return true;
    }

    private float GetThreshold(long nowMs)
    {
        float sum = 0f;
        float squareSum = 0f;
        int used = 0;
        for (int k = 0; k < _count; k++)
        {
            int index = (_head - 1 - k + HISTORY_CAPACITY) % HISTORY_CAPACITY;
            if (nowMs - _timeHistory[index] > HISTORY_MS)
            {
                break;
            }

            sum += _fluxHistory[index];
            squareSum += _fluxHistory[index] * _fluxHistory[index];
            used++;
        }

        if (used == 0)
        {
            return _fluxFloor;
        }

        float mean = sum / used;
        float deviation = MathF.Sqrt(Math.Max(0f, (squareSum / used) - (mean * mean)));
        return Math.Max(_fluxFloor, mean + (THRESHOLD_DEVIATIONS * deviation));
    }
}
