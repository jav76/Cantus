using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Levels for the seek bar VU meter. The playback clock calls
/// <see cref="Update"/> every frame; it produces new levels at most every
/// <see cref="FRAME_INTERVAL_MS"/> and raises <see cref="LevelsUpdated"/>.
/// Levels only ever come from <see cref="Feed"/> while its source hears sound;
/// without one the bars fall to rest and the seek bar stays plain.
/// Levels also fall to rest when playback pauses or while the pointer is over
/// the seek bar, and stop updating entirely once at rest.
/// </summary>
public sealed class VuMeterViewModel : INotifyPropertyChanged, IDisposable
{
    public const int BAND_COUNT = AudioLevelFeed.BAND_COUNT;
    public const long FRAME_INTERVAL_MS = AudioLevelFeed.FRAME_INTERVAL_MS;

    /// <summary>How long a live source may stay silent before the meter counts as waiting for sound.</summary>
    public const long SILENCE_FALLBACK_MS = AudioLevelFeed.SILENCE_FALLBACK_MS;

    /// <summary>A live source that sends nothing for this long counts as stalled.</summary>
    public const long STALL_MS = AudioLevelFeed.STALL_MS;

    /// <summary>Bars at or below this level are fully transparent, so quiet frequencies leave the seek bar clear.</summary>
    public const float INVISIBLE_LEVEL = 0.08f;

    /// <summary>Bars reach full opacity at this level.</summary>
    public const float OPAQUE_LEVEL = 0.25f;

    /// <summary>A band at or above this live level counts as maxed out and starts glowing.</summary>
    public const float PEAK_LEVEL = 0.98f;

    /// <summary>How long a maxed-out band keeps its full glow. Maxing out again restarts it.</summary>
    public const long PEAK_HOLD_MS = 500;

    /// <summary>How long the glow takes to fade after the hold.</summary>
    public const long PEAK_FADE_MS = 500;

    internal const float SILENCE_LEVEL = AudioLevelFeed.SILENCE_LEVEL;
    internal const float REST_LEVEL = 0.002f;
    private const float ATTACK = 0.6f;
    private const float RELEASE = 0.2f;

    private readonly float[] _levels = new float[BAND_COUNT];
    private readonly float[] _target = new float[BAND_COUNT];
    private readonly float[] _peakGlow = new float[BAND_COUNT];
    private readonly long[] _peakHeldUntil = CreatePeakTimers();

    private bool _isEnabled;
    private bool _isPointerOver;
    private long _lastFrameMs = long.MinValue;
    private bool _isAtRest = true;
    private VuMeterMode _mode = VuMeterMode.Static;
    private string _statusText = string.Empty;

    public VuMeterViewModel(
        IClientPreferences preferences,
        IAudioLevelSourceProvider? provider = null,
        ILogger? logger = null,
        IVuLevelSink? levelSink = null)
    {
        _isEnabled = preferences.IsVuMeterEnabled;
        Feed = new AudioLevelFeed(
            preferences,
            provider,
            logger,
            levelSink,
            _isEnabled ? AudioLevelDemand.SeekBar : AudioLevelDemand.None);
        Feed.PropertyChanged += OnFeedPropertyChanged;
        _statusText = BuildStatusText();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised on the UI thread whenever <see cref="Levels"/> changed.</summary>
    public event EventHandler? LevelsUpdated;

    /// <summary>
    /// The shared level capture. The meter holds <see cref="AudioLevelDemand.SeekBar"/> on it
    /// while <see cref="IsEnabled"/>; other consumers add their own demand.
    /// </summary>
    public AudioLevelFeed Feed { get; }

    public IReadOnlyList<VuMeterSource> AvailableSources => Feed.AvailableSources;

    public IReadOnlyList<string> AvailableSourceNames
    {
        get
        {
            string[] names = new string[AvailableSources.Count];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = AvailableSources[i].GetDisplayName();
            }

            return names;
        }
    }

    /// <summary>True when this platform has at least one real audio source to pick.</summary>
    public bool HasLiveSources => Feed.HasLiveSources;

    public ReadOnlySpan<float> Levels => _levels;

    /// <summary>
    /// Per band, 0..1: 1 for <see cref="PEAK_HOLD_MS"/> after the band last maxed out
    /// (<see cref="PEAK_LEVEL"/>), then easing to 0 over <see cref="PEAK_FADE_MS"/>.
    /// </summary>
    public ReadOnlySpan<float> PeakGlow => _peakGlow;

    /// <summary>The start in flight, if any; exposed so tests can await it.</summary>
    internal Task? PendingStart => Feed.PendingStart;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
            {
                return;
            }

