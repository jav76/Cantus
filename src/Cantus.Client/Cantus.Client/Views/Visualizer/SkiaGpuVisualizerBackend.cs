#if HAS_UNO && !__WASM__
using System;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Cantus.Client.Views;

/// <summary>
/// Renders <see cref="VisualizerDrawList"/> frames into a pooled GPU (or fallback CPU)
/// Skia surface chain using precompiled SkSL shaders, batched vertex geometry, and
/// Dual-Kawase bloom. All Skia surface and shader work runs exclusively on the active
/// render thread inside <see cref="SKDrawable.OnDraw"/>.
/// </summary>
internal sealed class SkiaGpuVisualizerBackend : IVisualizerRenderBackend
{
    private const float EDGE_MARGIN_FRACTION = 0.10f;
    private const float EDGE_BLUR_DIVISOR = 3f;
    private const float BLOOM_SCALE = 0.5f;
    private const float BLOOM_SIGMA = 5f;
    private const float BLOOM_THRESHOLD = 0.25f;
    private const float BLOOM_KNEE = 0.15f;
    private const float BASE_MIN_PHYSICAL_PX = 1.25f;
    private const float SRGB_LINEAR_THRESHOLD = 0.04045f;
    private const float SRGB_LINEAR_SCALE = 12.92f;
    private const float SRGB_GAMMA_OFFSET = 0.055f;
    private const float SRGB_GAMMA_SCALE = 1.055f;
    private const float SRGB_GAMMA_EXPONENT = 2.4f;
    private const int MATRIX_FLOAT_COUNT = 9;
    private const int COLOR_MATRIX_SIZE = 20;
    private const int MATRIX_RED_SCALE = 0;
    private const int MATRIX_GREEN_SCALE = 6;
    private const int MATRIX_BLUE_SCALE = 12;
    private const int MATRIX_ALPHA_SCALE = 18;
    private const int MATRIX_ALPHA_BIAS = 19;
    private const int MIN_SURFACE_SIZE = 16;
    private const int PROBE_SURFACE_SIZE = 4;
    private const int MAX_CONSECUTIVE_GPU_FAILURES = 2;

    private static readonly ILogger<SkiaGpuVisualizerBackend> _logger =
        ClientLoggingManager.CreateLogger<SkiaGpuVisualizerBackend>();
    private static readonly SKSamplingOptions LINEAR_SAMPLING = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly SKSamplingOptions NEAREST_SAMPLING = new(SKFilterMode.Nearest, SKMipmapMode.None);
    private static readonly SKColorSpace LINEAR_COLOR_SPACE = SKColorSpace.CreateSrgbLinear();

    private readonly VisualizerShaders _shaders = VisualizerShaders.Instance;
    private readonly SkiaPrimitiveDrawer _primitiveDrawer = new();
    private readonly SKPaint _shaderFillPaint = new() { BlendMode = SKBlendMode.Src };
    private readonly SKPaint _feedbackPaint = new();
    private readonly SKPaint _copyPaint = new() { BlendMode = SKBlendMode.Src };
    private readonly SKPaint _maskPaint = new() { BlendMode = SKBlendMode.DstIn };
    private readonly SKPaint _bloomBlurPaint = new();
    private readonly SKPaint _bloomAddPaint = new() { BlendMode = SKBlendMode.Plus };
    private readonly float[] _invMatrixColMajor = new float[MATRIX_FLOAT_COUNT];
    private readonly float[] _fadeMatrix = new float[COLOR_MATRIX_SIZE];

    private readonly SKRuntimeEffectUniforms? _feedbackUniforms;
    private readonly SKRuntimeEffectChildren? _feedbackChildren;
    private readonly SKRuntimeEffectUniforms? _kawaseDownUniforms;
    private readonly SKRuntimeEffectChildren? _kawaseDownChildren;
    private readonly SKRuntimeEffectUniforms? _kawaseUpUniforms;
    private readonly SKRuntimeEffectChildren? _kawaseUpChildren;
    private readonly SKRuntimeEffectUniforms? _compositeUniforms;
    private readonly SKRuntimeEffectChildren? _compositeChildren;

