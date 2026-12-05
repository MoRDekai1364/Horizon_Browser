using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public partial class SpendingSettingsDialog : Window
{
    private SpendingSettingsDialog()
    {
        InitializeComponent();
        var s = SettingsService.Current;
        ChkTracking.IsChecked = s.SpendTrackingEnabled;
        TxtBase.Text = SpendingTracker.BaseCurrency;
        TxtOverall.Text = s.SpendOverallLimit.HasValue ? s.SpendOverallLimit.Value.ToString("0.##", CultureInfo.InvariantCulture) : "";
        TxtResetDay.Text = Math.Clamp(s.SpendResetDay, 1, 28).ToString();
        CboMode.SelectedIndex = s.SpendLimitRequiresAuth ? 1 : 0;
    }

    public static bool Show(Window? owner)
    {
        var dialog = new SpendingSettingsDialog();
        if (owner != null && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return dialog.ShowDialog() == true;
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        string baseCurrency = TxtBase.Text.Trim().ToUpperInvariant();
        if (baseCurrency.Length != 3 || !baseCurrency.All(char.IsLetter))
        {
            ShowError("The currency must be a 3-letter code such as EUR.");
            return;
        }

        decimal? overall = null;
        string overallText = TxtOverall.Text.Trim().Replace(',', '.');
        if (overallText.Length > 0)
        {
            if (!decimal.TryParse(overallText, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            {
                ShowError("The overall limit must be a positive number.");
                return;
            }
            overall = parsed;
        }

        if (!int.TryParse(TxtResetDay.Text.Trim(), out int day) || day < 1 || day > 28)
        {
            ShowError("The period day must be between 1 and 28.");
            return;
        }

        var s = SettingsService.Current;
        s.SpendTrackingEnabled = ChkTracking.IsChecked == true;
        s.SpendBaseCurrency = baseCurrency;
        s.SpendOverallLimit = overall;
        s.SpendResetDay = day;
        s.SpendLimitRequiresAuth = CboMode.SelectedIndex == 1;
        SettingsService.Save();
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