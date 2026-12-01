using System;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Turns raw band frames into what the visualizer draws from: normalised bands,
/// falling peak caps, energy envelopes, drum onsets and two phases that advance
/// only while sound plays. Time is always passed in, and every output is a blend
/// towards the newest real frame, so nothing moves without audio and everything
/// reaches exactly zero after it stops.
/// </summary>
public sealed class AudioFeatureExtractor
{
    public const int BAND_COUNT = 48;
    public const int BASS_END = 15;
    public const int MID_END = 32;
    public const int KICK_LAST = 10;
    public const int SNARE_FIRST = 15;
    public const int SNARE_LAST = 41;
    public const int HAT_FIRST = 42;

    /// <summary>Raw level treated as silence when a band is normalised.</summary>
    public const float NOISE_FLOOR = 0.08f;

    /// <summary>Below this a falling output snaps to exactly zero.</summary>
    public const float REST_LEVEL = 0.002f;

    public const float PEAK_MARGIN = 0.02f;
    public const float CEILING_FALL_PER_SECOND = 0.03f;

    /// <summary>How long the last frame is held before the targets fall to zero.</summary>
    public const long HOLD_MS = 200;

    /// <summary>How long after going live no onset or peak is reported.</summary>
    public const long WARMUP_MS = 1500;

    public const long FLUX_REF_MIN_MS = 40;
    public const long FLUX_REF_MAX_MS = 250;
    public const long PEAK_HOLD_MS = 300;

    public const float BAND_ATTACK_MS = 20;
    public const float BAND_RELEASE_MS = 160;
    public const float BASS_ATTACK_MS = 15;
    public const float BASS_RELEASE_MS = 220;
    public const float TONE_ATTACK_MS = 25;
    public const float TONE_RELEASE_MS = 180;
    public const float LOUDNESS_ATTACK_MS = 40;
    public const float LOUDNESS_RELEASE_MS = 300;
    public const float INTENSITY_MS = 2000;

    /// <summary>The slowest any output falls once the sound is no longer live.</summary>
    public const float REST_RELEASE_MS = 120;

    public const float CENTROID_MS = 120;
    public const float PULSE_DECAY_MS = 220;
    public const float HAT_DECAY_MS = 120;
    public const float BALANCE_MEAN_MS = 4000;

    /// <summary>Acceleration of a falling peak cap, in level per second squared.</summary>
    public const float PEAK_GRAVITY = 3.0f;

    public const float SPIN_GAIN = 6f;
    public const float MAX_TICK_MS = 100;

    private const float KICK_FLUX_FLOOR = 0.03f;
    private const float SNARE_FLUX_FLOOR = 0.025f;
    private const float HAT_FLUX_FLOOR = 0.02f;
    private const long KICK_REFRACTORY_MS = 150;
    private const long SNARE_REFRACTORY_MS = 120;
    private const long HAT_REFRACTORY_MS = 80;
    private const float SNARE_MIN_BREADTH = 0.45f;
    private const float BASS_WEIGHT = 0.5f;
    private const float MID_WEIGHT = 0.3f;
    private const float TREBLE_WEIGHT = 0.2f;
    private const float CENTROID_MIN_WEIGHT = 1e-3f;
    private const float CENTROID_START = 0.5f;
    private const int RING_SIZE = 8;
    private const long NEVER = long.MinValue;

    private readonly AdaptivePeakTracker _tracker = new(BAND_COUNT, PEAK_MARGIN, CEILING_FALL_PER_SECOND);
    private readonly OnsetDetector _kick
        = new(0, KICK_LAST, KICK_FLUX_FLOOR, KICK_REFRACTORY_MS, 0f, NOISE_FLOOR);
    private readonly OnsetDetector _snare
        = new(SNARE_FIRST, SNARE_LAST, SNARE_FLUX_FLOOR, SNARE_REFRACTORY_MS, SNARE_MIN_BREADTH, NOISE_FLOOR);
    private readonly OnsetDetector _hat
        = new(HAT_FIRST, BAND_COUNT - 1, HAT_FLUX_FLOOR, HAT_REFRACTORY_MS, 0f, NOISE_FLOOR);

    private readonly float[] _ring = new float[RING_SIZE * BAND_COUNT];
    private readonly long[] _ringMs = new long[RING_SIZE];
    private readonly float[] _targets = new float[BAND_COUNT];
    private readonly float[] _bands = new float[BAND_COUNT];
    private readonly float[] _holds = new float[BAND_COUNT];
    private readonly float[] _holdVelocities = new float[BAND_COUNT];
    private readonly long[] _holdSinceMs = new long[BAND_COUNT];
    private readonly bool[] _peaked = new bool[BAND_COUNT];

