using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Turns the live audio levels of an <see cref="AudioLevelFeed"/> into the frames the
/// stage visualizer paints, and says why it is or is not drawing. The playback clock
/// calls <see cref="Update"/>; a view paints <see cref="DrawList"/> whenever
/// <see cref="FrameReady"/> is raised. No frame is raised unless real audio caused it,
/// apart from the few that fade the last picture out after the sound stops: a source
/// that never delivers sound never produces a frame.
/// </summary>
public sealed class VisualizerViewModel : INotifyPropertyChanged
{
    /// <summary>
    /// How long after the last live moment the canvas stays in place of the placeholder.
    /// It times a swap of UI, not motion.
    /// </summary>
    public const long LINGER_MS = 2000;

    /// <summary>How long after everything came to rest the picture is cleared for good.</summary>
    public const long REST_CLEAR_MS = 1500;

    /// <summary>
    /// Relayed levels arrive at about 21 a second, so drawing them faster than this shows nothing new.
    /// </summary>
    public const long REMOTE_RENDER_INTERVAL_MS = 33;

    /// <summary>
    /// How long the stage must keep a new size before the picture is rebuilt for it. A
    /// rebuild wipes the trail, so a window being dragged keeps its picture, stretched.
    /// </summary>
    public const long VIEWPORT_SETTLE_MS = 150;

    private const long MAX_DELTA_MS = 100;

    // Below half a pixel a size change cannot alter the picture.
    private const double VIEWPORT_TOLERANCE = 0.5;
    private const long NEVER = long.MinValue;
    private const float MILLISECONDS_PER_SECOND = 1000f;

    private static readonly VisualizerStyle[] STYLE_ORDER = Enum.GetValues<VisualizerStyle>();

    private readonly AudioLevelFeed _feed;
    private readonly IClientPreferences _preferences;
    private readonly ILogger _logger;
    private readonly AudioFeatureExtractor _extractor = new();
    private readonly VisualizerSceneDirector _director = new();
    private readonly VisualizerQualityGovernor _governor = new();

    private VisualizerPalette _palette = VisualizerPalette.From(ColorPalette.MidnightViolet);
    private VisualizerStyle _style;
    private VisualizerState _state = VisualizerState.Off;
    private string _hintText = string.Empty;
    private string _sourceName;
    private string? _trackId;
    private bool _isEnabled;
    private bool _isEligible;
    private bool _isRenderingSupported = true;
    private bool _isBrowser;
    private bool _isDisplay;
    private bool _isCanvasActive;
    private bool _canPickSource;
    private double _viewportWidth;
    private double _viewportHeight;
    private double _pendingViewportWidth;
    private double _pendingViewportHeight;
    private long _viewportChangedMs;
    private bool _hasPendingViewport;

    private AudioEvents _events;
    private float _flowDelta;
    private float _spinDelta;
    private long _frameSerial;
    private long _nowMs = NEVER;
    private long _lastFrameMs = NEVER;
    private long _nextFrameMs = NEVER;
    private long _lastLiveMs = NEVER;
    private long _restSinceMs = NEVER;
    private long _paintedFrameMs = NEVER;
    private bool _isCleared = true;
    private bool _isExtractorIdle = true;

