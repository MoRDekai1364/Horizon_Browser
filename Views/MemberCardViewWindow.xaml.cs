using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Horizon.Stealth.Services;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace Horizon.Stealth.Views;

public static class BarcodeRenderer
{
    public static BarcodeFormat Map(string format)
    {
        return format switch
        {
            "Code128" => BarcodeFormat.CODE_128,
            "EAN13" => BarcodeFormat.EAN_13,
            "EAN8" => BarcodeFormat.EAN_8,
            "UPCA" => BarcodeFormat.UPC_A,
            "Code39" => BarcodeFormat.CODE_39,
            "PDF417" => BarcodeFormat.PDF_417,
            "DataMatrix" => BarcodeFormat.DATA_MATRIX,
            "Aztec" => BarcodeFormat.AZTEC,
            _ => BarcodeFormat.QR_CODE
        };
    }

    public static bool TryRender(string text, string format, int width, int height, out BitmapSource? image, out string error)
    {
        image = null;
        error = "";

        try
        {
            var barcodeFormat = Map(format);
            bool square = barcodeFormat == BarcodeFormat.QR_CODE
                          || barcodeFormat == BarcodeFormat.DATA_MATRIX
                          || barcodeFormat == BarcodeFormat.AZTEC;

            EncodingOptions options = barcodeFormat == BarcodeFormat.QR_CODE
                ? new QrCodeEncodingOptions { CharacterSet = "UTF-8", Margin = 1 }
                : new EncodingOptions { Margin = 1 };
            options.Width = width;
            options.Height = square ? width : height;
            options.PureBarcode = true;

            var writer = new BarcodeWriterPixelData { Format = barcodeFormat, Options = options };
            var pixels = writer.Write(text);

            var bitmap = BitmapSource.Create(
                pixels.Width,
                pixels.Height,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                pixels.Pixels,
                pixels.Width * 4);
            bitmap.Freeze();
            image = bitmap;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

public partial class MemberCardViewWindow : Window
{
    private readonly MemberCard _card;

    private MemberCardViewWindow(MemberCard card)
    {
        InitializeComponent();
        _card = card;

        TxtTitle.Text = string.IsNullOrWhiteSpace(card.Name) ? "Member card" : card.Name;
        TxtNumber.Text = card.Number;
        TxtFormat.Text = card.Format;
        TxtNotes.Text = card.Notes;
        TxtNotes.Visibility = string.IsNullOrWhiteSpace(card.Notes) ? Visibility.Collapsed : Visibility.Visible;

        string? photoPath = MemberCardService.PhotoPath(card);
        if (photoPath != null)
        {
            try
            {
                var photo = new BitmapImage();
                photo.BeginInit();
                photo.CacheOption = BitmapCacheOption.OnLoad;
                photo.UriSource = new Uri(photoPath);
                photo.DecodePixelWidth = 700;
                photo.EndInit();
                photo.Freeze();
                ImgPhoto.Source = photo;
                PhotoHost.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                LogService.Write("MEMBER-ERR", "photo load failed: " + ex.Message);
            }
        }

        if (BarcodeRenderer.TryRender(card.Number, card.Format, 600, 240, out var image, out string error))
        {
            ImgBarcode.Source = image;
        }
        else
        {
            ImgBarcode.Visibility = Visibility.Collapsed;
            TxtError.Text = "Barcode unavailable for this format: " + error;
            TxtError.Visibility = Visibility.Visible;
        }
    }

    public static void Show(Window? owner, MemberCard card)
    {
        if (!PinPromptDialog.Show(owner, card)) return;

        var window = new MemberCardViewWindow(card);
        if (owner != null && owner.IsVisible)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        window.ShowDialog();
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        VaultService.CopySensitive(_card.Number);
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}