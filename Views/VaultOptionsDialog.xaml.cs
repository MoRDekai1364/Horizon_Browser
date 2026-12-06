using System.Windows;
using System.Windows.Input;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public partial class VaultOptionsDialog : Window
{
    private VaultOptionsDialog()
    {
        InitializeComponent();
        TxtAutoLock.Text = Math.Clamp(SettingsService.Current.VaultAutoLockMinutes, 0, 120).ToString();
        ChkCvv.IsChecked = SettingsService.Current.CvvProtected;
    }

    public static async Task ShowAsync(Window? owner)
    {
        if (!VaultSecurity.HasVaultFile)
        {
            System.Windows.MessageBox.Show("The vault is not protected yet. Add a card first and Horizon will ask you to protect it.",
                "Horizon Vault");
            return;
        }

        if (VaultService.IsLocked && !await VaultService.UnlockAsync()) return;

        var dialog = new VaultOptionsDialog();
        if (owner != null && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        dialog.ShowDialog();
    }

    private void ShowStatus(string message)
    {
        TxtStatus.Text = message;
        TxtStatus.Visibility = Visibility.Visible;
    }

    private async void BtnPin_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        bool ok = await VaultSecurity.ChangePinAsync(this);
        IsEnabled = true;
        ShowStatus(ok ? "PIN saved." : "The PIN was not changed.");
    }

    private async void BtnHello_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        bool ok = await VaultSecurity.RefreshHelloAsync(this);
        IsEnabled = true;
        ShowStatus(ok ? "Windows Hello was set up again." : "Windows Hello was not changed.");
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(TxtAutoLock.Text.Trim(), out int minutes) || minutes < 0 || minutes > 120)
        {
            ShowStatus("The auto-lock time must be between 0 (immediate) and 120 minutes.");
            return;
        }

        SettingsService.Current.VaultAutoLockMinutes = minutes;
        SettingsService.Save();

        bool wantCvv = ChkCvv.IsChecked == true;
        if (wantCvv != SettingsService.Current.CvvProtected)
        {
            IsEnabled = false;
            bool ok = wantCvv
                ? await VaultService.EnableCvvProtectionAsync(this)
                : await VaultService.DisableCvvProtectionAsync(this);
            IsEnabled = true;

            if (!ok)
            {
                ChkCvv.IsChecked = !wantCvv;
                ShowStatus("The CVV setting was not changed.");
                return;
            }
        }

        DialogResult = true;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
} 