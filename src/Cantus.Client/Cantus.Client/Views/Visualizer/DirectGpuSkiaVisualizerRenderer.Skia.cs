#if HAS_UNO && !__WASM__
using System;
using System.Diagnostics;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Windows.Foundation;

namespace Cantus.Client.Views;

/// <summary>
/// Records anti-aliased vector geometry, precompiled SkSL shaders, and GPU blur layers
/// directly onto Uno's <see cref="SKCanvasElement.RenderOverride"/> canvas so Uno replays
/// every frame on the desktop host's hardware GPU surface at native physical resolution.
/// </summary>
internal sealed class DirectGpuSkiaVisualizerRenderer : IDisposable
{
    private const int MAX_TRAIL_HISTORY = 32;
    private const int HIGH_HISTORY_DEPTH = 28;
    private const int MEDIUM_HISTORY_DEPTH = 16;
    private const int LOW_HISTORY_DEPTH = 10;
    private const int BLOOM_ECHO_COUNT = 2;
    private const float EDGE_MARGIN_FRACTION = 0.10f;
    private const float BASE_MIN_PHYSICAL_PX = 1.25f;
    private const float MIN_TRAIL_ALPHA = 0.004f;
    private const float BLOOM_SIGMA_HIGH_FACTOR = 0.036f;
    private const float BLOOM_SIGMA_MEDIUM_FACTOR = 0.022f;
    private const float MIN_BLOOM_SIGMA = 4f;
    private const float MAX_BLOOM_SIGMA = 24f;
    private const float SIGMA_QUANTIZE_STEP = 0.5f;
    private const float SIZE_EPSILON = 0.5f;
    private const double MAX_CONTINUOUS_FRAME_GAP_MS = 250.0;

    private static readonly ILogger<DirectGpuSkiaVisualizerRenderer> _logger =
        ClientLoggingManager.CreateLogger<DirectGpuSkiaVisualizerRenderer>();

    private readonly VisualizerShaders _shaders = VisualizerShaders.Instance;
    private readonly SkiaPrimitiveDrawer _primitiveDrawer = new();
    private readonly SKPaint _outerLayerPaint = new();
    private readonly SKPaint _bloomLayerPaint = new() { BlendMode = SKBlendMode.Plus };
    private readonly SKPaint _edgeMaskPaint = new() { BlendMode = SKBlendMode.DstIn };
    private readonly SKRuntimeEffectUniforms? _edgeUniforms;

    private readonly TrailSlot[] _slots = new TrailSlot[MAX_TRAIL_HISTORY];
    private readonly int[] _orderedEchoIndices = new int[MAX_TRAIL_HISTORY];
    private readonly VisualizerDrawList _currentList = new();

    private VisualizerQuality _currentQuality;
    private long _lastAdvancedFrameSerial = -1;
    private long _lastPresentedTimestamp;
    private int _latestSlotIndex = -1;
    private bool _hasContent;
    private bool _isResting = true;
    private bool _hasGpuError;
    private bool _disposed;

    private SKImageFilter? _cachedBloomFilter;
    private float _cachedBloomSigma = -1f;
    private SKShader? _cachedEdgeShader;
    private float _cachedEdgeWidth = -1f;
    private float _cachedEdgeHeight = -1f;

    public DirectGpuSkiaVisualizerRenderer()
    {
        for (int i = 0; i < MAX_TRAIL_HISTORY; i++)
        {
            _slots[i] = new TrailSlot();
        }

        if (_shaders.EdgeMask is SKRuntimeEffect edgeMask)
        {
            _edgeUniforms = new SKRuntimeEffectUniforms(edgeMask);
        }
    }

    public bool HasContent => _hasContent;

    public bool HasGpuError => _hasGpuError;

