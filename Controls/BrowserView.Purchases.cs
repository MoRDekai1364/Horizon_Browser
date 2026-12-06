using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using Horizon.Stealth.Services;
using Horizon.Stealth.Views;

namespace Horizon.Stealth.Controls;

public partial class BrowserView
{
    private sealed class PendingPurchase
    {
        public PurchaseRecord Record { get; init; } = new();
        public byte[]? ReceiptBytes { get; set; }
    }

    private static readonly Regex ConfirmationUrl = new(
        "(confirm|thank|success|receipt|complete|paid|order-status|orderstatus|invoice|purchase)",
        RegexOptions.IgnoreCase);

    private PendingPurchase? _pendingPurchase;
    private DispatcherTimer? _purchaseProbeTimer;
    private readonly Dictionary<string, int> _probeCounts = new();
    private readonly HashSet<string> _handledPurchaseKeys = new();

    private void InitializePurchaseDetection()
    {
        var core = MainWebView.CoreWebView2;
        core.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess) SchedulePurchaseProbe();
        };
        core.SourceChanged += (_, e) =>
        {
            if (!e.IsNewDocument) SchedulePurchaseProbe();
        };
    }

    private void SchedulePurchaseProbe()
    {
        _purchaseProbeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        _purchaseProbeTimer.Stop();
        _purchaseProbeTimer.Tick -= OnPurchaseProbeTimer;
        _purchaseProbeTimer.Tick += OnPurchaseProbeTimer;
        _purchaseProbeTimer.Start();
    }

    private void OnPurchaseProbeTimer(object? sender, EventArgs e)
    {
        _purchaseProbeTimer?.Stop();
        _ = ProbePurchaseAsync();
    }

    private static string Str(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
    }

    private async Task ProbePurchaseAsync()
    {
        try
        {
            if (_pendingPurchase != null) return;
            if (!SettingsService.Current.SpendTrackingEnabled || !VaultSecurity.HasVaultFile || !IsHttpsPage()) return;

            var source = MainWebView.Source;
            if (source == null) return;

            string pageKey = source.GetLeftPart(UriPartial.Path) + source.Query;
            bool recentFill = _lastFilledCardId != null && DateTime.UtcNow - _lastFilledCardUtc < TimeSpan.FromMinutes(90);
            if (!recentFill && !ConfirmationUrl.IsMatch(source.AbsolutePath)) return;

            _probeCounts.TryGetValue(pageKey, out int attempts);
            if (attempts >= 3) return;
            _probeCounts[pageKey] = attempts + 1;

            string json = await MainWebView.CoreWebView2.ExecuteScriptAsync(PurchaseProbeScript.Order);
            if (string.IsNullOrEmpty(json) || json == "null") return;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("isOrder", out var isOrder) || isOrder.ValueKind != JsonValueKind.True) return;

            var (amount, currencyFromText) = SpendingTracker.ParseMoney(Str(root, "totalText"));
            if (!amount.HasValue || amount.Value <= 0) return;

            string hint = Str(root, "currencyHint");
            string currency = currencyFromText ?? (hint.Length == 3 ? hint : SpendingTracker.BaseCurrency);
            string host = CurrentTopHost();
            if (host.StartsWith("www.")) host = host.Substring(4);
            string orderRef = Str(root, "orderRef");

            string dedupeKey = host + "|" + orderRef + "|" + amount.Value.ToString(CultureInfo.InvariantCulture);
            if (!_handledPurchaseKeys.Add(dedupeKey)) return;

            var lines = new List<string>();
            if (root.TryGetProperty("lines", out var lineArray) && lineArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var line in lineArray.EnumerateArray())
                {
                    string? text = line.GetString();
                    if (!string.IsNullOrWhiteSpace(text)) lines.Add(text);
                }
            }

            DateTime date = DateTime.Today;
            if (DateTime.TryParse(Str(root, "date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate)
                && parsedDate.Date <= DateTime.Today && parsedDate.Year >= 2000)
                date = parsedDate.Date;

            string merchant = Str(root, "merchant");
            if (merchant.Length == 0) merchant = host;

            var record = new PurchaseRecord
            {
                Merchant = merchant,
                Host = host,
                Url = source.GetLeftPart(UriPartial.Path),
                Amount = amount.Value,
                Currency = currency,
                BaseCurrency = SpendingTracker.BaseCurrency,
                Date = date,
                OrderRef = orderRef,
                DetailLines = lines,
                CardId = recentFill ? _lastFilledCardId ?? "" : ""
            };

            byte[]? pdf = await CaptureReceiptPdfAsync();
            if (pdf != null && VaultSecurity.IsUnlocked)
            {
                try
                {
                    record.ReceiptId = SpendingTracker.SaveReceipt(pdf);
                    pdf = null;
                }
                catch (Exception ex)
                {
                    LogService.RecordCrash(ex, "BrowserView.SaveReceipt");
                }
            }

            _pendingPurchase = new PendingPurchase { Record = record, ReceiptBytes = pdf };
            ShowPurchaseBar(record);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.ProbePurchase");
        }
    }

    private async Task<byte[]?> CaptureReceiptPdfAsync()
    {
        try
        {
            var core = MainWebView.CoreWebView2;
            var settings = core.Environment.CreatePrintSettings();
            settings.ShouldPrintBackgrounds = true;
            using var stream = await core.PrintToPdfStreamAsync(settings);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            if (memory.Length == 0 || memory.Length > 15 * 1024 * 1024) return null;
            return memory.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private void ShowPurchaseBar(PurchaseRecord record)
    {
        CardBarText.Text = "\U0001F9FE  Purchase detected: " + record.Merchant + "  " + record.Amount.ToString("N2") + " " + record.Currency + ". Add to spending?";
        CardBarPrimaryBtn.Content = "Review & add";
        CardBarSecondaryBtn.Content = "Not a purchase";
        CardBarSecondaryBtn.Visibility = Visibility.Visible;
        CardBar.Visibility = Visibility.Visible;
    }

    private void ResetBarLabels()
    {
        CardBarSecondaryBtn.Content = "Never for this site";
    }

    private void DiscardPendingPurchase(bool clearBar = true)
    {
        var pending = _pendingPurchase;
        if (pending == null) return;

        _pendingPurchase = null;
        pending.ReceiptBytes = null;
        if (!string.IsNullOrEmpty(pending.Record.ReceiptId)) SpendingTracker.DeleteReceipt(pending.Record.ReceiptId);
        ResetBarLabels();
        if (clearBar) HideCardBar();
    }

    private static bool IsDuplicatePurchase(PurchaseRecord p)
    {
        return VaultService.Ledger.Any(x =>
            x.Host == p.Host &&
            ((p.OrderRef.Length > 0 && x.OrderRef.Equals(p.OrderRef, StringComparison.OrdinalIgnoreCase)) ||
             (p.OrderRef.Length == 0 && x.Amount == p.Amount && x.Currency == p.Currency && x.Date.Date == p.Date.Date)));
    }

    private async Task CommitPurchaseAsync()
    {
        var pending = _pendingPurchase;
        if (pending == null) return;

        var owner = Window.GetWindow(this);
        if (VaultService.IsLocked && !await VaultService.UnlockAsync()) return;

        var edited = PurchaseDialog.Show(owner, pending.Record, true);
        if (edited == null) return;

        if (IsDuplicatePurchase(edited) &&
            System.Windows.MessageBox.Show(owner, "A similar purchase is already recorded. Add this one anyway?", "Horizon Vault",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        if (string.IsNullOrEmpty(edited.ReceiptId) && pending.ReceiptBytes != null)
        {
            try
            {
                edited.ReceiptId = SpendingTracker.SaveReceipt(pending.ReceiptBytes);
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "BrowserView.CommitReceipt");
            }
        }

        if (!VaultService.AddPurchase(edited))
        {
            System.Windows.MessageBox.Show(owner, "The purchase could not be saved.", "Horizon Vault");
            return;
        }

        _pendingPurchase = null;
        pending.ReceiptBytes = null;
        ResetBarLabels();
        HideCardBar();
    }

    private async Task<decimal> ReadCheckoutTotalBaseAsync()
    {
        try
        {
            string json = await MainWebView.CoreWebView2.ExecuteScriptAsync(PurchaseProbeScript.Total);
            if (string.IsNullOrEmpty(json) || json == "null") return 0m;

            using var doc = JsonDocument.Parse(json);
            var (amount, currencyFromText) = SpendingTracker.ParseMoney(Str(doc.RootElement, "totalText"));
            if (!amount.HasValue || amount.Value <= 0) return 0m;

            string hint = Str(doc.RootElement, "currencyHint");
            string currency = currencyFromText ?? (hint.Length == 3 ? hint : SpendingTracker.BaseCurrency);
            string baseCurrency = SpendingTracker.BaseCurrency;
            if (currency == baseCurrency) return amount.Value;

            var rate = await SpendingTracker.GetRateAsync(currency, baseCurrency, DateTime.Today);
            return rate.HasValue ? Math.Round(amount.Value * rate.Value, 2) : 0m;
        }
        catch
        {
            return 0m;
        }
    }
}