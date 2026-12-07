namespace Cantus.Client.Models;

/// <summary>
/// The listener's quality preference for the visualizer: adaptive (<see cref="Auto"/>)
/// or pinned to a fixed quality tier.
/// </summary>
public enum VisualizerQualityPreference
{
    Auto,
    Low,
    Medium,
    High,
}

public static class VisualizerQualityPreferenceExtensions
{
    public static string GetDisplayName(this VisualizerQualityPreference preference) => preference switch
    {
        VisualizerQualityPreference.Auto => "Auto",
        VisualizerQualityPreference.Low => "Low",
        VisualizerQualityPreference.Medium => "Medium",
        VisualizerQualityPreference.High => "High",
        _ => preference.ToString(),
    };
}
