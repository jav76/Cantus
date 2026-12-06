using System;
using Cantus.Client.Models;

namespace Cantus.Client.Services;

public sealed class ClientPreferences : IClientPreferences
{
    public const int DEFAULT_LATENCY_COMPENSATION_MS = 200;
    public const int MIN_LATENCY_COMPENSATION_MS = 0;
    public const int MAX_LATENCY_COMPENSATION_MS = 1000;
    public const ThemeMode DEFAULT_THEME = ThemeMode.Dynamic;
    public const bool DEFAULT_FILM_GRAIN_ENABLED = true;
    public const bool DEFAULT_VIGNETTE_ENABLED = false;
    public const bool DEFAULT_SCANLINES_ENABLED = false;
    public const bool DEFAULT_BACKGROUND_BLUR_ENABLED = true;
    public const bool DEFAULT_VU_METER_ENABLED = true;
    public const bool DEFAULT_VISUALIZER_ENABLED = true;
    public const bool DEFAULT_VISUALIZER_ON_LYRIC_TRACKS = false;
    public const VisualizerStyle DEFAULT_VISUALIZER_STYLE = VisualizerStyle.Auto;
    public const VisualizerRenderMode DEFAULT_VISUALIZER_RENDER_MODE = VisualizerRenderMode.Auto;
    public const VisualizerQualityPreference DEFAULT_VISUALIZER_QUALITY = VisualizerQualityPreference.Auto;
    public const VisualizerFrameRateCap DEFAULT_VISUALIZER_FRAME_RATE_CAP = VisualizerFrameRateCap.Auto;
    public const TrackCardMode DEFAULT_TRACK_CARD_MODE = TrackCardMode.Pinned;

    private const string KEY_THEME = "cantus_theme";
    private const string KEY_AUTOSCROLL = "cantus_autoscroll";
    private const string KEY_KARAOKE = "cantus_karaoke";
    private const string KEY_LATENCY = "cantus_latency_ms";
    private const string KEY_FILM_GRAIN = "cantus_fx_film_grain";
    private const string KEY_VIGNETTE = "cantus_fx_vignette";
    private const string KEY_SCANLINES = "cantus_fx_scanlines";
    private const string KEY_BACKGROUND_BLUR = "cantus_fx_background_blur";
    private const string KEY_VU_METER = "cantus_fx_vu_meter";
    private const string KEY_VU_METER_SOURCE = "cantus_vu_meter_source";
    private const string KEY_VISUALIZER = "cantus_visualizer";
    private const string KEY_VISUALIZER_ON_LYRIC_TRACKS = "cantus_visualizer_lyric_tracks";
    private const string KEY_VISUALIZER_STYLE = "cantus_visualizer_style";
    private const string KEY_GPU_MODE = "cantus_gpu_mode";
    private const string KEY_VISUALIZER_QUALITY = "cantus_visualizer_quality";
    private const string KEY_VISUALIZER_FPS = "cantus_visualizer_fps";
    private const string KEY_TRACK_CARD_MODE = "cantus_track_card_mode";
    private const bool DEFAULT_AUTOSCROLL_ENABLED = true;
    private const bool DEFAULT_KARAOKE_ENABLED = true;

    private readonly ISettingsStore _store;

    public ClientPreferences(ISettingsStore store)
    {
        _store = store;
    }

    /// <summary>Stored by enum name, so reordering <see cref="ThemeMode"/> keeps saved choices.</summary>
    public ThemeMode Theme
    {
        get => _store.GetValue(KEY_THEME) is string s
            && Enum.TryParse(s, ignoreCase: true, out ThemeMode mode)
            && Enum.IsDefined(mode)
                ? mode
                : DEFAULT_THEME;
        set => _store.SetValue(KEY_THEME, value.ToString());
    }

    public bool IsAutoScrollEnabled
    {
        get => ReadBool(KEY_AUTOSCROLL) ?? DEFAULT_AUTOSCROLL_ENABLED;
        set => _store.SetValue(KEY_AUTOSCROLL, value);
    }

    public bool IsKaraokeModeEnabled
    {
        get => ReadBool(KEY_KARAOKE) ?? DEFAULT_KARAOKE_ENABLED;
        set => _store.SetValue(KEY_KARAOKE, value);
    }

    public bool IsFilmGrainEnabled
    {
        get => ReadBool(KEY_FILM_GRAIN) ?? DEFAULT_FILM_GRAIN_ENABLED;
        set => _store.SetValue(KEY_FILM_GRAIN, value);
    }

    public bool HasFilmGrainChoice => ReadBool(KEY_FILM_GRAIN).HasValue;

    public bool IsVignetteEnabled
    {
        get => ReadBool(KEY_VIGNETTE) ?? DEFAULT_VIGNETTE_ENABLED;
        set => _store.SetValue(KEY_VIGNETTE, value);
    }

