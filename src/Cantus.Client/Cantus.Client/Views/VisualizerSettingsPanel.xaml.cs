using System;
using System.Collections.Generic;
using System.ComponentModel;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Cantus.Client.Views;

/// <summary>
/// Compact settings panel for visualizer hardware acceleration, quality preset, and frame-rate cap.
/// Uses segmented pill buttons instead of ComboBox controls so it remains safe inside Flyouts.
/// </summary>
public sealed partial class VisualizerSettingsPanel : UserControl
{
    private const byte OPAQUE_ALPHA = 255;
    private const byte FULL_CHANNEL = 255;
    private const byte SELECTED_PILL_ALPHA = 0x38;
    private const byte UNSELECTED_PILL_ALPHA = 0x18;
    private const byte FALLBACK_BORDER_ALPHA = 0x22;
    private const byte ACCENT_FALLBACK_R = 0x8B;
    private const byte ACCENT_FALLBACK_G = 0x5C;
    private const byte ACCENT_FALLBACK_B = 0xF6;
    private const byte TEXT_PRIMARY_FALLBACK_R = 0xF8;
    private const byte TEXT_PRIMARY_FALLBACK_G = 0xFA;
    private const byte TEXT_PRIMARY_FALLBACK_B = 0xFC;
    private const byte TEXT_SECONDARY_FALLBACK_R = 0xCB;
    private const byte TEXT_SECONDARY_FALLBACK_G = 0xD5;
    private const byte TEXT_SECONDARY_FALLBACK_B = 0xE1;
    private const byte WARNING_R = 0xF5;
    private const byte WARNING_G = 0x9E;
    private const byte WARNING_B = 0x0B;

    private const string RESTART_HARDWARE_NOTICE = "Restart app to enable host OpenGL mode.";

    public static readonly DependencyProperty VisualizerProperty =
        DependencyProperty.Register(
            nameof(Visualizer),
            typeof(VisualizerViewModel),
            typeof(VisualizerSettingsPanel),
            new PropertyMetadata(null, OnVisualizerChanged));

    public static readonly DependencyProperty ThemeProperty =
        DependencyProperty.Register(
            nameof(Theme),
            typeof(ThemeManager),
            typeof(VisualizerSettingsPanel),
            new PropertyMetadata(null, OnThemeChanged));

    private readonly SolidColorBrush _selectedPillBackgroundBrush =
        new(Color.FromArgb(SELECTED_PILL_ALPHA, FULL_CHANNEL, FULL_CHANNEL, FULL_CHANNEL));
    private readonly SolidColorBrush _unselectedPillBackgroundBrush =
        new(Color.FromArgb(UNSELECTED_PILL_ALPHA, FULL_CHANNEL, FULL_CHANNEL, FULL_CHANNEL));
    private readonly SolidColorBrush _fallbackAccentBrush =
        new(Color.FromArgb(OPAQUE_ALPHA, ACCENT_FALLBACK_R, ACCENT_FALLBACK_G, ACCENT_FALLBACK_B));
    private readonly SolidColorBrush _fallbackBorderBrush =
        new(Color.FromArgb(FALLBACK_BORDER_ALPHA, FULL_CHANNEL, FULL_CHANNEL, FULL_CHANNEL));
    private readonly SolidColorBrush _fallbackTextPrimaryBrush =
        new(Color.FromArgb(OPAQUE_ALPHA, TEXT_PRIMARY_FALLBACK_R, TEXT_PRIMARY_FALLBACK_G, TEXT_PRIMARY_FALLBACK_B));
    private readonly SolidColorBrush _fallbackTextSecondaryBrush =
        new(Color.FromArgb(OPAQUE_ALPHA, TEXT_SECONDARY_FALLBACK_R, TEXT_SECONDARY_FALLBACK_G, TEXT_SECONDARY_FALLBACK_B));
    private readonly SolidColorBrush _warningBrush =
        new(Color.FromArgb(OPAQUE_ALPHA, WARNING_R, WARNING_G, WARNING_B));

    private readonly (Button Button, VisualizerQualityPreference Value)[] _qualityButtons;
    private readonly (Button Button, VisualizerFrameRateCap Value)[] _frameRateButtons;

    private VisualizerViewModel? _subscribedVisualizer;
    private ThemeManager? _subscribedTheme;
    private bool _isLoaded;
    private bool _isSyncing;

