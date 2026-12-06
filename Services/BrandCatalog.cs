using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Horizon.Stealth.Services;

public sealed class BrandEntry
{
    public string Name { get; init; } = "";
    public string Domain { get; init; } = "";
    public string Category { get; init; } = "";
    public bool IsBulgarian { get; init; }
    internal string[] Keys { get; init; } = Array.Empty<string>();

    public string Initial => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";

    public string Subtitle => Domain.Length > 0 ? Domain : Category;

    public System.Windows.Media.ImageSource? LogoSource => BrandLogoService.TryGetCached(Domain);

    public System.Windows.Visibility LogoVisibility =>
        LogoSource != null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public System.Windows.Visibility InitialVisibility =>
        LogoSource != null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    public System.Windows.Media.Brush AccentBrush => BrandLogoService.AccentFor(Domain, Name);
}

public static class BrandCatalog
{
    private sealed class FileModel
    {
        [JsonPropertyName("brands")]
        public List<RawBrand>? Brands { get; set; }
    }

    private sealed class RawBrand
    {
        [JsonPropertyName("n")] public string N { get; set; } = "";
        [JsonPropertyName("a")] public List<string>? A { get; set; }
        [JsonPropertyName("c")] public List<string>? C { get; set; }
        [JsonPropertyName("r")] public List<string>? R { get; set; }
        [JsonPropertyName("d")] public List<string>? D { get; set; }
    }

    private static readonly object _gate = new();
    private static List<BrandEntry>? _entries;

    private static readonly Dictionary<char, string> Translit = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e", ['ж'] = "zh",
        ['з'] = "z", ['и'] = "i", ['й'] = "y", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n",
        ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ф'] = "f",
        ['х'] = "h", ['ц'] = "ts", ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "sht", ['ъ'] = "a", ['ь'] = "y",
        ['ю'] = "yu", ['я'] = "ya", ['ы'] = "y", ['э'] = "e", ['ё'] = "e"
    };

    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        bool space = false;
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (Translit.TryGetValue(c, out var latin))
            {
                sb.Append(latin);
                space = false;
            }
            else if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
                space = false;
            }
            else if (!space && sb.Length > 0)
            {
                sb.Append(' ');
                space = true;
            }
        }
        return sb.ToString().Trim();
    }

    private static List<BrandEntry> Load()
    {
        lock (_gate)
        {
            if (_entries != null) return _entries;

            var list = new List<BrandEntry>();
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("brands.json");
                if (stream == null)
                {
                    LogService.Write("BRAND-ERR", "brands.json resource missing from build.");
                }
                else
                {
                    var model = JsonSerializer.Deserialize<FileModel>(stream);
                    foreach (var raw in model?.Brands ?? new List<RawBrand>())
                    {
                        if (string.IsNullOrWhiteSpace(raw.N)) continue;
                        var keys = new List<string>();
                        string main = Normalize(raw.N);
                        if (main.Length > 0) keys.Add(main);
                        foreach (var alias in raw.A ?? new List<string>())
                        {
                            string key = Normalize(alias);
                            if (key.Length > 0 && !keys.Contains(key)) keys.Add(key);
                        }

                        list.Add(new BrandEntry
                        {
                            Name = raw.N.Trim(),
                            Domain = raw.D != null && raw.D.Count > 0 ? raw.D[0] : "",
                            Category = raw.C != null && raw.C.Count > 0 ? raw.C[0].Replace('_', ' ') : "",
                            IsBulgarian = raw.R != null && raw.R.Contains("bg"),
                            Keys = keys.ToArray()
                        });
                    }
                    LogService.Write("BRAND", "Catalog loaded: " + list.Count + " brands.");
                }
            }
            catch (Exception ex)
            {
                LogService.Write("BRAND-ERR", "Catalog load failed: " + ex.Message);
            }

            _entries = list;
            return list;
        }
    }

    public static void Preload() => Load();

    public static BrandEntry? FindInText(string? text)
    {
        string haystack = " " + Normalize(text) + " ";
        if (haystack.Trim().Length < 3) return null;

        BrandEntry? best = null;
        int bestLength = 0;
        foreach (var entry in Load())
        {
            foreach (string key in entry.Keys)
            {
                if (key.Length < 4 || key.Length <= bestLength) continue;
                if (haystack.Contains(" " + key + " ", StringComparison.Ordinal))
                {
                    best = entry;
                    bestLength = key.Length;
                }
            }
        }
        return best;
    }

    public static List<BrandEntry> Search(string? query, int max)
    {
        string q = Normalize(query);
        var results = new List<BrandEntry>();
        if (q.Length < 2) return results;

        var scored = new List<(BrandEntry Entry, int Score)>();
        foreach (var entry in Load())
        {
            int best = 0;
            foreach (string key in entry.Keys)
            {
                int score = 0;
                if (key == q) score = 100;
                else if (key.StartsWith(q, StringComparison.Ordinal)) score = 80;
                else if (key.Contains(" " + q, StringComparison.Ordinal)) score = 60;
                else if (key.Contains(q, StringComparison.Ordinal)) score = 40;
                if (score > best) best = score;
            }
            if (best == 0) continue;
            if (entry.IsBulgarian) best += 15;
            if (entry.Domain.Length > 0) best += 10;
            scored.Add((entry, best));
        }

        return scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Entry.Name.Length)
            .Take(max)
            .Select(s => s.Entry)
            .ToList();
    }
}