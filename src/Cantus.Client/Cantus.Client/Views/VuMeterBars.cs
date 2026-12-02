using System;
using System.ComponentModel;
using Cantus.Client.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Cantus.Client.Views;

/// <summary>
/// Draws <see cref="VuMeterViewModel"/> levels behind a seek bar as one seamless shape: a
/// smooth curve through every band (<see cref="VuMeterOutline"/>), mirrored about the seek
/// bar's centre line, over the played part only, with the whole spectrum (low to high
/// frequency) spread across that part. A horizontal gradient carries each band's
/// <see cref="VuMeterViewModel.GetBarOpacity"/> as the accent colour's alpha, so quiet
/// frequencies fade smoothly into a clear seek bar. Redrawn only when the meter raises
/// <see cref="VuMeterViewModel.LevelsUpdated"/> or the played edge moves half a pixel, and only
/// while it is on screen: every layout holds a meter, and the hidden ones stay loaded.
/// </summary>
public sealed partial class VuMeterBars : Canvas
{
    private const double MIN_WIDTH_CHANGE = 0.5;

    public static readonly DependencyProperty MeterProperty =
        DependencyProperty.Register(
            nameof(Meter),
            typeof(VuMeterViewModel),
            typeof(VuMeterBars),
            new PropertyMetadata(null, OnMeterChanged));

    public static readonly DependencyProperty ProgressProperty =
        DependencyProperty.Register(
            nameof(Progress),
            typeof(double),
            typeof(VuMeterBars),
            new PropertyMetadata(0.0, (d, e) => ((VuMeterBars)d).Redraw(force: false)));

    /// <summary>Supplies the colour; a solid brush is expected, and its colour is followed if it changes.</summary>
    public static readonly DependencyProperty BarBrushProperty =
        DependencyProperty.Register(
            nameof(BarBrush),
            typeof(Brush),
            typeof(VuMeterBars),
            new PropertyMetadata(null, (d, e) => ((VuMeterBars)d).WatchBrushes()));

    /// <summary>The colour a band blends to while it glows after maxing out (<see cref="VuMeterViewModel.PeakGlow"/>).</summary>
    public static readonly DependencyProperty PeakBrushProperty =
        DependencyProperty.Register(
            nameof(PeakBrush),
            typeof(Brush),
            typeof(VuMeterBars),
            new PropertyMetadata(null, (d, e) => ((VuMeterBars)d).WatchBrushes()));

    private readonly BrushColor _barColor;
    private readonly BrushColor _peakColor;
    private readonly FrameworkElement _host;
#if HAS_UNO && !__WASM__
    private readonly VuMeterSurface? _surface;
#endif
    private readonly Path? _shape;
    private LinearGradientBrush? _fill;
    private Color[] _bandColors = [];
    private VuMeterViewModel? _subscribed;
    private double _drawnWidth = -1;
    private bool _hasShape;
    private bool _isLoaded;

    public VuMeterBars()
    {
        IsHitTestVisible = false;
        _barColor = new BrushColor(() => Redraw(force: true));
        _peakColor = new BrushColor(() => Redraw(force: true));
#if HAS_UNO && !__WASM__
        if (VuMeterSurface.IsSupported)
        {
            _surface = new VuMeterSurface();
            _host = _surface;
        }
        else
#endif
        {
            _shape = new Path();
            _host = _shape;
        }

        Children.Add(_host);
        SizeChanged += (s, e) =>
        {
            // The host always covers the whole meter, so its layout never depends on the geometry.
            _host.Width = e.NewSize.Width;
            _host.Height = e.NewSize.Height;
            Redraw(force: true);
        };
        Loaded += (s, e) =>
        {
            _isLoaded = true;
            Subscribe(Meter);
            WatchBrushes();
        };
        Unloaded += (s, e) =>
        {
            _isLoaded = false;
            Subscribe(null);
            _barColor.Watch(null);
            _peakColor.Watch(null);
        };
    }

    public VuMeterViewModel? Meter
    {
        get => (VuMeterViewModel?)GetValue(MeterProperty);
        set => SetValue(MeterProperty, value);
    }

    /// <summary>The played fraction of the track, 0..1.</summary>
    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public Brush? BarBrush
    {
        get => (Brush?)GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    public Brush? PeakBrush
    {
        get => (Brush?)GetValue(PeakBrushProperty);
        set => SetValue(PeakBrushProperty, value);
    }

    private static void OnMeterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        VuMeterBars bars = (VuMeterBars)d;
        if (bars._isLoaded)
        {
            bars.Subscribe((VuMeterViewModel?)e.NewValue);
        }
    }