    public void QueueFrame(
        VisualizerDrawList drawList,
        VisualizerQuality quality,
        long frameSerial,
        bool isResting,
        bool resetTrail)
    {
        if (_disposed)
        {
            return;
        }

        _currentQuality = quality;
        _isResting = isResting;
        if (isResting)
        {
            ClearTrailSlots();
            _currentList.Clear();
            _currentList.Feedback = FeedbackTransform.Identity;
            _hasContent = false;
            _lastAdvancedFrameSerial = frameSerial;
            _lastPresentedTimestamp = 0;
            return;
        }

        if (resetTrail)
        {
            ClearTrailSlots();
            _lastPresentedTimestamp = 0;
        }

        CopyDrawList(drawList, _currentList);
        if (frameSerial != _lastAdvancedFrameSerial)
        {
            AdvanceTrailHistory(_currentList);
            _lastAdvancedFrameSerial = frameSerial;
        }

        _hasContent = true;
    }

    public void Clear()
    {
        ClearTrailSlots();
        _currentList.Clear();
        _currentList.Feedback = FeedbackTransform.Identity;
        _hasContent = false;
        _isResting = true;
        _lastAdvancedFrameSerial = -1;
        _lastPresentedTimestamp = 0;
    }

    public void Render(
        SKCanvas canvas,
        Size area,
        out double submitMs,
        out double presentedIntervalMs)
    {
        submitMs = 0d;
        presentedIntervalMs = 0d;
        if (_disposed || !_hasContent || _isResting)
        {
            return;
        }

        float width = (float)area.Width;
        float height = (float)area.Height;
        if (width < 1f || height < 1f)
        {
            return;
        }

        long started = Stopwatch.GetTimestamp();
        try
        {
            RenderCore(canvas, width, height);
        }
        catch (Exception ex)
        {
            _hasGpuError = true;
            _logger.LogError(ex, "Direct-GPU Skia recording failed; requesting software fallback");
            return;
        }

        long finished = Stopwatch.GetTimestamp();
        submitMs = Stopwatch.GetElapsedTime(started, finished).TotalMilliseconds;
        double rawIntervalMs = _lastPresentedTimestamp != 0
            ? Stopwatch.GetElapsedTime(_lastPresentedTimestamp, finished).TotalMilliseconds
            : 0d;
        presentedIntervalMs = rawIntervalMs > MAX_CONTINUOUS_FRAME_GAP_MS ? 0d : rawIntervalMs;
        _lastPresentedTimestamp = finished;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _primitiveDrawer.Dispose();
        _cachedBloomFilter?.Dispose();
        _cachedBloomFilter = null;
        _cachedEdgeShader?.Dispose();
        _cachedEdgeShader = null;
        _edgeUniforms?.Dispose();
        _outerLayerPaint.Dispose();
        _bloomLayerPaint.Dispose();
        _edgeMaskPaint.Dispose();
    }

    internal static void StepTrailEntry(
        ref SKMatrix matrix,
        ref float alpha,
        in SKMatrix stepMatrix,
        float retain,
        float floorFade)
    {
        matrix = SKMatrix.Concat(stepMatrix, matrix);
        alpha = MathF.Max(0f, (alpha * retain) - floorFade);
    }

    internal static SKMatrix BuildFeedbackMatrix(in FeedbackTransform feedback)
    {
        SKMatrix matrix = SKMatrix.CreateIdentity();
        matrix = SKMatrix.Concat(matrix, SKMatrix.CreateTranslation(feedback.TranslateX, feedback.TranslateY));
        matrix = SKMatrix.Concat(matrix, SKMatrix.CreateTranslation(feedback.PivotX, feedback.PivotY));
        matrix = SKMatrix.Concat(matrix, SKMatrix.CreateRotation(feedback.Rotation));
        matrix = SKMatrix.Concat(matrix, SKMatrix.CreateScale(feedback.ScaleX, feedback.ScaleY));
        matrix = SKMatrix.Concat(matrix, SKMatrix.CreateTranslation(-feedback.PivotX, -feedback.PivotY));
        return matrix;
    }

