using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Keeps the visualizer affordable: watches CPU submit/paint cost and actual presented
/// frame intervals, stepping down quality (MSAA, bloom passes, resolution tier) and then
/// frame rate (or requesting software fallback on GPU) when over budget, and stepping back
/// up after sustained headroom.
/// </summary>
public sealed class VisualizerQualityGovernor
{
    /// <summary>Frames in the running mean of frame cost and presented interval.</summary>
    public const int WINDOW_FRAMES = 30;

    /// <summary>Frames in a row with headroom before the frame rate or the tier steps up.</summary>
    public const int STEP_UP_FRAMES = 300;

    /// <summary>Late ticks in a row before software desktop halves its frame rate.</summary>
    public const int LATE_TICK_COUNT = 60;

    /// <summary>Frames in a row over <see cref="TOO_SLOW_MS"/> at the floor before giving up.</summary>
    public const int TOO_SLOW_FRAMES = 90;

    /// <summary>Frames in a row over budget at the GPU floor before requesting software fallback.</summary>
    public const int GPU_FALLBACK_FRAMES = 60;

    /// <summary>The share of the render interval CPU painting/submission may use.</summary>
    public const double BUDGET_FRACTION = 0.45;

    /// <summary>Below this share of the render interval there is room for a higher step.</summary>
    public const double HEADROOM_FRACTION = 0.20;

    /// <summary>A gap between two clock ticks is never late at or below this.</summary>
    public const double LATE_TICK_MS = 24;

    /// <summary>Minimum median presented interval (ms) considered a GPU stall at 60 fps.</summary>
    public const double GPU_STALL_FLOOR_MS = 28;

    /// <summary>A tick is late when its gap is more than this many times the clock's own idle gap.</summary>
    public const double LATE_TICK_FACTOR = 1.5;

    /// <summary>Idle ticks needed before the clock's own gap is known. No tick is late before that.</summary>
    public const int IDLE_BASELINE_TICKS = 8;

    /// <summary>Presented interval stall factor relative to the target interval (catches async GPU stalls).</summary>
    public const double PRESENTED_STALL_FACTOR = 1.25;

    /// <summary>Presented interval ceiling factor required to count as headroom for step-up.</summary>
    public const double PRESENTED_HEADROOM_FACTOR = 1.15;

    public const double TOO_SLOW_MS = 25;
    public const long VSYNC_INTERVAL_MS = 0;
    public const long BASE_INTERVAL_MS = 16;
    public const long BROWSER_INTERVAL_MS = 33;
    public const long MAX_INTERVAL_MS = 66;
    public const long MIN_VSYNC_BUDGET_INTERVAL_MS = 8;

    /// <summary>How long after any change nothing may step up.</summary>
    public const long STEP_UP_HOLD_MS = 10_000;

    public const int GPU_HIGH_SAMPLE_COUNT = 4;
    public const int GPU_REDUCED_SAMPLE_COUNT = 2;
    public const int GPU_HIGH_BLOOM_PASSES = 2;
    public const int GPU_REDUCED_BLOOM_PASSES = 1;
    public const int GPU_MEDIUM_BLOOM_PASSES = 1;

    private const int GPU_RUNG_HIGH_FULL = 0;
    private const int GPU_RUNG_HIGH_REDUCED = 1;
    private const int GPU_RUNG_MEDIUM = 2;
    private const int GPU_RUNG_LOW_60 = 3;
    private const int GPU_RUNG_LOW_30 = 4;
    private const double MILLISECONDS_PER_SECOND = 1000.0;
    private const double MEDIAN_QUANTILE = 0.50;
    private const double P95_QUANTILE = 0.95;
    private const long NEVER = long.MinValue;

    private readonly double[] _window = new double[WINDOW_FRAMES];
    private readonly double[] _presentedWindow = new double[WINDOW_FRAMES];
    private readonly double[] _sortScratch = new double[WINDOW_FRAMES];

    private int _windowCount;
    private int _windowNext;
    private double _windowSum;

