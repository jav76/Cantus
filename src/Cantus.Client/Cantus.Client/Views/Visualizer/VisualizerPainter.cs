#if HAS_UNO
using System;
using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using SkiaSharp;

namespace Cantus.Client.Views;

/// <summary>
/// Executes a <see cref="VisualizerDrawList"/> with SkiaSharp into small CPU surfaces.
/// The previous frame is drawn back transformed and faded (the feedback trail), the
/// new shapes are added on top, and the finished picture gets a soft edge so it melts
/// into the stage. Everything is premultiplied RGBA and transparent where nothing was drawn.
/// </summary>
internal sealed class VisualizerPainter : IDisposable
{
    private const float EDGE_MARGIN_FRACTION = 0.10f;
    private const float EDGE_BLUR_DIVISOR = 3f;
    private const float BLOOM_SCALE = 0.5f;
    private const float BLOOM_SIGMA = 5f;
    private const float RADIANS_TO_DEGREES = 180f / MathF.PI;
    private const float FULL_TURN_DEGREES = 360f;
    private const float TANGENT_DIVISOR = 6f;
    private const int COLOR_MATRIX_SIZE = 20;
    private const int MATRIX_RED_SCALE = 0;
    private const int MATRIX_GREEN_SCALE = 6;
    private const int MATRIX_BLUE_SCALE = 12;
    private const int MATRIX_ALPHA_SCALE = 18;
    private const int MATRIX_ALPHA_BIAS = 19;

    private static readonly float[] SWEEP_POSITIONS = [0f, 0.25f, 0.5f, 0.75f, 1f];

    private readonly SKPaint _feedbackPaint = new();
    private readonly SKPaint _shapePaint = new() { IsAntialias = true, BlendMode = SKBlendMode.Plus };
    private readonly SKPaint _copyPaint = new() { BlendMode = SKBlendMode.Src };
    private readonly SKPaint _maskPaint = new() { BlendMode = SKBlendMode.DstIn };
    private readonly SKPaint _bloomBlurPaint = new();
    private readonly SKPaint _bloomAddPaint = new() { BlendMode = SKBlendMode.Plus };
    private readonly SKPath _path = new();
    private readonly float[] _fadeMatrix = new float[COLOR_MATRIX_SIZE];
    private readonly SKColor[] _pairColors = new SKColor[2];
    private readonly SKColor[] _sweepColors = new SKColor[5];
    private readonly SKSamplingOptions _linear = new(SKFilterMode.Linear, SKMipmapMode.None);

    private SKSurface? _a;
    private SKSurface? _b;
    private SKSurface? _present;
    private SKSurface? _half;
    private SKImage? _mask;
    private bool _isASource;

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Paints one frame. A resting frame only clears.</summary>
    public void Render(VisualizerDrawList list, VisualizerQuality quality, bool isResting)
    {
        EnsureSurfaces(quality.Width, quality.Height);
        if (isResting)
        {
            Clear();
            return;
        }

        SKSurface source = _isASource ? _a! : _b!;
        SKSurface target = _isASource ? _b! : _a!;
        _isASource = !_isASource;
        float unit = Math.Min(Width, Height) / 2f;
        float centreX = Width / 2f;
        float centreY = Height / 2f;

        DrawFeedback(source, target.Canvas, list.Feedback, unit, centreX, centreY);
        DrawPrimitives(target.Canvas, list, unit, centreX, centreY, isTrail: true);

        SKCanvas present = _present!.Canvas;
        using (SKImage trail = target.Snapshot())
        {
            present.DrawImage(trail, 0, 0, _copyPaint);
            if (quality.HasBloom && list.BloomStrength > 0)
            {
                DrawBloom(trail, present, list.BloomStrength);
            }
        }

        DrawPrimitives(present, list, unit, centreX, centreY, isTrail: false);
        present.DrawImage(_mask!, 0, 0, _maskPaint);
    }

    /// <summary>Makes every surface transparent, dropping the trail.</summary>
    public void Clear()
    {
        _a?.Canvas.Clear(SKColors.Transparent);
        _b?.Canvas.Clear(SKColors.Transparent);
        _present?.Canvas.Clear(SKColors.Transparent);
    }

