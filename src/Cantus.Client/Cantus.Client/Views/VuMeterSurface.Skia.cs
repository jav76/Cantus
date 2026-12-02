#if HAS_UNO && !__WASM__
using System;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;
using Windows.UI;

namespace Cantus.Client.Views;

/// <summary>
/// Paints the VU meter outline straight onto the Skia desktop canvas. A XAML gradient brush
/// would need its stops rebuilt every frame, which allocates heavily and retains memory in Uno;
/// here the path, paint and stop arrays are reused and only a native shader is made per paint.
/// </summary>
internal sealed partial class VuMeterSurface : SKCanvasElement
{
    private readonly SKPath _path = new();
    private readonly SKPaint _paint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private SKColor[] _colors = [];
    private float[] _positions = [];
    private float _width;
    private bool _hasShape;

    /// <summary>False where this element cannot be constructed.</summary>
    public static bool IsSupported => IsSupportedOnCurrentPlatform();

    /// <summary>
    /// Draws <paramref name="outline"/> (a start point followed by Bezier points in threes, as
    /// <see cref="ViewModels.VuMeterOutline.Build"/> makes it), filled left to right across
    /// <paramref name="width"/> with one evenly spaced colour per band.
    /// </summary>
    public void Draw(ReadOnlySpan<Point> outline, ReadOnlySpan<Color> bandColors, double width)
    {
        _path.Rewind();
        _path.MoveTo((float)outline[0].X, (float)outline[0].Y);
        for (int i = 1; i + 2 < outline.Length; i += 3)
        {
            _path.CubicTo(
                (float)outline[i].X,
                (float)outline[i].Y,
                (float)outline[i + 1].X,
                (float)outline[i + 1].Y,
                (float)outline[i + 2].X,
                (float)outline[i + 2].Y);
        }

        _path.Close();
        SetStops(bandColors);
        _width = (float)width;
        _hasShape = true;
        Invalidate();
    }

    public void Clear()
    {
        if (!_hasShape)
        {
            return;
        }

        _hasShape = false;
        Invalidate();
    }

    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (!_hasShape || _colors.Length < 2)
        {
            return;
        }

        using SKShader shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(_width, 0),
            _colors,
            _positions,
            SKShaderTileMode.Clamp);
        _paint.Shader = shader;
        canvas.DrawPath(_path, _paint);
        _paint.Shader = null;
    }

    private void SetStops(ReadOnlySpan<Color> bandColors)
    {
        int count = bandColors.Length;
        if (_colors.Length != count)
        {
            _colors = new SKColor[count];
            _positions = new float[count];
            for (int i = 0; i < count; i++)
            {
                _positions[i] = count > 1 ? (float)i / (count - 1) : 0;
            }
        }

        for (int i = 0; i < count; i++)
        {
            Color color = bandColors[i];
            _colors[i] = new SKColor(color.R, color.G, color.B, color.A);
        }
    }
}
#endif
