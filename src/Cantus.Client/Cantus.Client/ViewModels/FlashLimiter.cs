using System;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Reduce flashes: lets at most <see cref="MAX_FLASHES_PER_SECOND"/> drum flashes through per second
/// (WCAG 2.3.1, three flashes), caps their brightness at <see cref="MAX_FLASH_ALPHA"/> and slows the levels down
/// so the picture cannot brighten and darken in step with fast drums.
/// </summary>
/// <remarks>
/// <para>
/// A frame with a kick, snare or hi-hat onset is one flash. An onset that comes sooner than
/// <see cref="MIN_FLASH_INTERVAL_SECONDS"/> after the last flash let through is dropped, along with the risen
/// peaks that came with it; risen peaks alone are dropped too, so they only sparkle with a flash. The drum pulses
/// are rebuilt from the onsets let through, so a dropped onset cannot light anything up through them either.
/// No peak cap or tick is drawn while it is on (<see cref="PeakHold"/>).
/// </para>
/// <para>
/// The loudness, the bass, mid and treble levels and the bands follow the sound through a one-pole smoother with
/// a <see cref="LEVEL_SMOOTHING_SECONDS"/> time constant: a level that swings eight times a second keeps about a
/// twelfth of its swing, while a change that lasts a second still comes through.
/// </para>
/// <para>
/// It has no clock: time is the sum of the frames' <see cref="VisualizerFrameInput.DeltaSeconds"/>, which the
/// view model caps, so a stalled frame can only make the limit stricter.
/// </para>
/// </remarks>
public sealed class FlashLimiter
{
    public const int MAX_FLASHES_PER_SECOND = 3;

    /// <summary>One third of a second, rounded up so that any one second holds at most three flashes.</summary>
    public const float MIN_FLASH_INTERVAL_SECONDS = 0.334f;

    /// <summary>The scale on every drum flash, and the alpha of a risen peak's stamp.</summary>
    public const float MAX_FLASH_ALPHA = 0.4f;

    public const float LEVEL_SMOOTHING_SECONDS = 0.25f;

    private const float MILLISECONDS_PER_SECOND = 1000f;

    private readonly float[] _bands = new float[AudioFeatureExtractor.BAND_COUNT];
    private bool _hasLevels;
    private double _sinceFlashSeconds = double.PositiveInfinity;
    private float _kickPulse;
    private float _snarePulse;
    private float _hatPulse;
    private float _loudness;
    private float _bass;
    private float _mid;
    private float _treble;

    /// <summary>The smoothed bands of the last <see cref="Apply"/>, to draw instead of the raw ones.</summary>
    public ReadOnlySpan<float> Bands => _bands;

    /// <summary>
    /// The peak hold to draw instead of the raw one: the smoothed bands themselves. A raw hold jumps on every hit
    /// while the smoothed bar lags, so its caps and ticks would step in time with the drums.
    /// </summary>
    public ReadOnlySpan<float> PeakHold => _bands;

    /// <summary>The frame with its flashes limited, and <see cref="Bands"/> updated. Call once per frame, in order.</summary>
    /// <param name="input">The frame as heard.</param>
    /// <param name="bands">The frame's bands as heard.</param>
    public VisualizerFrameInput Apply(in VisualizerFrameInput input, ReadOnlySpan<float> bands)
    {
        if (bands.Length < _bands.Length)
        {
            throw new ArgumentException($"A frame holds {_bands.Length} bands.", nameof(bands));
        }

        float deltaSeconds = Math.Max(0f, input.DeltaSeconds);
        float deltaMs = deltaSeconds * MILLISECONDS_PER_SECOND;
        _sinceFlashSeconds += deltaSeconds;
        _kickPulse *= MathF.Exp(-deltaMs / AudioFeatureExtractor.PULSE_DECAY_MS);
        _snarePulse *= MathF.Exp(-deltaMs / AudioFeatureExtractor.PULSE_DECAY_MS);
        _hatPulse *= MathF.Exp(-deltaMs / AudioFeatureExtractor.HAT_DECAY_MS);

        AudioEvents heard = input.Events;
        AudioEvents passed = default;
        bool hasOnset = heard.KickStrength > 0f || heard.SnareStrength > 0f || heard.HatStrength > 0f;
        if (hasOnset && _sinceFlashSeconds >= MIN_FLASH_INTERVAL_SECONDS)
        {
            _sinceFlashSeconds = 0;
            _kickPulse = Math.Max(_kickPulse, heard.KickStrength);
            _snarePulse = Math.Max(_snarePulse, heard.SnareStrength);
            _hatPulse = Math.Max(_hatPulse, heard.HatStrength);
            passed = new AudioEvents(
                MAX_FLASH_ALPHA * heard.KickStrength,
                MAX_FLASH_ALPHA * heard.SnareStrength,
                MAX_FLASH_ALPHA * heard.HatStrength,
                heard.PeakRisenMask);
        }

        AudioFeatures features = input.Features;
        SmoothLevels(features, bands, deltaSeconds);

        // The extractor's own pulse still bounds each one, so a quiet track or a stale feed fades as before.
        AudioFeatures limited = features with
        {
            Loudness = _loudness,
            Bass = _bass,
            Mid = _mid,
            Treble = _treble,
            KickPulse = MAX_FLASH_ALPHA * Math.Min(_kickPulse, features.KickPulse),
            SnarePulse = MAX_FLASH_ALPHA * Math.Min(_snarePulse, features.SnarePulse),
            HatPulse = MAX_FLASH_ALPHA * Math.Min(_hatPulse, features.HatPulse),
        };
        return input with { Features = limited, Events = passed, FlashAlpha = MAX_FLASH_ALPHA };
    }

    /// <summary>Forgets every flash and level, so the next onset goes through and the levels start where the sound is.</summary>
    public void Reset()
    {
        _hasLevels = false;
        _sinceFlashSeconds = double.PositiveInfinity;
        _kickPulse = 0f;
        _snarePulse = 0f;
        _hatPulse = 0f;
    }

    private void SmoothLevels(AudioFeatures features, ReadOnlySpan<float> bands, float deltaSeconds)
    {
        float blend = _hasLevels ? 1f - MathF.Exp(-deltaSeconds / LEVEL_SMOOTHING_SECONDS) : 1f;
        _hasLevels = true;
        _loudness += (features.Loudness - _loudness) * blend;
        _bass += (features.Bass - _bass) * blend;
        _mid += (features.Mid - _mid) * blend;
        _treble += (features.Treble - _treble) * blend;
        for (int i = 0; i < _bands.Length; i++)
        {
            _bands[i] += (bands[i] - _bands[i]) * blend;
        }
    }
}
