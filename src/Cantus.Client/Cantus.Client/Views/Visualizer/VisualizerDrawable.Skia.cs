#if HAS_UNO && !__WASM__
using System;
using System.Diagnostics;
using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using SkiaSharp;

namespace Cantus.Client.Views;

/// <summary>
/// Thread-safe <see cref="SKDrawable"/> bridge between the UI thread (<see cref="Present"/>)
/// and Uno's Skia render thread (<see cref="OnDraw"/>), which on X11/Wayland runs on a
/// ThreadPool timer while Win32 runs on the UI thread.
/// </summary>
internal sealed class VisualizerDrawable : SKDrawable
{
    private const float MIN_BOUNDS_SIZE = 1f;

    private readonly object _handoffLock = new();
    private readonly object _renderLock = new();
    private readonly IVisualizerRenderBackend _backend;

    private VisualizerDrawList _pendingDrawList = new();
    private VisualizerDrawList _activeDrawList = new();
    private VisualizerQuality _pendingQuality;
    private VisualizerRenderMode _pendingRenderMode;
    private long _pendingFrameSerial = -1;
    private long _renderedFrameSerial = -1;
    private bool _pendingIsResting;
    private bool _pendingForceSoftwareFallback;
    private bool _pendingResetTrail;
    private bool _pendingUseNearestUpscale;
    private bool _hasPendingFrame;
    private volatile bool _pendingClear;
    private volatile bool _pendingDispose;
    private float _logicalWidth;
    private float _logicalHeight;
    private long _lastPresentedTimestamp;
    private double _pendingSubmitMs;
    private double _pendingIntervalMs;
    private bool _hasPendingTelemetry;
    private bool _disposed;

    public VisualizerDrawable(IVisualizerRenderBackend? backend = null)
    {
        _backend = backend ?? new SkiaGpuVisualizerBackend();
    }

    public bool IsGpuActive => _backend.IsGpuActive;

    public bool TryConsumeCapabilities(out VisualizerGpuCapabilities capabilities)
        => _backend.TryConsumeCapabilities(out capabilities);

    public bool TryConsumeTelemetry(out double submitMs, out double presentedIntervalMs)
    {
        lock (_handoffLock)
        {
            if (!_hasPendingTelemetry)
            {
                submitMs = 0d;
                presentedIntervalMs = 0d;
                return false;
            }

            submitMs = _pendingSubmitMs;
            presentedIntervalMs = _pendingIntervalMs;
            _hasPendingTelemetry = false;
            return true;
        }
    }

    public void SetLogicalSize(float width, float height)
    {
        lock (_handoffLock)
        {
            _logicalWidth = width;
            _logicalHeight = height;
        }
    }

    public void Present(
        VisualizerDrawList drawList,
        VisualizerQuality quality,
        long frameSerial,
        bool isResting,
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback,
        bool resetTrail)
    {
        lock (_handoffLock)
        {
            CopyDrawList(drawList, _pendingDrawList);
            _pendingQuality = quality;
            _pendingFrameSerial = frameSerial;
            _pendingIsResting = isResting;
            _pendingRenderMode = renderMode;
            _pendingForceSoftwareFallback = forceSoftwareFallback;
            _pendingResetTrail |= resetTrail;
            _pendingUseNearestUpscale = quality.UseNearestUpscale;
            _hasPendingFrame = true;
            _pendingClear = false;
        }
    }

    public void RequestClear()
    {
        lock (_handoffLock)
        {
            _pendingClear = true;
            _pendingResetTrail = true;
            _hasPendingFrame = false;
            _renderedFrameSerial = -1;
            _lastPresentedTimestamp = 0;
        }
    }

    public void RequestDispose()
    {
        lock (_handoffLock)
        {
            _pendingDispose = true;
            _hasPendingFrame = false;
            _pendingClear = false;
        }
    }

    protected override SKRect OnGetBounds()
    {
        float width;
        float height;
        lock (_handoffLock)
        {
            width = Math.Max(MIN_BOUNDS_SIZE, _logicalWidth);
            height = Math.Max(MIN_BOUNDS_SIZE, _logicalHeight);
        }

        return new SKRect(0f, 0f, width, height);
    }

