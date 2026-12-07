#if HAS_UNO && !__WASM__
using System;
using System.Collections.Generic;
using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using SkiaSharp;

namespace Cantus.Client.Views;

/// <summary>
/// Zero-allocation Skia primitive renderer shared between <see cref="DirectGpuSkiaVisualizerRenderer"/>
/// and <see cref="SkiaGpuVisualizerBackend"/>. Batches rectangular bar primitives and annular arc
/// primitives via <see cref="SKCanvas.DrawVertices"/>, caches the angular sweep gradient by ramp key,
/// and applies a physical-pixel minimum stroke floor.
/// </summary>
internal sealed class SkiaPrimitiveDrawer : IDisposable
{
    private const float RADIANS_TO_DEGREES = 180f / MathF.PI;
    private const float FULL_TURN_DEGREES = 360f;
    private const float TANGENT_DIVISOR = 6f;
    private const float SRGB_LINEAR_THRESHOLD = 0.04045f;
    private const float SRGB_LINEAR_SCALE = 12.92f;
    private const float SRGB_GAMMA_OFFSET = 0.055f;
    private const float SRGB_GAMMA_SCALE = 1.055f;
    private const float SRGB_GAMMA_EXPONENT = 2.4f;
    private const int RECT_VERTEX_COUNT = 4;
    private const int RECT_INDEX_COUNT = 6;
    private const int MAX_BATCH_VERTICES = VisualizerDrawList.MAX_PRIMITIVES * RECT_VERTEX_COUNT;
    private const int MAX_BATCH_INDICES = VisualizerDrawList.MAX_PRIMITIVES * RECT_INDEX_COUNT;

    private static readonly float[] SWEEP_POSITIONS = [0f, 0.25f, 0.5f, 0.75f, 1f];

    private readonly VisualizerShaders _shaders = VisualizerShaders.Instance;
    private readonly SkiaArcMeshBuilder _arcMeshBuilder = new();
    private readonly List<SKVertices> _transientArcChunks = new();
    private readonly SKPaint _shapePaint = new() { IsAntialias = true, BlendMode = SKBlendMode.Plus };
    private readonly SKPaint _batchPaint = new() { Color = SKColors.White, BlendMode = SKBlendMode.Plus };
    private readonly SKPath _path = new();
    private readonly SKColor[] _pairColors = new SKColor[2];
    private readonly SKColor[] _sweepColors = new SKColor[5];
    private readonly SKPoint[] _batchVertices = new SKPoint[MAX_BATCH_VERTICES];
    private readonly SKColor[] _batchColors = new SKColor[MAX_BATCH_VERTICES];
    private readonly ushort[] _batchIndices = new ushort[MAX_BATCH_INDICES];
    private readonly SKShader?[] _alphaModulateShaders = new SKShader?[byte.MaxValue + 1];
    private readonly SKRuntimeEffectUniforms? _radialUniforms;

    private SKShader? _cachedSweepShader;
    private uint _cachedRampLow;
    private uint _cachedRampMid;
    private uint _cachedRampHot;
    private int _previousBatchIndexCount;
    private bool _arcBatchOpen;
    private bool _disposed;

    public SkiaPrimitiveDrawer()
    {
        if (_shaders.RadialGlow is SKRuntimeEffect radialGlow)
        {
            _radialUniforms = new SKRuntimeEffectUniforms(radialGlow);
        }
    }

    public void DrawPrimitives(
        SKCanvas canvas,
        VisualizerDrawList list,
        float unit,
        float centreX,
        float centreY,
        float minStroke,
        bool isTrail,
        bool isLinearF16,
        float alphaScale = 1f)
    {
        if (_disposed)
        {
            return;
        }

        canvas.Save();
        canvas.Translate(centreX, centreY);
        canvas.Scale(unit);

        DrawPrimitivesInSceneSpace(
            canvas,
            list,
            minStroke,
            includeTrail: true,
            includeGlow: true,
            includeFront: !isTrail,
            useTrailGainOnGlow: isTrail,
            isLinearF16,
            alphaScale);

        canvas.Restore();
    }

