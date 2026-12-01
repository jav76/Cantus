using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.Tests.Services;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Microsoft.UI.Xaml;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class LyricsViewModelPreferencesTests
{
    private const int STORED_LATENCY_MS = 400;
    private const int UPDATED_LATENCY_MS = 650;
    private const int LATENCY_STEP_MS = 50;
    private const int MAX_LATENCY_MS = 1000;
    private const int OVERSHOOT_LATENCY_MS = 5000;
    private const string VISUALIZER_KEY = "cantus_visualizer";
    private const string VISUALIZER_STYLE_KEY = "cantus_visualizer_style";

    [Fact]
    public void Constructor_ReadsInitialStateFromInjectedPreferences()
    {
        // Arrange
        ClientPreferences preferences = new(new InMemorySettingsStore())
        {
            IsAutoScrollEnabled = false,
            IsKaraokeModeEnabled = false,
            IsScanlinesEnabled = true,
            LatencyCompensationMs = STORED_LATENCY_MS,
        };

        // Act
        LyricsViewModel vm = CreateViewModel(preferences);

        // Assert
        vm.IsAutoScrollEnabled.Should().BeFalse();
        vm.IsKaraokeModeEnabled.Should().BeFalse();
        vm.Effects.IsScanlinesEnabled.Should().BeTrue();
        vm.Effects.IsVignetteEnabled.Should().BeFalse();
        vm.Timing.LatencyCompensationMs.Should().Be(STORED_LATENCY_MS);
        vm.Timing.CalibrationText.Should().Be("400 ms");
    }

    [Fact]
    public void ChangingPreferences_WritesThroughToInjectedPreferences()
    {
        // Arrange
        ClientPreferences preferences = new(new InMemorySettingsStore());
        LyricsViewModel vm = CreateViewModel(preferences);

        // Act
        vm.ToggleAutoScroll();
        vm.ToggleKaraokeMode();
        vm.Timing.LatencyCompensationMs = UPDATED_LATENCY_MS;
        vm.Timing.AdjustLatencyCompensation(LATENCY_STEP_MS);

        // Assert
        preferences.IsAutoScrollEnabled.Should().BeFalse();
        preferences.IsKaraokeModeEnabled.Should().BeFalse();
        preferences.LatencyCompensationMs.Should().Be(UPDATED_LATENCY_MS + LATENCY_STEP_MS);
    }

    [Fact]
    public void Effects_DefaultToGrainAndBlurOnForAnOwner()
    {
        // Act
        LyricsViewModel vm = CreateViewModel(new ClientPreferences(new InMemorySettingsStore()));

        // Assert
        vm.Effects.IsFilmGrainEnabled.Should().BeTrue();
        vm.Effects.AnyOverlayEffectVisibility.Should().Be(Visibility.Visible);
        vm.Effects.IsBackgroundBlurEnabled.Should().BeTrue();
    }

    [Fact]
    public void OutOfRangeLatency_IsClampedInViewModelAndPreferences()
    {
        // Arrange
        ClientPreferences preferences = new(new InMemorySettingsStore());
        LyricsViewModel vm = CreateViewModel(preferences);

        // Act
        vm.Timing.AdjustLatencyCompensation(OVERSHOOT_LATENCY_MS);

        // Assert
        vm.Timing.LatencyCompensationMs.Should().Be(MAX_LATENCY_MS);
        preferences.LatencyCompensationMs.Should().Be(MAX_LATENCY_MS);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Constructor_ReadsVisualizerPreference(bool stored)
    {
        // Arrange
        ClientPreferences preferences = new(new InMemorySettingsStore())
        {
            IsVisualizerEnabled = stored,
            VisualizerStyle = VisualizerStyle.Prism,
        };

        // Act
        LyricsViewModel vm = CreateViewModel(preferences);

        // Assert
        vm.IsVisualizerEnabled.Should().Be(stored);
        vm.Visualizer.IsEnabled.Should().Be(stored);
        vm.VisualizerStyleText.Should().Be("Prism");
    }

    [Fact]
    public void ToggleVisualizer_WritesPreference()
    {
        // Arrange
        InMemorySettingsStore store = new();
        ClientPreferences preferences = new(store);
        LyricsViewModel vm = CreateViewModel(preferences);

        // Act
        vm.ToggleVisualizer();

        // Assert
        vm.IsVisualizerEnabled.Should().BeFalse();
        preferences.IsVisualizerEnabled.Should().BeFalse();
        store.Values[VISUALIZER_KEY].Should().Be(false);

        // Act
        vm.ToggleVisualizer();

        // Assert
        vm.IsVisualizerEnabled.Should().BeTrue();
        store.Values[VISUALIZER_KEY].Should().Be(true);
    }

    [Fact]
    public void CycleVisualizerStyle_WritesPreferenceByName()
    {
        // Arrange
        InMemorySettingsStore store = new();
        LyricsViewModel vm = CreateViewModel(new ClientPreferences(store));

        // Act
        vm.CycleVisualizerStyle();

        // Assert
        store.Values[VISUALIZER_STYLE_KEY].Should().Be("Vortex");
    }

    private static LyricsViewModel CreateViewModel(IClientPreferences preferences)
    {
        return new LyricsViewModel(
            new SignalRPlaybackClient(),
            new ThemeManager(),
            new ResponsiveLayoutManager(),
            preferences);
    }
}
