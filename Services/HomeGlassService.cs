using System;

using System.Collections.Generic;

using System.ComponentModel;

using System.Linq;

using System.Runtime.InteropServices;

using System.Windows;

using System.Windows.Controls;

using System.Windows.Controls.Primitives;

using System.Windows.Data;

using System.Windows.Interop;

using System.Windows.Media;

using System.Windows.Media.Imaging;

using System.Windows.Threading;

using HomeGlassMotion = Horizon.Stealth.Controls.HomeGlassMotion;



namespace Horizon.Stealth.Services;



public static class HomeGlassService

{

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    private const uint MONITOR_DEFAULTTONEAREST = 2u;



    [StructLayout(LayoutKind.Sequential)]

    private struct RECT { public int Left, Top, Right, Bottom; }



    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]

    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }



    public static bool IsAppActive()

    {

        var app = Application.Current;

        if (app == null) return false;

        foreach (Window w in app.Windows)

            if (w.IsActive) return true;

        return false;

    }



    private static double GetDeviceScale(Visual v)

    {

        var src = PresentationSource.FromVisual(v);

        return src?.CompositionTarget != null ? src.CompositionTarget.TransformToDevice.M11 : 1.0;

    }



    public static Rect? GetElementScreenRect(FrameworkElement el)

    {

        if (!el.IsLoaded || el.ActualWidth <= 0 || el.ActualHeight <= 0) return null;

        if (PresentationSource.FromVisual(el) == null) return null;

        try

        {

            var a = el.PointToScreen(new Point(0, 0));

            var b = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));

            return new Rect(a, b);

        }

        catch (Exception ex)

        {

            LogService.Write("HomeGlass", "GetElementScreenRect failed: " + ex.Message);

            return null;

        }

    }



    public static Rect? GetSurfaceScreenRect()

    {

        var surface = WeatherBridge.WallpaperSurface;

        if (surface == null || !surface.IsVisible) return null;

        return GetElementScreenRect(surface);

    }



    public static Rect? GetBrowserScreenRect()

    {

        var main = Application.Current?.MainWindow;

        if (main == null || !main.IsVisible || main.WindowState == WindowState.Minimized) return null;

        var hwnd = new WindowInteropHelper(main).Handle;

        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;

        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    }



    private static Rect GetMonitorBounds(FrameworkElement el)

    {

        double k = GetDeviceScale(el);

        var fallback = new Rect(0, 0, SystemParameters.PrimaryScreenWidth * k, SystemParameters.PrimaryScreenHeight * k);

        if (PresentationSource.FromVisual(el) is not HwndSource src || src.Handle == IntPtr.Zero) return fallback;

        var hMonitor = MonitorFromWindow(src.Handle, MONITOR_DEFAULTTONEAREST);

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };

        if (!GetMonitorInfo(hMonitor, ref mi)) return fallback;

        return new Rect(mi.rcMonitor.Left, mi.rcMonitor.Top,

            mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);

    }



    public static Rect GetWallpaperFrame(Rect surface, double imageAspect)

    {

        double fw, fh;

        if (surface.Width / surface.Height > imageAspect) { fw = surface.Width; fh = fw / imageAspect; }

        else { fh = surface.Height; fw = fh * imageAspect; }

        return new Rect(surface.X + (surface.Width - fw) / 2.0, surface.Y + (surface.Height - fh) / 2.0, fw, fh);

    }



    public static Rect? GetViewbox(FrameworkElement el, double padDip, double offsetXDip = 0, double offsetYDip = 0)

    {

        var wp = WeatherBridge.ThemeWallpaper;

        if (wp == null || wp.PixelWidth <= 0 || wp.PixelHeight <= 0) return null;



        var r = GetElementScreenRect(el);

        if (r == null) return null;



        var surface = GetSurfaceScreenRect() ?? GetMonitorBounds(el);

        if (surface.Width <= 0 || surface.Height <= 0) return null;



        double pad = padDip * GetDeviceScale(el);

        double offsetX = offsetXDip * GetDeviceScale(el);

        double offsetY = offsetYDip * GetDeviceScale(el);

        var target = new Rect(r.Value.X - pad - offsetX, r.Value.Y - pad - offsetY, r.Value.Width + 2 * pad, r.Value.Height + 2 * pad);

        var frame = GetWallpaperFrame(surface, (double)wp.PixelWidth / wp.PixelHeight);



        double vx = (target.X - frame.X) / frame.Width;

        double vy = (target.Y - frame.Y) / frame.Height;

        double vw = target.Width / frame.Width;

        double vh = target.Height / frame.Height;



        return new Rect(vx, vy, vw, vh);

    }



    public static Transform? GetWallpaperTransform(FrameworkElement el, double padDip, double offsetXDip = 0, double offsetYDip = 0)

    {

        var wp = WeatherBridge.ThemeWallpaper;

        if (wp == null || wp.Width <= 0 || wp.Height <= 0) return null;



        var r = GetElementScreenRect(el);

        if (r == null) return null;



        var surface = GetSurfaceScreenRect() ?? GetMonitorBounds(el);

        if (surface.Width <= 0 || surface.Height <= 0) return null;



        double k = GetDeviceScale(el);

        Rect surfaceDip = new Rect(surface.X / k, surface.Y / k, surface.Width / k, surface.Height / k);

        Rect elDip = new Rect(r.Value.X / k, r.Value.Y / k, r.Value.Width / k, r.Value.Height / k);



        double scaleX = surfaceDip.Width / wp.Width;

        double scaleY = surfaceDip.Height / wp.Height;

        double scale = Math.Max(scaleX, scaleY); // UniformToFill scaling behavior



        double scaledWidth = wp.Width * scale;

        double scaledHeight = wp.Height * scale;



        // Calculate where the top-left of the centered image sits on the screen

        double imgScreenDipX = surfaceDip.X + (surfaceDip.Width - scaledWidth) / 2.0;

        double imgScreenDipY = surfaceDip.Y + (surfaceDip.Height - scaledHeight) / 2.0;



        // Calculate where the top-left of the padded target element sits on the screen

        double blurTargetDipX = elDip.X - padDip;

        double blurTargetDipY = elDip.Y - padDip;



        // The translation required to align the image origin to the element origin

        double translateX = imgScreenDipX - blurTargetDipX + offsetXDip;

        double translateY = imgScreenDipY - blurTargetDipY + offsetYDip;



        var group = new TransformGroup();

        group.Children.Add(new ScaleTransform(scale, scale));

        group.Children.Add(new TranslateTransform(translateX, translateY));

        return group;

    }



    // Proportional (non-positional) wallpaper slicing — used by the sidebar and

    // header edge-glass crops. Deliberately does NOT try to match any element's

    // real screen position against the wallpaper's real screen position; it only

    // compares sizes/ratios. That's what makes it immune to the class of

    // misalignment bugs the position-matching transform above was prone to.

    public static Rect? GetWallpaperFrameDip(FrameworkElement referenceEl)

    {

        var wp = WeatherBridge.ThemeWallpaper;

        if (wp == null || wp.PixelWidth <= 0 || wp.PixelHeight <= 0) return null;

        var surface = GetSurfaceScreenRect();

        if (surface == null || surface.Value.Width <= 0 || surface.Value.Height <= 0) return null;

        double k = GetDeviceScale(referenceEl);

        var frame = GetWallpaperFrame(surface.Value, (double)wp.PixelWidth / wp.PixelHeight);

        return new Rect(frame.X / k, frame.Y / k, frame.Width / k, frame.Height / k);

    }



    // The rectangular slice of the raw image actually visible on the homepage

    // once UniformToFill has cropped it to fit the surface — as 0..1 fractions

    // of the raw image, on both axes. Any crop anchored against "the wallpaper's

    // edge" (sidebar's right edge, header's top edge) MUST use these visible

    // edges, never the raw image's own 0/1 edges — on an image whose aspect

    // ratio doesn't match the surface, those aren't the same thing, and using

    // the wrong one samples pixels that were actually cropped off-screen.

    public static (double X, double Width, double Y, double Height) GetWallpaperVisibleFraction(FrameworkElement referenceEl)

    {

        var wp = WeatherBridge.ThemeWallpaper;

        var surface = GetSurfaceScreenRect();

        var frame = GetWallpaperFrameDip(referenceEl);

        if (wp == null || surface == null || frame == null || frame.Value.Width <= 0 || frame.Value.Height <= 0)

            return (0.0, 1.0, 0.0, 1.0);



        double k = GetDeviceScale(referenceEl);

        double surfaceWidthDip = surface.Value.Width / k;

        double surfaceHeightDip = surface.Value.Height / k;



        double widthFraction = Math.Clamp(surfaceWidthDip / frame.Value.Width, 0.0, 1.0);

        double heightFraction = Math.Clamp(surfaceHeightDip / frame.Value.Height, 0.0, 1.0);

        double xStart = (1.0 - widthFraction) / 2.0;

        double yStart = (1.0 - heightFraction) / 2.0;

        return (xStart, widthFraction, yStart, heightFraction);

    }



    public static Rect? GetOverlapLocal(FrameworkElement el)

    {

        if (!IsAppActive()) return null;



        var r = GetElementScreenRect(el);

        if (r == null) return null;



        var region = GetSurfaceScreenRect() ?? GetBrowserScreenRect();

        if (region == null) return null;



        var o = Rect.Intersect(r.Value, region.Value);

        if (o.IsEmpty || o.Width < 1 || o.Height < 1) return null;



        double k = GetDeviceScale(el);

        return new Rect((o.Left - r.Value.Left) / k, (o.Top - r.Value.Top) / k, o.Width / k, o.Height / k);

    }



    public static Color ToGrayscale(Color c)

    {

        byte gray = (byte)Math.Round(0.299 * c.R + 0.587 * c.G + 0.114 * c.B);

        return Color.FromRgb(gray, gray, gray);

    }



    private static readonly List<WeakReference<System.Windows.Shapes.Rectangle>> BannerGlows = new();
    private static Brush? _bannerGlowBrush;
    private static Brush? _bannerWallBrush;
    private static bool _bannerHomeMode;
    private static readonly List<(WeakReference<Border> Wall, WeakReference<System.Windows.Shapes.Rectangle> Glow)> BannerLayers = new();

    public static Brush? BannerWallpaperBrush
    {
        get => _bannerWallBrush;
        set
        {
            _bannerWallBrush = value;
            ApplyBannerLayers();
        }
    }

    public static bool BannerHomeMode
    {
        get => _bannerHomeMode;
        set
        {
            _bannerHomeMode = value;
            ApplyBannerLayers();
        }
    }

    private static void ApplyBannerLayers()
    {
        BannerLayers.RemoveAll(l => !l.Wall.TryGetTarget(out _) || !l.Glow.TryGetTarget(out _));
        foreach (var l in BannerLayers)
        {
            if (l.Wall.TryGetTarget(out var wall))
            {
                
                wall.Visibility = _bannerHomeMode ? Visibility.Visible : Visibility.Collapsed;
            }
            if (l.Glow.TryGetTarget(out var glow))
                glow.Visibility = _bannerHomeMode ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private static void AttachBannerWallpaper(Border bar, Border wall, VisualBrush brush, Border tint)
    {
        const double pad = 48;
        void Update()
        {
            try
            {
                byte alpha = _bannerHomeMode ? (byte)0x00 : (byte)0x8C;
                if (tint.Background is SolidColorBrush tb && tb.Color.A != alpha)
                    tint.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x0E, 0x0E, 0x0E));
                var surface = WeatherBridge.WallpaperSurface;
                if (!_bannerHomeMode || surface == null || !surface.IsVisible || !bar.IsVisible || bar.ActualWidth <= 0 || bar.ActualHeight <= 0)
                {
                    if (brush.Visual != null) brush.Visual = null;
                    return;
                }
                var area = bar.TransformToVisual(surface).TransformBounds(new Rect(-pad, -pad, bar.ActualWidth + 2 * pad, bar.ActualHeight + 2 * pad));
                if (!ReferenceEquals(brush.Visual, surface)) brush.Visual = surface;
                if (brush.Viewbox != area) brush.Viewbox = area;
            }
            catch
            {
                brush.Visual = null;
            }
        }
        bar.LayoutUpdated += (_, _) => Update();
        bar.IsVisibleChanged += (_, _) => Update();
        WeatherBridge.SurfaceChanged += () => bar.Dispatcher.BeginInvoke(new Action(Update));
        Update();
    }

    private static void RegisterBannerWall(Border wall, System.Windows.Shapes.Rectangle glow)
    {
        BannerLayers.Add((new WeakReference<Border>(wall), new WeakReference<System.Windows.Shapes.Rectangle>(glow)));
        ApplyBannerLayers();
    }

    public static Brush BuildBannerStripBrush(Brush baseBrush, Brush? glow)
    {
        var group = new DrawingGroup();
        var rect = new Rect(0, 0, 1, 1);
        group.Children.Add(new GeometryDrawing(baseBrush, null, new RectangleGeometry(rect)));
        if (glow != null) group.Children.Add(new GeometryDrawing(glow, null, new RectangleGeometry(rect)));
        return new DrawingBrush(group) { Stretch = Stretch.Fill };
    }

    public static Brush? BannerGlowBrush
    {
        get => _bannerGlowBrush;
        set
        {
            _bannerGlowBrush = value;
            foreach (var r in BannerGlows)
                if (r.TryGetTarget(out var rect)) rect.Fill = value;
        }
    }

    private static void RegisterBannerGlow(System.Windows.Shapes.Rectangle rect)
    {
        BannerGlows.RemoveAll(r => !r.TryGetTarget(out _));
        BannerGlows.Add(new WeakReference<System.Windows.Shapes.Rectangle>(rect));
        rect.Fill = _bannerGlowBrush;
    }

    public static void StyleBannerCard(Border bar, bool homeGlass = false)
    {
        if (bar.Tag is string existingTag && existingTag == "BannerCard") return;
        bar.Tag = "BannerCard";
        var content = bar.Child;
        bar.Child = null;
        var glow = new System.Windows.Shapes.Rectangle { IsHitTestVisible = false, RadiusX = 9, RadiusY = 9 };
        RegisterBannerGlow(glow);
        var tint = new Border
        {
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromArgb(0x8C, 0x0E, 0x0E, 0x0E))
        };
        var layers = new Grid();
        var wall = new Border
        {
            IsHitTestVisible = false,
            Margin = new Thickness(-48),
            Effect = SettingsService.Current.DisableBlurEffects ? null : new System.Windows.Media.Effects.BlurEffect
            {
                Radius = 32,
                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            }
        };
        var wallHost = new Grid { IsHitTestVisible = false };
        wallHost.Children.Add(wall);
        var wallBrush = new VisualBrush { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, AutoLayoutContent = false };
        if (homeGlass) AttachBannerWallpaper(bar, wall, wallBrush, tint);
        wall.Background = wallBrush;
        RegisterBannerWall(wall, glow);
        layers.Children.Add(wallHost);
        layers.Children.Add(glow);
        layers.SizeChanged += (_, e) => layers.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 9, 9);   
        layers.Children.Add(tint);
        var oldPadding = bar.Padding;
        bar.Padding = new Thickness(0);
        if (content is FrameworkElement contentElement)
        {
            var m = contentElement.Margin;
            contentElement.Margin = new Thickness(m.Left + oldPadding.Left, m.Top + oldPadding.Top, m.Right + oldPadding.Right, m.Bottom + oldPadding.Bottom);
        }
        if (content != null) layers.Children.Add(content);
        bar.Child = layers;
        bar.SetResourceReference(Border.BackgroundProperty, "Brush_DeepBackground");
        bar.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);
        bar.BorderThickness = new Thickness(1);
        bar.CornerRadius = new CornerRadius(10);
        bar.Margin = new Thickness(10, 8, 10, 8);
        bar.HorizontalAlignment = HorizontalAlignment.Left;
    }

    public const double SidebarSearchBarBlurRadius = 32.0; // matches HomeGlassInlineLayer.BlurRadius (homepage widget glass, incl. search bar)



    // The homepage wallpaper's own edges (top, right) are the PASSIVE control

    // points — fixed markers, never adjusted. The sidebar's left edge and the

    // header's bottom edge are the ACTIVE ones: they must be solved so they

    // land exactly on the matching passive edge. A crop rect (in wallpaper-

    // texture fractions) computed against a container's real size is exactly

    // that solved position — UNTIL a blur Border's negative Margin (bleed, so

    // the Gaussian blur doesn't show a hard clipped edge) inflates the actual

    // rendered box beyond the container. Stretch="Fill" then maps the crop

    // across that larger, inflated box instead — silently breaking the

    // connection (shows up as zoom + shift). This re-solves the crop so it

    // still lands exactly on the container's real edges despite the bleed.

    public static Rect ExpandViewboxForBleedMargin(Rect crop, double containerWidthDip, double containerHeightDip, double bleedPadDip)

    {

        if (containerWidthDip <= 0 || containerHeightDip <= 0) return crop;



        double inflatedWidth = containerWidthDip + 2 * bleedPadDip;

        double inflatedHeight = containerHeightDip + 2 * bleedPadDip;



        double newWidth = crop.Width * inflatedWidth / containerWidthDip;

        double newHeight = crop.Height * inflatedHeight / containerHeightDip;



        double newX = crop.X - (newWidth - crop.Width) / 2.0;

        double newY = crop.Y - (newHeight - crop.Height) / 2.0;



        return new Rect(newX, newY, newWidth, newHeight);

    }



    public static void ApplyBleedBrushCrop(ImageBrush brush, Rect crop, double containerWidthDip, double containerHeightDip, double bleedPadDip)

    {

        double cx = Math.Clamp(crop.X, 0.0, 0.999);

        double cy = Math.Clamp(crop.Y, 0.0, 0.999);

        double cw = Math.Clamp(crop.Width, 0.001, 1.0 - cx);

        double ch = Math.Clamp(crop.Height, 0.001, 1.0 - cy);



        brush.Stretch = Stretch.Fill;

        brush.ViewboxUnits = BrushMappingMode.RelativeToBoundingBox;

        brush.Viewbox = new Rect(cx, cy, cw, ch);

        brush.ViewportUnits = BrushMappingMode.RelativeToBoundingBox;



        if (containerWidthDip > 0 && containerHeightDip > 0 && bleedPadDip > 0)

        {

            double infW = containerWidthDip + 2.0 * bleedPadDip;

            double infH = containerHeightDip + 2.0 * bleedPadDip;

            brush.Viewport = new Rect(

                bleedPadDip / infW,

                bleedPadDip / infH,

                containerWidthDip / infW,

                containerHeightDip / infH);

        }

        else

        {

            brush.Viewport = new Rect(0, 0, 1, 1);

        }



        brush.TileMode = TileMode.FlipXY;

    }



    public static void ApplyOverlap(UIElement glassHost, Rect? overlap)

    {

        if (overlap == null)

        {

            glassHost.Visibility = Visibility.Collapsed;

            return;

        }

        glassHost.Clip = new RectangleGeometry(overlap.Value);

        glassHost.Visibility = Visibility.Visible;

    }



    public static (Action Unbind, Action Refresh) Bind(FrameworkElement host, ImageBrush brush, double padDip, Action<Rect?>? onOverlapChanged = null, bool requireOverlap = true, double offsetXDip = 0, double offsetYDip = 0)

    {

        FrameworkElement? boundSurface = null;

        Window? mainWindow = null;

        Window? hostWindow = null;

        bool attached = false;

        bool pending = false;



        void Recompute()

        {

            try

            {

                Rect? overlap = requireOverlap

                    ? GetOverlapLocal(host)

                    : (WeatherBridge.WallpaperSurface is { IsVisible: true } ? new Rect(0, 0, host.ActualWidth, host.ActualHeight) : (Rect?)null);

                onOverlapChanged?.Invoke(overlap);

                var wallpaper = WeatherBridge.ThemeWallpaper;

                var transform = (wallpaper != null && overlap != null) ? GetWallpaperTransform(host, padDip, offsetXDip, offsetYDip) : null;

                if (wallpaper == null || transform == null)

                {

                    brush.ImageSource = null;

                    return;

                }

                brush.ImageSource = wallpaper;

                brush.Stretch = Stretch.None; // Disable all WPF stretching; mapped absolutely

                brush.Transform = transform;

            }

            catch (Exception ex)

            {

                LogService.Write("HomeGlass", "Recompute failed: " + ex);

            }

        }



        void Schedule()

        {

            if (MainWindow.IsSidebarAnimating) return;

            Recompute();

            if (pending) return;

            pending = true;

            host.Dispatcher.BeginInvoke(new Action(() =>

            {

                pending = false;

                if (MainWindow.IsSidebarAnimating) return;

                Recompute();

            }), DispatcherPriority.Loaded);

        }



        void OnSizeChanged(object? s, SizeChangedEventArgs e) => Schedule();

        void OnVisibleChanged(object? s, DependencyPropertyChangedEventArgs e) => Schedule();

        void OnWindowChanged(object? s, EventArgs e) => Schedule();



        Action themeHandler = () => host.Dispatcher.BeginInvoke(new Action(Schedule));



        void RebindSurface()

        {

            if (boundSurface != null)

            {

                boundSurface.SizeChanged -= OnSizeChanged;

                boundSurface.IsVisibleChanged -= OnVisibleChanged;

            }

            boundSurface = WeatherBridge.WallpaperSurface;

            if (boundSurface != null)

            {

                boundSurface.SizeChanged += OnSizeChanged;

                boundSurface.IsVisibleChanged += OnVisibleChanged;

            }

            Schedule();

        }



        Action surfaceHandler = () => host.Dispatcher.BeginInvoke(new Action(RebindSurface));



        void SubscribeWindow(Window? w)

        {

            if (w == null) return;

            w.LocationChanged += OnWindowChanged;

            w.StateChanged += OnWindowChanged;

            w.SizeChanged += OnSizeChanged;

        }



        void UnsubscribeWindow(Window? w)

        {

            if (w == null) return;

            w.LocationChanged -= OnWindowChanged;

            w.StateChanged -= OnWindowChanged;

            w.SizeChanged -= OnSizeChanged;

        }



        void Attach()

        {

            if (attached) return;

            attached = true;

            host.SizeChanged += OnSizeChanged;

            host.IsVisibleChanged += OnVisibleChanged;

            mainWindow = Application.Current?.MainWindow;

            hostWindow = Window.GetWindow(host);

            SubscribeWindow(mainWindow);

            if (hostWindow != mainWindow) SubscribeWindow(hostWindow);

            if (Application.Current != null)

            {

                Application.Current.Activated += OnWindowChanged;

                Application.Current.Deactivated += OnWindowChanged;

            }

            WeatherBridge.ThemeUpdated += themeHandler;

            WeatherBridge.SurfaceChanged += surfaceHandler;

            RebindSurface();

        }



        void Detach()

        {

            if (!attached) return;

            attached = false;

            host.SizeChanged -= OnSizeChanged;

            host.IsVisibleChanged -= OnVisibleChanged;

            UnsubscribeWindow(mainWindow);

            if (hostWindow != mainWindow) UnsubscribeWindow(hostWindow);

            mainWindow = null;

            hostWindow = null;

            if (Application.Current != null)

            {

                Application.Current.Activated -= OnWindowChanged;

                Application.Current.Deactivated -= OnWindowChanged;

            }

            WeatherBridge.ThemeUpdated -= themeHandler;

            WeatherBridge.SurfaceChanged -= surfaceHandler;

            if (boundSurface != null)

            {

                boundSurface.SizeChanged -= OnSizeChanged;

                boundSurface.IsVisibleChanged -= OnVisibleChanged;

                boundSurface = null;

            }

        }



        RoutedEventHandler onLoaded = (s, e) => Attach();

        RoutedEventHandler onUnloaded = (s, e) => Detach();

        host.Loaded += onLoaded;

        host.Unloaded += onUnloaded;

        if (host.IsLoaded) Attach();



        return (

            Unbind: () =>

            {

                host.Loaded -= onLoaded;

                host.Unloaded -= onUnloaded;

                Detach();

            },

            Refresh: Schedule

        );

    }



    public const double DefaultEdgeGlassPad = 48.0;

    public const double DefaultEdgeGlassBlurRadius = 32.0;



    public static (Action Unbind, Action Refresh) AttachWallpaperEdgeGlass(

        FrameworkElement host,

        UIElement glassHost,

        Border blurTarget,

        double padDip = DefaultEdgeGlassPad,

        double blurRadius = DefaultEdgeGlassBlurRadius,

        Action<Rect?>? onOverlapChanged = null,

        double offsetXDip = 0,

        double offsetYDip = 0)

    {

        void UpdateBlur()

        {

            blurTarget.Effect = SettingsService.Current.DisableBlurEffects ? null : new System.Windows.Media.Effects.BlurEffect

            {

                Radius = blurRadius,

                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,

                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance

            };

        }

        UpdateBlur();



        Action onBlurChanged = () => host.Dispatcher.BeginInvoke(new Action(UpdateBlur));

        Controls.HomeGlassMotion.BlurSettingChanged += onBlurChanged;



        var brush = new ImageBrush();

        blurTarget.Background = brush;



        var (unbind, refresh) = Bind(host, brush, padDip, overlap =>

        {

            ApplyOverlap(glassHost, overlap);

            onOverlapChanged?.Invoke(overlap);

        }, requireOverlap: false, offsetXDip: offsetXDip, offsetYDip: offsetYDip);



        return (

            Unbind: () =>

            {

                Controls.HomeGlassMotion.BlurSettingChanged -= onBlurChanged;

                unbind();

            },

            Refresh: refresh

        );

    }



    public const double MinGlassSize = 8.0;



    public static bool IsGlassEligible(FrameworkElement el)

    {

        if (HomeGlass.GetExclude(el)) return false;

        if (el.ActualWidth < MinGlassSize || el.ActualHeight < MinGlassSize) return false;

        Brush? bg = el switch

        {

            Border b => b.Background,

            Panel p => p.Background,

            Control c => c.Background,

            _ => null

        };

        return bg is SolidColorBrush scb && scb.Color.A > 0 && scb.Color.A < 255;

    }

}



