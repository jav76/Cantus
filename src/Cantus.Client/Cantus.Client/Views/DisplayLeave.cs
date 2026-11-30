using System;
using System.Threading.Tasks;
using Cantus.Client.Services;
using Cantus.Client.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cantus.Client.Views;

/// <summary>The Leave button on a paired screen: confirm, unpair, and say so if the server was unreachable.</summary>
internal static class DisplayLeave
{
    public const string CONFIRM_TITLE = "Stop being a display?";
    public const string CONFIRM_BUTTON = "Leave";

    private static readonly ILogger _logger = ClientLoggingManager.CreateLogger(nameof(DisplayLeave));

    public static async Task ConfirmAndLeaveAsync(DisplayPairingViewModel? pairing, XamlRoot? xamlRoot)
    {
        if (pairing is null || !pairing.IsDisplay)
        {
            return;
        }

        try
        {
            ConfirmDialog confirm = new(
                CONFIRM_TITLE,
                $"{pairing.DisplayName} stops showing lyrics and is removed from its owner's displays. To show them here again, pair this screen again.",
                CONFIRM_BUTTON,
                "Cancel",
                ThemeManager.Instance);
            if (await ShowAsync(confirm, xamlRoot) != ContentDialogResult.Primary)
            {
                return;
            }

            if (await pairing.LeaveDisplayAsync() == DisplayLeaveStatus.Failed)
            {
                ConfirmDialog notice = new(
                    "Left without the server",
                    DisplayPairingViewModel.LEAVE_FAILED_MESSAGE,
                    null,
                    "OK",
                    ThemeManager.Instance);
                await ShowAsync(notice, xamlRoot);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Leaving as a display failed");
        }
    }

    private static Task<ContentDialogResult> ShowAsync(ContentDialog dialog, XamlRoot? xamlRoot)
    {
        if (xamlRoot is not null)
        {
            dialog.XamlRoot = xamlRoot;
        }

        return dialog.ShowAsync().AsTask();
    }
}