    private readonly object _capabilityLock = new();
    private VisualizerGpuCapabilities _reportedCapabilities = VisualizerGpuCapabilities.Unknown;
    private VisualizerGpuCapabilities _pendingCapabilities = VisualizerGpuCapabilities.Unknown;
    private bool _hasPendingCapabilities;

    private SKSurface? _a;
    private SKSurface? _b;
    private SKSurface? _present;
    private SKSurface? _bloomHalf;
    private SKSurface? _bloomQuarter;
    private SKImage? _cpuEdgeMask;
    private SKImage? _presentImage;

    private nint _contextHandle;
    private bool _contextSupportsF16;
    private int _contextMaxTextureSize = VisualizerGpuCapabilities.DEFAULT_SOFTWARE_MAX_TEXTURE_SIZE;
    private int _contextMaxSamples = 1;
    private bool _isGpuSurface;
    private bool _isSurfaceLinearF16;
    private int _surfaceSampleCount = 1;
    private int _width;
    private int _height;
    private int _bloomHalfWidth;
    private int _bloomHalfHeight;
    private int _bloomQuarterWidth;
    private int _bloomQuarterHeight;
    private int _consecutiveGpuFailures;
    private bool _gpuAllocationFailed;
    private bool _isASource;
    private bool _needsClearAfterAllocate;
    private bool _disposed;

    public SkiaGpuVisualizerBackend()
    {
        if (_shaders.FeedbackWarp is SKRuntimeEffect feedbackWarp)
        {
            _feedbackUniforms = new SKRuntimeEffectUniforms(feedbackWarp);
            _feedbackChildren = new SKRuntimeEffectChildren(feedbackWarp);
        }

        if (_shaders.KawaseDown is SKRuntimeEffect kawaseDown)
        {
            _kawaseDownUniforms = new SKRuntimeEffectUniforms(kawaseDown);
            _kawaseDownChildren = new SKRuntimeEffectChildren(kawaseDown);
        }

        if (_shaders.KawaseUp is SKRuntimeEffect kawaseUp)
        {
            _kawaseUpUniforms = new SKRuntimeEffectUniforms(kawaseUp);
            _kawaseUpChildren = new SKRuntimeEffectChildren(kawaseUp);
        }

        if (_shaders.CompositeEdge is SKRuntimeEffect compositeEdge)
        {
            _compositeUniforms = new SKRuntimeEffectUniforms(compositeEdge);
            _compositeChildren = new SKRuntimeEffectChildren(compositeEdge);
        }
    }

    public bool HasContent => _presentImage is not null;

    public bool IsGpuActive => _isGpuSurface;

    public bool TryConsumeCapabilities(out VisualizerGpuCapabilities capabilities)
    {
        lock (_capabilityLock)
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
    }

    public void Render(
        SKCanvas liveCanvas,
        VisualizerDrawList drawList,
        VisualizerQuality quality,
        bool isResting,
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback,
        bool resetTrail,
        float logicalWidth,
        float logicalHeight)
    {
        if (_disposed)
        {
            return;
        }

        GRRecordingContext? gr = liveCanvas.Context;
        if (!EnsureSurfaces(gr, quality, renderMode, forceSoftwareFallback))
        {
            return;
        }

        if (isResting)
        {
            ClearSurfaces();
            return;
        }

        if (resetTrail || _needsClearAfterAllocate)
        {
            _a?.Canvas.Clear(SKColors.Transparent);
            _b?.Canvas.Clear(SKColors.Transparent);
            _needsClearAfterAllocate = false;
        }

        SKSurface source = _isASource ? _a! : _b!;
        SKSurface target = _isASource ? _b! : _a!;
        _isASource = !_isASource;

        float unit = Math.Min(_width, _height) / 2f;
        float centreX = _width / 2f;
        float centreY = _height / 2f;
        float minStroke = (BASE_MIN_PHYSICAL_PX * (float)quality.DpiScale) / Math.Max(1f, unit);

        DrawFeedback(source, target.Canvas, drawList.Feedback, unit, centreX, centreY);
        _primitiveDrawer.DrawPrimitives(
            target.Canvas,
            drawList,
            unit,
            centreX,
            centreY,
            minStroke,
            isTrail: true,
            _isSurfaceLinearF16);

        using SKImage trailImage = target.Snapshot();
        using SKImage? bloomImage = quality.HasBloom && drawList.BloomStrength > 0f
            ? RenderBloom(trailImage, quality.BloomPasses)
            : null;

        // Source is no longer needed for this frame's feedback, so reuse it for the combined full-res scene.
        SKCanvas sceneCanvas = source.Canvas;
        sceneCanvas.DrawImage(trailImage, 0, 0, _copyPaint);
        _primitiveDrawer.DrawPrimitives(
            sceneCanvas,
            drawList,
            unit,
            centreX,
            centreY,
            minStroke,
            isTrail: false,
            _isSurfaceLinearF16);

        using SKImage sceneImage = source.Snapshot();
        CompositeFinal(sceneImage, bloomImage, drawList.BloomStrength);

        _presentImage?.Dispose();
        _presentImage = _present!.Snapshot();

        BlitCurrent(liveCanvas, quality.UseNearestUpscale, logicalWidth, logicalHeight);
    }