    private void Subscribe(VuMeterViewModel? meter)
    {
        if (_subscribed is not null)
        {
            _subscribed.LevelsUpdated -= OnLevelsUpdated;
            _subscribed.PropertyChanged -= OnMeterPropertyChanged;
        }

        _subscribed = meter;
        if (meter is not null)
        {
            meter.LevelsUpdated += OnLevelsUpdated;
            meter.PropertyChanged += OnMeterPropertyChanged;
        }

        UpdateVisibility();
        Redraw(force: true);
    }

    private void OnMeterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VuMeterViewModel.IsEnabled))
        {
            UpdateVisibility();
        }
    }

    private void UpdateVisibility()
    {
        Visibility = _subscribed?.IsEnabled == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLevelsUpdated(object? sender, EventArgs e) => Redraw(force: true);

    private void WatchBrushes()
    {
        if (!_isLoaded)
        {
            return;
        }

        _barColor.Watch(BarBrush);
        _peakColor.Watch(PeakBrush ?? BarBrush);
        Redraw(force: true);
    }

    private void Redraw(bool force)
    {
        if (!VisualTreeVisibility.IsEffectivelyVisible(this))
        {
            _drawnWidth = -1;
            ClearShape();
            return;
        }

        double playedWidth = Math.Clamp(Progress, 0, 1) * ActualWidth;
        if (!force && Math.Abs(playedWidth - _drawnWidth) < MIN_WIDTH_CHANGE)
        {
            return;
        }

        _drawnWidth = playedWidth;
        ReadOnlySpan<float> levels = _subscribed is null ? ReadOnlySpan<float>.Empty : _subscribed.Levels;
        if (playedWidth < 1 || ActualHeight <= 0 || levels.Length < 2 || IsAtRest(levels))
        {
            ClearShape();
            return;
        }

        Point[] outline = VuMeterOutline.Build(levels, playedWidth, ActualHeight);
        ReadOnlySpan<Color> bandColors = ComputeBandColors(levels, _subscribed!.PeakGlow);
        _hasShape = true;
#if HAS_UNO && !__WASM__
        if (_surface is not null)
        {
            _surface.Draw(outline, bandColors, playedWidth);
            return;
        }
#endif
        _shape!.Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), VuMeterOutline.ToPathData(outline));
        UpdateFill(bandColors);
    }

    private void ClearShape()
    {
        if (!_hasShape)
        {
            return;
        }

        _hasShape = false;
#if HAS_UNO && !__WASM__
        _surface?.Clear();
#endif
        if (_shape is not null)
        {
            _shape.Data = null;
        }
    }

    private ReadOnlySpan<Color> ComputeBandColors(ReadOnlySpan<float> levels, ReadOnlySpan<float> peakGlow)
    {
        if (_bandColors.Length != levels.Length)
        {
            _bandColors = new Color[levels.Length];
        }

        for (int i = 0; i < levels.Length; i++)
        {
            _bandColors[i] = VuMeterViewModel.GetBandColor(_barColor.Color, _peakColor.Color, levels[i], peakGlow[i]);
        }

        return _bandColors;
    }

    /// <summary>
    /// Keeps one brush and only recolours its stops: Uno retains memory for every gradient
    /// stop ever created, so a new brush per frame grows the heap for as long as music plays.
    /// </summary>
    private void UpdateFill(ReadOnlySpan<Color> bandColors)
    {
        if (_fill is null || _fill.GradientStops.Count != bandColors.Length)
        {
            _fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int i = 0; i < bandColors.Length; i++)
            {
                _fill.GradientStops.Add(new GradientStop
                {
                    Offset = (double)i / (bandColors.Length - 1),
                    Color = bandColors[i],
                });
            }

            _shape!.Fill = _fill;
            return;
        }

        for (int i = 0; i < bandColors.Length; i++)
        {
            GradientStop stop = _fill.GradientStops[i];
            if (stop.Color != bandColors[i])
            {
                stop.Color = bandColors[i];
            }
        }
    }

    private static bool IsAtRest(ReadOnlySpan<float> levels)
    {
        foreach (float level in levels)
        {
            if (level > VuMeterViewModel.INVISIBLE_LEVEL)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The colour of a brush, followed as it changes: the theme recolours its accent brushes in
    /// place, so only watching which brush is bound would miss a palette switch.
    /// </summary>
    private sealed class BrushColor
    {
        private readonly Action _changed;
        private SolidColorBrush? _brush;
        private long _token;

        public BrushColor(Action changed)
        {
            _changed = changed;
        }

        public Color Color => _brush?.Color ?? Colors.White;

        public void Watch(Brush? brush)
        {
            _brush?.UnregisterPropertyChangedCallback(SolidColorBrush.ColorProperty, _token);
            _brush = brush as SolidColorBrush;
            if (_brush is not null)
            {
                _token = _brush.RegisterPropertyChangedCallback(SolidColorBrush.ColorProperty, (s, e) => _changed());
            }
        }
    }
}
