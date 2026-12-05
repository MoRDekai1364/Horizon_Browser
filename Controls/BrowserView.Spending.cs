using System.Windows;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Controls;

public partial class BrowserView
{
    private decimal _pendingCheckoutBase;

    private async Task<bool> CheckSpendingLimitAsync(CardItem card, Window? owner)
    {
        if (!SettingsService.Current.SpendTrackingEnabled) return true;

        var status = SpendingTracker.Evaluate(card, _pendingCheckoutBase);
        if (!status.AnyHit) return true;

        string message = status.Describe() + "\n\nUse this card anyway?";
        var answer = owner != null
            ? System.Windows.MessageBox.Show(owner, message, "Spending limit", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : System.Windows.MessageBox.Show(message, "Spending limit", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return false;

        if (SettingsService.Current.SpendLimitRequiresAuth) return await VaultSecurity.ConfirmIdentityAsync();
        return true;
    }
}