using System;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Cantus.Client.Views;

/// <summary>
/// Lets a touch swipe across the mobile tab content move to the next or previous tab
/// (<see cref="TabSwipeTracker"/> decides what counts). Strokes that start on a control that
/// drags on its own, such as the seek bar or a slider, are left alone. The handlers see events
/// the content already handled, so scrollers and buttons underneath keep working as before.
/// </summary>
public static class MobileTabSwipe
{
    /// <summary>Set on an element whose own drags must never switch tabs (the seek bar).</summary>
    public static readonly DependencyProperty BlocksSwipeProperty =
        DependencyProperty.RegisterAttached(
            "BlocksSwipe",
            typeof(bool),
            typeof(MobileTabSwipe),
            new PropertyMetadata(false));

    public static bool GetBlocksSwipe(DependencyObject element) => (bool)element.GetValue(BlocksSwipeProperty);

    public static void SetBlocksSwipe(DependencyObject element, bool value) => element.SetValue(BlocksSwipeProperty, value);

    public static void Attach(UIElement area, ResponsiveLayoutManager layout)
    {
        TabSwipeTracker tracker = new();
        uint? pointerId = null;

        area.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((s, e) =>
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
                || pointerId is not null
                || StartsOnDraggable(e.OriginalSource as DependencyObject, area))
            {
                return;
            }

            pointerId = e.Pointer.PointerId;
            Windows.Foundation.Point point = e.GetCurrentPoint(area).Position;
            tracker.Begin(point.X, point.Y, Environment.TickCount64);
        }), handledEventsToo: true);

        area.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((s, e) =>
        {
            if (e.Pointer.PointerId == pointerId)
            {
                Windows.Foundation.Point point = e.GetCurrentPoint(area).Position;
                tracker.Move(point.X, point.Y);
            }
        }), handledEventsToo: true);

        area.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((s, e) =>
        {
            if (e.Pointer.PointerId != pointerId)
            {
                return;
            }

            pointerId = null;
            Windows.Foundation.Point point = e.GetCurrentPoint(area).Position;
            TabSwipe swipe = tracker.End(point.X, point.Y, Environment.TickCount64);
            if (swipe != TabSwipe.None && layout.IsSmall)
            {
                layout.StepMobileView(forward: swipe == TabSwipe.Next);
            }
        }), handledEventsToo: true);

        // Capture loss is not a cancel: a button under the finger releases its capture on the
        // same release that ends the stroke, before that release reaches this area.
        area.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((s, e) =>
        {
            if (e.Pointer.PointerId == pointerId)
            {
                pointerId = null;
                tracker.Cancel();
            }
        }), handledEventsToo: true);
    }

    private static bool StartsOnDraggable(DependencyObject? source, UIElement area)
    {
        for (DependencyObject? node = source; node is not null && !ReferenceEquals(node, area); node = VisualTreeHelper.GetParent(node))
        {
            if (node is Slider or ToggleSwitch or ScrollBar or TextBox || GetBlocksSwipe(node))
            {
                return true;
            }
        }

        return false;
    }
}
