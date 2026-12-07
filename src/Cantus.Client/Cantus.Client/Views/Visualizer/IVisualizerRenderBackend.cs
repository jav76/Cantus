#if HAS_UNO && !__WASM__
using System;
using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using SkiaSharp;

namespace Cantus.Client.Views;

/// <summary>
/// Renders visualizer frames onto a Skia canvas on the host's active render thread
/// and queues capability/timing snapshots for the UI thread to consume.
/// </summary>
internal interface IVisualizerRenderBackend : IDisposable
{
    bool HasContent { get; }

    bool IsGpuActive { get; }

    bool TryConsumeCapabilities(out VisualizerGpuCapabilities capabilities);

    void Render(
        SKCanvas liveCanvas,
        VisualizerDrawList drawList,
        VisualizerQuality quality,
        bool isResting,
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback,
        bool resetTrail,
        float logicalWidth,
        float logicalHeight);

    void BlitCurrent(
        SKCanvas liveCanvas,
        bool useNearestUpscale,
        float logicalWidth,
        float logicalHeight);

    void Clear();
}
#endif
