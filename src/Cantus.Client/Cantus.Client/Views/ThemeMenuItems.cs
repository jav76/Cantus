using System;
using System.Collections.Generic;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cantus.Client.Views;

/// <summary>
/// Builds and syncs the theme menu content: one radio item per mode in
/// <see cref="ThemeManager.AvailableModes"/>, a separator, then one toggle per
/// effect in <see cref="VisualEffectsViewModel.AvailableEffects"/>, then submenus
/// for VU meter level sources and visualizer performance settings. Every theme
/// menu uses this, so they list the same items in the same order.
/// </summary>
internal static class ThemeMenuItems
{
    private const string DESKTOP_GL_RESTART_TOOLTIP =
        "Switching desktop host OpenGL mode between hardware and software requires restarting the app.";

    private static readonly VisualizerRenderMode[] RENDER_MODES =
    [
        VisualizerRenderMode.Auto,
        VisualizerRenderMode.Hardware,
        VisualizerRenderMode.Software,
    ];

    private static readonly VisualizerQualityPreference[] QUALITY_PREFERENCES =
    [
        VisualizerQualityPreference.Auto,
        VisualizerQualityPreference.High,
        VisualizerQualityPreference.Medium,
        VisualizerQualityPreference.Low,
    ];

    private static readonly VisualizerFrameRateCap[] FRAME_RATE_CAPS =
    [
        VisualizerFrameRateCap.Auto,
        VisualizerFrameRateCap.Fps60,
        VisualizerFrameRateCap.Fps30,
        VisualizerFrameRateCap.Vsync,
    ];

    public static void Populate(
        IList<MenuFlyoutItemBase> items,
        string groupName,
        Action<ThemeMode> onThemeSelected,
        Action<VisualEffect, bool> onEffectToggled,
        Action<VuMeterSource> onMeterSourceSelected,
        Action<VisualizerRenderMode> onRenderModeSelected,
        Action<VisualizerQualityPreference> onQualitySelected,
        Action<VisualizerFrameRateCap> onFrameRateCapSelected)
    {
        foreach (ThemeMode mode in ThemeManager.AvailableModes)
        {
            RadioMenuFlyoutItem item = new()
            {
                Text = mode.GetDisplayName(),
                GroupName = groupName,
                Tag = mode,
            };
            item.Click += (sender, e) => onThemeSelected(mode);
            items.Add(item);
        }

        items.Add(new MenuFlyoutSeparator());

        foreach (VisualEffect effect in VisualEffectsViewModel.AvailableEffects)
        {
            ToggleMenuFlyoutItem toggle = new()
            {
                Text = effect.GetDisplayName(),
                Tag = effect,
            };
            toggle.Click += (sender, e) => onEffectToggled(effect, toggle.IsChecked);
            items.Add(toggle);
        }

        // Filled by Sync once the view model says which sources this platform has.
        items.Add(new MenuFlyoutSubItem
        {
            Text = "VU meter levels",
            Tag = new MeterSourceMenu($"{groupName}-VuMeter", onMeterSourceSelected),
            Visibility = Visibility.Collapsed,
        });

        items.Add(new MenuFlyoutSubItem
        {
            Text = "Visualizer performance",
            Tag = new VisualizerPerformanceMenu(
                groupName,
                onRenderModeSelected,
                onQualitySelected,
                onFrameRateCapSelected),
            Visibility = Visibility.Collapsed,
        });
    }

    public static void Sync(
        IEnumerable<MenuFlyoutItemBase> items,
        ThemeMode currentMode,
        VisualEffectsViewModel effects,
        VuMeterViewModel meter,
        VisualizerViewModel visualizer)
    {
        foreach (MenuFlyoutItemBase item in items)
        {
            if (item is RadioMenuFlyoutItem radio && radio.Tag is ThemeMode mode)
            {
                radio.IsChecked = mode == currentMode;
            }
            else if (item is ToggleMenuFlyoutItem toggle && toggle.Tag is VisualEffect effect)
            {
                toggle.IsChecked = effects.IsEnabled(effect);
            }
            else if (item is MenuFlyoutSubItem sub && sub.Tag is MeterSourceMenu menu)
            {
                SyncMeterSources(sub, menu, meter);
            }
            else if (item is MenuFlyoutSubItem perfSub && perfSub.Tag is VisualizerPerformanceMenu perfMenu)
            {
                SyncVisualizerPerformance(perfSub, perfMenu, visualizer);
            }
        }
    }

    private static void SyncMeterSources(MenuFlyoutSubItem sub, MeterSourceMenu menu, VuMeterViewModel meter)
    {
        sub.Visibility = meter.SourcePickerVisibility;
        if (sub.Items.Count == 0)
        {
            sub.Items.Add(new MenuFlyoutItem { IsEnabled = false });
            sub.Items.Add(new MenuFlyoutSeparator());
            foreach (VuMeterSource source in meter.AvailableSources)
            {
                RadioMenuFlyoutItem radio = new()
                {
                    Text = source.GetDisplayName(),
                    GroupName = menu.GroupName,
                    Tag = source,
                };
                radio.Click += (sender, e) => menu.OnSelected(source);
                sub.Items.Add(radio);
            }
        }

        foreach (MenuFlyoutItemBase child in sub.Items)
        {
            if (child is RadioMenuFlyoutItem radio && radio.Tag is VuMeterSource source)
            {
                radio.IsChecked = source == meter.SelectedSource;
            }
            else if (child is MenuFlyoutItem summary && child is not RadioMenuFlyoutItem)
            {
                summary.Text = meter.ModeSummary;
            }
        }
    }

