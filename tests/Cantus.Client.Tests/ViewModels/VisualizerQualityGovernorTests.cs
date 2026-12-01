using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class VisualizerQualityGovernorTests
{
    private const long START_MS = 5_000;
    private const double CHEAP_MS = 1.0;
    private const double OVER_BUDGET_MS = 10.0;
    private const double HOPELESS_MS = 40.0;
    private const long ON_TIME_GAP_MS = 16;
    private const long LATE_GAP_MS = 30;

    [Theory]
    [InlineData(false, false, VisualizerTier.High, VisualizerQualityGovernor.BASE_INTERVAL_MS)]
    [InlineData(true, false, VisualizerTier.Medium, VisualizerQualityGovernor.BROWSER_INTERVAL_MS)]
    public void Configure_NotADisplay_StartsAtTheHeadDefault(
        bool isBrowser,
        bool isDisplay,
        VisualizerTier expectedTier,
        long expectedInterval)
    {
        // Arrange
        VisualizerQualityGovernor governor = new();

        // Act
        governor.Configure(isBrowser, isDisplay);

        // Assert
        governor.Tier.Should().Be(expectedTier);
        governor.RenderIntervalMs.Should().Be(expectedInterval);
        governor.IsTooSlow.Should().BeFalse();
        governor.UseNearestUpscale.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, VisualizerTier.Medium)]
    [InlineData(true, VisualizerTier.Low)]
    public void Configure_Display_StartsOneTierLower(bool isBrowser, VisualizerTier expected)
    {
        // Arrange
        VisualizerQualityGovernor governor = new();

        // Act
        governor.Configure(isBrowser, isDisplay: true);

        // Assert
        governor.Tier.Should().Be(expected);
    }

    [Fact]
    public void ReportPaint_WithinBudget_ChangesNothing()
    {
        // Arrange: 5 ms of a 16 ms interval is under the budget but leaves no headroom.
        VisualizerQualityGovernor governor = new();
        bool hasChanged = false;

        // Act
        for (int frame = 0; frame < 2_000; frame++)
        {
            hasChanged |= governor.ReportPaint(5.0, START_MS + (frame * 16));
        }

        // Assert
        hasChanged.Should().BeFalse();
        governor.Tier.Should().Be(VisualizerTier.High);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
        governor.MeanPaintMs.Should().BeApproximately(5.0, 1e-9);
    }

    [Fact]
    public void ReportPaint_SustainedOverBudget_StepsDownOneTier()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        int changedAt = 0;

        // Act: one window of frames well over 45% of 16 ms.
        for (int frame = 1; frame <= VisualizerQualityGovernor.WINDOW_FRAMES && changedAt == 0; frame++)
        {
            if (governor.ReportPaint(OVER_BUDGET_MS, START_MS + (frame * 16)))
            {
                changedAt = frame;
            }
        }

        // Assert
        changedAt.Should().Be(VisualizerQualityGovernor.WINDOW_FRAMES, "one slow frame is not a trend");
        governor.Tier.Should().Be(VisualizerTier.Medium);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
    }

    [Fact]
    public void ReportPaint_AtLowAndOverBudget_DoublesIntervalUpTo66Ms()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: false, isDisplay: false);
        long nowMs = START_MS;

        // Act / Assert: 20 ms is over the budget at 16 and 33 ms, and within it at 66 ms.
        Feed(governor, 20.0, 2 * VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);

        Feed(governor, 20.0, VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);

        Feed(governor, 20.0, VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.MAX_INTERVAL_MS);

        Feed(governor, 20.0, 500, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.MAX_INTERVAL_MS);
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.IsTooSlow.Should().BeFalse("20 ms still fits the slowest rate");
    }

    [Fact]
    public void ReportPaint_HopelessAtTheFloor_SetsTooSlow()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: true, isDisplay: true);
        long nowMs = START_MS;

        // Act: down to the floor, then a window plus 90 frames that are still too slow.
        Feed(governor, HOPELESS_MS, VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.MAX_INTERVAL_MS);
        governor.IsTooSlow.Should().BeFalse();
        Feed(
            governor,
            HOPELESS_MS,
            VisualizerQualityGovernor.WINDOW_FRAMES + VisualizerQualityGovernor.TOO_SLOW_FRAMES - 2,
            ref nowMs);
        governor.IsTooSlow.Should().BeFalse();
        bool hasChanged = governor.ReportPaint(HOPELESS_MS, nowMs);

        // Assert
        hasChanged.Should().BeTrue();
        governor.IsTooSlow.Should().BeTrue();
        governor.ReportPaint(CHEAP_MS, nowMs + 66).Should().BeFalse("only Configure gives the device another try");
        governor.IsTooSlow.Should().BeTrue();
    }

    [Fact]
    public void Configure_AfterTooSlow_StartsOver()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: true, isDisplay: true);
        long nowMs = START_MS;
        Feed(governor, HOPELESS_MS, 400, ref nowMs);
        governor.IsTooSlow.Should().BeTrue();

        // Act
        governor.Configure(isBrowser: true, isDisplay: false);

        // Assert
        governor.IsTooSlow.Should().BeFalse();
        governor.Tier.Should().Be(VisualizerTier.Medium);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);
    }

    [Fact]
    public void ReportPaint_SustainedHeadroom_StepsUpNotAboveHigh()
    {
        // Arrange: a Display on the desktop starts at Medium.
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: false, isDisplay: true);
        long nowMs = START_MS;

        // Act / Assert: 300 cheap frames are not enough before 10 s have passed.
        int enoughFrames = VisualizerQualityGovernor.WINDOW_FRAMES + VisualizerQualityGovernor.STEP_UP_FRAMES;
        Feed(governor, CHEAP_MS, enoughFrames, ref nowMs);
        (nowMs - START_MS).Should().BeLessThan(VisualizerQualityGovernor.STEP_UP_HOLD_MS);
        governor.Tier.Should().Be(VisualizerTier.Medium);

        Feed(governor, CHEAP_MS, 400, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.High);

        Feed(governor, CHEAP_MS, 3_000, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.High);
    }

    [Fact]
    public void ReportPaint_HeadroomBrokenByASlowStretch_CountsAgainFromZero()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: false, isDisplay: true);
        long nowMs = START_MS + VisualizerQualityGovernor.STEP_UP_HOLD_MS;
        governor.ReportPaint(CHEAP_MS, START_MS);

        // Act: almost enough cheap frames, a stretch without headroom (still in budget), then almost enough again.
        // The mean keeps showing headroom for part of the slow stretch, hence the margin of a window and more.
        int almostEnough = VisualizerQualityGovernor.STEP_UP_FRAMES - VisualizerQualityGovernor.WINDOW_FRAMES - 10;
        Feed(governor, CHEAP_MS, VisualizerQualityGovernor.WINDOW_FRAMES + almostEnough, ref nowMs);
        Feed(governor, 5.0, VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        Feed(governor, CHEAP_MS, almostEnough, ref nowMs);

        // Assert
        governor.Tier.Should().Be(VisualizerTier.Medium);
    }

    [Fact]
    public void ReportPaint_PromotedTierThatCannotBeHeld_IsNotTriedAgain()
    {
        // Arrange: cheap at Medium, too dear at High.
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: false, isDisplay: true);
        long nowMs = START_MS;
        int promotions = 0;

        // Act
        for (int frame = 0; frame < 5_000; frame++)
        {
            VisualizerTier before = governor.Tier;
            governor.ReportPaint(before == VisualizerTier.High ? OVER_BUDGET_MS : CHEAP_MS, nowMs);
            nowMs += 16;
            if (governor.Tier > before)
            {
                promotions++;
            }
        }

        // Assert: every change of tier restarts the trail, so it must not flip back and forth.
        promotions.Should().Be(1);
        governor.Tier.Should().Be(VisualizerTier.Medium);
    }

    [Fact]
    public void ReportTick_LateTicksWhilePainting_HalvesRateAndUsesNearest()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        WarmUpClock(governor, ON_TIME_GAP_MS, ref nowMs);
        governor.ReportTick(nowMs, isPainting: true);
        bool hasChanged = false;

        // Act
        for (int tick = 0; tick < VisualizerQualityGovernor.LATE_TICK_COUNT - 1; tick++)
        {
            nowMs += LATE_GAP_MS;
            hasChanged |= governor.ReportTick(nowMs, isPainting: true);
        }

        hasChanged.Should().BeFalse();
        nowMs += LATE_GAP_MS;
        hasChanged = governor.ReportTick(nowMs, isPainting: true);

        // Assert
        hasChanged.Should().BeTrue();
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);
        governor.UseNearestUpscale.Should().BeTrue();
        governor.Tier.Should().Be(VisualizerTier.High, "a slow upscale is not helped by a smaller picture");
    }

    [Fact]
    public void ReportTick_LateTicksWhileIdle_ChangeNothing()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        bool hasChanged = false;

        // Act
        for (int tick = 0; tick < 10 * VisualizerQualityGovernor.LATE_TICK_COUNT; tick++)
        {
            nowMs += LATE_GAP_MS;
            hasChanged |= governor.ReportTick(nowMs, isPainting: false);
        }

        // Assert
        hasChanged.Should().BeFalse();
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
        governor.UseNearestUpscale.Should().BeFalse();
    }

    [Fact]
    public void ReportTick_OneTickOnTime_BreaksTheRun()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        WarmUpClock(governor, ON_TIME_GAP_MS, ref nowMs);
        bool hasChanged = false;

        // Act: never 60 late ticks in a row.
        for (int tick = 0; tick < 10 * VisualizerQualityGovernor.LATE_TICK_COUNT; tick++)
        {
            bool isOnTime = tick % (VisualizerQualityGovernor.LATE_TICK_COUNT - 1) == 0;
            nowMs += isOnTime ? ON_TIME_GAP_MS : LATE_GAP_MS;
            hasChanged |= governor.ReportTick(nowMs, isPainting: true);
        }

        // Assert
        hasChanged.Should().BeFalse();
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
    }

    [Fact]
    public void ReportTick_InTheBrowser_NeverChangesTheRate()
    {
        // Arrange: the browser already runs at 33 ms, where a 30 ms gap is on time.
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: true, isDisplay: false);
        long nowMs = START_MS;
        WarmUpClock(governor, ON_TIME_GAP_MS, ref nowMs);
        bool hasChanged = false;

        // Act
        for (int tick = 0; tick < 10 * VisualizerQualityGovernor.LATE_TICK_COUNT; tick++)
        {
            nowMs += LATE_GAP_MS;
            hasChanged |= governor.ReportTick(nowMs, isPainting: true);
        }

        // Assert
        hasChanged.Should().BeFalse();
        governor.UseNearestUpscale.Should().BeFalse();
    }

    [Fact]
    public void UseNearestUpscale_DesktopAtLow_IsOn()
    {
        // Arrange
        VisualizerQualityGovernor desktop = new();
        VisualizerQualityGovernor browser = new();
        browser.Configure(isBrowser: true, isDisplay: true);
        long nowMs = START_MS;

        // Act
        Feed(desktop, OVER_BUDGET_MS, 2 * VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);

        // Assert
        desktop.Tier.Should().Be(VisualizerTier.Low);
        desktop.UseNearestUpscale.Should().BeTrue();
        browser.Tier.Should().Be(VisualizerTier.Low);
        browser.UseNearestUpscale.Should().BeFalse("the browser scales the canvas itself");
    }

    [Fact]
    public void ReportPaint_MinIntervalAboveTheRenderInterval_BudgetsAgainstTheDrawnInterval()
    {
        // Arrange: a desktop Display drawing relayed levels every 33 ms, though the governor allows 16 ms.
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: false, isDisplay: true);
        governor.MinIntervalMs = 33;
        long nowMs = START_MS;
        bool hasChanged = false;

        // Act: 10 ms is over 45% of 16 ms, and within 45% of 33 ms.
        for (int frame = 0; frame < 2_000; frame++)
        {
            hasChanged |= governor.ReportPaint(OVER_BUDGET_MS, nowMs);
            nowMs += governor.FrameIntervalMs;
        }

        // Assert
        hasChanged.Should().BeFalse();
        governor.Tier.Should().Be(VisualizerTier.Medium);
        governor.FrameIntervalMs.Should().Be(33);
    }

    [Fact]
    public void ReportPaint_AtLowWithAMinInterval_SkipsTheStepThatWouldChangeNothing()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        governor.Configure(isBrowser: false, isDisplay: true);
        governor.MinIntervalMs = 33;
        long nowMs = START_MS;

        // Act: 20 ms is over the budget at 33 ms. One window for the tier, one for the rate.
        Feed(governor, 20.0, 2 * VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);

        // Assert
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.MAX_INTERVAL_MS);
    }

    [Fact]
    public void ReportPaint_HeadroomAt66Ms_RestoresIntervalBeforeTier()
    {
        // Arrange: a slow stretch takes the desktop down to Low at 66 ms.
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        Feed(governor, 20.0, 4 * VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.MAX_INTERVAL_MS);
        int oneStep = VisualizerQualityGovernor.WINDOW_FRAMES + VisualizerQualityGovernor.STEP_UP_FRAMES;

        // Act / Assert: the load ends. The rate comes back one step at a time, then the tier.
        Feed(governor, CHEAP_MS, oneStep, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);
        governor.Tier.Should().Be(VisualizerTier.Low);

        Feed(governor, CHEAP_MS, oneStep, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
        governor.Tier.Should().Be(VisualizerTier.Low, "15 or 30 frames a second at High is the wrong way round");

        Feed(governor, CHEAP_MS, 2_000, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
        governor.Tier.Should().Be(VisualizerTier.High);
    }

    [Fact]
    public void ReportPaint_HeadroomOnlyAtTheSlowRate_KeepsTheSlowRate()
    {
        // Arrange: 10 ms is under 20% of 66 ms, and not under 20% of the 33 ms it would return to.
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        Feed(governor, 20.0, 4 * VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);

        // Act
        Feed(governor, OVER_BUDGET_MS, 2_000, ref nowMs);

        // Assert
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.MAX_INTERVAL_MS);
        governor.Tier.Should().Be(VisualizerTier.Low);
    }

    [Fact]
    public void ReportPaint_RestoredRateThatCannotBeHeld_IsNotTriedAgain()
    {
        // Arrange: cheap at 66 ms, too dear as soon as the rate is back at 33 ms.
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        Feed(governor, 20.0, 4 * VisualizerQualityGovernor.WINDOW_FRAMES, ref nowMs);
        int restores = 0;

        // Act
        for (int frame = 0; frame < 5_000; frame++)
        {
            long before = governor.RenderIntervalMs;
            governor.ReportPaint(before == VisualizerQualityGovernor.MAX_INTERVAL_MS ? CHEAP_MS : 20.0, nowMs);
            nowMs += governor.RenderIntervalMs;
            if (governor.RenderIntervalMs < before)
            {
                restores++;
            }
        }

        // Assert
        restores.Should().Be(1);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.MAX_INTERVAL_MS);
        governor.Tier.Should().Be(VisualizerTier.Low);
        governor.IsTooSlow.Should().BeFalse();
    }

    [Fact]
    public void ReportTick_LateOnceThenHeadroom_RestoresRateAndFiltering_ASecondTimeStays()
    {
        // Arrange: a stall while painting halves the rate.
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        WarmUpClock(governor, ON_TIME_GAP_MS, ref nowMs);
        TickLate(governor, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);
        governor.UseNearestUpscale.Should().BeTrue();

        // Act / Assert: the stall is over, so both come back.
        Feed(governor, CHEAP_MS, 400, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
        governor.UseNearestUpscale.Should().BeFalse();

        // It was no stall: the clock runs late again at once. That is not tried a third time.
        TickLate(governor, ref nowMs);
        Feed(governor, CHEAP_MS, 2_000, ref nowMs);
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BROWSER_INTERVAL_MS);
        governor.UseNearestUpscale.Should().BeTrue();
        governor.Tier.Should().Be(VisualizerTier.High);
    }

    [Fact]
    public void ReportTick_ClockThatReallyTicksEvery31Ms_IsNotLate()
    {
        // Arrange: a 16 ms timer on a system whose timers fire every other 15.6 ms step.
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        WarmUpClock(governor, 31, ref nowMs);
        bool hasChanged = false;

        // Act
        for (int tick = 0; tick < 10 * VisualizerQualityGovernor.LATE_TICK_COUNT; tick++)
        {
            nowMs += tick % 5 == 0 ? 32 : 31;
            hasChanged |= governor.ReportTick(nowMs, isPainting: true);
        }

        // Assert
        hasChanged.Should().BeFalse();
        governor.RenderIntervalMs.Should().Be(VisualizerQualityGovernor.BASE_INTERVAL_MS);
        governor.UseNearestUpscale.Should().BeFalse();
    }

    [Fact]
    public void ReportTick_ClockThatTicksEvery31Ms_StillSeesTicksThatAreLateForIt()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        WarmUpClock(governor, 31, ref nowMs);
        bool hasChanged = false;

        // Act
        for (int tick = 0; tick < VisualizerQualityGovernor.LATE_TICK_COUNT + 1; tick++)
        {
            nowMs += 62;
            hasChanged |= governor.ReportTick(nowMs, isPainting: true);
        }

        // Assert
        hasChanged.Should().BeTrue();
        governor.UseNearestUpscale.Should().BeTrue();
    }

    [Fact]
    public void ReportTick_BeforeTheClockIsKnown_NothingIsLate()
    {
        // Arrange: painting from the very first tick, so no idle gap was ever seen.
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        bool hasChanged = false;

        // Act
        for (int tick = 0; tick < 10 * VisualizerQualityGovernor.LATE_TICK_COUNT; tick++)
        {
            nowMs += LATE_GAP_MS;
            hasChanged |= governor.ReportTick(nowMs, isPainting: true);
        }

        // Assert
        hasChanged.Should().BeFalse();
        governor.UseNearestUpscale.Should().BeFalse();
    }

    [Fact]
    public void Configure_KeepsWhatIsKnownAboutTheClock()
    {
        // Arrange
        VisualizerQualityGovernor governor = new();
        long nowMs = START_MS;
        WarmUpClock(governor, 31, ref nowMs);

        // Act
        governor.Configure(isBrowser: false, isDisplay: true);
        bool hasChanged = false;
        for (int tick = 0; tick < 10 * VisualizerQualityGovernor.LATE_TICK_COUNT; tick++)
        {
            nowMs += 31;
            hasChanged |= governor.ReportTick(nowMs, isPainting: true);
        }

        // Assert
        hasChanged.Should().BeFalse();
    }

    private static void WarmUpClock(VisualizerQualityGovernor governor, long gapMs, ref long nowMs)
    {
        for (int tick = 0; tick <= VisualizerQualityGovernor.IDLE_BASELINE_TICKS; tick++)
        {
            governor.ReportTick(nowMs, isPainting: false);
            nowMs += gapMs;
        }
    }

    private static void TickLate(VisualizerQualityGovernor governor, ref long nowMs)
    {
        governor.ReportTick(nowMs, isPainting: true);
        for (int tick = 0; tick < VisualizerQualityGovernor.LATE_TICK_COUNT; tick++)
        {
            nowMs += LATE_GAP_MS;
            governor.ReportTick(nowMs, isPainting: true);
        }
    }

    private static void Feed(VisualizerQualityGovernor governor, double milliseconds, int frames, ref long nowMs)
    {
        for (int frame = 0; frame < frames; frame++)
        {
            governor.ReportPaint(milliseconds, nowMs);
            nowMs += governor.RenderIntervalMs;
        }
    }
}