public static class HomeGlass

{

    public static readonly DependencyProperty ExcludeProperty =

        DependencyProperty.RegisterAttached("Exclude", typeof(bool), typeof(HomeGlass),

            new PropertyMetadata(false));



    public static void SetExclude(DependencyObject el, bool value) => el.SetValue(ExcludeProperty, value);

    public static bool GetExclude(DependencyObject el) => (bool)el.GetValue(ExcludeProperty);

}



public sealed class HomeGlassInlineLayer

{

    private enum Mode { None, Image, Video }



    private const double Pad = 48;

    private const double BlurRadius = 32;



    private readonly Grid _root;

    private readonly ImageBrush _imageSource;

    private readonly MediaElement _video;

    private readonly Grid _layer;

    private readonly Border _base;

    private readonly Border _blur;

    private readonly ImageBrush _blurImage;

    private VisualBrush? _blurVideo;

    private readonly Canvas _maskCanvas;

    private readonly Dictionary<FrameworkElement, Border> _shapes = new();

    private Mode _mode = Mode.None;

    private bool _refreshQueued;

    private DateTime _motionUntilUtc = DateTime.MinValue;

    private bool _motionHooked;

    private bool _flat;

    private readonly SolidColorBrush _flatBrush = new SolidColorBrush(Colors.Black);