    public VisualizerSettingsPanel()
    {
        InitializeComponent();

        _qualityButtons =
        [
            (QualityAutoButton, VisualizerQualityPreference.Auto),
            (QualityHighButton, VisualizerQualityPreference.High),
            (QualityMediumButton, VisualizerQualityPreference.Medium),
            (QualityLowButton, VisualizerQualityPreference.Low),
        ];

        _frameRateButtons =
        [
            (FrameRateAutoButton, VisualizerFrameRateCap.Auto),
            (FrameRate60Button, VisualizerFrameRateCap.Fps60),
            (FrameRate30Button, VisualizerFrameRateCap.Fps30),
            (FrameRateVsyncButton, VisualizerFrameRateCap.Vsync),
        ];

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>The visualizer view model whose settings and capabilities this panel edits.</summary>
    public VisualizerViewModel? Visualizer
    {
        get => (VisualizerViewModel?)GetValue(VisualizerProperty);
        set => SetValue(VisualizerProperty, value);
    }

    /// <summary>The active theme manager supplying accent and surface brushes.</summary>
    public ThemeManager? Theme
    {
        get => (ThemeManager?)GetValue(ThemeProperty);
        set => SetValue(ThemeProperty, value);
    }

    private static void OnVisualizerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        VisualizerSettingsPanel panel = (VisualizerSettingsPanel)d;
        if (panel._isLoaded)
        {
            panel.SubscribeVisualizer((VisualizerViewModel?)e.NewValue);
        }

        panel.SyncFromViewModel();
    }

    private static void OnThemeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        VisualizerSettingsPanel panel = (VisualizerSettingsPanel)d;
        if (panel._isLoaded)
        {
            panel.SubscribeTheme((ThemeManager?)e.NewValue);
        }