    public void BlitCurrent(
        SKCanvas liveCanvas,
        bool useNearestUpscale,
        float logicalWidth,
        float logicalHeight)
    {
        if (_disposed || _presentImage is null)
        {
            return;
        }

        float targetWidth = logicalWidth > 0f ? logicalWidth : _width;
        float targetHeight = logicalHeight > 0f ? logicalHeight : _height;
        SKSamplingOptions sampling = useNearestUpscale ? NEAREST_SAMPLING : LINEAR_SAMPLING;
        liveCanvas.DrawImage(_presentImage, new SKRect(0f, 0f, targetWidth, targetHeight), sampling, null);
    }

    public void Clear()
    {
        ClearSurfaces();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeSurfaces();
        _primitiveDrawer.Dispose();
        _feedbackUniforms?.Dispose();
        _feedbackChildren?.Dispose();
        _kawaseDownUniforms?.Dispose();
        _kawaseDownChildren?.Dispose();
        _kawaseUpUniforms?.Dispose();
        _kawaseUpChildren?.Dispose();
        _compositeUniforms?.Dispose();
        _compositeChildren?.Dispose();
        _shaderFillPaint.Dispose();
        _feedbackPaint.Dispose();
        _copyPaint.Dispose();
        _maskPaint.Dispose();
        _bloomBlurPaint.Dispose();
        _bloomAddPaint.Dispose();
    }

    private void ClearSurfaces()
    {
        _a?.Canvas.Clear(SKColors.Transparent);
        _b?.Canvas.Clear(SKColors.Transparent);
        _present?.Canvas.Clear(SKColors.Transparent);
        _presentImage?.Dispose();
        _presentImage = null;
    }

