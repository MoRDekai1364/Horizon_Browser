using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Horizon.Stealth.Services;

public class PurchaseRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string CardId { get; set; } = "";
    public string CardLabel { get; set; } = "";
    public string Merchant { get; set; } = "";
    public string Host { get; set; } = "";
    public string Url { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public decimal? Rate { get; set; }
    public string BaseCurrency { get; set; } = "";
    public DateTime Date { get; set; } = DateTime.Today;
    public string OrderRef { get; set; } = "";
    public List<string> DetailLines { get; set; } = new();
    public string ReceiptId { get; set; } = "";
    public bool IsRefund { get; set; }
    public string Notes { get; set; } = "";

    public decimal? AmountIn(string baseCurrency)
    {
        decimal signed = IsRefund ? -Amount : Amount;
        if (string.Equals(Currency, baseCurrency, StringComparison.OrdinalIgnoreCase)) return signed;
        if (Rate.HasValue && string.Equals(BaseCurrency, baseCurrency, StringComparison.OrdinalIgnoreCase))
            return Math.Round(signed * Rate.Value, 2);
        return null;
    }

    [JsonIgnore]
    public string AmountDisplay => (IsRefund ? "-" : "") + Amount.ToString("N2") + " " + Currency;

    [JsonIgnore]
    public string BaseDisplay
    {
        get
        {
            var value = AmountIn(BaseCurrency);
            return value.HasValue ? value.Value.ToString("N2") + " " + BaseCurrency : "rate missing";
        }
    }

    [JsonIgnore]
    public string DateDisplay => Date.ToString("yyyy-MM-dd");
}

public sealed class LimitStatus
{
    public string BaseCurrency { get; set; } = "";
    public decimal Pending { get; set; }
    public string CardTitle { get; set; } = "";
    public decimal CardSpent { get; set; }
    public decimal? CardLimit { get; set; }
    public decimal OverallSpent { get; set; }
    public decimal? OverallLimit { get; set; }

    private bool Hit(decimal spent, decimal? limit)
    {
        if (!limit.HasValue) return false;
        return Pending > 0 ? spent + Pending > limit.Value : spent >= limit.Value;
    }

    public bool CardHit => Hit(CardSpent, CardLimit);
    public bool OverallHit => Hit(OverallSpent, OverallLimit);
    public bool AnyHit => CardHit || OverallHit;

    public string Describe()
    {
        var lines = new List<string>();
        if (CardHit) lines.Add($"{CardTitle}: {CardSpent:N2} of {CardLimit:N2} {BaseCurrency} used this period.");
        if (OverallHit) lines.Add($"All cards: {OverallSpent:N2} of {OverallLimit:N2} {BaseCurrency} used this period.");
        if (Pending > 0) lines.Add($"This purchase adds about {Pending:N2} {BaseCurrency}.");
        return string.Join("\n", lines);
    }
}