    public VisualizerViewModel(AudioLevelFeed feed, IClientPreferences preferences, ILogger? logger = null)
    {
        _feed = feed;
        _preferences = preferences;
        _logger = logger ?? NullLogger.Instance;
        _style = preferences.VisualizerStyle;
        _sourceName = feed.SelectedSource.GetDisplayName();
        _frameSerial = feed.FrameSerial;
        _director.Start(_style, trackId: null);
        ApplySourceInterval();
        RebuildQuality();
        _feed.PropertyChanged += OnFeedPropertyChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when <see cref="DrawList"/> holds a new frame to paint.</summary>
    public event EventHandler? FrameReady;

    /// <summary>
    /// Whether the listener wants the visualizer on any kind of track; <see cref="SetStage"/> says whether it
    /// belongs on the current one. Turning it on again also gives a device that was
    /// <see cref="VisualizerState.TooSlow"/> a new try.
    /// </summary>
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
            if (value)
            {
                ConfigureGovernor();
            }

            OnPropertyChanged();
            RefreshDemand();
            RefreshState();
        }
    }

    /// <summary>The picked style, saved by name as soon as it changes.</summary>
    public VisualizerStyle Style
    {
        get => _style;
        set
        {
            if (_style == value)
            {
                return;
            }

            _style = value;
            _preferences.VisualizerStyle = value;
            StartDirector();
            OnPropertyChanged();
        }
    }

    /// <summary>The scene being drawn: the picked one, or the one Auto is on.</summary>
    public VisualizerScene ActiveScene => _director.Scene;

    public VisualizerState State
    {
        get => _state;
        private set
        {
            if (_state == value)
            {
                return;
            }

            _state = value;
            _logger.LogInformation("Visualizer state {State}", value);
            OnPropertyChanged();
        }
    }

    /// <summary>False when this head has no way to paint the visualizer. True until a view says otherwise.</summary>
    public bool IsRenderingSupported => _isRenderingSupported;

    /// <summary>
    /// Whether the canvas, not the placeholder, belongs on the stage: while live, and for
    /// <see cref="LINGER_MS"/> afterwards so a short quiet gap does not swap the two.
    /// </summary>
    public bool IsCanvasActive
    {
        get => _isCanvasActive;
        private set
        {
            if (_isCanvasActive == value)
            {
                return;
            }

            _isCanvasActive = value;
            OnPropertyChanged();
        }
    }

    /// <summary>The name of the source the levels come from, for the caption.</summary>
    public string SourceName
    {
        get => _sourceName;
        private set
        {
            if (_sourceName == value)
            {
                return;
            }

            _sourceName = value;
            OnPropertyChanged();
        }
    }

    /// <summary>One line saying why nothing is drawn, or empty when nothing needs saying.</summary>
    public string HintText
    {
        get => _hintText;
        private set
        {
            if (_hintText == value)
            {
                return;
            }

            _hintText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Whether picking an audio source would help, and this device has one to pick. A source that
    /// hears nothing counts: the menu picker is hidden while the seek bar meter is off.
    /// </summary>
    public bool CanPickSource
    {
        get => _canPickSource;
        private set
        {
            if (_canPickSource == value)
            {
                return;
            }

            _canPickSource = value;
            OnPropertyChanged();
        }
    }

    public VisualizerDrawList DrawList { get; } = new();

    public VisualizerQuality Quality { get; private set; }

    /// <summary>True when the frame to paint is the cleared picture: every surface goes transparent.</summary>
    public bool IsResting { get; private set; }

    /// <summary>The clock value of the frame in <see cref="DrawList"/>.</summary>
    public long FrameTimeMs { get; private set; }

    private bool IsActive => _isEnabled && _isEligible && _isRenderingSupported;

    /// <summary>Gives a device that was <see cref="VisualizerState.TooSlow"/> a new try, as turning the visualizer on does.</summary>
    public void Retry()
    {
        ConfigureGovernor();
        RefreshState();
    }

    /// <summary>Steps to the next style, wrapping after the last.</summary>
    public void CycleStyle()
    {
        int index = Array.IndexOf(STYLE_ORDER, _style);
        Style = STYLE_ORDER[(index + 1) % STYLE_ORDER.Length];
    }

    /// <summary>Told what the stage is showing.</summary>
    /// <param name="isEligible">True when a track is on the stage and the listener wants the visualizer for it.</param>
    /// <param name="trackId">That track, which decides the first Auto scene.</param>
    public void SetStage(bool isEligible, string? trackId)
    {
        if (_trackId != trackId)
        {
            _trackId = trackId;
            StartDirector();
        }

        if (_isEligible == isEligible)
        {
            return;
        }

        _isEligible = isEligible;
        RefreshDemand();
        RefreshState();
    }

    /// <summary>Told by the view what it can do on this head. A call that changes nothing does nothing.</summary>
    /// <param name="isRenderingSupported">False when this head has no way to paint the visualizer.</param>
    /// <param name="isBrowser">True in the browser, which starts at a lower quality.</param>
    public void SetHost(bool isRenderingSupported, bool isBrowser)
    {
        if (_isRenderingSupported == isRenderingSupported && _isBrowser == isBrowser)
        {
            return;
        }

        bool supportChanged = _isRenderingSupported != isRenderingSupported;
        _isRenderingSupported = isRenderingSupported;
        _isBrowser = isBrowser;
        ConfigureGovernor();
        if (supportChanged)
        {
            OnPropertyChanged(nameof(IsRenderingSupported));
        }

        RefreshDemand();
        RefreshState();
    }

    /// <summary>
    /// A paired Display starts one quality tier lower. Never saved, so un-pairing restores the default.
    /// </summary>
    public void ApplyDeviceRole(bool isDisplay)
    {
        if (_isDisplay == isDisplay)
        {
            return;
        }

        _isDisplay = isDisplay;
        ConfigureGovernor();
        RefreshState();
    }

    /// <summary>The theme colours new shapes are drawn in.</summary>
    public void SetPalette(ColorPalette palette) => _palette = VisualizerPalette.From(palette);

    /// <summary>
    /// The size of the element the picture is stretched over. Unchanged sizes do nothing.
    /// While a picture is up, a new size only counts once it has lasted <see cref="VIEWPORT_SETTLE_MS"/>.
    /// </summary>
    /// <param name="isSettled">True when the caller has no picture of the old size to keep, so the size counts at once.</param>
    public void SetViewport(double width, double height, bool isSettled = false)
    {
        if (Math.Abs(width - _pendingViewportWidth) >= VIEWPORT_TOLERANCE
            || Math.Abs(height - _pendingViewportHeight) >= VIEWPORT_TOLERANCE)
        {
            _pendingViewportWidth = width;
            _pendingViewportHeight = height;
            _viewportChangedMs = _nowMs;
            _hasPendingViewport = true;
        }

        if (_hasPendingViewport && (isSettled || _isCleared))
        {
            ApplyViewport();
        }
    }

    /// <summary>The cost of painting the last frame. Only measured: it sets the quality, never the motion.</summary>
    public void ReportPaint(double milliseconds)
    {
        _paintedFrameMs = FrameTimeMs;
        if (IsResting)
        {
            return;
        }

        if (_governor.ReportPaint(milliseconds, FrameTimeMs))
        {
            OnGovernorChanged();
        }
    }

    /// <summary>One tick of the playback clock, after the feed has advanced.</summary>
    /// <param name="nowMs">A monotonic clock in milliseconds.</param>
    public void Update(long nowMs)
    {
        _nowMs = nowMs;
        if (!IsActive)
        {
            RefreshState();
            GoIdle(nowMs);

            // Idle ticks tell the governor how fast this clock really ticks.
            _governor.ReportTick(nowMs, isPainting: false);
            return;
        }

        if (_hasPendingViewport && nowMs - _viewportChangedMs >= VIEWPORT_SETTLE_MS)
        {
            ApplyViewport();
        }

        if (_feed.FrameSerial != _frameSerial)
        {
            _frameSerial = _feed.FrameSerial;
            _extractor.PushFrame(_feed.Bands, nowMs);
        }

        bool isLive = _feed.IsLive && _feed.IsPlaying;
        _extractor.Tick(nowMs, isLive);
        _isExtractorIdle = false;

        AudioFeatures features = _extractor.Features;
        AudioEvents heard = _extractor.TakeEvents();
        _flowDelta += features.FlowDelta;
        _spinDelta += features.SpinDelta;
        _events = _events.Merge(heard);
        if (heard.KickStrength > 0f && _director.OnKick(features.Intensity))
        {
            _logger.LogInformation("Visualizer scene {Scene}", _director.Scene);
            OnPropertyChanged(nameof(ActiveScene));
        }

        if (isLive)
        {
            _lastLiveMs = nowMs;
        }

        RefreshState();
        bool isPainting = !_isCleared && _paintedFrameMs == FrameTimeMs;
        if (_governor.ReportTick(nowMs, isPainting))
        {
            OnGovernorChanged();
        }

        if (_governor.IsTooSlow)
        {
            ResetAccumulators();
            ClearPicture(nowMs);
            return;
        }

        long interval = _governor.FrameIntervalMs;
        bool isFirstFrame = _lastFrameMs == NEVER;
        if (!isFirstFrame && nowMs < _nextFrameMs)
        {
            return;
        }

        float deltaSeconds = (isFirstFrame ? interval : Math.Min(nowMs - _lastFrameMs, MAX_DELTA_MS))
            / MILLISECONDS_PER_SECOND;

        // Frames are due on a fixed grid, not one interval after the last one: on a 16 ms clock
        // a 33 ms interval would otherwise only ever be met by every third tick.
        bool isOnGrid = !isFirstFrame && nowMs - _nextFrameMs < interval;
        _nextFrameMs = isOnGrid ? _nextFrameMs + interval : nowMs + interval;
        _lastFrameMs = nowMs;

        if (_extractor.IsAtRest && _events.IsEmpty)
        {
            if (_restSinceMs == NEVER)
            {
                _restSinceMs = nowMs;
            }

            if (_isCleared)
            {
                ResetAccumulators();
                return;
            }

            if (nowMs - _restSinceMs >= REST_CLEAR_MS)
            {
                ResetAccumulators();
                ClearPicture(nowMs);
                return;
            }
        }
        else
        {
            _restSinceMs = NEVER;
            _isCleared = false;
            IsResting = false;
        }

        VisualizerFrameInput input = new(
            features,
            deltaSeconds,
            _flowDelta,
            _spinDelta,
            _events,
            (float)Quality.Width / Quality.Height,
            Quality.IsDetailed);
        VisualizerComposer.Compose(
            _director.Scene,
            in input,
            _extractor.Bands,
            _extractor.PeakHold,
            in _palette,
            DrawList);
        ResetAccumulators();
        FrameTimeMs = nowMs;
        FrameReady?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// While the visualizer is off or its stage is showing something else nothing is
    /// analysed. Whatever was heard before is forgotten, so coming back never replays it.
    /// </summary>
    private void GoIdle(long nowMs)
    {
        _frameSerial = _feed.FrameSerial;
        ClearPicture(nowMs);
        if (_isExtractorIdle)
        {
            return;
        }

        _extractor.Reset();
        _isExtractorIdle = true;
        _lastFrameMs = NEVER;
        _nextFrameMs = NEVER;
        _lastLiveMs = NEVER;
        _restSinceMs = NEVER;
        ResetAccumulators();
    }

    /// <summary>Raises the one frame that makes every surface transparent, unless that already happened.</summary>
    private void ClearPicture(long nowMs)
    {
        if (_isCleared)
        {
            return;
        }

        _isCleared = true;
        if (_hasPendingViewport)
        {
            ApplyViewport();
        }

        IsResting = true;
        DrawList.Clear();
        DrawList.Feedback = FeedbackTransform.Identity;
        FrameTimeMs = nowMs;
        FrameReady?.Invoke(this, EventArgs.Empty);
    }

    private void ResetAccumulators()
    {
        _events = default;
        _flowDelta = 0f;
        _spinDelta = 0f;
    }

    private void StartDirector()
    {
        VisualizerScene previous = _director.Scene;
        _director.Start(_style, _trackId);
        if (_director.Scene != previous)
        {
            OnPropertyChanged(nameof(ActiveScene));
        }
    }

    private void ConfigureGovernor()
    {
        _governor.Configure(_isBrowser, _isDisplay);
        RebuildQuality();
    }

    private void OnGovernorChanged()
    {
        RebuildQuality();
        _logger.LogInformation(
            "Visualizer quality {Tier} at {IntervalMs} ms, too slow {IsTooSlow}",
            _governor.Tier,
            _governor.FrameIntervalMs,
            _governor.IsTooSlow);
        RefreshState();
    }

    private void ApplySourceInterval()
        => _governor.MinIntervalMs = _feed.SelectedSource == VuMeterSource.Remote ? REMOTE_RENDER_INTERVAL_MS : 0;

    private void ApplyViewport()
    {
        _hasPendingViewport = false;
        _viewportWidth = _pendingViewportWidth;
        _viewportHeight = _pendingViewportHeight;
        RebuildQuality();
    }

    private void RebuildQuality()
    {
        VisualizerTier tier = _governor.Tier;
        (int width, int height) = VisualizerQuality.GetBufferSize(_viewportWidth, _viewportHeight, tier);
        Quality = new VisualizerQuality(
            tier,
            width,
            height,
            HasBloom: tier == VisualizerTier.High && !_isBrowser,
            UseNearestUpscale: _governor.UseNearestUpscale,
            IsDetailed: tier == VisualizerTier.High);
    }

    private void OnFeedPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AudioLevelFeed.SelectedSource))
        {
            SourceName = _feed.SelectedSource.GetDisplayName();
            ApplySourceInterval();
            RefreshDemand();
        }

        RefreshState();
    }

    /// <summary>
    /// The feed runs for the visualizer while it can draw and its stage is up. A running
    /// browser share is also kept across tracks with lyrics, so it is not asked for again.
    /// </summary>
    private void RefreshDemand()
    {
        bool isSharing = _feed.IsSourceGestureGated && _feed.IsSourceRunning;
        _feed.SetDemand(
            AudioLevelDemand.Visualizer,
            _isEnabled && _isRenderingSupported && (_isEligible || isSharing));
    }

    private void RefreshState()
    {
        VisualizerState state = GetState();
        State = state;
        HintText = GetHintText(state);
        CanPickSource = state is VisualizerState.NoSource or VisualizerState.NeedsAction or VisualizerState.Waiting
            && _feed.HasLiveSources;
        bool isLingering = state is VisualizerState.Paused or VisualizerState.Waiting
            && _lastLiveMs != NEVER
            && _nowMs - _lastLiveMs < LINGER_MS;
        IsCanvasActive = state == VisualizerState.Live || isLingering;
    }

    private VisualizerState GetState()
    {
        if (!_isEnabled || !_isEligible)
        {
            return VisualizerState.Off;
        }

        if (!_isRenderingSupported)
        {
            return VisualizerState.Unsupported;
        }

        if (_governor.IsTooSlow)
        {
            return VisualizerState.TooSlow;
        }

        if (_feed.SelectedSource == VuMeterSource.None)
        {
            return VisualizerState.NoSource;
        }

        bool hasFailed = _feed.StartResult is AudioLevelSourceStartResult.Denied
            or AudioLevelSourceStartResult.Unavailable
            or AudioLevelSourceStartResult.NeedsUserAction;
        if (_feed.SourceEnded || hasFailed)
        {
            return VisualizerState.NeedsAction;
        }

        if (!_feed.IsPlaying)
        {
            return VisualizerState.Paused;
        }

        return _feed.IsLive ? VisualizerState.Live : VisualizerState.Waiting;
    }

    private string GetHintText(VisualizerState state)
    {
        string name = _feed.SelectedSource.GetDisplayName();
        string lowerName = name.ToLowerInvariant();
        switch (state)
        {
            case VisualizerState.TooSlow:
                return "Visualizer paused: this device is too slow.";
            case VisualizerState.NoSource:
                return _feed.HasLiveSources
                    ? "Visualizer: no audio source picked."
                    : "Visualizer: no audio source on this device.";
            case VisualizerState.NeedsAction:
                if (_feed.SourceEnded)
                {
                    return $"{name} stopped. Pick it again to see the visualizer.";
                }

                return _feed.StartResult switch
                {
                    AudioLevelSourceStartResult.Denied => $"{name} access was denied.",
                    AudioLevelSourceStartResult.Unavailable => $"{name} is not available on this device.",
                    _ => $"Pick {lowerName} to share audio with the visualizer.",
                };
            case VisualizerState.Waiting:
                if (_feed.SelectedSource == VuMeterSource.Remote)
                {
                    return "Visualizer: waiting for levels from another device.";
                }

                return _feed.StartResult is null
                    ? $"Visualizer: starting {lowerName}..."
                    : $"Visualizer: waiting for sound from {lowerName}.";
            case VisualizerState.Off:
            case VisualizerState.Unsupported:
            case VisualizerState.Paused:
            case VisualizerState.Live:
                return string.Empty;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown visualizer state.");
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
