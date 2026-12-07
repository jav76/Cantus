#if HAS_UNO && !__WASM__
using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace Cantus.Client.Views;

/// <summary>
/// Shows the visualizer on the Skia desktop head via an <see cref="SKDrawable"/>
/// backed by a pooled GPU (or software fallback) surface chain.
/// </summary>
public sealed partial class VisualizerSurface : SKCanvasElement
{
    private VisualizerDrawable? _drawable = new();
    private bool _hasContent;

    /// <summary>False where this element cannot be constructed.</summary>
    public static bool IsSupported => IsSupportedOnCurrentPlatform();

    /// <summary>Whether a picture is on screen that <see cref="Clear"/> would remove.</summary>
    public bool HasContent => _hasContent;

    /// <summary>Queues the next visualizer frame for rendering on the host's render thread.</summary>
    internal void Present(
        VisualizerDrawList drawList,
        VisualizerQuality quality,
        long frameSerial,
        bool isResting,
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback,
        bool resetTrail)
    {
        if (_drawable is null)
        {
            return;
        }

        _hasContent = !isResting;
        _drawable.Present(
            drawList,
            quality,
            frameSerial,
            isResting,
            renderMode,
            forceSoftwareFallback,
            resetTrail);
        Invalidate();
    }

    /// <summary>Drops the current picture, leaving the element transparent.</summary>
    public void Clear()
    {
        if (!_hasContent || _drawable is null)
        {
            return;
        }

        _hasContent = false;
        _drawable.RequestClear();
        Invalidate();
    }

    /// <summary>Schedules GPU surface release (or disposes CPU surfaces immediately when detached).</summary>
    internal void Release()
    {
        _hasContent = false;
        if (_drawable is null)
        {
            return;
        }

        _drawable.RequestDispose();
        if (IsLoaded)
        {
            Invalidate();
            return;
        }

        if (!_drawable.IsGpuActive)
        {
            _drawable.Dispose();
        }

        _drawable = null;
    }

    internal bool TryConsumeCapabilities(out VisualizerGpuCapabilities capabilities)
    {
        if (_drawable is null)
        {
            capabilities = VisualizerGpuCapabilities.Unknown;
            return false;
        }

        return _drawable.TryConsumeCapabilities(out capabilities);
    }

    internal bool TryConsumeTelemetry(out double submitMs, out double presentedIntervalMs)
    {
        if (_drawable is null)
        {
            submitMs = 0d;
            presentedIntervalMs = 0d;
            return false;
        }

        return _drawable.TryConsumeTelemetry(out submitMs, out presentedIntervalMs);
    }

    // Recording canvas only: defer all GPU surface work to VisualizerDrawable.OnDraw.
    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (_drawable is null)
        {
            return;
        }

        _drawable.SetLogicalSize((float)area.Width, (float)area.Height);
        canvas.DrawDrawable(_drawable, 0f, 0f);
    }
}
#endif