    private int _ringHead;
    private int _ringCount;
    private float _bassTarget;
    private float _midTarget;
    private float _trebleTarget;
    private float _loudnessTarget;
    private float _centroidTarget = CENTROID_START;
    private float _balanceMean;
    private long _lastFrameMs = NEVER;
    private long _lastTickMs = NEVER;
    private long _liveSinceMs = NEVER;
    private bool _wasLive;

    private float _pendingKick;
    private float _pendingSnare;
    private float _pendingHat;
    private float _kickPulseInput;
    private float _snarePulseInput;
    private float _hatPulseInput;
    private ulong _pendingPeakMask;

    private float _loudness;
    private float _intensity;
    private float _bass;
    private float _mid;
    private float _treble;
    private float _centroid = CENTROID_START;
    private float _kickPulse;
    private float _snarePulse;
    private float _hatPulse;
    private double _flow;
    private double _spin;
    private float _flowDelta;
    private float _spinDelta;

    /// <summary>The normalised bands (0..1), eased at render rate.</summary>
    public ReadOnlySpan<float> Bands => _bands;

    /// <summary>A cap per band that rests on the band's recent top and then falls.</summary>
    public ReadOnlySpan<float> PeakHold => _holds;

    /// <summary>The features as of the last <see cref="Tick"/>.</summary>
    public AudioFeatures Features => new(
        _loudness,
        _intensity,
        _bass,
        _mid,
        _treble,
        _centroid,
        _kickPulse,
        _snarePulse,
        _hatPulse,
        _flow,
        _spin,
        _flowDelta,
        _spinDelta);

    /// <summary>
    /// Whether every band, cap, envelope and pulse is exactly zero. Centroid, Flow
    /// and Spin are positions, not levels, so they are left out.
    /// </summary>
    public bool IsAtRest { get; private set; } = true;

    /// <summary>
    /// Takes one new raw frame. Call it only when the feed delivered a new frame,
    /// never for a repeated one, or a held frame would look like a steady tone.
    /// </summary>
    public void PushFrame(ReadOnlySpan<float> rawBands, long nowMs)
    {
        if (rawBands.Length < BAND_COUNT)
        {
            throw new ArgumentException($"A frame holds {BAND_COUNT} bands.", nameof(rawBands));
        }

        bool isWarm = _liveSinceMs != NEVER && nowMs - _liveSinceMs >= WARMUP_MS;

        if (TryGetFluxReference(nowMs, out ReadOnlySpan<float> reference))
        {
            if (_kick.Push(rawBands, reference, nowMs, isWarm, out float kickStrength))
            {
                _pendingKick = Math.Max(_pendingKick, kickStrength);
                _kickPulseInput = Math.Max(_kickPulseInput, kickStrength);
            }

            if (_snare.Push(rawBands, reference, nowMs, isWarm, out float snareStrength))
            {
                _pendingSnare = Math.Max(_pendingSnare, snareStrength);
                _snarePulseInput = Math.Max(_snarePulseInput, snareStrength);
            }

            if (_hat.Push(rawBands, reference, nowMs, isWarm, out float hatStrength))
            {
                _pendingHat = Math.Max(_pendingHat, hatStrength);
                _hatPulseInput = Math.Max(_hatPulseInput, hatStrength);
            }
        }

        rawBands[..BAND_COUNT].CopyTo(_ring.AsSpan(_ringHead * BAND_COUNT, BAND_COUNT));
        _ringMs[_ringHead] = nowMs;
        _ringHead = (_ringHead + 1) % RING_SIZE;
        _ringCount = Math.Min(_ringCount + 1, RING_SIZE);

        _tracker.Update(rawBands[..BAND_COUNT], nowMs, _peaked);
        ReadOnlySpan<float> ceilings = _tracker.Ceilings;
        float bass = 0f;
        float mid = 0f;
        float treble = 0f;
        float weightSum = 0f;
        float weightedPosition = 0f;
        for (int i = 0; i < BAND_COUNT; i++)
        {
            float ceiling = (ceilings[Math.Max(i - 1, 0)]
                + (2f * ceilings[i])
                + ceilings[Math.Min(i + 1, BAND_COUNT - 1)]) / 4f;
            float level = Math.Clamp((rawBands[i] - NOISE_FLOOR) / (ceiling - NOISE_FLOOR), 0f, 1f);
            _targets[i] = level;
            if (i < BASS_END)
            {
                bass += level;
            }
            else if (i < MID_END)
            {
                mid += level;
            }
            else
            {
                treble += level;
            }

            float weight = level * level;
            weightSum += weight;
            weightedPosition += i * weight;
            if (_peaked[i] && isWarm)
            {
                _pendingPeakMask |= 1UL << i;
            }
        }

        _bassTarget = bass / BASS_END;
        _midTarget = mid / (MID_END - BASS_END);
        _trebleTarget = treble / (BAND_COUNT - MID_END);
        _loudnessTarget = (BASS_WEIGHT * _bassTarget) + (MID_WEIGHT * _midTarget) + (TREBLE_WEIGHT * _trebleTarget);
        if (weightSum >= CENTROID_MIN_WEIGHT)
        {
            _centroidTarget = weightedPosition / ((BAND_COUNT - 1) * weightSum);
        }

        _lastFrameMs = nowMs;
    }