    private void RenderCore(SKCanvas canvas, float width, float height)
    {
        float unit = MathF.Min(width, height) / 2f;
        float centreX = width / 2f;
        float centreY = height / 2f;
        float effectiveDpi = MathF.Max(1f, (float)_currentQuality.DpiScale);
        float minStroke = (BASE_MIN_PHYSICAL_PX / effectiveDpi) / MathF.Max(1f, unit);
        SKRect bounds = new(0f, 0f, width, height);

        canvas.Save();
        canvas.ClipRect(bounds);
        canvas.SaveLayer(bounds, _outerLayerPaint);

        int maxEchoes = GetHistoryDepth(_currentQuality.Tier);
        int echoCount = GatherOrderedEchoes(maxEchoes);

        // Pass 1: Crisp native-resolution vector trail echoes (oldest to newest), plus current Trail layer.
        for (int i = 0; i < echoCount; i++)
        {
            TrailSlot slot = _slots[_orderedEchoIndices[i]];
            canvas.Save();
            canvas.Translate(centreX, centreY);
            canvas.Scale(unit);
            canvas.Concat(slot.Matrix);
            _primitiveDrawer.DrawPrimitivesInSceneSpace(
                canvas,
                slot.DrawList,
                minStroke,
                includeTrail: true,
                includeGlow: true,
                includeFront: false,
                useTrailGainOnGlow: true,
                isLinearF16: false,
                alphaScale: slot.Alpha);
            canvas.Restore();
        }

        canvas.Save();
        canvas.Translate(centreX, centreY);
        canvas.Scale(unit);
        _primitiveDrawer.DrawPrimitivesInSceneSpace(
            canvas,
            _currentList,
            minStroke,
            includeTrail: true,
            includeGlow: false,
            includeFront: false,
            useTrailGainOnGlow: false,
            isLinearF16: false,
            alphaScale: 1f);
        canvas.Restore();

        // Pass 2: GPU Gaussian bloom over current trail/glow plus the newest echoes.
        if (_currentQuality.HasBloom && _currentList.BloomStrength > 0f)
        {
            float sigma = ComputeBloomSigma(unit, _currentQuality.BloomPasses);
            SKImageFilter bloomFilter = GetOrCreateBloomFilter(sigma);
            byte bloomAlpha = (byte)Math.Clamp(
                MathF.Round(Math.Clamp(_currentList.BloomStrength, 0f, 1f) * byte.MaxValue),
                0,
                byte.MaxValue);

            _bloomLayerPaint.ImageFilter = bloomFilter;
            _bloomLayerPaint.Color = SKColors.White.WithAlpha(bloomAlpha);
            canvas.SaveLayer(bounds, _bloomLayerPaint);

            int recentStart = Math.Max(0, echoCount - BLOOM_ECHO_COUNT);
            for (int i = recentStart; i < echoCount; i++)
            {
                TrailSlot slot = _slots[_orderedEchoIndices[i]];
                canvas.Save();
                canvas.Translate(centreX, centreY);
                canvas.Scale(unit);
                canvas.Concat(slot.Matrix);
                _primitiveDrawer.DrawPrimitivesInSceneSpace(
                    canvas,
                    slot.DrawList,
                    minStroke,
                    includeTrail: true,
                    includeGlow: true,
                    includeFront: false,
                    useTrailGainOnGlow: true,
                    isLinearF16: false,
                    alphaScale: slot.Alpha);
                canvas.Restore();
            }

            canvas.Save();
            canvas.Translate(centreX, centreY);
            canvas.Scale(unit);
            _primitiveDrawer.DrawPrimitivesInSceneSpace(
                canvas,
                _currentList,
                minStroke,
                includeTrail: true,
                includeGlow: true,
                includeFront: false,
                useTrailGainOnGlow: true,
                isLinearF16: false,
                alphaScale: 1f);
            canvas.Restore();

            canvas.Restore();
            _bloomLayerPaint.ImageFilter = null;
        }

        // Pass 3: Crisp foreground primitives at full opacity.
        canvas.Save();
        canvas.Translate(centreX, centreY);
        canvas.Scale(unit);
        _primitiveDrawer.DrawPrimitivesInSceneSpace(
            canvas,
            _currentList,
            minStroke,
            includeTrail: false,
            includeGlow: true,
            includeFront: true,
            useTrailGainOnGlow: false,
            isLinearF16: false,
            alphaScale: 1f);
        canvas.Restore();

        // Pass 4: Analytical GPU SDF edge fade so outer margins melt cleanly into the stage.
        ApplyEdgeFade(canvas, bounds, width, height);

        canvas.Restore();
        canvas.Restore();
    }