    public bool IsScanlinesEnabled
    {
        get => ReadBool(KEY_SCANLINES) ?? DEFAULT_SCANLINES_ENABLED;
        set => _store.SetValue(KEY_SCANLINES, value);
    }

    public bool IsBackgroundBlurEnabled
    {
        get => ReadBool(KEY_BACKGROUND_BLUR) ?? DEFAULT_BACKGROUND_BLUR_ENABLED;
        set => _store.SetValue(KEY_BACKGROUND_BLUR, value);
    }

    public bool IsVuMeterEnabled
    {
        get => ReadBool(KEY_VU_METER) ?? DEFAULT_VU_METER_ENABLED;
        set => _store.SetValue(KEY_VU_METER, value);
    }

    public VuMeterSource? VuMeterSource
    {
        get => _store.GetValue(KEY_VU_METER_SOURCE) is string s && Enum.TryParse(s, out VuMeterSource source) && Enum.IsDefined(source)
            ? source
            : null;
        set => _store.SetValue(KEY_VU_METER_SOURCE, value?.ToString() ?? string.Empty);
    }

    public bool IsVisualizerEnabled
    {
        get => ReadBool(KEY_VISUALIZER) ?? DEFAULT_VISUALIZER_ENABLED;
        set => _store.SetValue(KEY_VISUALIZER, value);
    }

    public bool IsVisualizerOnLyricTracks
    {
        get => ReadBool(KEY_VISUALIZER_ON_LYRIC_TRACKS) ?? DEFAULT_VISUALIZER_ON_LYRIC_TRACKS;
        set => _store.SetValue(KEY_VISUALIZER_ON_LYRIC_TRACKS, value);
    }

    /// <summary>Stored by enum name, so reordering <see cref="Models.VisualizerStyle"/> keeps saved choices.</summary>
    public VisualizerStyle VisualizerStyle
    {
        get => ReadEnum(KEY_VISUALIZER_STYLE, DEFAULT_VISUALIZER_STYLE);
        set => _store.SetValue(KEY_VISUALIZER_STYLE, value.ToString());
    }

    public VisualizerRenderMode VisualizerRenderMode
    {
        get => ReadEnum(KEY_GPU_MODE, DEFAULT_VISUALIZER_RENDER_MODE);
        set => _store.SetValue(KEY_GPU_MODE, value.ToString());
    }

    public VisualizerQualityPreference VisualizerQuality
    {
        get => ReadEnum(KEY_VISUALIZER_QUALITY, DEFAULT_VISUALIZER_QUALITY);
        set => _store.SetValue(KEY_VISUALIZER_QUALITY, value.ToString());
    }

    public VisualizerFrameRateCap VisualizerFrameRateCap
    {
        get => ReadEnum(KEY_VISUALIZER_FPS, DEFAULT_VISUALIZER_FRAME_RATE_CAP);
        set => _store.SetValue(KEY_VISUALIZER_FPS, value.ToString());
    }

    /// <summary>Stored by enum name, so reordering <see cref="Models.TrackCardMode"/> keeps saved choices.</summary>
    public TrackCardMode TrackCardMode
    {
        get => _store.GetValue(KEY_TRACK_CARD_MODE) is string s
            && Enum.TryParse(s, out TrackCardMode mode)
            && Enum.IsDefined(mode)
                ? mode
                : DEFAULT_TRACK_CARD_MODE;
        set => _store.SetValue(KEY_TRACK_CARD_MODE, value.ToString());
    }

    public int LatencyCompensationMs
    {
        get
        {
            object? value = _store.GetValue(KEY_LATENCY);
            if (value is int i)
            {
                return ClampLatency(i);
            }

            if (value is string s && int.TryParse(s, out int parsed))
            {
                return ClampLatency(parsed);
            }

            return DEFAULT_LATENCY_COMPENSATION_MS;
        }
        set => _store.SetValue(KEY_LATENCY, ClampLatency(value));
    }

    public static int ClampLatency(int value) =>
        Math.Clamp(value, MIN_LATENCY_COMPENSATION_MS, MAX_LATENCY_COMPENSATION_MS);

    private TEnum ReadEnum<TEnum>(string key, TEnum fallback) where TEnum : struct, Enum
    {
        return _store.GetValue(key) is string s
            && Enum.TryParse(s, ignoreCase: true, out TEnum parsed)
            && Enum.IsDefined(parsed)
                ? parsed
                : fallback;
    }

    private bool? ReadBool(string key)
    {
        object? value = _store.GetValue(key);
        if (value is bool b)
        {
            return b;
        }

        if (value is string s && bool.TryParse(s, out bool parsed))
        {
            return parsed;
        }

        return null;
    }
}