    private static void SyncVisualizerPerformance(
        MenuFlyoutSubItem sub,
        VisualizerPerformanceMenu menu,
        VisualizerViewModel visualizer)
    {
        sub.Visibility = visualizer.IsRenderingSupported ? Visibility.Visible : Visibility.Collapsed;
        if (!visualizer.IsRenderingSupported)
        {
            return;
        }

        if (sub.Items.Count == 0)
        {
            PopulateVisualizerPerformanceItems(sub, menu);
        }

        string statusText = !string.IsNullOrWhiteSpace(visualizer.GpuSummary) && visualizer.GpuSummary != "None"
            ? visualizer.GpuSummary
            : "Auto (Hardware)";
        bool needsRestartNote = ShouldShowDesktopRestartNote(visualizer);

        foreach (MenuFlyoutItemBase child in sub.Items)
        {
            if (child is RadioMenuFlyoutItem radio)
            {
                switch (radio.Tag)
                {
                    case VisualizerRenderMode mode:
                        radio.IsChecked = mode == visualizer.RenderMode;
                        break;
                    case VisualizerQualityPreference quality:
                        radio.IsChecked = quality == visualizer.QualityPreference;
                        break;
                    case VisualizerFrameRateCap cap:
                        radio.IsChecked = cap == visualizer.FrameRateCap;
                        break;
                }
            }
            else if (child is MenuFlyoutItem item && item.Tag is VisualizerMenuRole role)
            {
                if (role == VisualizerMenuRole.StatusSummary)
                {
                    item.Text = statusText;
                }
                else if (role == VisualizerMenuRole.RestartNote)
                {
                    item.Visibility = needsRestartNote ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }
    }

    private static void PopulateVisualizerPerformanceItems(MenuFlyoutSubItem sub, VisualizerPerformanceMenu menu)
    {
        sub.Items.Add(new MenuFlyoutItem
        {
            IsEnabled = false,
            Tag = VisualizerMenuRole.StatusSummary,
        });
        sub.Items.Add(new MenuFlyoutSeparator());

        sub.Items.Add(new MenuFlyoutItem
        {
            Text = "Hardware acceleration",
            IsEnabled = false,
        });

        string renderGroup = $"{menu.GroupName}-VisRenderMode";
        foreach (VisualizerRenderMode mode in RENDER_MODES)
        {
            RadioMenuFlyoutItem radio = new()
            {
                Text = mode.GetDisplayName(),
                GroupName = renderGroup,
                Tag = mode,
            };
#if !__WASM__
            if (mode is VisualizerRenderMode.Hardware or VisualizerRenderMode.Software)
            {
                ToolTipService.SetToolTip(radio, DESKTOP_GL_RESTART_TOOLTIP);
            }
#endif
            radio.Click += (sender, e) => menu.OnRenderModeSelected(mode);
            sub.Items.Add(radio);
        }

        sub.Items.Add(new MenuFlyoutItem
        {
            Text = "Restart app to apply host GL mode",
            IsEnabled = false,
            Tag = VisualizerMenuRole.RestartNote,
            Visibility = Visibility.Collapsed,
        });

        sub.Items.Add(new MenuFlyoutSeparator());

        sub.Items.Add(new MenuFlyoutItem
        {
            Text = "Quality",
            IsEnabled = false,
        });

        string qualityGroup = $"{menu.GroupName}-VisQuality";
        foreach (VisualizerQualityPreference quality in QUALITY_PREFERENCES)
        {
            RadioMenuFlyoutItem radio = new()
            {
                Text = quality.GetDisplayName(),
                GroupName = qualityGroup,
                Tag = quality,
            };
            radio.Click += (sender, e) => menu.OnQualitySelected(quality);
            sub.Items.Add(radio);
        }

        sub.Items.Add(new MenuFlyoutSeparator());

        sub.Items.Add(new MenuFlyoutItem
        {
            Text = "Frame rate",
            IsEnabled = false,
        });

        string fpsGroup = $"{menu.GroupName}-VisFps";
        foreach (VisualizerFrameRateCap cap in FRAME_RATE_CAPS)
        {
            RadioMenuFlyoutItem radio = new()
            {
                Text = cap.GetDisplayName(),
                GroupName = fpsGroup,
                Tag = cap,
            };
            radio.Click += (sender, e) => menu.OnFrameRateCapSelected(cap);
            sub.Items.Add(radio);
        }
    }

    private static bool ShouldShowDesktopRestartNote(VisualizerViewModel visualizer)
    {
#if __WASM__
        return false;
#else
        return (visualizer.RenderMode == VisualizerRenderMode.Hardware
                && visualizer.Capabilities.Backend == VisualizerBackendKind.SkiaSoftware)
            || (visualizer.RenderMode == VisualizerRenderMode.Software
                && visualizer.Capabilities.IsHardwareAccelerated);
#endif
    }

    private enum VisualizerMenuRole
    {
        StatusSummary,
        RestartNote,
    }

    private sealed record MeterSourceMenu(string GroupName, Action<VuMeterSource> OnSelected);

    private sealed record VisualizerPerformanceMenu(
        string GroupName,
        Action<VisualizerRenderMode> OnRenderModeSelected,
        Action<VisualizerQualityPreference> OnQualitySelected,
        Action<VisualizerFrameRateCap> OnFrameRateCapSelected);
}