    private int _presentedCount;
    private int _presentedNext;
    private double _presentedSum;

    private int _headroomFrames;
    private int _tooSlowFrames;
    private int _gpuFallbackFrames;
    private int _lateTicks;
    private long _lastTickMs = NEVER;
    private long _lastChangeMs = NEVER;
    private bool _isBrowser;
    private bool _isDisplay;
    private bool _isHardwareAccelerated;
    private int _maxSampleCount = 1;
    private int _gpuRung;
    private int _failedGpuRung = -1;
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

    /// <summary>The least time between two frames that the paint cost allows (0 for uncapped Vsync).</summary>
    public long RenderIntervalMs { get; private set; }

    /// <summary>
    /// A floor under the time between two frames that has nothing to do with cost, such as
    /// a source that delivers levels slowly. <see cref="Configure"/> keeps it.
    /// </summary>
    public long MinIntervalMs { get; set; }

    /// <summary>The time between two frames as they are really drawn, which the paint cost is budgeted against.</summary>
    public long FrameIntervalMs => Math.Max(RenderIntervalMs, MinIntervalMs);

    public bool IsHardwareAccelerated => _isHardwareAccelerated;

    public int SampleCount { get; private set; } = 1;

    public int BloomPasses { get; private set; }

    public VisualizerQualityPreference QualityPreference { get; private set; } = VisualizerQualityPreference.Auto;

    public VisualizerFrameRateCap FrameRateCap { get; private set; } = VisualizerFrameRateCap.Auto;

    /// <summary>True when the GPU backend could not hold even the lowest GPU rung at 30 fps.</summary>
    public bool ShouldFallbackToSoftware { get; private set; }

    /// <summary>Whether the picture should be scaled up without filtering, which is cheaper in software.</summary>
    public bool UseNearestUpscale => !_isHardwareAccelerated && !_isBrowser && (_hasLateTicks || Tier == VisualizerTier.Low);

    /// <summary>True once the floor was still too slow. Only <see cref="Configure"/> clears it.</summary>
    public bool IsTooSlow { get; private set; }

    /// <summary>The mean CPU paint/submit cost of the last <see cref="WINDOW_FRAMES"/> frames, or 0 before any.</summary>
    public double MeanPaintMs => _windowCount == 0 ? 0 : _windowSum / _windowCount;

    /// <summary>The mean presented frame-to-frame interval of the last <see cref="WINDOW_FRAMES"/> frames, or 0 before any.</summary>
    public double MeanPresentedMs => _presentedCount == 0 ? 0 : _presentedSum / _presentedCount;

    /// <summary>The median (50th percentile) presented frame interval, or 0 before any presented frames.</summary>
    public double MedianPresentedMs => ComputePresentedQuantileMs(MEDIAN_QUANTILE);

    /// <summary>The 95th percentile presented frame interval, or 0 before any presented frames.</summary>
    public double P95PresentedMs => ComputePresentedQuantileMs(P95_QUANTILE);

    /// <summary>Effective frame rate derived from <see cref="MeanPresentedMs"/>, or 0 before any presented frames.</summary>
    public double CurrentFps => _presentedCount > 0 && MeanPresentedMs > 0
        ? MILLISECONDS_PER_SECOND / MeanPresentedMs
        : 0;

    /// <summary>Mean CPU submit/paint ms captured right before the most recent quality or fallback transition.</summary>
    public double LastChangeMeanSubmitMs { get; private set; }

    /// <summary>Median presented interval ms captured right before the most recent quality or fallback transition.</summary>
    public double LastChangeMedianPresentedMs { get; private set; }

    /// <summary>
    /// Starts over with the software profile: High on the desktop at 16 ms, Medium in the
    /// browser at 33 ms, and one tier lower on a Display. Clock baseline is preserved.
    /// </summary>
    public void Configure(bool isBrowser, bool isDisplay)
        => Configure(
            isBrowser,
            isDisplay,
            isHardwareAccelerated: false,
            maxSampleCount: 1,
            qualityPreference: VisualizerQualityPreference.Auto,
            frameRateCap: VisualizerFrameRateCap.Auto);

