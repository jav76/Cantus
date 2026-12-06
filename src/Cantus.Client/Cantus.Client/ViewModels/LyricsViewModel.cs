using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Cantus.Client.Icons;
using Cantus.Client.LocalPlayback;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Core.Models;
using Microsoft.UI.Xaml;

namespace Cantus.Client.ViewModels;

public sealed class LyricsViewModel : INotifyPropertyChanged
{
    private readonly ISignalRPlaybackClient _client;
    private readonly DispatcherTimer _ticker;
    private readonly ThemeManager _themeManager;
    private readonly ResponsiveLayoutManager _layoutManager;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue? _dispatcherQueue;
    private readonly IClientPreferences _preferences;
    private readonly TrackCardViewModel _trackCard;
    private readonly PlaybackTransport _transport;
    private readonly PlaybackTiming _timing;
    private readonly SessionViewModel _session;
    private readonly DisplayPairingViewModel _pairing;
    private readonly LyricsPickerViewModel _lyricsPicker;
    private readonly SongLookupViewModel _lookup;

    private LyricsPayload? _lastLyrics;
    private int _activeLineIndex = -1;
    private long _interpolatedProgressMs;
    private long _lastTickTimestampMs;
    private bool _wasSettingsActive;

    private string _connectionStatus = "Connecting...";
    private long _rttMs;
    private long _clockSkewMs;
    private string _pollerStatus = "Idle";
    private int _connectedClients = 1;
    private int _activePollIntervalMs = 1500;
    private string _transportType = "WebSockets";

    internal const string SPOTIFY_NO_TRACK_HINT = "Play music on Spotify to begin";
    internal const string LOCAL_NO_TRACK_HINT = "Play something in a media player on this computer";
    internal const string SIGNED_OUT_LOCAL_HINT = "Connect Spotify or use this computer's players";

    // The artist line holds about 40 characters on the narrow track card; the lyrics stage
    // has room for the full sentences above.
    internal const string LOCAL_NO_TRACK_SHORT_HINT = "Play something in a local player";
    internal const string SIGNED_OUT_LOCAL_SHORT_HINT = "Connect Spotify or a local player";
    internal const string SPOTIFY_EMPTY_STAGE_HINT = "Connect Spotify and play music to see lyrics.";
    internal const string LOCAL_DEVICE_FALLBACK = "This computer";
    internal const string SPOTIFY_DEVICE_FALLBACK = "Spotify";
    internal const string NO_DEVICE = "No Device";
    internal const string INSTRUMENTAL_TITLE = "Instrumental";
    internal const string INSTRUMENTAL_SUBTITLE = "This track has no lyrics.";
    internal const string VISUALIZER_CAPTION_SEPARATOR = " · ";
    internal const string VISUALIZER_VIEW_SUBTITLE = "Lyrics are hidden while the visualizer is on.";
    internal const string VISUALIZER_TOAST = "Visualizer";
    internal const string LYRICS_TOAST = "Lyrics";
    internal const string VISUALIZER_OFF_TOAST = "Visualizer off";

    private string _currentTitle = "No Track Playing";
    private string _currentArtist = SPOTIFY_NO_TRACK_HINT;
    private string _currentAlbum = string.Empty;
    private string? _albumArtUrl;
    private string _deviceName = NO_DEVICE;

    private double _progressFraction;
    private string _progressText = "00:00";
    private string _totalDurationText = "00:00";
    private bool _hasLyrics;
    private bool _isStageCleared;
    private bool _isInstrumental;
    private bool _isInstrumentalBreak;
    private string _instrumentalBreakText = string.Empty;
    private bool _isStaticLyricsMode;
    private bool _isAutoScrollEnabled;
    private bool _isUserScrollingPaused;
    // Lyrics sit on the backdrop with no card, so the scrim alone must be at least as dark as the
    // old 0.62 / 0.55 scrim plus the 80% card fill was over a white cover (0.871 / 0.857).
    internal const double AMBIENT_SCRIM_OPACITY = 0.88;
    internal const double BLURRED_AMBIENT_SCRIM_OPACITY = 0.86;
    private readonly AmbientBackdrop<Microsoft.UI.Xaml.Media.ImageSource> _ambientBackdrop;
    private readonly VisualEffectsViewModel _effects;
    private readonly VuMeterViewModel _vuMeter;
    private readonly VisualizerViewModel _visualizer;
    private const int THEME_TOAST_DURATION_MS = 2000;
    public const int HIGH_RATE_TICK_INTERVAL_MS = 16;
    public const int LOW_RATE_TICK_INTERVAL_MS = 250;
    private readonly DispatcherTimer _themeToastTimer;
    private string _themeToastText = string.Empty;
    private bool _isThemeToastVisible;
    private bool _isKaraokeModeEnabled;
    private bool _isVisualizerOnLyriclessTracks;
    private bool _isVisualizerOnLyricTracks;
    private bool _wasLyricsShown;
    private bool _isLyricsReplaced;
    private bool _needsHighRateTicks;
    private bool _usesExternalRenderLoop;
    private bool _isHostVisible = true;
    private bool _hasRenderLoopMode;

    /// <summary>True when playback or the visualizer requires high-rate (60 Hz / vsync) ticks.</summary>
    public bool NeedsHighRateTicks => _needsHighRateTicks;

    /// <summary>Raised when <see cref="NeedsHighRateTicks"/> changes.</summary>
    public event EventHandler<bool>? NeedsHighRateTicksChanged;

    public ObservableCollection<LyricLineViewModel> LyricLines { get; } = new();
    public PlaybackTransport Transport => _transport;
    public PlaybackTiming Timing => _timing;
    public SessionViewModel Session => _session;
    public VisualEffectsViewModel Effects => _effects;
    public VuMeterViewModel VuMeter => _vuMeter;
    public VisualizerViewModel Visualizer => _visualizer;
    public DisplayPairingViewModel Pairing => _pairing;
    public LyricsPickerViewModel LyricsPicker => _lyricsPicker;
    public SongLookupViewModel Lookup => _lookup;
    public ThemeManager Theme => _themeManager;
    public ResponsiveLayoutManager Layout => _layoutManager;
    public TrackCardViewModel TrackCard => _trackCard;

    public Microsoft.UI.Xaml.Media.ImageSource? AmbientBackgroundSource => _ambientBackdrop.Source;
    public Visibility AmbientBackgroundVisibility => _ambientBackdrop.Source is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Blur already removes busy detail, so the blurred backdrop needs less darkening for readable lyrics.</summary>
    public double AmbientScrimOpacity => _ambientBackdrop.IsBlurred ? BLURRED_AMBIENT_SCRIM_OPACITY : AMBIENT_SCRIM_OPACITY;

    public string AppVersion => BuildInfo.Version;

    public string CommitSha => BuildInfo.CommitSha;

    public string AppVersionDisplay => $"Cantus v{BuildInfo.Version}";
    public string ThemeToastText => _themeToastText;

    // On Small the toast overlays the page top (the lyrics stage may be hidden behind
    // another mobile tab); on wider layouts it renders inside the lyrics stage's top
    // row so it sits in the empty space above the lyrics, centered with them.
    public Visibility ThemeToastPageVisibility =>
        _isThemeToastVisible && _layoutManager.CurrentBreakpoint == LayoutBreakpoint.Small
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ThemeToastStageVisibility =>
        _isThemeToastVisible && _layoutManager.CurrentBreakpoint != LayoutBreakpoint.Small
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string ConnectionStatus
    {
        get => _connectionStatus;
        set { if (_connectionStatus != value) { _connectionStatus = value; OnPropertyChanged(); } }
    }