    /// <summary>
    /// Advances every output to <paramref name="nowMs"/>. Call it on every render
    /// tick, after any <see cref="PushFrame"/> for that tick.
    /// </summary>
    /// <param name="nowMs">The time of this tick.</param>
    /// <param name="isLive">Whether real audio is arriving and the track is playing.</param>
    public void Tick(long nowMs, bool isLive)
    {
        float dtMs = _lastTickMs == NEVER ? 0f : Math.Clamp(nowMs - _lastTickMs, 0L, (long)MAX_TICK_MS);
        _lastTickMs = nowMs;
        float dt = dtMs / 1000f;

        if (isLive && !_wasLive)
        {
            _liveSinceMs = nowMs;
            _kick.Reset();
            _snare.Reset();
            _hat.Reset();
            _ringCount = 0;
        }

        if (!isLive)
        {
            _liveSinceMs = NEVER;
            ClearPending();
        }

        _wasLive = isLive;

        bool isStale = !isLive || _lastFrameMs == NEVER || nowMs - _lastFrameMs > HOLD_MS;
        float releaseCap = isLive ? float.MaxValue : REST_RELEASE_MS;

        bool isAtRest = true;
        float bandRelease = Math.Min(BAND_RELEASE_MS, releaseCap);
        for (int i = 0; i < BAND_COUNT; i++)
        {
            float band = Ease(_bands[i], isStale ? 0f : _targets[i], dtMs, BAND_ATTACK_MS, bandRelease);
            _bands[i] = band;
            if (band >= _holds[i])
            {
                _holds[i] = band;
                _holdVelocities[i] = 0f;
                _holdSinceMs[i] = nowMs;
            }
            else if (!isLive || nowMs - _holdSinceMs[i] > PEAK_HOLD_MS)
            {
                _holdVelocities[i] += PEAK_GRAVITY * dt;
                _holds[i] = SnapToRest(Math.Max(band, _holds[i] - (_holdVelocities[i] * dt)));
            }

            isAtRest &= band == 0f && _holds[i] == 0f;
        }

        float loudnessTarget = isStale ? 0f : _loudnessTarget;
        _bass = Ease(_bass, isStale ? 0f : _bassTarget, dtMs, BASS_ATTACK_MS, Math.Min(BASS_RELEASE_MS, releaseCap));
        _mid = Ease(_mid, isStale ? 0f : _midTarget, dtMs, TONE_ATTACK_MS, Math.Min(TONE_RELEASE_MS, releaseCap));
        _treble = Ease(
            _treble,
            isStale ? 0f : _trebleTarget,
            dtMs,
            TONE_ATTACK_MS,
            Math.Min(TONE_RELEASE_MS, releaseCap));
        _loudness = Ease(
            _loudness,
            loudnessTarget,
            dtMs,
            LOUDNESS_ATTACK_MS,
            Math.Min(LOUDNESS_RELEASE_MS, releaseCap));
        _intensity = Ease(_intensity, loudnessTarget, dtMs, INTENSITY_MS, Math.Min(INTENSITY_MS, releaseCap));
        if (!isStale)
        {
            _centroid += (_centroidTarget - _centroid) * Blend(dtMs, CENTROID_MS);
        }

        float pulseDecay = Math.Min(PULSE_DECAY_MS, releaseCap);
        float hatDecay = Math.Min(HAT_DECAY_MS, releaseCap);
        _kickPulse = SnapToRest(Math.Max(_kickPulse * MathF.Exp(-dtMs / pulseDecay), _kickPulseInput));
        _snarePulse = SnapToRest(Math.Max(_snarePulse * MathF.Exp(-dtMs / pulseDecay), _snarePulseInput));
        _hatPulse = SnapToRest(Math.Max(_hatPulse * MathF.Exp(-dtMs / hatDecay), _hatPulseInput));
        _kickPulseInput = 0f;
        _snarePulseInput = 0f;
        _hatPulseInput = 0f;

        if (isLive)
        {
            float balance = _treble - _bass;
            _balanceMean += (balance - _balanceMean) * Blend(dtMs, BALANCE_MEAN_MS);
            _flowDelta = _loudness * dt;
            _spinDelta = SPIN_GAIN * (balance - _balanceMean) * _loudness * dt;
            _flow += _flowDelta;
            _spin += _spinDelta;
        }
        else
        {
            _flowDelta = 0f;
            _spinDelta = 0f;
        }

        IsAtRest = isAtRest
            && _bass == 0f
            && _mid == 0f
            && _treble == 0f
            && _loudness == 0f
            && _intensity == 0f
            && _kickPulse == 0f
            && _snarePulse == 0f
            && _hatPulse == 0f;
    }

