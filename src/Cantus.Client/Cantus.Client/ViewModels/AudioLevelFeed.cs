using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cantus.Client.ViewModels;

/// <summary>
/// The one live audio level capture shared by the seek bar VU meter and the
/// stage visualizer. It owns the selected source, runs it only while a
/// consumer holds <see cref="Demand"/>, and hands out the raw bands of the last
/// real frame. The playback clock calls <see cref="Advance"/> every frame.
/// Nothing here is smoothed or invented: without sound <see cref="IsLive"/> is false.
/// </summary>
public sealed class AudioLevelFeed : INotifyPropertyChanged, IDisposable
{
    public const int BAND_COUNT = 48;

    /// <summary>The frame interval while only the seek bar wants levels.</summary>
    public const long FRAME_INTERVAL_MS = 33;

    /// <summary>The frame interval while the visualizer wants levels.</summary>
    public const long FAST_INTERVAL_MS = 15;

    /// <summary>A live source that sends nothing for this long counts as stalled.</summary>
    public const long STALL_MS = 500;

    /// <summary>How long a live source may stay silent before the feed counts as waiting for sound.</summary>
    public const long SILENCE_FALLBACK_MS = 1500;

    internal const float SILENCE_LEVEL = 0.05f;

    private readonly IClientPreferences _preferences;
    private readonly IAudioLevelSourceProvider _provider;
    private readonly ILogger _logger;
    private readonly IVuLevelSink? _levelSink;
    private readonly float[] _live = new float[BAND_COUNT];

    private AudioLevelDemand _demand;
    private VuMeterSource _selectedSource;
    private IAudioLevelSource? _source;
    private CancellationTokenSource? _startCts;
    private AudioLevelSourceStartResult? _startResult;
    private bool _sourceEnded;
    private bool _isLive;
    private long _lastFrameMs = long.MinValue;
    private long _lastLiveDataMs = long.MinValue;
    private long _lastSoundMs = long.MinValue;

