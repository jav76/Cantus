using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Keeps the visualizer affordable: it watches what a frame costs to paint and steps the
/// quality tier down, then the frame rate, until painting fits the budget, and gives up
/// (<see cref="IsTooSlow"/>) when even the floor does not. After a long stretch with
/// headroom it steps back up: first the frame rate, then the tier. Time is always passed
/// in. Nothing here is saved.
/// </summary>
public sealed class VisualizerQualityGovernor
{
    /// <summary>Frames in the running mean of the paint cost.</summary>
    public const int WINDOW_FRAMES = 30;

    /// <summary>Frames in a row with headroom before the frame rate or the tier steps up.</summary>
    public const int STEP_UP_FRAMES = 300;

    /// <summary>Late ticks in a row before the desktop halves its frame rate.</summary>
    public const int LATE_TICK_COUNT = 60;

    /// <summary>Frames in a row over <see cref="TOO_SLOW_MS"/> at the floor before giving up.</summary>
    public const int TOO_SLOW_FRAMES = 90;

    /// <summary>The share of the render interval painting may use.</summary>
    public const double BUDGET_FRACTION = 0.45;

    /// <summary>Below this share of the render interval there is room for a higher tier.</summary>
    public const double HEADROOM_FRACTION = 0.20;

    /// <summary>A gap between two clock ticks is never late at or below this.</summary>
    public const double LATE_TICK_MS = 24;

    /// <summary>A tick is late when its gap is more than this many times the clock's own idle gap.</summary>
    public const double LATE_TICK_FACTOR = 1.5;

    /// <summary>Idle ticks needed before the clock's own gap is known. No tick is late before that.</summary>
    public const int IDLE_BASELINE_TICKS = 8;

    public const double TOO_SLOW_MS = 25;
    public const long BASE_INTERVAL_MS = 16;
    public const long BROWSER_INTERVAL_MS = 33;
    public const long MAX_INTERVAL_MS = 66;

    /// <summary>How long after any change nothing may step up.</summary>
    public const long STEP_UP_HOLD_MS = 10_000;

    private const long NEVER = long.MinValue;

    private readonly double[] _window = new double[WINDOW_FRAMES];
    private int _windowCount;
    private int _windowNext;
    private double _windowSum;
    private int _headroomFrames;
    private int _tooSlowFrames;
    private int _lateTicks;
    private long _lastTickMs = NEVER;
    private long _lastChangeMs = NEVER;
    private bool _isBrowser;
    private bool _hasLateTicks;
    private bool _hadLateTicksBefore;
    private bool _wasPromoted;
    private bool _wasPainting;
    private VisualizerTier? _failedPromotion;
    private long _failedIntervalMs;
    private double _idleGapMs;
    private int _idleGaps;

    public VisualizerQualityGovernor()
    {
        Configure(isBrowser: false, isDisplay: false);
    }

    public VisualizerTier Tier { get; private set; }

    /// <summary>The least time between two frames that the paint cost allows.</summary>
    public long RenderIntervalMs { get; private set; }

    /// <summary>
    /// A floor under the time between two frames that has nothing to do with cost, such as
    /// a source that delivers levels slowly. <see cref="Configure"/> keeps it.
    /// </summary>
    public long MinIntervalMs { get; set; }

    /// <summary>The time between two frames as they are really drawn, which the paint cost is budgeted against.</summary>
    public long FrameIntervalMs => Math.Max(RenderIntervalMs, MinIntervalMs);

    /// <summary>Whether the picture should be scaled up without filtering, which is cheaper in software.</summary>
    public bool UseNearestUpscale => !_isBrowser && (_hasLateTicks || Tier == VisualizerTier.Low);

    /// <summary>True once the floor was still too slow. Only <see cref="Configure"/> clears it.</summary>
    public bool IsTooSlow { get; private set; }

