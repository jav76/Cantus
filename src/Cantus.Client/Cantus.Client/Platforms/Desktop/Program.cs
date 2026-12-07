using System;
using System.CommandLine;
using System.IO;
using System.Reflection;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Core.Logging;
using Uno.UI;
using Uno.UI.Hosting;

namespace Cantus.Client;

internal class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Option<string> logConfigOption = new("--log-configuration", "-l")
        {
            Description = "Specify logging configuration level (none, debug, trace)."
        };

        Option<string> serverUrlOption = new("--server-url", "-s")
        {
            Description = "Base URL of the Cantus server, e.g. http://192.168.0.10:5000."
        };

        Option<string> gpuOption = new("--gpu")
        {
            Description = "Visualizer GPU acceleration mode (auto, on, software)."
        };

        Option<bool> gpuGlesOption = new("--gpu-gles")
        {
            Description = "Prefer OpenGL ES over desktop OpenGL on X11."
        };

        Option<string> visualizerQualityOption = new("--visualizer-quality")
        {
            Description = "Visualizer quality preference (auto, low, medium, high)."
        };

        Option<string> visualizerFpsOption = new("--visualizer-fps")
        {
            Description = "Visualizer frame rate cap (auto, 30, 60, vsync)."
        };

        RootCommand rootCommand = new("Cantus Desktop Client")
        {
            logConfigOption,
            serverUrlOption,
            gpuOption,
            gpuGlesOption,
            visualizerQualityOption,
            visualizerFpsOption
        };
        rootCommand.TreatUnmatchedTokensAsErrors = false;

        ParseResult parseResult = rootCommand.Parse(args);
        string? logConfigValue = parseResult.GetValue(logConfigOption);
        string? logConfigRaw = !string.IsNullOrWhiteSpace(logConfigValue)
            ? logConfigValue
            : Environment.GetEnvironmentVariable("CANTUS_LOG_CONFIGURATION");

        LoggingConfiguration loggingConfig = ClientLoggingManager.ParseConfiguration(logConfigRaw);
        App.InitializeLogging(loggingConfig);

        ServerOverrideResult serverOverride = ClientStartupOptions.ApplyServerOverride(
            parseResult.GetValue(serverUrlOption),
            Environment.GetEnvironmentVariable("CANTUS_SERVER_URL"));

        if (serverOverride is ServerOverrideResult.InvalidCommandLine or ServerOverrideResult.InvalidEnvironmentVariable)
        {
            string source = serverOverride == ServerOverrideResult.InvalidCommandLine
                ? "--server-url"
                : "CANTUS_SERVER_URL";
            Console.Error.WriteLine(
                $"Ignoring invalid {source} value: expected an absolute http(s) URL.");
        }

        WarnOnInvalidStartupOverride(
            ClientStartupOptions.ApplyGpuModeOverride(
                parseResult.GetValue(gpuOption),
                Environment.GetEnvironmentVariable("CANTUS_GPU")),
            "--gpu",
            "CANTUS_GPU",
            "auto, on, or software");

        WarnOnInvalidStartupOverride(
            ClientStartupOptions.ApplyGpuGlesOverride(
                parseResult.GetValue(gpuGlesOption),
                Environment.GetEnvironmentVariable("CANTUS_GPU_GLES")),
            "--gpu-gles",
            "CANTUS_GPU_GLES",
            "true/false or 1/0");

        WarnOnInvalidStartupOverride(
            ClientStartupOptions.ApplyVisualizerQualityOverride(
                parseResult.GetValue(visualizerQualityOption),
                Environment.GetEnvironmentVariable("CANTUS_VISUALIZER_QUALITY")),
            "--visualizer-quality",
            "CANTUS_VISUALIZER_QUALITY",
            "auto, low, medium, or high");

        WarnOnInvalidStartupOverride(
            ClientStartupOptions.ApplyVisualizerFpsOverride(
                parseResult.GetValue(visualizerFpsOption),
                Environment.GetEnvironmentVariable("CANTUS_VISUALIZER_FPS")),
            "--visualizer-fps",
            "CANTUS_VISUALIZER_FPS",
            "auto, 30, 60, or vsync");

        VisualizerRenderMode effectiveMode = ClientStartupOptions.GpuModeOverride
            ?? ReadSavedGpuMode();

        if (ClientStartupOptions.UseGlesOverride == true)
        {
            FeatureConfiguration.Rendering.PreferGLESOverGLOnX11 = true;
        }

        if (effectiveMode == VisualizerRenderMode.Software)
        {
            FeatureConfiguration.Rendering.UseOpenGLOnX11 = false;
            FeatureConfiguration.Rendering.UseOpenGLOnWin32 = false;
            FeatureConfiguration.Rendering.UseMetalOnMacOS = false;
        }

        IUnoPlatformHostBuilder hostBuilder = UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseX11();

        hostBuilder = effectiveMode == VisualizerRenderMode.Software
            ? hostBuilder.UseLinuxFrameBuffer(fb => fb.DisableKMSDRM())
            : hostBuilder.UseLinuxFrameBuffer();

        hostBuilder
            .UseMacOS()
            .UseWin32()
            .Build()
            .Run();
    }

    private static void WarnOnInvalidStartupOverride(
        StartupOverrideResult result,
        string cliFlag,
        string envVar,
        string expected)
    {
        if (result is not (StartupOverrideResult.InvalidCommandLine or StartupOverrideResult.InvalidEnvironmentVariable))
        {
            return;
        }

        string source = result == StartupOverrideResult.InvalidCommandLine ? cliFlag : envVar;
        Console.Error.WriteLine($"Ignoring invalid {source} value: expected {expected}.");
    }

    /// <summary>
    /// Reads the saved GPU render mode directly from Uno's <c>Local.dat</c> file before the host runs.
    /// Accessing <c>ApplicationData.Current.LocalSettings</c> before <c>Package.Id</c> is initialized
    /// poisons Uno's lazy settings container for the rest of the process.
    /// </summary>
    private static VisualizerRenderMode ReadSavedGpuMode()
    {
        const string GPU_MODE_KEY = "cantus_gpu_mode";
        const string STRING_VALUE_PREFIX = "System.String:";

        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string appName = Assembly.GetEntryAssembly()?.GetName().Name ?? "Cantus.Client";
            string settingsPath = Path.Combine(localAppData, appName, "Settings", "Local.dat");
            if (string.IsNullOrEmpty(localAppData) || !File.Exists(settingsPath))
            {
                return ClientPreferences.DEFAULT_VISUALIZER_RENDER_MODE;
            }

            using FileStream stream = File.OpenRead(settingsPath);
            using BinaryReader reader = new(stream);
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string key = reader.ReadString();
                string rawValue = reader.ReadString();
                if (!string.Equals(key, GPU_MODE_KEY, StringComparison.Ordinal)
                    || !rawValue.StartsWith(STRING_VALUE_PREFIX, StringComparison.Ordinal))
                {
                    continue;
                }

                string enumName = rawValue[STRING_VALUE_PREFIX.Length..];
                if (Enum.TryParse(enumName, ignoreCase: false, out VisualizerRenderMode mode)
                    && Enum.IsDefined(mode))
                {
                    return mode;
                }

                return ClientPreferences.DEFAULT_VISUALIZER_RENDER_MODE;
            }
        }
        catch
        {
            // Fall back to Auto if the settings file is unreadable or being written.
        }

        return ClientPreferences.DEFAULT_VISUALIZER_RENDER_MODE;
    }
}
