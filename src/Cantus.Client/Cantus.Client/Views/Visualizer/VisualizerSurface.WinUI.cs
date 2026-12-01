#if !HAS_UNO
using Microsoft.UI.Xaml.Controls;

namespace Cantus.Client.Views;

/// <summary>
/// The WinAppSDK head has no visualizer renderer yet: this placeholder only
/// reports that, so the view never paints and the toggle stays hidden.
/// </summary>
public sealed partial class VisualizerSurface : Grid
{
    public static bool IsSupported => false;
}
#endif
