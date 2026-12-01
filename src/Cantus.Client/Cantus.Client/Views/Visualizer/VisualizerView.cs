using System;
using System.Diagnostics;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cantus.Client.Views;

/// <summary>
/// Paints the frames of a <see cref="VisualizerViewModel"/> behind the lyrics stage.
/// It owns the painter and the head's <see cref="VisualizerSurface"/>, and paints only
/// when the view model raises <see cref="VisualizerViewModel.FrameReady"/>: nothing
/// here has a clock of its own. Several instances can be loaded at once (one per
/// layout); only the one that is really on screen paints.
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
    private VisualizerPainter? _painter;
    private long _lastPaintMs = long.MinValue;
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
        }

        _subscribed = visualizer;
        if (visualizer is not null)
        {
            visualizer.SetHost(IsHostSupported, IS_BROWSER);
            visualizer.FrameReady += OnFrameReady;
            SyncViewport();
        }
    }

#if HAS_UNO
    private static bool IsHostSupported => VisualizerSurface.IsSupported && !_hasFailed;

    private void CreateHost()
    {
        // The desktop surface throws from its constructor where it is not supported.
        if (_surface is not null || !IsHostSupported)
        {
            return;
        }

        _surface = new VisualizerSurface
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _painter = new VisualizerPainter();
        Children.Add(_surface);
    }

    /// <param name="isBroken">True after a failed paint, when the surface must not be asked for anything more.</param>
    private void ReleaseHost(bool isBroken = false)
    {
        if (_surface is not null)
        {
            if (!isBroken)
            {
                _surface.Clear();
            }

            Children.Remove(_surface);
            _surface = null;
        }

        _painter?.Dispose();
        _painter = null;
        _lastPaintMs = long.MinValue;
    }

    private void OnFrameReady(object? sender, EventArgs e)
    {
        if (_subscribed is not VisualizerViewModel visualizer
            || _surface is not VisualizerSurface surface
            || _painter is not VisualizerPainter painter)
        {
            return;
        }

        if (!IsEffectivelyVisible() || ActualWidth < 1 || ActualHeight < 1)
        {
            if (surface.HasContent)
            {
                painter.Clear();
                surface.Clear();
            }

            return;
        }

        // Normally a no-op: the size is passed on when it changes. A layout that was
        // collapsed and is shown again keeps its size, so nothing else tells.
        visualizer.SetViewport(ActualWidth, ActualHeight, isSettled: !surface.HasContent);
        if (_lastPaintMs != long.MinValue && visualizer.FrameTimeMs - _lastPaintMs > STALE_TRAIL_MS)
        {
            painter.Clear();
        }

        _lastPaintMs = visualizer.FrameTimeMs;

        // Measures cost for the quality governor only; it never drives motion.
        long started = Stopwatch.GetTimestamp();
        try
        {
            painter.Render(visualizer.DrawList, visualizer.Quality, visualizer.IsResting);
            surface.Present(painter, visualizer.Quality.UseNearestUpscale);
        }
        catch (Exception ex)
        {
            // This runs inside the playback clock's tick: a host that cannot paint must not
            // take the lyrics down with it, so it is given up for good instead.
            _logger.LogError(ex, "The visualizer could not paint and was turned off");
            _hasFailed = true;
            ReleaseHost(isBroken: true);
            visualizer.SetHost(isRenderingSupported: false, IS_BROWSER);
            return;
        }

        visualizer.ReportPaint(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>
    /// Passes the size on before the next frame is composed for it. Every layout holds an
    /// instance; only the one on screen speaks.
    /// </summary>
    private void SyncViewport()
    {
        if (_subscribed is not VisualizerViewModel visualizer
            || ActualWidth < 1
            || ActualHeight < 1
            || !IsEffectivelyVisible())
        {
            return;
        }

        visualizer.SetViewport(ActualWidth, ActualHeight, isSettled: _surface is null || !_surface.HasContent);
    }

    /// <summary>
    /// False while this view or any ancestor is collapsed, or it is not in a window. A
    /// collapsed layout keeps its last size, so the size alone cannot tell.
    /// </summary>
    private bool IsEffectivelyVisible()
    {
        if (XamlRoot is null)
        {
            return false;
        }

        DependencyObject? node = this;
        while (node is not null)
        {
            if (node is UIElement { Visibility: Visibility.Collapsed })
            {
                return false;
            }

            node = VisualTreeHelper.GetParent(node);
        }

        return true;
    }
#else
    private static bool IsHostSupported => VisualizerSurface.IsSupported;

    private static void CreateHost()
    {
    }

    private static void ReleaseHost()
    {
    }

    private static void OnFrameReady(object? sender, EventArgs e)
    {
    }

    private static void SyncViewport()
    {
    }
#endif
}
