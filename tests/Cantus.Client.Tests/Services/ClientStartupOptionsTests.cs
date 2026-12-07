using Cantus.Client.Models;
using Cantus.Client.Services;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.Services;

[Collection(StaticClientStateCollection.NAME)]
public sealed class ClientStartupOptionsTests : IDisposable
{
    public ClientStartupOptionsTests()
    {
        ClientStartupOptions.ResetForTesting();
    }

    public void Dispose()
    {
        ClientStartupOptions.ResetForTesting();
    }

    [Theory]
    [InlineData("http://192.168.0.10:5000", "http://192.168.0.10:5000/hubs/playback")]
    [InlineData("http://192.168.0.10:5000/", "http://192.168.0.10:5000/hubs/playback")]
    [InlineData("https://lyrics.example.com", "https://lyrics.example.com/hubs/playback")]
    [InlineData("  http://192.168.0.10:5000  ", "http://192.168.0.10:5000/hubs/playback")]
    [InlineData("http://192.168.0.10:5000?x=1", "http://192.168.0.10:5000/hubs/playback")]
    [InlineData("http://192.168.0.10:5000#top", "http://192.168.0.10:5000/hubs/playback")]
    [InlineData("http://192.168.0.10:5000/?next=/hubs/playback", "http://192.168.0.10:5000/hubs/playback")]
    [InlineData("https://example.com/cantus/", "https://example.com/cantus/hubs/playback")]
    public void TrySetServerUrl_BaseAddress_AppendsHubPath(string input, string expected)
    {
        bool accepted = ClientStartupOptions.TrySetServerUrl(input);

        accepted.Should().BeTrue();
        ClientStartupOptions.ServerUrl.Should().Be(expected);
    }

