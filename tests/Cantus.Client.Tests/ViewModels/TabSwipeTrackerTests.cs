using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class TabSwipeTrackerTests
{
    [Theory]
    [InlineData(-80, TabSwipe.Next)]
    [InlineData(80, TabSwipe.Previous)]
    public void End_QuickHorizontalStroke_IsASwipe(double dx, TabSwipe expected)
    {
        TabSwipeTracker tracker = new();
        tracker.Begin(200, 300, 0);
        tracker.Move(200 + dx / 2, 304);

        tracker.End(200 + dx, 308, 250).Should().Be(expected);
    }

    [Fact]
    public void End_ShortStroke_IsNotASwipe()
    {
        TabSwipeTracker tracker = new();
        tracker.Begin(200, 300, 0);

        tracker.End(200 - (TabSwipeTracker.MIN_DISTANCE - 1), 300, 200).Should().Be(TabSwipe.None);
    }

    [Fact]
    public void End_SlowStroke_IsADragNotASwipe()
    {
        TabSwipeTracker tracker = new();
        tracker.Begin(200, 300, 0);

        tracker.End(100, 300, TabSwipeTracker.MAX_DURATION_MS + 1).Should().Be(TabSwipe.None);
    }

    [Fact]
    public void End_DiagonalStroke_IsNotASwipe()
    {
        TabSwipeTracker tracker = new();
        tracker.Begin(200, 300, 0);

        tracker.End(100, 370, 200).Should().Be(TabSwipe.None);
    }

    [Fact]
    public void End_StrokeThatStartedAsAVerticalScroll_IsNeverASwipe()
    {
        TabSwipeTracker tracker = new();
        tracker.Begin(200, 300, 0);
        tracker.Move(201, 300 + TabSwipeTracker.SLOP + 5);

        // It ends far to the side and level with the start, which alone would read as a swipe.
        tracker.End(60, 300, 300).Should().Be(TabSwipe.None);
    }

    [Fact]
    public void End_SmallVerticalJitterBeforeTheSideways_StillSwipes()
    {
        TabSwipeTracker tracker = new();
        tracker.Begin(200, 300, 0);
        tracker.Move(200, 300 + TabSwipeTracker.SLOP - 1);

        tracker.End(120, 306, 250).Should().Be(TabSwipe.Next);
    }

    [Fact]
    public void End_AfterCancel_IsNotASwipe()
    {
        TabSwipeTracker tracker = new();
        tracker.Begin(200, 300, 0);
        tracker.Cancel();

        tracker.IsTracking.Should().BeFalse();
        tracker.End(60, 300, 200).Should().Be(TabSwipe.None);
    }

    [Fact]
    public void End_WithoutBegin_IsNotASwipe()
    {
        new TabSwipeTracker().End(0, 0, 0).Should().Be(TabSwipe.None);
    }
}