    protected override void OnDraw(SKCanvas liveCanvas)
    {
        lock (_renderLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_pendingDispose)
            {
                DisposeBackendLocked();
                return;
            }

            if (_pendingClear)
            {
                _backend.Clear();
                _pendingClear = false;
                return;
            }

            bool hasNewFrame;
            VisualizerQuality quality;
            VisualizerRenderMode renderMode;
            bool isResting;
            bool forceSoftwareFallback;
            bool resetTrail;
            bool useNearest;
            float logicalWidth;
            float logicalHeight;

            lock (_handoffLock)
            {
                if (!_hasPendingFrame)
                {
                    return;
                }

                logicalWidth = _logicalWidth;
                logicalHeight = _logicalHeight;
                useNearest = _pendingUseNearestUpscale;

                if (_renderedFrameSerial == _pendingFrameSerial)
                {
                    hasNewFrame = false;
                    quality = default;
                    renderMode = default;
                    isResting = _pendingIsResting;
                    forceSoftwareFallback = false;
                    resetTrail = false;
                }
                else
                {
                    hasNewFrame = true;
                    (_pendingDrawList, _activeDrawList) = (_activeDrawList, _pendingDrawList);
                    quality = _pendingQuality;
                    renderMode = _pendingRenderMode;
                    isResting = _pendingIsResting;
                    forceSoftwareFallback = _pendingForceSoftwareFallback;
                    resetTrail = _pendingResetTrail;
                    _pendingResetTrail = false;
                    _renderedFrameSerial = _pendingFrameSerial;
                }
            }

            if (!hasNewFrame)
            {
                // Replay of a cached SKPicture (e.g. X11 expose/damage): blit existing frame without advancing feedback.
                if (!isResting)
                {
                    _backend.BlitCurrent(liveCanvas, useNearest, logicalWidth, logicalHeight);
                }

                return;
            }

            long started = Stopwatch.GetTimestamp();
            _backend.Render(
                liveCanvas,
                _activeDrawList,
                quality,
                isResting,
                renderMode,
                forceSoftwareFallback,
                resetTrail,
                logicalWidth,
                logicalHeight);

            long finished = Stopwatch.GetTimestamp();
            if (isResting)
            {
                _lastPresentedTimestamp = 0;
                return;
            }

            if (resetTrail)
            {
                _lastPresentedTimestamp = 0;
            }

            double submitMs = Stopwatch.GetElapsedTime(started, finished).TotalMilliseconds;
            double intervalMs = _lastPresentedTimestamp != 0
                ? Stopwatch.GetElapsedTime(_lastPresentedTimestamp, finished).TotalMilliseconds
                : 0d;
            _lastPresentedTimestamp = finished;

            lock (_handoffLock)
            {
                _pendingSubmitMs = submitMs;
                _pendingIntervalMs = intervalMs;
                _hasPendingTelemetry = true;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        lock (_renderLock)
        {
            DisposeBackendLocked();
        }

        base.Dispose(disposing);
    }

    private void DisposeBackendLocked()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pendingDispose = false;
        _backend.Dispose();
    }

    private static void CopyDrawList(VisualizerDrawList source, VisualizerDrawList destination)
    {
        destination.Clear();
        destination.Feedback = source.Feedback;
        destination.RampLow = source.RampLow;
        destination.RampMid = source.RampMid;
        destination.RampHot = source.RampHot;
        destination.TrailGain = source.TrailGain;
        destination.BloomStrength = source.BloomStrength;

        ReadOnlySpan<float> xs = source.Xs;
        ReadOnlySpan<float> ys = source.Ys;
        for (int i = 0; i < xs.Length; i++)
        {
            destination.AddPoint(xs[i], ys[i]);
        }

        ReadOnlySpan<VisualizerPrimitive> items = source.Items;
        for (int i = 0; i < items.Length; i++)
        {
            destination.Add(in items[i]);
        }
    }
}
#endif
