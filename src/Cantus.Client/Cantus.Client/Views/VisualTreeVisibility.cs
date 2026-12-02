using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Cantus.Client.Views;

/// <summary>
/// Whether an element is really on screen. Every layout (standard, mobile, kiosk) stays
/// loaded at once with the inactive ones collapsed, and a collapsed layout keeps its last
/// size, so neither being loaded nor having a size tells.
/// </summary>
internal static class VisualTreeVisibility
{
    /// <summary>False while the element or any ancestor is collapsed, or it is not in a window.</summary>
    public static bool IsEffectivelyVisible(UIElement element)
    {
        if (element.XamlRoot is null)
        {
            return false;
        }

        DependencyObject? node = element;
        while (node is not null)
        {
            if (node is UIElement { Visibility: Visibility.Collapsed })
            {
                return false;
            }

            node = VisualTreeHelper.GetParent(node);
        }

        return true;
    }
}