    /// <summary>The finished picture. The caller owns the image.</summary>
    public SKImage? Snapshot() => _present?.Snapshot();

    /// <summary>Copies the finished picture out as unpremultiplied RGBA8888, the layout a browser canvas takes.</summary>
    public bool ReadPixels(nint destination, int rowBytes)
    {
        if (_present is null)
        {
            return false;
        }

        SKImageInfo info = new(Width, Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        return _present.ReadPixels(info, destination, rowBytes, 0, 0);
    }

    public void Dispose()
    {
        DisposeSurfaces();
        _feedbackPaint.Dispose();
        _shapePaint.Dispose();
        _copyPaint.Dispose();
        _maskPaint.Dispose();
        _bloomBlurPaint.Dispose();
        _bloomAddPaint.Dispose();
        _path.Dispose();
    }

    private void EnsureSurfaces(int width, int height)
    {
        if (_a is not null && Width == width && Height == height)
        {
            return;
        }

        DisposeSurfaces();
        Width = width;
        Height = height;
        SKImageInfo info = new(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        SKImageInfo halfInfo = new(
            Math.Max(1, width / 2),
            Math.Max(1, height / 2),
            SKColorType.Rgba8888,
            SKAlphaType.Premul);
        _a = SKSurface.Create(info);
        _b = SKSurface.Create(info);
        _present = SKSurface.Create(info);
        _half = SKSurface.Create(halfInfo);
        Clear();
        _mask = BuildEdgeMask(info);
    }

    private void DisposeSurfaces()
    {
        _a?.Dispose();
        _b?.Dispose();
        _present?.Dispose();
        _half?.Dispose();
        _mask?.Dispose();
        _a = null;
        _b = null;
        _present = null;
        _half = null;
        _mask = null;
    }

    /// <summary>White where the picture stays, fading to transparent towards every edge.</summary>
    private static SKImage BuildEdgeMask(SKImageInfo info)
    {
        using SKSurface surface = SKSurface.Create(info);
        surface.Canvas.Clear(SKColors.Transparent);
        float margin = EDGE_MARGIN_FRACTION * Math.Min(info.Width, info.Height);
        using SKMaskFilter blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, margin / EDGE_BLUR_DIVISOR);
        using SKPaint paint = new() { Color = SKColors.White, IsAntialias = true, MaskFilter = blur };
        SKRect inner = new(margin, margin, info.Width - margin, info.Height - margin);
        surface.Canvas.DrawRoundRect(inner, margin, margin, paint);
        return surface.Snapshot();
    }

    private void DrawFeedback(
        SKSurface source,
        SKCanvas canvas,
        FeedbackTransform feedback,
        float unit,
        float centreX,
        float centreY)
    {
        canvas.Clear(SKColors.Transparent);

        // Disposed before the source is written again, so Skia never has to copy its pixels.
        using SKImage previous = source.Snapshot();
        float pivotX = centreX + feedback.PivotX * unit;
        float pivotY = centreY + feedback.PivotY * unit;
        canvas.Save();
        canvas.Translate(feedback.TranslateX * unit, feedback.TranslateY * unit);
        canvas.Translate(pivotX, pivotY);
        canvas.RotateRadians(feedback.Rotation);
        canvas.Scale(feedback.ScaleX, feedback.ScaleY);
        canvas.Translate(-pivotX, -pivotY);

        // A plain multiply never reaches zero; the negative bias makes old trails go fully transparent.
        Array.Clear(_fadeMatrix);
        _fadeMatrix[MATRIX_RED_SCALE] = 1;
        _fadeMatrix[MATRIX_GREEN_SCALE] = 1;
        _fadeMatrix[MATRIX_BLUE_SCALE] = 1;
        _fadeMatrix[MATRIX_ALPHA_SCALE] = feedback.Retain;
        _fadeMatrix[MATRIX_ALPHA_BIAS] = -feedback.FloorFade;
        using (SKColorFilter fade = SKColorFilter.CreateColorMatrix(_fadeMatrix))
        {
            _feedbackPaint.ColorFilter = fade;
            canvas.DrawImage(previous, 0, 0, _linear, _feedbackPaint);
            _feedbackPaint.ColorFilter = null;
        }

        canvas.Restore();
    }

    /// <summary>A blurred half-size copy of the trail, added over the presented frame only.</summary>
    private void DrawBloom(SKImage trail, SKCanvas present, float strength)
    {
        SKCanvas half = _half!.Canvas;
        half.Clear(SKColors.Transparent);
        half.Save();
        half.Scale(BLOOM_SCALE);
        using (SKImageFilter blur = SKImageFilter.CreateBlur(BLOOM_SIGMA, BLOOM_SIGMA))
        {
            _bloomBlurPaint.ImageFilter = blur;
            half.DrawImage(trail, 0, 0, _linear, _bloomBlurPaint);
            _bloomBlurPaint.ImageFilter = null;
        }

        half.Restore();
        using SKImage halfImage = _half.Snapshot();
        _bloomAddPaint.Color = SKColors.White.WithAlpha(ToByte(Math.Clamp(strength, 0, 1) * byte.MaxValue));
        present.DrawImage(halfImage, new SKRect(0, 0, Width, Height), _linear, _bloomAddPaint);
    }

    /// <param name="isTrail">
    /// True for the feedback buffer (every layer but Front, glow scaled by the trail gain),
    /// false for the presented frame (every layer but Trail, at full alpha).
    /// </param>
    private void DrawPrimitives(
        SKCanvas canvas,
        VisualizerDrawList list,
        float unit,
        float centreX,
        float centreY,
        bool isTrail)
    {
        canvas.Save();
        canvas.Translate(centreX, centreY);
        canvas.Scale(unit);
        ReadOnlySpan<VisualizerPrimitive> items = list.Items;
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly VisualizerPrimitive primitive = ref items[i];
            VisualizerLayer skipped = isTrail ? VisualizerLayer.Front : VisualizerLayer.Trail;
            if (primitive.Layer == skipped)
            {
                continue;
            }

            float gain = isTrail && primitive.Layer == VisualizerLayer.Glow ? list.TrailGain : 1f;
            DrawPrimitive(canvas, list, in primitive, gain);
        }

        canvas.Restore();
    }

