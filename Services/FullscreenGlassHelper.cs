using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Horizon.Stealth.Services;

/// <summary>
/// Attaches real-time DWM blur (ACCENT_ENABLE_BLURBEHIND + #8C0E0E0E scrim + fallback cascade)
/// unconditionally to fullscreen manager windows.
/// </summary>
public static class FullscreenGlassHelper
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GlassMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmExtendFrameIntoClientArea")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref GlassMargins margins);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    public static DateTime LastClosedUtc { get; private set; } = DateTime.MinValue;

    public const double MinWindowWidth = 520.0;

    public static bool HasOpenMenu => _openMenuCount > 0;

    public static event Action<bool>? MenuStateChanged;
    private static int _openMenuCount;

    public static void Attach(Window win, Panel glassHost)
    {
        if (win == null || glassHost == null) return;

        PositionBesideSidebar(win);
        AttachSidebarSlideAnimations(win);

        if (SettingsService.Current.DisableBlurEffects)
        {
            var flatBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x12, 0x12, 0x12)),
                IsHitTestVisible = false
            };
            Grid.SetRowSpan(flatBorder, 99);
            Grid.SetColumnSpan(flatBorder, 99);
            glassHost.Children.Insert(0, flatBorder);
            return;
        }

        var ownerMain = (win.Owner as MainWindow) ?? (Application.Current?.MainWindow as MainWindow);
        bool siteGlass = ownerMain != null && ownerMain.SidebarSiteGlow.Visibility == Visibility.Visible;
        var scrimBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(siteGlass ? (byte)0x8C : (byte)0x00, 0x0E, 0x0E, 0x0E)),
            IsHitTestVisible = false
        };
        Grid.SetRowSpan(scrimBorder, 99);
        Grid.SetColumnSpan(scrimBorder, 99);
        glassHost.Children.Insert(0, scrimBorder);
        InsertSnapshotWall(win, glassHost, siteGlass ? 60.0 : HomeGlassService.SidebarSearchBarBlurRadius);

        win.Background = Brushes.Transparent;

        if (new WindowInteropHelper(win).Handle != IntPtr.Zero)
        {
            PositionBesideSidebar(win);
            EnableNativeBlur(win, scrimBorder, glassHost);
        }
        else
        {
            void OnSourceInitialized(object? sender, EventArgs e)
            {
                win.SourceInitialized -= OnSourceInitialized;
                PositionBesideSidebar(win);
                EnableNativeBlur(win, scrimBorder, glassHost);
            }
            win.SourceInitialized += OnSourceInitialized;
        }
    }

    private static void InsertSnapshotWall(Window win, Panel glassHost, double blurRadius)
    {
        try
        {
            MainWindow? mw = (win.Owner as MainWindow) ?? (Application.Current?.MainWindow as MainWindow);
            if (mw == null) return;
            double sc = VisualTreeHelper.GetDpi(mw).DpiScaleX;
            if (sc <= 0) sc = 1.0;
            const double pad = 40;
            int px = (int)Math.Round((win.Left - pad) * sc);
            int py = (int)Math.Round((win.Top - pad) * sc);
            int pw = (int)Math.Round((win.Width + 2 * pad) * sc);
            int ph = (int)Math.Round((win.Height + 2 * pad) * sc);
            var snap = Views.TabSwitcherWindow.CaptureScreenArea(px, py, pw, ph);
            if (snap == null) return;
            var wall = new Border
            {
                Margin = new Thickness(-pad),
                IsHitTestVisible = false,
                Background = new ImageBrush(snap) { Stretch = Stretch.Fill },
                Effect = new System.Windows.Media.Effects.BlurEffect
                {
                    Radius = blurRadius,
                    KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                    RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
                }
            };
            Grid.SetRowSpan(wall, 99);
            Grid.SetColumnSpan(wall, 99);
            glassHost.ClipToBounds = true;
            glassHost.Children.Insert(0, wall);
        }
        catch (Exception ex)
        {
            LogService.Debug("glass", () => $"fullscreen snapshot failed: {ex.Message}");
        }
    }

    private static void PositionBesideSidebar(Window win)
    {
        MainWindow? mw = (win.Owner as MainWindow) ?? (Application.Current?.MainWindow as MainWindow);
        if (mw == null) return;

        double left, top, totalW, height;
        if (mw.WindowState == WindowState.Maximized)
        {
            var wa = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(mw).Handle).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(mw);
            left = wa.Left / dpi.DpiScaleX;
            top = wa.Top / dpi.DpiScaleY;
            totalW = wa.Width / dpi.DpiScaleX;
            height = wa.Height / dpi.DpiScaleY;
        }
        else
        {
            left = mw.Left;
            top = mw.Top;
            totalW = mw.ActualWidth;
            height = mw.ActualHeight;
        }

        double sidebarW = mw.GetVisibleSidebarWidth();
        win.WindowState = WindowState.Normal;
        win.Left = left;
        win.Top = top;
        win.Width = Math.Max(MinWindowWidth, totalW - sidebarW);
        win.Height = Math.Max(420, height);
    }

        [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr hRgn, bool redraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    private sealed class RevealState
    {
        public double P;
        public Action? Stop;
    }

    private static void ApplyReveal(IntPtr hwnd, double p)
    {
        if (!GetWindowRect(hwnd, out NativeRect r)) return;
        int w = r.Right - r.Left;
        int h = r.Bottom - r.Top;
        int visible = Math.Max(1, (int)Math.Round(w * Math.Clamp(p, 0.0, 1.0)));
        SetWindowRgn(hwnd, CreateRectRgn(w - visible, 0, w, h), true);
    }

    private static void StartReveal(Window win, FrameworkElement? root, RevealState state, double target, TimeSpan dur, bool easeOut, Action? done)
    {
        state.Stop?.Invoke();
        state.Stop = null;
        IntPtr hwnd = new WindowInteropHelper(win).Handle;
        if (hwnd == IntPtr.Zero)
        {
            state.P = target;
            if (root != null) root.Opacity = target;
            done?.Invoke();
            return;
        }

        double from = state.P;
        System.Diagnostics.Stopwatch? sw = null;
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            sw ??= System.Diagnostics.Stopwatch.StartNew();
            double t = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / dur.TotalMilliseconds);
            double e = easeOut ? 1.0 - Math.Pow(1.0 - t, 3.0) : (t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0);
            state.P = from + (target - from) * e;
            if (target >= 1.0 && t >= 1.0)
                SetWindowRgn(hwnd, IntPtr.Zero, true);
            else
                ApplyReveal(hwnd, state.P);
            if (root != null)
            {
                root.Opacity = state.P;
                if (root.RenderTransform is TranslateTransform tt) tt.X = (1.0 - state.P) * 56.0;
            }
            if (t >= 1.0)
            {
                CompositionTarget.Rendering -= handler;
                state.Stop = null;
                done?.Invoke();
            }
        };
        state.Stop = () => CompositionTarget.Rendering -= handler;
        CompositionTarget.Rendering += handler;
    }

    private static void ReapplyAccent(Window win)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == IntPtr.Zero || SettingsService.Current.DisableBlurEffects) return;
            var accent = new AccentPolicy
            {
                AccentState = 3,
                AccentFlags = 0,
                GradientColor = 0,
                AnimationId = 0
            };
            int size = Marshal.SizeOf(accent);
            ptr = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = 19,
                Data = ptr,
                SizeOfData = size
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        catch
        {
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeHGlobal(ptr);
        }
    }

    private static void AttachSidebarSlideAnimations(Window win)
    {
        FrameworkElement? root = win.Content as FrameworkElement;
        if (root != null)
        {
            root.Opacity = 0;
            root.RenderTransform = new TranslateTransform(56.0, 0.0);
        }
        var state = new RevealState();

        win.SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd != IntPtr.Zero) SetWindowRgn(hwnd, CreateRectRgn(0, 0, 1, 1), false);
        };

        win.Loaded += (_, _) =>
        {
            _openMenuCount++;
            MenuStateChanged?.Invoke(true);
            win.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!win.IsHitTestVisible) return;
                StartReveal(win, root, state, 1.0, TimeSpan.FromMilliseconds(340), true, () => ReapplyAccent(win));
            }), System.Windows.Threading.DispatcherPriority.Background);
        };

        bool isAnimatingOut = false;
        bool allowClose = false;
        win.Closing += (_, e) =>
        {
            if (allowClose) return;
            e.Cancel = true;
            if (isAnimatingOut) return;
            isAnimatingOut = true;
            win.IsHitTestVisible = false;
            LastClosedUtc = DateTime.UtcNow;
            _openMenuCount = Math.Max(0, _openMenuCount - 1);
            MenuStateChanged?.Invoke(_openMenuCount > 0);
            StartReveal(win, root, state, 0.0, TimeSpan.FromMilliseconds(260), false, () =>
            {
                allowClose = true;
                try { win.Close(); } catch { }
            });
        };
    }

    private static void EnableNativeBlur(Window win, Border scrimBorder, Panel glassHost)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == IntPtr.Zero) return;

            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget != null)
            {
                source.CompositionTarget.BackgroundColor = Colors.Transparent;
            }

            var margins = new GlassMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int corner = 2;
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            int dwmBorderNone = unchecked((int)0xFFFFFFFE);
            DwmSetWindowAttribute(hwnd, 34, ref dwmBorderNone, sizeof(int));

            var accent = new AccentPolicy
            {
                AccentState = 3, // ACCENT_ENABLE_BLURBEHIND
                AccentFlags = 0,
                GradientColor = 0,
                AnimationId = 0
            };
            int size = Marshal.SizeOf(accent);
            ptr = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(accent, ptr, false);

            var data = new WindowCompositionAttributeData
            {
                Attribute = 19,
                Data = ptr,
                SizeOfData = size
            };

            int result = SetWindowCompositionAttribute(hwnd, ref data);
            if (result == 0)
            {
                NativeGlassFallbackService.ApplyFallbackCascade(win, hwnd, scrimBorder, glassHost);
            }
        }
        catch (Exception ex)
        {
            LogService.Debug("glass", () => $"native blur failed: {ex.Message}");
            NativeGlassFallbackService.ApplyFallbackCascade(win, new WindowInteropHelper(win).Handle, scrimBorder, glassHost);
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeHGlobal(ptr);
        }
    }
}
