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

        var scrimBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x8C, 0x0E, 0x0E, 0x0E)),
            IsHitTestVisible = false
        };
        Grid.SetRowSpan(scrimBorder, 99);
        Grid.SetColumnSpan(scrimBorder, 99);
        glassHost.Children.Insert(0, scrimBorder);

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
        win.Width = Math.Max(520, totalW - sidebarW);
        win.Height = Math.Max(420, height);
    }

    private static void AttachSidebarSlideAnimations(Window win)
    {
        UIElement? root = win.Content as UIElement;
        if (root != null)
        {
            root.RenderTransformOrigin = new Point(1.0, 0.5);
            root.RenderTransform = new ScaleTransform(0.92, 1.0);
            root.Opacity = 0;
        }

        win.Loaded += (_, _) =>
        {
            var dur = TimeSpan.FromMilliseconds(190);
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            double targetLeft = win.Left;
            win.BeginAnimation(Window.LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(targetLeft + 90, targetLeft, dur) { EasingFunction = ease });
            if (root != null)
            {
                root.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, dur) { EasingFunction = ease });
                if (root.RenderTransform is ScaleTransform st)
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(0.92, 1.0, dur) { EasingFunction = ease });
            }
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

            var dur = TimeSpan.FromMilliseconds(150);
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn };
            double curLeft = win.Left;
            win.BeginAnimation(Window.LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(curLeft, curLeft + 90, dur) { EasingFunction = ease });

            if (root != null)
            {
                if (root.RenderTransform is ScaleTransform st)
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.92, dur) { EasingFunction = ease });
                var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(root.Opacity, 0, dur) { EasingFunction = ease };
                fadeOut.Completed += (_, _) =>
                {
                    allowClose = true;
                    try { win.Close(); } catch { }
                };
                root.BeginAnimation(UIElement.OpacityProperty, fadeOut);
            }
            else
            {
                allowClose = true;
                try { win.Close(); } catch { }
            }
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
