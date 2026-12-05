using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public partial class PurchaseDialog : Window
{
    private sealed class CardChoice
    {
        public CardItem? Card { get; init; }
        public string Label { get; init; } = "";
        public override string ToString() => Label;
    }

    private readonly PurchaseRecord _source;
    private readonly string _base;
    private PurchaseRecord? _result;
    private bool _rateTouched;

    private PurchaseDialog(PurchaseRecord record, string baseCurrency, bool isNew)
    {
        InitializeComponent();
        _source = record;
        _base = baseCurrency;

        TxtTitle.Text = isNew ? "Add Purchase" : "Purchase";
        CboCurrency.ItemsSource = new[] { "EUR", "USD", "GBP", "BGN", "RON", "CHF", "CZK", "PLN", "HUF", "SEK", "NOK", "DKK", "TRY", "CAD", "AUD", "JPY" };
        CboCurrency.Text = string.IsNullOrWhiteSpace(record.Currency) ? baseCurrency : record.Currency;

        TxtMerchant.Text = record.Merchant;
        TxtAmount.Text = record.Amount > 0 ? record.Amount.ToString("0.##", CultureInfo.InvariantCulture) : "";
        TxtDate.Text = record.Date.ToString("yyyy-MM-dd");
        TxtOrder.Text = record.OrderRef;
        ChkRefund.IsChecked = record.IsRefund;
        TxtDetails.Text = string.Join(Environment.NewLine, record.DetailLines);
        TxtRate.Text = record.Rate.HasValue ? record.Rate.Value.ToString("0.######", CultureInfo.InvariantCulture) : "";

        CboCard.Items.Add(new CardChoice { Card = null, Label = "(not listed)" });
        CboCard.SelectedIndex = 0;
        foreach (var card in VaultService.Cards)
        {
            var choice = new CardChoice { Card = card, Label = card.DisplayTitle + "   \u2022\u2022\u2022\u2022 " + card.Last4 };
            CboCard.Items.Add(choice);
            if (card.Id == record.CardId) CboCard.SelectedItem = choice;
        }

        UpdateRateLabel();
        UpdateConverted();

        Loaded += (_, _) =>
        {
            TxtMerchant.Focus();
            if (TxtRate.Text.Length == 0) _ = RefreshRateAsync();
        };
    }

    public static PurchaseRecord? Show(Window? owner, PurchaseRecord record, bool isNew)
    {
        var dialog = new PurchaseDialog(record, SpendingTracker.BaseCurrency, isNew);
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

    private static bool TryParseDecimal(string text, out decimal value)
    {
        return decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private string CurrentCurrency() => (CboCurrency.Text ?? "").Trim().ToUpperInvariant();

    private void UpdateRateLabel()
    {
        TxtRateLabel.Text = "Rate to " + _base;
    }

    private void UpdateConverted()
    {
        if (TxtConverted == null) return;
        string currency = CurrentCurrency();
        if (!TryParseDecimal(TxtAmount.Text, out decimal amount))
        {
            TxtConverted.Text = "";
            return;
        }

        if (currency == _base)
        {
            TxtConverted.Text = "";
            return;
        }

        if (TryParseDecimal(TxtRate.Text, out decimal rate) && rate > 0)
            TxtConverted.Text = "= " + Math.Round(amount * rate, 2).ToString("N2") + " " + _base;
        else
            TxtConverted.Text = "Rate missing, this purchase will not count towards totals yet.";
    }

    private async Task RefreshRateAsync()
    {
        string currency = CurrentCurrency();
        if (currency.Length != 3) return;

        if (currency == _base)
        {
            TxtRate.Text = "";
            UpdateConverted();
            return;
        }

        if (!DateTime.TryParseExact(TxtDate.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            date = DateTime.Today;

        var rate = await SpendingTracker.GetRateAsync(currency, _base, date);
        if (rate.HasValue && !_rateTouched)
        {
            TxtRate.Text = rate.Value.ToString("0.######", CultureInfo.InvariantCulture);
        }
        else if (!rate.HasValue && TxtRate.Text.Length == 0)
        {
            TxtConverted.Text = "Could not fetch the rate. Enter it manually.";
            return;
        }
        UpdateConverted();
    }

    private void Amount_Changed(object sender, TextChangedEventArgs e) => UpdateConverted();

    private void Rate_Changed(object sender, TextChangedEventArgs e)
    {
        if (TxtRate.IsKeyboardFocusWithin) _rateTouched = true;
        UpdateConverted();
    }

    private void Currency_Changed(object sender, RoutedEventArgs e)
    {
        _rateTouched = false;
        _ = RefreshRateAsync();
    }

    private void Currency_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _rateTouched = false;
        _ = RefreshRateAsync();
    }

    private void Date_LostFocus(object sender, RoutedEventArgs e)
    {
        _rateTouched = false;
        _ = RefreshRateAsync();
    }

    private void BtnRate_Click(object sender, RoutedEventArgs e)
    {
        _rateTouched = false;
        _ = RefreshRateAsync();
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        string merchant = TxtMerchant.Text.Trim();
        if (merchant.Length == 0)
        {
            ShowError("Enter the merchant.");
            return;
        }

        if (!TryParseDecimal(TxtAmount.Text, out decimal amount) || amount <= 0)
        {
            ShowError("The amount must be a positive number.");
            return;
        }

        string currency = CurrentCurrency();
        if (currency.Length != 3 || !currency.All(char.IsLetter))
        {
            ShowError("The currency must be a 3-letter code such as EUR.");
            return;
        }

        if (!DateTime.TryParseExact(TxtDate.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            ShowError("The date must look like 2026-12-05.");
            return;
        }

        decimal? rate = null;
        if (currency != _base && TxtRate.Text.Trim().Length > 0)
        {
            if (!TryParseDecimal(TxtRate.Text, out decimal parsedRate) || parsedRate <= 0)
            {
                ShowError("The rate must be a positive number.");
                return;
            }
            rate = parsedRate;
        }

        var choice = CboCard.SelectedItem as CardChoice;
        var lines = TxtDetails.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        _result = new PurchaseRecord
        {
            Id = _source.Id,
            CardId = choice?.Card?.Id ?? "",
            CardLabel = choice?.Card != null ? choice.Card.DisplayTitle + " \u2022\u2022\u2022\u2022 " + choice.Card.Last4 : "",
            Merchant = merchant,
            Host = _source.Host,
            Url = _source.Url,
            Amount = amount,
            Currency = currency,
            Rate = rate,
            BaseCurrency = _base,
            Date = date,
            OrderRef = TxtOrder.Text.Trim(),
            DetailLines = lines,
            ReceiptId = _source.ReceiptId,
            IsRefund = ChkRefund.IsChecked == true,
            Notes = _source.Notes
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