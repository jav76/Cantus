using System;
using Cantus.Client.Models;

namespace Cantus.Client.Services;

/// <summary>What became of the server address given on the command line or in the environment.</summary>
public enum ServerOverrideResult
{
    None,
    Applied,
    InvalidCommandLine,
    InvalidEnvironmentVariable,
}

/// <summary>Outcome of applying a CLI or environment startup override.</summary>
public enum StartupOverrideResult
{
    None,
    Applied,
    InvalidCommandLine,
    InvalidEnvironmentVariable,
}

/// <summary>
/// Startup values supplied by the host process (desktop CLI arguments or
/// environment variables) before any page or view model is constructed.
/// </summary>
public static class ClientStartupOptions
{
    /// <summary>
    /// Fully-qualified SignalR hub URL the client should connect to, or null
    /// to use the default resolution (the page origin on WASM, localhost
    /// otherwise).
    /// </summary>
    public static string? ServerUrl { get; private set; }

    /// <summary>Where <see cref="ServerUrl"/> came from.</summary>
    public static ServerUrlSource ServerUrlSource { get; private set; } = ServerUrlSource.Default;

    /// <summary>The desktop app's resolved server, or null before <see cref="ResolveServer"/> ran (always null on WASM).</summary>
    public static ServerSelection? Selection { get; private set; }

    /// <summary>Startup override for <see cref="VisualizerRenderMode"/> from <c>--gpu</c> or <c>CANTUS_GPU</c>.</summary>
    public static VisualizerRenderMode? GpuModeOverride { get; private set; }

    /// <summary>Startup override to request OpenGL ES on desktop from <c>--gpu-gles</c> or <c>CANTUS_GPU_GLES</c>.</summary>
    public static bool? UseGlesOverride { get; private set; }

    /// <summary>Startup override for <see cref="VisualizerQualityPreference"/> from <c>--visualizer-quality</c> or <c>CANTUS_VISUALIZER_QUALITY</c>.</summary>
    public static VisualizerQualityPreference? VisualizerQualityOverride { get; private set; }

    /// <summary>Startup override for <see cref="VisualizerFrameRateCap"/> from <c>--visualizer-fps</c> or <c>CANTUS_VISUALIZER_FPS</c>.</summary>
    public static VisualizerFrameRateCap? VisualizerFpsOverride { get; private set; }

    /// <summary>
    /// Records the Cantus server address the client should connect to.
    /// Accepts either a base address (<c>http://192.168.0.10:5000</c>) or a
    /// full hub URL; the hub path is appended when missing, so callers can
    /// pass the same address they would open in a browser. Any query string or
    /// fragment is dropped. Values that are not absolute http/https URLs are
    /// rejected and leave the default resolution in place rather than
    /// preventing the client from starting.
    /// </summary>
    /// <returns>True when the value was accepted.</returns>
    public static bool TrySetServerUrl(string? rawUrl, ServerUrlSource source = ServerUrlSource.CommandLine)
    {
        if (!ServerAddress.TryNormalize(rawUrl, out string baseUrl))
        {
            return false;
        }

        ServerUrl = ServerAddress.ToHubUrl(baseUrl);
        ServerUrlSource = source;

        return true;
    }

    /// <summary>
    /// Applies <c>--server-url</c> or, when that is blank, <c>CANTUS_SERVER_URL</c>. An invalid value
    /// is ignored and does not fall through to the other one.
    /// </summary>
    public static ServerOverrideResult ApplyServerOverride(string? commandLineValue, string? environmentValue)
    {
        if (!string.IsNullOrWhiteSpace(commandLineValue))
        {
            return TrySetServerUrl(commandLineValue, ServerUrlSource.CommandLine)
                ? ServerOverrideResult.Applied
                : ServerOverrideResult.InvalidCommandLine;
        }

        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            return TrySetServerUrl(environmentValue, ServerUrlSource.EnvironmentVariable)
                ? ServerOverrideResult.Applied
                : ServerOverrideResult.InvalidEnvironmentVariable;
        }

