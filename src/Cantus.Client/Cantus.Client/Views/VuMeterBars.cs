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
/// <see cref="VuMeterViewModel.LevelsUpdated"/> or the played edge moves half a pixel.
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

    private readonly Path _shape = new();
    private readonly BrushColor _barColor;
    private readonly BrushColor _peakColor;
    private VuMeterViewModel? _subscribed;
    private double _drawnWidth = -1;
    private bool _isLoaded;

    public VuMeterBars()
    {
        IsHitTestVisible = false;
        _barColor = new BrushColor(() => Redraw(force: true));
        _peakColor = new BrushColor(() => Redraw(force: true));
        Children.Add(_shape);
        SizeChanged += (s, e) =>
        {
            // The shape always covers the whole meter, so its layout never depends on the geometry.
            _shape.Width = e.NewSize.Width;
            _shape.Height = e.NewSize.Height;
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
        double playedWidth = Math.Clamp(Progress, 0, 1) * ActualWidth;
        if (!force && Math.Abs(playedWidth - _drawnWidth) < MIN_WIDTH_CHANGE)
        {
            return;
        }

        _drawnWidth = playedWidth;
        ReadOnlySpan<float> levels = _subscribed is null ? ReadOnlySpan<float>.Empty : _subscribed.Levels;
        if (playedWidth < 1 || ActualHeight <= 0 || levels.Length < 2 || IsAtRest(levels))
        {
            _shape.Data = null;
            return;
        }

        string pathData = VuMeterOutline.ToPathData(VuMeterOutline.Build(levels, playedWidth, ActualHeight));
        _shape.Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), pathData);
        _shape.Fill = BuildFill(levels, _subscribed!.PeakGlow);
    }

    /// <summary>A new brush each frame: Skia caches a gradient's shader, so edited stops would not show.</summary>
    private LinearGradientBrush BuildFill(ReadOnlySpan<float> levels, ReadOnlySpan<float> peakGlow)
    {
        LinearGradientBrush fill = new() { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i < levels.Length; i++)
        {
            fill.GradientStops.Add(new GradientStop
            {
                Offset = (double)i / (levels.Length - 1),
                Color = VuMeterViewModel.GetBandColor(_barColor.Color, _peakColor.Color, levels[i], peakGlow[i]),
            });
        }

        return fill;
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