    public void DrawPrimitivesInSceneSpace(
        SKCanvas canvas,
        VisualizerDrawList list,
        float minStroke,
        bool includeTrail,
        bool includeGlow,
        bool includeFront,
        bool useTrailGainOnGlow,
        bool isLinearF16,
        float alphaScale = 1f)
    {
        if (_disposed || alphaScale <= 0f)
        {
            return;
        }

        int rectCount = 0;
        ReadOnlySpan<VisualizerPrimitive> items = list.Items;

        for (int i = 0; i < items.Length; i++)
        {
            ref readonly VisualizerPrimitive primitive = ref items[i];
            bool include = primitive.Layer switch
            {
                VisualizerLayer.Trail => includeTrail,
                VisualizerLayer.Glow => includeGlow,
                VisualizerLayer.Front => includeFront,
                _ => false,
            };
            if (!include)
            {
                continue;
            }

            float baseGain = useTrailGainOnGlow && primitive.Layer == VisualizerLayer.Glow
                ? list.TrailGain
                : 1f;
            if (primitive.Shape == VisualizerShape.Rect
                && (primitive.Fill == VisualizerFill.Solid || primitive.Fill == VisualizerFill.VerticalPair))
            {
                FlushArcBatch(canvas);
                if (TryAppendBatchRect(in primitive, baseGain, alphaScale, ref rectCount))
                {
                    continue;
                }
            }
            else if (primitive.Shape == VisualizerShape.Arc && primitive.Fill == VisualizerFill.Solid)
            {
                FlushRectBatch(canvas, ref rectCount);
                if (!_arcBatchOpen)
                {
                    _arcMeshBuilder.Begin();
                    _arcBatchOpen = true;
                }

                _arcMeshBuilder.AppendArc(in primitive, minStroke, baseGain, alphaScale, _transientArcChunks);
                continue;
            }

            FlushRectBatch(canvas, ref rectCount);
            FlushArcBatch(canvas);
            DrawSinglePrimitive(canvas, list, in primitive, baseGain, alphaScale, minStroke, isLinearF16);
        }

        FlushRectBatch(canvas, ref rectCount);
        FlushArcBatch(canvas);
    }

    public void DrawCachedVertices(SKCanvas canvas, List<SKVertices> chunks, float alphaMultiplier)
    {
        if (_disposed || chunks.Count == 0 || alphaMultiplier <= 0f)
        {
            return;
        }

        byte alphaByte = ToByte(Math.Clamp(alphaMultiplier, 0f, 1f) * byte.MaxValue);
        if (alphaByte == 0)
        {
            return;
        }

        _batchPaint.Color = SKColors.White;
        if (alphaByte == byte.MaxValue)
        {
            _batchPaint.Shader = null;
            for (int i = 0; i < chunks.Count; i++)
            {
                canvas.DrawVertices(chunks[i], SKBlendMode.Dst, _batchPaint);
            }

            return;
        }

        _batchPaint.Shader = GetOrCreateAlphaModulateShader(alphaByte);
        for (int i = 0; i < chunks.Count; i++)
        {
            canvas.DrawVertices(chunks[i], SKBlendMode.Modulate, _batchPaint);
        }

        _batchPaint.Shader = null;
    }

    public void DrawCachedPath(
        SKCanvas canvas,
        SKPath cachedPath,
        VisualizerFill fill,
        uint colorA,
        uint rampLow,
        uint rampMid,
        uint rampHot,
        float size,
        bool isRoundJoin,
        float baseGain,
        float alphaScale,
        float minStroke)
    {
        if (_disposed || alphaScale <= 0f)
        {
            return;
        }

        SKColor color = ToColor(colorA, baseGain, alphaScale);
        if (color.Alpha == 0)
        {
            return;
        }

        _shapePaint.Shader = null;
        _shapePaint.Color = color;
        _shapePaint.Style = SKPaintStyle.Stroke;
        _shapePaint.StrokeCap = SKStrokeCap.Butt;
        _shapePaint.StrokeJoin = isRoundJoin ? SKStrokeJoin.Round : SKStrokeJoin.Miter;
        _shapePaint.StrokeWidth = MathF.Max(size, minStroke);

        if (fill == VisualizerFill.SweepRamp)
        {
            SKShader sweepShader = GetOrCreateSweepShader(rampLow, rampMid, rampHot);
            UseShader(sweepShader, color.Alpha);
        }

        canvas.DrawPath(cachedPath, _shapePaint);
        _shapePaint.Shader = null;
    }