    public Func<Color?>? FlatColorProvider { get; set; }



    public HomeGlassInlineLayer(Grid root, ImageBrush imageSource, MediaElement video)

    {

        _root = root;

        _imageSource = imageSource;

        _video = video;



        _base = new Border { Background = Brushes.Black };



        _blurImage = new ImageBrush

        {

            Stretch = Stretch.Fill,

            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox

        };

        BindingOperations.SetBinding(_blurImage, ImageBrush.ImageSourceProperty,

            new Binding(nameof(ImageBrush.ImageSource)) { Source = _imageSource });



        _blur = new Border

        {

            Margin = new Thickness(-Pad),

            Effect = BlurDisabled ? null : new System.Windows.Media.Effects.BlurEffect

            {

                Radius = BlurRadius,

                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,

                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance

            }

        };



        _layer = new Grid { IsHitTestVisible = false, ClipToBounds = true, Visibility = Visibility.Collapsed };

        _layer.Children.Add(_base);

        _layer.Children.Add(_blur);



        _maskCanvas = new Canvas { IsHitTestVisible = false };



        int idx = _root.Children.IndexOf(_video);

        _root.Children.Insert(idx >= 0 ? idx + 1 : 0, _layer);



        DependencyPropertyDescriptor.FromProperty(ImageBrush.ImageSourceProperty, typeof(ImageBrush))

            ?.AddValueChanged(_imageSource, OnSourceChanged);

        DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(MediaElement))

