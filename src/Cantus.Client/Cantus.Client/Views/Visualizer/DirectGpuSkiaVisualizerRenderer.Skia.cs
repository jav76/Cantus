#if HAS_UNO && !__WASM__
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Windows.Foundation;

namespace Cantus.Client.Views;

/// <summary>
/// Records anti-aliased vector geometry, batched annular arc vertex meshes, precompiled SkSL
/// shaders, and GPU blur layers directly onto Uno's <see cref="SKCanvasElement.RenderOverride"/>
/// canvas so Uno replays every frame on the desktop host's hardware GPU surface at native physical
/// resolution. Immutable <see cref="SKVertices"/> and <see cref="SKPath"/> instances are built once
/// per frame inside each trail slot so Skia Ganesh replays echoes with zero per-frame tessellation.
/// </summary>
internal sealed class DirectGpuSkiaVisualizerRenderer : IDisposable
{
    private const int MAX_TRAIL_HISTORY = 24;
    private const int SIMPLE_SCENE_PRIMITIVE_THRESHOLD = 8;
    private const int SIMPLE_HIGH_HISTORY_DEPTH = 22;
    private const int SIMPLE_MEDIUM_HISTORY_DEPTH = 14;
    private const int SIMPLE_LOW_HISTORY_DEPTH = 8;
    private const int COMPLEX_HIGH_HISTORY_DEPTH = 12;
    private const int COMPLEX_MEDIUM_HISTORY_DEPTH = 8;
    private const int COMPLEX_LOW_HISTORY_DEPTH = 5;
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
    private readonly SkiaArcMeshBuilder _arcMeshBuilder = new();
    private readonly SKPaint _outerLayerPaint = new();
    private readonly SKPaint _bloomLayerPaint = new() { BlendMode = SKBlendMode.Plus };
    private readonly SKPaint _edgeMaskPaint = new() { BlendMode = SKBlendMode.DstIn };
    private readonly SKRuntimeEffectUniforms? _edgeUniforms;

    private readonly TrailSlot[] _slots = new TrailSlot[MAX_TRAIL_HISTORY];
    private readonly int[] _orderedEchoIndices = new int[MAX_TRAIL_HISTORY];

    private VisualizerQuality _currentQuality;
    private float _currentBloomStrength;
    private int _currentPrimitiveCount;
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
            _currentBloomStrength = 0f;
            _currentPrimitiveCount = 0;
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

        _currentBloomStrength = drawList.BloomStrength;
        _currentPrimitiveCount = drawList.Items.Length;
        if (frameSerial != _lastAdvancedFrameSerial)
        {
            AdvanceTrailHistory(drawList);
            _lastAdvancedFrameSerial = frameSerial;
        }

