using System;
using System.CommandLine;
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
            ?? new ClientPreferences(new LocalSettingsStore()).VisualizerRenderMode;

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
}