    private bool EnsureSurfaces(
        GRRecordingContext? gr,
        VisualizerQuality quality,
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback)
    {
        bool hasLiveGpu = gr is not null && !gr.IsAbandoned;
        if (hasLiveGpu && gr!.Handle != _contextHandle)
        {
            OnContextChanged(gr);
        }
        else if (!hasLiveGpu && _contextHandle != 0)
        {
            DisposeSurfaces();
            _contextHandle = 0;
            _isGpuSurface = false;
        }

        bool wantHardware = renderMode != VisualizerRenderMode.Software
            && !forceSoftwareFallback
            && !_gpuAllocationFailed;
        bool useGpu = wantHardware && hasLiveGpu;

        if (!useGpu)
        {
            PublishSoftwareCapabilities(gr, renderMode, forceSoftwareFallback);
        }
        else
        {
            PublishGpuCapabilities(gr!);
        }

        int targetWidth = Math.Max(MIN_SURFACE_SIZE, quality.Width);
        int targetHeight = Math.Max(MIN_SURFACE_SIZE, quality.Height);
        bool targetLinearF16 = useGpu && quality.UsesLinearF16 && _contextSupportsF16;
        int targetSamples = useGpu && quality.SampleCount > 1
            ? Math.Min(quality.SampleCount, _contextMaxSamples)
            : 1;

        if (_a is not null
            && _isGpuSurface == useGpu
            && _width == targetWidth
            && _height == targetHeight
            && _isSurfaceLinearF16 == targetLinearF16
            && _surfaceSampleCount == targetSamples)
        {
            return true;
        }

        DisposeSurfaces();
        _width = targetWidth;
        _height = targetHeight;
        _bloomHalfWidth = Math.Max(1, targetWidth / 2);
        _bloomHalfHeight = Math.Max(1, targetHeight / 2);
        _bloomQuarterWidth = Math.Max(1, targetWidth / 4);
        _bloomQuarterHeight = Math.Max(1, targetHeight / 4);

        if (useGpu && TryAllocateGpuPool(gr!, targetWidth, targetHeight, targetLinearF16, targetSamples))
        {
            _isGpuSurface = true;
            _isSurfaceLinearF16 = targetLinearF16;
            _surfaceSampleCount = targetSamples;
            _consecutiveGpuFailures = 0;
            _needsClearAfterAllocate = true;
            return true;
        }

        if (useGpu)
        {
            DisposeSurfaces();
            _consecutiveGpuFailures++;
            _logger.LogWarning(
                "GPU surface allocation failed ({FailureCount}/{MaxFailures}) for {Width}x{Height}",
                _consecutiveGpuFailures,
                MAX_CONSECUTIVE_GPU_FAILURES,
                targetWidth,
                targetHeight);
            if (_consecutiveGpuFailures >= MAX_CONSECUTIVE_GPU_FAILURES)
            {
                _gpuAllocationFailed = true;
            }

            PublishSoftwareCapabilities(gr, renderMode, forceSoftwareFallback);
        }

        return AllocateCpuPool(targetWidth, targetHeight);
    }

    private void OnContextChanged(GRRecordingContext gr)
    {
        DisposeSurfaces();
        _primitiveDrawer.InvalidateSweepCache();
        _contextHandle = gr.Handle;
        _isGpuSurface = false;
        _gpuAllocationFailed = false;
        _consecutiveGpuFailures = 0;

        int maxRt = gr.MaxRenderTargetSize;
        int maxTex = gr.MaxTextureSize;
        _contextMaxTextureSize = maxRt > 0 && maxTex > 0
            ? Math.Min(maxRt, maxTex)
            : maxRt > 0
                ? maxRt
                : maxTex > 0
                    ? maxTex
                    : VisualizerGpuCapabilities.DEFAULT_SOFTWARE_MAX_TEXTURE_SIZE;

        _contextSupportsF16 = ProbeFloat16Support(gr);
        SKColorType colorType = _contextSupportsF16 ? SKColorType.RgbaF16 : SKColorType.Rgba8888;
        _contextMaxSamples = Math.Max(1, gr.GetMaxSurfaceSampleCount(colorType));

        _logger.LogInformation(
            "Visualizer GPU context acquired: {Backend}, max texture {MaxTextureSize}, max MSAA {MaxSamples}, F16 {SupportsF16}",
            gr.Backend,
            _contextMaxTextureSize,
            _contextMaxSamples,
            _contextSupportsF16);
    }

    private static bool ProbeFloat16Support(GRRecordingContext gr)
    {
        if (gr.GetMaxSurfaceSampleCount(SKColorType.RgbaF16) <= 0)
        {
            return false;
        }

        SKImageInfo probeInfo = new(
            PROBE_SURFACE_SIZE,
            PROBE_SURFACE_SIZE,
            SKColorType.RgbaF16,
            SKAlphaType.Premul,
            LINEAR_COLOR_SPACE);
        using SKSurface? probe = SKSurface.Create(gr, true, probeInfo, 0, GRSurfaceOrigin.BottomLeft);
        return probe is not null;
    }

