using System;
using System.ComponentModel;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cantus.Client.Views;

/// <summary>
/// Hosts the head's <see cref="VisualizerSurface"/> behind the lyrics stage and
/// forwards frames whenever <see cref="VisualizerViewModel.FrameReady"/> fires.
/// </summary>
public sealed partial class VisualizerView : Grid
{
    // A longer gap than this between two paints means the trail shows a moment that is long gone.
    private const long STALE_TRAIL_MS = 250;

#if __WASM__
    private const bool IS_BROWSER = true;
#else
    private const bool IS_BROWSER = false;
#endif

    public static readonly DependencyProperty VisualizerProperty =
        DependencyProperty.Register(
            nameof(Visualizer),
            typeof(VisualizerViewModel),
            typeof(VisualizerView),
            new PropertyMetadata(null, OnVisualizerChanged));

    private VisualizerViewModel? _subscribed;
    private bool _isLoaded;

#if HAS_UNO
    private static readonly ILogger<VisualizerView> _logger = ClientLoggingManager.CreateLogger<VisualizerView>();

    // Shared by every instance: a host that failed once fails the same way in the next layout.
    private static bool _hasFailed;

    private VisualizerSurface? _surface;
    private long _lastPaintMs = long.MinValue;
    private bool _forceSoftwareFallback;
    private VisualizerState _lastState = VisualizerState.Off;
#endif

    public VisualizerView()
    {
        IsHitTestVisible = false;
        Loaded += (s, e) =>
        {
            _isLoaded = true;
            CreateHost();
            Subscribe(Visualizer);
        };
        Unloaded += (s, e) =>
        {
            _isLoaded = false;
            Subscribe(null);
            ReleaseHost();
        };
        SizeChanged += (s, e) => SyncViewport();
    }

    public VisualizerViewModel? Visualizer
    {
        get => (VisualizerViewModel?)GetValue(VisualizerProperty);
        set => SetValue(VisualizerProperty, value);
    }

    private static void OnVisualizerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        VisualizerView view = (VisualizerView)d;
        if (view._isLoaded)
        {
            view.Subscribe((VisualizerViewModel?)e.NewValue);
        }
    }

    private void Subscribe(VisualizerViewModel? visualizer)
    {
        if (_subscribed is not null)
        {
            _subscribed.FrameReady -= OnFrameReady;
            _subscribed.SoftwareFallbackRequested -= OnSoftwareFallbackRequested;
            _subscribed.PropertyChanged -= OnVisualizerPropertyChanged;
            _subscribed.SettingsChanged -= OnSettingsChanged;
        }

        _subscribed = visualizer;
        if (visualizer is not null)
        {
            visualizer.SetHost(IsHostSupported, IS_BROWSER);
            visualizer.FrameReady += OnFrameReady;
            visualizer.SoftwareFallbackRequested += OnSoftwareFallbackRequested;
            visualizer.PropertyChanged += OnVisualizerPropertyChanged;
            visualizer.SettingsChanged += OnSettingsChanged;
#if HAS_UNO
            _forceSoftwareFallback = false;
            _lastState = visualizer.State;
#endif
            SyncViewport();
        }
    }