    public static void BuildArcsInto(SKPath target, in VisualizerPrimitive primitive)
    {
        target.Rewind();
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
            target.AddArc(oval, startDegrees + (copy * FULL_TURN_DEGREES / copies), sweepDegrees);
        }
    }

    public static void BuildSmoothPathInto(
        SKPath target,
        VisualizerDrawList list,
        int start,
        int count,
        bool isClosed)
    {
        ReadOnlySpan<float> xs = list.Xs.Slice(start, count);
        ReadOnlySpan<float> ys = list.Ys.Slice(start, count);
        target.Rewind();
        target.MoveTo(xs[0], ys[0]);
        int segments = isClosed ? count : count - 1;
        for (int i = 0; i < segments; i++)
        {
            int before = isClosed ? (i - 1 + count) % count : Math.Max(i - 1, 0);
            int next = (i + 1) % count;
            int after = isClosed ? (i + 2) % count : Math.Min(i + 2, count - 1);
            target.CubicTo(
                xs[i] + ((xs[next] - xs[before]) / TANGENT_DIVISOR),
                ys[i] + ((ys[next] - ys[before]) / TANGENT_DIVISOR),
                xs[next] - ((xs[after] - xs[i]) / TANGENT_DIVISOR),
                ys[next] - ((ys[after] - ys[i]) / TANGENT_DIVISOR),
                xs[next],
                ys[next]);
        }

        if (isClosed)
        {
            target.Close();
        }
    }

    public void InvalidateSweepCache()
    {
        _cachedSweepShader?.Dispose();
        _cachedSweepShader = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        InvalidateSweepCache();
        for (int i = 0; i < _alphaModulateShaders.Length; i++)
        {
            _alphaModulateShaders[i]?.Dispose();
            _alphaModulateShaders[i] = null;
        }

        for (int i = 0; i < _transientArcChunks.Count; i++)
        {
            _transientArcChunks[i].Dispose();
        }

        _transientArcChunks.Clear();
        _radialUniforms?.Dispose();
        _shapePaint.Dispose();
        _batchPaint.Dispose();
        _path.Dispose();
    }

    private bool TryAppendBatchRect(
        in VisualizerPrimitive primitive,
        float baseGain,
        float alphaScale,
        ref int rectCount)
    {
        if (rectCount >= VisualizerDrawList.MAX_PRIMITIVES)
        {
            return false;
        }

        SKColor colorA = ToColor(primitive.ColorA, baseGain, alphaScale);
        SKColor colorB = primitive.Fill == VisualizerFill.VerticalPair
            ? ToColor(primitive.ColorB, baseGain, alphaScale)
            : colorA;
        if (colorA.Alpha == 0 && colorB.Alpha == 0)
        {
            return true;
        }

        int v = rectCount * RECT_VERTEX_COUNT;
        int idx = rectCount * RECT_INDEX_COUNT;
        _batchVertices[v] = new SKPoint(primitive.X0, primitive.Y0);
        _batchVertices[v + 1] = new SKPoint(primitive.X1, primitive.Y0);
        _batchVertices[v + 2] = new SKPoint(primitive.X1, primitive.Y1);
        _batchVertices[v + 3] = new SKPoint(primitive.X0, primitive.Y1);

        _batchColors[v] = colorA;
        _batchColors[v + 1] = colorA;
        _batchColors[v + 2] = colorB;
        _batchColors[v + 3] = colorB;

        _batchIndices[idx] = (ushort)v;
        _batchIndices[idx + 1] = (ushort)(v + 1);
        _batchIndices[idx + 2] = (ushort)(v + 2);
        _batchIndices[idx + 3] = (ushort)v;
        _batchIndices[idx + 4] = (ushort)(v + 2);
        _batchIndices[idx + 5] = (ushort)(v + 3);

        rectCount++;
        return true;
    }

    private void FlushRectBatch(SKCanvas canvas, ref int rectCount)
    {
        if (rectCount == 0)
        {
            return;
        }

        int indexCount = rectCount * RECT_INDEX_COUNT;
        for (int i = indexCount; i < _previousBatchIndexCount; i++)
        {
            _batchIndices[i] = 0;
        }

        _previousBatchIndexCount = indexCount;
        canvas.DrawVertices(
            SKVertexMode.Triangles,
            _batchVertices,
            null,
            _batchColors,
            SKBlendMode.Modulate,
            _batchIndices,
            _batchPaint);
        rectCount = 0;
    }

    private void FlushArcBatch(SKCanvas canvas)
    {
        if (!_arcBatchOpen)
        {
            return;
        }

        _arcMeshBuilder.End(_transientArcChunks);
        _arcBatchOpen = false;
        if (_transientArcChunks.Count == 0)
        {
            return;
        }

        try
        {
            DrawCachedVertices(canvas, _transientArcChunks, 1f);
        }
        finally
        {
            for (int i = 0; i < _transientArcChunks.Count; i++)
            {
                _transientArcChunks[i].Dispose();
            }

            _transientArcChunks.Clear();
        }
    }

    private SKShader GetOrCreateAlphaModulateShader(byte alphaByte)
    {
        SKShader? shader = _alphaModulateShaders[alphaByte];
        if (shader is not null)
        {
            return shader;
        }

        shader = SKShader.CreateColor(new SKColor(byte.MaxValue, byte.MaxValue, byte.MaxValue, alphaByte));
        _alphaModulateShaders[alphaByte] = shader;
        return shader;
    }

    private void DrawSinglePrimitive(
        SKCanvas canvas,
        VisualizerDrawList list,
        in VisualizerPrimitive primitive,
        float baseGain,
        float alphaScale,
        float minStroke,
        bool isLinearF16)
    {
        SKColor color = ToColor(primitive.ColorA, baseGain, alphaScale);
        if (color.Alpha == 0 && primitive.Fill != VisualizerFill.VerticalPair)
        {
            return;
        }

        _shapePaint.Shader = null;
        _shapePaint.Color = color;
        _shapePaint.Style = SKPaintStyle.Fill;
        _shapePaint.StrokeCap = SKStrokeCap.Butt;
        _shapePaint.StrokeWidth = MathF.Max(primitive.Size, minStroke);
        SKShader? transientShader = null;

        switch (primitive.Shape)
        {
            case VisualizerShape.Rect:
                if (primitive.Fill == VisualizerFill.VerticalPair)
                {
                    _pairColors[0] = color;
                    _pairColors[1] = ToColor(primitive.ColorB, baseGain, alphaScale);
                    transientShader = SKShader.CreateLinearGradient(
                        new SKPoint(0f, primitive.Y0),
                        new SKPoint(0f, primitive.Y1),
                        _pairColors,
                        SKShaderTileMode.Clamp);
                }

                UseShader(transientShader, byte.MaxValue);
                canvas.DrawRect(new SKRect(primitive.X0, primitive.Y0, primitive.X1, primitive.Y1), _shapePaint);
                break;

            case VisualizerShape.Circle:
                if (primitive.Fill == VisualizerFill.RadialFade)
                {
                    if (_shaders.RadialGlow is SKRuntimeEffect radialEffect && _radialUniforms is not null)
                    {
                        _radialUniforms["uCenter"] = new SKPoint(primitive.X0, primitive.Y0);
                        _radialUniforms["uRadius"] = primitive.X1;
                        _radialUniforms["uColor"] = ToPremulColorF(primitive.ColorA, baseGain, alphaScale, isLinearF16);
                        transientShader = radialEffect.ToShader(_radialUniforms);
                    }
                    else
                    {
                        _pairColors[0] = color;
                        _pairColors[1] = color.WithAlpha(0);
                        transientShader = SKShader.CreateRadialGradient(
                            new SKPoint(primitive.X0, primitive.Y0),
                            primitive.X1,
                            _pairColors,
                            SKShaderTileMode.Clamp);
                    }
                }

                UseShader(transientShader, byte.MaxValue);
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
                    SKShader sweepShader = GetOrCreateSweepShader(list.RampLow, list.RampMid, list.RampHot);
                    UseShader(sweepShader, color.Alpha);
                }

                canvas.DrawPath(_path, _shapePaint);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(primitive), primitive.Shape, "Unknown visualizer shape.");
        }

        _shapePaint.Shader = null;
        transientShader?.Dispose();
    }

    private SKShader GetOrCreateSweepShader(uint rampLow, uint rampMid, uint rampHot)
    {
        if (_cachedSweepShader is not null
            && _cachedRampLow == rampLow
            && _cachedRampMid == rampMid
            && _cachedRampHot == rampHot)
        {
            return _cachedSweepShader;
        }

        _cachedSweepShader?.Dispose();
        SKColor mid = ToColor(rampMid, 1f, 1f);
        _sweepColors[0] = mid;
        _sweepColors[1] = ToColor(rampLow, 1f, 1f);
        _sweepColors[2] = mid;
        _sweepColors[3] = ToColor(rampHot, 1f, 1f);
        _sweepColors[4] = mid;
        _cachedSweepShader = SKShader.CreateSweepGradient(new SKPoint(0f, 0f), _sweepColors, SWEEP_POSITIONS);
        _cachedRampLow = rampLow;
        _cachedRampMid = rampMid;
        _cachedRampHot = rampHot;
        return _cachedSweepShader;
    }

    private void UseShader(SKShader? shader, byte alpha)
    {
        if (shader is null)
        {
            return;
        }

        _shapePaint.Shader = shader;
        _shapePaint.Color = SKColors.White.WithAlpha(alpha);
    }

    private void BuildArcs(in VisualizerPrimitive primitive) => BuildArcsInto(_path, in primitive);

    private void BuildSmoothPath(VisualizerDrawList list, int start, int count, bool isClosed)
        => BuildSmoothPathInto(_path, list, start, count, isClosed);

    internal static SKColor ToColor(uint argb, float baseGain, float alphaScale)
    {
        float initialAlpha = Math.Min(byte.MaxValue, ((argb >> 24) & byte.MaxValue) * baseGain);
        float scaledAlpha = initialAlpha * alphaScale;
        return new SKColor(
            (byte)((argb >> 16) & byte.MaxValue),
            (byte)((argb >> 8) & byte.MaxValue),
            (byte)(argb & byte.MaxValue),
            ToByte(scaledAlpha));
    }

    private static SKColorF ToPremulColorF(uint argb, float baseGain, float alphaScale, bool toLinear)
    {
        float initialAlpha = Math.Clamp((((argb >> 24) & byte.MaxValue) / (float)byte.MaxValue) * baseGain, 0f, 1f);
        float a = Math.Clamp(initialAlpha * alphaScale, 0f, 1f);
        float r = ((argb >> 16) & byte.MaxValue) / (float)byte.MaxValue;
        float g = ((argb >> 8) & byte.MaxValue) / (float)byte.MaxValue;
        float b = (argb & byte.MaxValue) / (float)byte.MaxValue;
        if (toLinear)
        {
            r = SrgbToLinear(r);
            g = SrgbToLinear(g);
            b = SrgbToLinear(b);
        }

        return new SKColorF(r * a, g * a, b * a, a);
    }

    private static float SrgbToLinear(float channel)
        => channel <= SRGB_LINEAR_THRESHOLD
            ? channel / SRGB_LINEAR_SCALE
            : MathF.Pow((channel + SRGB_GAMMA_OFFSET) / SRGB_GAMMA_SCALE, SRGB_GAMMA_EXPONENT);

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0, byte.MaxValue);
}
#endif
