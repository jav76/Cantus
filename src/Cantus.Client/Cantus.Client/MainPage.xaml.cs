using System;
using System.Net.Http;
using Cantus.Client.LocalPlayback;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.Services.Audio;
using Cantus.Client.ViewModels;
using Cantus.Client.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Cantus.Client;

public sealed partial class MainPage : Page
{
    public LyricsViewModel ViewModel { get; }

    public ThemeManager Theme => ViewModel.Theme;

    public ResponsiveLayoutManager Layout => ViewModel.Layout;

    public DisplayPairingViewModel Pairing => ViewModel.Pairing;

    public DisplaysViewModel Displays => ViewModel.Session.Displays;

    public VisualEffectsViewModel Effects => ViewModel.Effects;

    public TrackCardViewModel TrackCard => ViewModel.TrackCard;

    private readonly DispatcherTimer _visibilityChecker = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _isPageLoaded;
    private bool _isHostVisible = true;
    private bool _isRenderLoopHooked;
    private bool _isFrameQueued;

    public MainPage()
    {
        SignalRPlaybackClient client = new(ClientStartupOptions.ServerUrl);
        ClientPreferences preferences = new(new LocalSettingsStore());
        SongLookupClient lookupClient = new(client, new HttpClient());
        LocalPlaybackBootstrap localPlayback = LocalPlaybackBootstrap.Create(client, new LocalSettingsStore());
        ViewModel = new LyricsViewModel(
            client,
            ThemeManager.Instance,
            ResponsiveLayoutManager.Instance,
            preferences,
            lookupClient: lookupClient,
            audioLevelSources: new PlatformAudioLevelSourceProvider(client),
            localPlayback: localPlayback);
        InitializeComponent();
        MobileTabSwipe.Attach(MobileTabContent, ViewModel.Layout);
        OpenPairLink();

        Loaded += async (s, e) =>
        {
            _isPageLoaded = true;
            _isHostVisible = WasmInterop.IsDocumentVisible();
            ViewModel.NeedsHighRateTicksChanged += OnNeedsHighRateTicksChanged;
            ViewModel.SetRenderLoopMode(usesExternalRenderLoop: true, isVisible: _isHostVisible);
            SyncRenderLoopSubscription();

            if (ActualWidth > 0 && ActualHeight > 0)
            {
                ViewModel.Layout.UpdateDimensions(ActualWidth, ActualHeight);
            }
#if !__WASM__
            await LocalServerManager.ForThisApp.WhenStartedAsync();
#endif
            await ViewModel.InitializeAsync();
            // Not awaited: it logs its own failures, and a slow player bus must not hold up the page.
            _ = localPlayback.StartAsync();

            await OpenConnectLinkAsync();
        };

        Unloaded += (s, e) =>
        {
            _isPageLoaded = false;
            ViewModel.NeedsHighRateTicksChanged -= OnNeedsHighRateTicksChanged;
            SyncRenderLoopSubscription();
            _isFrameQueued = false;
            ViewModel.SetRenderLoopMode(usesExternalRenderLoop: false, isVisible: _isHostVisible);
            _visibilityChecker.Stop();
        };

        ViewModel.ActiveLineChanged += OnActiveLineChanged;
        KeyDown += OnPageKeyDown;

        _visibilityChecker.Tick += async (s, e) =>
        {
            bool currentVis = WasmInterop.IsDocumentVisible();
            if (currentVis != _isHostVisible)
            {
                _isHostVisible = currentVis;
                ViewModel.SetRenderLoopMode(usesExternalRenderLoop: _isPageLoaded, isVisible: currentVis);
                SyncRenderLoopSubscription();
                await ViewModel.ReportVisibilityAsync(currentVis);
                if (currentVis)
                {
                    await ViewModel.RefreshPlaybackAsync();
                }
            }
        };
        _visibilityChecker.Start();

        PointerPressed += async (s, e) =>
        {
            if (!_isHostVisible)
            {
                _isHostVisible = true;
                ViewModel.SetRenderLoopMode(usesExternalRenderLoop: _isPageLoaded, isVisible: true);
                SyncRenderLoopSubscription();
                await ViewModel.ReportVisibilityAsync(true);
                await ViewModel.RefreshPlaybackAsync();
            }
        };
    }

    private void OnNeedsHighRateTicksChanged(object? sender, bool needsHighRateTicks)
    {
        SyncRenderLoopSubscription();
    }