            ?.AddValueChanged(_video, OnSourceChanged);



        _root.SizeChanged += OnRootSizeChanged;

        _root.IsVisibleChanged += OnRootVisibleChanged;

        _root.Loaded += OnRootLoaded;

        _root.Unloaded += OnRootUnloaded;

        if (_root.IsLoaded) HookMotion();

        QueueRefresh();

    }



    public void Register(FrameworkElement el)

    {

        if (HomeGlass.GetExclude(el)) return;

        if (_shapes.ContainsKey(el)) return;

        var shape = new Border { Background = Brushes.Black, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

        _shapes[el] = shape;

        _maskCanvas.Children.Add(shape);

        el.SizeChanged += OnElementSizeChanged;

        el.IsVisibleChanged += OnElementVisibleChanged;

        el.Unloaded += OnElementUnloaded;

        QueueRefresh();

    }



    public void Unregister(FrameworkElement el)

    {

        if (!_shapes.TryGetValue(el, out var shape)) return;

        _shapes.Remove(el);

        _maskCanvas.Children.Remove(shape);

        el.SizeChanged -= OnElementSizeChanged;

        el.IsVisibleChanged -= OnElementVisibleChanged;

        el.Unloaded -= OnElementUnloaded;

        QueueRefresh();

    }



    private void OnElementUnloaded(object sender, RoutedEventArgs e) => Unregister((FrameworkElement)sender);



    public void RegisterSubtree(DependencyObject node)

    {

        if (node is FrameworkElement fe)

        {

            if (HomeGlass.GetExclude(fe)) return;

            if (!ReferenceEquals(fe, _root) && HomeGlassService.IsGlassEligible(fe))

                Register(fe);

        }



        int count = VisualTreeHelper.GetChildrenCount(node);

        for (int i = 0; i < count; i++)

            RegisterSubtree(VisualTreeHelper.GetChild(node, i));

    }



    public void Invalidate() => QueueRefresh();



    private static bool BlurDisabled => SettingsService.Current.DisableBlurEffects;



    private void OnBlurSettingChanged()

    {

        _root.Dispatcher.BeginInvoke(new Action(ApplyBlurSetting));

    }



    private void ApplyBlurSetting()

    {

        if (BlurDisabled)

        {

            _layer.OpacityMask = null;

            _blur.Background = null;

            _blur.Effect = null;

            _blurVideo = null;

            _maskBrush = null;

            _maskBitmap = null;

            _mode = Mode.None;

        }

        else

        {

            _blur.Effect = new System.Windows.Media.Effects.BlurEffect

            {

                Radius = BlurRadius,

                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,

                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance

            };

        }

        QueueRefresh();

    }



    private void OnRootLoaded(object sender, RoutedEventArgs e) => HookMotion();



    private void OnRootUnloaded(object sender, RoutedEventArgs e)

    {

        HomeGlassMotion.Pulsed -= OnMotionPulse;

        HomeGlassMotion.BlurSettingChanged -= OnBlurSettingChanged;

        StopMotion();

    }



    private void HookMotion()

    {

        HomeGlassMotion.Pulsed -= OnMotionPulse;

        HomeGlassMotion.Pulsed += OnMotionPulse;

        HomeGlassMotion.BlurSettingChanged -= OnBlurSettingChanged;

        HomeGlassMotion.BlurSettingChanged += OnBlurSettingChanged;

    }



    private void OnMotionPulse(int durationMs)

    {

        if (!_root.IsVisible) return;

        DateTime until = DateTime.UtcNow.AddMilliseconds(durationMs + 100);

        if (until > _motionUntilUtc) _motionUntilUtc = until;

        if (!_motionHooked)

        {

            _motionHooked = true;

            CompositionTarget.Rendering += OnMotionRendering;

        }

        QueueRefresh();

    }



    private void OnMotionRendering(object? sender, EventArgs e)

    {

        QueueRefresh();

        if (DateTime.UtcNow >= _motionUntilUtc) StopMotion();

    }



    private void StopMotion()

    {

        if (!_motionHooked) return;

        _motionHooked = false;

        CompositionTarget.Rendering -= OnMotionRendering;

        QueueRefresh();

    }



    public string DebugInfo()

    {

        int shown = 0;

        int stale = 0;

        foreach (var pair in _shapes)

        {

            var el = pair.Key;

            var shape = pair.Value;

            bool shapeShown = shape.Visibility == Visibility.Visible;

            if (shapeShown) shown++;

            bool shouldShow = false;

            Rect bounds = Rect.Empty;

            if (el.IsVisible && el.ActualWidth > 0 && el.ActualHeight > 0 && EffectiveOpacity(el) > 0.001)

            {

                try

                {

                    bounds = el.TransformToVisual(_root).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));

                    Rect clipped = GetAncestorClipRect(el, bounds);

                    shouldShow = !clipped.IsEmpty && clipped.Width >= 0.5 && clipped.Height >= 0.5;

                }

                catch (InvalidOperationException)

                {

                }

            }

            if (shouldShow != shapeShown) stale++;

            else if (shouldShow && (Math.Abs(Canvas.GetLeft(shape) - bounds.X) > 1 || Math.Abs(Canvas.GetTop(shape) - bounds.Y) > 1)) stale++;

        }

        return "shapes=" + _shapes.Count + " shown=" + shown + " stale=" + stale + " layer=" + _layer.Visibility + " refreshQueued=" + _refreshQueued;

    }



    private void OnSourceChanged(object? sender, EventArgs e) => QueueRefresh();

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) => QueueRefresh();

    private void OnElementSizeChanged(object sender, SizeChangedEventArgs e) => QueueRefresh();

    private void OnElementVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => QueueRefresh();



    private void OnRootVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)

    {

        QueueRefresh();

    }



    private DateTime _lastRefreshUtc = DateTime.MinValue;

    private DispatcherTimer? _throttleTimer;



    private DispatcherTimer CreateThrottleTimer()

    {

        var timer = new DispatcherTimer(DispatcherPriority.Render);

        timer.Tick += (s, e) =>

        {

            timer.Stop();

            Refresh();

        };

        return timer;

    }



    private void QueueRefresh()

    {

        if (_refreshQueued) return;

        _refreshQueued = true;

        double elapsedMs = (DateTime.UtcNow - _lastRefreshUtc).TotalMilliseconds;

        if (elapsedMs >= 16)

        {

            _root.Dispatcher.BeginInvoke(new Action(Refresh), DispatcherPriority.Render);

        }

        else

        {

            _throttleTimer ??= CreateThrottleTimer();

            _throttleTimer.Interval = TimeSpan.FromMilliseconds(16 - elapsedMs);

            _throttleTimer.Start();

        }

    }



    private Mode ResolveMode()

    {

        if (_video.Visibility == Visibility.Visible && _video.Source != null) return Mode.Video;

        return _imageSource.ImageSource != null ? Mode.Image : Mode.None;

    }



    private const double RescanIntervalMs = 500.0;

    private DateTime _lastRescanUtc = DateTime.MinValue;



    private void Refresh()

    {

        _refreshQueued = false;

        _lastRefreshUtc = DateTime.UtcNow;

        try

        {



            double w = _root.ActualWidth;

            double h = _root.ActualHeight;

            var mode = ResolveMode();

            bool flat = BlurDisabled;

            if (!_root.IsVisible || w <= 0 || h <= 0 || (!flat && mode == Mode.None) || _shapes.Count == 0)

            {

                _layer.Visibility = Visibility.Collapsed;

                return;

            }

            if (flat)

            {

                EnterFlat();

            }

            else

            {

                ExitFlat();

                ApplySource(mode, w, h);

            }

            UpdateMask(w, h);

            _layer.Visibility = Visibility.Visible;

        }

        catch (Exception ex)

        {

            LogService.Write("HomeGlass", "Inline refresh failed, falling back to transparency: " + ex);

            _layer.Visibility = Visibility.Collapsed;

        }

    }



    private void EnterFlat()

    {

        Color? provided = FlatColorProvider?.Invoke();

        Color gray = provided ?? Colors.Black;

        _flatBrush.Color = Color.FromArgb(235, gray.R, gray.G, gray.B);



        if (!_flat)

        {

            _flat = true;

            _layer.OpacityMask = null;

            _maskBrush = null;

            _maskBitmap = null;

            _base.Visibility = Visibility.Collapsed;

            _blur.Visibility = Visibility.Collapsed;

            if (!_layer.Children.Contains(_maskCanvas)) _layer.Children.Add(_maskCanvas);

        }



        foreach (var shape in _shapes.Values)

        {

            if (!ReferenceEquals(shape.Background, _flatBrush)) shape.Background = _flatBrush;

        }

    }



    private void ExitFlat()

    {

        if (!_flat) return;

        _flat = false;

        _layer.Children.Remove(_maskCanvas);

        _base.Visibility = Visibility.Visible;

        _blur.Visibility = Visibility.Visible;

        foreach (var shape in _shapes.Values) shape.Background = Brushes.Black;

        _maskSignature = 0;

    }



    private void ApplySource(Mode mode, double w, double h)

    {

        var baseBrush = (Window.GetWindow(_root)?.Background as SolidColorBrush) ?? Brushes.Black;

        if (!ReferenceEquals(_base.Background, baseBrush)) _base.Background = baseBrush;



        if (mode != _mode)

        {

            _mode = mode;

            var opacityBinding = mode == Mode.Video

                ? new Binding(nameof(UIElement.Opacity)) { Source = _video }

                : new Binding(nameof(Brush.Opacity)) { Source = _imageSource };

            BindingOperations.SetBinding(_blur, UIElement.OpacityProperty, opacityBinding);

        }



        if (mode == Mode.Video)

        {

            _blurVideo ??= new VisualBrush(_video)

            {

                Stretch = Stretch.Fill,

                ViewboxUnits = BrushMappingMode.Absolute

            };

            _blurVideo.Viewbox = new Rect(-Pad, -Pad, w + 2 * Pad, h + 2 * Pad);

            if (!ReferenceEquals(_blur.Background, _blurVideo)) _blur.Background = _blurVideo;

            return;

        }



        var src = _imageSource.ImageSource;

        if (src == null || src.Width <= 0 || src.Height <= 0) throw new InvalidOperationException("wallpaper image has no size");

        var frame = HomeGlassService.GetWallpaperFrame(new Rect(0, 0, w, h), src.Width / src.Height);

        _blurImage.Viewbox = new Rect(

            (-Pad - frame.X) / frame.Width,

            (-Pad - frame.Y) / frame.Height,

            (w + 2 * Pad) / frame.Width,

            (h + 2 * Pad) / frame.Height);

        if (!ReferenceEquals(_blur.Background, _blurImage)) _blur.Background = _blurImage;

    }



    private double EffectiveOpacity(FrameworkElement el)

    {

        double op = 1.0;

        DependencyObject? cur = el;

        while (cur != null && !ReferenceEquals(cur, _root))

        {

            if (cur is UIElement u) op *= u.Opacity;

            cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : null;

        }

        return op;

    }



    private void UpdateMask(double w, double h)

    {

        _maskCanvas.Width = w;

        _maskCanvas.Height = h;

        foreach (var pair in _shapes)

        {

            var el = pair.Key;

            var shape = pair.Value;

            bool diag = el.Name == "TestClockPill2";

            if (!el.IsVisible || el.ActualWidth <= 0 || el.ActualHeight <= 0)

            {

                shape.Visibility = Visibility.Collapsed;

                continue;

            }

            double op = EffectiveOpacity(el);

            if (diag) LogService.Write("PillDiag", $"op={op:0.###} isVisible={el.IsVisible} w={el.ActualWidth:0.#} h={el.ActualHeight:0.#} isLoaded={el.IsLoaded} inShapes={_shapes.ContainsKey(el)}");

            if (op <= 0.001)

            {

                shape.Visibility = Visibility.Collapsed;

                if (diag) LogService.Write("PillDiag", "  -> collapsed (opacity/visible/size gate)");

                continue;

            }

            Rect b;

            try

            {

                b = el.TransformToVisual(_root).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));

                if (diag) LogService.Write("PillDiag", $"  -> bounds x={b.X:0.#} y={b.Y:0.#} w={b.Width:0.#} h={b.Height:0.#}");

            }

            catch (InvalidOperationException ex)

            {

                shape.Visibility = Visibility.Collapsed;

                if (diag) LogService.Write("PillDiag", "  -> TransformToVisual threw: " + ex.Message);

                continue;

            }

            Rect visible = GetAncestorClipRect(el, b);

            if (visible.IsEmpty || visible.Width < 0.5 || visible.Height < 0.5)

            {

                shape.Visibility = Visibility.Collapsed;

                continue;

            }

            CornerRadius cr = el is Border bEl ? bEl.CornerRadius : new CornerRadius(0);
            shape.CornerRadius = cr;

            bool isMeaningfullyClipped = Math.Abs(visible.X - b.X) >= 1.0 ||
                                         Math.Abs(visible.Y - b.Y) >= 1.0 ||
                                         Math.Abs(visible.Width - b.Width) >= 1.0 ||
                                         Math.Abs(visible.Height - b.Height) >= 1.0;
            if (!isMeaningfullyClipped)
            {
                shape.Clip = null;
            }
            else
            {
                double rx = Math.Max(cr.TopLeft, Math.Max(cr.TopRight, Math.Max(cr.BottomLeft, cr.BottomRight)));
                shape.Clip = rx > 0
                    ? new RectangleGeometry(new Rect(visible.X - b.X, visible.Y - b.Y, visible.Width, visible.Height), rx, rx)
                    : new RectangleGeometry(new Rect(visible.X - b.X, visible.Y - b.Y, visible.Width, visible.Height));
            }

            Canvas.SetLeft(shape, b.X);

            Canvas.SetTop(shape, b.Y);

            shape.Width = b.Width;

            shape.Height = b.Height;

            shape.CornerRadius = el is Border border ? border.CornerRadius : new CornerRadius(0);

            shape.Opacity = op;

            shape.Visibility = Visibility.Visible;

            if (diag) LogService.Write("PillDiag", $"  -> shape set: opacity={shape.Opacity:0.###} visibility={shape.Visibility} cornerRadius={shape.CornerRadius}");

        }

        if (_flat) return;

        int signature = ComputeMaskSignature(w, h);

        if (signature == _maskSignature && _maskBitmap != null && ReferenceEquals(_layer.OpacityMask, _maskBrush)) return;

        _maskSignature = signature;

        RasterizeMask(w, h);

    }



    private int _maskSignature;



    private int ComputeMaskSignature(double w, double h)

    {

        var hash = new HashCode();

        hash.Add(_shapes.Count);

        hash.Add((int)Math.Round(w));

        hash.Add((int)Math.Round(h));

        hash.Add((int)Math.Round(GetMaskDeviceScale() * 1000));

        foreach (var shape in _shapes.Values)

        {

            if (shape.Visibility != Visibility.Visible)

            {

                hash.Add(0);

                continue;

            }

            hash.Add((int)Math.Round(Canvas.GetLeft(shape) * 4));

            hash.Add((int)Math.Round(Canvas.GetTop(shape) * 4));

            hash.Add((int)Math.Round(shape.Width * 4));

            hash.Add((int)Math.Round(shape.Height * 4));

            hash.Add((int)Math.Round(shape.Opacity * 255));

            hash.Add(shape.CornerRadius.TopLeft);

            hash.Add(shape.Clip?.Bounds ?? Rect.Empty);

        }

        return hash.ToHashCode();

    }



    private Rect GetAncestorClipRect(FrameworkElement el, Rect bounds)

    {

        Rect result = bounds;

        DependencyObject? cur = VisualTreeHelper.GetParent(el);

        while (cur != null && !ReferenceEquals(cur, _root))

        {

            if (cur is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)

            {

                Rect? clipLocal = null;

                if (fe.Clip != null) clipLocal = fe.Clip.Bounds;

                else if (fe.ClipToBounds || fe is ScrollViewer) clipLocal = new Rect(0, 0, fe.ActualWidth, fe.ActualHeight);



                if (clipLocal.HasValue)

                {

                    try

                    {

                        Rect inRoot = fe.TransformToVisual(_root).TransformBounds(clipLocal.Value);

                        result.Intersect(inRoot);

                        if (result.IsEmpty) return Rect.Empty;

                    }

                    catch (InvalidOperationException)

                    {

                        return bounds;

                    }

                }

            }

            cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : null;

        }

        return result;

    }



    private double GetMaskDeviceScale()

    {

        var src = PresentationSource.FromVisual(_root);

        return src?.CompositionTarget != null ? src.CompositionTarget.TransformToDevice.M11 : 1.0;

    }



    private RenderTargetBitmap? _maskBitmap;

    private ImageBrush? _maskBrush;

    private int _maskPw;

    private int _maskPh;

    private double _maskScale;



    private void RasterizeMask(double w, double h)

    {

        double k = GetMaskDeviceScale();

        int pw = Math.Max(1, (int)Math.Round(w * k));

        int ph = Math.Max(1, (int)Math.Round(h * k));



        _maskCanvas.Measure(new Size(w, h));

        _maskCanvas.Arrange(new Rect(0, 0, w, h));



        if (_maskBitmap == null || pw != _maskPw || ph != _maskPh || Math.Abs(k - _maskScale) > 0.0001)

        {

            _maskPw = pw;

            _maskPh = ph;

            _maskScale = k;

            _maskBitmap = new RenderTargetBitmap(pw, ph, 96 * k, 96 * k, PixelFormats.Pbgra32);

            _maskBrush = new ImageBrush(_maskBitmap)

            {

                Stretch = Stretch.Fill,

                ViewportUnits = BrushMappingMode.Absolute,

                Viewport = new Rect(0, 0, w, h)

            };

        }

        else

        {

            _maskBitmap.Clear();

            _maskBrush!.Viewport = new Rect(0, 0, w, h);

        }



        _maskBitmap.Render(_maskCanvas);



        if (!ReferenceEquals(_layer.OpacityMask, _maskBrush))

            _layer.OpacityMask = _maskBrush;

    }

}

