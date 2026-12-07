using System;
using System.Collections.Generic;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.Tests.Services;
using Cantus.Client.Tests.ViewModels;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests;

[Collection(StaticClientStateCollection.NAME)]
public sealed class VisualizerSettingsViewModelTests : IDisposable
{
    private const double VIEWPORT_WIDTH = 1280;
    private const double VIEWPORT_HEIGHT = 720;
    private const int MAX_TEXTURE_SIZE = 8192;
    private const int MAX_SAMPLE_COUNT = 4;

    private static readonly VisualizerGpuCapabilities HARDWARE_CAPABILITIES = new(
        VisualizerBackendKind.SkiaOpenGL,
        IsHardwareAccelerated: true,
        MAX_TEXTURE_SIZE,
        MAX_SAMPLE_COUNT,
        SupportsFloat16: false,
        "OpenGL (X11/GLX)",
        string.Empty);

    public VisualizerSettingsViewModelTests()
    {
        ClientStartupOptions.ResetForTesting();
    }

    public void Dispose()
    {
        ClientStartupOptions.ResetForTesting();
    }

    [Fact]
    public void IsHardwareAccelerationEnabled_Toggle_PersistsRaisesEventsAndRefreshesSummaries()
    {
        (VisualizerViewModel viewModel, IClientPreferences preferences) = CreateViewModel();
        viewModel.SetViewport(VIEWPORT_WIDTH, VIEWPORT_HEIGHT, isSettled: true);
        viewModel.ReportCapabilities(HARDWARE_CAPABILITIES);

        List<string?> changedProperties = new();
        int settingsChangedCount = 0;
        viewModel.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);
        viewModel.SettingsChanged += (_, _) => settingsChangedCount++;

        viewModel.IsHardwareAccelerationEnabled.Should().BeTrue();
        viewModel.GpuSummary.Should().Be("Skia OpenGL (OpenGL (X11/GLX))");
        viewModel.RenderResolutionSummary.Should().Contain("MSAA");

        viewModel.IsHardwareAccelerationEnabled = false;

        viewModel.IsHardwareAccelerationEnabled.Should().BeFalse();
        viewModel.RenderMode.Should().Be(VisualizerRenderMode.Software);
        preferences.VisualizerRenderMode.Should().Be(VisualizerRenderMode.Software);
        settingsChangedCount.Should().Be(1);
        changedProperties.Should().Contain(
            [
                nameof(VisualizerViewModel.RenderMode),
                nameof(VisualizerViewModel.IsHardwareAccelerationEnabled),
                nameof(VisualizerViewModel.RequiresRestartForHardware),
                nameof(VisualizerViewModel.RenderResolutionSummary),
            ]);
        viewModel.RenderResolutionSummary.Should().Contain("| SW");

        VisualizerGpuCapabilities softwareCapabilities = VisualizerGpuCapabilities.Software(
            VisualizerBackendKind.SkiaSoftware,
            deviceName: "Skia CPU",
            fallbackReason: string.Empty);
        viewModel.ReportCapabilities(softwareCapabilities);
        viewModel.GpuSummary.Should().Be("Skia Software (Skia CPU)");

        changedProperties.Clear();
        viewModel.IsHardwareAccelerationEnabled = true;

        viewModel.IsHardwareAccelerationEnabled.Should().BeTrue();
        viewModel.RenderMode.Should().Be(VisualizerRenderMode.Auto);
        preferences.VisualizerRenderMode.Should().Be(VisualizerRenderMode.Auto);
        settingsChangedCount.Should().Be(2);

