#if HAS_UNO && !__WASM__
using System.Collections.Generic;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace Cantus.Client.Views;

/// <summary>
/// Shows the finished visualizer picture on the Skia desktop head: the compositor
/// stretches the small image over the element, on the GPU or in software.
/// </summary>
public sealed partial class VisualizerSurface : SKCanvasElement
{
    // The compositor may still hold a frame it has recorded but not yet drawn,
    // so an image is only disposed once two newer ones have replaced it.
    private const int KEPT_IMAGES = 3;

    private static readonly SKSamplingOptions LINEAR = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly SKSamplingOptions NEAREST = new(SKFilterMode.Nearest, SKMipmapMode.None);

    private readonly Queue<SKImage> _images = new(KEPT_IMAGES + 1);
    private SKImage? _image;
    private SKSamplingOptions _sampling = LINEAR;

    /// <summary>False where this element cannot be constructed.</summary>
    public static bool IsSupported => IsSupportedOnCurrentPlatform();

    /// <summary>Whether a picture is on screen that <see cref="Clear"/> would remove.</summary>
    public bool HasContent => _image is not null;

    /// <summary>Takes the painter's finished picture and schedules a redraw.</summary>
    internal void Present(VisualizerPainter painter, bool useNearest)
    {
        SKImage? image = painter.Snapshot();
        if (image is null)
        {
            return;
        }

        _image = image;
        _sampling = useNearest ? NEAREST : LINEAR;
        _images.Enqueue(image);
        while (_images.Count > KEPT_IMAGES)
        {
            _images.Dequeue().Dispose();
        }

        Invalidate();
    }

    /// <summary>Drops every picture, leaving the element transparent.</summary>
    public void Clear()
    {
        if (_image is null)
        {
            return;
        }

        _image = null;
        while (_images.Count > 0)
        {
            _images.Dequeue().Dispose();
        }

        Invalidate();
    }

    // The canvas may be a recording one: only ever draw the finished image to it.
    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (_image is null)
        {
            return;
        }

        canvas.DrawImage(_image, new SKRect(0, 0, (float)area.Width, (float)area.Height), _sampling, null);
    }
}
#endif