    /// <summary>
    /// Starts over with full GPU/software profile, quality preference, and frame-rate cap.
    /// Clock baseline is preserved across reconfigurations.
    /// </summary>
    public void Configure(
        bool isBrowser,
        bool isDisplay,
        bool isHardwareAccelerated,
        int maxSampleCount,
        VisualizerQualityPreference qualityPreference,
        VisualizerFrameRateCap frameRateCap)
    {
        _isBrowser = isBrowser;
        _isDisplay = isDisplay;
        _isHardwareAccelerated = isHardwareAccelerated;
        _maxSampleCount = Math.Max(1, maxSampleCount);
        QualityPreference = qualityPreference;
        FrameRateCap = frameRateCap;
        LastChangeMeanSubmitMs = 0;
        LastChangeMedianPresentedMs = 0;
        IsTooSlow = false;
        ShouldFallbackToSoftware = false;
        _hasLateTicks = false;
        _hadLateTicksBefore = false;
        _wasPromoted = false;
        _wasPainting = false;
        _failedPromotion = null;
        _failedIntervalMs = 0;
        _failedGpuRung = -1;
        _lateTicks = 0;
        _lastTickMs = NEVER;
        _lastChangeMs = NEVER;

        if (isHardwareAccelerated)
        {
            ConfigureGpuStart(isDisplay, qualityPreference, frameRateCap);
        }
        else
        {
            ConfigureSoftwareStart(isBrowser, isDisplay, qualityPreference, frameRateCap);
        }

        ResetWindow();
    }

    /// <summary>Takes the CPU cost of one painted or submitted frame.</summary>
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

