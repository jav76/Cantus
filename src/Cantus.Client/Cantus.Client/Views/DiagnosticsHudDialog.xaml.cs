using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;

namespace Cantus.Client.Views;

public sealed partial class DiagnosticsHudDialog : ContentDialog
{
    public LyricsViewModel ViewModel { get; }

    public PlaybackTransport Transport { get; }

    public PlaybackTiming Timing { get; }

    public SessionViewModel Session { get; }

    public ThemeManager Theme { get; }

    public ResponsiveLayoutManager Layout { get; }

    public VisualizerViewModel Visualizer { get; }

    public Brush WarningBrush => ServerSettingsEntry.WarningBrush;

    public DiagnosticsHudDialog(LyricsViewModel viewModel)
    {
        ViewModel = viewModel;
        Transport = viewModel.Transport;
        Timing = viewModel.Timing;
        Session = viewModel.Session;
        Theme = viewModel.Theme;
        Layout = viewModel.Layout;
        Visualizer = viewModel.Visualizer;
        InitializeComponent();
        DialogLightDismiss.Enable(this);
    }

    public string GetLatencySkewText(long? rtt = null, long? skew = null)
    {
        long r = rtt.GetValueOrDefault();
        long s = skew.GetValueOrDefault();
        return $"{r}ms / {ClockSkewText.Format(s)}";
    }

    public Brush GetSkewBrush(long? skew, Brush normal) =>
        ClockSkewText.IsLarge(skew.GetValueOrDefault()) ? ServerSettingsEntry.WarningBrush : normal;

    public string GetSkewWarning(long? skew = null) => ClockSkewText.GetWarning(skew.GetValueOrDefault());

    public Visibility GetSkewWarningVisibility(long? skew = null) =>
        ClockSkewText.IsLarge(skew.GetValueOrDefault()) ? Visibility.Visible : Visibility.Collapsed;

    public string GetPollerCadenceText(string? status = null, int? intervalMs = null)
    {
        string st = !string.IsNullOrEmpty(status) ? status : "Idle";
        int ms = intervalMs.GetValueOrDefault(1500);
        return $"{st} ({ms}ms)";
    }

    public string GetVolumeText(int? volume = null)
    {
        return volume.HasValue ? $"{volume.Value}%" : "N/A";
    }

    public string GetRenderResolutionText(string? summary = null) =>
        !string.IsNullOrEmpty(summary) ? summary : "Pending";

    public string GetVisualizerModeText(
        VisualizerState state,
        VisualizerQualityPreference quality,
        VisualizerFrameRateCap frameRateCap,
        VisualizerScene activeScene) =>
        $"{state} | Quality: {quality.GetDisplayName()} | Cap: {frameRateCap.GetDisplayName()} | Scene: {activeScene}";

    public string GetVisualizerFallbackText(VisualizerGpuCapabilities capabilities) =>
        !string.IsNullOrEmpty(capabilities.FallbackReason)
            ? $"Fallback: {capabilities.FallbackReason}"
            : string.Empty;

    public Visibility GetVisualizerFallbackVisibility(VisualizerGpuCapabilities capabilities) =>
        !string.IsNullOrEmpty(capabilities.FallbackReason)
            ? Visibility.Visible
            : Visibility.Collapsed;
}
