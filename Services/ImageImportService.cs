using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.Common;

namespace Horizon.Stealth.Services;

public sealed class ImportCandidate
{
    public string SourceName { get; set; } = "";
    public string Name { get; set; } = "";
    public string Number { get; set; } = "";
    public string Format { get; set; } = "QR";
    public string Domain { get; set; } = "";
    public string Status { get; set; } = "";
    public bool KeepPhoto { get; set; } = true;
    public BitmapSource? Thumbnail { get; set; }
    public byte[]? PhotoJpeg { get; set; }
    public string[] Formats => MemberCardService.Formats;
}

public static class ImageImportService
{
    private const int MaxDecodeWidth = 2400;

    private static readonly string[] Extensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp" };

    private static readonly List<BarcodeFormat> Possible = new()
    {
        BarcodeFormat.QR_CODE, BarcodeFormat.CODE_128, BarcodeFormat.EAN_13, BarcodeFormat.EAN_8,
        BarcodeFormat.UPC_A, BarcodeFormat.UPC_E, BarcodeFormat.CODE_39, BarcodeFormat.CODE_93,
        BarcodeFormat.ITF, BarcodeFormat.CODABAR, BarcodeFormat.PDF_417, BarcodeFormat.DATA_MATRIX,
        BarcodeFormat.AZTEC
    };

