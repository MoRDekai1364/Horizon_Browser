using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Horizon.Stealth.Services;

public static class WindowPlacementService
{
    private const string Tag = "PLACEMENT";
    private const int MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public NativePoint MinPosition;
        public NativePoint MaxPosition;
        public NativeRect NormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, int flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr hwnd, ref NativeWindowPlacement placement);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPlacement(IntPtr hwnd, ref NativeWindowPlacement placement);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    public static bool TryGetCursor(out int x, out int y)
    {
        x = 0;
        y = 0;
        try
        {
            if (!GetCursorPos(out var p))
            {
                LogService.Write(Tag, "GetCursorPos failed.");
                return false;
            }
            x = p.X;
            y = p.Y;
            return true;
        }
        catch (Exception ex)
        {
            LogService.Write(Tag, $"Cursor read failed: {ex.Message}");
            return false;
        }
    }

    public static bool TryPlaceByHeaderCenter(Window win, double headerCenterDip, int cursorX, int cursorY)
    {
        try
        {
            if (win == null)
            {
                LogService.Write(Tag, "Placement skipped: window is null.");
                return false;
            }

            IntPtr hwnd = new WindowInteropHelper(win).EnsureHandle();
            if (hwnd == IntPtr.Zero)
            {
                LogService.Write(Tag, $"Placement skipped: no window handle for {win.GetType().Name}.");
                return false;
            }

            var wp = new NativeWindowPlacement { Length = Marshal.SizeOf<NativeWindowPlacement>() };
            if (!GetWindowPlacement(hwnd, ref wp))
            {
                LogService.Write(Tag, $"GetWindowPlacement failed for {win.GetType().Name}, error {Marshal.GetLastWin32Error()}.");
                return false;
            }

            int w = wp.NormalPosition.Right - wp.NormalPosition.Left;
            int h = wp.NormalPosition.Bottom - wp.NormalPosition.Top;
            if (w <= 0 || h <= 0)
            {
                LogService.Write(Tag, $"Placement skipped: invalid normal size {w}x{h} for {win.GetType().Name}.");
                return false;
            }

            IntPtr currentMonitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            IntPtr targetMonitor = MonitorFromPoint(new NativePoint { X = cursorX, Y = cursorY }, MONITOR_DEFAULTTONEAREST);
            double currentScale = GetScale(currentMonitor);
            double targetScale = GetScale(targetMonitor);

            if (Math.Abs(currentScale - targetScale) > 0.001)
            {
                w = (int)Math.Round(w * targetScale / currentScale);
                h = (int)Math.Round(h * targetScale / currentScale);
            }

            var mi = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
            if (!GetMonitorInfo(targetMonitor, ref mi))
            {
                LogService.Write(Tag, $"GetMonitorInfo failed for {win.GetType().Name}, error {Marshal.GetLastWin32Error()}.");
                return false;
            }

            NativeRect work = mi.Work;
            int workW = work.Right - work.Left;
            int workH = work.Bottom - work.Top;
            if (workW <= 0 || workH <= 0)
            {
                LogService.Write(Tag, $"Placement skipped: invalid work area {workW}x{workH}.");
                return false;
            }

            if (w > workW) w = workW;
            if (h > workH) h = workH;

            int headerCenterPx = (int)Math.Round(headerCenterDip * targetScale);
            int left = Math.Clamp(cursorX - w / 2, work.Left, work.Right - w);
            int top = Math.Clamp(cursorY - headerCenterPx, work.Top, work.Bottom - h);

            wp.NormalPosition = new NativeRect { Left = left, Top = top, Right = left + w, Bottom = top + h };

            if (!SetWindowPlacement(hwnd, ref wp))
            {
                LogService.Write(Tag, $"SetWindowPlacement failed for {win.GetType().Name}, error {Marshal.GetLastWin32Error()}.");
                return false;
            }

            LogService.Write(Tag, $"{win.GetType().Name} placed at {left},{top} size {w}x{h} (cursor {cursorX},{cursorY}, scale {targetScale:F2}, headerCenter {headerCenterPx}px).");
            return true;
        }
        catch (Exception ex)
        {
            LogService.Write(Tag, $"Placement failed for {win?.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private static double GetScale(IntPtr monitor)
    {
        try
        {
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96.0;
        }
        catch (Exception ex)
        {
            LogService.Write(Tag, $"Monitor DPI read failed: {ex.Message}");
        }
        return 1.0;
    }
}