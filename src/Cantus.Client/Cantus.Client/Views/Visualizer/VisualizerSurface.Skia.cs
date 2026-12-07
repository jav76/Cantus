#if HAS_UNO && !__WASM__
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace Cantus.Client.Views;

/// <summary>
/// Shows the visualizer on the Skia desktop head. When the host uses hardware acceleration,
/// <see cref="RenderOverride"/> records anti-aliased vector trails, SkSL shaders, and GPU
/// blur layers directly via <see cref="DirectGpuSkiaVisualizerRenderer"/> so Uno replays them
/// natively on the GPU at full physical resolution. When running in software mode, it falls
/// back cleanly to <see cref="VisualizerPainter"/>'s small CPU surface chain.
/// </summary>
public sealed partial class VisualizerSurface : SKCanvasElement
{
    // The compositor may hold a recorded frame across ticks, so old CPU images stay alive until replaced.
    private const int KEPT_CPU_IMAGES = 3;
    private const double MAX_CONTINUOUS_FRAME_GAP_MS = 250.0;

    private static readonly ILogger<VisualizerSurface> _logger =
        ClientLoggingManager.CreateLogger<VisualizerSurface>();
    private static readonly SKSamplingOptions LINEAR = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly SKSamplingOptions NEAREST = new(SKFilterMode.Nearest, SKMipmapMode.None);

    private readonly DirectGpuSkiaVisualizerRenderer _directRenderer = new();
    private readonly Queue<SKImage> _cpuImages = new(KEPT_CPU_IMAGES + 1);

    private VisualizerPainter? _cpuPainter;
    private SKImage? _cpuImage;
    private SKSamplingOptions _cpuSampling = LINEAR;

    private VisualizerGpuCapabilities _reportedCapabilities = VisualizerGpuCapabilities.Unknown;
    private VisualizerGpuCapabilities _pendingCapabilities = VisualizerGpuCapabilities.Unknown;
    private bool _hasPendingCapabilities;

    private double _pendingSubmitMs;
    private double _pendingIntervalMs;
    private bool _hasPendingTelemetry;
    private long _lastCpuPresentedTimestamp;

    private bool _isGpuMode;
    private bool _hasContent;
    private bool _disposed;

    /// <summary>False where this element cannot be constructed.</summary>
    public static bool IsSupported => IsSupportedOnCurrentPlatform();

    /// <summary>Whether a picture is on screen that <see cref="Clear"/> would remove.</summary>
    public bool HasContent => _hasContent;

    /// <summary>Probes host capabilities for the current render mode and queues an update if changed.</summary>
    internal void RefreshCapabilities(VisualizerRenderMode renderMode, bool forceSoftwareFallback)
    {
        if (_disposed)
        {
            return;
        }

        VisualizerGpuCapabilities capabilities = DesktopHostGpuDetector.Detect(
            renderMode,
            forceSoftwareFallback,
            _directRenderer.HasGpuError);
        PublishCapabilitiesIfChanged(capabilities);
    }

    /// <summary>Queues or renders the next visualizer frame and schedules a redraw.</summary>
    internal void Present(
        VisualizerDrawList drawList,
        VisualizerQuality quality,
        long frameSerial,
        bool isResting,
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback,
        bool resetTrail)
    {
        if (_disposed)
        {
            return;
        }

        RefreshCapabilities(renderMode, forceSoftwareFallback);
        VisualizerGpuCapabilities capabilities = _reportedCapabilities;

        bool useGpu = capabilities.IsHardwareAccelerated;
        if (_isGpuMode != useGpu)
        {
            if (useGpu)
            {
                DisposeCpuImages();
                _cpuPainter?.Dispose();
                _cpuPainter = null;
                _lastCpuPresentedTimestamp = 0;
            }
            else
            {
                _directRenderer.Clear();
            }

            _isGpuMode = useGpu;
            _logger.LogInformation(
                "Visualizer desktop renderer active: {Backend} ({DeviceName}), GPU={IsGpu}",
                capabilities.Backend,
                capabilities.DeviceName,
                useGpu);
        }

        _hasContent = !isResting;
        if (useGpu)
        {
            _directRenderer.QueueFrame(drawList, quality, frameSerial, isResting, resetTrail);
            Invalidate();
            return;
        }

        PresentSoftware(drawList, quality, isResting, resetTrail);
    }

