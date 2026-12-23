using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media;
using Horizon.Stealth.Services;

namespace Horizon.Stealth;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GlassMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmExtendFrameIntoClientArea")]
    private static extern int DwmExtendFrameRaw(IntPtr hwnd, ref GlassMargins margins);

    private void ApplyGlassBackdrop(Window win, Border root, double leftDip, double topDip, double radius)
    {
        root.CornerRadius = new CornerRadius(8);
        if (SettingsService.Current.DisableBlurEffects)
        {
            root.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x12, 0x12, 0x12));
            return;
        }
        root.Background = new SolidColorBrush(Color.FromArgb(0x8C, 0x0E, 0x0E, 0x0E));
        win.AllowsTransparency = false;
        win.Background = Brushes.Transparent;
        win.SourceInitialized += (_, _) => EnableNativeBlur(win, root);
    }

    private Window? _bannerWindow;
    private Window? _bannerHandleWindow;
    private Grid? _bannerCardGrid;
    private StackPanel? _bannerStack;
    private bool _bannerMinimized;
    private bool _bannerReady;
    private int _bannerBusy;
    private const double BannerHandleWidth = 44;
    private const double BannerHandleHeight = 22;

    private void InitBannerOverlay()
    {
        if (_bannerReady) return;
        _bannerReady = true;
        _bannerStack = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var banner in new[] { RestoreBanner, OverlaySingleImage })
        {
            BannerStrip.Children.Remove(banner);
            banner.Background = Brushes.Transparent;
            banner.BorderThickness = new Thickness(0);
            banner.Margin = new Thickness(0);
            _bannerStack.Children.Add(banner);
            System.ComponentModel.DependencyPropertyDescriptor
                .FromProperty(UIElement.VisibilityProperty, typeof(UIElement))
                .AddValueChanged(banner, (_, _) => RefreshBannerOverlay());
        }
        LocationChanged += (_, _) => PositionBannerWindows();
        SizeChanged += (_, _) =>
        {
            RefreshBannerOverlay();
            PositionBannerWindows();
        };
        StateChanged += (_, _) => RefreshBannerOverlay();
        IsVisibleChanged += (_, _) => RefreshBannerOverlay();
        ViewContainer.SizeChanged += (_, _) => PositionBannerWindows();
        Loaded += (_, _) => RefreshBannerOverlay();
        RefreshBannerOverlay();
    }

    private void RefreshBannerOverlay()
    {
        if (!_bannerReady || !IsLoaded) return;
        bool wanted = IsVisible && !_isFullscreen && WindowState != WindowState.Minimized &&
            (RestoreBanner.Visibility == Visibility.Visible || OverlaySingleImage.Visibility == Visibility.Visible);
        if (!wanted)
        {
            CloseBannerCard(true);
            CloseBannerHandle(true);
            return;
        }
        if (_bannerMinimized)
        {
            if (_bannerHandleWindow == null && _bannerWindow == null) ShowBannerHandle(true);
            return;
        }
        if (_bannerWindow == null) ShowBannerCard(null);
        else ResizeBannerCard();
    }

    private Point _lastBannerPx;

    private Point ComputeBannerOrigin(Size size, bool handle)
    {
        Point px;
        try
        {
            px = ViewContainer.PointToScreen(new Point(0, 0));
            _lastBannerPx = px;
        }
        catch (InvalidOperationException)
        {
            px = _lastBannerPx;
        }
        var src = PresentationSource.FromVisual(this);
        Point dip = src?.CompositionTarget != null ? src.CompositionTarget.TransformFromDevice.Transform(px) : px;
        double x = dip.X + Math.Max(0, (ViewContainer.ActualWidth - size.Width) / 2.0);
        double y = dip.Y + (handle ? 2 : 10);
        return new Point(x, y);
    }

    private void PositionBannerWindows()
    {
        if (_bannerBusy > 0) return;
        try
        {
            if (_bannerWindow is { } card)
            {
                Point p = ComputeBannerOrigin(new Size(card.Width, card.Height), false);
                card.Left = p.X;
                card.Top = p.Y;
            }
            if (_bannerHandleWindow is { } handle)
            {
                Point p = ComputeBannerOrigin(new Size(handle.Width, handle.Height), true);
                handle.Left = p.X;
                handle.Top = p.Y;
            }
        }
        catch (Exception ex)
        {
            LogService.Debug("banner", () => $"position failed: {ex.Message}");
        }
    }

    private Window? _downloadToast;
    private System.Windows.Threading.DispatcherTimer? _downloadToastTimer;
    private Action? _downloadToastDetach;

    private void OnDownloadFinished(string filePath)
    {
        PulseDynamicIsland();
        if (SettingsService.Current.ShowNativeDownloadPopup) ShowDownloadCompleteToast(filePath);
    }

    private void PulseDynamicIsland()
    {
        if (DynamicIslandScale == null || DynamicIslandPopup == null || !DynamicIslandPopup.IsOpen) return;
        var pulse = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(460),
            FillBehavior = FillBehavior.Stop
        };
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0)));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.08, KeyTime.FromPercent(0.4), new CubicEase { EasingMode = EasingMode.EaseOut }));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        DynamicIslandScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        DynamicIslandScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    private void CloseDownloadToast(bool animate)
    {
        _downloadToastTimer?.Stop();
        _downloadToastTimer = null;
        Window? win = _downloadToast;
        Action? detach = _downloadToastDetach;
        _downloadToast = null;
        _downloadToastDetach = null;
        if (win == null) return;
        DisposeBannerWindow(win, detach, animate);
    }

    private void ShowDownloadCompleteToast(string filePath)
    {
        if (!IsVisible || _isFullscreen || WindowState == WindowState.Minimized) return;
        if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath)) return;
        CloseDownloadToast(false);
        string fileName = System.IO.Path.GetFileName(filePath);

        Border MakeButton(string text, bool primary, Action action)
        {
            Color rest = primary ? Color.FromRgb(0x3B, 0x82, 0xF6) : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF);
            Color hover = primary ? Color.FromRgb(0x25, 0x63, 0xEB) : Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
            var label = new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var button = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(8, 0, 0, 0),
                Background = new SolidColorBrush(rest),
                Cursor = System.Windows.Input.Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = label
            };
            button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(hover);
            button.MouseLeave += (_, _) => button.Background = new SolidColorBrush(rest);
            button.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                action();
            };
            return button;
        }

        void OpenFile()
        {
            CloseDownloadToast(true);
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(filePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LogService.Write("DL", $"Open downloaded file failed: {ex.Message}");
            }
        }

        void ShowInFolder()
        {
            CloseDownloadToast(true);
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + filePath + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LogService.Write("DL", $"Show in folder failed: {ex.Message}");
            }
        }

        var checkGlyph = new TextBlock
        {
            Text = "\uE73E",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var icon = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(0x26, 0x34, 0xD3, 0x99)),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = checkGlyph
        };
        var title = new TextBlock
        {
            Text = "Download complete",
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF)),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold
        };
        var name = new TextBlock
        {
            Text = fileName,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
            FontSize = 11,
            MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = filePath
        };
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        textStack.Children.Add(title);
        textStack.Children.Add(name);

        var closeGlyph = new TextBlock
        {
            Text = "\uE711",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var closeButton = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Dismiss",
            Child = closeGlyph
        };
        closeButton.MouseEnter += (_, _) => closeButton.Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        closeButton.MouseLeave += (_, _) => closeButton.Background = Brushes.Transparent;
        closeButton.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            CloseDownloadToast(true);
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(textStack);
        row.Children.Add(MakeButton("Open", true, OpenFile));
        row.Children.Add(MakeButton("Show in folder", false, ShowInFolder));
        row.Children.Add(closeButton);

        var root = new Border
        {
            Padding = new Thickness(14, 7, 8, 7),
            Child = row
        };
        Window win = CreateBannerShell(root);
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = root.DesiredSize;
        Point target = ComputeBannerOrigin(size, false);
        if (_bannerWindow is { } bannerCard) target = new Point(target.X, bannerCard.Top + bannerCard.Height + 8);
        win.SizeToContent = SizeToContent.Manual;
        win.Width = size.Width;
        win.Height = 1;
        win.Left = target.X;
        win.Top = target.Y;
        root.Opacity = 0;
        _downloadToast = win;

        void Reposition()
        {
            if (_downloadToast != win) return;
            Point origin = ComputeBannerOrigin(new Size(win.Width, win.Height), false);
            double top = _bannerWindow is { } card ? card.Top + card.Height + 8 : origin.Y;
            win.Left = origin.X;
            win.Top = top;
        }

        EventHandler onLocation = (_, _) => Reposition();
        SizeChangedEventHandler onSize = (_, _) => Reposition();
        LocationChanged += onLocation;
        SizeChanged += onSize;
        _downloadToastDetach = () =>
        {
            LocationChanged -= onLocation;
            SizeChanged -= onSize;
        };

        win.Show();
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        var grow = new DoubleAnimation(1, size.Height, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease };
        grow.Completed += (_, _) =>
        {
            if (_downloadToast != win) return;
            win.BeginAnimation(FrameworkElement.HeightProperty, null);
            win.Height = size.Height;
            Reposition();
        };
        win.BeginAnimation(FrameworkElement.HeightProperty, grow);
        root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            BeginTime = TimeSpan.FromMilliseconds(60)
        });

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) => CloseDownloadToast(true);
        root.MouseEnter += (_, _) => timer.Stop();
        root.MouseLeave += (_, _) =>
        {
            timer.Stop();
            timer.Start();
        };
        _downloadToastTimer = timer;
        timer.Start();
    }

    private Window CreateBannerShell(Border root)
    {
        var win = new Window
        {
            Owner = this,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Content = root
        };
        ApplyGlassBackdrop(win, root, 0, 0, 8);
        if (!SettingsService.Current.DisableBlurEffects) root.Background = new SolidColorBrush(Color.FromArgb(0x26, 0x00, 0x00, 0x00));
        win.SourceInitialized += (_, _) =>
        {
            try
            {
                IntPtr h = new WindowInteropHelper(win).Handle;
                int ex = FsGetWindowLong(h, -20);
                FsSetWindowLong(h, -20, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            }
            catch (Exception ex)
            {
                LogService.Debug("banner", () => $"noactivate failed: {ex.Message}");
            }
        };
        return win;
    }

    private Border BuildBannerMinimizeButton(Action? onClick = null)
    {
        var glyph = new TextBlock
        {
            Text = "\uE70E",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10,
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var button = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x00, 0x00)),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Minimize",
            Child = glyph
        };
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (onClick != null) onClick(); else MinimizeBanner();
        };
        return button;
    }

    private void DisposeBannerWindow(Window win, Action? detach, bool animate)
    {
        void Finish()
        {
            try
            {
                detach?.Invoke();
                win.Content = null;
                win.Close();
            }
            catch (Exception ex)
            {
                LogService.Debug("banner", () => $"dispose failed: {ex.Message}");
            }
        }
        if (!animate || !win.IsVisible || WindowState == WindowState.Minimized)
        {
            Finish();
            return;
        }
        var root = win.Content as UIElement;
        var shrink = new DoubleAnimation(win.ActualHeight, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        shrink.Completed += (_, _) => Finish();
        root?.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(root.Opacity, 0, TimeSpan.FromMilliseconds(140)));
        win.BeginAnimation(FrameworkElement.HeightProperty, shrink);
    }

    private void ShowBannerCard(Rect? from)
    {
        if (_bannerStack == null) return;
        CloseBannerHandle(false);
        if (_bannerStack.Parent is Panel oldParent) oldParent.Children.Remove(_bannerStack);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_bannerStack);
        Border minimize = BuildBannerMinimizeButton();
        Grid.SetColumn(minimize, 1);
        grid.Children.Add(minimize);
        var root = new Border
        {
            Child = grid
        };
        Window win = CreateBannerShell(root);
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = root.DesiredSize;
        Point target = ComputeBannerOrigin(size, false);
        win.SizeToContent = SizeToContent.Manual;
        if (from.HasValue)
        {
            win.Left = from.Value.Left;
            win.Top = from.Value.Top;
            win.Width = from.Value.Width;
            win.Height = from.Value.Height;
        }
        else
        {
            win.Left = target.X;
            win.Top = target.Y;
            win.Width = size.Width;
            win.Height = 1;
        }
        root.Opacity = 0;
        _bannerCardGrid = grid;
        _bannerWindow = win;
        win.Show();
        _bannerBusy++;
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        var duration = TimeSpan.FromMilliseconds(360);
        var height = new DoubleAnimation(win.Height, size.Height, duration) { EasingFunction = ease };
        height.Completed += (_, _) =>
        {
            try
            {
                win.BeginAnimation(FrameworkElement.HeightProperty, null);
                win.BeginAnimation(FrameworkElement.WidthProperty, null);
                win.BeginAnimation(Window.LeftProperty, null);
                win.BeginAnimation(Window.TopProperty, null);
                win.Width = size.Width;
                win.Height = size.Height;
                win.Left = target.X;
                win.Top = target.Y;
            }
            finally
            {
                _bannerBusy--;
                PositionBannerWindows();
            }
        };
        win.BeginAnimation(FrameworkElement.HeightProperty, height);
        if (from.HasValue)
        {
            win.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(win.Width, size.Width, duration) { EasingFunction = ease });
            win.BeginAnimation(Window.LeftProperty, new DoubleAnimation(win.Left, target.X, duration) { EasingFunction = ease });
            win.BeginAnimation(Window.TopProperty, new DoubleAnimation(win.Top, target.Y, duration) { EasingFunction = ease });
        }
        root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            BeginTime = TimeSpan.FromMilliseconds(60),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void ResizeBannerCard()
    {
        if (_bannerBusy > 0) return;
        if (_bannerWindow is not { } win || win.Content is not Border root) return;
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = root.DesiredSize;
        if (Math.Abs(win.Width - size.Width) < 0.5 && Math.Abs(win.Height - size.Height) < 0.5) return;
        Point target = ComputeBannerOrigin(size, false);
        _bannerBusy++;
        var duration = TimeSpan.FromMilliseconds(240);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var height = new DoubleAnimation(win.Height, size.Height, duration) { EasingFunction = ease };
        height.Completed += (_, _) =>
        {
            try
            {
                win.BeginAnimation(FrameworkElement.HeightProperty, null);
                win.BeginAnimation(FrameworkElement.WidthProperty, null);
                win.BeginAnimation(Window.LeftProperty, null);
                win.Width = size.Width;
                win.Height = size.Height;
                win.Left = target.X;
            }
            finally
            {
                _bannerBusy--;
                PositionBannerWindows();
            }
        };
        win.BeginAnimation(FrameworkElement.HeightProperty, height);
        win.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(win.Width, size.Width, duration) { EasingFunction = ease });
        win.BeginAnimation(Window.LeftProperty, new DoubleAnimation(win.Left, target.X, duration) { EasingFunction = ease });
    }

    private void CloseBannerCard(bool animate)
    {
        Window? win = _bannerWindow;
        if (win == null) return;
        Grid? grid = _bannerCardGrid;
        _bannerWindow = null;
        _bannerCardGrid = null;
        DisposeBannerWindow(win, () =>
        {
            if (_bannerStack != null) grid?.Children.Remove(_bannerStack);
        }, animate);
    }

    private void MinimizeBanner()
    {
        _bannerMinimized = true;
        Window? win = _bannerWindow;
        if (win == null)
        {
            RefreshBannerOverlay();
            return;
        }
        Grid? grid = _bannerCardGrid;
        _bannerWindow = null;
        _bannerCardGrid = null;
        Point handlePos = ComputeBannerOrigin(new Size(BannerHandleWidth, BannerHandleHeight), true);
        _bannerBusy++;
        var duration = TimeSpan.FromMilliseconds(380);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var height = new DoubleAnimation(win.ActualHeight, 1, duration) { EasingFunction = ease };
        height.Completed += (_, _) =>
        {
            try
            {
                ShowBannerHandle(true);
                DisposeBannerWindow(win, () =>
                {
                    if (_bannerStack != null) grid?.Children.Remove(_bannerStack);
                }, false);
            }
            finally
            {
                _bannerBusy--;
            }
        };
        if (win.Content is UIElement root)
            root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(root.Opacity, 0, TimeSpan.FromMilliseconds(260)));
        win.BeginAnimation(FrameworkElement.HeightProperty, height);
        win.BeginAnimation(Window.TopProperty, new DoubleAnimation(win.Top, handlePos.Y, duration) { EasingFunction = ease });
    }

    private void ExpandBanner()
    {
        Rect? from = null;
        if (_bannerHandleWindow is { } handle)
            from = new Rect(handle.Left, handle.Top, handle.Width, handle.Height);
        _bannerMinimized = false;
        CloseBannerHandle(false);
        bool wanted = IsVisible && !_isFullscreen && WindowState != WindowState.Minimized &&
            (RestoreBanner.Visibility == Visibility.Visible || OverlaySingleImage.Visibility == Visibility.Visible);
        if (wanted) ShowBannerCard(from);
    }

    private void ShowBannerHandle(bool animate)
    {
        CloseBannerHandle(false);
        var glyph = new TextBlock
        {
            Text = "\uE70D",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var content = new Grid();
        content.Children.Add(glyph);
        var root = new Border
        {
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Show banner",
            Child = content
        };
        root.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ExpandBanner();
        };
        Window win = CreateBannerShell(root);
        win.SizeToContent = SizeToContent.Manual;
        Point p = ComputeBannerOrigin(new Size(BannerHandleWidth, BannerHandleHeight), true);
        win.Height = BannerHandleHeight;
        win.Width = animate ? 1 : BannerHandleWidth;
        win.Left = animate ? p.X + BannerHandleWidth / 2.0 : p.X;
        win.Top = p.Y;
        _bannerHandleWindow = win;
        win.Show();
        if (!animate) return;
        _bannerBusy++;
        var duration = TimeSpan.FromMilliseconds(300);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        var width = new DoubleAnimation(1, BannerHandleWidth, duration) { EasingFunction = ease };
        width.Completed += (_, _) =>
        {
            try
            {
                win.BeginAnimation(FrameworkElement.WidthProperty, null);
                win.BeginAnimation(Window.LeftProperty, null);
                win.Width = BannerHandleWidth;
                win.Left = p.X;
            }
            finally
            {
                _bannerBusy--;
                PositionBannerWindows();
            }
        };
        win.BeginAnimation(FrameworkElement.WidthProperty, width);
        win.BeginAnimation(Window.LeftProperty, new DoubleAnimation(win.Left, p.X, duration) { EasingFunction = ease });
    }

    private void CloseBannerHandle(bool animate)
    {
        Window? win = _bannerHandleWindow;
        if (win == null) return;
        _bannerHandleWindow = null;
        DisposeBannerWindow(win, null, animate);
    }

    private void EnableNativeBlur(Window win, Border root)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == IntPtr.Zero) return;
            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget != null) source.CompositionTarget.BackgroundColor = Colors.Transparent;
            var margins = new GlassMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameRaw(hwnd, ref margins);
            int cornerPreference = 2;
            DwmSetWindowAttribute(hwnd, 33, ref cornerPreference, sizeof(int));
            int dwmBorderNone = unchecked((int)0xFFFFFFFE);
            DwmSetWindowAttribute(hwnd, 34, ref dwmBorderNone, sizeof(int));
            var accent = new IslandAccentPolicy
            {
                AccentState = 3,
                AccentFlags = 0,
                GradientColor = 0,
                AnimationId = 0
            };
            int size = Marshal.SizeOf(accent);
            ptr = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new IslandCompositionData
            {
                Attribute = 19,
                Data = ptr,
                SizeOfData = size
            };
            int result = SetWindowCompositionAttribute(hwnd, ref data);
            if (result == 0)
            {
                NativeGlassFallbackService.ApplyFallbackCascade(win, hwnd, root, root.Child as Panel);
            }
        }
        catch (Exception ex)
        {
            LogService.Debug("glass", () => $"native blur failed: {ex.Message}");
            NativeGlassFallbackService.ApplyFallbackCascade(win, new WindowInteropHelper(win).Handle, root, root.Child as Panel);
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeHGlobal(ptr);
        }
    }
}