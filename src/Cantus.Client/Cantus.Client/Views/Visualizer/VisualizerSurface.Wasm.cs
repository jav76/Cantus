#if __WASM__
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Uno.Extensions;
using Uno.UI.Runtime.WebAssembly;

namespace Cantus.Client.Views;

/// <summary>
/// Shows the lyrics stage visualizer in the browser using a native WebGL2 shader
/// pipeline fed by zero-allocation packed DrawList floats, with automatic fallback
/// to the software <see cref="VisualizerPainter"/> and 2D canvas path.
/// </summary>
[HtmlElement("canvas")]
public sealed partial class VisualizerSurface : FrameworkElement
{
    private const int BYTES_PER_PIXEL = 4;
    private const int WEBGL_SAMPLE_COUNT = 1;
    private const int STATUS_OK = 0;
    private const int STATUS_CONTEXT_LOST = 1;
    private const double CONTEXT_LOSS_TIMEOUT_MS = 2000.0;

    private static readonly ILogger<VisualizerSurface> _logger = ClientLoggingManager.CreateLogger<VisualizerSurface>();

    private float[]? _packedBuffer;
    private byte[] _pixels = [];
    private VisualizerPainter? _softwarePainter;
    private VisualizerGpuCapabilities _webGlCapabilities = VisualizerGpuCapabilities.Unknown;
    private VisualizerGpuCapabilities _lastQueuedCapabilities = VisualizerGpuCapabilities.Unknown;
    private VisualizerGpuCapabilities _pendingCapabilities = VisualizerGpuCapabilities.Unknown;
    private bool _hasPendingCapabilities;
    private bool _webGlInitialized;
    private bool _webGlReady;
    private bool _webGlPermanentlyLost;
    private bool _hasContextLossStart;
    private long _contextLossStartTimestamp;
    private bool _hasContent;
    private bool _isReleased;
    private bool _hasPendingTelemetry;
    private double _pendingSubmitMs;
    private double _pendingPresentedIntervalMs;
    private long _lastPresentedTimestamp;
    private bool _lastModeWasSoftware;

    public VisualizerSurface()
    {
        Loaded += OnLoaded;
    }

    public static bool IsSupported => true;

    /// <summary>Whether a picture is on screen that <see cref="Clear"/> would remove.</summary>
    public bool HasContent => _hasContent;

    /// <summary>
    /// Presents a visualizer frame through WebGL2 or falls back to the CPU painter and 2D canvas.
    /// </summary>
    internal void Present(
        VisualizerDrawList drawList,
        VisualizerQuality quality,
        long frameSerial,
        bool isResting,
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback,
        bool resetTrail)
    {
        if (_isReleased)
        {
            return;
        }

        if (isResting)
        {
            Clear();
            return;
        }

        long startTimestamp = Stopwatch.GetTimestamp();
        if (!_webGlInitialized)
        {
            EnsureWebGlInitialized(renderMode != VisualizerRenderMode.Software);
        }

        bool useSoftware = renderMode == VisualizerRenderMode.Software
            || forceSoftwareFallback
            || !_webGlReady
            || _webGlPermanentlyLost;

        if (useSoftware)
        {
            string reason = ResolveSoftwareReason(renderMode, forceSoftwareFallback);
            QueueCapabilities(
                VisualizerGpuCapabilities.Software(
                    VisualizerBackendKind.Canvas2D,
                    "Browser Canvas 2D",
                    reason));
            _lastModeWasSoftware = true;

            if (PresentSoftware(drawList, quality, resetTrail))
            {
                _hasContent = true;
                RecordTelemetry(startTimestamp, resetTrail);
            }

            return;
        }

        if (_lastModeWasSoftware)
        {
            QueueCapabilities(_webGlCapabilities);
            _lastModeWasSoftware = false;
        }

        _packedBuffer ??= GC.AllocateArray<float>(VisualizerDrawListPacker.MAX_BUFFER_FLOATS, pinned: true);
        int floatCount = VisualizerDrawListPacker.Pack(drawList, quality, _packedBuffer);
        Span<byte> packedBytes = MemoryMarshal.AsBytes(_packedBuffer.AsSpan(0, floatCount));
        bool clearHistory = resetTrail || !_hasContent;

        int status = RenderWebGl(GetElementId(), packedBytes, floatCount, clearHistory);
        if (status == STATUS_OK)
        {
            _hasContextLossStart = false;
            _hasContent = true;
            RecordTelemetry(startTimestamp, clearHistory);
            return;
        }

        if (status == STATUS_CONTEXT_LOST)
        {
            HandleContextLost(startTimestamp);
            return;
        }

        _webGlReady = false;
        _logger.LogWarning("WebGL2 render failed with status {Status}; switching to Canvas 2D fallback", status);
        QueueCapabilities(
            VisualizerGpuCapabilities.Software(
                VisualizerBackendKind.Canvas2D,
                "Browser Canvas 2D",
                "WebGL2 render failure"));
        _lastModeWasSoftware = true;

        if (PresentSoftware(drawList, quality, resetTrail: true))
        {
            _hasContent = true;
            RecordTelemetry(startTimestamp, resetInterval: true);
        }
    }