    /// <summary>Drops the current picture, leaving the element transparent.</summary>
    public void Clear()
    {
        if (!_hasContent || _disposed)
        {
            return;
        }

        _hasContent = false;
        _directRenderer.Clear();
        _cpuPainter?.Clear();
        DisposeCpuImages();
        _lastCpuPresentedTimestamp = 0;
        Invalidate();
    }

    /// <summary>Releases GPU and CPU visualizer resources.</summary>
    internal void Release()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hasContent = false;
        _directRenderer.Dispose();
        _cpuPainter?.Dispose();
        _cpuPainter = null;
        DisposeCpuImages();
    }

    internal bool TryConsumeCapabilities(out VisualizerGpuCapabilities capabilities)
    {
        if (!_hasPendingCapabilities)
        {
            capabilities = VisualizerGpuCapabilities.Unknown;
            return false;
        }

        capabilities = _pendingCapabilities;
        _hasPendingCapabilities = false;
        return true;
    }

    internal bool TryConsumeTelemetry(out double submitMs, out double presentedIntervalMs)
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

    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (_disposed)
        {
            return;
        }

        if (_isGpuMode)
        {
            _directRenderer.Render(canvas, area, out double submitMs, out double presentedIntervalMs);
            if (_directRenderer.HasGpuError)
            {
                VisualizerGpuCapabilities fallbackCaps = DesktopHostGpuDetector.Detect(
                    VisualizerRenderMode.Auto,
                    forceSoftwareFallback: false,
                    gpuLayerFailed: true);
                PublishCapabilitiesIfChanged(fallbackCaps);
            }
            else if (_hasContent && submitMs > 0d)
            {
                _pendingSubmitMs = submitMs;
                _pendingIntervalMs = presentedIntervalMs;
                _hasPendingTelemetry = true;
            }

            return;
        }

        if (_cpuImage is null)
        {
            return;
        }

        canvas.DrawImage(_cpuImage, new SKRect(0f, 0f, (float)area.Width, (float)area.Height), _cpuSampling, null);
    }

    private void PresentSoftware(
        VisualizerDrawList drawList,
        VisualizerQuality quality,
        bool isResting,
        bool resetTrail)
    {
        _cpuPainter ??= new VisualizerPainter();
        if (resetTrail)
        {
            _cpuPainter.Clear();
            _lastCpuPresentedTimestamp = 0;
        }

        long started = Stopwatch.GetTimestamp();
        _cpuPainter.Render(drawList, quality, isResting);
        if (isResting)
        {
            DisposeCpuImages();
            _lastCpuPresentedTimestamp = 0;
            Invalidate();
            return;
        }

        SKImage? snapshot = _cpuPainter.Snapshot();
        long finished = Stopwatch.GetTimestamp();

        if (snapshot is not null)
        {
            _cpuImage = snapshot;
            _cpuSampling = quality.UseNearestUpscale ? NEAREST : LINEAR;
            _cpuImages.Enqueue(snapshot);
            while (_cpuImages.Count > KEPT_CPU_IMAGES)
            {
                _cpuImages.Dequeue().Dispose();
            }
        }

        _pendingSubmitMs = Stopwatch.GetElapsedTime(started, finished).TotalMilliseconds;
        double rawIntervalMs = _lastCpuPresentedTimestamp != 0
            ? Stopwatch.GetElapsedTime(_lastCpuPresentedTimestamp, finished).TotalMilliseconds
            : 0d;
        _pendingIntervalMs = rawIntervalMs > MAX_CONTINUOUS_FRAME_GAP_MS ? 0d : rawIntervalMs;
        _lastCpuPresentedTimestamp = finished;
        _hasPendingTelemetry = true;

        Invalidate();
    }

    private void PublishCapabilitiesIfChanged(VisualizerGpuCapabilities next)
    {
        if (_reportedCapabilities == next)
        {
            return;
        }

        _reportedCapabilities = next;
        _pendingCapabilities = next;
        _hasPendingCapabilities = true;
    }

    private void DisposeCpuImages()
    {
        _cpuImage = null;
        while (_cpuImages.Count > 0)
        {
            _cpuImages.Dequeue().Dispose();
        }
    }
}
#endif
