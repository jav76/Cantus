using Cantus.Client.Services;
using Microsoft.UI.Xaml.Controls;

namespace Cantus.Client.Views;

/// <summary>
/// A themed message with an optional action. Close is the default button, so Enter never
/// confirms a destructive action by accident.
/// </summary>
public sealed partial class ConfirmDialog : ContentDialog
{
    /// <param name="primaryButtonText">The action; null shows only <paramref name="closeButtonText"/>.</param>
    public ConfirmDialog(string title, string message, string? primaryButtonText, string closeButtonText, ThemeManager theme)
    {
        Message = message;
        Theme = theme;
        this.InitializeComponent();
        Title = title;
        CloseButtonText = closeButtonText;
        if (primaryButtonText is not null)
        {
            PrimaryButtonText = primaryButtonText;
        }

        DialogLightDismiss.Enable(this);
    }

    public string Message { get; }

    public ThemeManager Theme { get; }
}