    /// <summary>Returns the onsets and risen peaks heard since the last call, and clears them.</summary>
    public AudioEvents TakeEvents()
    {
        AudioEvents events = new(_pendingKick, _pendingSnare, _pendingHat, _pendingPeakMask);
        _pendingKick = 0f;
        _pendingSnare = 0f;
        _pendingHat = 0f;
        _pendingPeakMask = 0UL;
        return events;
    }

    /// <summary>Forgets everything heard so far, as if newly created.</summary>
    public void Reset()
    {
        _tracker.Reset();
        _kick.Reset();
        _snare.Reset();
        _hat.Reset();
        _ringHead = 0;
        _ringCount = 0;
        Array.Clear(_targets);
        Array.Clear(_bands);
        Array.Clear(_holds);
        Array.Clear(_holdVelocities);
        Array.Clear(_holdSinceMs);
        Array.Clear(_peaked);
        _bassTarget = 0f;
        _midTarget = 0f;
        _trebleTarget = 0f;
        _loudnessTarget = 0f;
        _centroidTarget = CENTROID_START;
        _balanceMean = 0f;
        _lastFrameMs = NEVER;
        _lastTickMs = NEVER;
        _liveSinceMs = NEVER;
        _wasLive = false;
        ClearPending();
        _loudness = 0f;
        _intensity = 0f;
        _bass = 0f;
        _mid = 0f;
        _treble = 0f;
        _centroid = CENTROID_START;
        _kickPulse = 0f;
        _snarePulse = 0f;
        _hatPulse = 0f;
        _flow = 0d;
        _spin = 0d;
        _flowDelta = 0f;
        _spinDelta = 0f;
        IsAtRest = true;
    }

    /// <summary>
    /// The newest stored frame that is at least <see cref="FLUX_REF_MIN_MS"/> old, so
    /// the measured rise does not depend on how often frames arrive. None when that
    /// frame is older than <see cref="FLUX_REF_MAX_MS"/>: a resume after a gap is never a beat.
    /// </summary>
    private bool TryGetFluxReference(long nowMs, out ReadOnlySpan<float> reference)
    {
        for (int k = 0; k < _ringCount; k++)
        {
            int index = (_ringHead - 1 - k + RING_SIZE) % RING_SIZE;
            long age = nowMs - _ringMs[index];
            if (age < FLUX_REF_MIN_MS)
            {
                continue;
            }

            if (age > FLUX_REF_MAX_MS)
            {
                break;
            }

            reference = _ring.AsSpan(index * BAND_COUNT, BAND_COUNT);
            return true;
        }

        reference = default;
        return false;
    }

    private void ClearPending()
    {
        _pendingKick = 0f;
        _pendingSnare = 0f;
        _pendingHat = 0f;
        _pendingPeakMask = 0UL;
        _kickPulseInput = 0f;
        _snarePulseInput = 0f;
        _hatPulseInput = 0f;
    }

    private static float Ease(float current, float target, float dtMs, float attackMs, float releaseMs)
    {
        float tau = target > current ? attackMs : releaseMs;
        float next = current + ((target - current) * Blend(dtMs, tau));
        return next < REST_LEVEL && target < REST_LEVEL ? 0f : next;
    }

    private static float Blend(float dtMs, float tauMs) => 1f - MathF.Exp(-dtMs / tauMs);

    private static float SnapToRest(float value) => value < REST_LEVEL ? 0f : value;
}