    [Theory]
    [InlineData("http://192.168.0.10:5000/hubs/playback")]
    [InlineData("http://192.168.0.10:5000/hubs/playback/")]
    public void TrySetServerUrl_FullHubUrl_IsLeftAlone(string input)
    {
        bool accepted = ClientStartupOptions.TrySetServerUrl(input);

        accepted.Should().BeTrue();
        ClientStartupOptions.ServerUrl.Should().Be("http://192.168.0.10:5000/hubs/playback");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.168.0.10:5000")]
    [InlineData("not a url")]
    [InlineData("ftp://192.168.0.10")]
    [InlineData("/hubs/playback")]
    public void TrySetServerUrl_InvalidValue_IsRejectedAndLeavesDefaultResolution(string? input)
    {
        bool accepted = ClientStartupOptions.TrySetServerUrl(input);

        accepted.Should().BeFalse();
        ClientStartupOptions.ServerUrl.Should().BeNull(
            "an unusable value must not stop the client from starting or connecting");
    }

    [Fact]
    public void ServerUrl_WhenSet_IsUsedAsTheClientsHubAddress()
    {
        ClientStartupOptions.TrySetServerUrl("http://192.168.0.10:5000");

        SignalRPlaybackClient client = new(ClientStartupOptions.ServerUrl);

        client.ServerBaseUrl.Should().Be("http://192.168.0.10:5000");
    }

    [Fact]
    public void ServerUrl_WhenUnset_ClientFallsBackToItsDefault()
    {
        SignalRPlaybackClient client = new(ClientStartupOptions.ServerUrl);

        client.ServerBaseUrl.Should().Be("http://127.0.0.1:5000");
    }

    [Fact]
    public void ApplyServerOverride_CommandLine_WinsOverTheEnvironment()
    {
        ServerOverrideResult result = ClientStartupOptions.ApplyServerOverride("http://cli.example:5000", "http://env.example:5000");

        result.Should().Be(ServerOverrideResult.Applied);
        ClientStartupOptions.ServerUrl.Should().Be("http://cli.example:5000/hubs/playback");
        ClientStartupOptions.ServerUrlSource.Should().Be(ServerUrlSource.CommandLine);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void ApplyServerOverride_NoCommandLineValue_UsesTheEnvironment(string? commandLineValue)
    {
        ServerOverrideResult result = ClientStartupOptions.ApplyServerOverride(commandLineValue, "http://env.example:5000");

        result.Should().Be(ServerOverrideResult.Applied);
        ClientStartupOptions.ServerUrl.Should().Be("http://env.example:5000/hubs/playback");
        ClientStartupOptions.ServerUrlSource.Should().Be(ServerUrlSource.EnvironmentVariable);
    }

    [Fact]
    public void ApplyServerOverride_Neither_LeavesTheDefault()
    {
        ClientStartupOptions.ApplyServerOverride(null, "").Should().Be(ServerOverrideResult.None);

        ClientStartupOptions.ServerUrl.Should().BeNull();
        ClientStartupOptions.ServerUrlSource.Should().Be(ServerUrlSource.Default);
    }

    [Fact]
    public void ApplyServerOverride_InvalidCommandLine_IsReportedAndDoesNotFallThroughToTheEnvironment()
    {
        ServerOverrideResult result = ClientStartupOptions.ApplyServerOverride("not a url", "http://env.example:5000");

        result.Should().Be(ServerOverrideResult.InvalidCommandLine);
        ClientStartupOptions.ServerUrl.Should().BeNull();
    }

    [Fact]
    public void ApplyServerOverride_InvalidEnvironment_IsReported()
    {
        ClientStartupOptions.ApplyServerOverride(null, "not a url").Should().Be(ServerOverrideResult.InvalidEnvironmentVariable);

        ClientStartupOptions.ServerUrl.Should().BeNull();
    }

    [Fact]
    public void ResolveServer_FirstLaunch_KeepsTheDefaultAndAsksForSetup()
    {
        ServerSelection selection = ClientStartupOptions.ResolveServer(new ServerSettingsStore(new InMemorySettingsStore()));

        selection.NeedsSetup.Should().BeTrue();
        ClientStartupOptions.ServerUrl.Should().BeNull();
        ClientStartupOptions.Selection.Should().Be(selection);
    }

    [Fact]
    public void ResolveServer_SavedServer_BecomesTheServerUrl()
    {
        ServerSettingsStore settings = new(new InMemorySettingsStore());
        settings.Save("http://saved.example:5000");

        ServerSelection selection = ClientStartupOptions.ResolveServer(settings);

        selection.Source.Should().Be(ServerUrlSource.Saved);
        ClientStartupOptions.ServerUrl.Should().Be("http://saved.example:5000/hubs/playback");
    }

    [Fact]
    public void ResolveServer_WithAnOverride_IgnoresTheSavedServerAndDoesNotAsk()
    {
        ServerSettingsStore settings = new(new InMemorySettingsStore());
        ClientStartupOptions.ApplyServerOverride(null, "http://env.example:5000");

        ServerSelection firstLaunch = ClientStartupOptions.ResolveServer(settings);
        settings.Save("http://saved.example:5000");
        ServerSelection withSaved = ClientStartupOptions.ResolveServer(settings);

        firstLaunch.NeedsSetup.Should().BeFalse();
        withSaved.BaseUrl.Should().Be("http://env.example:5000");
        withSaved.Source.Should().Be(ServerUrlSource.EnvironmentVariable);
        ClientStartupOptions.ServerUrl.Should().Be("http://env.example:5000/hubs/playback");
    }

    [Fact]
    public void ResolveServer_AfterTheFirstRunPromptSaves_PicksUpTheNewServer()
    {
        ServerSettingsStore settings = new(new InMemorySettingsStore());
        ClientStartupOptions.ResolveServer(settings);

        settings.Save("http://saved.example:5000");
        ServerSelection selection = ClientStartupOptions.ResolveServer(settings);

        selection.NeedsSetup.Should().BeFalse();
        ClientStartupOptions.ServerUrl.Should().Be("http://saved.example:5000/hubs/playback");
    }

    [Theory]
    [InlineData("auto", VisualizerRenderMode.Auto)]
    [InlineData("on", VisualizerRenderMode.Hardware)]
    [InlineData("hardware", VisualizerRenderMode.Hardware)]
    [InlineData("software", VisualizerRenderMode.Software)]
    [InlineData("off", VisualizerRenderMode.Software)]
    public void ApplyGpuModeOverride_ValidValues_AreApplied(string raw, VisualizerRenderMode expected)
    {
        StartupOverrideResult result = ClientStartupOptions.ApplyGpuModeOverride(raw, "software");

        result.Should().Be(StartupOverrideResult.Applied);
        ClientStartupOptions.GpuModeOverride.Should().Be(expected);
    }

    [Fact]
    public void ApplyGpuModeOverride_InvalidCli_DoesNotFallThroughToEnvironment()
    {
        StartupOverrideResult result = ClientStartupOptions.ApplyGpuModeOverride("vulkan", "on");

        result.Should().Be(StartupOverrideResult.InvalidCommandLine);
        ClientStartupOptions.GpuModeOverride.Should().BeNull();
    }

    [Theory]
    [InlineData(true, null, StartupOverrideResult.Applied, true)]
    [InlineData(false, "true", StartupOverrideResult.Applied, true)]
    [InlineData(false, "1", StartupOverrideResult.Applied, true)]
    [InlineData(false, "false", StartupOverrideResult.Applied, false)]
    [InlineData(false, null, StartupOverrideResult.None, null)]
    [InlineData(false, "maybe", StartupOverrideResult.InvalidEnvironmentVariable, null)]
    public void ApplyGpuGlesOverride_ResolvesCliAndEnvironment(
        bool cliEnabled,
        string? envValue,
        StartupOverrideResult expectedResult,
        bool? expectedValue)
    {
        StartupOverrideResult result = ClientStartupOptions.ApplyGpuGlesOverride(cliEnabled, envValue);

        result.Should().Be(expectedResult);
        ClientStartupOptions.UseGlesOverride.Should().Be(expectedValue);
    }

    [Theory]
    [InlineData("auto", VisualizerQualityPreference.Auto)]
    [InlineData("low", VisualizerQualityPreference.Low)]
    [InlineData("medium", VisualizerQualityPreference.Medium)]
    [InlineData("high", VisualizerQualityPreference.High)]
    public void ApplyVisualizerQualityOverride_ValidValues_AreApplied(string raw, VisualizerQualityPreference expected)
    {
        StartupOverrideResult result = ClientStartupOptions.ApplyVisualizerQualityOverride(null, raw);

        result.Should().Be(StartupOverrideResult.Applied);
        ClientStartupOptions.VisualizerQualityOverride.Should().Be(expected);
    }

    [Theory]
    [InlineData("auto", VisualizerFrameRateCap.Auto)]
    [InlineData("30", VisualizerFrameRateCap.Fps30)]
    [InlineData("fps30", VisualizerFrameRateCap.Fps30)]
    [InlineData("60", VisualizerFrameRateCap.Fps60)]
    [InlineData("fps60", VisualizerFrameRateCap.Fps60)]
    [InlineData("vsync", VisualizerFrameRateCap.Vsync)]
    public void ApplyVisualizerFpsOverride_ValidValues_AreApplied(string raw, VisualizerFrameRateCap expected)
    {
        StartupOverrideResult result = ClientStartupOptions.ApplyVisualizerFpsOverride(raw, null);

        result.Should().Be(StartupOverrideResult.Applied);
        ClientStartupOptions.VisualizerFpsOverride.Should().Be(expected);
    }

    [Fact]
    public void ApplyVisualizerOverrides_InvalidValues_ReturnErrorAndLeaveUnset()
    {
        ClientStartupOptions.ApplyVisualizerQualityOverride("ultra", null)
            .Should().Be(StartupOverrideResult.InvalidCommandLine);
        ClientStartupOptions.ApplyVisualizerFpsOverride(null, "144")
            .Should().Be(StartupOverrideResult.InvalidEnvironmentVariable);

        ClientStartupOptions.VisualizerQualityOverride.Should().BeNull();
        ClientStartupOptions.VisualizerFpsOverride.Should().BeNull();
    }

    [Fact]
    public void ResetForTesting_ClearsAllGpuAndVisualizerOverrides()
    {
        ClientStartupOptions.ApplyGpuModeOverride("on", null);
        ClientStartupOptions.ApplyGpuGlesOverride(true, null);
        ClientStartupOptions.ApplyVisualizerQualityOverride("high", null);
        ClientStartupOptions.ApplyVisualizerFpsOverride("vsync", null);

        ClientStartupOptions.ResetForTesting();

        ClientStartupOptions.GpuModeOverride.Should().BeNull();
        ClientStartupOptions.UseGlesOverride.Should().BeNull();
        ClientStartupOptions.VisualizerQualityOverride.Should().BeNull();
        ClientStartupOptions.VisualizerFpsOverride.Should().BeNull();
    }
}
