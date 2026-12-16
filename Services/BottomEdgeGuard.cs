using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Horizon.Stealth.Services;

internal static class BottomEdgeGuard
{
    private const int WmWindowPosChanging = 0x0046;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;

    public static void Attach(Window window)
    {
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
            Hook(window);
        else
            window.SourceInitialized += (_, _) => Hook(window);
    }

    private static void Hook(Window window)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        if (source == null) return;
        bool fullscreen = false;

        source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg != WmWindowPosChanging || IsIconic(hwnd)) return IntPtr.Zero;

            var pos = Marshal.PtrToStructure<WindowPos>(lParam);
            if ((pos.flags & SwpNoSize) != 0) return IntPtr.Zero;

            int x = pos.x;
            int y = pos.y;
            if ((pos.flags & SwpNoMove) != 0)
            {
                if (!GetWindowRect(hwnd, out var current)) return IntPtr.Zero;
                x = current.left;
                y = current.top;
            }

            var proposed = new Rect32 { left = x, top = y, right = x + pos.cx, bottom = y + pos.cy };
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromRect(ref proposed, 2), ref info)) return IntPtr.Zero;

            var mon = info.rcMonitor;
            bool covers = proposed.left <= mon.left && proposed.top <= mon.top && proposed.right >= mon.right;
            bool reachesBottom = proposed.bottom >= mon.bottom &&
                                 (proposed.top <= mon.top + 8 || proposed.bottom <= mon.bottom + 16);

            bool next = fullscreen;
            if (covers && proposed.bottom >= mon.bottom) next = true;
            else if (!covers || proposed.bottom < mon.bottom - 1) next = false;

            if (next != fullscreen)
            {
                fullscreen = next;
                window.Dispatcher.BeginInvoke(new Action(() => MarkFullscreen(hwnd, next)));
            }

            if (reachesBottom)
            {
                pos.cy = mon.bottom - 1 - y;
                Marshal.StructureToPtr(pos, lParam, false);
            }

            return IntPtr.Zero;
        });
    }

    private static void MarkFullscreen(IntPtr hwnd, bool value)
    {
        try
        {
            var taskbar = (ITaskbarList2)new TaskbarList();
            taskbar.HrInit();
            taskbar.MarkFullscreenWindow(hwnd, value);
            Marshal.ReleaseComObject(taskbar);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BottomEdgeGuard.MarkFullscreen");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32 { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect32 rcMonitor;
        public Rect32 rcWork;
        public uint dwFlags;
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarList { }

    [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList2
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}