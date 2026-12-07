#if HAS_UNO && !__WASM__
using System;
using Cantus.Client.Models;
using SkiaSharp;
using Uno.UI;

namespace Cantus.Client.Views;

/// <summary>
/// Infers the active Uno desktop host's GPU acceleration capabilities from startup
/// rendering flags, platform environment, and runtime fallback state so
/// <see cref="DirectGpuSkiaVisualizerRenderer"/> can drive native-resolution GPU drawing
/// without relying on <see cref="SKCanvas.Context"/> during picture recording.
/// </summary>
internal static class DesktopHostGpuDetector
{
    private const int DESKTOP_GPU_MAX_TEXTURE_SIZE = 8192;
    private const int DESKTOP_GPU_MAX_SAMPLE_COUNT = 4;

    public static VisualizerGpuCapabilities Detect(
        VisualizerRenderMode renderMode,
        bool forceSoftwareFallback,
        bool gpuLayerFailed)
    {
        if (renderMode == VisualizerRenderMode.Software)
        {
            return VisualizerGpuCapabilities.Software(
                VisualizerBackendKind.SkiaSoftware,
                deviceName: "Skia CPU",
                fallbackReason: string.Empty);
        }

        if (forceSoftwareFallback)
        {
            return VisualizerGpuCapabilities.Software(
                VisualizerBackendKind.SkiaSoftware,
                deviceName: "Skia CPU",
                fallbackReason: "GPU frame budget exceeded");
        }

        if (gpuLayerFailed)
        {
            return VisualizerGpuCapabilities.Software(
                VisualizerBackendKind.SkiaSoftware,
                deviceName: "Skia CPU",
                fallbackReason: "GPU shader/layer error");
        }

        if (string.Equals(Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE"), "1", StringComparison.Ordinal))
        {
            return VisualizerGpuCapabilities.Software(
                VisualizerBackendKind.SkiaSoftware,
                deviceName: "Skia CPU (LIBGL_ALWAYS_SOFTWARE)",
                fallbackReason: "Software OpenGL forced via LIBGL_ALWAYS_SOFTWARE");
        }

        if (OperatingSystem.IsMacOS())
        {
            if (FeatureConfiguration.Rendering.UseMetalOnMacOS == false)
            {
                return VisualizerGpuCapabilities.Software(
                    VisualizerBackendKind.SkiaSoftware,
                    deviceName: "Skia CPU",
                    fallbackReason: "Metal disabled in host configuration");
            }

            return new VisualizerGpuCapabilities(
                VisualizerBackendKind.SkiaMetal,
                IsHardwareAccelerated: true,
                DESKTOP_GPU_MAX_TEXTURE_SIZE,
                DESKTOP_GPU_MAX_SAMPLE_COUNT,
                SupportsFloat16: false,
                "Metal (macOS)",
                string.Empty);
        }

        if (OperatingSystem.IsWindows())
        {
            if (FeatureConfiguration.Rendering.UseOpenGLOnWin32 == false)
            {
                return VisualizerGpuCapabilities.Software(
                    VisualizerBackendKind.SkiaSoftware,
                    deviceName: "Skia CPU",
                    fallbackReason: "Win32 OpenGL disabled in host configuration");
            }

            return new VisualizerGpuCapabilities(
                VisualizerBackendKind.SkiaOpenGL,
                IsHardwareAccelerated: true,
                DESKTOP_GPU_MAX_TEXTURE_SIZE,
                DESKTOP_GPU_MAX_SAMPLE_COUNT,
                SupportsFloat16: false,
                "OpenGL (Win32 WGL)",
                string.Empty);
        }

        if (FeatureConfiguration.Rendering.UseOpenGLOnX11 == false)
        {
            return VisualizerGpuCapabilities.Software(
                VisualizerBackendKind.SkiaSoftware,
                deviceName: "Skia CPU",
                fallbackReason: "X11 OpenGL disabled in host configuration");
        }

        string deviceName = FeatureConfiguration.Rendering.PreferGLESOverGLOnX11
            ? "OpenGL ES (X11/EGL)"
            : string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))
                ? "OpenGL ES (DRM/Framebuffer)"
                : "OpenGL (X11/GLX)";

        return new VisualizerGpuCapabilities(
            VisualizerBackendKind.SkiaOpenGL,
            IsHardwareAccelerated: true,
            DESKTOP_GPU_MAX_TEXTURE_SIZE,
            DESKTOP_GPU_MAX_SAMPLE_COUNT,
            SupportsFloat16: false,
            deviceName,
            string.Empty);
    }
}
#endif