    /// <summary>The mean paint cost of the last <see cref="WINDOW_FRAMES"/> frames, or 0 before any.</summary>
    public double MeanPaintMs => _windowCount == 0 ? 0 : _windowSum / _windowCount;

    /// <summary>
    /// Starts over: High on the desktop at 16 ms, Medium in the browser at 33 ms, and one
    /// tier lower on a Display. What is known about the clock is kept: it does not depend on quality.
    /// </summary>
    public void Configure(bool isBrowser, bool isDisplay)
    {
        _isBrowser = isBrowser;
        VisualizerTier start = isBrowser ? VisualizerTier.Medium : VisualizerTier.High;
        Tier = isDisplay ? start - 1 : start;
        RenderIntervalMs = isBrowser ? BROWSER_INTERVAL_MS : BASE_INTERVAL_MS;
        IsTooSlow = false;
        _hasLateTicks = false;
        _hadLateTicksBefore = false;
        _wasPromoted = false;
        _wasPainting = false;
        _failedPromotion = null;
        _failedIntervalMs = 0;
        _lateTicks = 0;
        _lastTickMs = NEVER;
        _lastChangeMs = NEVER;
        ResetWindow();
    }

    /// <summary>Takes the cost of one painted frame.</summary>
    /// <param name="milliseconds">How long the paint took.</param>
    /// <param name="nowMs">The time of the frame.</param>
    /// <returns>True when the tier, the interval or <see cref="IsTooSlow"/> changed.</returns>
    public bool ReportPaint(double milliseconds, long nowMs)
    {
        if (IsTooSlow)
        {
            return false;
        }

        if (_lastChangeMs == NEVER)
        {
            _lastChangeMs = nowMs;
        }

        if (!AddToWindow(milliseconds))
        {
            return false;
        }

        double mean = _windowSum / WINDOW_FRAMES;
        bool isAtFloor = Tier == VisualizerTier.Low && RenderIntervalMs >= MAX_INTERVAL_MS;
        if (isAtFloor)
        {
            _tooSlowFrames = mean > TOO_SLOW_MS ? _tooSlowFrames + 1 : 0;
            if (_tooSlowFrames >= TOO_SLOW_FRAMES)
            {
                IsTooSlow = true;
                return true;
            }
        }
        else if (mean > BUDGET_FRACTION * FrameIntervalMs)
        {
            StepDown(nowMs);
            return true;
        }

        return TryStepUp(mean, nowMs);
    }

    /// <summary>Adds one paint cost to the running window.</summary>
    /// <returns>True once the window is full.</returns>
    private bool AddToWindow(double milliseconds)
    {
        if (_windowCount == WINDOW_FRAMES)
        {
            _windowSum -= _window[_windowNext];
        }
        else
        {
            _windowCount++;
        }

        _window[_windowNext] = milliseconds;
        _windowSum += milliseconds;
        _windowNext = (_windowNext + 1) % WINDOW_FRAMES;
        return _windowCount == WINDOW_FRAMES;
    }

    private bool TryStepUp(double mean, long nowMs)
    {
        // The frame rate comes back before the tier does, and its headroom is measured
        // against the shorter interval it would return to. A rate that cannot come back
        // keeps the tier where it is: more pixels at fewer frames is the wrong trade.
        long baseIntervalMs = _isBrowser ? BROWSER_INTERVAL_MS : BASE_INTERVAL_MS;
        long shorterMs = RenderIntervalMs > BROWSER_INTERVAL_MS ? BROWSER_INTERVAL_MS : baseIntervalMs;
        bool canRestoreInterval = RenderIntervalMs > baseIntervalMs && shorterMs != _failedIntervalMs;
        long targetMs = canRestoreInterval ? Math.Max(shorterMs, MinIntervalMs) : FrameIntervalMs;
        _headroomFrames = mean < HEADROOM_FRACTION * targetMs ? _headroomFrames + 1 : 0;
        if (_headroomFrames < STEP_UP_FRAMES || nowMs - _lastChangeMs < STEP_UP_HOLD_MS)
        {
            return false;
        }

        if (canRestoreInterval)
        {
            RenderIntervalMs = shorterMs;
            if (shorterMs == baseIntervalMs && _hasLateTicks)
            {
                _hasLateTicks = false;
                _hadLateTicksBefore = true;
            }
        }
        else if (RenderIntervalMs <= baseIntervalMs && Tier < VisualizerTier.High && Tier + 1 != _failedPromotion)
        {
            Tier++;
        }
        else
        {
            return false;
        }

        _wasPromoted = true;
        MarkChanged(nowMs);
        return true;
    }