    private bool TryAllocateGpuPool(
        GRRecordingContext gr,
        int width,
        int height,
        bool linearF16,
        int sampleCount)
    {
        SKColorType offscreenType = linearF16 ? SKColorType.RgbaF16 : SKColorType.Rgba8888;
        SKColorSpace? offscreenSpace = linearF16 ? LINEAR_COLOR_SPACE : null;
        SKImageInfo offscreenInfo = new(width, height, offscreenType, SKAlphaType.Premul, offscreenSpace);
        SKImageInfo presentInfo = new(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        SKImageInfo halfInfo = new(
            _bloomHalfWidth,
            _bloomHalfHeight,
            offscreenType,
            SKAlphaType.Premul,
            offscreenSpace);
        SKImageInfo quarterInfo = new(
            _bloomQuarterWidth,
            _bloomQuarterHeight,
            offscreenType,
            SKAlphaType.Premul,
            offscreenSpace);

        int msaaSamples = sampleCount > 1 ? sampleCount : 0;
        _a = SKSurface.Create(gr, true, offscreenInfo, msaaSamples, GRSurfaceOrigin.BottomLeft);
        if (_a is null && msaaSamples > 0)
        {
            msaaSamples = 0;
            _a = SKSurface.Create(gr, true, offscreenInfo, 0, GRSurfaceOrigin.BottomLeft);
        }

        _b = SKSurface.Create(gr, true, offscreenInfo, msaaSamples, GRSurfaceOrigin.BottomLeft);
        _present = SKSurface.Create(gr, true, presentInfo, 0, GRSurfaceOrigin.BottomLeft);
        _bloomHalf = SKSurface.Create(gr, true, halfInfo, 0, GRSurfaceOrigin.BottomLeft);
        _bloomQuarter = SKSurface.Create(gr, true, quarterInfo, 0, GRSurfaceOrigin.BottomLeft);

        if (_a is null || _b is null || _present is null || _bloomHalf is null || _bloomQuarter is null)
        {
            return false;
        }

        if (_shaders.CompositeEdge is null)
        {
            _cpuEdgeMask = BuildEdgeMask(presentInfo);
        }

        return true;
    }

    private bool AllocateCpuPool(int width, int height)
    {
        SKImageInfo info = new(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        SKImageInfo halfInfo = new(_bloomHalfWidth, _bloomHalfHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        SKImageInfo quarterInfo = new(_bloomQuarterWidth, _bloomQuarterHeight, SKColorType.Rgba8888, SKAlphaType.Premul);

        _a = SKSurface.Create(info);
        _b = SKSurface.Create(info);
        _present = SKSurface.Create(info);
        _bloomHalf = SKSurface.Create(halfInfo);
        _bloomQuarter = SKSurface.Create(quarterInfo);
        _isGpuSurface = false;
        _isSurfaceLinearF16 = false;
        _surfaceSampleCount = 1;
        _needsClearAfterAllocate = true;

        if (_a is null || _b is null || _present is null || _bloomHalf is null || _bloomQuarter is null)
        {
            DisposeSurfaces();
            return false;
        }

        if (_shaders.CompositeEdge is null)
        {
            _cpuEdgeMask = BuildEdgeMask(info);
        }

        return true;
    }

    private void PublishGpuCapabilities(GRRecordingContext gr)
    {
        VisualizerBackendKind backend = gr.Backend switch
        {
            GRBackend.OpenGL => VisualizerBackendKind.SkiaOpenGL,
            GRBackend.Metal => VisualizerBackendKind.SkiaMetal,
            GRBackend.Direct3D => VisualizerBackendKind.SkiaDirect3D,
            _ => VisualizerBackendKind.SkiaOpenGL,
        };

        VisualizerGpuCapabilities next = new(
            backend,
            IsHardwareAccelerated: true,
            _contextMaxTextureSize,
            _contextMaxSamples,
            _contextSupportsF16,
            gr.Backend.ToString(),
            FallbackReason: string.Empty);
        QueueCapabilitiesIfChanged(next);
    }

    private void PublishSoftwareCapabilities(
        GRRecordingContext? gr,
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback)
    {
        string reason;
        if (renderMode == VisualizerRenderMode.Software)
        {
            reason = string.Empty;
        }
        else if (forceSoftwareFallback)
        {
            reason = "GPU frame budget exceeded";
        }
        else if (_gpuAllocationFailed)
        {
            reason = "GPU surface allocation failed";
        }
        else if (gr is null)
        {
            reason = "No host GPU context";
        }
        else if (gr.IsAbandoned)
        {
            reason = "GPU context abandoned";
        }
        else
        {
            reason = "Software fallback";
        }

        VisualizerGpuCapabilities next = VisualizerGpuCapabilities.Software(
            VisualizerBackendKind.SkiaSoftware,
            deviceName: "Skia CPU",
            fallbackReason: reason);
        QueueCapabilitiesIfChanged(next);
    }

    private void QueueCapabilitiesIfChanged(VisualizerGpuCapabilities next)
    {
        lock (_capabilityLock)
        {
            if (_reportedCapabilities == next)
            {
                return;
            }

            _reportedCapabilities = next;
            _pendingCapabilities = next;
            _hasPendingCapabilities = true;
        }
    }

    private void DisposeSurfaces()
    {
        _a?.Dispose();
        _b?.Dispose();
        _present?.Dispose();
        _bloomHalf?.Dispose();
        _bloomQuarter?.Dispose();
        _cpuEdgeMask?.Dispose();
        _presentImage?.Dispose();
        _a = null;
        _b = null;
        _present = null;
        _bloomHalf = null;
        _bloomQuarter = null;
        _cpuEdgeMask = null;
        _presentImage = null;
    }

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
        SKCanvas targetCanvas,
        FeedbackTransform feedback,
        float unit,
        float centreX,
        float centreY)
    {
        using SKImage previous = source.Snapshot();
        float pivotX = centreX + (feedback.PivotX * unit);
        float pivotY = centreY + (feedback.PivotY * unit);

        SKMatrix forward = SKMatrix.CreateIdentity();
        forward = SKMatrix.Concat(
            forward,
            SKMatrix.CreateTranslation(feedback.TranslateX * unit, feedback.TranslateY * unit));
        forward = SKMatrix.Concat(forward, SKMatrix.CreateTranslation(pivotX, pivotY));
        forward = SKMatrix.Concat(forward, SKMatrix.CreateRotation(feedback.Rotation));
        forward = SKMatrix.Concat(forward, SKMatrix.CreateScale(feedback.ScaleX, feedback.ScaleY));
        forward = SKMatrix.Concat(forward, SKMatrix.CreateTranslation(-pivotX, -pivotY));

        if (_shaders.FeedbackWarp is SKRuntimeEffect feedbackEffect
            && _feedbackUniforms is not null
            && _feedbackChildren is not null
            && forward.TryInvert(out SKMatrix invMatrix))
        {
            using SKShader trailShader = previous.ToShader(
                SKShaderTileMode.Decal,
                SKShaderTileMode.Decal,
                LINEAR_SAMPLING);
            _invMatrixColMajor[0] = invMatrix.ScaleX;
            _invMatrixColMajor[1] = invMatrix.SkewY;
            _invMatrixColMajor[2] = invMatrix.Persp0;
            _invMatrixColMajor[3] = invMatrix.SkewX;
            _invMatrixColMajor[4] = invMatrix.ScaleY;
            _invMatrixColMajor[5] = invMatrix.Persp1;
            _invMatrixColMajor[6] = invMatrix.TransX;
            _invMatrixColMajor[7] = invMatrix.TransY;
            _invMatrixColMajor[8] = invMatrix.Persp2;

            _feedbackUniforms["uInvMatrix"] = _invMatrixColMajor;
            _feedbackUniforms["uRetain"] = feedback.Retain;
            _feedbackUniforms["uFloorFade"] = feedback.FloorFade;
            _feedbackChildren["uTrail"] = trailShader;

            using SKShader warpShader = feedbackEffect.ToShader(_feedbackUniforms, _feedbackChildren);
            _feedbackChildren.Reset();
            _shaderFillPaint.Shader = warpShader;
            targetCanvas.DrawRect(0f, 0f, _width, _height, _shaderFillPaint);
            _shaderFillPaint.Shader = null;
            return;
        }

        targetCanvas.Clear(SKColors.Transparent);
        targetCanvas.Save();
        targetCanvas.SetMatrix(SKMatrix.Concat(targetCanvas.TotalMatrix, forward));
        Array.Clear(_fadeMatrix);
        _fadeMatrix[MATRIX_RED_SCALE] = 1f;
        _fadeMatrix[MATRIX_GREEN_SCALE] = 1f;
        _fadeMatrix[MATRIX_BLUE_SCALE] = 1f;
        _fadeMatrix[MATRIX_ALPHA_SCALE] = feedback.Retain;
        _fadeMatrix[MATRIX_ALPHA_BIAS] = -feedback.FloorFade;
        using (SKColorFilter fade = SKColorFilter.CreateColorMatrix(_fadeMatrix))
        {
            _feedbackPaint.ColorFilter = fade;
            targetCanvas.DrawImage(previous, 0f, 0f, LINEAR_SAMPLING, _feedbackPaint);
            _feedbackPaint.ColorFilter = null;
        }

        targetCanvas.Restore();
    }

    private SKImage? RenderBloom(SKImage trailImage, int bloomPasses)
    {
        if (_bloomHalf is null)
        {
            return null;
        }

        if (_shaders.KawaseDown is SKRuntimeEffect downEffect
            && _kawaseDownUniforms is not null
            && _kawaseDownChildren is not null)
        {
            using (SKShader trailShader = trailImage.ToShader(
                SKShaderTileMode.Clamp,
                SKShaderTileMode.Clamp,
                LINEAR_SAMPLING))
            {
                _kawaseDownUniforms["uSrcScale"] = new SKPoint(
                    (float)_width / _bloomHalfWidth,
                    (float)_height / _bloomHalfHeight);
                _kawaseDownUniforms["uOffset"] = new SKPoint(1f, 1f);
                _kawaseDownUniforms["uThreshold"] = BLOOM_THRESHOLD;
                _kawaseDownUniforms["uKnee"] = BLOOM_KNEE;
                _kawaseDownChildren["uTex"] = trailShader;

                using SKShader pass1Shader = downEffect.ToShader(_kawaseDownUniforms, _kawaseDownChildren);
                _kawaseDownChildren.Reset();
                _shaderFillPaint.Shader = pass1Shader;
                _bloomHalf.Canvas.DrawRect(0f, 0f, _bloomHalfWidth, _bloomHalfHeight, _shaderFillPaint);
                _shaderFillPaint.Shader = null;
            }

            if (bloomPasses >= 2
                && _bloomQuarter is not null
                && _shaders.KawaseUp is SKRuntimeEffect upEffect
                && _kawaseUpUniforms is not null
                && _kawaseUpChildren is not null)
            {
                using (SKImage halfSnapshot = _bloomHalf.Snapshot())
                using (SKShader halfShader = halfSnapshot.ToShader(
                    SKShaderTileMode.Clamp,
                    SKShaderTileMode.Clamp,
                    LINEAR_SAMPLING))
                {
                    _kawaseDownUniforms["uSrcScale"] = new SKPoint(
                        (float)_bloomHalfWidth / _bloomQuarterWidth,
                        (float)_bloomHalfHeight / _bloomQuarterHeight);
                    _kawaseDownUniforms["uOffset"] = new SKPoint(1f, 1f);
                    _kawaseDownUniforms["uThreshold"] = 0f;
                    _kawaseDownUniforms["uKnee"] = 0f;
                    _kawaseDownChildren["uTex"] = halfShader;

                    using SKShader pass2Shader = downEffect.ToShader(_kawaseDownUniforms, _kawaseDownChildren);
                    _kawaseDownChildren.Reset();
                    _shaderFillPaint.Shader = pass2Shader;
                    _bloomQuarter.Canvas.DrawRect(0f, 0f, _bloomQuarterWidth, _bloomQuarterHeight, _shaderFillPaint);
                    _shaderFillPaint.Shader = null;
                }

                using (SKImage quarterSnapshot = _bloomQuarter.Snapshot())
                using (SKShader quarterShader = quarterSnapshot.ToShader(
                    SKShaderTileMode.Clamp,
                    SKShaderTileMode.Clamp,
                    LINEAR_SAMPLING))
                {
                    _kawaseUpUniforms["uSrcScale"] = new SKPoint(
                        (float)_bloomQuarterWidth / _bloomHalfWidth,
                        (float)_bloomQuarterHeight / _bloomHalfHeight);
                    _kawaseUpUniforms["uOffset"] = new SKPoint(1f, 1f);
                    _kawaseUpChildren["uTex"] = quarterShader;

                    using SKShader upShader = upEffect.ToShader(_kawaseUpUniforms, _kawaseUpChildren);
                    _kawaseUpChildren.Reset();
                    _shaderFillPaint.Shader = upShader;
                    _bloomHalf.Canvas.DrawRect(0f, 0f, _bloomHalfWidth, _bloomHalfHeight, _shaderFillPaint);
                    _shaderFillPaint.Shader = null;
                }
            }

            return _bloomHalf.Snapshot();
        }

        SKCanvas half = _bloomHalf.Canvas;
        half.Clear(SKColors.Transparent);
        half.Save();
        half.Scale(BLOOM_SCALE);
        using (SKImageFilter blur = SKImageFilter.CreateBlur(BLOOM_SIGMA, BLOOM_SIGMA))
        {
            _bloomBlurPaint.ImageFilter = blur;
            half.DrawImage(trailImage, 0f, 0f, LINEAR_SAMPLING, _bloomBlurPaint);
            _bloomBlurPaint.ImageFilter = null;
        }

        half.Restore();
        return _bloomHalf.Snapshot();
    }

    private void CompositeFinal(SKImage sceneImage, SKImage? bloomImage, float bloomStrength)
    {
        SKCanvas presentCanvas = _present!.Canvas;
        if (_shaders.CompositeEdge is SKRuntimeEffect compositeEffect
            && _compositeUniforms is not null
            && _compositeChildren is not null)
        {
            using SKShader sceneShader = sceneImage.ToShader(
                SKShaderTileMode.Clamp,
                SKShaderTileMode.Clamp,
                LINEAR_SAMPLING);
            using SKShader? bloomShader = bloomImage?.ToShader(
                SKShaderTileMode.Clamp,
                SKShaderTileMode.Clamp,
                LINEAR_SAMPLING,
                SKMatrix.CreateScale((float)_width / _bloomHalfWidth, (float)_height / _bloomHalfHeight));

            _compositeUniforms["uBloomStrength"] = bloomShader is not null ? Math.Clamp(bloomStrength, 0f, 1f) : 0f;
            _compositeUniforms["uResolution"] = new SKPoint(_width, _height);
            _compositeUniforms["uEdgeMargin"] = EDGE_MARGIN_FRACTION * Math.Min(_width, _height);
            _compositeUniforms["uEncodeSrgb"] = _isSurfaceLinearF16 ? 1f : 0f;
            _compositeChildren["uScene"] = sceneShader;
            _compositeChildren["uBloom"] = bloomShader ?? sceneShader;

            using SKShader compositeShader = compositeEffect.ToShader(_compositeUniforms, _compositeChildren);
            _compositeChildren.Reset();
            _shaderFillPaint.Shader = compositeShader;
            presentCanvas.DrawRect(0f, 0f, _width, _height, _shaderFillPaint);
            _shaderFillPaint.Shader = null;
            return;
        }

        presentCanvas.DrawImage(sceneImage, 0f, 0f, _copyPaint);
        if (bloomImage is not null && bloomStrength > 0f)
        {
            _bloomAddPaint.Color = SKColors.White.WithAlpha(ToByte(Math.Clamp(bloomStrength, 0f, 1f) * byte.MaxValue));
            presentCanvas.DrawImage(bloomImage, new SKRect(0f, 0f, _width, _height), LINEAR_SAMPLING, _bloomAddPaint);
        }

        if (_cpuEdgeMask is not null)
        {
            presentCanvas.DrawImage(_cpuEdgeMask, 0f, 0f, _maskPaint);
        }
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0, byte.MaxValue);
}
#endif