    public static bool IsImagePath(string path)
    {
        return Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());
    }

    public static BitmapSource? LoadFile(string path)
    {
        try
        {
            var uri = new Uri(path);
            var decoder = BitmapDecoder.Create(uri, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            int width = decoder.Frames[0].PixelWidth;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.UriSource = uri;
            if (width > MaxDecodeWidth) bitmap.DecodePixelWidth = MaxDecodeWidth;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            LogService.Write("MEMBER-ERR", "image load failed " + path + ": " + ex.Message);
            return null;
        }
    }

    public static List<(string Name, BitmapSource Image)> FromClipboard()
    {
        var list = new List<(string Name, BitmapSource Image)>();
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                foreach (string? file in Clipboard.GetFileDropList())
                {
                    if (file == null || !IsImagePath(file)) continue;
                    var image = LoadFile(file);
                    if (image != null) list.Add((Path.GetFileName(file), image));
                }
            }

            if (list.Count == 0 && Clipboard.ContainsImage())
            {
                var source = Clipboard.GetImage();
                if (source != null)
                {
                    var copy = new WriteableBitmap(source);
                    copy.Freeze();
                    list.Add(("pasted image", copy));
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Write("MEMBER-ERR", "clipboard read failed: " + ex.Message);
        }
        return list;
    }

    public static async Task<List<ImportCandidate>> ProcessAsync(IReadOnlyList<(string Name, BitmapSource Image)> inputs)
    {
        var list = new List<ImportCandidate>();
        foreach (var input in inputs)
        {
            try
            {
                list.Add(await AnalyzeAsync(input.Name, input.Image));
            }
            catch (Exception ex)
            {
                LogService.Write("MEMBER-ERR", "analyze failed for " + input.Name + ": " + ex.Message);
                list.Add(new ImportCandidate
                {
                    SourceName = input.Name,
                    Name = StemName(input.Name),
                    Status = "Could not analyze this image. Enter the details by hand.",
                    Thumbnail = FitTo(input.Image, 200),
                    PhotoJpeg = EncodeJpeg(input.Image, 1600)
                });
            }
        }
        return list;
    }

    private static async Task<ImportCandidate> AnalyzeAsync(string sourceName, BitmapSource image)
    {
        var candidate = new ImportCandidate
        {
            SourceName = sourceName,
            Thumbnail = FitTo(image, 200),
            PhotoJpeg = EncodeJpeg(image, 1600)
        };

        var barcode = await Task.Run(() => DecodeBarcode(image));
        string text = await OcrAsync(image);

        var brand = BrandCatalog.FindInText(text) ?? BrandCatalog.FindInText(StemName(sourceName));
        string name = brand?.Name ?? "";
        if (name.Length == 0) name = FirstUsefulLine(text);
        if (name.Length == 0) name = StemName(sourceName);
        if (name.Length == 0) name = "Member card";
        candidate.Name = name;
        candidate.Domain = brand?.Domain ?? "";

        if (barcode.HasValue)
        {
            candidate.Number = barcode.Value.Text;
            candidate.Format = barcode.Value.Format;
            candidate.Status = "Barcode read (" + barcode.Value.Format + ").";
        }
        else
        {
            string digits = BestDigits(text);
            if (digits.Length > 0)
            {
                candidate.Number = digits;
                candidate.Format = "Code128";
                candidate.Status = "No barcode found. Number read from the card text: check it.";
            }
            else
            {
                candidate.Status = "Nothing readable. Enter the number by hand.";
            }
        }

        if (candidate.Number.Length > 0 && MemberCardService.Items.Any(c => c.Number == candidate.Number))
        {
            candidate.Status += " Already in your member cards.";
        }

        LogService.Write("MEMBER", "import analyzed " + sourceName + ": " + candidate.Status);
        return candidate;
    }

    private static (string Text, string Format)? DecodeBarcode(BitmapSource source)
    {
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true,
                TryInverted = true,
                PossibleFormats = Possible
            }
        };

        for (int rotation = 0; rotation < 360; rotation += 90)
        {
            BitmapSource rotated = rotation == 0 ? source : Rotate(source, rotation);
            foreach (double scale in ScalesFor(rotated))
            {
                BitmapSource scaled = Scale(rotated, scale);
                try
                {
                    var luminance = ToLuminance(scaled);
                    var results = reader.DecodeMultiple(luminance);
                    if (results != null && results.Length > 0)
                    {
                        var pick = results.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Text)) ?? results[0];
                        if (!string.IsNullOrWhiteSpace(pick.Text))
                        {
                            return (pick.Text.Trim(), MapFormat(pick.BarcodeFormat, pick.Text));
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogService.Write("MEMBER-ERR", "decode attempt failed: " + ex.Message);
                }
            }
        }
        return null;
    }

    private static IEnumerable<double> ScalesFor(BitmapSource source)
    {
        int max = Math.Max(source.PixelWidth, source.PixelHeight);
        double baseScale = Math.Min(1.0, 2200.0 / max);
        yield return baseScale;
        if (max * baseScale * 0.6 >= 300) yield return baseScale * 0.6;
        if (max * baseScale * 0.4 >= 300) yield return baseScale * 0.4;
        if (max < 900) yield return 1.8;
    }

    private static string MapFormat(BarcodeFormat format, string text)
    {
        switch (format)
        {
            case BarcodeFormat.QR_CODE: return "QR";
            case BarcodeFormat.CODE_128: return "Code128";
            case BarcodeFormat.EAN_13: return "EAN13";
            case BarcodeFormat.EAN_8: return "EAN8";
            case BarcodeFormat.UPC_A: return "UPCA";
            case BarcodeFormat.CODE_39: return "Code39";
            case BarcodeFormat.PDF_417: return "PDF417";
            case BarcodeFormat.DATA_MATRIX: return "DataMatrix";
            case BarcodeFormat.AZTEC: return "Aztec";
            default: return text.All(char.IsDigit) ? "Code128" : "QR";
        }
    }

    private static LuminanceSource ToLuminance(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = converted.PixelWidth;
        int height = converted.PixelHeight;
        int stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);
        return new RGBLuminanceSource(pixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
    }

    private static async Task<string> OcrAsync(BitmapSource image)
    {
        try
        {
            var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages()
                         ?? Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
            if (engine == null) return "";

            BitmapSource fitted = FitTo(image, 3000);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(fitted));
            using var memory = new MemoryStream();
            encoder.Save(memory);
            memory.Position = 0;

            using var stream = memory.AsRandomAccessStream();
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            using var software = await decoder.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
            var result = await engine.RecognizeAsync(software);
            return string.Join("\n", result.Lines.Select(l => l.Text));
        }
        catch (Exception ex)
        {
            LogService.Write("MEMBER-ERR", "OCR failed: " + ex.Message);
            return "";
        }
    }

    private static string FirstUsefulLine(string text)
    {
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length < 3 || line.Length > 40) continue;
            if (line.Count(char.IsLetter) < 3) continue;
            return line;
        }
        return "";
    }

    private static string BestDigits(string text)
    {
        string best = "";
        foreach (Match match in Regex.Matches(text, @"\d[\d \-]{6,26}\d"))
        {
            string digits = new string(match.Value.Where(char.IsDigit).ToArray());
            if (digits.Length < 8 || digits.Length > 20) continue;
            if (digits.Length > best.Length) best = digits;
        }
        return best;
    }

    private static string StemName(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName ?? "");
        stem = Regex.Replace(stem, "[_\\-]+", " ").Trim();
        string lower = stem.ToLowerInvariant();
        string[] generic = { "img", "pxl", "dsc", "screenshot", "photo", "image", "wa0", "pasted", "dropped", "scan", "snap" };
        if (stem.Length < 3 || generic.Any(g => lower.StartsWith(g)) || stem.Count(char.IsDigit) > stem.Length / 2) return "";
        return stem.Length > 40 ? stem[..40] : stem;
    }

    private static BitmapSource Rotate(BitmapSource source, int degrees)
    {
        var rotated = new TransformedBitmap(source, new RotateTransform(degrees));
        rotated.Freeze();
        return rotated;
    }

    private static BitmapSource Scale(BitmapSource source, double scale)
    {
        if (Math.Abs(scale - 1) < 0.01) return source;
        var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        scaled.Freeze();
        return scaled;
    }

    private static BitmapSource FitTo(BitmapSource source, int maxDimension)
    {
        int max = Math.Max(source.PixelWidth, source.PixelHeight);
        if (max <= maxDimension) return source;
        return Scale(source, (double)maxDimension / max);
    }

    private static byte[]? EncodeJpeg(BitmapSource source, int maxDimension)
    {
        try
        {
            BitmapSource fitted = FitTo(source, maxDimension);
            var rgb = new FormatConvertedBitmap(fitted, PixelFormats.Bgr32, null, 0);
            var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
            encoder.Frames.Add(BitmapFrame.Create(rgb));
            using var memory = new MemoryStream();
            encoder.Save(memory);
            return memory.ToArray();
        }
        catch (Exception ex)
        {
            LogService.Write("MEMBER-ERR", "jpeg encode failed: " + ex.Message);
            return null;
        }
    }
}