    /// <summary>
    /// Takes one tick of the clock that drives the frames. A paint stopwatch cannot see a
    /// slow software upscale, but the clock running late can: 60 late ticks in a row at
    /// the 16 ms rate halve the frame rate and turn filtering off. Late is measured
    /// against the gap the clock really has while nothing is painted, since a 16 ms timer
    /// does not tick every 16 ms everywhere. The first time is undone after a stretch with
    /// headroom; a second time stays.
    /// </summary>
    /// <param name="nowMs">The time of the tick.</param>
    /// <param name="isPainting">Whether frames are being painted; idle ticks never count.</param>
    /// <returns>True when the interval changed.</returns>
    public bool ReportTick(long nowMs, bool isPainting)
    {
        long previous = _lastTickMs;
        bool wasPainting = _wasPainting;
        _lastTickMs = nowMs;
        _wasPainting = isPainting;
        long gap = previous == NEVER ? -1 : nowMs - previous;

        // The gap after a painted tick still holds that paint, and a longer one than the
        // slowest frame rate is a stall, not the clock.
        if (!isPainting && !wasPainting && gap >= 0 && gap <= MAX_INTERVAL_MS)
        {
            _idleGapMs = _idleGaps == 0 ? gap : _idleGapMs + ((gap - _idleGapMs) / IDLE_BASELINE_TICKS);
            _idleGaps = Math.Min(_idleGaps + 1, IDLE_BASELINE_TICKS);
        }

        bool isLate = isPainting
            && !IsTooSlow
            && RenderIntervalMs == BASE_INTERVAL_MS
            && _idleGaps >= IDLE_BASELINE_TICKS
            && gap > Math.Max(LATE_TICK_MS, LATE_TICK_FACTOR * _idleGapMs);
        _lateTicks = isLate ? _lateTicks + 1 : 0;
        if (_lateTicks < LATE_TICK_COUNT)
        {
            return false;
        }

        if (_hadLateTicksBefore)
        {
            _failedIntervalMs = BASE_INTERVAL_MS;
        }

        RenderIntervalMs = BROWSER_INTERVAL_MS;
        _hasLateTicks = true;
        MarkChanged(nowMs);
        return true;
    }

    private void StepDown(long nowMs)
    {
        if (Tier > VisualizerTier.Low)
        {
            // A tier that was stepped up to and could not be held is not tried again:
            // every change of tier restarts the trail, which shows.
            if (_wasPromoted)
            {
                _failedPromotion = Tier;
            }

            Tier--;
        }
        else
        {
            // The same holds for a frame rate that was restored and could not be held.
            if (_wasPromoted)
            {
                _failedIntervalMs = RenderIntervalMs;
            }

            RenderIntervalMs = FrameIntervalMs < BROWSER_INTERVAL_MS ? BROWSER_INTERVAL_MS : MAX_INTERVAL_MS;
        }

        _wasPromoted = false;
        MarkChanged(nowMs);
    }

    private void MarkChanged(long nowMs)
    {
        _lastChangeMs = nowMs;
        _lateTicks = 0;
        ResetWindow();
    }

    private void ResetWindow()
    {
        Array.Clear(_window);
        _windowCount = 0;
        _windowNext = 0;
        _windowSum = 0;
        _headroomFrames = 0;
        _tooSlowFrames = 0;
    }
}