#if HAS_UNO
    private static bool IsHostSupported => VisualizerSurface.IsSupported && !_hasFailed;

    private void CreateHost()
    {
        if (_surface is not null || !IsHostSupported)
        {
            return;
        }

        _surface = new VisualizerSurface
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Children.Add(_surface);
    }

    private void ReleaseHost()
    {
        if (_surface is not null)
        {
            _surface.Release();
            Children.Remove(_surface);
            _surface = null;
        }

        _lastPaintMs = long.MinValue;
    }

    private void OnSoftwareFallbackRequested(object? sender, EventArgs e)
    {
        _forceSoftwareFallback = true;
    }

    private void OnVisualizerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_subscribed is not VisualizerViewModel visualizer)
        {
            return;
        }

        if (e.PropertyName == nameof(VisualizerViewModel.RenderMode)
            && visualizer.RenderMode != VisualizerRenderMode.Software)
        {
            _forceSoftwareFallback = false;
        }
        else if (e.PropertyName == nameof(VisualizerViewModel.IsEnabled) && visualizer.IsEnabled)
        {
            _forceSoftwareFallback = false;
        }
        else if (e.PropertyName == nameof(VisualizerViewModel.State))
        {
            if (_lastState == VisualizerState.TooSlow && visualizer.State != VisualizerState.TooSlow)
            {
                _forceSoftwareFallback = false;
            }

            _lastState = visualizer.State;
        }
    }

    private void OnFrameReady(object? sender, EventArgs e)
    {
        if (_subscribed is not VisualizerViewModel visualizer
            || _surface is not VisualizerSurface surface)
        {
            return;
        }

        if (!IsEffectivelyVisible() || ActualWidth < 1 || ActualHeight < 1)
        {
            if (surface.HasContent)
            {
                surface.Clear();
            }

            _lastPaintMs = long.MinValue;
            return;
        }

        ConsumeSurfaceFeedback(visualizer, surface);

        // Normally a no-op: the size is passed on when it changes. A layout that was
        // collapsed and is shown again keeps its size, so nothing else tells.
        visualizer.SetViewport(ActualWidth, ActualHeight, GetDpiScale(), isSettled: !surface.HasContent);
        bool resetTrail = _lastPaintMs != long.MinValue && visualizer.FrameTimeMs - _lastPaintMs > STALE_TRAIL_MS;
        _lastPaintMs = visualizer.IsResting ? long.MinValue : visualizer.FrameTimeMs;

        PresentFrame(visualizer, surface, resetTrail);
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_subscribed is not VisualizerViewModel visualizer
            || _surface is not VisualizerSurface surface)
        {
            return;
        }

        surface.RefreshCapabilities(visualizer.RenderMode, _forceSoftwareFallback);
        ConsumeSurfaceFeedback(visualizer, surface);

        if (surface.HasContent
            && !visualizer.IsResting
            && IsEffectivelyVisible()
            && ActualWidth >= 1
            && ActualHeight >= 1)
        {
            PresentFrame(visualizer, surface, resetTrail: false);
        }
    }

    private void PresentFrame(VisualizerViewModel visualizer, VisualizerSurface surface, bool resetTrail)
    {
        try
        {
            surface.Present(
                visualizer.DrawList,
                visualizer.Quality,
                visualizer.FrameSerial,
                visualizer.IsResting,
                visualizer.RenderMode,
                _forceSoftwareFallback,
                resetTrail);
            ConsumeSurfaceFeedback(visualizer, surface);
        }
        catch (Exception ex)
        {
            // This runs inside the playback clock's tick: a host that cannot paint must not
            // take the lyrics down with it, so it is given up for good instead.
            _logger.LogError(ex, "The visualizer could not paint and was turned off");
            TurnOffForEveryLayout();
            ReleaseHost();
            visualizer.SetHost(isRenderingSupported: false, IS_BROWSER);
        }
    }

    private static void ConsumeSurfaceFeedback(VisualizerViewModel visualizer, VisualizerSurface surface)
    {
        while (surface.TryConsumeCapabilities(out VisualizerGpuCapabilities capabilities))
        {
            visualizer.ReportCapabilities(capabilities);
        }

        while (surface.TryConsumeTelemetry(out double submitMs, out double presentedIntervalMs))
        {
            visualizer.ReportFramePresented(submitMs, presentedIntervalMs, visualizer.FrameTimeMs);
        }
    }

    /// <summary>
    /// Passes the size on before the next frame is composed for it. Every layout holds an
    /// instance; only the one on screen speaks.
    /// </summary>
    private static void TurnOffForEveryLayout() => _hasFailed = true;

    private void SyncViewport()
    {
        if (_subscribed is not VisualizerViewModel visualizer
            || ActualWidth < 1
            || ActualHeight < 1
            || !IsEffectivelyVisible())
        {
            return;
        }

        visualizer.SetViewport(
            ActualWidth,
            ActualHeight,
            GetDpiScale(),
            isSettled: _surface is null || !_surface.HasContent);
    }

    private double GetDpiScale()
    {
        double scale = XamlRoot?.RasterizationScale ?? VisualizerQuality.MIN_DPI_SCALE;
        return double.IsFinite(scale) && scale > 0d ? scale : VisualizerQuality.MIN_DPI_SCALE;
    }

    private bool IsEffectivelyVisible() => VisualTreeVisibility.IsEffectivelyVisible(this);
#else
    private static bool IsHostSupported => VisualizerSurface.IsSupported;

    private static void CreateHost()
    {
    }

    private static void ReleaseHost()
    {
    }

    private static void OnSoftwareFallbackRequested(object? sender, EventArgs e)
    {
    }

    private static void OnVisualizerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
    }

    private static void OnFrameReady(object? sender, EventArgs e)
    {
    }

    private static void OnSettingsChanged(object? sender, EventArgs e)
    {
    }

    private static void SyncViewport()
    {
    }
#endif
}
