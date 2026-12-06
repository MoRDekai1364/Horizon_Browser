using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Horizon.Stealth.Services;

public static class BrandLogoService
{
    private const int MinPixels = 32;
    private const int MissTtlDays = 7;

    private static readonly string _dir = Path.Combine(ConfigService.UserDataRoot, "brand_logos");
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly object _gate = new();
    private static readonly Dictionary<string, BitmapSource?> _memory = new();
    private static readonly Dictionary<string, Brush> _accent = new();
    private static readonly HashSet<string> _inflight = new();
    private static readonly HashSet<string> _failed = new();

    public static string Clean(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        string s = input.Trim().ToLowerInvariant();
        int scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) s = s[(scheme + 3)..];
        int cut = s.IndexOfAny(new[] { '/', '?', '#' });
        if (cut >= 0) s = s[..cut];
        if (s.StartsWith("www.", StringComparison.Ordinal)) s = s[4..];
        return s;
    }

    public static bool IsValidDomain(string domain)
    {
        if (domain.Length < 3 || domain.Length > 100) return false;
        if (!domain.Contains('.') || domain.StartsWith('.') || domain.EndsWith('.')) return false;
        return domain.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-');
    }

    private static string PathFor(string domain) => Path.Combine(_dir, domain + ".png");

    private static string MissPath(string domain) => Path.Combine(_dir, domain + ".miss");

    private static bool MissIsFresh(string domain)
    {
        try
        {
            string path = MissPath(domain);
            if (!File.Exists(path)) return false;
            return (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalDays < MissTtlDays;
        }
        catch
        {
            return false;
        }
    }

    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public static BitmapSource? TryGetCached(string? domainInput)
    {
        string domain = Clean(domainInput);
        if (!IsValidDomain(domain)) return null;

        lock (_gate)
        {
            if (_memory.TryGetValue(domain, out var cached)) return cached;
        }

        BitmapSource? loaded = null;
        try
        {
            string path = PathFor(domain);
            if (File.Exists(path)) loaded = Decode(File.ReadAllBytes(path));
        }
        catch (Exception ex)
        {
            LogService.Write("BRAND-ERR", "cache read failed for " + domain + ": " + ex.Message);
        }

        lock (_gate) _memory[domain] = loaded;
        return loaded;
    }

    public static async Task<bool> EnsureAsync(string? domainInput)
    {
        string domain = Clean(domainInput);
        if (!IsValidDomain(domain)) return false;
        if (File.Exists(PathFor(domain))) return true;

        lock (_gate)
        {
            if (_failed.Contains(domain) || !_inflight.Add(domain)) return false;
        }

        try
        {
            if (MissIsFresh(domain))
            {
                lock (_gate) _failed.Add(domain);
                return false;
            }

            Directory.CreateDirectory(_dir);
            string url = "https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString(domain) + "&sz=128";
            byte[] bytes = await _http.GetByteArrayAsync(url);
            BitmapSource? decoded = Decode(bytes);

            if (decoded == null || decoded.PixelWidth < MinPixels || decoded.PixelHeight < MinPixels)
            {
                LogService.Write("BRAND", "logo rejected for " + domain + " (" + (decoded?.PixelWidth ?? 0) + "px)");
                File.WriteAllText(MissPath(domain), DateTime.UtcNow.ToString("o"));
                lock (_gate) _failed.Add(domain);
                return false;
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(decoded));
            string temp = PathFor(domain) + ".tmp";
            using (var file = File.Create(temp)) encoder.Save(file);
            File.Move(temp, PathFor(domain), true);

            lock (_gate)
            {
                _memory.Remove(domain);
                _accent.Remove(domain);
            }
            LogService.Write("BRAND", "logo cached for " + domain + " (" + decoded.PixelWidth + "px)");
            return true;
        }
        catch (Exception ex)
        {
            LogService.Write("BRAND-ERR", "logo fetch failed for " + domain + ": " + ex.Message);
            lock (_gate) _failed.Add(domain);
            return false;
        }
        finally
        {
            lock (_gate) _inflight.Remove(domain);
        }
    }

    public static Brush AccentFor(string? domainInput, string name)
    {
        string domain = Clean(domainInput);
        string key = domain.Length > 0 ? domain : "n:" + name.ToLowerInvariant();

        lock (_gate)
        {
            if (_accent.TryGetValue(key, out var cached)) return cached;
        }

        Color color = HashColor(domain.Length > 0 ? domain : name);
        var logo = TryGetCached(domain);
        if (logo != null)
        {
            var dominant = Dominant(logo);
            if (dominant.HasValue) color = dominant.Value;
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        lock (_gate) _accent[key] = brush;
        return brush;
    }

    private static Color? Dominant(BitmapSource source)
    {
        try
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            int stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            double r = 0, g = 0, b = 0, total = 0;
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                byte blue = pixels[i];
                byte green = pixels[i + 1];
                byte red = pixels[i + 2];
                byte alpha = pixels[i + 3];
                if (alpha < 128) continue;

                double max = Math.Max(red, Math.Max(green, blue));
                double min = Math.Min(red, Math.Min(green, blue));
                double saturation = max == 0 ? 0 : (max - min) / max;
                double value = max / 255.0;
                if (saturation < 0.30 || value < 0.20 || value > 0.97) continue;

                r += red * saturation;
                g += green * saturation;
                b += blue * saturation;
                total += saturation;
            }

            if (total <= 0) return null;
            return Color.FromRgb((byte)(r / total), (byte)(g / total), (byte)(b / total));
        }
        catch
        {
            return null;
        }
    }

    private static Color HashColor(string seed)
    {
        int hash = 17;
        foreach (char c in seed.ToLowerInvariant()) hash = unchecked(hash * 31 + c);
        double hue = (uint)hash % 360;
        return FromHsv(hue, 0.55, 0.60);
    }

    private static Color FromHsv(double hue, double saturation, double value)
    {
        double c = value * saturation;
        double x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        double m = value - c;
        double r, g, b;
        if (hue < 60) { r = c; g = x; b = 0; }
        else if (hue < 120) { r = x; g = c; b = 0; }
        else if (hue < 180) { r = 0; g = c; b = x; }
        else if (hue < 240) { r = 0; g = x; b = c; }
        else if (hue < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}