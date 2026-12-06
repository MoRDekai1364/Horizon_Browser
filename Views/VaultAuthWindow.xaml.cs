using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace Horizon.Stealth.Views;

public sealed class VaultAuthResult
{
    public bool UseHello { get; set; }
    public string? Pin { get; set; }
}

public partial class VaultAuthWindow : Window
{
    private readonly bool _setup;

    public VaultAuthResult? Result { get; private set; }

    private VaultAuthWindow(bool setup, bool helloAvailable, string? error)
    {
        InitializeComponent();
        _setup = setup;

        PnlSetup.Visibility = setup ? Visibility.Visible : Visibility.Collapsed;
        PnlUnlock.Visibility = setup ? Visibility.Collapsed : Visibility.Visible;

        if (setup)
        {
            TxtTitle.Text = "Protect your vault";
            TxtIntro.Text = "Choose how to unlock your saved passwords and cards. Windows Hello is the strongest option. A PIN also works as a backup if Windows Hello is ever reset.";
            BtnOk.Content = "Continue";

            if (helloAvailable)
            {
                ChkHello.IsChecked = true;
            }
            else
            {
                ChkHello.IsEnabled = false;
                ChkHello.IsChecked = false;
                ChkHello.Content = "Windows Hello (not set up on this PC)";
                BtnHelloSettings.Visibility = Visibility.Visible;
            }

            ChkPin.IsChecked = true;
            PnlPin.Visibility = Visibility.Visible;
        }
        else
        {
            TxtTitle.Text = "Unlock vault";
            TxtIntro.Text = "Enter your vault PIN to continue.";
            BtnOk.Content = "Unlock";
            BtnHello.Visibility = helloAvailable ? Visibility.Visible : Visibility.Collapsed;
        }

        if (!string.IsNullOrEmpty(error)) ShowError(error);

        Loaded += (_, _) =>
        {
            if (_setup) PbPin.Focus();
            else PbUnlock.Focus();
        };
    }

    public static VaultAuthResult? ShowSetup(Window? owner, bool helloAvailable)
    {
        var window = new VaultAuthWindow(true, helloAvailable, null);
        Attach(window, owner);
        return window.ShowDialog() == true ? window.Result : null;
    }

    public static string? ShowNewPin(Window? owner)
    {
        var window = new VaultAuthWindow(true, false, null);
        window.TxtTitle.Text = "Set a new PIN";
        window.TxtIntro.Text = "Choose a new PIN for your vault (6 to 16 digits).";
        window.ChkHello.IsChecked = false;
        window.ChkHello.Visibility = Visibility.Collapsed;
        window.BtnHelloSettings.Visibility = Visibility.Collapsed;
        window.ChkPin.IsChecked = true;
        window.ChkPin.Visibility = Visibility.Collapsed;
        window.BtnOk.Content = "Save PIN";
        Attach(window, owner);
        return window.ShowDialog() == true ? window.Result?.Pin : null;
    }

    public static VaultAuthResult? ShowUnlock(Window? owner, bool helloOffered, string? error)
    {
        var window = new VaultAuthWindow(false, helloOffered, error);
        Attach(window, owner);
        return window.ShowDialog() == true ? window.Result : null;
    }

    private static void Attach(Window window, Window? owner)
    {
        if (owner != null && owner.IsVisible)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void ChkPin_Changed(object sender, RoutedEventArgs e)
    {
        if (PnlPin == null) return;
        PnlPin.Visibility = ChkPin.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnHelloSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:signinoptions") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void BtnHello_Click(object sender, RoutedEventArgs e)
    {
        Result = new VaultAuthResult { UseHello = true };
        DialogResult = true;
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        if (!_setup)
        {
            if (string.IsNullOrEmpty(PbUnlock.Password))
            {
                ShowError("Enter your PIN.");
                return;
            }
            Result = new VaultAuthResult { Pin = PbUnlock.Password };
            DialogResult = true;
            return;
        }

        bool hello = ChkHello.IsChecked == true;
        bool pin = ChkPin.IsChecked == true;

        if (!hello && !pin)
        {
            ShowError("Choose Windows Hello, a PIN, or both.");
            return;
        }

        string? pinValue = null;
        if (pin)
        {
            string first = PbPin.Password;
            string second = PbPin2.Password;
            if (first.Length < 6 || first.Length > 16 || !first.All(char.IsDigit))
            {
                ShowError("The PIN must be 6 to 16 digits.");
                return;
            }
            if (first != second)
            {
                ShowError("The PINs do not match.");
                return;
            }
            pinValue = first;
        }

        if (hello && !pin)
        {
            var answer = MessageBox.Show(this,
                "Without a PIN, if Windows Hello is ever reset or removed, the vault cannot be opened again.\n\nContinue with Windows Hello only?",
                "Horizon Vault", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
        }

        Result = new VaultAuthResult { UseHello = hello, Pin = pinValue };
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

    private void BtnClose_Down(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}