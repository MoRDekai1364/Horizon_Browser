using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public partial class MemberCardDialog : Window
{
    public sealed class Result
    {
        public MemberCard Card { get; init; } = new();
        public string? NewPin { get; init; }
        public bool RemovePin { get; init; }
    }

    private readonly MemberCard? _existing;
    private Result? _result;
    private bool _suppressSuggest;
    private readonly DispatcherTimer _logoTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private MemberCardDialog(MemberCard? existing)
    {
        InitializeComponent();
        _existing = existing;

        _ = Task.Run(BrandCatalog.Preload);
        _logoTimer.Tick += (_, _) =>
        {
            _logoTimer.Stop();
            StartLogoFetches();
        };
        Closed += (_, _) => _logoTimer.Stop();

        CmbFormat.ItemsSource = MemberCardService.Formats;
        CmbFormat.SelectedItem = "QR";

        if (existing != null)
        {
            TxtTitle.Text = "Edit Member Card";
            TxtName.Text = existing.Name;
            TxtNumber.Text = existing.Number;
            TxtDomain.Text = existing.Domain;
            TxtNotes.Text = existing.Notes;
            if (MemberCardService.Formats.Contains(existing.Format)) CmbFormat.SelectedItem = existing.Format;

            if (existing.HasPin)
            {
                TxtPinHint.Visibility = Visibility.Visible;
                ChkRemovePin.Visibility = Visibility.Visible;
            }
        }

        _suppressSuggest = existing != null;
        Loaded += (_, _) =>
        {
            TxtName.Focus();
            _suppressSuggest = false;
        };
    }

    private void TxtName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSuggest) return;

        var results = BrandCatalog.Search(TxtName.Text, 8);
        LstSuggest.Width = Math.Max(240, TxtName.ActualWidth);
        LstSuggest.ItemsSource = results;
        LstSuggest.SelectedIndex = -1;
        PopSuggest.IsOpen = results.Count > 0 && TxtName.IsKeyboardFocused;

        _logoTimer.Stop();
        if (results.Count > 0) _logoTimer.Start();
    }

    private void StartLogoFetches()
    {
        if (LstSuggest.ItemsSource is not List<BrandEntry> entries) return;

        foreach (var entry in entries)
        {
            if (entry.Domain.Length == 0 || BrandLogoService.TryGetCached(entry.Domain) != null) continue;
            string domain = entry.Domain;
            _ = Task.Run(async () =>
            {
                if (!await BrandLogoService.EnsureAsync(domain)) return;
                await Dispatcher.BeginInvoke(new Action(RefreshSuggestionVisuals));
            });
        }
    }

    private void RefreshSuggestionVisuals()
    {
        if (!PopSuggest.IsOpen) return;
        var items = LstSuggest.ItemsSource;
        int selected = LstSuggest.SelectedIndex;
        LstSuggest.ItemsSource = null;
        LstSuggest.ItemsSource = items;
        LstSuggest.SelectedIndex = selected;
    }

    private void AcceptSuggestion()
    {
        if (LstSuggest.SelectedItem is not BrandEntry entry) return;

        _suppressSuggest = true;
        TxtName.Text = entry.Name;
        TxtName.CaretIndex = TxtName.Text.Length;
        _suppressSuggest = false;

        TxtDomain.Text = entry.Domain;
        PopSuggest.IsOpen = false;
        TxtNumber.Focus();
    }

    private void TxtName_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!PopSuggest.IsOpen) return;

        int count = LstSuggest.Items.Count;
        if (e.Key == Key.Down)
        {
            LstSuggest.SelectedIndex = Math.Min(count - 1, LstSuggest.SelectedIndex + 1);
            LstSuggest.ScrollIntoView(LstSuggest.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            LstSuggest.SelectedIndex = Math.Max(0, LstSuggest.SelectedIndex - 1);
            LstSuggest.ScrollIntoView(LstSuggest.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && LstSuggest.SelectedIndex >= 0)
        {
            AcceptSuggestion();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            PopSuggest.IsOpen = false;
            e.Handled = true;
        }
    }

    private void TxtName_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        PopSuggest.IsOpen = false;
    }

    private void LstSuggest_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (LstSuggest.SelectedItem is BrandEntry) AcceptSuggestion();
    }

    public static Result? Show(Window? owner, MemberCard? existing)
    {
        var dialog = new MemberCardDialog(existing);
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

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtName.Text.Trim();
        string number = TxtNumber.Text.Trim();
        string format = CmbFormat.SelectedItem as string ?? "QR";
        string pin = PbPin.Password;
        bool removePin = ChkRemovePin.IsChecked == true;

        if (name.Length == 0)
        {
            ShowError("Enter a name.");
            return;
        }

        string domain = BrandLogoService.Clean(TxtDomain.Text);
        if (domain.Length > 0 && !BrandLogoService.IsValidDomain(domain))
        {
            ShowError("The website domain is not valid (example: kaufland.bg).");
            return;
        }

        if (number.Length == 0)
        {
            ShowError("Enter the card number.");
            return;
        }

        if (!BarcodeRenderer.TryRender(number, format, 200, 100, out _, out string renderError))
        {
            ShowError("This value cannot be encoded as " + format + ": " + renderError);
            return;
        }

        if (pin.Length > 0)
        {
            if (removePin)
            {
                ShowError("Choose either a new PIN or removing the PIN.");
                return;
            }

            if (!MemberCardService.IsValidPin(pin))
            {
                ShowError("The PIN must be 4 to 12 digits.");
                return;
            }

            if (pin != PbPin2.Password)
            {
                ShowError("The PINs do not match.");
                return;
            }
        }

        _result = new Result
        {
            Card = new MemberCard
            {
                Id = _existing?.Id ?? Guid.NewGuid().ToString("N"),
                Name = name,
                Number = number,
                Format = format,
                Domain = domain,
                Notes = TxtNotes.Text.Trim(),
                DateAdded = _existing?.DateAdded ?? DateTime.Now
            },
            NewPin = pin.Length > 0 ? pin : null,
            RemovePin = removePin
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