        panel.SyncFromViewModel();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        SubscribeVisualizer(Visualizer);
        SubscribeTheme(Theme);
        SyncFromViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        SubscribeVisualizer(null);
        SubscribeTheme(null);
    }

    private void SubscribeVisualizer(VisualizerViewModel? visualizer)
    {
        if (ReferenceEquals(_subscribedVisualizer, visualizer))
        {
            return;
        }

        if (_subscribedVisualizer is not null)
        {
            _subscribedVisualizer.PropertyChanged -= OnVisualizerPropertyChanged;
        }

        _subscribedVisualizer = visualizer;
        if (_subscribedVisualizer is not null)
        {
            _subscribedVisualizer.PropertyChanged += OnVisualizerPropertyChanged;
        }
    }

    private void SubscribeTheme(ThemeManager? theme)
    {
        if (ReferenceEquals(_subscribedTheme, theme))
        {
            return;
        }

        if (_subscribedTheme is not null)
        {
            _subscribedTheme.PropertyChanged -= OnThemePropertyChanged;
        }

        _subscribedTheme = theme;
        if (_subscribedTheme is not null)
        {
            _subscribedTheme.PropertyChanged += OnThemePropertyChanged;
        }
    }

    private void OnVisualizerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(VisualizerViewModel.GpuSummary)
                or nameof(VisualizerViewModel.RenderResolutionSummary)
                or nameof(VisualizerViewModel.IsHardwareAccelerationEnabled)
                or nameof(VisualizerViewModel.RenderMode)
                or nameof(VisualizerViewModel.QualityPreference)
                or nameof(VisualizerViewModel.QualityPresetDescription)
                or nameof(VisualizerViewModel.FrameRateCap)
                or nameof(VisualizerViewModel.Capabilities)
                or nameof(VisualizerViewModel.RequiresRestartForHardware)
                or nameof(VisualizerViewModel.IsRenderModeLockedByStartup)
                or nameof(VisualizerViewModel.IsQualityLockedByStartup)
                or nameof(VisualizerViewModel.IsFrameRateLockedByStartup)
                or nameof(VisualizerViewModel.StartupOverrideNotice))
        {
            SyncFromViewModel();
        }
    }

    private void OnThemePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(ThemeManager.ActivePalette)
                or nameof(ThemeManager.PrimaryAccentBrush)
                or nameof(ThemeManager.CardBorderBrush)
                or nameof(ThemeManager.TextPrimaryBrush)
                or nameof(ThemeManager.TextSecondaryBrush)
                or nameof(ThemeManager.TextMutedBrush))
        {
            SyncFromViewModel();
        }
    }

    private void SyncFromViewModel()
    {
        VisualizerViewModel? visualizer = Visualizer;
        _isSyncing = true;
        try
        {
            GpuSummaryText.Text = visualizer?.GpuSummary ?? string.Empty;

            string resolutionSummary = visualizer?.RenderResolutionSummary ?? string.Empty;
            RenderResolutionText.Text = resolutionSummary;
            RenderResolutionText.Visibility = string.IsNullOrWhiteSpace(resolutionSummary)
                ? Visibility.Collapsed
                : Visibility.Visible;

            HardwareAccelerationSwitch.IsOn = visualizer?.IsHardwareAccelerationEnabled ?? false;
            HardwareAccelerationSwitch.IsEnabled = visualizer is not null && !visualizer.IsRenderModeLockedByStartup;

            UpdatePillGroup(
                _qualityButtons,
                visualizer?.QualityPreference,
                visualizer is not null && !visualizer.IsQualityLockedByStartup);
            QualityDescriptionText.Text = visualizer?.QualityPresetDescription ?? string.Empty;

            UpdatePillGroup(
                _frameRateButtons,
                visualizer?.FrameRateCap,
                visualizer is not null && !visualizer.IsFrameRateLockedByStartup);

            (string notice, bool isWarning) = GetNotice(visualizer);
            NoticeText.Text = notice;
            NoticeText.Foreground = isWarning
                ? _warningBrush
                : (Brush?)Theme?.TextMutedBrush ?? _fallbackTextSecondaryBrush;
            NoticeText.Visibility = string.IsNullOrEmpty(notice)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void UpdatePillGroup<T>(
        (Button Button, T Value)[] buttons,
        T? selectedValue,
        bool isEnabled)
        where T : struct, Enum
    {
        Brush selectedBorder = (Brush?)Theme?.PrimaryAccentBrush ?? _fallbackAccentBrush;
        Brush unselectedBorder = (Brush?)Theme?.CardBorderBrush ?? _fallbackBorderBrush;
        Brush selectedForeground = (Brush?)Theme?.TextPrimaryBrush ?? _fallbackTextPrimaryBrush;
        Brush unselectedForeground = (Brush?)Theme?.TextSecondaryBrush ?? _fallbackTextSecondaryBrush;

        foreach ((Button button, T value) in buttons)
        {
            bool isSelected = selectedValue.HasValue && EqualityComparer<T>.Default.Equals(value, selectedValue.Value);
            button.IsEnabled = isEnabled;
            button.Background = isSelected ? _selectedPillBackgroundBrush : _unselectedPillBackgroundBrush;
            button.BorderBrush = isSelected ? selectedBorder : unselectedBorder;
            button.Foreground = isSelected ? selectedForeground : unselectedForeground;
        }
    }

    private static (string Text, bool IsWarning) GetNotice(VisualizerViewModel? visualizer)
    {
        if (visualizer is null)
        {
            return (string.Empty, false);
        }

        if (!string.IsNullOrWhiteSpace(visualizer.StartupOverrideNotice))
        {
            return (visualizer.StartupOverrideNotice, false);
        }

        if (visualizer.RequiresRestartForHardware)
        {
            return (RESTART_HARDWARE_NOTICE, true);
        }

        if (!string.IsNullOrWhiteSpace(visualizer.Capabilities.FallbackReason))
        {
            return (visualizer.Capabilities.FallbackReason, true);
        }

        return (string.Empty, false);
    }

    private void OnHardwareAccelerationToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncing || Visualizer is null)
        {
            return;
        }

        Visualizer.IsHardwareAccelerationEnabled = HardwareAccelerationSwitch.IsOn;
    }

    private void OnQualityPillClicked(object sender, RoutedEventArgs e)
    {
        if (Visualizer is null || sender is not Button clicked)
        {
            return;
        }

        foreach ((Button button, VisualizerQualityPreference value) in _qualityButtons)
        {
            if (ReferenceEquals(button, clicked))
            {
                Visualizer.QualityPreference = value;
                return;
            }
        }
    }

    private void OnFrameRatePillClicked(object sender, RoutedEventArgs e)
    {
        if (Visualizer is null || sender is not Button clicked)
        {
            return;
        }

        foreach ((Button button, VisualizerFrameRateCap value) in _frameRateButtons)
        {
            if (ReferenceEquals(button, clicked))
            {
                Visualizer.FrameRateCap = value;
                return;
            }
        }
    }
}
