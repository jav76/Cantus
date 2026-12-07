using Cantus.Client.Models;

namespace Cantus.Client.Services;

/// <summary>
/// Per-device client preferences (theme, lyrics view, visual effects, latency).
/// Reads return the persisted value or the default; writes persist immediately.
/// </summary>
public interface IClientPreferences
{
    /// <summary>The selected theme. Dynamic Palette by default.</summary>
    ThemeMode Theme { get; set; }

    bool IsAutoScrollEnabled { get; set; }

    bool IsKaraokeModeEnabled { get; set; }

    /// <summary>Animated film grain over the whole app. On by default.</summary>
    bool IsFilmGrainEnabled { get; set; }

    /// <summary>
    /// True once film grain has been saved on this device. Until then a paired
    /// Display shows no grain while owners get the default.
    /// </summary>
    bool HasFilmGrainChoice { get; }

    /// <summary>Soft darkening towards the window edges. Off by default.</summary>
    bool IsVignetteEnabled { get; set; }

    /// <summary>Faint horizontal CRT-style lines. Off by default.</summary>
    bool IsScanlinesEnabled { get; set; }

    /// <summary>Blurs the album art backdrop of the Dynamic theme. On by default.</summary>
    bool IsBackgroundBlurEnabled { get; set; }

    /// <summary>Level bars over the played part of the seek bar. On by default.</summary>
    bool IsVuMeterEnabled { get; set; }

    /// <summary>The meter's level source, or null for the platform default.</summary>
    VuMeterSource? VuMeterSource { get; set; }

    /// <summary>Audio visualizer on tracks without lyrics. On by default.</summary>
    bool IsVisualizerEnabled { get; set; }

    /// <summary>Audio visualizer in place of the lyrics on tracks with lyrics. Off by default.</summary>
    bool IsVisualizerOnLyricTracks { get; set; }

    /// <summary>The visualizer style. Auto by default.</summary>
    VisualizerStyle VisualizerStyle { get; set; }

    /// <summary>Whether the visualizer uses GPU hardware acceleration automatically, forces hardware, or forces software.</summary>
    VisualizerRenderMode VisualizerRenderMode { get; set; }

    /// <summary>The visualizer quality preference. Auto by default.</summary>
    VisualizerQualityPreference VisualizerQuality { get; set; }

    /// <summary>The visualizer frame-rate cap. Auto by default.</summary>
    VisualizerFrameRateCap VisualizerFrameRateCap { get; set; }

    /// <summary>Whether the Track card is pinned or set to Auto-hide. Pinned by default.</summary>
    TrackCardMode TrackCardMode { get; set; }

    /// <summary>Device latency compensation, clamped to the supported range on read and write.</summary>
    int LatencyCompensationMs { get; set; }
}
