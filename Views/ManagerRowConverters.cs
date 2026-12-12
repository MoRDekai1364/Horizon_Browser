using System;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using Horizon.Stealth.Controls;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public sealed class ManagerFileGradientConverter : IValueConverter
{
    private static readonly Brush Fallback = CreateFallback();

    private static Brush CreateFallback()
    {
        var b = new SolidColorBrush(Color.FromArgb(0x8C, 0x0E, 0x0E, 0x0E));
        b.Freeze();
        return b;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DownloadsManagerWindow.FsRowView r && !r.IsDrive)
        {
            try
            {
                if (r.IsFolder)
                    return new FluxItemViewModel(new DirectoryInfo(r.FullPath)).ItemGradient;
                var src = new FluxItem
                {
                    FileName = r.Name,
                    FilePath = r.FullPath,
                    TotalBytes = r.SizeBytes,
                    State = "DONE"
                };
                return new FluxItemViewModel(src, r.Modified, r.Modified).ItemGradient;
            }
            catch
            {
            }
        }
        return Fallback;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}