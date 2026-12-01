#if __WASM__
using System;
using System.Runtime.InteropServices.JavaScript;
using Microsoft.UI.Xaml;
using Uno.Extensions;
using Uno.UI.Runtime.WebAssembly;

namespace Cantus.Client.Views;

/// <summary>
/// Shows the finished visualizer picture in the browser: a canvas element whose
/// backing store stays at the picture's own small size, stretched by CSS to the
/// element. The pixels are copied out of the WebAssembly heap on every frame
/// (WasmScripts/index.html, CantusVisualizer).
/// </summary>
[HtmlElement("canvas")]
public sealed partial class VisualizerSurface : FrameworkElement
{
    private const int BYTES_PER_PIXEL = 4;

    private byte[] _pixels = [];
    private bool _hasContent;

    public static bool IsSupported => true;

    /// <summary>Whether a picture is on screen that <see cref="Clear"/> would remove.</summary>
    public bool HasContent => _hasContent;

    /// <summary>Copies the painter's finished picture to the canvas.</summary>
    /// <param name="useNearest">Unused here: the browser's compositor does the upscale.</param>
    internal unsafe void Present(VisualizerPainter painter, bool useNearest)
    {
        int width = painter.Width;
        int height = painter.Height;
        int length = width * height * BYTES_PER_PIXEL;
        if (length == 0)
        {
            return;
        }

        if (_pixels.Length != length)
        {
            // Pinned for its whole life, so Skia can write into it without a fixed block per frame.
            _pixels = GC.AllocateArray<byte>(length, pinned: true);
        }

        fixed (byte* pointer = _pixels)
        {
            if (!painter.ReadPixels((nint)pointer, width * BYTES_PER_PIXEL))
            {
                return;
            }
        }

        Blit(this.GetHtmlId(), _pixels, width, height);
        _hasContent = true;
    }

    /// <summary>Makes the canvas transparent.</summary>
    public void Clear()
    {
        if (!_hasContent)
        {
            return;
        }

        _hasContent = false;
        ClearCanvas(this.GetHtmlId());
    }

    [JSImport("globalThis.CantusVisualizer.blit")]
    private static partial void Blit(
        string htmlId,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels,
        int width,
        int height);

    [JSImport("globalThis.CantusVisualizer.clear")]
    private static partial void ClearCanvas(string htmlId);
}
#endif
