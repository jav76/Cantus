using System;
using System.ComponentModel;
using System.Linq;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace Cantus.Client.Views;

/// <summary>
/// Holds the Track card on Medium and Large layouts: in its own space while pinned, or behind an
/// edge handle while set to Auto-hide. Pointer position is checked against the card and handle
/// bounds on every move over the page, instead of per-element enter and exit events, so moving
/// between the card's children or across its pin tab never counts as leaving it.
/// </summary>
public sealed partial class TrackCardHost : UserControl
{
    /// <summary>Width of the handle's lane inside the content area; the lyrics start after it.</summary>
    public const double HANDLE_LANE_WIDTH = 12.0;

    private const int SLIDE_IN_MS = 200;
    private const int SLIDE_OUT_MS = 160;

    /// <summary>Extra travel past the window edge, so the card's shadow is gone when it collapses.</summary>
    private const double SLIDE_OVERSHOOT = 24.0;

    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(
            nameof(ViewModel),
            typeof(LyricsViewModel),
            typeof(TrackCardHost),
            new PropertyMetadata(null, OnViewModelChanged));

    public LyricsViewModel? ViewModel
    {
        get => (LyricsViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public static readonly DependencyProperty TrackCardProperty =
        DependencyProperty.Register(
            nameof(TrackCard),
            typeof(TrackCardViewModel),
            typeof(TrackCardHost),
            new PropertyMetadata(null));

    public TrackCardViewModel? TrackCard
    {
        get => (TrackCardViewModel?)GetValue(TrackCardProperty);
        private set => SetValue(TrackCardProperty, value);
    }

    public static readonly DependencyProperty ThemeProperty =
        DependencyProperty.Register(
            nameof(Theme),
            typeof(ThemeManager),
            typeof(TrackCardHost),
            new PropertyMetadata(null));

    public ThemeManager? Theme
    {
        get => (ThemeManager?)GetValue(ThemeProperty);
        private set => SetValue(ThemeProperty, value);
    }

    public static readonly DependencyProperty LayoutProperty =
        DependencyProperty.Register(
            nameof(Layout),
            typeof(ResponsiveLayoutManager),
            typeof(TrackCardHost),
            new PropertyMetadata(null));

    public ResponsiveLayoutManager? Layout
    {
        get => (ResponsiveLayoutManager?)GetValue(LayoutProperty);
        private set => SetValue(LayoutProperty, value);
    }

    private UIElement? _pointerRoot;
    private Storyboard? _slide;
    private int _slideGeneration;
    private bool _isPointerPressedOnCard;
    private bool _isPointerOnHandle;
    private bool _isPointerOnCard;

    public TrackCardHost()
    {
        this.InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        GotFocus += OnFocusChanged;
        LostFocus += OnFocusChanged;
    }

    public Thickness GetHandleMargin(Thickness contentPadding) => new(-contentPadding.Left, 0, 0, 0);

    public double GetHandleWidth(Thickness contentPadding) => contentPadding.Left + HANDLE_LANE_WIDTH;

    /// <summary>Escape: hides a revealed card and, if keyboard focus was in it, parks focus on the handle.</summary>
    public void DismissFromKeyboard()
    {
        if (TrackCard is null)
        {
            return;
        }

        bool hadFocus = IsFocusWithin(CardHost);
        TrackCard.Dismiss();
        if (hadFocus)
        {
            Handle.Focus(FocusState.Programmatic);
        }
    }

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        TrackCardHost host = (TrackCardHost)d;
        if (host.TrackCard is not null)
        {
            host.TrackCard.PropertyChanged -= host.OnTrackCardPropertyChanged;
            host.TrackCard.IsHeldElsewhere = null;
        }

        LyricsViewModel? viewModel = (LyricsViewModel?)e.NewValue;
        host.TrackCard = viewModel?.TrackCard;
        host.Theme = viewModel?.Theme;
        host.Layout = viewModel?.Layout;

        if (host.TrackCard is not null)
        {
            host.TrackCard.PropertyChanged += host.OnTrackCardPropertyChanged;
            host.TrackCard.IsHeldElsewhere = host.IsHeldByOpenPopup;
            host.ApplyCardShown(animate: false);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _pointerRoot = XamlRoot?.Content as UIElement;
        if (_pointerRoot is not null)
        {
            _pointerRoot.AddHandler(PointerMovedEvent, new PointerEventHandler(OnRootPointerMoved), true);
            _pointerRoot.AddHandler(PointerExitedEvent, new PointerEventHandler(OnRootPointerExited), true);
            _pointerRoot.AddHandler(PointerPressedEvent, new PointerEventHandler(OnRootPointerPressed), true);
            _pointerRoot.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnRootPointerReleased), true);
            _pointerRoot.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnRootPointerReleased), true);
        }

        if (Layout is not null)
        {
            Layout.BreakpointChanged += OnBreakpointChanged;
        }

        ApplyCardShown(animate: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_pointerRoot is not null)
        {
            _pointerRoot.RemoveHandler(PointerMovedEvent, new PointerEventHandler(OnRootPointerMoved));
            _pointerRoot.RemoveHandler(PointerExitedEvent, new PointerEventHandler(OnRootPointerExited));
            _pointerRoot.RemoveHandler(PointerPressedEvent, new PointerEventHandler(OnRootPointerPressed));
            _pointerRoot.RemoveHandler(PointerReleasedEvent, new PointerEventHandler(OnRootPointerReleased));
            _pointerRoot.RemoveHandler(PointerCaptureLostEvent, new PointerEventHandler(OnRootPointerReleased));
            _pointerRoot = null;
        }

        if (Layout is not null)
        {
            Layout.BreakpointChanged -= OnBreakpointChanged;
        }
    }

    private void OnBreakpointChanged(Models.LayoutBreakpoint breakpoint) => TrackCard?.Dismiss();

    private void OnTrackCardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrackCardViewModel.IsCardShown))
        {
            ApplyCardShown(animate: true);
        }
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (TrackCard is null || IsTouch(e))
        {
            return;
        }

        Point position = e.GetCurrentPoint(this).Position;
        SetPointerZones(onHandle: IsOver(Handle, position), onCard: IsOver(CardHost, position) || IsOver(PinTab, position));
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (TrackCard is null || IsTouch(e) || _pointerRoot is not FrameworkElement root)
        {
            return;
        }

        Point position = e.GetCurrentPoint(root).Position;
        if (position.X < 0 || position.Y < 0 || position.X >= root.ActualWidth || position.Y >= root.ActualHeight)
        {
            SetPointerZones(onHandle: false, onCard: false);
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (TrackCard is null || IsTouch(e))
        {
            return;
        }

        Point position = e.GetCurrentPoint(this).Position;
        if (IsOver(CardHost, position) || IsOver(PinTab, position))
        {
            _isPointerPressedOnCard = true;
            TrackCard.SetPointerPressed(true);
        }
    }

    private void OnRootPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isPointerPressedOnCard)
        {
            _isPointerPressedOnCard = false;
            TrackCard?.SetPointerPressed(false);
        }
    }

    private void SetPointerZones(bool onHandle, bool onCard)
    {
        if (TrackCard is null)
        {
            return;
        }

        if (onCard != _isPointerOnCard)
        {
            _isPointerOnCard = onCard;
            if (onCard)
            {
                TrackCard.EnterCard();
            }
            else
            {
                TrackCard.LeaveCard();
            }
        }

        if (onHandle != _isPointerOnHandle)
        {
            _isPointerOnHandle = onHandle;
            if (onHandle)
            {
                TrackCard.EnterHandle();
            }
            else
            {
                TrackCard.LeaveHandle();
            }
        }
    }

    private void OnHandleClicked(object sender, RoutedEventArgs e) => TrackCard?.Reveal();

    private void OnPinTabClicked(object sender, RoutedEventArgs e) => TrackCard?.TogglePin();

    private void OnDismissLayerTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        TrackCard?.Dismiss();
    }

    /// <summary>Only keyboard focus holds the card: a clicked button keeps focus after the pointer leaves.</summary>
    private void OnFocusChanged(object sender, RoutedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (TrackCard is null || XamlRoot is null)
            {
                return;
            }

            Control? focused = FocusManager.GetFocusedElement(XamlRoot) as Control;
            bool hasKeyboardFocus = focused?.FocusState == FocusState.Keyboard && IsDescendantOf(focused, this);
            TrackCard.SetKeyboardFocusWithin(hasKeyboardFocus);
            if (hasKeyboardFocus && ReferenceEquals(focused, Handle))
            {
                TrackCard.Reveal();
            }
        });
    }

    /// <summary>A flyout, menu or dialog the card opened (any open popup but a tooltip), or the Display prompt.</summary>
    private bool IsHeldByOpenPopup()
    {
        if (ViewModel?.Session.Displays.IsPromptOpen == true)
        {
            return true;
        }

        return XamlRoot is not null
            && VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(popup => popup.Child is not ToolTip);
    }

    private void ApplyCardShown(bool animate)
    {
        if (TrackCard is null || Layout is null)
        {
            return;
        }

        // Read before Stop: a running or finished slide holds its position only as an animated
        // value, and stopping it drops X back to the local value underneath.
        double currentX = CardSlide.X;
        _slide?.Stop();
        _slide = null;
        int generation = ++_slideGeneration;
        double hiddenOffset = -(Layout.SidePanelWidth + Layout.ContentPadding.Left + SLIDE_OVERSHOOT);

        if (TrackCard.IsCardShown)
        {
            CardHost.Visibility = Visibility.Visible;
            if (!animate || !TrackCard.IsAutoHide)
            {
                CardSlide.X = 0;
                return;
            }

            _slide = Slide(from: currentX < 0 ? currentX : hiddenOffset, to: 0, SLIDE_IN_MS, EasingMode.EaseOut);
            return;
        }

        if (!animate || CardHost.Visibility == Visibility.Collapsed)
        {
            CardSlide.X = hiddenOffset;
            CardHost.Visibility = Visibility.Collapsed;
            return;
        }

        _slide = Slide(from: currentX, to: hiddenOffset, SLIDE_OUT_MS, EasingMode.EaseIn);
        _slide.Completed += (_, _) =>
        {
            if (generation == _slideGeneration && TrackCard?.IsCardShown == false)
            {
                CardHost.Visibility = Visibility.Collapsed;
            }
        };
    }

    private Storyboard Slide(double from, double to, int durationMs, EasingMode easing)
    {
        CardSlide.X = from;
        DoubleAnimation animation = new()
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
            EasingFunction = new CubicEase { EasingMode = easing },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, CardSlide);
        Storyboard.SetTargetProperty(animation, "X");
        Storyboard storyboard = new();
        storyboard.Children.Add(animation);
        storyboard.Begin();
        return storyboard;
    }

    private bool IsOver(FrameworkElement element, Point position)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0)
        {
            return false;
        }

        Rect bounds = element.TransformToVisual(this).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return bounds.Contains(position);
    }

    private bool IsFocusWithin(DependencyObject ancestor) =>
        XamlRoot is not null
        && FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused
        && IsDescendantOf(focused, ancestor);

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTouch(PointerRoutedEventArgs e) => e.Pointer.PointerDeviceType == PointerDeviceType.Touch;
}