    private void ApplyEdgeFade(SKCanvas canvas, SKRect bounds, float width, float height)
    {
        SKShader? edgeShader = GetOrCreateEdgeShader(width, height);
        if (edgeShader is not null)
        {
            _edgeMaskPaint.Shader = edgeShader;
            canvas.DrawRect(bounds, _edgeMaskPaint);
            _edgeMaskPaint.Shader = null;
            return;
        }

        float margin = EDGE_MARGIN_FRACTION * MathF.Min(width, height);
        using SKMaskFilter blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1f, margin / 3f));
        using SKPaint fallbackMask = new()
        {
            Color = SKColors.White,
            IsAntialias = true,
            BlendMode = SKBlendMode.DstIn,
            MaskFilter = blur,
        };
        SKRect inner = new(margin, margin, width - margin, height - margin);
        canvas.DrawRoundRect(inner, margin, margin, fallbackMask);
    }

    private SKShader? GetOrCreateEdgeShader(float width, float height)
    {
        if (_shaders.EdgeMask is not SKRuntimeEffect edgeMask || _edgeUniforms is null)
        {
            return null;
        }

        if (_cachedEdgeShader is not null
            && MathF.Abs(_cachedEdgeWidth - width) < SIZE_EPSILON
            && MathF.Abs(_cachedEdgeHeight - height) < SIZE_EPSILON)
        {
            return _cachedEdgeShader;
        }

        _cachedEdgeShader?.Dispose();
        float margin = EDGE_MARGIN_FRACTION * MathF.Min(width, height);
        _edgeUniforms["uSize"] = new SKPoint(width, height);
        _edgeUniforms["uMargin"] = margin;
        _cachedEdgeShader = edgeMask.ToShader(_edgeUniforms);
        _cachedEdgeWidth = width;
        _cachedEdgeHeight = height;
        return _cachedEdgeShader;
    }

    private SKImageFilter GetOrCreateBloomFilter(float sigma)
    {
        float quantized = MathF.Round(sigma / SIGMA_QUANTIZE_STEP) * SIGMA_QUANTIZE_STEP;
        if (_cachedBloomFilter is not null && MathF.Abs(_cachedBloomSigma - quantized) < SIGMA_QUANTIZE_STEP * 0.5f)
        {
            return _cachedBloomFilter;
        }

        _cachedBloomFilter?.Dispose();
        _cachedBloomFilter = SKImageFilter.CreateBlur(quantized, quantized);
        _cachedBloomSigma = quantized;
        return _cachedBloomFilter;
    }

    private static float ComputeBloomSigma(float unit, int bloomPasses)
    {
        float factor = bloomPasses >= 2 ? BLOOM_SIGMA_HIGH_FACTOR : BLOOM_SIGMA_MEDIUM_FACTOR;
        return Math.Clamp(unit * factor, MIN_BLOOM_SIGMA, MAX_BLOOM_SIGMA);
    }

    private static int GetHistoryDepth(VisualizerTier tier) => tier switch
    {
        VisualizerTier.High => HIGH_HISTORY_DEPTH,
        VisualizerTier.Medium => MEDIUM_HISTORY_DEPTH,
        _ => LOW_HISTORY_DEPTH,
    };

    private void ClearTrailSlots()
    {
        for (int i = 0; i < MAX_TRAIL_HISTORY; i++)
        {
            _slots[i].Active = false;
            _slots[i].DrawList.Clear();
        }

        _latestSlotIndex = -1;
    }

    private void AdvanceTrailHistory(VisualizerDrawList source)
    {
        SKMatrix stepMatrix = BuildFeedbackMatrix(source.Feedback);
        float retain = source.Feedback.Retain;
        float floorFade = source.Feedback.FloorFade;

        int freeIndex = -1;
        int oldestIndex = 0;
        long oldestSequence = long.MaxValue;

        for (int i = 0; i < MAX_TRAIL_HISTORY; i++)
        {
            TrailSlot slot = _slots[i];
            if (slot.Active)
            {
                StepTrailEntry(ref slot.Matrix, ref slot.Alpha, in stepMatrix, retain, floorFade);
                if (slot.Alpha <= MIN_TRAIL_ALPHA)
                {
                    slot.Active = false;
                    slot.DrawList.Clear();
                }
                else if (slot.Sequence < oldestSequence)
                {
                    oldestSequence = slot.Sequence;
                    oldestIndex = i;
                }
            }

            if (!slot.Active && freeIndex < 0)
            {
                freeIndex = i;
            }
        }

        int targetIndex = freeIndex >= 0 ? freeIndex : oldestIndex;
        TrailSlot newest = _slots[targetIndex];
        CopyTrailAndGlowPrimitives(source, newest.DrawList);
        newest.Matrix = SKMatrix.Identity;
        newest.Alpha = 1f;
        newest.Sequence = _latestSlotIndex >= 0 ? _slots[_latestSlotIndex].Sequence + 1 : 1;
        newest.Active = true;
        _latestSlotIndex = targetIndex;
    }

    private int GatherOrderedEchoes(int maxEchoes)
    {
        int count = 0;
        for (int i = 0; i < MAX_TRAIL_HISTORY; i++)
        {
            if (i == _latestSlotIndex || !_slots[i].Active)
            {
                continue;
            }

            _orderedEchoIndices[count++] = i;
        }

        // Insertion sort by ascending Sequence (oldest first) over at most 31 entries.
        for (int i = 1; i < count; i++)
        {
            int key = _orderedEchoIndices[i];
            long keySeq = _slots[key].Sequence;
            int j = i - 1;
            while (j >= 0 && _slots[_orderedEchoIndices[j]].Sequence > keySeq)
            {
                _orderedEchoIndices[j + 1] = _orderedEchoIndices[j];
                j--;
            }

            _orderedEchoIndices[j + 1] = key;
        }

        if (count > maxEchoes)
        {
            int drop = count - maxEchoes;
            for (int i = 0; i < maxEchoes; i++)
            {
                _orderedEchoIndices[i] = _orderedEchoIndices[i + drop];
            }

            return maxEchoes;
        }

        return count;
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
            destination.Add(items[i]);
        }
    }

    private static void CopyTrailAndGlowPrimitives(VisualizerDrawList source, VisualizerDrawList destination)
    {
        destination.Clear();
        destination.Feedback = source.Feedback;
        destination.RampLow = source.RampLow;
        destination.RampMid = source.RampMid;
        destination.RampHot = source.RampHot;
        destination.TrailGain = source.TrailGain;
        destination.BloomStrength = source.BloomStrength;

        ReadOnlySpan<VisualizerPrimitive> items = source.Items;
        ReadOnlySpan<float> xs = source.Xs;
        ReadOnlySpan<float> ys = source.Ys;

        for (int i = 0; i < items.Length; i++)
        {
            ref readonly VisualizerPrimitive primitive = ref items[i];
            if (primitive.Layer == VisualizerLayer.Front)
            {
                continue;
            }

            if (primitive.PointCount > 0)
            {
                int newPointStart = destination.Xs.Length;
                for (int p = 0; p < primitive.PointCount; p++)
                {
                    int srcIdx = primitive.PointStart + p;
                    destination.AddPoint(xs[srcIdx], ys[srcIdx]);
                }

                VisualizerPrimitive remapped = primitive with { PointStart = newPointStart };
                destination.Add(in remapped);
            }
            else
            {
                destination.Add(in primitive);
            }
        }
    }

    private sealed class TrailSlot
    {
        public readonly VisualizerDrawList DrawList = new();
        public SKMatrix Matrix = SKMatrix.Identity;
        public float Alpha;
        public long Sequence;
        public bool Active;
    }
}
#endif