            _isEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SourcePickerVisibility));
            Feed.SetDemand(AudioLevelDemand.SeekBar, value);
            if (!value)
            {
                Mode = VuMeterMode.Static;
                RestNow();
            }

            RefreshStatus();
        }
    }

    public VuMeterSource SelectedSource
    {
        get => Feed.SelectedSource;
        set => SelectSource(value);
    }

    /// <summary>
    /// Index into <see cref="AvailableSources"/>, for a ComboBox. Writing the
    /// current index does nothing, so a two-way binding echoing the value back
    /// never restarts the source.
    /// </summary>
    public int SelectedSourceIndex
    {
        get => IndexOf(Feed.SelectedSource);
        set
        {
            if (value >= 0 && value < AvailableSources.Count && value != IndexOf(Feed.SelectedSource))
            {
                SelectSource(AvailableSources[value]);
            }
        }
    }

    public VuMeterMode Mode
    {
        get => _mode;
        private set
        {
            if (_mode == value)
            {
                return;
            }

            _mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ModeSummary));
            RefreshStatus();
        }
    }

    /// <summary>Says which source is in use and whether it is showing levels.</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value)
            {
                return;
            }

            _statusText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>A few words for menus: whether the bars are live right now.</summary>
    public string ModeSummary => _mode switch
    {
        VuMeterMode.Live when Feed.SelectedSource == VuMeterSource.Remote => "Showing live levels from another device",
        VuMeterMode.Live => $"Showing live {Feed.SelectedSource.GetDisplayName().ToLowerInvariant()}",
        _ => "No live audio: plain seek bar",
    };

    /// <summary>The source picker only matters when the meter is on and the platform has a live source.</summary>
    public Visibility SourcePickerVisibility => _isEnabled && HasLiveSources ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// True while the pointer is over a clickable seek bar. The bars fade to
    /// rest so the plain seek bar reads as a control, and come back when the
    /// pointer leaves.
    /// </summary>
    public bool IsPointerOver => _isPointerOver;

    public void SetPointerOver(bool isOver)
    {
        if (_isPointerOver == isOver)
        {
            return;
        }

        _isPointerOver = isOver;
        OnPropertyChanged(nameof(IsPointerOver));
    }

    /// <summary>
    /// Picks a source from a click. Picking the current source again restarts
    /// it, which is how a browser share is resumed after it was stopped.
    /// </summary>
    public void SelectSource(VuMeterSource source)
    {
        Feed.SelectSource(source);
        RefreshStatus();
    }

    /// <summary>Starts the stored source at launch, without any click.</summary>
    public Task ActivateAsync() => Feed.ActivateAsync();

    /// <summary>Linearly interpolated level at a point 0..1 across the bands.</summary>
    public float SampleLevel(double fraction)
    {
        double position = Math.Clamp(fraction, 0, 1) * (BAND_COUNT - 1);
        int lower = (int)position;
        int upper = Math.Min(lower + 1, BAND_COUNT - 1);
        double t = position - lower;
        return (float)(_levels[lower] + (_levels[upper] - _levels[lower]) * t);
    }

    /// <summary>
    /// How visible a bar of the given level is: transparent up to
    /// <see cref="INVISIBLE_LEVEL"/>, easing to opaque at <see cref="OPAQUE_LEVEL"/>.
    /// </summary>
    public static double GetBarOpacity(float level)
    {
        double t = Math.Clamp((level - INVISIBLE_LEVEL) / (OPAQUE_LEVEL - INVISIBLE_LEVEL), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// How tall a bar of the given level is, as a fraction of the meter's
    /// height. The curve lifts mid levels so a moderately loud band still
    /// reads clearly on a thin seek bar.
    /// </summary>
    /// <summary>
    /// A band's colour: <paramref name="peakColor"/> mixed into <paramref name="baseColor"/> by
    /// <paramref name="glow"/>, with alpha scaled by <see cref="GetBarOpacity"/>.
    /// </summary>
    public static Color GetBandColor(Color baseColor, Color peakColor, float level, float glow)
    {
        double t = Math.Clamp(glow, 0, 1);
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * t);
        byte alpha = (byte)Math.Round(GetBarOpacity(level) * Mix(baseColor.A, peakColor.A));
        return Color.FromArgb(alpha, Mix(baseColor.R, peakColor.R), Mix(baseColor.G, peakColor.G), Mix(baseColor.B, peakColor.B));
    }

    public static double GetBarHeight(float level) => Math.Sqrt(Math.Clamp(level, 0, 1));

    /// <summary>One frame of the meter.</summary>
    /// <param name="nowMs">A monotonic clock in milliseconds.</param>
    /// <param name="isPlaying">When false the bars fall to rest.</param>
    public void Update(long nowMs, bool isPlaying)
    {
        Feed.Advance(nowMs, isPlaying);
        if (!_isEnabled)
        {
            return;
        }

        if (_lastFrameMs != long.MinValue && nowMs >= _lastFrameMs && nowMs - _lastFrameMs < FRAME_INTERVAL_MS)
        {
            return;
        }

        _lastFrameMs = nowMs;

        bool isLive = Feed.IsLive;
        Mode = isLive ? VuMeterMode.Live : VuMeterMode.Static;

        if (isPlaying && isLive && !_isPointerOver)
        {
            Feed.Bands.CopyTo(_target);
        }
        else
        {
            Array.Clear(_target);
        }

        UpdatePeakGlow(nowMs);
        Smooth();
    }

    public void Dispose()
    {
        Feed.Dispose();
        Feed.PropertyChanged -= OnFeedPropertyChanged;
    }

    private void OnFeedPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AudioLevelFeed.SelectedSource):
                OnPropertyChanged(nameof(SelectedSource));
                OnPropertyChanged(nameof(SelectedSourceIndex));
                OnPropertyChanged(nameof(ModeSummary));
                break;
            case nameof(AudioLevelFeed.IsLive) when !Feed.IsLive:
                Mode = VuMeterMode.Static;
                break;
        }

        RefreshStatus();
    }

    private void Smooth()
    {
        bool atRest = true;
        for (int i = 0; i < BAND_COUNT; i++)
        {
            float current = _levels[i];
            float target = _target[i];
            float rate = target > current ? ATTACK : RELEASE;
            float next = current + (target - current) * rate;
            if (next < REST_LEVEL && target < REST_LEVEL)
            {
                next = 0;
            }

            _levels[i] = next;
            atRest &= next == 0;
        }

        if (atRest && _isAtRest)
        {
            return;
        }

        _isAtRest = atRest;
        LevelsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void UpdatePeakGlow(long nowMs)
    {
        for (int i = 0; i < BAND_COUNT; i++)
        {
            if (_target[i] >= PEAK_LEVEL)
            {
                _peakHeldUntil[i] = nowMs + PEAK_HOLD_MS;
            }

            long heldUntil = _peakHeldUntil[i];
            _peakGlow[i] = heldUntil == long.MinValue
                ? 0
                : nowMs < heldUntil
                    ? 1
                    : Math.Max(0, 1 - (float)(nowMs - heldUntil) / PEAK_FADE_MS);
        }
    }

    private static long[] CreatePeakTimers()
    {
        long[] timers = new long[BAND_COUNT];
        Array.Fill(timers, long.MinValue);
        return timers;
    }

    private void RestNow()
    {
        Array.Clear(_peakGlow);
        Array.Fill(_peakHeldUntil, long.MinValue);
        Array.Clear(_levels);
        Array.Clear(_target);
        if (!_isAtRest)
        {
            _isAtRest = true;
            LevelsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RefreshStatus() => StatusText = BuildStatusText();

    private string BuildStatusText()
    {
        if (!_isEnabled)
        {
            return "Off.";
        }

        string name = Feed.SelectedSource.GetDisplayName();
        if (Feed.SelectedSource == VuMeterSource.None)
        {
            return HasLiveSources
                ? "No audio source picked; the seek bar stays plain."
                : "No audio source on this device; the seek bar stays plain.";
        }

        if (_mode == VuMeterMode.Live)
        {
            return $"Live: levels from {name.ToLowerInvariant()}.";
        }

        if (Feed.SourceEnded)
        {
            return $"{name} stopped. Pick it again to resume.";
        }

        return Feed.StartResult switch
        {
            AudioLevelSourceStartResult.Denied => $"{name} access was denied; the seek bar stays plain.",
            AudioLevelSourceStartResult.Unavailable => $"{name} is not available on this device; the seek bar stays plain.",
            AudioLevelSourceStartResult.NeedsUserAction => $"Pick {name.ToLowerInvariant()} again to share audio.",
            AudioLevelSourceStartResult.Started => $"Waiting for sound from {name.ToLowerInvariant()}.",
            _ => $"Starting {name.ToLowerInvariant()}...",
        };
    }

    private int IndexOf(VuMeterSource source)
    {
        for (int i = 0; i < AvailableSources.Count; i++)
        {
            if (AvailableSources[i] == source)
            {
                return i;
            }
        }

        return -1;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