public static class SpendingTracker
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private const decimal BgnPerEur = 1.95583m;

    public static string BaseCurrency
    {
        get
        {
            string value = SettingsService.Current.SpendBaseCurrency;
            return string.IsNullOrWhiteSpace(value) ? "EUR" : value.Trim().ToUpperInvariant();
        }
    }

    public static (DateTime Start, DateTime End) PeriodFor(DateTime date)
    {
        int day = Math.Clamp(SettingsService.Current.SpendResetDay, 1, 28);
        var start = new DateTime(date.Year, date.Month, day);
        if (date.Date < start) start = start.AddMonths(-1);
        return (start, start.AddMonths(1));
    }

    public static decimal Spent(IEnumerable<PurchaseRecord> ledger, string? cardId, DateTime from, DateTime to, out int unconverted)
    {
        decimal total = 0m;
        unconverted = 0;
        string baseCurrency = BaseCurrency;
        foreach (var purchase in ledger)
        {
            if (purchase.Date.Date < from || purchase.Date.Date >= to) continue;
            if (cardId != null && purchase.CardId != cardId) continue;
            var value = purchase.AmountIn(baseCurrency);
            if (value.HasValue) total += value.Value;
            else unconverted++;
        }
        return total;
    }

    public static LimitStatus Evaluate(CardItem card, decimal pendingBase)
    {
        var (start, end) = PeriodFor(DateTime.Today);
        var ledger = VaultService.Ledger;
        return new LimitStatus
        {
            BaseCurrency = BaseCurrency,
            Pending = pendingBase,
            CardTitle = card.DisplayTitle,
            CardSpent = Spent(ledger, card.Id, start, end, out _),
            CardLimit = card.MonthlyLimit,
            OverallSpent = Spent(ledger, null, start, end, out _),
            OverallLimit = SettingsService.Current.SpendOverallLimit
        };
    }

    public static async Task<decimal?> GetRateAsync(string from, string to, DateTime date)
    {
        var primary = await GetRateFromFrankfurterDevAsync(from, to, date);
        if (primary.HasValue) return primary;

        string f = from.Trim().ToUpperInvariant();
        string t = to.Trim().ToUpperInvariant();
        string day = date.Date > DateTime.Today ? "latest" : date.ToString("yyyy-MM-dd");

        var secondary = await GetRateFromUrlAsync($"https://api.frankfurter.app/{day}?from={f}&to={t}", t);
        if (secondary.HasValue) return secondary;

        if (date.Date >= DateTime.Today.AddDays(-2))
            return await GetRateFromUrlAsync($"https://open.er-api.com/v6/latest/{f}", t);

        return null;
    }

    private static async Task<decimal?> GetRateFromUrlAsync(string url, string to)
    {
        try
        {
            using var response = await Http.GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("rates", out var rates) && rates.TryGetProperty(to.ToUpperInvariant(), out var value))
                return value.GetDecimal();
        }
        catch
        {
        }
        return null;
    }

    private static async Task<decimal?> GetRateFromFrankfurterDevAsync(string from, string to, DateTime date)   
    {
        from = from.Trim().ToUpperInvariant();
        to = to.Trim().ToUpperInvariant();
        if (from == to) return 1m;

        if (from == "BGN")
        {
            var viaEur = await GetRateAsync("EUR", to, date);
            return viaEur.HasValue ? viaEur.Value / BgnPerEur : null;
        }
        if (to == "BGN")
        {
            var viaEur = await GetRateAsync(from, "EUR", date);
            return viaEur.HasValue ? viaEur.Value * BgnPerEur : null;
        }

        try
        {
            string day = date.Date > DateTime.Today ? "latest" : date.ToString("yyyy-MM-dd");
            string url = $"https://api.frankfurter.dev/v1/{day}?base={from}&symbols={to}";
            using var response = await Http.GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("rates", out var rates) && rates.TryGetProperty(to, out var value))
                return value.GetDecimal();
        }
        catch
        {
        }
        return null;
    }

    private static readonly (string Token, string Iso)[] CurrencyTokens =
    {
        ("EUR", "EUR"), ("USD", "USD"), ("GBP", "GBP"), ("BGN", "BGN"), ("RON", "RON"), ("CHF", "CHF"),
        ("CZK", "CZK"), ("PLN", "PLN"), ("HUF", "HUF"), ("SEK", "SEK"), ("NOK", "NOK"), ("DKK", "DKK"),
        ("TRY", "TRY"), ("CAD", "CAD"), ("AUD", "AUD"), ("JPY", "JPY"),
        ("\u20AC", "EUR"), ("$", "USD"), ("\u00A3", "GBP"), ("\u043B\u0432", "BGN"), ("lei", "RON"),
        ("z\u0142", "PLN"), ("K\u010D", "CZK"), ("\u20BA", "TRY"), ("\u00A5", "JPY")
    };

    public static string? DetectCurrency(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        foreach (var (token, iso) in CurrencyTokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase)) return iso;
        }
        return null;
    }

    public static decimal? ParseNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Replace("\u00A0", "").Replace(" ", "").Trim();
        int lastDot = s.LastIndexOf('.');
        int lastComma = s.LastIndexOf(',');

        if (lastDot >= 0 && lastComma >= 0)
        {
            bool dotIsDecimal = lastDot > lastComma;
            s = dotIsDecimal ? s.Replace(",", "") : s.Replace(".", "").Replace(',', '.');
        }
        else if (lastComma >= 0)
        {
            bool single = s.IndexOf(',') == lastComma;
            int after = s.Length - lastComma - 1;
            s = single && after != 3 ? s.Replace(',', '.') : s.Replace(",", "");
        }
        else if (lastDot >= 0)
        {
            bool single = s.IndexOf('.') == lastDot;
            int after = s.Length - lastDot - 1;
            if (!single || after == 3) s = s.Replace(".", "");
        }

        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public static (decimal? Amount, string? Currency) ParseMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        var matches = Regex.Matches(text, @"\d[\d.,\u00A0 ]*\d|\d");
        decimal? amount = matches.Count > 0 ? ParseNumber(matches[matches.Count - 1].Value) : null;
        return (amount, DetectCurrency(text));
    }

    public static async Task<int> ReconvertAsync(IEnumerable<PurchaseRecord> ledger)
    {
        string target = BaseCurrency;
        int changed = 0;
        var cache = new Dictionary<string, decimal?>();

        foreach (var purchase in ledger.ToList())
        {
            if (string.Equals(purchase.Currency, target, StringComparison.OrdinalIgnoreCase)) continue;
            if (purchase.Rate.HasValue && string.Equals(purchase.BaseCurrency, target, StringComparison.OrdinalIgnoreCase)) continue;

            string key = purchase.Currency + ">" + target + "@" + purchase.Date.ToString("yyyy-MM-dd");
            if (!cache.TryGetValue(key, out var rate))
            {
                rate = await GetRateAsync(purchase.Currency, target, purchase.Date);
                cache[key] = rate;
            }

            if (rate.HasValue)
            {
                purchase.Rate = rate;
                purchase.BaseCurrency = target;
                changed++;
            }
        }
        return changed;
    }

    private static string CsvText(string? value)
    {
        string s = value ?? "";
        if (s.Length > 0 && "=+-@\t\r".IndexOf(s[0]) >= 0) s = "'" + s;
        if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0) s = "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    public static async Task<bool> ExportLedgerCsvAsync(string path)
    {
        if (!await VaultSecurity.ConfirmIdentityAsync()) return false;

        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Date,Merchant,Order,Card,Amount,Currency,Refund,Rate,BaseAmount,BaseCurrency,Details");
            foreach (var p in VaultService.Ledger.OrderBy(x => x.Date))
            {
                var baseAmount = p.AmountIn(p.BaseCurrency);
                sb.AppendLine(string.Join(",",
                    p.Date.ToString("yyyy-MM-dd"),
                    CsvText(p.Merchant),
                    CsvText(p.OrderRef),
                    CsvText(p.CardLabel),
                    (p.IsRefund ? -p.Amount : p.Amount).ToString("0.00", CultureInfo.InvariantCulture),
                    p.Currency,
                    p.IsRefund ? "yes" : "no",
                    p.Rate.HasValue ? p.Rate.Value.ToString("0.######", CultureInfo.InvariantCulture) : "",
                    baseAmount.HasValue ? baseAmount.Value.ToString("0.00", CultureInfo.InvariantCulture) : "",
                    p.BaseCurrency,
                    CsvText(string.Join(" ; ", p.DetailLines))));
            }
            File.WriteAllText(path, sb.ToString(), new System.Text.UTF8Encoding(true));
            return true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "SpendingTracker.ExportLedgerCsv");
            return false;
        }
    }

    public static string ReceiptsDir => Path.Combine(ConfigService.UserDataRoot, "Receipts");

    private static bool IsValidReceiptId(string? id)
    {
        return !string.IsNullOrEmpty(id) && id.Length == 32 && id.All(Uri.IsHexDigit);
    }

    public static string SaveReceipt(byte[] pdf)
    {
        Directory.CreateDirectory(ReceiptsDir);
        string id = Guid.NewGuid().ToString("N");
        File.WriteAllBytes(Path.Combine(ReceiptsDir, id + ".hzr"), VaultSecurity.EncryptBlob(pdf));
        return id;
    }

    public static void DeleteReceipt(string? id)
    {
        try
        {
            if (!IsValidReceiptId(id)) return;
            string path = Path.Combine(ReceiptsDir, id + ".hzr");
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    public static bool OpenReceipt(string? id)
    {
        try
        {
            if (!IsValidReceiptId(id)) return false;
            string path = Path.Combine(ReceiptsDir, id + ".hzr");
            if (!File.Exists(path)) return false;

            var plain = VaultSecurity.DecryptBlob(File.ReadAllBytes(path));
            if (plain == null) return false;

            string temp = Path.Combine(Path.GetTempPath(), "HorizonReceipt_" + id!.Substring(0, 8) + ".pdf");
            File.WriteAllBytes(temp, plain);
            Process.Start(new ProcessStartInfo(temp) { UseShellExecute = true });

            _ = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ =>
            {
                try { File.Delete(temp); } catch { }
            });
            return true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "SpendingTracker.OpenReceipt");
            return false;
        }
    }
}