    /// <param name="initialDemand">Recorded without starting anything; <see cref="ActivateAsync"/> starts the source.</param>
    public AudioLevelFeed(
        IClientPreferences preferences,
        IAudioLevelSourceProvider? provider = null,
        ILogger? logger = null,
        IVuLevelSink? levelSink = null,
        AudioLevelDemand initialDemand = AudioLevelDemand.None)
    {
        _preferences = preferences;
        _provider = provider ?? NoAudioLevelSourceProvider.Instance;
        _logger = logger ?? NullLogger.Instance;
        _levelSink = levelSink;
        _demand = initialDemand;

        VuMeterSource? stored = preferences.VuMeterSource;
        _selectedSource = stored is VuMeterSource source && IndexOf(source) >= 0
            ? source
            : _provider.DefaultSource;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The consumers that want levels. The source runs only while this is not <see cref="AudioLevelDemand.None"/>.</summary>
    public AudioLevelDemand Demand
    {
        get => _demand;
        private set
        {
            if (_demand == value)
            {
                return;
            }

            _demand = value;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<VuMeterSource> AvailableSources => _provider.AvailableSources;

    /// <summary>True when this platform has at least one real audio source to pick.</summary>
    public bool HasLiveSources => AvailableSources.Count > 1;

    public VuMeterSource SelectedSource => _selectedSource;

    /// <summary>The start in flight, if any; exposed so tests can await it.</summary>
    internal Task? PendingStart { get; private set; }

    /// <summary>The unsmoothed bands of the last real frame. They are held, not decayed, between frames.</summary>
    public ReadOnlySpan<float> Bands => _live;

    /// <summary>Counts the frames the source really delivered, so a consumer can tell new audio from a held frame.</summary>
    public long FrameSerial { get; private set; }

    /// <summary>True while the source is delivering frames and has heard sound recently.</summary>
    public bool IsLive
    {
        get => _isLive;
        private set
        {
            if (_isLive == value)
            {
                return;
            }

            _isLive = value;
            OnPropertyChanged();
        }
    }

    /// <summary>What the playback clock last reported, kept current even while nobody wants levels.</summary>
    public bool IsPlaying { get; private set; }

    /// <summary>How the last start ended, or null before one finished.</summary>
    public AudioLevelSourceStartResult? StartResult
    {
        get => _startResult;
        private set
        {
            if (_startResult == value)
            {
                return;
            }

            _startResult = value;
            OnPropertyChanged();
        }
    }

    /// <summary>True after a running source ended on its own, such as a stopped browser share.</summary>
    public bool SourceEnded
    {
        get => _sourceEnded;
        private set
        {
            if (_sourceEnded == value)
            {
                return;
            }

            _sourceEnded = value;
            OnPropertyChanged();
        }
    }

    /// <summary>True while a started source is held.</summary>
    public bool IsSourceRunning => _source is not null;

    /// <summary>True when the selected source can only start from a click (the browser share picker).</summary>
    public bool IsSourceGestureGated => _selectedSource == VuMeterSource.SharedAudio;

    /// <summary>
    /// Adds or releases one consumer. The first consumer starts the source and
    /// releasing the last one stops it; any other change leaves it running.
    /// </summary>
    /// <param name="consumer">The flag to change.</param>
    /// <param name="isWanted">True to add the flag, false to release it.</param>
    /// <param name="isUserInitiated">True when a click caused this, so a browser source may prompt.</param>
    public void SetDemand(AudioLevelDemand consumer, bool isWanted, bool isUserInitiated = false)
    {
        AudioLevelDemand previous = _demand;
        AudioLevelDemand next = isWanted ? previous | consumer : previous & ~consumer;
        if (next == previous)
        {
            return;
        }

        Demand = next;
        if (previous == AudioLevelDemand.None)
        {
            PendingStart = RestartSourceAsync(isUserInitiated);
        }
        else if (next == AudioLevelDemand.None)
        {
            StopSource();
        }
    }

    /// <summary>
    /// Picks a source from a click. Picking the current source again restarts
    /// it, which is how a browser share is resumed after it was stopped.
    /// </summary>
    public void SelectSource(VuMeterSource source)
    {
        if (IndexOf(source) < 0)
        {
            return;
        }

        bool changed = _selectedSource != source;
        _selectedSource = source;
        _preferences.VuMeterSource = source;
        if (changed)
        {
            OnPropertyChanged(nameof(SelectedSource));
        }

        PendingStart = RestartSourceAsync(isUserInitiated: true);
    }

    /// <summary>Starts the stored source at launch, without any click. Does nothing while nobody wants levels.</summary>
    public Task ActivateAsync()
    {
        PendingStart = RestartSourceAsync(isUserInitiated: false);
        return PendingStart;
    }

    /// <summary>One tick of the playback clock.</summary>
    /// <param name="nowMs">A monotonic clock in milliseconds.</param>
    /// <param name="isPlaying">Whether playback is running; recorded before any gate.</param>
    /// <returns>True when a frame was processed, false when gated or nobody wants levels.</returns>
    public bool Advance(long nowMs, bool isPlaying)
    {
        IsPlaying = isPlaying;
        if (_demand == AudioLevelDemand.None)
        {
            return false;
        }

        long interval = (_demand & AudioLevelDemand.Visualizer) != 0 ? FAST_INTERVAL_MS : FRAME_INTERVAL_MS;
        if (_lastFrameMs != long.MinValue && nowMs >= _lastFrameMs && nowMs - _lastFrameMs < interval)
        {
            return false;
        }

        _lastFrameMs = nowMs;
        long serialBefore = FrameSerial;
        IsLive = ReadLiveSource(nowMs);
        bool hasNewFrame = FrameSerial != serialBefore;

        // Relayed levels are never sent back, so two devices cannot echo each other.
        // A held frame is not sent again, or a stalled capture would look alive to the receiver.
        if (isPlaying && _isLive && hasNewFrame && _selectedSource != VuMeterSource.Remote)
        {
            _levelSink?.Offer(_live, nowMs);
        }

        return true;
    }

    public void Dispose()
    {
        StopSource();
    }

    private bool ReadLiveSource(long nowMs)
    {
        if (_source is null)
        {
            return false;
        }

        if (!_source.IsActive)
        {
            _logger.LogInformation("VU meter source {Source} ended", _selectedSource);
            StopSource();
            SourceEnded = true;
            return false;
        }

        if (_source.TryReadBands(_live))
        {
            FrameSerial++;
            _lastLiveDataMs = nowMs;
            if (Peak(_live) >= SILENCE_LEVEL)
            {
                _lastSoundMs = nowMs;
            }
        }

        bool isFresh = _lastLiveDataMs != long.MinValue && nowMs - _lastLiveDataMs < STALL_MS;
        bool heardRecently = _lastSoundMs != long.MinValue && nowMs - _lastSoundMs < SILENCE_FALLBACK_MS;
        return isFresh && heardRecently;
    }

    private async Task RestartSourceAsync(bool isUserInitiated)
    {
        StopSource();
        StartResult = null;
        SourceEnded = false;

        if (_demand == AudioLevelDemand.None || _selectedSource == VuMeterSource.None)
        {
            return;
        }

        VuMeterSource requested = _selectedSource;
        IAudioLevelSource? source = _provider.Create(requested);
        if (source is null)
        {
            StartResult = AudioLevelSourceStartResult.Unavailable;
            return;
        }

        CancellationTokenSource cts = new();
        _startCts = cts;

        AudioLevelSourceStartResult result;
        try
        {
            result = await source.StartAsync(isUserInitiated, cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "VU meter source {Source} failed to start", requested);
            result = AudioLevelSourceStartResult.Unavailable;
        }
        catch (OperationCanceledException)
        {
            source.Dispose();
            return;
        }

        if (cts.IsCancellationRequested)
        {
            source.Dispose();
            return;
        }

        _startCts = null;
        cts.Dispose();
        if (result == AudioLevelSourceStartResult.Started)
        {
            _source = source;
            _lastLiveDataMs = long.MinValue;
            _lastSoundMs = long.MinValue;
        }
        else
        {
            _logger.LogInformation("VU meter source {Source} did not start: {Result}", requested, result);
            source.Dispose();
        }

        StartResult = result;
    }

    private void StopSource()
    {
        if (_startCts is not null)
        {
            _startCts.Cancel();
            _startCts = null;
        }

        _source?.Dispose();
        _source = null;
        IsLive = false;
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

    private static float Peak(ReadOnlySpan<float> values)
    {
        float peak = 0;
        foreach (float value in values)
        {
            peak = Math.Max(peak, value);
        }

        return peak;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