    public long RttMs
    {
        get => _rttMs;
        set { if (_rttMs != value) { _rttMs = value; OnPropertyChanged(); } }
    }

    public long ClockSkewMs
    {
        get => _clockSkewMs;
        set { if (_clockSkewMs != value) { _clockSkewMs = value; OnPropertyChanged(); } }
    }

    public string PollerStatus
    {
        get => _pollerStatus;
        set { if (_pollerStatus != value) { _pollerStatus = value; OnPropertyChanged(); } }
    }

    public int ConnectedClients
    {
        get => _connectedClients;
        set { if (_connectedClients != value) { _connectedClients = value; OnPropertyChanged(); } }
    }

    public int ActivePollIntervalMs
    {
        get => _activePollIntervalMs;
        set { if (_activePollIntervalMs != value) { _activePollIntervalMs = value; OnPropertyChanged(); } }
    }

    public string TransportType
    {
        get => _transportType;
        set { if (_transportType != value) { _transportType = value; OnPropertyChanged(); } }
    }

    public string CurrentTitle
    {
        get => _currentTitle;
        set { if (_currentTitle != value) { _currentTitle = value; OnPropertyChanged(); } }
    }

    public string CurrentArtist
    {
        get => _currentArtist;
        set { if (_currentArtist != value) { _currentArtist = value; OnPropertyChanged(); } }
    }

    public string CurrentAlbum
    {
        get => _currentAlbum;
        set { if (_currentAlbum != value) { _currentAlbum = value; OnPropertyChanged(); } }
    }

    public string? AlbumArtUrl
    {
        get => _albumArtUrl;
        set { if (_albumArtUrl != value) { _albumArtUrl = value; OnPropertyChanged(); } }
    }

    /// <summary>
    /// Seeks playback to the moment a synced line is sung. The tapped line
    /// becomes active and the stage re-centers on it before Spotify answers;
    /// a rejected seek reverts to the last real playback state. No-op for
    /// static or unsynced lyrics, which carry no timestamps.
    /// </summary>
    public async Task SeekToLineAsync(int lineIndex)
    {
        if (!CanSeekToLines || lineIndex < 0 || lineIndex >= LyricLines.Count)
        {
            return;
        }

        // A tap is an explicit "take me there": it ends any manual-scroll pause.
        IsUserScrollingPaused = false;
        await _transport.SeekToLineAsync(LyricLines[lineIndex].TimestampMs, _timing.TrackOffsetMs);
    }

    private void OnTransportSeekApplied(long localNow)
    {
        ResyncInterpolation(localNow);
        int previousIndex = ActiveLineIndex;
        AdvancePlayback();
        if (ActiveLineIndex == previousIndex && ActiveLineIndex >= 0)
        {
            // Tapping the active line restarts it; the stage still re-centers.
            ActiveLineChanged?.Invoke(ActiveLineIndex);
        }
    }

    private void OnTransportSeekReverted(long localNow)
    {
        ResyncInterpolation(localNow);
        AdvancePlayback();
    }

    private void ResyncInterpolation(long localNow)
    {
        if (_transport.PlaybackState is PlaybackStatePayload state)
        {
            _interpolatedProgressMs = ComputeTargetProgressMs(state, localNow);
            _lastTickTimestampMs = localNow;
        }
    }

    private long ComputeTargetProgressMs(PlaybackStatePayload state, long localNow)
        => _timing.ComputeClockTargetMs(OptimisticSeekAnchor.ProjectProgressMs(state, localNow));

    public string DeviceName
    {
        get => _deviceName;
        set { if (_deviceName != value) { _deviceName = value; OnPropertyChanged(); } }
    }

    public double ProgressFraction
    {
        get => _progressFraction;
        set { if (Math.Abs(_progressFraction - value) > 0.0005) { _progressFraction = value; OnPropertyChanged(); } }
    }

    public string ProgressText
    {
        get => _progressText;
        set { if (_progressText != value) { _progressText = value; OnPropertyChanged(); } }
    }

    public string TotalDurationText
    {
        get => _totalDurationText;
        set { if (_totalDurationText != value) { _totalDurationText = value; OnPropertyChanged(); } }
    }

    public bool HasLyrics
    {
        get => _hasLyrics;
        set
        {
            if (_hasLyrics != value)
            {
                _hasLyrics = value;
                OnPropertyChanged();
                NotifyLyricsVisibilities();
                NotifyEmptyStateText();
            }
        }
    }

    public bool HasSyncedLyrics => _lastLyrics?.Lines is not null && _lastLyrics.Lines.Count > 0;
    public bool HasPlainLyrics => !string.IsNullOrWhiteSpace(_lastLyrics?.PlainLyrics);

    /// <summary>
    /// Whether tapping a lyric line seeks: only timestamped lines shown live,
    /// with a track to seek within. Read by the stage's hover/press handlers.
    /// </summary>
    public bool CanSeekToLines =>
        _transport.PlaybackState?.CurrentTrack is not null
        && HasSyncedLyrics
        && !IsStaticLyricsMode
        && CanUsePlayerControls;

    /// <summary>Whether the transport controls and seeking are offered. A Display never holds a Session.</summary>
    public bool CanUsePlayerControls => _pairing.CanControlPlayback && _session.CanControlPlayer;

    public Visibility PlayerControlsVisibility => CanUsePlayerControls ? Visibility.Visible : Visibility.Collapsed;

    // The empty lyrics stage previously always said "Connect Spotify and play
    // music" - misleading when a track is already playing and lyrics simply
    // don't exist for it.
    // A track with lyrics only reaches the placeholder when the visualizer replaced them and has nothing to draw.
    public string EmptyStateTitle =>
        _transport.PlaybackState?.CurrentTrack is null ? "Waiting for Lyrics..."
        : HasLyrics ? CurrentTitle
        : IsCurrentTrackInstrumental ? INSTRUMENTAL_TITLE
        : "No Lyrics Found";

    public string EmptyStateSubtitle => _transport.PlaybackState?.CurrentTrack is not null
        ? HasLyrics ? VISUALIZER_VIEW_SUBTITLE
        : IsCurrentTrackInstrumental ? INSTRUMENTAL_SUBTITLE
        : "Lyrics for this track aren't available yet."
        : _session.IsLocalSession
            ? $"{LOCAL_NO_TRACK_HINT}."
            : _session.LocalChoiceVisibility == Visibility.Visible
                ? $"{SIGNED_OUT_LOCAL_HINT}."
                : SPOTIFY_EMPTY_STAGE_HINT;

    /// <summary>What to do to see a track, by Session kind; shown in place of the artist while nothing plays.</summary>
    internal string NoTrackHint => _session.IsLocalSession
        ? LOCAL_NO_TRACK_SHORT_HINT
        : _session.LocalChoiceVisibility == Visibility.Visible ? SIGNED_OUT_LOCAL_SHORT_HINT : SPOTIFY_NO_TRACK_HINT;

    // The instrumental flag belongs to the lyrics of one track, so it must not carry over to the next track.
    private bool IsCurrentTrackInstrumental =>
        _lastLyrics is { IsInstrumental: true } lyrics
        && lyrics.TrackId == _transport.PlaybackState?.CurrentTrack?.Id;

