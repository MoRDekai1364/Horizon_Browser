using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public partial class CardEditDialog : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    private const uint WdaExcludeFromCapture = 0x11;

    private readonly CardItem? _existing;
    private CardItem? _result;

    private CardEditDialog(CardItem? existing)
    {
        InitializeComponent();
        _existing = existing;

        SourceInitialized += (_, _) =>
        {
            try
            {
                SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, WdaExcludeFromCapture);
            }
            catch
            {
            }
        };

        if (existing != null)
        {
            TxtTitle.Text = "Edit Card";
            TxtNickname.Text = existing.Nickname;
            TxtHolder.Text = existing.Holder;
            TxtNumber.Text = CardBrand.Format(existing.Number);
            TxtMonth.Text = existing.ExpMonth > 0 ? existing.ExpMonth.ToString("00") : "";
            TxtYear.Text = existing.ExpYear > 0 ? (existing.ExpYear % 100).ToString("00") : "";
            PbCvv.Password = existing.Cvv;
            TxtNotes.Text = existing.Notes;
            TxtLimit.Text = existing.MonthlyLimit.HasValue ? existing.MonthlyLimit.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "";
        }

        UpdateBrandLabel();
        Loaded += (_, _) => TxtNickname.Focus();
    }

    public static CardItem? Show(Window? owner, CardItem? existing)
    {
        var dialog = new CardEditDialog(existing);
        if (owner != null && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return dialog.ShowDialog() == true ? dialog._result : null;
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void UpdateBrandLabel()
    {
        string digits = CardBrand.Digits(TxtNumber.Text);
        if (digits.Length == 0)
        {
            TxtBrand.Text = "";
            return;
        }

        string text = CardBrand.Detect(digits);
        if (digits.Length >= 12)
        {
            text += CardBrand.IsValidLuhn(digits) ? "  \u2713 valid number" : "  \u2717 check the number";
        }
        TxtBrand.Text = text;
    }

    private void TxtNumber_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtBrand == null) return;
        UpdateBrandLabel();
    }

    private void TxtNumber_LostFocus(object sender, RoutedEventArgs e)
    {
        string digits = CardBrand.Digits(TxtNumber.Text);
        if (digits.Length > 0) TxtNumber.Text = CardBrand.Format(digits);
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        string digits = CardBrand.Digits(TxtNumber.Text);
        if (digits.Length < 12 || digits.Length > 19 || !CardBrand.IsValidLuhn(digits))
        {
            ShowError("The card number is not valid.");
            return;
        }

        if (!int.TryParse(TxtMonth.Text.Trim(), out int month) || month < 1 || month > 12)
        {
            ShowError("The expiry month must be 1 to 12.");
            return;
        }

        if (!int.TryParse(TxtYear.Text.Trim(), out int year))
        {
            ShowError("Enter the expiry year.");
            return;
        }
        if (year < 100) year += 2000;
        if (year < 2000 || year > 2100)
        {
            ShowError("The expiry year is not valid.");
            return;
        }

        string cvv = PbCvv.Password.Trim();
        if (cvv.Length > 0 && (cvv.Length < 3 || cvv.Length > 4 || !cvv.All(char.IsDigit)))
        {
            ShowError("The CVV must be 3 or 4 digits.");
            return;
        }

        decimal? limit = null;
        string limitText = TxtLimit.Text.Trim().Replace(',', '.');
        if (limitText.Length > 0)
        {
            if (!decimal.TryParse(limitText, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var parsedLimit) || parsedLimit <= 0)
            {
                ShowError("The monthly limit must be a positive number.");
                return;
            }
            limit = parsedLimit;
        }

        _result = new CardItem
        {
            Id = _existing?.Id ?? Guid.NewGuid().ToString("N"),
            Nickname = TxtNickname.Text.Trim(),
            Holder = TxtHolder.Text.Trim(),
            Number = digits,
            ExpMonth = month,
            ExpYear = year,
            Cvv = cvv,
            CvvSealed = cvv.Length == 0 ? _existing?.CvvSealed ?? "" : "",
            Notes = TxtNotes.Text.Trim(),
            MonthlyLimit = limit,
            DateAdded = _existing?.DateAdded ?? DateTime.Now
        };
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