    private void DrawPrimitive(SKCanvas canvas, VisualizerDrawList list, in VisualizerPrimitive primitive, float gain)
    {
        SKColor color = ToColor(primitive.ColorA, gain);
        if (color.Alpha == 0 && primitive.Fill != VisualizerFill.VerticalPair)
        {
            return;
        }

        _shapePaint.Shader = null;
        _shapePaint.Color = color;
        _shapePaint.Style = SKPaintStyle.Fill;
        _shapePaint.StrokeCap = SKStrokeCap.Butt;
        _shapePaint.StrokeWidth = primitive.Size;
        SKShader? shader = null;
        switch (primitive.Shape)
        {
            case VisualizerShape.Rect:
                if (primitive.Fill == VisualizerFill.VerticalPair)
                {
                    _pairColors[0] = color;
                    _pairColors[1] = ToColor(primitive.ColorB, gain);
                    shader = SKShader.CreateLinearGradient(
                        new SKPoint(0, primitive.Y0),
                        new SKPoint(0, primitive.Y1),
                        _pairColors,
                        SKShaderTileMode.Clamp);
                }

                UseShader(shader, byte.MaxValue);
                canvas.DrawRect(new SKRect(primitive.X0, primitive.Y0, primitive.X1, primitive.Y1), _shapePaint);
                break;

            case VisualizerShape.Circle:
                if (primitive.Fill == VisualizerFill.RadialFade)
                {
                    _pairColors[0] = color;
                    _pairColors[1] = color.WithAlpha(0);
                    shader = SKShader.CreateRadialGradient(
                        new SKPoint(primitive.X0, primitive.Y0),
                        primitive.X1,
                        _pairColors,
                        SKShaderTileMode.Clamp);
                }

                UseShader(shader, byte.MaxValue);
                canvas.DrawCircle(primitive.X0, primitive.Y0, primitive.X1, _shapePaint);
                break;

            case VisualizerShape.Ring:
                _shapePaint.Style = SKPaintStyle.Stroke;
                canvas.DrawCircle(primitive.X0, primitive.Y0, primitive.X1, _shapePaint);
                break;

            case VisualizerShape.Arc:
                _shapePaint.Style = SKPaintStyle.Stroke;
                BuildArcs(in primitive);
                canvas.DrawPath(_path, _shapePaint);
                break;

            case VisualizerShape.Path:
                if (primitive.PointCount < 2)
                {
                    break;
                }

                _shapePaint.Style = SKPaintStyle.Stroke;
                _shapePaint.StrokeJoin = SKStrokeJoin.Round;
                BuildSmoothPath(list, primitive.PointStart, primitive.PointCount, primitive.IsClosed);
                if (primitive.Fill == VisualizerFill.SweepRamp)
                {
                    SKColor mid = ToColor(list.RampMid, 1);
                    _sweepColors[0] = mid;
                    _sweepColors[1] = ToColor(list.RampLow, 1);
                    _sweepColors[2] = mid;
                    _sweepColors[3] = ToColor(list.RampHot, 1);
                    _sweepColors[4] = mid;
                    shader = SKShader.CreateSweepGradient(new SKPoint(0, 0), _sweepColors, SWEEP_POSITIONS);
                }

                UseShader(shader, color.Alpha);
                canvas.DrawPath(_path, _shapePaint);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(primitive), primitive.Shape, "Unknown visualizer shape.");
        }

