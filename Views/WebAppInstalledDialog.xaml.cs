using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public partial class WebAppInstalledDialog : Window
{
    private readonly WebAppInstallResult _result;
    private Action? _detachGlass;

    public WebAppInstalledDialog(WebAppInstallResult result)
    {
        _result = result ?? throw new ArgumentNullException(nameof(result));
        InitializeComponent();

        _detachGlass = CommandBarGlass.Attach(this, GlassBackdropHost, null, cornerRadius: 14);
        Populate();
    }

    private void Populate()
    {
        var m = _result.Manifest;
        TxtStatusTitle.Text = _result.IsUpdate ? "Web App Updated" : "Web App Installed";
        TxtAppName.Text = !string.IsNullOrWhiteSpace(m?.Name) ? m.Name : "Web App";
        TxtAppUrl.Text = m?.StartUrl ?? "";

        LoadAppIcon();

        SetCheckRow(TxtDesktopGlyph, TxtDesktopStatus, _result.DesktopRequested, _result.DesktopOk, "Created");
        SetCheckRow(TxtStartMenuGlyph, TxtStartMenuStatus, _result.StartMenuRequested, _result.StartMenuOk, "Created");
        SetCheckRow(TxtShareGlyph, TxtShareStatus, _result.ShareMenuRequested, _result.ShareMenuOk, "Registered");

        if (_result.Errors.Count > 0)
        {
            BorderWarnings.Visibility = Visibility.Visible;
            TxtWarnings.Text = string.Join(Environment.NewLine, _result.Errors.Select(e => "\u2022 " + e));
        }

        BtnOpenFolder.IsEnabled = !string.IsNullOrWhiteSpace(_result.AppDir) && Directory.Exists(_result.AppDir);
    }

    private static void SetCheckRow(
        System.Windows.Controls.TextBlock glyph,
        System.Windows.Controls.TextBlock status,
        bool requested,
        bool ok,
        string okLabel)
    {
        if (!requested)
        {
            glyph.Text = "\u2014";
            glyph.Foreground = new SolidColorBrush(Color.FromRgb(0x6E, 0x77, 0x85));
            status.Text = "Off";
            status.Foreground = new SolidColorBrush(Color.FromRgb(0x7E, 0x88, 0x96));
        }
        else if (ok)
        {
            glyph.Text = "\u2713";
            glyph.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
            status.Text = okLabel;
            status.Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xE6, 0xB4));
        }
        else
        {
            glyph.Text = "\u2715";
            glyph.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            status.Text = "Failed";
            status.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
        }
    }

    private void LoadAppIcon()
    {
        try
        {
            string iconFile = _result.Manifest?.Icon ?? "icon.ico";
            if (string.IsNullOrWhiteSpace(iconFile)) iconFile = "icon.ico";
            string iconPath = Path.Combine(_result.AppDir, iconFile);
            if (!File.Exists(iconPath)) return;

            byte[] bytes = File.ReadAllBytes(iconPath);
            using var ms = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var bestFrame = decoder.Frames
                .OrderByDescending(f => f.PixelWidth * f.PixelHeight)
                .FirstOrDefault();
            if (bestFrame != null)
            {
                bestFrame.Freeze();
                ImgAppIcon.Source = bestFrame;
            }
        }
        catch { }
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_result.AppDir) && Directory.Exists(_result.AppDir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", _result.AppDir) { UseShellExecute = true });
            }
        }
        catch { }
    }

    private void BtnDone_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OuterBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); }
            catch { }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape || e.Key == Key.Enter)
        {
            e.Handled = true;
            BtnDone_Click(sender, e);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        try { _detachGlass?.Invoke(); }
        catch { }
        _detachGlass = null;
        base.OnClosed(e);
    }
}
