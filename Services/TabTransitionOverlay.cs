using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Horizon.Stealth.Services;

internal sealed class TabTransitionOverlay
{
    private const string Tag = "TABANIM";
    private const int InMs = 120;
    private const int OutMs = 140;
    private const double ScaleEdge = 1.0;
    private const double MinHostSize = 40;
    private static readonly Color DipColor = Color.FromRgb(0x13, 0x13, 0x13);

    private readonly FrameworkElement _host;
    private readonly Popup _popup;
    private readonly Grid _root;
    private readonly Grid _layer;
    private readonly Image _image;
    private readonly ScaleTransform _scale;
    private int _generation;
    private long _suppressInUntil;
    private Window? _hostWindow;

    public TabTransitionOverlay(FrameworkElement host)
    {
        _host = host;
        _scale = new ScaleTransform(1, 1);

        _image = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

        _layer = new Grid
        {
            ClipToBounds = true,
            RenderTransform = _scale,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        _layer.Children.Add(_image);

        _root = new Grid
        {
            ClipToBounds = true,
            IsHitTestVisible = false,
            Background = new SolidColorBrush(DipColor)
        };
        _root.Children.Add(_layer);

        _popup = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = true,
            Focusable = false,
            Placement = PlacementMode.Relative,
            PlacementTarget = _host,
            HorizontalOffset = 0,
            VerticalOffset = 0,
            Child = _root
        };
    }

    public void PlayIn(ImageSource? snapshot)
    {
        try
        {
            if (Environment.TickCount64 < _suppressInUntil) return;
            if (!CanRun()) return;

            int gen = Begin(snapshot);

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(InMs);

            if (snapshot != null)
            {
                _layer.Opacity = 0;
                _layer.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(ScaleEdge, 1.0, dur) { EasingFunction = ease });
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(ScaleEdge, 1.0, dur) { EasingFunction = ease });
                _root.BeginAnimation(UIElement.OpacityProperty, null);
                _root.Opacity = 1;
                ScheduleClose(gen, dur);
            }
            else
            {
                _layer.Opacity = 1;
                var fade = new DoubleAnimation(1, 0, dur) { EasingFunction = ease };
                fade.Completed += (_, _) => CloseIfCurrent(gen);
                _root.BeginAnimation(UIElement.OpacityProperty, fade);
            }
        }
        catch (Exception ex)
        {
            LogService.Write(Tag, $"PlayIn failed: {ex.Message}");
            Cancel();
        }
    }

    public void SetExactFit(bool exact)
    {
        _image.Stretch = exact ? Stretch.Fill : Stretch.UniformToFill;
    }

    public void PlayOut(ImageSource? snapshot)
    {
        try
        {
            _suppressInUntil = Environment.TickCount64 + 250;
            if (!CanRun()) return;

            int gen = Begin(snapshot);

            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var dur = TimeSpan.FromMilliseconds(OutMs);

            _layer.Opacity = 1;
            if (snapshot != null)
            {
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, ScaleEdge, dur) { EasingFunction = ease });
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, ScaleEdge, dur) { EasingFunction = ease });
            }

            var fade = new DoubleAnimation(1, 0, dur) { EasingFunction = ease };
            fade.Completed += (_, _) => CloseIfCurrent(gen);
            _root.BeginAnimation(UIElement.OpacityProperty, fade);
        }
        catch (Exception ex)
        {
            LogService.Write(Tag, $"PlayOut failed: {ex.Message}");
            Cancel();
        }
    }

    public void Cancel()
    {
        try
        {
            _generation++;
            _popup.IsOpen = false;
        }
        catch (Exception ex)
        {
            LogService.Write(Tag, $"Cancel failed: {ex.Message}");
        }
    }

    private void Park()
    {
        _root.BeginAnimation(UIElement.OpacityProperty, null);
        _root.Opacity = 0;
    }

    private void HookHostWindow()
    {
        if (_hostWindow != null) return;
        _hostWindow = Window.GetWindow(_host);
        if (_hostWindow == null) return;
        _hostWindow.Deactivated += (_, _) => { Park(); _popup.IsOpen = false; };
        _hostWindow.StateChanged += (_, _) => { Park(); _popup.IsOpen = false; };
    }

    private bool CanRun()
    {
        if (!_host.IsLoaded || !_host.IsVisible) return false;
        return _host.ActualWidth >= MinHostSize && _host.ActualHeight >= MinHostSize;
    }

    private int Begin(ImageSource? snapshot)
    {
        int gen = ++_generation;

        _layer.BeginAnimation(UIElement.OpacityProperty, null);
        _root.BeginAnimation(UIElement.OpacityProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _scale.ScaleX = 1;
        _scale.ScaleY = 1;
        _layer.Opacity = 1;
        _root.Opacity = 1;

        _root.Width = _host.ActualWidth;
        _root.Height = _host.ActualHeight;
        _layer.Width = _host.ActualWidth;
        _layer.Height = _host.ActualHeight;

        _image.Width = _host.ActualWidth;
        _image.Height = _host.ActualHeight;
        _image.Source = snapshot;
        _image.Visibility = snapshot != null ? Visibility.Visible : Visibility.Collapsed;
        _root.Background = new SolidColorBrush(snapshot != null ? SampleEdgeColor(snapshot) : DipColor);

        HookHostWindow();
        _popup.HorizontalOffset = _popup.HorizontalOffset == 0 ? 0.01 : 0;
        _popup.IsOpen = true;
        return gen;
    }

    private void ScheduleClose(int gen, TimeSpan after)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = after + TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            CloseIfCurrent(gen);
        };
        timer.Start();
    }

    private void CloseIfCurrent(int gen)
    {
        if (gen != _generation) return;
        try
        {
            Park();
        }
        catch (Exception ex)
        {
            LogService.Write(Tag, $"Close failed: {ex.Message}");
        }
    }

    private static Color SampleEdgeColor(ImageSource source)
    {
        try
        {
            if (source is BitmapSource bmp && bmp.PixelWidth > 8 && bmp.PixelHeight > 8)
            {
                var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                var px = new byte[4];
                converted.CopyPixels(new Int32Rect(4, bmp.PixelHeight / 2, 1, 1), px, 4, 0);
                return Color.FromRgb(px[2], px[1], px[0]);
            }
        }
        catch (Exception ex)
        {
            LogService.Write(Tag, $"Edge color sample failed: {ex.Message}");
        }
        return DipColor;
    }
}