    /// <summary>Compatibility overload for software painter callers.</summary>
    internal unsafe void Present(VisualizerPainter painter, bool useNearest)
    {
        if (_isReleased)
        {
            return;
        }

        int width = painter.Width;
        int height = painter.Height;
        int length = width * height * BYTES_PER_PIXEL;
        if (length == 0)
        {
            return;
        }

        EnsurePixelBuffer(length);
        fixed (byte* pointer = _pixels)
        {
            if (!painter.ReadPixels((nint)pointer, width * BYTES_PER_PIXEL))
            {
                return;
            }
        }

        BlitSoftwareBuffer(width, height, useNearest);
        _hasContent = true;
    }

    /// <summary>Makes the canvas transparent and clears active trails.</summary>
    public void Clear()
    {
        _lastPresentedTimestamp = 0;
        if (!_hasContent)
        {
            return;
        }

        _hasContent = false;
        _softwarePainter?.Clear();

        string htmlId = GetElementId();
        if (_webGlReady && !_webGlPermanentlyLost)
        {
            ClearWebGl(htmlId);
        }

        ClearCanvas(htmlId);
    }

    /// <summary>Disposes native WebGL2 and software painter resources owned by this surface.</summary>
    internal void Release()
    {
        if (_isReleased)
        {
            return;
        }

        _isReleased = true;
        _hasContent = false;
        _lastPresentedTimestamp = 0;
        _softwarePainter?.Dispose();
        _softwarePainter = null;

        string htmlId = GetElementId();
        DisposeWebGl(htmlId);
        ClearCanvas(htmlId);
    }

    /// <summary>Consumes pending GPU capability updates if any have been probed or changed.</summary>
    internal bool TryConsumeCapabilities(out VisualizerGpuCapabilities capabilities)
    {
        if (!_hasPendingCapabilities)
        {
            capabilities = VisualizerGpuCapabilities.Unknown;
            return false;
        }

        _hasPendingCapabilities = false;
        capabilities = _pendingCapabilities;
        return true;
    }