        viewModel.ReportCapabilities(HARDWARE_CAPABILITIES);
        viewModel.GpuSummary.Should().Be("Skia OpenGL (OpenGL (X11/GLX))");
        viewModel.RenderResolutionSummary.Should().Contain("MSAA");
    }

    [Fact]
    public void AvailablePresetLists_ContainExpectedOptionsInOrder()
    {
        VisualizerViewModel.AvailableQualityPreferences.Should().Equal(
            VisualizerQualityPreference.Auto,
            VisualizerQualityPreference.High,
            VisualizerQualityPreference.Medium,
            VisualizerQualityPreference.Low);

        VisualizerViewModel.AvailableFrameRateCaps.Should().Equal(
            VisualizerFrameRateCap.Auto,
            VisualizerFrameRateCap.Fps60,
            VisualizerFrameRateCap.Fps30,
            VisualizerFrameRateCap.Vsync);
    }

    [Theory]
    [InlineData(VisualizerQualityPreference.Auto, "Adapts automatically to hold 60 fps.")]
    [InlineData(VisualizerQualityPreference.High, "Full resolution, 2-pass bloom, deep trails, peak detail.")]
    [InlineData(VisualizerQualityPreference.Medium, "Balanced resolution, 1-pass bloom, medium trails.")]
    [InlineData(VisualizerQualityPreference.Low, "Lowest GPU/CPU load, no bloom, short trails.")]
    public void QualityPreference_UpdatesDescriptionPersistsAndRaisesSettingsChanged(
        VisualizerQualityPreference preset,
        string expectedDescription)
    {
        (VisualizerViewModel viewModel, IClientPreferences preferences) = CreateViewModel();
        if (preset == VisualizerQualityPreference.Auto)
        {
            viewModel.QualityPreference = VisualizerQualityPreference.Low;
        }

        List<string?> changedProperties = new();
        int settingsChangedCount = 0;
        viewModel.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);
        viewModel.SettingsChanged += (_, _) => settingsChangedCount++;

        viewModel.QualityPreference = preset;

        viewModel.QualityPreference.Should().Be(preset);
        viewModel.QualityPresetDescription.Should().Be(expectedDescription);
        preferences.VisualizerQuality.Should().Be(preset);
        settingsChangedCount.Should().Be(1);
        changedProperties.Should().Contain(
            [
                nameof(VisualizerViewModel.QualityPreference),
                nameof(VisualizerViewModel.QualityPresetDescription),
            ]);
    }

    [Theory]
    [InlineData(VisualizerFrameRateCap.Fps60)]
    [InlineData(VisualizerFrameRateCap.Fps30)]
    [InlineData(VisualizerFrameRateCap.Vsync)]
    public void FrameRateCap_SetterPersistsAndRaisesSettingsChanged(VisualizerFrameRateCap targetCap)
    {
        (VisualizerViewModel viewModel, IClientPreferences preferences) = CreateViewModel();
        List<string?> changedProperties = new();
        int settingsChangedCount = 0;
        viewModel.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);
        viewModel.SettingsChanged += (_, _) => settingsChangedCount++;

        viewModel.FrameRateCap = targetCap;

        viewModel.FrameRateCap.Should().Be(targetCap);
        preferences.VisualizerFrameRateCap.Should().Be(targetCap);
        settingsChangedCount.Should().Be(1);
        changedProperties.Should().Contain(nameof(VisualizerViewModel.FrameRateCap));

        viewModel.FrameRateCap = targetCap;
        settingsChangedCount.Should().Be(1);
    }

    [Fact]
    public void StartupOverrides_LockPropertiesExposeNoticeAndIgnoreSetters()
    {
        try
        {
            (VisualizerViewModel viewModel, IClientPreferences preferences) = CreateViewModel();
            preferences.VisualizerRenderMode = VisualizerRenderMode.Auto;
            preferences.VisualizerQuality = VisualizerQualityPreference.Medium;
            preferences.VisualizerFrameRateCap = VisualizerFrameRateCap.Fps60;

            viewModel.IsRenderModeLockedByStartup.Should().BeFalse();
            viewModel.IsQualityLockedByStartup.Should().BeFalse();
            viewModel.IsFrameRateLockedByStartup.Should().BeFalse();
            viewModel.StartupOverrideNotice.Should().BeEmpty();

            ClientStartupOptions.TrySetGpuMode("software").Should().BeTrue();
            viewModel.IsRenderModeLockedByStartup.Should().BeTrue();
            viewModel.StartupOverrideNotice.Should().Be("Locked by startup flag (--gpu)");

            ClientStartupOptions.TrySetVisualizerQuality("high").Should().BeTrue();
            ClientStartupOptions.TrySetVisualizerFps("30").Should().BeTrue();

            viewModel.IsQualityLockedByStartup.Should().BeTrue();
            viewModel.IsFrameRateLockedByStartup.Should().BeTrue();
            viewModel.StartupOverrideNotice.Should().Be(
                "Locked by startup flags (--gpu, --visualizer-quality, --visualizer-fps)");

            int settingsChangedCount = 0;
            List<string?> changedProperties = new();
            viewModel.SettingsChanged += (_, _) => settingsChangedCount++;
            viewModel.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);

            viewModel.RenderMode = VisualizerRenderMode.Hardware;
            viewModel.IsHardwareAccelerationEnabled = true;
            viewModel.QualityPreference = VisualizerQualityPreference.Low;
            viewModel.FrameRateCap = VisualizerFrameRateCap.Vsync;

            viewModel.RenderMode.Should().Be(VisualizerRenderMode.Software);
            viewModel.QualityPreference.Should().Be(VisualizerQualityPreference.High);
            viewModel.FrameRateCap.Should().Be(VisualizerFrameRateCap.Fps30);
            preferences.VisualizerRenderMode.Should().Be(VisualizerRenderMode.Auto);
            preferences.VisualizerQuality.Should().Be(VisualizerQualityPreference.Medium);
            preferences.VisualizerFrameRateCap.Should().Be(VisualizerFrameRateCap.Fps60);
            settingsChangedCount.Should().Be(0);
            changedProperties.Should().BeEmpty();
        }
        finally
        {
            ClientStartupOptions.ResetForTesting();
        }
    }

    [Theory]
    [InlineData("X11 OpenGL disabled in host configuration")]
    [InlineData("Metal disabled in host configuration")]
    [InlineData("Win32 OpenGL disabled in host configuration")]
    public void RequiresRestartForHardware_TrueOnlyWhenHardwareDesiredAndHostDisabled(string hostDisabledReason)
    {
        (VisualizerViewModel viewModel, IClientPreferences _) = CreateViewModel();
        List<string?> changedProperties = new();
        viewModel.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);

        viewModel.ReportCapabilities(HARDWARE_CAPABILITIES);
        viewModel.RequiresRestartForHardware.Should().BeFalse();

        VisualizerGpuCapabilities hostDisabledCapabilities = VisualizerGpuCapabilities.Software(
            VisualizerBackendKind.SkiaSoftware,
            deviceName: "Skia CPU",
            fallbackReason: hostDisabledReason);
        viewModel.ReportCapabilities(hostDisabledCapabilities);

        viewModel.RequiresRestartForHardware.Should().BeTrue();
        changedProperties.Should().Contain(nameof(VisualizerViewModel.RequiresRestartForHardware));

        viewModel.RenderMode = VisualizerRenderMode.Software;
        viewModel.RequiresRestartForHardware.Should().BeFalse();

        viewModel.RenderMode = VisualizerRenderMode.Auto;
        viewModel.RequiresRestartForHardware.Should().BeTrue();

        VisualizerGpuCapabilities runtimeFallbackCapabilities = VisualizerGpuCapabilities.Software(
            VisualizerBackendKind.SkiaSoftware,
            deviceName: "Skia CPU",
            fallbackReason: "GPU frame budget exceeded");
        viewModel.ReportCapabilities(runtimeFallbackCapabilities);
        viewModel.RequiresRestartForHardware.Should().BeFalse();
    }

    private static (VisualizerViewModel ViewModel, ClientPreferences Preferences) CreateViewModel()
    {
        ClientPreferences preferences = new(new InMemorySettingsStore());
        FakeAudioLevelSourceProvider provider = new(VuMeterSource.SystemAudio);
        AudioLevelFeed feed = new(preferences, provider);
        VisualizerViewModel viewModel = new(feed, preferences);
        return (viewModel, preferences);
    }
}