    private void OnCompositionTargetRendering(object? sender, object e)
    {
        if (_isFrameQueued || !_isPageLoaded || !_isHostVisible)
        {
            return;
        }

        _isFrameQueued = true;
        if (!DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                DispatchRenderFrame))
        {
            _isFrameQueued = false;
        }
    }

    private void DispatchRenderFrame()
    {
        _isFrameQueued = false;
        if (!_isPageLoaded || !_isHostVisible || !ViewModel.NeedsHighRateTicks)
        {
            return;
        }

        ViewModel.OnRenderFrame(Environment.TickCount64);
    }

    private void SyncRenderLoopSubscription()
    {
        bool shouldHook = _isPageLoaded && _isHostVisible && ViewModel.NeedsHighRateTicks;
        if (shouldHook == _isRenderLoopHooked)
        {
            return;
        }

        _isRenderLoopHooked = shouldHook;
        if (shouldHook)
        {
            CompositionTarget.Rendering += OnCompositionTargetRendering;
        }
        else
        {
            CompositionTarget.Rendering -= OnCompositionTargetRendering;
        }
    }

    /// <summary>
    /// A <c>?pair=</c> link from a Display's QR opens the approval prompt. The parameter is
    /// removed from the address so a reload does not ask again.
    /// </summary>
    private void OpenPairLink()
    {
        string search = WasmInterop.GetLocationSearch();
        if (string.IsNullOrEmpty(search) || Pairing.IsDisplay)
        {
            return;
        }

        if (Displays.OpenApprovalFromLink(search))
        {
            WasmInterop.RemoveQueryParameter(DisplayPairingViewModel.PAIR_QUERY_PARAMETER);
        }
    }

    /// <summary>Opens the Connect Spotify setup screen for the sign-in failure page's <c>?connect=spotify</c> link.</summary>
    private async System.Threading.Tasks.Task OpenConnectLinkAsync()
    {
        if (Pairing.IsDisplay || !SpotifySetupViewModel.IsConnectLink(WasmInterop.GetLocationSearch()))
        {
            return;
        }

        WasmInterop.RemoveQueryParameter(SpotifySetupViewModel.CONNECT_QUERY_PARAMETER);
        await SpotifySignIn.StartAsync(ViewModel.Session, XamlRoot);
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            ViewModel.Layout.UpdateDimensions(e.NewSize.Width, e.NewSize.Height);
        }
    }

    private void OnActiveLineChanged(int idx)
    {
        if (idx < 0 || idx >= ViewModel.LyricLines.Count) return;

        if (ViewModel.Layout.IsFullscreenTv)
        {
            KioskLyricsStage?.ScrollToActiveLine(idx);
        }
        else if (ViewModel.Layout.IsSmall)
        {
            MobileLyricsStage?.ScrollToActiveLine(idx);
        }
        else
        {
            StandardLyricsStage?.ScrollToActiveLine(idx);
        }
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // While the Display prompt is open, Escape closes it even when focus is outside it.
        if (Displays.IsPromptOpen)
        {
            if (e.Key == VirtualKey.Escape)
            {
                Displays.CancelPrompt();
                e.Handled = true;
            }
            return;
        }

        // Letters typed into a field (including the Find a song box inside a dialog) are not shortcuts.
        if (e.OriginalSource is TextBox
            || (XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is TextBox))
        {
            return;
        }

        if (e.Key == VirtualKey.F11 || e.Key == VirtualKey.K)
        {
            ViewModel.Layout.ToggleKioskMode();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.T)
        {
            ViewModel.Theme.CycleNextTheme();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.V)
        {
            ViewModel.ToggleVisualizerFromKeyboard();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.M && ViewModel.Layout.IsSmall)
        {
            ViewModel.Layout.CycleMobileView();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && ViewModel.Layout.IsKioskMode)
        {
            ViewModel.Layout.IsKioskMode = false;
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.P && ViewModel.Layout.ShowSidebar)
        {
            ViewModel.TrackCard.TogglePin();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && ViewModel.TrackCard.IsRevealed)
        {
            StandardTrackCardHost.DismissFromKeyboard();
            e.Handled = true;
        }
        else if ((int)e.Key == 219) // [ (OEM4): reduce compensation, lyrics render earlier
        {
            ViewModel.Timing.AdjustLatencyCompensation(-50);
            e.Handled = true;
        }
        else if ((int)e.Key == 221) // ] (OEM6): increase compensation, lyrics render later
        {
            ViewModel.Timing.AdjustLatencyCompensation(50);
            e.Handled = true;
        }
    }

    public Visibility GetStandardDesktopViewVisibility(LayoutBreakpoint? breakpoint = null)
    {
        LayoutBreakpoint bp = breakpoint ?? ResponsiveLayoutManager.Instance.CurrentBreakpoint;
        return (bp == LayoutBreakpoint.Large || bp == LayoutBreakpoint.Medium)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public Visibility GetMobileViewVisibility(LayoutBreakpoint? breakpoint = null)
    {
        LayoutBreakpoint bp = breakpoint ?? ResponsiveLayoutManager.Instance.CurrentBreakpoint;
        return bp == LayoutBreakpoint.Small ? Visibility.Visible : Visibility.Collapsed;
    }

    public Visibility GetKioskViewVisibility(LayoutBreakpoint? breakpoint = null)
    {
        LayoutBreakpoint bp = breakpoint ?? ResponsiveLayoutManager.Instance.CurrentBreakpoint;
        return bp == LayoutBreakpoint.FullscreenTv ? Visibility.Visible : Visibility.Collapsed;
    }

    public Visibility GetMobileLyricsVisibility(MobileViewMode? viewMode = null)
    {
        MobileViewMode vm = viewMode ?? ResponsiveLayoutManager.Instance.MobileView;
        return vm == MobileViewMode.Lyrics ? Visibility.Visible : Visibility.Collapsed;
    }

    public Visibility GetMobileNowPlayingVisibility(MobileViewMode? viewMode = null)
    {
        MobileViewMode vm = viewMode ?? ResponsiveLayoutManager.Instance.MobileView;
        return vm == MobileViewMode.NowPlaying ? Visibility.Visible : Visibility.Collapsed;
    }

    public Visibility GetMobileSettingsVisibility(MobileViewMode? viewMode = null)
    {
        MobileViewMode vm = viewMode ?? ResponsiveLayoutManager.Instance.MobileView;
        return vm == MobileViewMode.SyncAndSettings ? Visibility.Visible : Visibility.Collapsed;
    }

    private static double GetColumnSpacing(LayoutBreakpoint breakpoint) =>
        breakpoint == LayoutBreakpoint.Medium ? 16.0 : 24.0;

    public Thickness GetStandardLyricsMargin(TrackCardMode mode, double sidePanelWidth, LayoutBreakpoint breakpoint)
    {
        double left = mode == TrackCardMode.AutoHide
            ? TrackCardHost.HANDLE_LANE_WIDTH
            : sidePanelWidth + GetColumnSpacing(breakpoint);
        return new Thickness(left, 0, 0, 0);
    }
}