    /// <summary>Consumes the most recent frame submission and interval telemetry.</summary>
    internal bool TryConsumeTelemetry(out double submitMs, out double presentedIntervalMs)
    {
        if (!_hasPendingTelemetry)
        {
            submitMs = 0;
            presentedIntervalMs = 0;
            return false;
        }

        _hasPendingTelemetry = false;
        submitMs = _pendingSubmitMs;
        presentedIntervalMs = _pendingPresentedIntervalMs;
        return true;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_webGlInitialized && !_isReleased)
        {
            EnsureWebGlInitialized(preferHardware: true);
        }
    }

    private void EnsureWebGlInitialized(bool preferHardware)
    {
        if (_webGlInitialized || _isReleased)
        {
            return;
        }

        _webGlInitialized = true;
        try
        {
            string json = InitWebGl(GetElementId(), preferHardware);
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            bool supported = root.TryGetProperty("supported", out JsonElement supportedProp) && supportedProp.GetBoolean();
            bool isHardware = root.TryGetProperty("isHardware", out JsonElement hardwareProp) && hardwareProp.GetBoolean();
            int maxTextureSize = root.TryGetProperty("maxTextureSize", out JsonElement maxTexProp)
                ? maxTexProp.GetInt32()
                : VisualizerGpuCapabilities.DEFAULT_SOFTWARE_MAX_TEXTURE_SIZE;
            bool supportsFloat16 = root.TryGetProperty("supportsFloat16", out JsonElement f16Prop) && f16Prop.GetBoolean();
            string renderer = root.TryGetProperty("renderer", out JsonElement rendererProp)
                ? (rendererProp.GetString() ?? string.Empty)
                : string.Empty;
            string fallbackReason = root.TryGetProperty("fallbackReason", out JsonElement reasonProp)
                ? (reasonProp.GetString() ?? string.Empty)
                : string.Empty;

            if (supported)
            {
                _webGlReady = true;
                _webGlCapabilities = new VisualizerGpuCapabilities(
                    VisualizerBackendKind.WebGL2,
                    isHardware,
                    maxTextureSize,
                    WEBGL_SAMPLE_COUNT,
                    supportsFloat16,
                    string.IsNullOrWhiteSpace(renderer) ? "WebGL2" : renderer,
                    fallbackReason);
                QueueCapabilities(_webGlCapabilities);
                _logger.LogInformation(
                    "Browser WebGL2 initialized: renderer {Renderer}, hardware {IsHardware}, F16 {SupportsFloat16}, maxTexture {MaxTextureSize}",
                    _webGlCapabilities.DeviceName,
                    isHardware,
                    supportsFloat16,
                    maxTextureSize);
            }
            else
            {
                _webGlReady = false;
                string reason = string.IsNullOrWhiteSpace(fallbackReason) ? "WebGL2 unavailable" : fallbackReason;
                _webGlCapabilities = VisualizerGpuCapabilities.Software(
                    VisualizerBackendKind.Canvas2D,
                    "Browser Canvas 2D",
                    reason);
                QueueCapabilities(_webGlCapabilities);
                _logger.LogInformation("Browser WebGL2 unavailable ({Reason}); using Canvas 2D fallback", reason);
            }
        }
        catch (Exception ex)
        {
            _webGlReady = false;
            _webGlCapabilities = VisualizerGpuCapabilities.Software(
                VisualizerBackendKind.Canvas2D,
                "Browser Canvas 2D",
                "WebGL2 initialization error");
            QueueCapabilities(_webGlCapabilities);
            _logger.LogWarning(ex, "WebGL2 initialization threw; using Canvas 2D fallback");
        }
    }

    private unsafe bool PresentSoftware(VisualizerDrawList drawList, VisualizerQuality quality, bool resetTrail)
    {
        _softwarePainter ??= new VisualizerPainter();
        if (resetTrail)
        {
            _softwarePainter.Clear();
        }

        _softwarePainter.Render(drawList, quality, isResting: false);
        int width = _softwarePainter.Width;
        int height = _softwarePainter.Height;
        int length = width * height * BYTES_PER_PIXEL;
        if (length == 0)
        {
            return false;
        }

        EnsurePixelBuffer(length);
        fixed (byte* pointer = _pixels)
        {
            if (!_softwarePainter.ReadPixels((nint)pointer, width * BYTES_PER_PIXEL))
            {
                return false;
            }
        }

        BlitSoftwareBuffer(width, height, quality.UseNearestUpscale);
        return true;
    }

    private void BlitSoftwareBuffer(int width, int height, bool useNearest)
    {
        string htmlId = GetElementId();
        int length = width * height * BYTES_PER_PIXEL;
        Span<byte> pixelSpan = _pixels.AsSpan(0, length);

        if (_webGlReady && !_webGlPermanentlyLost)
        {
            int status = BlitWebGlPixels(htmlId, pixelSpan, width, height, useNearest);
            if (status == STATUS_OK)
            {
                return;
            }
        }

        Blit(htmlId, pixelSpan, width, height);
    }

    private void EnsurePixelBuffer(int length)
    {
        if (_pixels.Length != length)
        {
            // Pinned for its whole life, so Skia can write into it without a fixed block per frame.
            _pixels = GC.AllocateArray<byte>(length, pinned: true);
        }
    }

    private void HandleContextLost(long frameStartTimestamp)
    {
        if (!_hasContextLossStart)
        {
            _hasContextLossStart = true;
            _contextLossStartTimestamp = frameStartTimestamp;
            return;
        }

        if (Stopwatch.GetElapsedTime(_contextLossStartTimestamp).TotalMilliseconds >= CONTEXT_LOSS_TIMEOUT_MS)
        {
            _webGlPermanentlyLost = true;
            _webGlReady = false;
            QueueCapabilities(
                VisualizerGpuCapabilities.Software(
                    VisualizerBackendKind.Canvas2D,
                    "Browser Canvas 2D",
                    "WebGL2 context lost"));
            _logger.LogWarning(
                "WebGL2 context remained lost beyond {TimeoutMs} ms; switching to Canvas 2D fallback",
                CONTEXT_LOSS_TIMEOUT_MS);
        }
    }

    private string ResolveSoftwareReason(VisualizerRenderMode renderMode, bool forceSoftwareFallback)
    {
        if (renderMode == VisualizerRenderMode.Software)
        {
            return "Software mode selected";
        }

        if (forceSoftwareFallback)
        {
            return "GPU budget exceeded";
        }

        if (_webGlPermanentlyLost)
        {
            return "WebGL2 context lost";
        }

        return string.IsNullOrWhiteSpace(_webGlCapabilities.FallbackReason)
            ? "WebGL2 unavailable"
            : _webGlCapabilities.FallbackReason;
    }

    private void QueueCapabilities(VisualizerGpuCapabilities capabilities)
    {
        if (_lastQueuedCapabilities == capabilities)
        {
            return;
        }

        _lastQueuedCapabilities = capabilities;
        _pendingCapabilities = capabilities;
        _hasPendingCapabilities = true;
    }

    private void RecordTelemetry(long startTimestamp, bool resetInterval)
    {
        long now = Stopwatch.GetTimestamp();
        double submitMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        double intervalMs = !resetInterval && _lastPresentedTimestamp != 0
            ? Stopwatch.GetElapsedTime(_lastPresentedTimestamp).TotalMilliseconds
            : 0;
        _lastPresentedTimestamp = now;
        _pendingSubmitMs = submitMs;
        _pendingPresentedIntervalMs = intervalMs;
        _hasPendingTelemetry = true;
    }

    private string GetElementId() => this.GetHtmlId();

    [JSImport("globalThis.CantusVisualizerWebGL.init")]
    private static partial string InitWebGl(string htmlId, bool preferHardware);

    [JSImport("globalThis.CantusVisualizerWebGL.render")]
    private static partial int RenderWebGl(
        string htmlId,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> packedBytes,
        int floatCount,
        bool resetTrail);

    [JSImport("globalThis.CantusVisualizerWebGL.blitPixels")]
    private static partial int BlitWebGlPixels(
        string htmlId,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> pixelBytes,
        int width,
        int height,
        bool useNearest);

    [JSImport("globalThis.CantusVisualizerWebGL.clear")]
    private static partial void ClearWebGl(string htmlId);

    [JSImport("globalThis.CantusVisualizerWebGL.dispose")]
    private static partial void DisposeWebGl(string htmlId);

    [JSImport("globalThis.CantusVisualizerWebGL.getDevicePixelRatio")]
    private static partial double GetDevicePixelRatio();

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