    private void NotifyEmptyStateText()
    {
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateSubtitle));
        UpdateVisualizerStage();
    }

    /// <summary>
    /// Tells the visualizer what is on the stage. It stays enabled while either kind of track wants it,
    /// so a browser share and the quality it settled on survive a track of the other kind.
    /// </summary>
    private void UpdateVisualizerStage()
    {
        _visualizer.IsEnabled = _isVisualizerOnLyriclessTracks || _isVisualizerOnLyricTracks;
        _visualizer.SetStage(IsVisualizerView, _transport.PlaybackState?.CurrentTrack?.Id);
        RefreshLyricsShown();
        NotifyVisualizerProperties();
        RefreshNeedsHighRateTicks();
    }

    /// <summary>
    /// A Session that ends without a logout keeps the transport's last poll, so the track it
    /// names is no longer on the stage until the next playback state arrives.
    /// </summary>
    private bool IsTrackOnStage => !_isStageCleared && _transport.PlaybackState?.CurrentTrack is not null;

    /// <summary>Lyrics are only traded for the visualizer on a device that can draw it and has a source to hear.</summary>
    private bool CanReplaceLyrics => _visualizer.IsRenderingSupported && _vuMeter.HasLiveSources;

    /// <summary>Whether the visualizer, not the lyrics or the placeholder, is what the stage is set to show.</summary>
    private bool IsVisualizerView => IsTrackOnStage
        && (HasLyrics ? _isVisualizerOnLyricTracks && CanReplaceLyrics : _isVisualizerOnLyriclessTracks);

    /// <summary>The lyrics are on the stage: the track has some and the visualizer has not replaced them.</summary>
    private bool IsLyricsShown => HasLyrics && !IsVisualizerView;

    /// <summary>
    /// Coming back from the visualizer to the same lyrics re-centres the line being sung, which
    /// moved on while they were hidden. New lyrics arriving are not a return.
    /// </summary>
    private void RefreshLyricsShown()
    {
        bool isReplaced = HasLyrics && IsVisualizerView;
        bool isReturning = _isLyricsReplaced && !isReplaced && HasLyrics;
        _isLyricsReplaced = isReplaced;

        bool isLyricsShown = IsLyricsShown;
        if (_wasLyricsShown != isLyricsShown)
        {
            _wasLyricsShown = isLyricsShown;
            NotifyLyricsVisibilities();
        }

        if (isReturning && IsAutoScrollEnabled)
        {
            ResumeAutoScroll();
        }
    }

    private void NotifyLyricsVisibilities()
    {
        OnPropertyChanged(nameof(SyncedLyricsVisibility));
        OnPropertyChanged(nameof(StaticLyricsVisibility));
        OnPropertyChanged(nameof(ModeToggleVisibility));
        OnPropertyChanged(nameof(AutoScrollToggleVisibility));
        OnPropertyChanged(nameof(KaraokeToggleVisibility));
        OnPropertyChanged(nameof(ResumeAutoScrollVisibility));
        OnPropertyChanged(nameof(InstrumentalBreakVisibility));
    }

    /// <summary>
    /// Whether the listener wants the visualizer for the kind of track on the stage: in place of its
    /// lyrics, or in place of the placeholder when it has none. Each kind is saved as soon as it changes.
    /// </summary>
    public bool IsVisualizerEnabled
    {
        get => HasLyrics ? _isVisualizerOnLyricTracks : _isVisualizerOnLyriclessTracks;
        set
        {
            if (IsVisualizerEnabled == value)
            {
                return;
            }

            if (HasLyrics)
            {
                _isVisualizerOnLyricTracks = value;
                _preferences.IsVisualizerOnLyricTracks = value;
            }
            else
            {
                _isVisualizerOnLyriclessTracks = value;
                _preferences.IsVisualizerEnabled = value;
            }

            OnPropertyChanged();
            UpdateVisualizerStage();
        }
    }

    /// <summary>
    /// Offered wherever a track is on a head that can paint the visualizer; on a track with lyrics,
    /// only when this device also has a source to hear.
    /// </summary>
    public Visibility VisualizerToggleVisibility =>
        IsTrackOnStage && _visualizer.IsRenderingSupported && (!HasLyrics || CanReplaceLyrics)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility VisualizerStyleToggleVisibility =>
        IsVisualizerView && _visualizer.IsRenderingSupported ? Visibility.Visible : Visibility.Collapsed;

    public string VisualizerStyleText => _visualizer.Style.GetDisplayName();

    public Visibility VisualizerSurfaceVisibility =>
        _visualizer.IsCanvasActive ? Visibility.Visible : Visibility.Collapsed;

    public Visibility VisualizerCaptionVisibility => VisualizerSurfaceVisibility;

    /// <summary>
    /// The line being sung, or what the placeholder would have said, and where the levels come from.
    /// </summary>
    public string VisualizerCaptionText =>
        $"{(HasLyrics ? ActiveLyricText ?? CurrentTitle : EmptyStateTitle)}{VISUALIZER_CAPTION_SEPARATOR}{_visualizer.SourceName}";

    /// <summary>The active synced line, or null during a break, before the first line, or with plain lyrics only.</summary>
    private string? ActiveLyricText =>
        HasSyncedLyrics && !IsInstrumentalBreak && ActiveLineIndex >= 0 && ActiveLineIndex < LyricLines.Count
            && LyricLines[ActiveLineIndex].Text is string text && text != "♪"
                ? text
                : null;

    /// <summary>The placeholder gives way to the canvas only while real audio is drawing on it.</summary>
    public Visibility EmptyStateVisibility =>
        !IsLyricsShown && !_visualizer.IsCanvasActive ? Visibility.Visible : Visibility.Collapsed;

    public string VisualizerHintText => _visualizer.HintText;

    public Visibility VisualizerHintVisibility =>
        _visualizer.HintText.Length > 0 && !_visualizer.IsCanvasActive ? Visibility.Visible : Visibility.Collapsed;

    public Visibility VisualizerSourcePickerVisibility =>
        _visualizer.CanPickSource && !_visualizer.IsCanvasActive ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Turning the visualizer on is a click, which is what a browser share needs to start:
    /// a source that was waiting for one is started from it.
    /// </summary>
    public void ToggleVisualizer()
    {
        IsVisualizerEnabled = !IsVisualizerEnabled;
        if (!IsVisualizerEnabled)
        {
            return;
        }

        _visualizer.Retry();
        if (_vuMeter.Feed.StartResult == AudioLevelSourceStartResult.NeedsUserAction)
        {
            _vuMeter.SelectSource(_vuMeter.SelectedSource);
        }
    }

    /// <summary>The keyboard shortcut: the button's toggle, where the button is offered, with a toast naming the result.</summary>
    public void ToggleVisualizerFromKeyboard()
    {
        if (VisualizerToggleVisibility != Visibility.Visible)
        {
            return;
        }

        ToggleVisualizer();
        ShowToast(IsVisualizerEnabled ? VISUALIZER_TOAST : HasLyrics ? LYRICS_TOAST : VISUALIZER_OFF_TOAST);
    }

    public void CycleVisualizerStyle() => _visualizer.CycleStyle();

    private void OnVisualizerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VisualizerViewModel.GpuSummary)
            or nameof(VisualizerViewModel.FrameMetricsSummary)
            or nameof(VisualizerViewModel.RenderResolutionSummary)
            or nameof(VisualizerViewModel.Telemetry)
            or nameof(VisualizerViewModel.Capabilities))
        {
            return;
        }

        if (e.PropertyName == nameof(VisualizerViewModel.IsRenderingSupported))
        {
            UpdateVisualizerStage();
            return;
        }

        NotifyVisualizerProperties();
        RefreshNeedsHighRateTicks();
    }

    private void NotifyVisualizerProperties()
    {
        OnPropertyChanged(nameof(IsVisualizerEnabled));
        OnPropertyChanged(nameof(VisualizerToggleVisibility));
        OnPropertyChanged(nameof(VisualizerStyleToggleVisibility));
        OnPropertyChanged(nameof(VisualizerStyleText));
        OnPropertyChanged(nameof(VisualizerSurfaceVisibility));
        OnPropertyChanged(nameof(VisualizerCaptionVisibility));
        OnPropertyChanged(nameof(VisualizerCaptionText));
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(VisualizerHintText));
        OnPropertyChanged(nameof(VisualizerHintVisibility));
        OnPropertyChanged(nameof(VisualizerSourcePickerVisibility));
    }

    public bool IsInstrumental
    {
        get => _isInstrumental;
        set { if (_isInstrumental != value) { _isInstrumental = value; OnPropertyChanged(); } }
    }

    public bool IsInstrumentalBreak
    {
        get => _isInstrumentalBreak;
        set
        {
            if (_isInstrumentalBreak != value)
            {
                _isInstrumentalBreak = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(InstrumentalBreakVisibility));
                OnPropertyChanged(nameof(VisualizerCaptionText));
            }
        }
    }

    public string InstrumentalBreakText
    {
        get => _instrumentalBreakText;
        set { if (_instrumentalBreakText != value) { _instrumentalBreakText = value; OnPropertyChanged(); } }
    }

    public Visibility InstrumentalBreakVisibility =>
        IsInstrumentalBreak && IsLyricsShown && HasSyncedLyrics && !IsStaticLyricsMode ? Visibility.Visible : Visibility.Collapsed;

    public bool IsStaticLyricsMode
    {
        get => _isStaticLyricsMode;
        set
        {
            if (_isStaticLyricsMode != value)
            {
                _isStaticLyricsMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SyncedLyricsVisibility));
                OnPropertyChanged(nameof(StaticLyricsVisibility));
                OnPropertyChanged(nameof(ModeToggleText));
                OnPropertyChanged(nameof(ModeToggleIcon));
                OnPropertyChanged(nameof(StaticLyricsText));
                OnPropertyChanged(nameof(AutoScrollToggleVisibility));
                OnPropertyChanged(nameof(InstrumentalBreakVisibility));
                OnPropertyChanged(nameof(KaraokeToggleVisibility));
                OnPropertyChanged(nameof(ResumeAutoScrollVisibility));
            }
        }
    }

    public string StaticLyricsText => _lastLyrics?.PlainLyrics
        ?? (LyricLines.Count > 0
            ? string.Join("\n", LyricLines.Select(l => l.Text))
            : "No lyrics available.");

    public Visibility SyncedLyricsVisibility =>
        (!IsStaticLyricsMode && IsLyricsShown) ? Visibility.Visible : Visibility.Collapsed;

    public Visibility StaticLyricsVisibility =>
        (IsStaticLyricsMode && IsLyricsShown) ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ModeToggleVisibility => (HasSyncedLyrics && IsLyricsShown) ? Visibility.Visible : Visibility.Collapsed;
    public string ModeToggleText => IsStaticLyricsMode ? "Live Synced" : "Static View";
    public CantusIconKind ModeToggleIcon => IsStaticLyricsMode ? CantusIconKind.SyncedLyrics : CantusIconKind.StaticLyrics;

    public bool IsAutoScrollEnabled
    {
        get => _isAutoScrollEnabled;
        set
        {
            if (_isAutoScrollEnabled != value)
            {
                _isAutoScrollEnabled = value;
                _preferences.IsAutoScrollEnabled = value;
                if (!value)
                {
                    IsUserScrollingPaused = false;
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(AutoScrollToggleText));
                OnPropertyChanged(nameof(AutoScrollToggleIcon));
                OnPropertyChanged(nameof(AutoScrollToggleVisibility));
                OnPropertyChanged(nameof(ResumeAutoScrollVisibility));
                AutoScrollEnabledChanged?.Invoke(value);
            }
        }
    }

    public bool IsUserScrollingPaused
    {
        get => _isUserScrollingPaused;
        private set
        {
            if (_isUserScrollingPaused != value)
            {
                _isUserScrollingPaused = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ResumeAutoScrollVisibility));
            }
        }
    }

    internal long InterpolatedProgressMs => _interpolatedProgressMs;

    public string AutoScrollToggleText => IsAutoScrollEnabled ? "Autoscroll" : "Free Scroll";
    public CantusIconKind AutoScrollToggleIcon => IsAutoScrollEnabled ? CantusIconKind.Check : CantusIconKind.Close;
    public Visibility AutoScrollToggleVisibility => (HasSyncedLyrics && IsLyricsShown && !IsStaticLyricsMode) ? Visibility.Visible : Visibility.Collapsed;

    public bool IsKaraokeModeEnabled
    {
        get => _isKaraokeModeEnabled;
        set
        {
            if (_isKaraokeModeEnabled != value)
            {
                _isKaraokeModeEnabled = value;
                _preferences.IsKaraokeModeEnabled = value;
                foreach (LyricLineViewModel line in LyricLines)
                {
                    line.SetKaraokeEnabled(value);
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(KaraokeToggleVisibility));
            }
        }
    }

    public Visibility KaraokeToggleVisibility => (HasSyncedLyrics && IsLyricsShown && !IsStaticLyricsMode) ? Visibility.Visible : Visibility.Collapsed;

    public void ToggleKaraokeMode()
    {
        IsKaraokeModeEnabled = !IsKaraokeModeEnabled;
    }

    public Visibility ResumeAutoScrollVisibility => (IsAutoScrollEnabled && IsUserScrollingPaused && HasSyncedLyrics && IsLyricsShown && !IsStaticLyricsMode) ? Visibility.Visible : Visibility.Collapsed;

    public event Action<bool>? AutoScrollEnabledChanged;
    public event Action? AutoScrollResumed;

    public void ToggleStaticLyricsMode()
    {
        IsStaticLyricsMode = !IsStaticLyricsMode;
    }

    public void ToggleAutoScroll()
    {
        IsAutoScrollEnabled = !IsAutoScrollEnabled;
    }

    public void SetUserScrollingPaused(bool paused)
    {
        if (!IsAutoScrollEnabled && paused) return;
        IsUserScrollingPaused = paused;
    }

    public void ResumeAutoScroll()
    {
        IsUserScrollingPaused = false;
        AutoScrollResumed?.Invoke();
        if (ActiveLineIndex >= 0)
        {
            ActiveLineChanged?.Invoke(ActiveLineIndex);
        }
    }

    public int ActiveLineIndex
    {
        get => _activeLineIndex;
        private set
        {
            if (_activeLineIndex != value)
            {
                _activeLineIndex = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VisualizerCaptionText));
                UpdateLyricLineStates(value);
            }
        }
    }

    public event Action<int>? ActiveLineChanged;

    /// <summary>Raised after a new lyrics payload replaces the line collection, so views can reset their scroll position.</summary>
    public event Action? LyricsReloaded;

    public LyricsViewModel(
        ISignalRPlaybackClient client,
        ThemeManager? themeManager = null,
        ResponsiveLayoutManager? layoutManager = null,
        IClientPreferences? preferences = null,
        IDisplayPairingApi? pairingApi = null,
        DisplayCredentialStore? displayCredentials = null,
        TimeProvider? timeProvider = null,
        IDisplayManagementApi? displaysApi = null,
        PendingPairCodeStore? pendingPairCodes = null,
        ILyricsCorrectionService? lyricsCorrection = null,
        ISongLookupClient? lookupClient = null,
        IAudioLevelSourceProvider? audioLevelSources = null,
        ILocalPlayback? localPlayback = null,
        ISpotifySetupApi? spotifySetupApi = null)
    {
        _client = client;
        _themeManager = themeManager ?? ThemeManager.Instance;
        _layoutManager = layoutManager ?? ResponsiveLayoutManager.Instance;
        _preferences = preferences ?? new ClientPreferences(new LocalSettingsStore());
        _isAutoScrollEnabled = _preferences.IsAutoScrollEnabled;
        _isKaraokeModeEnabled = _preferences.IsKaraokeModeEnabled;
        _effects = new VisualEffectsViewModel(_preferences);
        _effects.PropertyChanged += OnEffectsPropertyChanged;
        _vuMeter = new VuMeterViewModel(
            _preferences,
            audioLevelSources,
            ClientLoggingManager.CreateLogger<VuMeterViewModel>(),
            new VuLevelPublisher(client));
        _visualizer = new VisualizerViewModel(
            _vuMeter.Feed,
            _preferences,
            ClientLoggingManager.CreateLogger<VisualizerViewModel>());
        _isVisualizerOnLyriclessTracks = _preferences.IsVisualizerEnabled;
        _isVisualizerOnLyricTracks = _preferences.IsVisualizerOnLyricTracks;
        _visualizer.IsEnabled = _isVisualizerOnLyriclessTracks || _isVisualizerOnLyricTracks;
        _visualizer.SetPalette(_themeManager.ActivePalette);
        _visualizer.PropertyChanged += OnVisualizerPropertyChanged;
        _ambientBackdrop = new AmbientBackdrop<Microsoft.UI.Xaml.Media.ImageSource>(
            CreateSharpBackdrop,
            CreateBlurredBackdropAsync,
            ClientLoggingManager.CreateLogger<LyricsViewModel>());
        _ambientBackdrop.SourceChanged += OnAmbientBackdropChanged;

        try
        {
            _dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        }
        catch
        {
            _dispatcherQueue = null;
        }

        _layoutManager.LayoutChanged += OnLayoutManagerChanged;
        _layoutManager.BreakpointChanged += OnLayoutBreakpointChanged;
        _themeManager.PaletteChanged += OnPaletteChanged;
        _themeManager.PropertyChanged += OnThemeManagerPropertyChanged;
        ApplyProgressColor(_themeManager.ActivePalette);

        _transport = new PlaybackTransport(client, _themeManager);
        _transport.SeekApplied += OnTransportSeekApplied;
        _transport.SeekReverted += OnTransportSeekReverted;

        _timing = new PlaybackTiming(client, _preferences, () => _transport.PlaybackState?.CurrentTrack?.Id);

        _session = new SessionViewModel(
            client,
            displaysApi ?? new DisplayManagementApi(client),
            timeProvider,
            RunOnUIThread,
            pendingPairCodes ?? new PendingPairCodeStore(new LocalSettingsStore()),
            spotifySetupApi: spotifySetupApi,
            localPlayback: localPlayback);
        _session.PropertyChanged += OnSessionPropertyChanged;
        _session.SessionEnded += () => EndAccountState(resetTransport: false);
        _session.LoggedOut += () => EndAccountState(resetTransport: true);
        _lookup = new SongLookupViewModel(lookupClient ?? new SongLookupClient(client, new HttpClient()));

        _pairing = new DisplayPairingViewModel(
            client,
            pairingApi ?? new DisplayPairingApi(client),
            displayCredentials ?? new DisplayCredentialStore(new LocalSettingsStore()),
            timeProvider,
            RunOnUIThread);
        _pairing.DisplayEnded += () => ClearPlayback(resetTransport: true);
        _trackCard = new TrackCardViewModel(_preferences, timeProvider, RunOnUIThread);
        _effects.ApplyDeviceRole(_pairing.IsDisplay);
        _visualizer.ApplyDeviceRole(_pairing.IsDisplay);
        _pairing.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DisplayPairingViewModel.IsDisplay))
            {
                _effects.ApplyDeviceRole(_pairing.IsDisplay);
                _visualizer.ApplyDeviceRole(_pairing.IsDisplay);
            }
        };

        _lyricsPicker = new LyricsPickerViewModel(
            lyricsCorrection ?? new LyricsCorrectionService(client),
            _session,
            () => _transport.PlaybackState?.CurrentTrack,
            _pairing);
        _lyricsPicker.LyricsChanged += OnPickerLyricsChanged;

        LyricLines.CollectionChanged += OnLyricLinesCollectionChanged;

        _client.ConnectionStateChanged += state => RunOnUIThread(() =>
        {
            ConnectionStatus = state;
            _pairing.ApplyConnectionState(state);
        });
        _client.PlaybackStateReceived += state => RunOnUIThread(() => OnPlaybackStateReceived(state));
        _client.LyricsReceived += lyrics => RunOnUIThread(() => OnLyricsReceived(lyrics));
        _client.TrackOffsetReceived += offset => RunOnUIThread(() => _timing.ApplyTrackOffset(offset));
        _client.SessionsReceived += sessions => RunOnUIThread(() =>
        {
            _pairing.ApplySessions(sessions);
            _session.ApplySessions(sessions);
        });
        _client.AuthSessionReceived += session => RunOnUIThread(() => _session.ApplyAuthSession(session));
        _client.SessionRevoked += userId => RunOnUIThread(() => _session.ApplySessionRevoked(userId));
        _client.DiagnosticsReceived += diag => RunOnUIThread(() => OnDiagnosticsReceived(diag));
        _client.DisplayPaired += pairing => RunOnUIThread(() => _pairing.ApplyDisplayPaired(pairing));
        _client.DisplayRevoked += displayId => RunOnUIThread(() => _pairing.ApplyDisplayRevoked(displayId));
        _client.CredentialRejected += () => RunOnUIThread(_pairing.ApplyCredentialRejected);
        _client.DisplaysChanged += () => RunOnUIThread(() => _ = _session.Displays.RefreshAsync());

        _ticker = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(HIGH_RATE_TICK_INTERVAL_MS)
        };
        _ticker.Tick += OnTick;
        _ticker.Start();

        _themeToastTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(THEME_TOAST_DURATION_MS)
        };
        _themeToastTimer.Tick += (s, e) => HideThemeToast();
        UpdateVisualizerStage();
        RefreshNeedsHighRateTicks();
    }

    private void RunOnUIThread(Action action)
    {
        if (_dispatcherQueue is not null)
        {
            try
            {
                if (!_dispatcherQueue.HasThreadAccess)
                {
                    _dispatcherQueue.TryEnqueue(() => action());
                    return;
                }
            }
            catch
            {
            }
        }
        action();
    }

    private void OnLyricLinesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            double active = _layoutManager.ActiveLyricsFontSize;
            double inactive = _layoutManager.InactiveLyricsFontSize;
            double past = _layoutManager.PastLyricsFontSize;
            foreach (LyricLineViewModel item in e.NewItems)
            {
                item.RefreshFontSizes(active, inactive, past);
            }
        }
    }

    public async Task InitializeAsync()
    {
        _ = _vuMeter.ActivateAsync();
        await _client.StartAsync();
    }

    public async Task ReportVisibilityAsync(bool isVisible)
    {
        await _client.ReportVisibilityAsync(isVisible);
    }

    public async Task RefreshPlaybackAsync()
    {
        await _client.RefreshPlaybackAsync();
    }

    private void OnLayoutManagerChanged()
    {
        RefreshLyricLineSizes();
        NotifyThemeToastVisibilities();
        RefreshDisplaysWhenSettingsOpen();
    }

    // A Display's REST calls move its last-seen time without a change event, so opening settings fetches again.
    private void RefreshDisplaysWhenSettingsOpen()
    {
        bool isSettingsActive = _layoutManager.IsMobileSettingsActive;
        if (isSettingsActive && !_wasSettingsActive)
        {
            _ = _session.Displays.RefreshAsync();
        }
        _wasSettingsActive = isSettingsActive;
    }

    private void OnLayoutBreakpointChanged(LayoutBreakpoint breakpoint)
    {
        RefreshLyricLineSizes();
        NotifyThemeToastVisibilities();
        RefreshDisplaysWhenSettingsOpen();
    }

    private void OnPaletteChanged(ColorPalette palette)
    {
        ApplyProgressColor(palette);
        UpdateAmbientBackground();
        _visualizer.SetPalette(palette);
    }

    private void ApplyProgressColor(ColorPalette palette)
    {
        KaraokeProgressBrush.SetColor(KaraokeProgressBrush.GetColor(_themeManager.CurrentMode, palette));
    }

    private void UpdateAmbientBackground()
    {
        _ambientBackdrop.Update(_themeManager.AmbientArtworkUrl, _effects.IsBackgroundBlurEnabled);
    }

    private void OnEffectsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VisualEffectsViewModel.IsBackgroundBlurEnabled))
        {
            UpdateAmbientBackground();
        }
        else if (e.PropertyName == nameof(VisualEffectsViewModel.IsVuMeterEnabled))
        {
            _vuMeter.IsEnabled = _effects.IsVuMeterEnabled;
        }
    }

    private void OnAmbientBackdropChanged()
    {
        OnPropertyChanged(nameof(AmbientBackgroundSource));
        OnPropertyChanged(nameof(AmbientBackgroundVisibility));
        OnPropertyChanged(nameof(AmbientScrimOpacity));
    }

    private static Microsoft.UI.Xaml.Media.ImageSource CreateSharpBackdrop(string artworkUrl) =>
        new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(artworkUrl));

    private async Task<Microsoft.UI.Xaml.Media.ImageSource?> CreateBlurredBackdropAsync(
        string artworkUrl,
        System.Threading.CancellationToken cancellationToken)
    {
        byte[]? png = await _themeManager.ArtColorService.GetBlurredArtworkPngAsync(artworkUrl, cancellationToken);
        if (png is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Microsoft.UI.Xaml.Media.Imaging.BitmapImage image = new();
        using System.IO.MemoryStream stream = new(png);
        await image.SetSourceAsync(stream.AsRandomAccessStream());
        return image;
    }

    private void OnThemeManagerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ThemeManager.CurrentMode))
        {
            ShowToast(_themeManager.CurrentMode.GetDisplayName());
        }
    }

    private void ShowToast(string text)
    {
        _themeToastText = text;
        _isThemeToastVisible = true;
        OnPropertyChanged(nameof(ThemeToastText));
        NotifyThemeToastVisibilities();

        _themeToastTimer.Stop();
        _themeToastTimer.Start();
    }

    internal void HideThemeToast()
    {
        _themeToastTimer.Stop();
        if (_isThemeToastVisible)
        {
            _isThemeToastVisible = false;
            NotifyThemeToastVisibilities();
        }
    }

    private void NotifyThemeToastVisibilities()
    {
        OnPropertyChanged(nameof(ThemeToastPageVisibility));
        OnPropertyChanged(nameof(ThemeToastStageVisibility));
    }

    public void RefreshLyricLineSizes()
    {
        double active = _layoutManager.ActiveLyricsFontSize;
        double inactive = _layoutManager.InactiveLyricsFontSize;
        double past = _layoutManager.PastLyricsFontSize;

        foreach (LyricLineViewModel line in LyricLines)
        {
            line.RefreshFontSizes(active, inactive, past);
        }
    }

    private void OnPlaybackStateReceived(PlaybackStatePayload? state)
    {
        if (state is null) return;

        long localNow = _transport.GetServerNowMs();
        state = _transport.ApplyServerState(state, localNow);
        _isStageCleared = false;
        RttMs = _client.RttMs;
        ClockSkewMs = _client.ClockOffsetMs;
        TransportType = _client.TransportType;

        if (state.CurrentTrack is null)
        {
            CurrentTitle = "No Track Playing";
            CurrentArtist = NoTrackHint;
            CurrentAlbum = string.Empty;
            AlbumArtUrl = null;
            DeviceName = NO_DEVICE;
            _themeManager.UpdateTrackMetadata(null, null, null);
            NotifyEmptyStateText();
            _lyricsPicker.NotifyTrackChanged();
            RefreshNeedsHighRateTicks();
            return;
        }

        TrackInfoPayload track = state.CurrentTrack;
        CurrentTitle = track.Title;
        CurrentArtist = track.Artist;
        CurrentAlbum = track.Album ?? string.Empty;
        AlbumArtUrl = track.AlbumArtUrl;
        DeviceName = ResolveDeviceName(state);
        NotifyEmptyStateText();
        _session.ApplyActiveUser(state.ActiveUserDisplayName, state.ActiveUserId);
        _lyricsPicker.NotifyTrackChanged();

        _themeManager.UpdateTrackMetadata(track.Title, track.Artist, track.AlbumArtUrl);

        long targetMs = ComputeTargetProgressMs(state, localNow);
        long drift = Math.Abs(_interpolatedProgressMs - targetMs);
        if (drift > 1500 || !_transport.IsPlaying)
        {
            _interpolatedProgressMs = targetMs;
            _lastTickTimestampMs = localNow;
        }

        RefreshNeedsHighRateTicks();
    }

    // Mirrors EvaluateInstrumentalBreak's definition of a break-length gap: a
    // line whose gap to the next line is at least this long has an
    // instrumental tail, and the underline should not pretend the whole gap is
    // sung.
    private const long INSTRUMENTAL_TAIL_GAP_MS = 8000;
    private const long SUNG_MS_PER_CHAR = 90;
    private const long SUNG_BASE_MS = 600;
    private const long MIN_ESTIMATED_SUNG_MS = 1500;
    private const long MIN_ESTIMATED_WORD_MS = 400;

    /// <summary>
    /// How long the active line's underline takes to fill. For continuous
    /// singing the gap to the next line IS the sung duration, and using it
    /// exactly makes the bar complete just as the next line activates. But
    /// when the gap is break-length (a long musical passage after the words),
    /// filling over the whole gap misrepresents the singing badly, so the fill
    /// is capped at a text-length estimate and the bar then sits complete
    /// while the instrumental-break indicator covers the remainder. "♪"
    /// placeholder lines keep the full gap: there the fill genuinely tracks
    /// progress through the interlude.
    /// </summary>
    internal static long ComputeLineFillDurationMs(string displayText, long gapMs)
    {
        if (gapMs < INSTRUMENTAL_TAIL_GAP_MS || displayText == "♪")
        {
            return gapMs;
        }

        long estimate = SUNG_BASE_MS + (displayText.Length * SUNG_MS_PER_CHAR);
        return Math.Clamp(estimate, MIN_ESTIMATED_SUNG_MS, gapMs);
    }

    /// <summary>
    /// Copies a line's syllables off the wire. Enhanced LRC word tags carry
    /// only start times, so a syllable without a duration is sung until the
    /// next syllable starts, and the last one until the line's fill end (the
    /// same capped estimate a line without syllables fills over). When that
    /// end is missing (the final line) or not after the last syllable's start,
    /// the last syllable gets a text-length estimate instead of snapping full.
    /// </summary>
    private static IReadOnlyList<SyllableTiming>? MapSyllables(
        List<LyricSyllablePayload>? syllables,
        long? lineFillEndMs)
    {
        if (syllables is null || syllables.Count == 0)
        {
            return null;
        }

        List<LyricSyllablePayload> present = syllables
            .Where(s => s is not null)
            .ToList();
        List<SyllableTiming> result = new(present.Count);
        for (int i = 0; i < present.Count; i++)
        {
            LyricSyllablePayload syllable = present[i];
            long durationMs = ResolveSyllableDurationMs(present, i, lineFillEndMs);
            result.Add(new SyllableTiming(syllable.TimestampMs, durationMs, syllable.Text ?? string.Empty));
        }

        return result.Count > 0 ? result : null;
    }

    private static long ResolveSyllableDurationMs(
        List<LyricSyllablePayload> present,
        int index,
        long? lineFillEndMs)
    {
        LyricSyllablePayload syllable = present[index];
        if (syllable.DurationMs > 0)
        {
            return syllable.DurationMs;
        }

        bool isLast = index + 1 == present.Count;
        long? untilMs = isLast ? lineFillEndMs : present[index + 1].TimestampMs;
        long durationMs = untilMs.HasValue ? Math.Max(untilMs.Value - syllable.TimestampMs, 0) : 0;
        if (isLast && durationMs == 0)
        {
            return EstimateWordSungMs(syllable.Text);
        }

        return durationMs;
    }

    private static long EstimateWordSungMs(string? text)
    {
        int visibleChars = (text ?? string.Empty).Trim().Length;
        return Math.Max(visibleChars * SUNG_MS_PER_CHAR, MIN_ESTIMATED_WORD_MS);
    }

    /// <summary>
    /// The picker's answer comes over HTTP while track changes arrive over
    /// SignalR, so the next track's lyrics can land first. Only apply the
    /// answer while it still belongs to the track on screen.
    /// </summary>
    private void OnPickerLyricsChanged(LyricsPayload lyrics)
    {
        string? playingTrackId = _transport.PlaybackState?.CurrentTrack?.Id;
        bool isForAnotherTrack = (_lastLyrics is not null && _lastLyrics.TrackId != lyrics.TrackId)
            || (playingTrackId is not null && playingTrackId != lyrics.TrackId);
        if (isForAnotherTrack)
        {
            return;
        }

        OnLyricsReceived(lyrics);
    }

    private void OnLyricsReceived(LyricsPayload? lyrics)
    {
        if (lyrics is null) return;

        _lastLyrics = lyrics;
        bool hasSynced = lyrics.Lines is not null && lyrics.Lines.Count > 0;
        bool hasPlain = !string.IsNullOrWhiteSpace(lyrics.PlainLyrics);
        HasLyrics = hasSynced || hasPlain;
        IsInstrumental = lyrics.IsInstrumental;
        NotifyEmptyStateText();

        IsStaticLyricsMode = !hasSynced && hasPlain;

        LyricLines.Clear();
        if (lyrics.Lines is not null)
        {
            AddLyricLines(lyrics.Lines);
        }
        ActiveLineIndex = -1;
        IsUserScrollingPaused = false;
        _transport.ClearSeekAnchor();

        OnPropertyChanged(nameof(StaticLyricsText));
        OnPropertyChanged(nameof(SyncedLyricsVisibility));
        OnPropertyChanged(nameof(StaticLyricsVisibility));
        OnPropertyChanged(nameof(ModeToggleVisibility));
        OnPropertyChanged(nameof(AutoScrollToggleVisibility));
        OnPropertyChanged(nameof(InstrumentalBreakVisibility));
        OnPropertyChanged(nameof(KaraokeToggleVisibility));
        OnPropertyChanged(nameof(ResumeAutoScrollVisibility));
        OnPropertyChanged(nameof(HasSyncedLyrics));
        OnPropertyChanged(nameof(HasPlainLyrics));

        // ActiveLineIndex resets to -1 here, and nothing scrolls on a negative
        // index - so without this event the stage keeps the previous track's
        // scroll offset (often the bottom) until the first line activates.
        LyricsReloaded?.Invoke();
    }

    private void AddLyricLines(List<LyricLinePayload> lines)
    {
        double active = _layoutManager.ActiveLyricsFontSize;
        double inactive = _layoutManager.InactiveLyricsFontSize;
        double past = _layoutManager.PastLyricsFontSize;

        for (int i = 0; i < lines.Count; i++)
        {
            LyricLinePayload line = lines[i];
            if (line is null) continue;

            LyricLineViewModel lineVm = CreateLyricLine(line, FindNextLineTimestampMs(lines, i));
            lineVm.RefreshFontSizes(active, inactive, past);
            lineVm.SetKaraokeEnabled(_isKaraokeModeEnabled);
            LyricLines.Add(lineVm);
        }
    }

    private static long? FindNextLineTimestampMs(List<LyricLinePayload> lines, int index)
    {
        for (int j = index + 1; j < lines.Count; j++)
        {
            if (lines[j] is not null)
            {
                return lines[j].TimestampMs;
            }
        }

        return null;
    }

    private static LyricLineViewModel CreateLyricLine(LyricLinePayload line, long? nextLineTimestampMs)
    {
        string displayText = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text;
        long? lineDurationMs = nextLineTimestampMs.HasValue && nextLineTimestampMs.Value > line.TimestampMs
            ? ComputeLineFillDurationMs(displayText, nextLineTimestampMs.Value - line.TimestampMs)
            : null;

        long? lineFillEndMs = lineDurationMs.HasValue ? line.TimestampMs + lineDurationMs.Value : null;

        return new LyricLineViewModel
        {
            TimestampMs = line.TimestampMs,
            Text = displayText,
            DurationMs = lineDurationMs,
            Syllables = MapSyllables(line.Syllables, lineFillEndMs)
        };
    }

    /// <summary>
    /// Clears the track, lyrics, and theme once the Session ends. Logout also
    /// drops the transport's playback state, so the empty stage asks the user
    /// to connect again.
    /// </summary>
    /// <summary>The next account to sign in on this client must not see the previous owner's lookup.</summary>
    private void EndAccountState(bool resetTransport)
    {
        ClearPlayback(resetTransport);
        _lookup.Reset();
    }

    private void ClearPlayback(bool resetTransport)
    {
        CurrentTitle = "No Track Playing";
        CurrentArtist = NoTrackHint;
        CurrentAlbum = string.Empty;
        AlbumArtUrl = null;
        _transport.IsPlaying = false;
        if (resetTransport)
        {
            _transport.Reset();
        }
        _isStageCleared = true;
        _lastLyrics = null;
        LyricLines.Clear();
        HasLyrics = false;
        IsStaticLyricsMode = false;
        ActiveLineIndex = -1;
        _themeManager.UpdateTrackMetadata(null, null, null);
        if (resetTransport)
        {
            NotifyEmptyStateText();
            _lyricsPicker.NotifyTrackChanged();
        }
        OnPropertyChanged(nameof(HasSyncedLyrics));
        OnPropertyChanged(nameof(HasPlainLyrics));
        OnPropertyChanged(nameof(ModeToggleVisibility));
        UpdateVisualizerStage();
    }

    /// <summary>A local player's name is the device; a Local Session never falls back to "Spotify".</summary>
    private string ResolveDeviceName(PlaybackStatePayload state)
    {
        if (!string.IsNullOrWhiteSpace(state.DeviceName))
        {
            return state.DeviceName;
        }

        bool isLocal = _session.IsLocalSession
            || string.Equals(state.Source, PlaybackStatePayload.SOURCE_LOCAL, StringComparison.OrdinalIgnoreCase);
        return isLocal ? LOCAL_DEVICE_FALLBACK : SPOTIFY_DEVICE_FALLBACK;
    }

    // The no-track copy depends on the Session kind and on whether this computer's players are offered.
    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionViewModel.CanControlPlayer))
        {
            OnPropertyChanged(nameof(CanUsePlayerControls));
            OnPropertyChanged(nameof(PlayerControlsVisibility));
            return;
        }

        if (e.PropertyName is not (nameof(SessionViewModel.IsLocalSession) or nameof(SessionViewModel.LocalChoiceVisibility)))
        {
            return;
        }

        if (_transport.PlaybackState?.CurrentTrack is null)
        {
            CurrentArtist = NoTrackHint;
        }

        NotifyEmptyStateText();
    }

    private void OnDiagnosticsReceived(DiagnosticsPayload? diag)
    {
        if (diag is null) return;

        PollerStatus = diag.PollerStatus ?? "Idle";
        ConnectedClients = diag.ConnectedClients;
        ActivePollIntervalMs = diag.ActivePollIntervalMs;
        _session.ApplyDiagnostics(diag);
        _pairing.ApplyDiagnostics(diag);
    }

    /// <summary>
    /// Advances playback, VU meter, and visualizer state using an external render loop clock
    /// (such as <c>CompositionTarget.Rendering</c>).
    /// </summary>
    public void OnRenderFrame(long nowMs) => AdvancePlayback(nowMs);

    /// <summary>
    /// Switches the internal fallback timer between external vsync driving, low-rate hidden
    /// polling (250 ms), and paused/idle suspension.
    /// </summary>
    public void SetRenderLoopMode(bool usesExternalRenderLoop, bool isVisible = true)
    {
        _hasRenderLoopMode = true;
        _usesExternalRenderLoop = usesExternalRenderLoop;
        _isHostVisible = isVisible;
        UpdateTickerState();
    }

    private void OnTick(object? sender, object e) => AdvancePlayback();

    /// <summary>
    /// One frame of the display clock: advances the interpolated position and
    /// derives the progress bar, active line, karaoke underline, and
    /// instrumental-break countdown from it.
    /// </summary>
    internal void AdvancePlayback() => AdvancePlayback(Environment.TickCount64);

    private void AdvancePlayback(long nowMs)
    {
        PlaybackStatePayload? state = _transport.PlaybackState;
        if (state?.CurrentTrack is null)
        {
            ProgressFraction = 0;
            ProgressText = "00:00";
            TotalDurationText = "00:00";
            IsInstrumentalBreak = false;
            _vuMeter.Update(nowMs, isPlaying: false);
            _visualizer.Update(nowMs);
            RefreshNeedsHighRateTicks();
            return;
        }

        TrackInfoPayload track = state.CurrentTrack;
        long durationMs = track.DurationMs;
        if (durationMs <= 0) durationMs = 1;

        long localNow = _transport.GetServerNowMs();
        UpdateInterpolatedProgress(state, localNow);

        long currentWithOffset = _transport.HoldAtSeekFloor(
            _timing.ComputeRenderPositionMs(_interpolatedProgressMs, durationMs));

        ProgressFraction = (double)currentWithOffset / durationMs;
        ProgressText = FormatTime(currentWithOffset);
        TotalDurationText = FormatTime(durationMs);
        _vuMeter.Update(nowMs, state.IsPlaying);
        _visualizer.Update(nowMs);

        UpdateActiveLyricLine(currentWithOffset);
        RefreshNeedsHighRateTicks();
    }

    private void RefreshNeedsHighRateTicks()
    {
        bool hasTrack = _transport.PlaybackState?.CurrentTrack is not null;
        bool needsHighRate = (hasTrack && _transport.IsPlaying) || _visualizer.NeedsFrameTicks;
        if (_needsHighRateTicks == needsHighRate)
        {
            return;
        }

        _needsHighRateTicks = needsHighRate;
        OnPropertyChanged(nameof(NeedsHighRateTicks));
        NeedsHighRateTicksChanged?.Invoke(this, needsHighRate);
        if (_hasRenderLoopMode)
        {
            UpdateTickerState();
        }
    }

    private void UpdateTickerState()
    {
        if (_usesExternalRenderLoop && _isHostVisible)
        {
            _ticker.Stop();
            return;
        }

        if (!_isHostVisible)
        {
            _ticker.Interval = TimeSpan.FromMilliseconds(LOW_RATE_TICK_INTERVAL_MS);
            _ticker.Start();
            return;
        }

        if (_needsHighRateTicks)
        {
            _ticker.Interval = TimeSpan.FromMilliseconds(HIGH_RATE_TICK_INTERVAL_MS);
            _ticker.Start();
        }
        else
        {
            _ticker.Stop();
        }
    }

    private void UpdateInterpolatedProgress(PlaybackStatePayload state, long localNow)
    {
        if (!state.IsPlaying)
        {
            _interpolatedProgressMs = ComputeTargetProgressMs(state, localNow);
            _lastTickTimestampMs = localNow;
            return;
        }

        long dt = _lastTickTimestampMs > 0 ? Math.Clamp(localNow - _lastTickTimestampMs, 1, 100) : 16;
        _lastTickTimestampMs = localNow;

        long targetMs = ComputeTargetProgressMs(state, localNow);

        // Monotonic Phase-Locked Loop (PLL) tracking
        long error = targetMs - _interpolatedProgressMs;
        if (Math.Abs(error) > 1500)
        {
            _interpolatedProgressMs = targetMs;
            return;
        }

        // Slew rate adjustment: steer smoothly up to +/- 5% to lock phase without jumping
        double slewAdjustment = Math.Clamp(error / 500.0, -0.05, 0.05);
        double deltaProgress = dt * (1.0 + slewAdjustment);
        _interpolatedProgressMs += (long)Math.Round(deltaProgress);
    }

    private void UpdateActiveLyricLine(long currentWithOffset)
    {
        if (LyricLines.Count == 0)
        {
            IsInstrumentalBreak = false;
            return;
        }

        int idx = FindActiveLineIndex(currentWithOffset);
        if (idx != ActiveLineIndex)
        {
            ActiveLineIndex = idx;
            ActiveLineChanged?.Invoke(idx);
        }

        if (_isKaraokeModeEnabled && idx >= 0 && idx < LyricLines.Count)
        {
            LyricLines[idx].UpdateLineProgress(currentWithOffset);
        }

        EvaluateInstrumentalBreak(idx, currentWithOffset);
    }

    private void EvaluateInstrumentalBreak(int activeIdx, long currentMs)
    {
        if (LyricLines.Count == 0)
        {
            IsInstrumentalBreak = false;
            return;
        }

        long nextTimestampMs = 0;
        bool hasNextLine = false;

        if (activeIdx < 0)
        {
            nextTimestampMs = LyricLines[0].TimestampMs;
            hasNextLine = true;
        }
        else if (activeIdx < LyricLines.Count - 1)
        {
            nextTimestampMs = LyricLines[activeIdx + 1].TimestampMs;
            long currentLineTimestamp = LyricLines[activeIdx].TimestampMs;
            if (nextTimestampMs - currentLineTimestamp >= 8000)
            {
                hasNextLine = true;
            }
        }

        if (hasNextLine && nextTimestampMs > currentMs)
        {
            long remainingMs = nextTimestampMs - currentMs;
            if (remainingMs >= 3000)
            {
                IsInstrumentalBreak = true;
                int remainingSeconds = (int)Math.Ceiling(remainingMs / 1000.0);
                InstrumentalBreakText = $"♪ Instrumental Interlude ({remainingSeconds:D2}s) ♪";
                return;
            }
        }

        IsInstrumentalBreak = false;
    }

    public int FindActiveLineIndex(long currentMs)
    {
        if (LyricLines.Count == 0) return -1;

        int low = 0;
        int high = LyricLines.Count - 1;
        int result = -1;

        while (low <= high)
        {
            int mid = (low + high) >> 1;
            if (LyricLines[mid].TimestampMs <= currentMs)
            {
                result = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return result;
    }

    private void UpdateLyricLineStates(int activeIdx)
    {
        for (int i = 0; i < LyricLines.Count; i++)
        {
            LyricLines[i].IsActive = (i == activeIdx);
            LyricLines[i].IsPast = (i < activeIdx);
        }
    }

    private static string FormatTime(long ms)
    {
        TimeSpan ts = TimeSpan.FromMilliseconds(ms);
        return $"{(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
