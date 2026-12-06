using System.Text;
using System.Text.Json.Serialization;

namespace Horizon.Stealth.Services;

public class CardItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Nickname { get; set; } = "";
    public string Holder { get; set; } = "";
    public string Number { get; set; } = "";
    public int ExpMonth { get; set; }
    public int ExpYear { get; set; }
    public string Cvv { get; set; } = "";
    public string CvvSealed { get; set; } = "";
    public string Notes { get; set; } = "";
    public decimal? MonthlyLimit { get; set; }
    public DateTime DateAdded { get; set; } = DateTime.Now;

    [JsonIgnore]
    public string Brand => CardBrand.Detect(Number);

    [JsonIgnore]
    public bool HasCvv => !string.IsNullOrEmpty(Cvv) || !string.IsNullOrEmpty(CvvSealed);

    [JsonIgnore]
    public string Last4
    {
        get
        {
            string digits = CardBrand.Digits(Number);
            return digits.Length >= 4 ? digits.Substring(digits.Length - 4) : digits;
        }
    }

    [JsonIgnore]
    public string MaskedNumber => "\u2022\u2022\u2022\u2022 \u2022\u2022\u2022\u2022 \u2022\u2022\u2022\u2022 " + Last4;

    [JsonIgnore]
    public string DisplayTitle => !string.IsNullOrWhiteSpace(Nickname) ? Nickname : Brand + " " + Last4;

    [JsonIgnore]
    public string ExpiryDisplay => ExpMonth >= 1 && ExpMonth <= 12 ? $"{ExpMonth:00}/{ExpYear % 100:00}" : "--/--";

    [JsonIgnore]
    public DateTime ExpiryEnd => ExpMonth >= 1 && ExpMonth <= 12 && ExpYear >= 2000
        ? new DateTime(ExpYear, ExpMonth, 1).AddMonths(1).AddDays(-1)
        : DateTime.MaxValue;

    [JsonIgnore]
    public bool IsExpired => ExpiryEnd.Date < DateTime.Today;

    [JsonIgnore]
    public bool IsExpiringSoon => !IsExpired && ExpiryEnd.Date <= DateTime.Today.AddDays(60);
}

public static class CardBrand
{
    public static string Digits(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c >= '0' && c <= '9') sb.Append(c);
        }
        return sb.ToString();
    }

    public static bool IsValidLuhn(string digits)
    {
        if (digits.Length < 12) return false;
        int sum = 0;
        bool doubleIt = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int d = digits[i] - '0';
            if (doubleIt)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
            doubleIt = !doubleIt;
        }
        return sum % 10 == 0;
    }

    private static int Prefix(string digits, int length)
    {
        return digits.Length >= length ? int.Parse(digits.Substring(0, length)) : -1;
    }

    public static string Detect(string? number)
    {
        string d = Digits(number);
        if (d.Length == 0) return "Card";

        int p1 = Prefix(d, 1);
        int p2 = Prefix(d, 2);
        int p3 = Prefix(d, 3);
        int p4 = Prefix(d, 4);
        int p6 = Prefix(d, 6);

        if (p2 == 34 || p2 == 37) return "American Express";
        if (p1 == 4) return "Visa";
        if ((p2 >= 51 && p2 <= 55) || (p4 >= 2221 && p4 <= 2720)) return "Mastercard";
        if (p4 >= 3528 && p4 <= 3589) return "JCB";
        if (p4 == 6011 || p2 == 65 || (p3 >= 644 && p3 <= 649) || (p6 >= 622126 && p6 <= 622925)) return "Discover";
        if (p2 == 62) return "UnionPay";
        if ((p3 >= 300 && p3 <= 305) || p2 == 36 || p2 == 38 || p2 == 39) return "Diners Club";
        if (p2 == 50 || (p2 >= 56 && p2 <= 69)) return "Maestro";
        return "Card";
    }

    public static string Format(string? number)
    {
        string d = Digits(number);
        string brand = Detect(d);
        int[] groups;
        if (brand == "American Express" && d.Length == 15) groups = new[] { 4, 6, 5 };
        else if (brand == "Diners Club" && d.Length == 14) groups = new[] { 4, 6, 4 };
        else groups = new[] { 4, 4, 4, 4, 3 };

        var sb = new StringBuilder();
        int pos = 0;
        foreach (int g in groups)
        {
            if (pos >= d.Length) break;
            int take = Math.Min(g, d.Length - pos);
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(d, pos, take);
            pos += take;
        }
        if (pos < d.Length)
        {
            sb.Append(' ');
            sb.Append(d, pos, d.Length - pos);
        }
        return sb.ToString();
    }
}