        return EvaluateBudget(nowMs);
    }

    /// <summary>
    /// Takes both CPU submission cost and actual presented frame-to-frame wall interval,
    /// detecting both CPU bottlenecks and asynchronous GPU stalls (such as SwiftShader or llvmpipe).
    /// </summary>
    public bool ReportFramePresented(double submitMs, double presentedIntervalMs, long nowMs)
    {
        if (IsTooSlow)
        {
            return false;
        }

        if (_lastChangeMs == NEVER)
        {
            _lastChangeMs = nowMs;
        }

        if (double.IsFinite(presentedIntervalMs) && presentedIntervalMs > 0)
        {
            AddToPresentedWindow(presentedIntervalMs);
        }

        if (!AddToWindow(submitMs))
        {
            return false;
        }

        return EvaluateBudget(nowMs);
    }

    /// <summary>
    /// Takes one tick of the clock that drives the frames. On software desktop a slow
    /// upscale shows up as late ticks; 60 Hz <c>CompositionTarget.Rendering</c> (~16.7 ms)
    /// stays at or below <see cref="LATE_TICK_MS"/> and does not false-trigger.
    /// </summary>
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

        if (_isHardwareAccelerated || FrameRateCap != VisualizerFrameRateCap.Auto)
        {
            _lateTicks = 0;
            return false;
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

    private void ConfigureGpuStart(
        bool isDisplay,
        VisualizerQualityPreference qualityPreference,
        VisualizerFrameRateCap frameRateCap)
    {
        _gpuRung = qualityPreference switch
        {
            VisualizerQualityPreference.Low => frameRateCap == VisualizerFrameRateCap.Fps30 ? GPU_RUNG_LOW_30 : GPU_RUNG_LOW_60,
            VisualizerQualityPreference.Medium => GPU_RUNG_MEDIUM,
            VisualizerQualityPreference.High => GPU_RUNG_HIGH_FULL,
            _ => isDisplay ? GPU_RUNG_MEDIUM : GPU_RUNG_HIGH_FULL,
        };

        ApplyGpuRung(_gpuRung);
    }

    private void ConfigureSoftwareStart(
        bool isBrowser,
        bool isDisplay,
        VisualizerQualityPreference qualityPreference,
        VisualizerFrameRateCap frameRateCap)
    {
        if (qualityPreference == VisualizerQualityPreference.Auto)
        {
            VisualizerTier start = isBrowser ? VisualizerTier.Medium : VisualizerTier.High;
            Tier = isDisplay ? start - 1 : start;
        }
        else
        {
            Tier = MapPreferenceToTier(qualityPreference);
        }

        SampleCount = 1;
        BloomPasses = Tier == VisualizerTier.High && !isBrowser ? 1 : 0;
        RenderIntervalMs = ResolveConfiguredInterval(frameRateCap, isBrowser, isHardwareAccelerated: false);
    }

    private void ApplyGpuRung(int rung)
    {
        _gpuRung = rung;
        switch (rung)
        {
            case GPU_RUNG_HIGH_FULL:
                Tier = VisualizerTier.High;
                SampleCount = Math.Min(GPU_HIGH_SAMPLE_COUNT, _maxSampleCount);
                BloomPasses = GPU_HIGH_BLOOM_PASSES;
                RenderIntervalMs = ResolveConfiguredInterval(FrameRateCap, _isBrowser, isHardwareAccelerated: true);
                break;
            case GPU_RUNG_HIGH_REDUCED:
                Tier = VisualizerTier.High;
                SampleCount = Math.Min(GPU_REDUCED_SAMPLE_COUNT, _maxSampleCount);
                BloomPasses = GPU_REDUCED_BLOOM_PASSES;
                RenderIntervalMs = ResolveConfiguredInterval(FrameRateCap, _isBrowser, isHardwareAccelerated: true);
                break;
            case GPU_RUNG_MEDIUM:
                Tier = VisualizerTier.Medium;
                SampleCount = 1;
                BloomPasses = GPU_MEDIUM_BLOOM_PASSES;
                RenderIntervalMs = ResolveConfiguredInterval(FrameRateCap, _isBrowser, isHardwareAccelerated: true);
                break;
            case GPU_RUNG_LOW_60:
                Tier = VisualizerTier.Low;
                SampleCount = 1;
                BloomPasses = 0;
                RenderIntervalMs = ResolveConfiguredInterval(FrameRateCap, _isBrowser, isHardwareAccelerated: true);
                break;
            default:
                Tier = VisualizerTier.Low;
                SampleCount = 1;
                BloomPasses = 0;
                RenderIntervalMs = BROWSER_INTERVAL_MS;
                break;
        }
    }

    private static long ResolveConfiguredInterval(
        VisualizerFrameRateCap frameRateCap,
        bool isBrowser,
        bool isHardwareAccelerated) => frameRateCap switch
        {
            VisualizerFrameRateCap.Fps30 => BROWSER_INTERVAL_MS,
            VisualizerFrameRateCap.Fps60 => BASE_INTERVAL_MS,
            VisualizerFrameRateCap.Vsync => VSYNC_INTERVAL_MS,
            _ => !isHardwareAccelerated && isBrowser ? BROWSER_INTERVAL_MS : BASE_INTERVAL_MS,
        };

    private static VisualizerTier MapPreferenceToTier(VisualizerQualityPreference preference) => preference switch
    {
        VisualizerQualityPreference.Low => VisualizerTier.Low,
        VisualizerQualityPreference.Medium => VisualizerTier.Medium,
        _ => VisualizerTier.High,
    };

    private bool EvaluateBudget(long nowMs)
    {
        double meanSubmit = _windowSum / WINDOW_FRAMES;
        double medianPresented = MedianPresentedMs;

        if (_isHardwareAccelerated)
        {
            return EvaluateGpuBudget(meanSubmit, medianPresented, nowMs);
        }

        return EvaluateSoftwareBudget(meanSubmit, medianPresented, nowMs);
    }

    private bool EvaluateSoftwareBudget(double meanSubmit, double medianPresented, long nowMs)
    {
        double budgetInterval = GetEffectiveBudgetIntervalMs();
        bool isQualityFixed = QualityPreference != VisualizerQualityPreference.Auto;
        bool isRateFixed = FrameRateCap is VisualizerFrameRateCap.Fps30 or VisualizerFrameRateCap.Fps60;
        bool isAtFloor = (isQualityFixed || Tier == VisualizerTier.Low)
            && (isRateFixed || RenderIntervalMs >= MAX_INTERVAL_MS);

        if (isAtFloor)
        {
            bool slowFrame = meanSubmit > TOO_SLOW_MS
                || IsPresentedStalled(medianPresented, budgetInterval);
            _tooSlowFrames = slowFrame ? _tooSlowFrames + 1 : 0;
            if (_tooSlowFrames >= TOO_SLOW_FRAMES)
            {
                IsTooSlow = true;
                return true;
            }
        }
        else if (IsOverBudget(meanSubmit, medianPresented, budgetInterval))
        {
            if (StepDownSoftware(nowMs))
            {
                return true;
            }
        }

        return TryStepUpSoftware(meanSubmit, medianPresented, nowMs);
    }

    private bool EvaluateGpuBudget(double meanSubmit, double medianPresented, long nowMs)
    {
        double budgetInterval = GetEffectiveBudgetIntervalMs();
        bool isQualityFixed = QualityPreference != VisualizerQualityPreference.Auto;
        bool isRateFixed = FrameRateCap is VisualizerFrameRateCap.Fps30 or VisualizerFrameRateCap.Fps60;
        bool isAtGpuFloor = _gpuRung >= GPU_RUNG_LOW_30
            || (isQualityFixed && (isRateFixed || RenderIntervalMs >= BROWSER_INTERVAL_MS));

        if (isAtGpuFloor)
        {
            bool slowFrame = IsOverBudget(meanSubmit, medianPresented, budgetInterval) || meanSubmit > TOO_SLOW_MS;
            if (!ShouldFallbackToSoftware)
            {
                _gpuFallbackFrames = slowFrame ? _gpuFallbackFrames + 1 : 0;
                if (_gpuFallbackFrames >= GPU_FALLBACK_FRAMES)
                {
                    LastChangeMeanSubmitMs = MeanPaintMs;
                    LastChangeMedianPresentedMs = MedianPresentedMs;
                    ShouldFallbackToSoftware = true;
                    RenderIntervalMs = Math.Max(RenderIntervalMs, MAX_INTERVAL_MS);
                    _lastChangeMs = nowMs;
                    _lateTicks = 0;
                    _tooSlowFrames = 0;
                    return true;
                }
            }
            else
            {
                _tooSlowFrames = slowFrame || meanSubmit > TOO_SLOW_MS ? _tooSlowFrames + 1 : 0;
                if (_tooSlowFrames >= TOO_SLOW_FRAMES)
                {
                    IsTooSlow = true;
                    return true;
                }
            }

            if (!ShouldFallbackToSoftware)
            {
                return TryStepUpGpu(meanSubmit, medianPresented, nowMs);
            }

            return false;
        }

        if (IsOverBudget(meanSubmit, medianPresented, budgetInterval))
        {
            if (StepDownGpu(nowMs))
            {
                return true;
            }
        }

        return TryStepUpGpu(meanSubmit, medianPresented, nowMs);
    }

    private bool IsOverBudget(double meanSubmit, double medianPresented, double budgetIntervalMs)
        => meanSubmit > BUDGET_FRACTION * budgetIntervalMs
            || IsPresentedStalled(medianPresented, budgetIntervalMs);

    private bool IsPresentedStalled(double medianPresented, double budgetIntervalMs)
    {
        if (_presentedCount < WINDOW_FRAMES || medianPresented <= 0)
        {
            return false;
        }

        double stallFloor = _isHardwareAccelerated ? GPU_STALL_FLOOR_MS : LATE_TICK_MS;
        double stallThreshold = Math.Max(stallFloor, budgetIntervalMs * PRESENTED_STALL_FACTOR);
        return medianPresented > stallThreshold;
    }

    private double GetEffectiveBudgetIntervalMs()
    {
        long interval = FrameIntervalMs;
        if (interval > 0)
        {
            return interval;
        }

        if (_presentedCount > 0 && MeanPresentedMs > 0)
        {
            return Math.Clamp(MeanPresentedMs, MIN_VSYNC_BUDGET_INTERVAL_MS, BASE_INTERVAL_MS);
        }

        return BASE_INTERVAL_MS;
    }

    private bool StepDownSoftware(long nowMs)
    {
        bool isQualityFixed = QualityPreference != VisualizerQualityPreference.Auto;
        bool isRateFixed = FrameRateCap is VisualizerFrameRateCap.Fps30 or VisualizerFrameRateCap.Fps60;

        if (!isQualityFixed && Tier > VisualizerTier.Low)
        {
            // A tier that was stepped up to and could not be held is not tried again:
            // every change of tier restarts the trail, which shows.
            if (_wasPromoted)
            {
                _failedPromotion = Tier;
            }

            Tier--;
            BloomPasses = Tier == VisualizerTier.High && !_isBrowser ? 1 : 0;
        }
        else if (!isRateFixed)
        {
            if (_wasPromoted)
            {
                _failedIntervalMs = RenderIntervalMs;
            }

            RenderIntervalMs = FrameIntervalMs < BROWSER_INTERVAL_MS ? BROWSER_INTERVAL_MS : MAX_INTERVAL_MS;
        }
        else
        {
            return false;
        }

        _wasPromoted = false;
        MarkChanged(nowMs);
        return true;
    }

    private bool StepDownGpu(long nowMs)
    {
        if (QualityPreference != VisualizerQualityPreference.Auto)
        {
            if (FrameRateCap is VisualizerFrameRateCap.Auto or VisualizerFrameRateCap.Vsync
                && RenderIntervalMs < BROWSER_INTERVAL_MS)
            {
                RenderIntervalMs = BROWSER_INTERVAL_MS;
                _wasPromoted = false;
                MarkChanged(nowMs);
                return true;
            }

            return false;
        }

        int nextRung = _gpuRung + 1;
        if (nextRung == GPU_RUNG_LOW_60 && FrameRateCap == VisualizerFrameRateCap.Fps30)
        {
            nextRung = GPU_RUNG_LOW_30;
        }

        if (nextRung > GPU_RUNG_LOW_30 || nextRung == _gpuRung)
        {
            return false;
        }

        if (_wasPromoted)
        {
            _failedGpuRung = _gpuRung;
        }

        ApplyGpuRung(nextRung);
        _wasPromoted = false;
        MarkChanged(nowMs);
        return true;
    }

    private bool TryStepUpSoftware(double meanSubmit, double medianPresented, long nowMs)
    {
        bool isQualityFixed = QualityPreference != VisualizerQualityPreference.Auto;
        bool isRateFixed = FrameRateCap is VisualizerFrameRateCap.Fps30 or VisualizerFrameRateCap.Fps60;

        long baseIntervalMs = ResolveConfiguredInterval(FrameRateCap, _isBrowser, isHardwareAccelerated: false);
        long shorterMs = RenderIntervalMs > BROWSER_INTERVAL_MS ? BROWSER_INTERVAL_MS : baseIntervalMs;
        bool canRestoreInterval = !isRateFixed && RenderIntervalMs > baseIntervalMs && shorterMs != _failedIntervalMs;
        long targetMs = canRestoreInterval
            ? Math.Max(shorterMs, Math.Max(MinIntervalMs, BASE_INTERVAL_MS))
            : Math.Max(FrameIntervalMs, BASE_INTERVAL_MS);

        bool hasHeadroom = meanSubmit < HEADROOM_FRACTION * targetMs
            && (_presentedCount < WINDOW_FRAMES || medianPresented <= Math.Max(LATE_TICK_MS, targetMs * PRESENTED_HEADROOM_FACTOR));
        _headroomFrames = hasHeadroom ? _headroomFrames + 1 : 0;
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
        else if (!isQualityFixed && RenderIntervalMs <= baseIntervalMs && Tier < VisualizerTier.High && Tier + 1 != _failedPromotion)
        {
            Tier++;
            BloomPasses = Tier == VisualizerTier.High && !_isBrowser ? 1 : 0;
        }
        else
        {
            return false;
        }

        _wasPromoted = true;
        MarkChanged(nowMs);
        return true;
    }

    private bool TryStepUpGpu(double meanSubmit, double medianPresented, long nowMs)
    {
        if (QualityPreference != VisualizerQualityPreference.Auto || _gpuRung <= GPU_RUNG_HIGH_FULL)
        {
            return false;
        }

        int targetRung = _gpuRung - 1;
        if (targetRung == GPU_RUNG_LOW_60 && FrameRateCap == VisualizerFrameRateCap.Fps30)
        {
            targetRung = GPU_RUNG_MEDIUM;
        }

        if (targetRung == _failedGpuRung)
        {
            return false;
        }

        long baseInterval = ResolveConfiguredInterval(FrameRateCap, _isBrowser, isHardwareAccelerated: true);
        long nextInterval = targetRung <= GPU_RUNG_LOW_60 ? baseInterval : BROWSER_INTERVAL_MS;
        double targetBudgetMs = nextInterval > 0
            ? Math.Max(nextInterval, MinIntervalMs)
            : (_presentedCount > 0 && MeanPresentedMs > 0
                ? Math.Clamp(MeanPresentedMs, MIN_VSYNC_BUDGET_INTERVAL_MS, BASE_INTERVAL_MS)
                : BASE_INTERVAL_MS);

        bool hasHeadroom = meanSubmit < HEADROOM_FRACTION * targetBudgetMs
            && (_presentedCount < WINDOW_FRAMES || medianPresented <= Math.Max(GPU_STALL_FLOOR_MS, targetBudgetMs * PRESENTED_HEADROOM_FACTOR));
        _headroomFrames = hasHeadroom ? _headroomFrames + 1 : 0;
        if (_headroomFrames < STEP_UP_FRAMES || nowMs - _lastChangeMs < STEP_UP_HOLD_MS)
        {
            return false;
        }

        ApplyGpuRung(targetRung);
        _wasPromoted = true;
        MarkChanged(nowMs);
        return true;
    }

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

    private void AddToPresentedWindow(double intervalMs)
    {
        if (_presentedCount == WINDOW_FRAMES)
        {
            _presentedSum -= _presentedWindow[_presentedNext];
        }
        else
        {
            _presentedCount++;
        }

        _presentedWindow[_presentedNext] = intervalMs;
        _presentedSum += intervalMs;
        _presentedNext = (_presentedNext + 1) % WINDOW_FRAMES;
    }

    private double ComputePresentedQuantileMs(double quantile)
    {
        if (_presentedCount == 0)
        {
            return 0;
        }

        Array.Copy(_presentedWindow, _sortScratch, _presentedCount);
        Array.Sort(_sortScratch, 0, _presentedCount);
        int index = Math.Clamp((int)Math.Ceiling(quantile * _presentedCount) - 1, 0, _presentedCount - 1);
        return _sortScratch[index];
    }

    private void MarkChanged(long nowMs)
    {
        LastChangeMeanSubmitMs = MeanPaintMs;
        LastChangeMedianPresentedMs = MedianPresentedMs;
        _lastChangeMs = nowMs;
        _lateTicks = 0;
        ResetWindow();
    }

    private void ResetWindow()
    {
        Array.Clear(_window);
        Array.Clear(_presentedWindow);
        _windowCount = 0;
        _windowNext = 0;
        _windowSum = 0;
        _presentedCount = 0;
        _presentedNext = 0;
        _presentedSum = 0;
        _headroomFrames = 0;
        _tooSlowFrames = 0;
        _gpuFallbackFrames = 0;
    }
}
