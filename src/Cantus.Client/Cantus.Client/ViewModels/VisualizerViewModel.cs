using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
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

    /// <summary>Minimum interval between formatted HUD summary updates (~4 Hz).</summary>
    public const long HUD_UPDATE_INTERVAL_MS = 250;

    private const long MAX_DELTA_MS = 100;
    private const long VSYNC_JITTER_TOLERANCE_MS = 4;

    // Below half a pixel a size change cannot alter the picture.
    private const double VIEWPORT_TOLERANCE = 0.5;
    private const double DPI_TOLERANCE = 0.01;
    private const long NEVER = long.MinValue;
    private const float MILLISECONDS_PER_SECOND = 1000f;

    public static IReadOnlyList<VisualizerQualityPreference> AvailableQualityPreferences { get; } =
    [
        VisualizerQualityPreference.Auto,
        VisualizerQualityPreference.High,
        VisualizerQualityPreference.Medium,
        VisualizerQualityPreference.Low,
    ];

    public static IReadOnlyList<VisualizerFrameRateCap> AvailableFrameRateCaps { get; } =
    [
        VisualizerFrameRateCap.Auto,
        VisualizerFrameRateCap.Fps60,
        VisualizerFrameRateCap.Fps30,
        VisualizerFrameRateCap.Vsync,
    ];

    private static readonly VisualizerStyle[] STYLE_ORDER = Enum.GetValues<VisualizerStyle>();

    private readonly AudioLevelFeed _feed;
    private readonly IClientPreferences _preferences;
    private readonly ILogger _logger;
    private readonly AudioFeatureExtractor _extractor = new();
    private readonly VisualizerSceneDirector _director = new();
    private readonly VisualizerQualityGovernor _governor = new();
    private readonly FlashLimiter _flashLimiter = new();

    private VisualizerPalette _palette = VisualizerPalette.From(ColorPalette.MidnightViolet);
    private VisualizerPalette _calmPalette = VisualizerPalette.From(ColorPalette.MidnightViolet).WithCalmFlash();
    private VisualizerStyle _style;
    private VisualizerState _state = VisualizerState.Off;
    private VisualizerGpuCapabilities _capabilities = VisualizerGpuCapabilities.Unknown;
    private VisualizerFrameTelemetry _telemetry = VisualizerFrameTelemetry.Empty;
    private string _hintText = string.Empty;
    private string _sourceName;
    private string _gpuSummary = "None";
    private string _frameMetricsSummary = "0.0 fps | 0.0 ms avg (0.0 ms p95) | 0.0 ms CPU";
    private string _renderResolutionSummary = string.Empty;
    private string? _trackId;
    private bool _isEnabled;
    private bool _isReduceFlashesEnabled;
    private bool _isEligible;
    private bool _isRenderingSupported = true;
    private bool _isBrowser;
    private bool _isDisplay;
    private bool _isCanvasActive;
    private bool _canPickSource;
    private bool _softwareFallbackTriggered;
    private double _viewportWidth;
    private double _viewportHeight;
    private double _dpiScale = VisualizerQuality.MIN_DPI_SCALE;
    private double _pendingViewportWidth;
    private double _pendingViewportHeight;
    private double _pendingDpiScale = VisualizerQuality.MIN_DPI_SCALE;
    private long _viewportChangedMs;
    private bool _hasPendingViewport;

    private AudioEvents _events;
    private float _flowDelta;
    private float _spinDelta;
    private long _feedFrameSerial;
    private long _outputFrameSerial;
    private long _nowMs = NEVER;
    private long _lastFrameMs = NEVER;
    private long _nextFrameMs = NEVER;
    private long _lastLiveMs = NEVER;
    private long _restSinceMs = NEVER;
    private long _paintedFrameMs = NEVER;
    private long _lastHudUpdateMs = NEVER;
    private bool _isCleared = true;
    private bool _isExtractorIdle = true;

    public VisualizerViewModel(AudioLevelFeed feed, IClientPreferences preferences, ILogger? logger = null)
    {
        _feed = feed;
        _preferences = preferences;
        _logger = logger ?? NullLogger.Instance;
        _style = preferences.VisualizerStyle;
        _sourceName = feed.SelectedSource.GetDisplayName();
        _feedFrameSerial = feed.FrameSerial;
        _director.Start(_style, trackId: null);
        ApplySourceInterval();
        ConfigureGovernor();
        _feed.PropertyChanged += OnFeedPropertyChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when <see cref="DrawList"/> holds a new frame to paint.</summary>
    public event EventHandler? FrameReady;

    /// <summary>Raised when GPU rendering hits its floor and <see cref="RenderMode"/> is <see cref="VisualizerRenderMode.Auto"/>.</summary>
    public event EventHandler? SoftwareFallbackRequested;

    /// <summary>Raised when render mode, quality preference, or frame-rate cap changes.</summary>
    public event EventHandler? SettingsChanged;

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

    /// <summary>
    /// Limits drum flashes to three a second at a capped brightness, slows the levels down (<see cref="FlashLimiter"/>)
    /// and calms the flash colour. The owner decides the value (the saved choice or the OS setting); it is not saved here.
    /// </summary>
    public bool IsReduceFlashesEnabled
    {
        get => _isReduceFlashesEnabled;
        set
        {
            if (_isReduceFlashesEnabled == value)
            {
                return;
            }

            _isReduceFlashesEnabled = value;
            _flashLimiter.Reset();
            OnPropertyChanged();
        }
    }

    /// <summary>Effective render mode, with CLI/environment startup overrides winning over saved preferences.</summary>
    public VisualizerRenderMode RenderMode
    {
        get => ClientStartupOptions.GpuModeOverride ?? _preferences.VisualizerRenderMode;
        set
        {
            if (ClientStartupOptions.GpuModeOverride is not null
                || _preferences.VisualizerRenderMode == value)
            {
                return;
            }

            _preferences.VisualizerRenderMode = value;
            ConfigureGovernor();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsHardwareAccelerationEnabled));
            OnPropertyChanged(nameof(RequiresRestartForHardware));
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether hardware GPU acceleration is enabled (toggles between <see cref="VisualizerRenderMode.Auto"/> and <see cref="VisualizerRenderMode.Software"/>).</summary>
    public bool IsHardwareAccelerationEnabled
    {
        get => RenderMode != VisualizerRenderMode.Software;
        set => RenderMode = value ? VisualizerRenderMode.Auto : VisualizerRenderMode.Software;
    }

    /// <summary>True when <see cref="RenderMode"/> is locked by a startup flag or environment variable.</summary>
    public bool IsRenderModeLockedByStartup => ClientStartupOptions.GpuModeOverride is not null;

    /// <summary>True when <see cref="QualityPreference"/> is locked by a startup flag or environment variable.</summary>
    public bool IsQualityLockedByStartup => ClientStartupOptions.VisualizerQualityOverride is not null;

    /// <summary>True when <see cref="FrameRateCap"/> is locked by a startup flag or environment variable.</summary>
    public bool IsFrameRateLockedByStartup => ClientStartupOptions.VisualizerFpsOverride is not null;

    /// <summary>Concise notice listing active startup override flags, or empty when none are locked.</summary>
    public string StartupOverrideNotice
    {
        get
        {
            List<string> flags = new();
            if (IsRenderModeLockedByStartup)
            {
                flags.Add("--gpu");
            }

            if (IsQualityLockedByStartup)
            {
                flags.Add("--visualizer-quality");
            }

            if (IsFrameRateLockedByStartup)
            {
                flags.Add("--visualizer-fps");
            }

            if (flags.Count == 0)
            {
                return string.Empty;
            }

            string label = flags.Count == 1 ? "flag" : "flags";
            return $"Locked by startup {label} ({string.Join(", ", flags)})";
        }
    }

    /// <summary>True when hardware rendering is desired but the host disabled GPU acceleration at startup.</summary>
    public bool RequiresRestartForHardware =>
        RenderMode != VisualizerRenderMode.Software
        && !_capabilities.IsHardwareAccelerated
        && !string.IsNullOrEmpty(_capabilities.FallbackReason)
        && _capabilities.FallbackReason.Contains(
            "disabled in host configuration",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Effective quality preference, with CLI/environment startup overrides winning over saved preferences.</summary>
    public VisualizerQualityPreference QualityPreference
    {
        get => ClientStartupOptions.VisualizerQualityOverride ?? _preferences.VisualizerQuality;
        set
        {
            if (ClientStartupOptions.VisualizerQualityOverride is not null
                || _preferences.VisualizerQuality == value)
            {
                return;
            }

            _preferences.VisualizerQuality = value;
            ConfigureGovernor();
            OnPropertyChanged();
            OnPropertyChanged(nameof(QualityPresetDescription));
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Human-readable summary of the active <see cref="QualityPreference"/> preset.</summary>
    public string QualityPresetDescription => QualityPreference switch
    {
        VisualizerQualityPreference.Auto => "Adapts automatically to hold 60 fps.",
        VisualizerQualityPreference.High => "Full resolution, 2-pass bloom, deep trails, peak detail.",
        VisualizerQualityPreference.Medium => "Balanced resolution, 1-pass bloom, medium trails.",
        VisualizerQualityPreference.Low => "Lowest GPU/CPU load, no bloom, short trails.",
        _ => string.Empty,
    };

    /// <summary>Effective frame-rate cap, with CLI/environment startup overrides winning over saved preferences.</summary>
    public VisualizerFrameRateCap FrameRateCap
    {
        get => ClientStartupOptions.VisualizerFpsOverride ?? _preferences.VisualizerFrameRateCap;
        set
        {
            if (ClientStartupOptions.VisualizerFpsOverride is not null
                || _preferences.VisualizerFrameRateCap == value)
            {
                return;
            }

            _preferences.VisualizerFrameRateCap = value;
            ConfigureGovernor();
            OnPropertyChanged();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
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

    /// <summary>True while the visualizer has an active picture or live audio requiring frame ticks.</summary>
    public bool NeedsFrameTicks => !_isCleared || (IsActive && _feed.IsLive && _feed.IsPlaying);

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

    public VisualizerGpuCapabilities Capabilities => _capabilities;

    public VisualizerFrameTelemetry Telemetry => _telemetry;

    public string GpuSummary => _gpuSummary;

    public string FrameMetricsSummary => _frameMetricsSummary;

    public string RenderResolutionSummary => _renderResolutionSummary;

    /// <summary>Monotonic serial incremented for each frame raised via <see cref="FrameReady"/>.</summary>
    public long FrameSerial => _outputFrameSerial;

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
    /// <param name="isBrowser">True in the browser, which starts at a lower quality when software-rendered.</param>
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
    /// Records the capabilities reported by the active rendering surface and reconfigures
    /// the quality governor accordingly.
    /// </summary>
    public void ReportCapabilities(VisualizerGpuCapabilities capabilities)
    {
        if (_capabilities == capabilities)
        {
            return;
        }

        _capabilities = capabilities;
        _softwareFallbackTriggered = false;
        ConfigureGovernor();
        OnPropertyChanged(nameof(Capabilities));
        OnPropertyChanged(nameof(RequiresRestartForHardware));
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
    public void SetPalette(ColorPalette palette)
    {
        _palette = VisualizerPalette.From(palette);
        _calmPalette = _palette.WithCalmFlash();
    }

    /// <summary>
    /// The size of the element the picture is stretched over. Unchanged sizes do nothing.
    /// While a picture is up, a new size only counts once it has lasted <see cref="VIEWPORT_SETTLE_MS"/>.
    /// </summary>
    /// <param name="isSettled">True when the caller has no picture of the old size to keep, so the size counts at once.</param>
    public void SetViewport(double width, double height, bool isSettled = false)
        => SetViewport(width, height, _pendingDpiScale, isSettled);

    /// <summary>
    /// The logical size and DPI scale of the element the picture is stretched over.
    /// </summary>
    public void SetViewport(double width, double height, double dpiScale, bool isSettled = false)
    {
        double normalizedDpi = double.IsFinite(dpiScale)
            ? Math.Clamp(dpiScale, VisualizerQuality.MIN_DPI_SCALE, VisualizerQuality.MAX_DPI_SCALE)
            : VisualizerQuality.MIN_DPI_SCALE;

        if (Math.Abs(width - _pendingViewportWidth) >= VIEWPORT_TOLERANCE
            || Math.Abs(height - _pendingViewportHeight) >= VIEWPORT_TOLERANCE
            || Math.Abs(normalizedDpi - _pendingDpiScale) >= DPI_TOLERANCE)
        {
            _pendingViewportWidth = width;
            _pendingViewportHeight = height;
            _pendingDpiScale = normalizedDpi;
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
        if (!IsResting && _governor.ReportPaint(milliseconds, FrameTimeMs))
        {
            OnGovernorChanged();
            EvaluateSoftwareFallback();
        }

        UpdateTelemetryAndHud(forceHudUpdate: false, nowMs: FrameTimeMs);
    }

    /// <summary>
    /// Records CPU submission duration and actual presented frame-to-frame interval for GPU/vsync telemetry.
    /// </summary>
    public void ReportFramePresented(double submitMs, double presentedIntervalMs, long? nowMs = null)
    {
        long timestamp = nowMs ?? (_nowMs != NEVER ? _nowMs : FrameTimeMs);
        _paintedFrameMs = FrameTimeMs;
        if (!IsResting && _governor.ReportFramePresented(submitMs, presentedIntervalMs, timestamp))
        {
            OnGovernorChanged();
            EvaluateSoftwareFallback();
        }

        UpdateTelemetryAndHud(forceHudUpdate: false, nowMs: timestamp);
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

        if (_feed.FrameSerial != _feedFrameSerial)
        {
            _feedFrameSerial = _feed.FrameSerial;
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
        long jitterTolerance = interval > 0 && interval <= VisualizerQualityGovernor.BASE_INTERVAL_MS
            ? VSYNC_JITTER_TOLERANCE_MS
            : 0;
        if (!isFirstFrame && nowMs + jitterTolerance < _nextFrameMs)
        {
            return;
        }

        float deltaSeconds = (isFirstFrame
                ? (interval > 0 ? interval : VisualizerQualityGovernor.BASE_INTERVAL_MS)
                : Math.Min(nowMs - _lastFrameMs, MAX_DELTA_MS))
            / MILLISECONDS_PER_SECOND;

        // Frames are due on a fixed grid, not one interval after the last one: on a 16 ms clock
        // a 33 ms interval would otherwise only ever be met by every third tick. When an early
        // 60 Hz vsync jitter tick is accepted within jitterTolerance, re-anchor the grid to nowMs
        // so the next 60 Hz tick is not pushed >16 ms away.
        bool isOnGrid = interval > 0 && !isFirstFrame && nowMs >= _nextFrameMs && nowMs - _nextFrameMs < interval;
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
        VisualizerPalette palette = _palette;
        ReadOnlySpan<float> bands = _extractor.Bands;
        ReadOnlySpan<float> peakHold = _extractor.PeakHold;
        if (_isReduceFlashesEnabled)
        {
            input = _flashLimiter.Apply(in input, bands);
            bands = _flashLimiter.Bands;
            peakHold = _flashLimiter.PeakHold;
            palette = _calmPalette;
        }

        VisualizerComposer.Compose(
            _director.Scene,
            in input,
            bands,
            peakHold,
            in palette,
            DrawList);
        ResetAccumulators();
        FrameTimeMs = nowMs;
        _outputFrameSerial++;
        FrameReady?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// While the visualizer is off or its stage is showing something else nothing is
    /// analysed. Whatever was heard before is forgotten, so coming back never replays it.
    /// </summary>
    private void GoIdle(long nowMs)
    {
        _feedFrameSerial = _feed.FrameSerial;
        ClearPicture(nowMs);
        if (_isExtractorIdle)
        {
            return;
        }

        _extractor.Reset();
        _flashLimiter.Reset();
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
        _outputFrameSerial++;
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
        bool isHardware = _capabilities.IsHardwareAccelerated && RenderMode != VisualizerRenderMode.Software;
        _softwareFallbackTriggered = false;
        _governor.Configure(
            _isBrowser,
            _isDisplay,
            isHardware,
            _capabilities.MaxSampleCount,
            QualityPreference,
            FrameRateCap);
        RebuildQuality();
        UpdateTelemetryAndHud(forceHudUpdate: true, nowMs: _nowMs);
    }

    private void OnGovernorChanged()
    {
        RebuildQuality();
        _logger.LogInformation(
            "Visualizer quality {Tier} at {IntervalMs} ms, MSAA {SampleCount}, bloom {BloomPasses}, submit {SubmitMs:F2} ms, median presented {PresentedMs:F2} ms, too slow {IsTooSlow}",
            _governor.Tier,
            _governor.FrameIntervalMs,
            _governor.SampleCount,
            _governor.BloomPasses,
            _governor.LastChangeMeanSubmitMs,
            _governor.LastChangeMedianPresentedMs,
            _governor.IsTooSlow);
        RefreshState();
        UpdateTelemetryAndHud(forceHudUpdate: true, nowMs: _nowMs);
    }

    private void EvaluateSoftwareFallback()
    {
        if (!_governor.ShouldFallbackToSoftware
            || _softwareFallbackTriggered
            || RenderMode != VisualizerRenderMode.Auto)
        {
            return;
        }

        _softwareFallbackTriggered = true;
        _logger.LogWarning("Visualizer GPU budget exceeded; requesting software fallback");
        SoftwareFallbackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplySourceInterval()
        => _governor.MinIntervalMs = _feed.SelectedSource == VuMeterSource.Remote ? REMOTE_RENDER_INTERVAL_MS : 0;

    private void ApplyViewport()
    {
        _hasPendingViewport = false;
        _viewportWidth = _pendingViewportWidth;
        _viewportHeight = _pendingViewportHeight;
        _dpiScale = _pendingDpiScale;
        RebuildQuality();
        UpdateTelemetryAndHud(forceHudUpdate: true, nowMs: _nowMs);
    }

    private void RebuildQuality()
    {
        VisualizerTier tier = _governor.Tier;
        bool isHardware = _governor.IsHardwareAccelerated;
        int maxTextureSize = _capabilities.MaxTextureSize > 0
            ? _capabilities.MaxTextureSize
            : VisualizerQuality.DEFAULT_MAX_TEXTURE_SIZE;
        (int width, int height) = VisualizerQuality.GetBufferSize(
            _viewportWidth,
            _viewportHeight,
            _dpiScale,
            tier,
            isHardware,
            maxTextureSize,
            _isBrowser);
        double effectiveDpi = isHardware
            ? VisualizerQuality.NormalizeDpiScale(_dpiScale, tier, _isBrowser)
            : VisualizerQuality.MIN_DPI_SCALE;
        int bloomPasses = _governor.BloomPasses;
        bool hasBloom = isHardware ? bloomPasses > 0 : tier == VisualizerTier.High && !_isBrowser;
        bool usesLinearF16 = isHardware && _capabilities.SupportsFloat16;

        Quality = new VisualizerQuality(
            tier,
            width,
            height,
            hasBloom,
            _governor.UseNearestUpscale,
            IsDetailed: tier == VisualizerTier.High,
            DpiScale: effectiveDpi,
            SampleCount: _governor.SampleCount,
            BloomPasses: bloomPasses,
            UsesLinearF16: usesLinearF16,
            IsHardwareAccelerated: isHardware);
    }

    private void UpdateTelemetryAndHud(bool forceHudUpdate, long nowMs)
    {
        double submitMs = _governor.MeanPaintMs;
        double meanFrameMs = _governor.MeanPresentedMs > 0 ? _governor.MeanPresentedMs : submitMs;
        VisualizerFrameTelemetry nextTelemetry = new(
            _capabilities.Backend,
            _governor.CurrentFps,
            meanFrameMs,
            _governor.P95PresentedMs,
            submitMs,
            Quality.Width,
            Quality.Height,
            Quality.DpiScale,
            Quality.SampleCount,
            Quality.UsesLinearF16,
            Quality.Tier,
            _governor.FrameIntervalMs,
            Quality.IsHardwareAccelerated,
            _capabilities.FallbackReason);

        bool canRefreshHud = forceHudUpdate
            || _lastHudUpdateMs == NEVER
            || (nowMs != NEVER && nowMs - _lastHudUpdateMs >= HUD_UPDATE_INTERVAL_MS);

        _telemetry = nextTelemetry;
        if (!canRefreshHud)
        {
            return;
        }

        if (nowMs != NEVER)
        {
            _lastHudUpdateMs = nowMs;
        }

        OnPropertyChanged(nameof(Telemetry));

        string gpuSummary = FormatGpuSummary();
        if (_gpuSummary != gpuSummary)
        {
            _gpuSummary = gpuSummary;
            OnPropertyChanged(nameof(GpuSummary));
        }

        string frameSummary = FormatFrameMetricsSummary();
        if (_frameMetricsSummary != frameSummary)
        {
            _frameMetricsSummary = frameSummary;
            OnPropertyChanged(nameof(FrameMetricsSummary));
        }

        string resolutionSummary = FormatRenderResolutionSummary();
        if (_renderResolutionSummary != resolutionSummary)
        {
            _renderResolutionSummary = resolutionSummary;
            OnPropertyChanged(nameof(RenderResolutionSummary));
        }
    }

    private string FormatGpuSummary()
    {
        if (_capabilities.Backend == VisualizerBackendKind.None)
        {
            return "None";
        }

        string backendName = _capabilities.Backend.GetDisplayName();
        if (!string.IsNullOrEmpty(_capabilities.FallbackReason))
        {
            return $"{backendName} (Fallback: {_capabilities.FallbackReason})";
        }

        if (!string.IsNullOrWhiteSpace(_capabilities.DeviceName))
        {
            return $"{backendName} ({_capabilities.DeviceName})";
        }

        return _capabilities.IsHardwareAccelerated ? $"{backendName} (HW)" : $"{backendName} (SW)";
    }

    private string FormatFrameMetricsSummary() => string.Format(
        CultureInfo.InvariantCulture,
        "{0:F1} fps | {1:F1} ms avg ({2:F1} ms p95) | {3:F1} ms CPU",
        _telemetry.Fps,
        _telemetry.MeanFrameMs,
        _telemetry.P95FrameMs,
        _telemetry.SubmitMs);

    private string FormatRenderResolutionSummary()
    {
        if (Quality.IsHardwareAccelerated)
        {
            string format = Quality.UsesLinearF16 ? "F16" : "RGBA8";
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}x{1} @ {2:F2}x | {3} | {4}x MSAA | Bloom {5}x | {6}",
                Quality.Width,
                Quality.Height,
                Quality.DpiScale,
                Quality.Tier,
                Quality.SampleCount,
                Quality.BloomPasses,
                format);
        }

        string bloomSuffix = Quality.HasBloom ? " | Bloom" : string.Empty;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}x{1} | {2} | SW{3}",
            Quality.Width,
            Quality.Height,
            Quality.Tier,
            bloomSuffix);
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