        return ServerOverrideResult.None;
    }

    /// <summary>
    /// Settles the desktop app's server from the override, the saved setting and the default, and
    /// points <see cref="ServerUrl"/> at it. Safe to call again after the saved setting changes.
    /// </summary>
    public static ServerSelection ResolveServer(ServerSettingsStore settings)
    {
        bool isOverridden = ServerUrlSource is ServerUrlSource.CommandLine or ServerUrlSource.EnvironmentVariable;
        ServerSelection selection = ServerSelection.Resolve(isOverridden ? ServerUrl : null, ServerUrlSource, settings);

        ServerUrl = selection.Source == ServerUrlSource.Default ? null : selection.HubUrl;
        ServerUrlSource = selection.Source;
        Selection = selection;

        return selection;
    }

    /// <summary>Parses and sets <see cref="GpuModeOverride"/> from <c>auto</c>, <c>on</c>/<c>hardware</c>, or <c>software</c>/<c>off</c>.</summary>
    public static bool TrySetGpuMode(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        VisualizerRenderMode? parsed = rawValue.Trim().ToLowerInvariant() switch
        {
            "auto" => VisualizerRenderMode.Auto,
            "on" or "hardware" or "hw" => VisualizerRenderMode.Hardware,
            "software" or "off" or "sw" => VisualizerRenderMode.Software,
            _ => null,
        };

        if (parsed is null)
        {
            return false;
        }

        GpuModeOverride = parsed.Value;
        return true;
    }

    /// <summary>Applies <c>--gpu</c> or, when blank, <c>CANTUS_GPU</c>. Invalid CLI values do not fall through.</summary>
    public static StartupOverrideResult ApplyGpuModeOverride(string? commandLineValue, string? environmentValue)
        => ApplyStringOverride(commandLineValue, environmentValue, TrySetGpuMode);

    /// <summary>Parses and sets <see cref="UseGlesOverride"/> from boolean tokens (<c>true/false/1/0/yes/no/on/off</c>).</summary>
    public static bool TrySetUseGles(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        bool? parsed = rawValue.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => null,
        };

        if (parsed is null)
        {
            return false;
        }

        UseGlesOverride = parsed.Value;
        return true;
    }

    /// <summary>Applies <c>--gpu-gles</c> (when true) or <c>CANTUS_GPU_GLES</c>.</summary>
    public static StartupOverrideResult ApplyGpuGlesOverride(bool commandLineEnabled, string? environmentValue)
    {
        if (commandLineEnabled)
        {
            UseGlesOverride = true;
            return StartupOverrideResult.Applied;
        }

        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            return TrySetUseGles(environmentValue)
                ? StartupOverrideResult.Applied
                : StartupOverrideResult.InvalidEnvironmentVariable;
        }

        return StartupOverrideResult.None;
    }

    /// <summary>Parses and sets <see cref="VisualizerQualityOverride"/> from <c>auto</c>, <c>low</c>, <c>medium</c>, or <c>high</c>.</summary>
    public static bool TrySetVisualizerQuality(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        VisualizerQualityPreference? parsed = rawValue.Trim().ToLowerInvariant() switch
        {
            "auto" => VisualizerQualityPreference.Auto,
            "low" => VisualizerQualityPreference.Low,
            "medium" or "med" => VisualizerQualityPreference.Medium,
            "high" => VisualizerQualityPreference.High,
            _ => null,
        };

        if (parsed is null)
        {
            return false;
        }

        VisualizerQualityOverride = parsed.Value;
        return true;
    }

    /// <summary>Applies <c>--visualizer-quality</c> or, when blank, <c>CANTUS_VISUALIZER_QUALITY</c>.</summary>
    public static StartupOverrideResult ApplyVisualizerQualityOverride(string? commandLineValue, string? environmentValue)
        => ApplyStringOverride(commandLineValue, environmentValue, TrySetVisualizerQuality);

    /// <summary>Parses and sets <see cref="VisualizerFpsOverride"/> from <c>auto</c>, <c>30</c>/<c>fps30</c>, <c>60</c>/<c>fps60</c>, or <c>vsync</c>.</summary>
    public static bool TrySetVisualizerFps(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        VisualizerFrameRateCap? parsed = rawValue.Trim().ToLowerInvariant() switch
        {
            "auto" => VisualizerFrameRateCap.Auto,
            "30" or "30fps" or "fps30" => VisualizerFrameRateCap.Fps30,
            "60" or "60fps" or "fps60" => VisualizerFrameRateCap.Fps60,
            "vsync" => VisualizerFrameRateCap.Vsync,
            _ => null,
        };

        if (parsed is null)
        {
            return false;
        }

        VisualizerFpsOverride = parsed.Value;
        return true;
    }

    /// <summary>Applies <c>--visualizer-fps</c> or, when blank, <c>CANTUS_VISUALIZER_FPS</c>.</summary>
    public static StartupOverrideResult ApplyVisualizerFpsOverride(string? commandLineValue, string? environmentValue)
        => ApplyStringOverride(commandLineValue, environmentValue, TrySetVisualizerFps);

    internal static void ResetForTesting()
    {
        ServerUrl = null;
        ServerUrlSource = ServerUrlSource.Default;
        Selection = null;
        GpuModeOverride = null;
        UseGlesOverride = null;
        VisualizerQualityOverride = null;
        VisualizerFpsOverride = null;
    }

    private static StartupOverrideResult ApplyStringOverride(
        string? commandLineValue,
        string? environmentValue,
        Func<string?, bool> setter)
    {
        if (!string.IsNullOrWhiteSpace(commandLineValue))
        {
            return setter(commandLineValue)
                ? StartupOverrideResult.Applied
                : StartupOverrideResult.InvalidCommandLine;
        }

        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            return setter(environmentValue)
                ? StartupOverrideResult.Applied
                : StartupOverrideResult.InvalidEnvironmentVariable;
        }

        return StartupOverrideResult.None;
    }
}