        _shapePaint.Shader = null;
        shader?.Dispose();
    }

    /// <summary>With a shader the paint colour only carries the alpha the shader is drawn at.</summary>
    private void UseShader(SKShader? shader, byte alpha)
    {
        if (shader is null)
        {
            return;
        }

        _shapePaint.Shader = shader;
        _shapePaint.Color = SKColors.White.WithAlpha(alpha);
    }

    private void BuildArcs(in VisualizerPrimitive primitive)
    {
        _path.Rewind();
        SKRect oval = new(
            primitive.X0 - primitive.X1,
            primitive.Y0 - primitive.X1,
            primitive.X0 + primitive.X1,
            primitive.Y0 + primitive.X1);
        float startDegrees = primitive.Start * RADIANS_TO_DEGREES;
        float sweepDegrees = primitive.Sweep * RADIANS_TO_DEGREES;
        int copies = Math.Max(1, primitive.Repeat);
        for (int copy = 0; copy < copies; copy++)
        {
            _path.AddArc(oval, startDegrees + copy * FULL_TURN_DEGREES / copies, sweepDegrees);
        }
    }

    /// <summary>A Catmull-Rom curve through the points, as cubic segments.</summary>
    private void BuildSmoothPath(VisualizerDrawList list, int start, int count, bool isClosed)
    {
        ReadOnlySpan<float> xs = list.Xs.Slice(start, count);
        ReadOnlySpan<float> ys = list.Ys.Slice(start, count);
        _path.Rewind();
        _path.MoveTo(xs[0], ys[0]);
        int segments = isClosed ? count : count - 1;
        for (int i = 0; i < segments; i++)
        {
            int before = isClosed ? (i - 1 + count) % count : Math.Max(i - 1, 0);
            int next = (i + 1) % count;
            int after = isClosed ? (i + 2) % count : Math.Min(i + 2, count - 1);
            _path.CubicTo(
                xs[i] + (xs[next] - xs[before]) / TANGENT_DIVISOR,
                ys[i] + (ys[next] - ys[before]) / TANGENT_DIVISOR,
                xs[next] - (xs[after] - xs[i]) / TANGENT_DIVISOR,
                ys[next] - (ys[after] - ys[i]) / TANGENT_DIVISOR,
                xs[next],
                ys[next]);
        }

        if (isClosed)
        {
            _path.Close();
        }
    }

    private static SKColor ToColor(uint argb, float gain)
    {
        float alpha = ((argb >> 24) & byte.MaxValue) * gain;
        return new SKColor(
            (byte)((argb >> 16) & byte.MaxValue),
            (byte)((argb >> 8) & byte.MaxValue),
            (byte)(argb & byte.MaxValue),
            ToByte(alpha));
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0, byte.MaxValue);
}
#endif