        _hasContent = true;
    }

    public void Clear()
    {
        ClearTrailSlots();
        _currentBloomStrength = 0f;
        _currentPrimitiveCount = 0;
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
        if (_disposed || !_hasContent || _isResting || _latestSlotIndex < 0)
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
        ClearTrailSlots();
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
        TrailSlot currentSlot = _slots[_latestSlotIndex];

        canvas.Save();
        canvas.ClipRect(bounds);
        canvas.SaveLayer(bounds, _outerLayerPaint);

        int maxEchoes = GetHistoryDepth(_currentQuality.Tier, _currentPrimitiveCount);
        int echoCount = GatherOrderedEchoes(maxEchoes);

        // Pass 1: Crisp native-resolution vector trail echoes (oldest to newest), plus current Trail layer.
        for (int i = 0; i < echoCount; i++)
        {
            TrailSlot slot = _slots[_orderedEchoIndices[i]];
            canvas.Save();
            canvas.Translate(centreX, centreY);
            canvas.Scale(unit);
            canvas.Concat(slot.Matrix);
            DrawSlotPrimitives(
                canvas,
                slot,
                minStroke,
                includeTrail: true,
                includeGlow: true,
                includeFront: false,
                useTrailGainOnGlow: true,
                alphaScale: slot.Alpha);
            canvas.Restore();
        }

        canvas.Save();
        canvas.Translate(centreX, centreY);
        canvas.Scale(unit);
        DrawSlotPrimitives(
            canvas,
            currentSlot,
            minStroke,
            includeTrail: true,
            includeGlow: false,
            includeFront: false,
            useTrailGainOnGlow: false,
            alphaScale: 1f);
        canvas.Restore();

        // Pass 2: GPU Gaussian bloom over the current frame's Trail and Glow layers.
        if (_currentQuality.HasBloom && _currentBloomStrength > 0f)
        {
            float sigma = ComputeBloomSigma(unit, _currentQuality.BloomPasses);
            SKImageFilter bloomFilter = GetOrCreateBloomFilter(sigma);
            byte bloomAlpha = (byte)Math.Clamp(
                MathF.Round(Math.Clamp(_currentBloomStrength, 0f, 1f) * byte.MaxValue),
                0,
                byte.MaxValue);

            _bloomLayerPaint.ImageFilter = bloomFilter;
            _bloomLayerPaint.Color = SKColors.White.WithAlpha(bloomAlpha);
            canvas.SaveLayer(bounds, _bloomLayerPaint);

            canvas.Save();
            canvas.Translate(centreX, centreY);
            canvas.Scale(unit);
            DrawSlotPrimitives(
                canvas,
                currentSlot,
                minStroke,
                includeTrail: true,
                includeGlow: true,
                includeFront: false,
                useTrailGainOnGlow: true,
                alphaScale: 1f);
            canvas.Restore();

            canvas.Restore();
            _bloomLayerPaint.ImageFilter = null;
        }

        // Pass 3: Crisp foreground primitives at full opacity.
        canvas.Save();
        canvas.Translate(centreX, centreY);
        canvas.Scale(unit);
        DrawSlotPrimitives(
            canvas,
            currentSlot,
            minStroke,
            includeTrail: false,
            includeGlow: true,
            includeFront: true,
            useTrailGainOnGlow: false,
            alphaScale: 1f);
        canvas.Restore();

        // Pass 4: Analytical GPU SDF edge fade so outer margins melt cleanly into the stage.
        ApplyEdgeFade(canvas, bounds, width, height);

        canvas.Restore();
        canvas.Restore();
    }

    private void DrawSlotPrimitives(
        SKCanvas canvas,
        TrailSlot slot,
        float minStroke,
        bool includeTrail,
        bool includeGlow,
        bool includeFront,
        bool useTrailGainOnGlow,
        float alphaScale)
    {
        EnsureArcMeshesBuilt(slot, minStroke);

        if (includeTrail)
        {
            _primitiveDrawer.DrawCachedVertices(canvas, slot.TrailArcMeshes, alphaScale);
        }

        if (includeGlow)
        {
            float glowAlpha = (useTrailGainOnGlow ? slot.NonPathDrawList.TrailGain : 1f) * alphaScale;
            _primitiveDrawer.DrawCachedVertices(canvas, slot.GlowArcMeshes, glowAlpha);
        }

        if (slot.NonPathDrawList.Items.Length > 0)
        {
            _primitiveDrawer.DrawPrimitivesInSceneSpace(
                canvas,
                slot.NonPathDrawList,
                minStroke,
                includeTrail,
                includeGlow,
                includeFront,
                useTrailGainOnGlow,
                isLinearF16: false,
                alphaScale);
        }

        List<CachedPathEntry> paths = slot.CachedPaths;
        for (int i = 0; i < paths.Count; i++)
        {
            CachedPathEntry entry = paths[i];
            bool include = entry.Layer switch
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

            float baseGain = useTrailGainOnGlow && entry.Layer == VisualizerLayer.Glow
                ? slot.NonPathDrawList.TrailGain
                : 1f;
            _primitiveDrawer.DrawCachedPath(
                canvas,
                entry.Path,
                entry.Fill,
                entry.ColorA,
                slot.NonPathDrawList.RampLow,
                slot.NonPathDrawList.RampMid,
                slot.NonPathDrawList.RampHot,
                entry.Size,
                entry.IsRoundJoin,
                baseGain,
                alphaScale,
                minStroke);
        }

        if (includeFront)
        {
            _primitiveDrawer.DrawCachedVertices(canvas, slot.FrontArcMeshes, alphaScale);
        }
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

    private static int GetHistoryDepth(VisualizerTier tier, int primitiveCount)
    {
        if (primitiveCount <= SIMPLE_SCENE_PRIMITIVE_THRESHOLD)
        {
            return tier switch
            {
                VisualizerTier.High => SIMPLE_HIGH_HISTORY_DEPTH,
                VisualizerTier.Medium => SIMPLE_MEDIUM_HISTORY_DEPTH,
                _ => SIMPLE_LOW_HISTORY_DEPTH,
            };
        }

        return tier switch
        {
            VisualizerTier.High => COMPLEX_HIGH_HISTORY_DEPTH,
            VisualizerTier.Medium => COMPLEX_MEDIUM_HISTORY_DEPTH,
            _ => COMPLEX_LOW_HISTORY_DEPTH,
        };
    }

    private void ClearTrailSlots()
    {
        for (int i = 0; i < MAX_TRAIL_HISTORY; i++)
        {
            ClearSlot(_slots[i]);
        }

        _latestSlotIndex = -1;
    }

    private static void ClearSlot(TrailSlot slot)
    {
        slot.Active = false;
        slot.ArcMeshesBuilt = false;
        slot.NonPathDrawList.Clear();
        slot.PendingArcPrimitives.Clear();
        DisposeVerticesList(slot.TrailArcMeshes);
        DisposeVerticesList(slot.GlowArcMeshes);
        DisposeVerticesList(slot.FrontArcMeshes);

        for (int i = 0; i < slot.CachedPaths.Count; i++)
        {
            slot.CachedPaths[i].Path.Dispose();
        }

        slot.CachedPaths.Clear();
    }

    private static void DisposeVerticesList(List<SKVertices> meshes)
    {
        for (int i = 0; i < meshes.Count; i++)
        {
            meshes[i].Dispose();
        }

        meshes.Clear();
    }

    private void EnsureArcMeshesBuilt(TrailSlot slot, float minStroke)
    {
        if (slot.ArcMeshesBuilt)
        {
            return;
        }

        slot.ArcMeshesBuilt = true;
        if (slot.PendingArcPrimitives.Count == 0)
        {
            return;
        }

        BuildLayerArcMesh(slot.PendingArcPrimitives, VisualizerLayer.Trail, minStroke, slot.TrailArcMeshes);
        BuildLayerArcMesh(slot.PendingArcPrimitives, VisualizerLayer.Glow, minStroke, slot.GlowArcMeshes);
        BuildLayerArcMesh(slot.PendingArcPrimitives, VisualizerLayer.Front, minStroke, slot.FrontArcMeshes);
        slot.PendingArcPrimitives.Clear();
    }

    private void BuildLayerArcMesh(
        List<VisualizerPrimitive> primitives,
        VisualizerLayer layer,
        float minStroke,
        List<SKVertices> destination)
    {
        _arcMeshBuilder.Begin();
        for (int i = 0; i < primitives.Count; i++)
        {
            VisualizerPrimitive primitive = primitives[i];
            if (primitive.Layer != layer)
            {
                continue;
            }

            _arcMeshBuilder.AppendArc(in primitive, minStroke, baseGain: 1f, alphaScale: 1f, destination);
        }

        _arcMeshBuilder.End(destination);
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
                    ClearSlot(slot);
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
        ClearSlot(newest);
        CaptureFrameIntoSlot(source, newest);
        newest.Matrix = SKMatrix.Identity;
        newest.Alpha = 1f;
        newest.Sequence = _latestSlotIndex >= 0 ? _slots[_latestSlotIndex].Sequence + 1 : 1;
        newest.Active = true;
        _latestSlotIndex = targetIndex;
    }

    private static void CaptureFrameIntoSlot(VisualizerDrawList source, TrailSlot destination)
    {
        VisualizerDrawList nonPath = destination.NonPathDrawList;
        nonPath.Feedback = source.Feedback;
        nonPath.RampLow = source.RampLow;
        nonPath.RampMid = source.RampMid;
        nonPath.RampHot = source.RampHot;
        nonPath.TrailGain = source.TrailGain;
        nonPath.BloomStrength = source.BloomStrength;

        destination.ArcMeshesBuilt = false;
        ReadOnlySpan<VisualizerPrimitive> items = source.Items;
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly VisualizerPrimitive primitive = ref items[i];
            if (primitive.Shape == VisualizerShape.Arc && primitive.Fill == VisualizerFill.Solid)
            {
                destination.PendingArcPrimitives.Add(primitive);
            }
            else if (primitive.Shape == VisualizerShape.Arc)
            {
                SKPath arcPath = new();
                SkiaPrimitiveDrawer.BuildArcsInto(arcPath, in primitive);
                destination.CachedPaths.Add(new CachedPathEntry(
                    arcPath,
                    primitive.Fill,
                    primitive.Layer,
                    primitive.ColorA,
                    primitive.Size,
                    IsRoundJoin: false));
            }
            else if (primitive.Shape == VisualizerShape.Path)
            {
                if (primitive.PointCount < 2)
                {
                    continue;
                }

                SKPath smoothPath = new();
                SkiaPrimitiveDrawer.BuildSmoothPathInto(
                    smoothPath,
                    source,
                    primitive.PointStart,
                    primitive.PointCount,
                    primitive.IsClosed);
                destination.CachedPaths.Add(new CachedPathEntry(
                    smoothPath,
                    primitive.Fill,
                    primitive.Layer,
                    primitive.ColorA,
                    primitive.Size,
                    IsRoundJoin: true));
            }
            else
            {
                nonPath.Add(in primitive);
            }
        }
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

        // Insertion sort by ascending Sequence (oldest first) over at most 23 entries.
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

    private readonly record struct CachedPathEntry(
        SKPath Path,
        VisualizerFill Fill,
        VisualizerLayer Layer,
        uint ColorA,
        float Size,
        bool IsRoundJoin);

    private sealed class TrailSlot
    {
        public readonly VisualizerDrawList NonPathDrawList = new();
        public readonly List<VisualizerPrimitive> PendingArcPrimitives = new();
        public readonly List<SKVertices> TrailArcMeshes = new();
        public readonly List<SKVertices> GlowArcMeshes = new();
        public readonly List<SKVertices> FrontArcMeshes = new();
        public readonly List<CachedPathEntry> CachedPaths = new();
        public SKMatrix Matrix = SKMatrix.Identity;
        public float Alpha;
        public long Sequence;
        public bool Active;
        public bool ArcMeshesBuilt;
    }
}
#endif
