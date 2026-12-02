using System;

namespace Cantus.Client.ViewModels;

/// <summary>Which way a finished swipe moves through the mobile tabs.</summary>
public enum TabSwipe
{
    None,
    Next,
    Previous,
}

/// <summary>
/// Decides whether one finger stroke is a deliberate horizontal swipe between the mobile tabs.
/// A stroke that first moves vertically past <see cref="SLOP"/> belongs to the scroller under it
/// and is never a swipe, however far it later travels sideways. Positions are in view pixels,
/// times in milliseconds.
/// </summary>
public sealed class TabSwipeTracker
{
    /// <summary>Movement below this is a tap or jitter and decides nothing yet.</summary>
    public const double SLOP = 12;

    /// <summary>The horizontal travel a swipe needs.</summary>
    public const double MIN_DISTANCE = 56;

    /// <summary>A swipe may drift vertically by at most this share of its horizontal travel.</summary>
    public const double MAX_SLOPE = 0.5;

    /// <summary>A slower stroke is a drag, not a swipe.</summary>
    public const long MAX_DURATION_MS = 800;

    private double _startX;
    private double _startY;
    private long _startMs;
    private bool _isTracking;
    private bool _isVertical;

    public bool IsTracking => _isTracking;

    public void Begin(double x, double y, long timeMs)
    {
        _startX = x;
        _startY = y;
        _startMs = timeMs;
        _isTracking = true;
        _isVertical = false;
    }

    public void Move(double x, double y)
    {
        if (!_isTracking || _isVertical)
        {
            return;
        }

        double dx = Math.Abs(x - _startX);
        double dy = Math.Abs(y - _startY);
        if (dy > SLOP && dy > dx)
        {
            _isVertical = true;
        }
    }

    public TabSwipe End(double x, double y, long timeMs)
    {
        if (!_isTracking)
        {
            return TabSwipe.None;
        }

        Move(x, y);
        _isTracking = false;
        double dx = x - _startX;
        double dy = Math.Abs(y - _startY);
        if (_isVertical
            || timeMs - _startMs > MAX_DURATION_MS
            || Math.Abs(dx) < MIN_DISTANCE
            || dy > Math.Abs(dx) * MAX_SLOPE)
        {
            return TabSwipe.None;
        }

        return dx < 0 ? TabSwipe.Next : TabSwipe.Previous;
    }

    public void Cancel() => _isTracking = false;
}
