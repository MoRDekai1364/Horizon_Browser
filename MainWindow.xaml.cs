using System.IO;



using System.IO.Pipes;



using Horizon.Stealth.Services;



using Horizon.Stealth.Core;



using Horizon.Stealth.Views;



using System.Collections.ObjectModel;



using System.Windows.Controls.Primitives;



using System.Runtime.InteropServices;



using System.Windows.Media;



using System.Windows.Media.Animation;



using System.Windows;



using System.Windows.Controls;



using System.Windows.Input;



using System.Windows.Interop;



using System.Windows.Threading;



using System.Net.Http;



using System.Diagnostics;



using Windows.ApplicationModel.DataTransfer;



using Horizon.Stealth.ViewModels;



using System;



using System.Collections.Generic;



using System.Data;



using System.Globalization;



using System.Linq;



using System.Text;



using System.Text.Json;



using System.Threading.Tasks;



using Microsoft.Web.WebView2.Core;



using WpfAnimatedGif;



using System.Windows.Media.Imaging;



namespace Horizon.Stealth;



public partial class MainWindow : Window



{



    private Window? _mediaWidgetWindow;



    private ITaskbarList3? _mediaWidgetTaskbar;



    private const int FULLSCREEN_PRIMARY_TAB_COUNT = 6;



    private DispatcherTimer? _reflowDebounce;



    private const int REFLOW_DEBOUNCE_MS = 80;



    private double _lastGoodTabBarWidth = 0;



    private readonly HashSet<TabViewModel> _closingTabs = new();



    private readonly List<(string Url, string Title)> _closedTabHistory = new();



    private const int MaxClosedTabHistory = 25;



    public void ScheduleReflow()



    {



        if (_reflowDebounce == null)



        {



            _reflowDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(REFLOW_DEBOUNCE_MS) };



            _reflowDebounce.Tick += (_, _) => { _reflowDebounce.Stop(); ReflowTabs(); };



        }



        else



        {



            _reflowDebounce.Stop();



        }



        _reflowDebounce.Start();



    }



    private void ShowImageOverlay(string url)



    {



        _currentImageUrl = url;



        OverlaySingleImage.Visibility = Visibility.Visible;



    }



    private void HideImageOverlay()



    {



        OverlaySingleImage.Visibility = Visibility.Collapsed;



        _currentImageUrl = "";



    }



    private async void BtnDownloadImage_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentImageUrl)) return;
        string targetUrl = _currentImageUrl;
        var view = _activeTabView;
        HideImageOverlay();
        if (GetCurrentTabViewModel() is TabViewModel current)
            current.ImageUrl = null;
        if (view == null)
        {
            LogService.Write("DOWNLOAD", "Image download failed: no active tab view.");
            return;
        }
        try
        {
            await view.DownloadContextMediaAsync(targetUrl, "image");
        }
        catch (Exception ex)
        {
            LogService.Write("DOWNLOAD", $"Image download failed: {ex.Message}");
        }
    }



    {



        if (string.IsNullOrEmpty(_currentImageUrl)) return;



        string targetUrl = _currentImageUrl;



        HideImageOverlay();



        



        if (GetCurrentTabViewModel() is TabViewModel current)



            current.ImageUrl = null;



        



        try



        {



            string fileName = System.IO.Path.GetFileNameWithoutExtension(targetUrl);



            if (string.IsNullOrEmpty(fileName)) fileName = "image_download";



            if (fileName.Contains('?')) fileName = fileName.Substring(0, fileName.IndexOf('?'));



            



            string ext = ".jpg";



            if (targetUrl.Contains(".png", StringComparison.OrdinalIgnoreCase)) ext = ".png";



            else if (targetUrl.Contains(".gif", StringComparison.OrdinalIgnoreCase)) ext = ".gif";



            else if (targetUrl.Contains(".webp", StringComparison.OrdinalIgnoreCase)) ext = ".webp";



            



            string? pickedImagePath = Horizon.Stealth.Controls.BrowserView.ResolveDownloadTarget(fileName + ext, this);
            if (pickedImagePath == null) return;
            string path = pickedImagePath;



            int count = 1;



            while (string.IsNullOrEmpty(path))



            {



                path = System.IO.Path.Combine(SettingsService.Current.DownloadsPath, $"{fileName} ({count}){ext}");



                count++;



            }



            



            var bytes = await _imageHttp.GetByteArrayAsync(targetUrl);



            await System.IO.File.WriteAllBytesAsync(path, bytes);



            LogService.Write("DOWNLOAD", $"Saved standalone image to {path}");



        }



        catch (Exception ex)



        {



            LogService.Write("DOWNLOAD", $"Image download failed: {ex.Message}");



        }



    }



    private void BtnDismissImageOverlay_Click(object sender, RoutedEventArgs e)



    {



        HideImageOverlay();



        if (GetCurrentTabViewModel() is TabViewModel current)



        {



            current.ImageUrl = null;



        }



    }



    



    [ComImport]
    [Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDataTransferManagerInterop
    {
        [PreserveSig]
        int GetForWindow(IntPtr appWindow, [In] ref Guid riid, out IntPtr dataTransferManager);

        [PreserveSig]
        int ShowShareUIForWindow(IntPtr appWindow);
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = true)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, [In] ref Guid iid, out IntPtr factory);

    private static Guid _dtmIid = new Guid("a5caee9b-8708-49d1-8d36-67d25a8da00c");



    public ObservableCollection<TabViewModel> Tabs { get; set; } = new();



    public ObservableCollection<TabViewModel> OverflowTabs { get; set; } = new();



    private List<TabViewModel> _allTabs = new();



    private Dictionary<TabViewModel, Controls.BrowserView> _tabViews = new();



    private Controls.BrowserView? _activeTabView = null;



    private async Task UpdateTabMediaMetadataAsync(TabViewModel tab, Controls.BrowserView browser)



    {



        if (browser.MainWebView?.CoreWebView2 == null || browser.IsProcessCrashed) return;



        try



        {



            string script = @"(() => {



                let title = null;



                let artist = '';



                if (__HZ_MUSIC_HOST__) {



                    const md = navigator.mediaSession && navigator.mediaSession.metadata;



                    if (md && md.title) {



                        title = md.title;



                        if (md.artist) artist = md.artist;



                    }



                    if (!title) {



                        const pt = document.querySelector('ytmusic-player-bar .title');



                        if (pt && pt.innerText.trim()) title = pt.innerText.trim();



                    }



                    if (!artist) {



                        const pb = document.querySelector('ytmusic-player-bar .byline');



                        if (pb && pb.innerText.trim()) artist = pb.innerText.split('•')[0].trim();



                    }



                }



                const m = document.querySelector('video, audio');



                if (!title && m && m.title) title = m.title;



                if (!title) {



                    const yt = document.querySelector('h1.style-scope.ytd-watch-metadata');



                    if (yt) title = yt.innerText;



                }



                if (!title) {



                    const og = document.querySelector('meta[property=""og:title""]');



                    if (og) title = og.content;



                }



                if (!title) title = document.title || null;



                const ytc = document.querySelector('ytd-channel-name a, ytd-video-owner-renderer a, #owner-name a, .ytp-title-channel-name');



                if (ytc) artist = ytc.innerText.trim();



                if (!artist) {



                    const sp = document.querySelector('[data-testid=""creator-link""], [data-testid=""now-playing-widget""] a[href^=""/artist""]');



                    if (sp) artist = sp.innerText.trim();



                }



                if (!artist) {



                    const sc = document.querySelector('.playbackSoundBadge__titleContext, .soundTitle__username');



                    if (sc) artist = sc.innerText.trim();



                }



                if (!artist) {



                    const meta = document.querySelector('meta[name=""author""], meta[property=""og:audio:artist""], meta[property=""music:musician""], meta[name=""music:musician""]');



                    if (meta) artist = meta.content.trim();



                }



                if (!artist && title && (title.includes(' - ') || title.includes(' – ') || title.includes(' — '))) {



                    const sep = title.includes(' — ') ? ' — ' : (title.includes(' – ') ? ' – ' : ' - ');



                    const parts = title.split(sep);



                    if (parts.length >= 2) {



                        artist = parts[0].trim();



                        title = parts.slice(1).join(sep).trim();



                    }



                }



                return JSON.stringify({ title: title, artist: artist });



            })()";



            string result = await browser.MainWebView.CoreWebView2.ExecuteScriptAsync(script.Replace("__HZ_MUSIC_HOST__", MusicSites.JsHostTest));



            if (!string.IsNullOrEmpty(result) && result != "null")



            {



                var unescaped = System.Text.Json.JsonSerializer.Deserialize<string>(result);



                if (!string.IsNullOrEmpty(unescaped))



                {



                    using var doc = System.Text.Json.JsonDocument.Parse(unescaped);



                    var root = doc.RootElement;



                    string parsedTitle = root.TryGetProperty("title", out var tp) && tp.ValueKind == System.Text.Json.JsonValueKind.String ? tp.GetString() ?? "" : "";



                    string parsedArtist = root.TryGetProperty("artist", out var ap) && ap.ValueKind == System.Text.Json.JsonValueKind.String ? ap.GetString() ?? "" : "";



                    if (!string.IsNullOrEmpty(parsedTitle))



                    {



                        tab.MediaTitle = parsedTitle;



                        if (tab.Title != parsedTitle) { tab.Title = parsedTitle; RefitMediaTabWidths(); }



                        ScheduleReflow();



                    }



                    tab.MediaArtist = parsedArtist;



                    Dispatcher.Invoke(RefreshWidgetDisplay);



                }



            }



        }



        catch { }



    }



    private string _currentImageUrl = "";



    private static readonly System.Net.Http.HttpClient _imageHttp = new();



    private static readonly Random _vizRng = new Random();



    private DispatcherTimer _headerTimer = new DispatcherTimer();



    private DispatcherTimer _webAppBarTimer = new DispatcherTimer();



    private DispatcherTimer _sidebarDwellTimer = new DispatcherTimer();



    private DispatcherTimer _sensorPollTimer   = new DispatcherTimer();



    private bool _isHeaderOpen = true;
    private bool _isHeaderLockedOpen = false;
    private long _lastHeaderActivityTick = 0;
    private Point _lastHeaderScreenPt = new Point(-1, -1);
    private bool _lastHeaderWasMouseDown = false;
    private long _lastCursorOutsideHeaderTick = 0;



    private bool _isSidebarLocked    = false;



    private DispatcherTimer _headerHideTimer = new DispatcherTimer();



    private bool _isReflowing = false;



    private bool _isFullscreen = false;



    private TabViewModel? _fullscreenTab;



    private bool _isWebAppMode = false;



    private WindowState _previousWindowState = WindowState.Normal;



    private ResizeMode _fsPrevResize = ResizeMode.CanResizeWithGrip;



    private System.Windows.Rect _fsPrevBounds = System.Windows.Rect.Empty;



    // ── Tab Drag & Drop ──────────────────────────────────────────────



    private TabViewModel?   _draggedTab      = null;



    private Point           _dragStartPoint;



    private bool            _isDragging      = false;



    private Window?         _dragGhost       = null;



    private int             _dragInsertIndex = -1;



    // ── Multi-select (Ctrl/Shift-click) ──────────────────────────────



    private HashSet<TabViewModel> _multiSelectedTabs = new();



    private TabViewModel?         _lastClickedTab    = null;



    // ── Sleeping tabs ─────────────────────────────────────────────────



    private readonly DispatcherTimer _sleepTimer = new() { Interval = TimeSpan.FromMinutes(1) };



    private const int  SLEEP_PROTECT_N       = 5;



    private const int  SLEEP_MIN_TABS        = 6;



    private const long SLEEP_RAM_HIGH_MB     = 2500;



    private const long SLEEP_RAM_MODERATE_MB = 2000;



    private Controls.BrowserView? _activeDownloadBrowser;



    // ── Header Widget ─────────────────────────────────────────────────



    private int              _widgetModeIndex  = 0;



    // ── Tab Switcher (Ctrl+Tab window) ───────────────────────────────



    private Views.TabSwitcherWindow? _tabSwitcherWindow = null;



    private List<TabViewModel>       _mruTabs           = new();



    private int                      _naturalWorkBottom = 0;



    private bool                     _isNarrowMode      = false;



    private Point            _widgetSwipeStart;



    private bool             _widgetSwiping    = false;



    private const double     _widgetSwipePx    = 18.0; // min drag distance to count as a swipe



    private DispatcherTimer? _widgetCycleTimer = null;



    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };



    private DateTime         _cpuLastCheck     = DateTime.UtcNow;



    private TimeSpan         _cpuLastTotal     = TimeSpan.Zero;



    private double           _cpuLastPct       = 0.0;



    private string           _weatherCache     = "⛅ N/A";



    private long             _cachedRamMb      = 0;



    private DateTime         _ramCacheTime     = DateTime.MinValue;
    private DateTime         _lastTabPressTime = DateTime.MinValue;



    private string           _weatherDetailCache   = "";



    private int              _weatherWmoCode       = -1;



    // Structured current-conditions cache (populated by FetchWeatherDetailAsync)



    private double _cachedWxTemp, _cachedWxFeelsLike, _cachedWxTempMax, _cachedWxTempMin;



    private int    _cachedWxHumidity, _cachedWxWindDir;



    private double _cachedWxWindSpd, _cachedWxWindGust;



    private double _cachedWxPrecip, _cachedWxDailyPrecip, _cachedWxRainChance;



    private double _cachedWxPressure, _cachedWxUv, _cachedWxVisM;



    private string _cachedWxSunrise = "", _cachedWxSunset = "", _cachedWxLoc = "";



    private double           _cachedWeatherLat     = 0;



    private double           _cachedWeatherLon     = 0;



    private string           _cachedWeatherTz      = "auto";



    private string           _cachedWeatherCity    = "";



    private const double          _widgetDefaultWidth   = 146.0;



    private LinearGradientBrush?  _weatherWidgetBrush;



    private DispatcherTimer? _weatherWidgetAnimTimer;



    private double           _weatherWidgetT       = 0.0;



    private int              _weatherWidgetPhase   = 0;



    private double           _weatherWidgetVizTime = 0.0;



    private double[]         _weatherWidgetAmps    = { 0.0, 0.0, 0.0 };



    private double           _weatherWidgetFade    = 0.0;



    private bool             _widgetFading     = false;



    private DispatcherTimer? _marqueeTimer;



    private double           _marqueeOffset    = 0;



    private double           _marqueeTextWidth = 0;



    private double           _marqueeViewportWidth = _widgetDefaultWidth - 12;



    private const double     _widgetTabGap     = 12.0;



    private bool             _isMarqueeRunning = false;



    private DispatcherTimer? _videoWidgetTimer = null;



    private readonly DispatcherTimer _sessionAutoSaveTimer = new() { Interval = TimeSpan.FromSeconds(20) };



    private bool             _widgetDragging   = false;



    private Point            _widgetDragOrigin;



    private DispatcherTimer? _batteryFlashTimer;



    private bool             _batteryFlashOn   = false;



    private const int        BatteryRedThreshold = 20;



    private static readonly (string Key, string Label)[] _allWidgetDefs =



    {



        ("Clock",      "🕐  Clock"),      ("CPU",        "⚡  CPU Usage"),



        ("RAM",        "💾  RAM Usage"),  ("Media",      "🎵  Media"),



        ("Weather",    "⛅  Weather"),     ("Calculator", "🧮  Calculator"),



        ("Notes",      "📝  Notes"),      ("Converter",  "⇄   Converter"),



        ("Calendar",   "📅  Calendar"),



        ("Notifications", "🔔  Notifications"), ("Battery", "🔋  Battery"),



    };



    private bool _closedForReal;



    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)



    {



        if (BackgroundKeepAliveService.InterceptClose()) { e.Cancel = true; return; }



        _closedForReal = true;



        _clockTimer.Stop();



        _widgetCycleTimer?.Stop();



        _weatherRefreshTimer?.Stop();



        _sensorPollTimer.Stop();



        _sleepTimer.Stop();



        _videoWidgetTimer?.Stop();



        _headerTimer.Stop();



        _webAppBarTimer.Stop();



        _sidebarDwellTimer.Stop();



        _headerHideTimer.Stop();



        _sessionAutoSaveTimer.Stop();



        SaveCurrentSession();   // save while _tabViews + WebViews are still alive



        foreach (var view in _tabViews.Values.ToList())



        {



            try { view.MainWebView?.Dispose(); } catch { }



        }



        _tabViews.Clear();



    }



    private void MainWindow_StateChanged(object? sender, EventArgs e)



    {



        if (WindowState == WindowState.Minimized



            && SettingsService.Current.MediaWidgetAutoShowOnMinimize



            && _allTabs.Any(t => t.IsPlayingAudio))



        {



            Dispatcher.BeginInvoke(new Action(() =>



            {



                if (WindowState != WindowState.Minimized) return;



                if (!_allTabs.Any(t => t.IsPlayingAudio)) return;



                OpenMusicControlsPopup();



                if (SettingsService.Current.MediaWidgetAutoShowMinimized && _mediaWidgetWindow != null)



                {



                    _mediaWidgetWindow.ShowInTaskbar = true;



                    _mediaWidgetWindow.WindowState    = WindowState.Minimized;



                }



            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);



        }



        if (WindowState == WindowState.Maximized)



        {



            BorderThickness = new Thickness(0);



        }



        else



        {



            MaxWidth  = double.PositiveInfinity;



            MaxHeight = double.PositiveInfinity;



            BorderThickness = new Thickness(1);



            if (SettingsService.Current.NarrowWindowMode == 0)



                this.MinWidth = Math.Max(400, SettingsService.Current.NarrowWindowThresholdPx);



            else



                this.MinWidth = 400;



        }



        if (WindowState == WindowState.Minimized)



        {



            // Drop all non-suspended WebViews to low memory mode



            foreach (var bv in _tabViews.Values)



            {



                try



                {



                    if (bv.MainWebView?.CoreWebView2 != null && !bv.MainWebView.CoreWebView2.IsSuspended)



                        bv.MainWebView.CoreWebView2.MemoryUsageTargetLevel =



                            CoreWebView2MemoryUsageTargetLevel.Low;



                }



                catch { }



            }



            // Ask Windows to page out the WPF process working set



            SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));



        }



        else



        {



            // Restore to normal on un-minimize (skip suspended — Resume() handles those)



            foreach (var bv in _tabViews.Values)



            {



                try



                {



                    if (bv.MainWebView?.CoreWebView2 != null && !bv.MainWebView.CoreWebView2.IsSuspended)



                        bv.MainWebView.CoreWebView2.MemoryUsageTargetLevel =



                            CoreWebView2MemoryUsageTargetLevel.Normal;



                }



                catch { }



            }



        }



    }



    // ── Taskbar-aware window management ─────────────────────────────────────



    // Handles: visible taskbar, auto-hide taskbar (all 4 edges), multi-monitor,



    // maximise constraints (WM_GETMINMAXINFO) AND manual resize/move clamping



    // (WM_WINDOWPOSCHANGING) so the window border never slides under the taskbar.



    private const int  WM_GETMINMAXINFO        = 0x0024;



    private const int  WM_WINDOWPOSCHANGING     = 0x0046;



    private const int  WM_LBUTTONDOWN          = 0x0201;



    private const int  WM_RBUTTONDOWN          = 0x0204;



    private const int  WM_NCLBUTTONDOWN        = 0x00A1;



    [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point pt);



    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);



    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);



    private const int VK_CONTROL = 0x11;



    private static bool IsCtrlPhysicallyDown()



        => (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;



    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);



    [DllImport("kernel32.dll")] private static extern IntPtr  CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);



    [DllImport("kernel32.dll")] private static extern bool    Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);



    [DllImport("kernel32.dll")] private static extern bool    Process32NextW (IntPtr snap, ref PROCESSENTRY32W e);



    [DllImport("kernel32.dll")] private static extern bool    CloseHandle    (IntPtr hObject);



    [DllImport("kernel32.dll")] private static extern bool    SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMin, IntPtr dwMax);



    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]



    private struct PROCESSENTRY32W



    {



        public uint    dwSize, cntUsage, th32ProcessID;



        public UIntPtr th32DefaultHeapID;



        public uint    th32ModuleID, cntThreads, th32ParentProcessID;



        public int     pcPriClassBase;



        public uint    dwFlags;



        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]



        public string  szExeFile;



    }



    private static long GetProcessTreeWorkingSetBytes()



    {



        const uint TH32CS_SNAPPROCESS = 0x00000002;



        var childMap = new Dictionary<int, List<int>>();



        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);



        if (snap == new IntPtr(-1)) goto fallback;



        try



        {



            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };



            if (Process32FirstW(snap, ref entry))



                do



                {



                    int pid = (int)entry.th32ProcessID, ppid = (int)entry.th32ParentProcessID;



                    if (!childMap.ContainsKey(ppid)) childMap[ppid] = new List<int>();



                    childMap[ppid].Add(pid);



                }



                while (Process32NextW(snap, ref entry));



        }



        finally { CloseHandle(snap); }



        long total = 0;



        var queue = new Queue<int>();



        queue.Enqueue(Process.GetCurrentProcess().Id);



        while (queue.Count > 0)



        {



            int cur = queue.Dequeue();



            try { var p = Process.GetProcessById(cur); p.Refresh(); total += p.WorkingSet64; } catch { }



            if (childMap.TryGetValue(cur, out var kids)) foreach (var k in kids) queue.Enqueue(k);



        }



        return total;



        fallback:



        var mp = Process.GetCurrentProcess(); mp.Refresh();



        return mp.WorkingSet64;



    }



    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;



    private const int DWMWCP_ROUND = 2; // DWM rounded corners (Windows 11+)



    private const int DWMWCP_ROUNDSMALL = 3; // DWM small-radius rounded corners (Windows 11+)



    private const uint MONITOR_DEFAULTTONEAREST = 2u;



    // AppBar messages + states



    private const uint ABM_GETSTATE      = 0x00000004;



    private const uint ABM_GETTASKBARPOS = 0x00000005;



    private const int  ABS_AUTOHIDE      = 0x00000001;



    private const uint ABE_LEFT   = 0;



    private const uint ABE_TOP    = 1;



    private const uint ABE_RIGHT  = 2;



    private const uint ABE_BOTTOM = 3;



    // 2 px gap reserved when taskbar is auto-hidden — enough for Windows to



    // trigger the slide-out animation without a visible gap to the user.



    private const int AUTOHIDE_GAP = 2;



    [StructLayout(LayoutKind.Sequential)] private struct WPT  { public int x, y; }



    [StructLayout(LayoutKind.Sequential)] private struct WRC  { public int left, top, right, bottom; }



    [StructLayout(LayoutKind.Sequential)] private struct WMMI



    { public WPT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }



    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)] private struct WMI



    { public int cbSize; public WRC rcMonitor; public WRC rcWork; public uint dwFlags; }



    [StructLayout(LayoutKind.Sequential)]



    private struct WINDOWPOS



    {



        public IntPtr hwnd, hwndInsertAfter;



        public int    x, y, cx, cy, flags;



    }



    private const int SWP_NOMOVE = 0x0002;



    private const int SWP_NOSIZE = 0x0001;



    [StructLayout(LayoutKind.Sequential)]



    private struct APPBARDATA



    {



        public int    cbSize;



        public IntPtr hWnd;



        public uint   uCallbackMessage;



        public uint   uEdge;



        public WRC    rc;



        public IntPtr lParam;



    }



    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);



    [DllImport("user32.dll")] private static extern bool   GetMonitorInfo(IntPtr hMonitor, ref WMI lpmi);



    [DllImport("user32.dll")] private static extern bool   GetWindowRect(IntPtr hWnd, out WRC lpRect);



    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint Flags);



    [DllImport("user32.dll")] private static extern IntPtr ActivateKeyboardLayout(IntPtr hkl, uint Flags);



    [DllImport("user32.dll")] private static extern int    GetKeyboardLayoutList(int nBuff, [Out] IntPtr[] lpList);



    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);



    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();



    [DllImport("user32.dll", CharSet = CharSet.Unicode)]



    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);



    [DllImport("shell32.dll")]



    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);



    private void ApplyWindowRoundedCorners(Window w)



    {



        w.SourceInitialized += (s, e) =>



        {



            try



            {



                var hwndW = new WindowInteropHelper(w).Handle;



                int pref = DWMWCP_ROUNDSMALL;



                DwmSetWindowAttribute(hwndW, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));



            }



            catch { }



        };



    }



    protected override void OnSourceInitialized(EventArgs e)



    {



        base.OnSourceInitialized(e);



        var hwnd = new WindowInteropHelper(this).Handle;



        HwndSource.FromHwnd(hwnd)?.AddHook(TaskbarWndProc);



        ApplyMainWindowIcon(hwnd);



        WebAppService.Changed += () => Dispatcher.BeginInvoke(new Action(() => UpdateInstallButtonVisibility(_lastWebAppUrl)));



        // Windows 11 rounded corners — no-op on Windows 10 and below



        try



        {



            int pref = DWMWCP_ROUND;



            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));



        }



        catch { }



    }



    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PrivateExtractIconsW")]



    private static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr[] phicon, int[] piconid, uint nIcons, uint flags);



    private static IntPtr _mainIconSmall = IntPtr.Zero;



    private static IntPtr _mainIconBig = IntPtr.Zero;



    private void ApplyMainWindowIcon(IntPtr hwnd)



    {



        try



        {



            string exe = Environment.ProcessPath ?? "";



            if (string.IsNullOrEmpty(exe) || !System.IO.File.Exists(exe))



            {



                LogService.Write("ICON", "Process path unavailable");



                return;



            }



            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;



            int small = (int)Math.Round(16 * scale);



            int big = (int)Math.Round(32 * scale);



            var hs = new IntPtr[1];



            var hb = new IntPtr[1];



            var ids = new int[1];



            uint ns = PrivateExtractIconsW(exe, 0, small, small, hs, ids, 1, 0);



            uint nb = PrivateExtractIconsW(exe, 0, big, big, hb, ids, 1, 0);



            if (ns > 0 && hs[0] != IntPtr.Zero)



            {



                _mainIconSmall = hs[0];



                SendMessage(hwnd, 0x0080, (IntPtr)0, _mainIconSmall);



            }



            if (nb > 0 && hb[0] != IntPtr.Zero)



            {



                _mainIconBig = hb[0];



                SendMessage(hwnd, 0x0080, (IntPtr)1, _mainIconBig);



            }



            LogService.Write("ICON", $"Applied small={ns} big={nb} sizes={small}/{big} exe={exe}");



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "ApplyMainWindowIcon");



        }



    }



    private IntPtr TaskbarWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_QUERYENDSESSION = 0x0011;
        const int WM_ENDSESSION      = 0x0016;
        const long ENDSESSION_CLOSEAPP = 0x00000001L;

        if (msg == WM_QUERYENDSESSION)
        {
            long lp = lParam.ToInt64();
            // Shield against external installer / uninstaller / Restart Manager shutdown requests
            if ((lp & ENDSESSION_CLOSEAPP) != 0)
            {
                LogService.Write("SYSTEM", "Shielded Horizon Browser: Rejected WM_QUERYENDSESSION (ENDSESSION_CLOSEAPP) from external installer/uninstaller.");
                handled = true;
                return IntPtr.Zero; // 0 = Refuse shutdown from installer/uninstaller
            }

            LogService.Write("SYSTEM", "Accepted genuine WM_QUERYENDSESSION for system shutdown/logoff.");
            SaveCurrentSession();
            handled = false;
            return new IntPtr(1);
        }

        if (msg == WM_ENDSESSION)
        {
            long lp = lParam.ToInt64();
            if ((lp & ENDSESSION_CLOSEAPP) != 0)
            {
                LogService.Write("SYSTEM", "Shielded Horizon Browser: Blocked WM_ENDSESSION (ENDSESSION_CLOSEAPP) from external installer/uninstaller.");
                handled = true;
                return IntPtr.Zero;
            }
        }

        if      (msg == WM_GETMINMAXINFO)     HandleMaximizeConstraints(hwnd, lParam, ref handled);
        else if (msg == WM_WINDOWPOSCHANGING) HandleWindowPositionChanging(hwnd, lParam);

        return IntPtr.Zero;
    }



    // ── WM_GETMINMAXINFO — maximised position & size ─────────────────────────



    private void HandleMaximizeConstraints(IntPtr hwnd, IntPtr lParam, ref bool handled)



    {



        var mmi     = (WMMI)Marshal.PtrToStructure(lParam, typeof(WMMI))!;



        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);



        if (monitor == IntPtr.Zero) return;



        var mi = new WMI { cbSize = Marshal.SizeOf(typeof(WMI)) };



        GetMonitorInfo(monitor, ref mi);



        WRC work = _isFullscreen ? mi.rcMonitor : mi.rcWork;



        if (!_isFullscreen) AdjustForAutoHideTaskbar(monitor, mi, ref work);
        if (!_isFullscreen && work.bottom >= mi.rcMonitor.bottom) work.bottom = mi.rcMonitor.bottom - 1;



        mmi.ptMaxPosition.x  = work.left   - mi.rcMonitor.left;



        mmi.ptMaxPosition.y  = work.top    - mi.rcMonitor.top;



        mmi.ptMaxSize.x      = work.right  - work.left;



        mmi.ptMaxSize.y      = work.bottom - work.top;



        int _nwMode      = SettingsService.Current.NarrowWindowMode;



        int _nwThreshold = SettingsService.Current.NarrowWindowThresholdPx;



        mmi.ptMinTrackSize.x = _nwMode == 0 ? Math.Max(400, _nwThreshold) : 400;



        mmi.ptMinTrackSize.y = 300;



        Marshal.StructureToPtr(mmi, lParam, true);



        handled = true;



    }



    // ── WM_WINDOWPOSCHANGING — clamps every manual move & resize ─────────────



    // Tray hwnd is constant for the lifetime of the session; cache it once.



    private IntPtr _cachedTrayHwnd = IntPtr.Zero;



    private void HandleWindowPositionChanging(IntPtr hwnd, IntPtr lParam)



    {



        if (_isFullscreen) return;



        var wp = (WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(WINDOWPOS))!;



        if ((wp.flags & SWP_NOMOVE) != 0 && (wp.flags & SWP_NOSIZE) != 0) return;



        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);



        if (monitor == IntPtr.Zero) return;



        var mi = new WMI { cbSize = Marshal.SizeOf(typeof(WMI)) };



        GetMonitorInfo(monitor, ref mi);



        WRC work = mi.rcWork;



        // Only invoke auto-hide detection when rcWork == rcMonitor (bar may be hidden).



        // During a normal drag the work area is always smaller, so this is nearly always skipped,



        // which avoids the expensive FindWindow + SHAppBarMessage calls on every mouse-move message.



        bool rcWorkMatchesMonitor =



            work.left == mi.rcMonitor.left && work.top    == mi.rcMonitor.top &&



            work.right == mi.rcMonitor.right && work.bottom == mi.rcMonitor.bottom;



        if (rcWorkMatchesMonitor)



            AdjustForAutoHideTaskbar(monitor, mi, ref work);



        if (work.bottom >= mi.rcMonitor.bottom) work.bottom = mi.rcMonitor.bottom - 1;

        GetWindowRect(hwnd, out var cur);



        int left   = (wp.flags & SWP_NOMOVE) != 0 ? cur.left              : wp.x;



        int top    = (wp.flags & SWP_NOMOVE) != 0 ? cur.top               : wp.y;



        int width  = (wp.flags & SWP_NOSIZE) != 0 ? cur.right  - cur.left : wp.cx;



        int height = (wp.flags & SWP_NOSIZE) != 0 ? cur.bottom - cur.top  : wp.cy;



        bool changed = false;



        // Bottom edge — most common case (taskbar at the bottom).



        // Self-calibrate the natural work bottom: if the work area extends to within 80px



        // of the monitor bottom it is a normal taskbar state (not a soft keyboard).



        if (work.bottom >= mi.rcMonitor.bottom - 80)



            _naturalWorkBottom = work.bottom;



        // When the soft keyboard is visible it shrinks work.bottom by 150-500px.



        // In that case let the OS move the window freely — clamping creates a black gap.



        bool softKeyboardActive = _naturalWorkBottom > 0 && work.bottom < _naturalWorkBottom - 120;



        if (!softKeyboardActive && top + height > work.bottom)



        {



            if ((wp.flags & SWP_NOSIZE) == 0) height = Math.Max(300, work.bottom - top);



            else                               top    = work.bottom - height;



            changed = true;



        }



        // Top edge



        if (top < work.top) { top = work.top; changed = true; }



        // Right edge



        if (left + width > work.right)



        {



            if ((wp.flags & SWP_NOSIZE) == 0) width = Math.Max(400, work.right - left);



            else                               left  = work.right - width;



            changed = true;



        }



        // Left edge



        if (left < work.left) { left = work.left; changed = true; }



        if (!changed) return;



        wp.x = left; wp.y = top; wp.cx = width; wp.cy = height;



        Marshal.StructureToPtr(wp, lParam, true);



    }



    // ── Auto-hide taskbar detection ──────────────────────────────────────────



    // When auto-hide is ON, rcWork == rcMonitor (the OS doesn't subtract the



    // hidden bar). We detect it and shrink the effective work rect by AUTOHIDE_GAP



    // on the correct edge so Windows can still trigger the slide-out animation.



    private void AdjustForAutoHideTaskbar(IntPtr monitor, WMI mi, ref WRC work)



    {



        // If rcWork is already smaller than rcMonitor the bar is visible — nothing to do.



        if (work.left   > mi.rcMonitor.left   || work.top    > mi.rcMonitor.top  ||



            work.right  < mi.rcMonitor.right  || work.bottom < mi.rcMonitor.bottom) return;



        // Cache the tray hwnd — it never changes while the shell is running.



        if (_cachedTrayHwnd == IntPtr.Zero)



            _cachedTrayHwnd = FindWindow("Shell_TrayWnd", null);



        IntPtr tray = _cachedTrayHwnd;



        if (tray == IntPtr.Zero) return;



        var abd = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)), hWnd = tray };



        if (((int)SHAppBarMessage(ABM_GETSTATE, ref abd) & ABS_AUTOHIDE) == 0) return;



        switch (GetAutoHideTaskbarEdge(monitor, tray))



        {



            case ABE_BOTTOM: work.bottom -= 1; break;



            case ABE_TOP:    work.top    += AUTOHIDE_GAP; break;



            case ABE_LEFT:   work.left   += AUTOHIDE_GAP; break;



            case ABE_RIGHT:  work.right  -= AUTOHIDE_GAP; break;



        }



    }



    private uint GetAutoHideTaskbarEdge(IntPtr targetMonitor, IntPtr tray)



    {



        var mi = new WMI { cbSize = Marshal.SizeOf(typeof(WMI)) };



        GetMonitorInfo(targetMonitor, ref mi);



        WRC mon = mi.rcMonitor;



        foreach (uint edge in new[] { ABE_BOTTOM, ABE_TOP, ABE_LEFT, ABE_RIGHT })



        {



            var abd = new APPBARDATA



            {



                cbSize = Marshal.SizeOf(typeof(APPBARDATA)),



                hWnd   = tray,



                uEdge  = edge



            };



            SHAppBarMessage(ABM_GETTASKBARPOS, ref abd);



            if (abd.rc.right > mon.left && abd.rc.left < mon.right &&



                abd.rc.bottom > mon.top && abd.rc.top  < mon.bottom)



                return edge;



        }



        return ABE_BOTTOM; // safe default



    }



    private static readonly string _cookiesBackupPath =



        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cookies.json");



    public async Task<int> SyncCookiesFromBrowserAsync(bool useChrome, bool useEdge, string? domainFilter)



    {



        var cookies = new List<ImportedCookie>();



        if (useChrome) cookies.AddRange(await Task.Run(() => ChromiumHarvester.HarvestCookies(BrowserType.Chrome, domainFilter)));



        if (useEdge)   cookies.AddRange(await Task.Run(() => ChromiumHarvester.HarvestCookies(BrowserType.Edge,   domainFilter)));



        if (cookies.Count == 0) return 0;



        await InjectCookiesIntoAllTabsAsync(cookies);



        await SaveCookieBackupAsync(cookies, domainFilter);



        return cookies.Count;



    }



    private async Task InjectCookiesIntoAllTabsAsync(List<ImportedCookie> cookies)



    {



        var mgr = _tabViews.Values



            .Select(bv => bv.MainWebView?.CoreWebView2?.CookieManager)



            .FirstOrDefault(m => m != null);



        if (mgr == null) return;



        await Task.Run(() =>



        {



            foreach (var c in cookies)



            {



                try



                {



                    var wv2Cookie = mgr.CreateCookie(c.Name, c.Value, c.Domain, c.Path ?? "/");



                    wv2Cookie.IsHttpOnly = c.IsHttpOnly;



                    wv2Cookie.IsSecure   = c.IsSecure;



                    if (c.ExpiresUtc.HasValue)



                        wv2Cookie.Expires = c.ExpiresUtc.Value;



                    mgr.AddOrUpdateCookie(wv2Cookie);



                }



                catch { }



            }



        });



    }



    private async Task SaveCookieBackupAsync(List<ImportedCookie> incoming, string? domainFilter)



    {



        try



        {



            List<ImportedCookie> existing = new();



            if (File.Exists(_cookiesBackupPath))



            {



                string raw = await File.ReadAllTextAsync(_cookiesBackupPath);



                existing = JsonSerializer.Deserialize<List<ImportedCookie>>(raw)



                           ?? new();



            }



            var merged = existing



                .Where(e => !incoming.Any(i => i.Name == e.Name && i.Domain == e.Domain))



                .Concat(incoming)



                .ToList();



            await File.WriteAllTextAsync(_cookiesBackupPath,



                JsonSerializer.Serialize(merged, new JsonSerializerOptions { WriteIndented = true }));



            LogService.Write("COOKIES", $"Backup saved: {merged.Count} total cookies.");



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "SaveCookieBackup");



        }



    }



    public async Task LoadPersistedCookiesAsync(CoreWebView2CookieManager mgr)



    {



        if (!File.Exists(_cookiesBackupPath)) return;



        try



        {



            string raw = await File.ReadAllTextAsync(_cookiesBackupPath);



            var cookies = JsonSerializer.Deserialize<List<ImportedCookie>>(raw);



            if (cookies == null || cookies.Count == 0) return;



            await Task.Run(() =>



            {



                foreach (var c in cookies)



                {



                    try



                    {



                        var wv2Cookie = mgr.CreateCookie(c.Name, c.Value, c.Domain, c.Path ?? "/");



                        wv2Cookie.IsHttpOnly = c.IsHttpOnly;



                        wv2Cookie.IsSecure   = c.IsSecure;



                        if (c.ExpiresUtc.HasValue)



                            wv2Cookie.Expires = c.ExpiresUtc.Value;



                        mgr.AddOrUpdateCookie(wv2Cookie);



                    }



                    catch { }



                }



            });



            LogService.Write("COOKIES", $"Loaded {cookies.Count} persisted cookies on startup.");



        }



        catch (Exception ex)



        {



            LogService.Write("COOKIES", $"WARNING: cookies.json is malformed, resetting. ({ex.Message})");



            try { File.Delete(_cookiesBackupPath); } catch { }



        }



    }



    private bool _cookiesLoadedOnce = false;



    private void SaveCurrentSession()



    {



        try



        {



            var entries = _allTabs
                .Where(t => !string.IsNullOrEmpty(t.Url))
                .Select(t => new SessionTabEntry { Url = t.Url, Title = t.Title ?? "" })
                .ToList();
            var urls = entries.Select(e => e.Url).ToList();
            SessionStoreService.SaveCurrent(entries);



            



            SettingsService.Save();



            LogService.Write("SESSION", $"Saved {urls.Count} tabs for session restore.");



        }



        catch (Exception ex)



        {



            LogService.Write("SESSION", $"Shutdown save failed: {ex.Message}");



        }



    }



    public Controls.BrowserView? CurrentBrowser



    {



        get



        {



            if (ListTabs.SelectedItem is TabViewModel pTab && _tabViews.ContainsKey(pTab))



                return _tabViews[pTab];



            if (ListOverflowTabs.SelectedItem is TabViewModel oTab && _tabViews.ContainsKey(oTab))



                return _tabViews[oTab];



            return null;



        }



    }



    private bool _sessionRestoreChecked;

    private void CheckSessionRestore()
    {
        if (_sessionRestoreChecked) return;
        _sessionRestoreChecked = true;
        try
        {
            bool ask = SettingsService.Current.ShowSessionRestore;
            bool auto = SettingsService.Current.AutoRestoreSession;
            if (!ask && !auto) return;

            var snap = SessionStoreService.LoadPrevious();
            if (snap == null) return;

            var tabs = snap.Tabs.Where(t => !string.IsNullOrWhiteSpace(t.Url)).ToList();
            bool onlyHome = tabs.All(t => string.Equals(t.Url.Trim().TrimEnd('/'), Controls.BrowserView.HomeSentinel, StringComparison.OrdinalIgnoreCase));
            if (tabs.Count == 0 || onlyHome)
            {
                SessionStoreService.ClearPrevious();
                LogService.Write("SESSION", "Skipped session restore: previous session of this installation had no real tabs.");
                return;
            }

            LogService.Write("SESSION", $"Previous session of this installation found: {tabs.Count} tabs (ask={ask}, auto={auto}).");

            if (auto)
            {
                _ = RestoreSessionTabsAsync(tabs);
                return;
            }

            RestoreBanner.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            LogService.Write("SESSION", $"Session restore check failed: {ex.Message}");
        }
    }

    private void ShowSessionRestoreWindow()
    {
        try
        {
            var snap = SessionStoreService.LoadPrevious();
            if (snap == null || snap.Tabs.Count == 0)
            {
                RestoreBanner.Visibility = Visibility.Collapsed;
                return;
            }

            var win = new SessionRestoreWindow(snap) { Owner = this };
            win.ShowDialog();

            switch (win.Choice)
            {
                case SessionRestoreChoice.Restore:
                    _ = RestoreSessionTabsAsync(win.SelectedTabs);
                    break;
                case SessionRestoreChoice.Discard:
                    SessionStoreService.ClearPrevious();
                    break;
                default:
                    RestoreBanner.Visibility = Visibility.Visible;
                    break;
            }
        }
        catch (Exception ex)
        {
            LogService.Write("SESSION", $"Session restore window failed: {ex.Message}");
        }
    }

    private async Task RestoreSessionTabsAsync(IReadOnlyList<SessionTabEntry> tabs)
    {
        SessionStoreService.ClearPrevious();
        int restored = 0;
        foreach (var tab in tabs)
        {
            try
            {
                CreateNewTab(tab.Url);
                restored++;
            }
            catch (Exception ex)
            {
                LogService.Write("SESSION", $"Could not restore tab '{tab.Url}': {ex.Message}");
            }
            await Task.Delay(120);
        }
        LogService.Write("SESSION", $"Restored {restored} of {tabs.Count} tabs from previous session.");
    }

    private void CheckSessionRestoreLegacy()



    {



        if (!SettingsService.Current.ShowSessionRestore) return;



        var savedUrls = SettingsService.Current.LastSessionUrls;



        if (savedUrls == null || savedUrls.Count == 0) return;



        bool onlyHome = savedUrls



            .Where(u => !string.IsNullOrWhiteSpace(u))



            .All(u => string.Equals(u.Trim().TrimEnd('/'), Controls.BrowserView.HomeSentinel, StringComparison.OrdinalIgnoreCase));



        if (onlyHome)



        {



            try



            {



                SettingsService.Current.LastSessionUrls = new List<string>();



                SettingsService.Save();



                LogService.Write("SESSION", "Skipped session restore: previous session was only the homepage.");



            }



            catch (Exception ex)



            {



                LogService.Write("SESSION", $"Failed to clear homepage-only session: {ex.Message}");



            }



            return;



        }



        if (SettingsService.Current.AutoRestoreSession)



        {



            OpenSessionRestorePicker();



            return;



        }



        RestoreBanner.Visibility = Visibility.Visible;



    }



    private void BtnRestoreSession_Click(object sender, RoutedEventArgs e)



    {



        RestoreBanner.Visibility = Visibility.Collapsed;



        OpenSessionRestorePicker();



    }



    private void BtnDismissRestore_Click(object sender, RoutedEventArgs e)



    {



        RestoreBanner.Visibility = Visibility.Collapsed;



        try



        {



            SettingsService.Current.LastSessionUrls = new List<string>();



            SettingsService.Save();



            LogService.Write("SESSION", "User dismissed session restore.");
            SessionStoreService.ClearPrevious();



        }



        catch (Exception ex)



        {



            LogService.Write("SESSION", $"Failed to clear session: {ex.Message}");



        }



    }



    private void OpenSessionRestorePicker()
    {
        ShowSessionRestoreWindow();
    }

    private void OpenSessionRestorePickerLegacy()



    {



        var savedUrls = SettingsService.Current.LastSessionUrls



            ?.Where(u => !string.IsNullOrEmpty(u)).ToList();



        if (savedUrls == null || savedUrls.Count == 0) return;



        var win = new Window



        {



            Title = "Restore Previous Session", Width = Math.Min(savedUrls.Count * 160 + 40, 900),



            Height = 240, MinWidth = 360,



            Background  = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x13,0x13,0x13)),



            WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.CanResizeWithGrip,



            Owner = this, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner



        };



        var outer = new DockPanel();



        // ── Top label ─────────────────────────────────────────────────────────



        var hdr = new TextBlock



        {



            Text = "Choose tabs to reopen from your last session:",



            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x88,0x88,0x88)),



            FontSize = 11, Margin = new Thickness(12, 10, 12, 6)



        };



        DockPanel.SetDock(hdr, Dock.Top);



        outer.Children.Add(hdr);



        // ── Bottom button row ─────────────────────────────────────────────────



        var btnRow = new System.Windows.Controls.StackPanel



        {



            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,



            Margin = new Thickness(10, 6, 10, 10)



        };



        DockPanel.SetDock(btnRow, Dock.Bottom);



        Button MkBtn(string label, System.Windows.Media.Color bg, System.Windows.Media.Color border) => new Button



        {



            Content = label, Height = 30, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(6, 0, 0, 0),



            Background  = new System.Windows.Media.SolidColorBrush(bg),



            Foreground  = System.Windows.Media.Brushes.White,



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            BorderThickness = new Thickness(1), Cursor = Cursors.Hand, FontSize = 11



        };



        var btnRestoreAll = MkBtn("↺  Restore All",



            System.Windows.Media.Color.FromRgb(0x1a,0x3a,0x1a),



            System.Windows.Media.Color.FromRgb(0x2a,0x6a,0x2a));



        var btnRestoreSel = MkBtn("✔  Restore Selected",



            System.Windows.Media.Color.FromRgb(0x1a,0x34,0x54),



            System.Windows.Media.Color.FromRgb(0x2e,0x6a,0xa0));



        var btnCancel = MkBtn("✕  Cancel",



            System.Windows.Media.Color.FromRgb(0x22,0x22,0x22),



            System.Windows.Media.Color.FromRgb(0x44,0x44,0x44));



        btnRow.Children.Add(btnRestoreAll);



        btnRow.Children.Add(btnRestoreSel);



        btnRow.Children.Add(btnCancel);



        outer.Children.Add(btnRow);



        // ── Horizontal tab cards ──────────────────────────────────────────────



        var scroll = new ScrollViewer



        {



            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,



            VerticalScrollBarVisibility   = ScrollBarVisibility.Disabled,



            Margin = new Thickness(10, 0, 10, 4)



        };



        var cardRow = new System.Windows.Controls.StackPanel { Orientation = Orientation.Horizontal };



        scroll.Content = cardRow;



        outer.Children.Add(scroll);



        var checkboxes = new List<(CheckBox chk, string url)>();



        foreach (var url in savedUrls)



        {



            string display = url;



            try



            {



                var uri = new Uri(url);



                display = uri.Host.TrimStart('w', '.');



                if (display.Length > 22) display = display[..22] + "…";



            }



            catch { if (display.Length > 25) display = display[..25] + "…"; }



            var card = new Border



            {



                Width = 150, Margin = new Thickness(4),



                Background      = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1a,0x1a,0x1a)),



                BorderBrush     = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),



                Padding = new Thickness(8, 6, 8, 6), Cursor = Cursors.Hand



            };



            var chk = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 6, 0) };



            var lbl = new TextBlock



            {



                Text = display, FontSize = 11, Foreground = System.Windows.Media.Brushes.White,



                TextWrapping = TextWrapping.Wrap,



                ToolTip = url



            };



            var inner = new System.Windows.Controls.StackPanel { Orientation = Orientation.Horizontal };



            inner.Children.Add(chk); inner.Children.Add(lbl);



            card.Child = inner;



            card.MouseLeftButtonUp += (s, e) => { chk.IsChecked = !(chk.IsChecked == true); };



            checkboxes.Add((chk, url));



            cardRow.Children.Add(card);



        }



        async Task DoRestore(IEnumerable<string> urls)



        {



            win.Close();



            SettingsService.Current.LastSessionUrls = new List<string>();



            SettingsService.Save();



            try



            {



                foreach (var url in urls)



                {



                    CreateNewTab(url);



                    await Task.Delay(120);



                }



                LogService.Write("SESSION", $"Restored tabs from previous session.");



            }



            catch (Exception ex)



            {



                LogService.Write("SESSION", $"Session restore failed: {ex.Message}");



            }



        }



        btnRestoreAll.Click += async (s, e) => await DoRestore(savedUrls);



        btnRestoreSel.Click += async (s, e) =>



            await DoRestore(checkboxes.Where(x => x.chk.IsChecked == true).Select(x => x.url));



        btnCancel.Click += (s, e) =>



        {



            win.Close();



            SettingsService.Current.LastSessionUrls = new List<string>();



            SettingsService.Save();



        };



        win.Content = outer;



        win.Show();



    }



    // startUrl: optional file path or URL passed as a command-line argument



    private DispatcherTimer? _periodicUpdateTimer;
    private bool _silentUpdateCheckRunning;

    private async Task RunSilentUpdateCheckAsync(bool isStartup = true)
    {
        if (_silentUpdateCheckRunning) return;
        _silentUpdateCheckRunning = true;
        try
        {
            // Ensure a periodic 4-hour background re-check runs during long sessions
            if (_periodicUpdateTimer == null)
            {
                Dispatcher.Invoke(() =>
                {
                    if (_periodicUpdateTimer == null)
                    {
                        _periodicUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(4) };
                        _periodicUpdateTimer.Tick += (_, _) => _ = RunSilentUpdateCheckAsync(isStartup: false);
                        _periodicUpdateTimer.Start();
                    }
                });
            }

            if (!Services.GithubUpdateService.ShouldCheckForUpdatesNow())
            {
                return;
            }

            // Brief delay on cold startup so network interfaces and DNS are ready
            if (isStartup)
                await Task.Delay(6000);

            string? updateTxtPath = ResolveStartupFilePath("update.txt");
            string? versionTxtPath = ResolveStartupFilePath("version.txt");


            var result = await Services.GithubUpdateService.CheckForUpdateAsync(updateTxtPath, versionTxtPath);

            // Only advance the check schedule when the check actually succeeded!
            // Never lock out auto-checks for a week after a transient boot-time network blip.
            if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                LogService.Write("UPDATE", $"Silent check failed (will retry next cycle): {result.ErrorMessage}");
                return;
            }

            Services.GithubUpdateService.RecordUpdateCheckCompleted();

            if (!result.UpdateAvailable) return;

            // Check if user skipped this specific version or release signature
            string skipped = SettingsService.Current.SkippedUpdateVersion ?? "";
            if (!string.IsNullOrEmpty(skipped) &&
                (string.Equals(skipped, result.LatestVersion, StringComparison.OrdinalIgnoreCase) ||
                 (!string.IsNullOrEmpty(result.ReleaseSignature) && string.Equals(skipped, result.ReleaseSignature, StringComparison.OrdinalIgnoreCase))))
            {
                LogService.Write("UPDATE", $"Update {result.LatestVersion} was skipped by user preference.");
                return;
            }

            await Dispatcher.InvokeAsync(async () =>
            {
                if (_closedForReal) return;

                string appropriateTarget = Services.GithubUpdateService.ResolveAppropriateInstallLocation(result.CurrentChannel);
                var promptDlg = new Views.UpdatePromptDialog(result, appropriateTarget)
                {
                    Owner = this
                };
                promptDlg.ShowDialog();

                switch (promptDlg.Decision)
                {
                    case Views.UpdateUserDecision.UpdateNow:
                    {
                        if (string.IsNullOrEmpty(result.AssetUrl) || string.IsNullOrEmpty(result.AssetName)) return;
                        ShowUpdateNotification($"Downloading update {result.LatestVersion}...");
                        string path = await Services.GithubUpdateService.DownloadAssetAsync(result.AssetUrl, result.AssetName);
                        if (Services.GithubUpdateService.VerifyInstallerIntegrity(path))
                        {
                            Services.GithubUpdateService.RecordInstalledSignature(result.ReleaseSignature);
                            LaunchUpdateProcess(path, appropriateTarget);
                        }
                        else
                        {
                            MessageBox.Show("The downloaded update package failed integrity verification.",
                                "Update Verification Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                        break;
                    }

                    case Views.UpdateUserDecision.UpdateLaterDownloadNow:
                    {
                        if (string.IsNullOrEmpty(result.AssetUrl) || string.IsNullOrEmpty(result.AssetName)) return;
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                string path = await Services.GithubUpdateService.DownloadAssetAsync(result.AssetUrl, result.AssetName);
                                if (Services.GithubUpdateService.VerifyInstallerIntegrity(path))
                                {
                                    SettingsService.Current.PendingUpdateInstallerPath = path;
                                    SettingsService.Current.PendingUpdateReleaseSignature = result.ReleaseSignature ?? "";
                                    SettingsService.Save();
                                    LogService.Write("UPDATE", $"Auto-downloaded update {result.LatestVersion} to {path}");
                                    Dispatcher.Invoke(() => ShowUpdateInstallBanner(path));
                                }
                                else
                                {
                                    LogService.Write("UPDATE", $"Auto-downloaded update {result.LatestVersion} failed integrity check.");
                                    try { if (File.Exists(path)) File.Delete(path); } catch { }
                                }
                            }
                            catch (Exception ex)
                            {
                                LogService.RecordCrash(ex, "Background download for update later");
                            }
                        });
                        break;
                    }

                    case Views.UpdateUserDecision.UpdateLaterDownloadLater:
                    {
                        ShowUpdateNotification($"Update {result.LatestVersion} is available. Click to download and install whenever you're ready.");
                        break;
                    }

                    case Views.UpdateUserDecision.SnoozeWeek:
                    case Views.UpdateUserDecision.SnoozeMonth:
                    case Views.UpdateUserDecision.SnoozeYear:
                    case Views.UpdateUserDecision.SkipVersion:
                    case Views.UpdateUserDecision.Dismiss:
                    default:
                        break;
                }
            });
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "Silent Update Check");
        }
        finally
        {
            _silentUpdateCheckRunning = false;
        }
    }

    private void ShowUpdateNotification(string message)



    {



        MessageBox.Show(message, "Horizon Update", MessageBoxButton.OK, MessageBoxImage.Information);



    }



    private string? _pendingUpdateInstallerPath;



    private void ShowUpdateInstallBanner(string installerPath)



    {



        _pendingUpdateInstallerPath = installerPath;



        if (PanelUpdateBanner != null) PanelUpdateBanner.Visibility = Visibility.Visible;



    }



    private void BtnDismissUpdateBanner_Click(object sender, RoutedEventArgs e)



    {



        PanelUpdateBanner.Visibility = Visibility.Collapsed;



        SettingsService.Current.PendingUpdateInstallerPath = "";



        SettingsService.Save();



    }



    private void BtnInstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_pendingUpdateInstallerPath) || !File.Exists(_pendingUpdateInstallerPath))
        {
            MessageBox.Show("The downloaded update file is missing. Please check for updates again.",
                "Update", MessageBoxButton.OK, MessageBoxImage.Warning);
            PanelUpdateBanner.Visibility = Visibility.Collapsed;
            return;
        }

        if (!Services.GithubUpdateService.VerifyInstallerIntegrity(_pendingUpdateInstallerPath))
        {
            MessageBox.Show("The downloaded update file is incomplete or corrupted. It will be removed. Please check for updates to download a fresh copy.",
                "Corrupted Update File", MessageBoxButton.OK, MessageBoxImage.Warning);
            try { File.Delete(_pendingUpdateInstallerPath); } catch { }
            _pendingUpdateInstallerPath = null;
            SettingsService.Current.PendingUpdateInstallerPath = "";
            SettingsService.Save();
            PanelUpdateBanner.Visibility = Visibility.Collapsed;
            return;
        }

        var confirm = MessageBox.Show(
            "Horizon will close, install the update package, protect your settings, and relaunch automatically.\n\nContinue?",
            "Install Update", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        string targetDir = Services.GithubUpdateService.ResolveAppropriateInstallLocation("release", baseDir);
        LaunchUpdateProcess(_pendingUpdateInstallerPath, targetDir);
    }

    private void LaunchUpdateProcess(string installerPath, string targetDir)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        int currentPid = Environment.ProcessId;

        // 1. Prefer professional native Horizon.Updater.exe
        string[] updaterCandidates = new[]
        {
            Path.Combine(baseDir, "Horizon.Updater.exe"),
            Path.Combine(baseDir, "Tools", "Horizon.Updater.exe"),
            Path.Combine(baseDir, "Tools", "Horizon.Updater", "Horizon.Updater.exe"),
            Path.Combine(baseDir, "..", "..", "..", "Tools", "Horizon.Updater", "bin", "Release", "net8.0-windows10.0.19041.0", "Horizon.Updater.exe"),
            Path.Combine(baseDir, "..", "..", "..", "Tools", "Horizon.Updater", "bin", "Release", "net8.0-windows10.0.19041.0", "win-x64", "Horizon.Updater.exe")
        };

        string? updaterExe = updaterCandidates.FirstOrDefault(File.Exists);
        if (updaterExe != null)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = updaterExe,
                    Arguments = $"--installer \"{installerPath}\" --target \"{targetDir}\" --pid {currentPid}",
                    WorkingDirectory = Path.GetDirectoryName(updaterExe),
                    UseShellExecute = true
                };
                Process.Start(psi);
                SettingsService.Current.PendingUpdateInstallerPath = "";
                SettingsService.Save();
                Application.Current.Shutdown();
                return;
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "Launching Horizon.Updater.exe");
            }
        }

        // 2. Fallback to orchestrator if updater exe not available
        string? orchestratorPath = ResolveStartupFilePath("update_orchestrator.bat");
        if (orchestratorPath != null)
        {
            WriteCurrentPathFile(targetDir);
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = orchestratorPath,
                    Arguments = $"\"{installerPath}\"",
                    WorkingDirectory = Path.GetDirectoryName(orchestratorPath),
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
                SettingsService.Current.PendingUpdateInstallerPath = "";
                SettingsService.Save();
                Application.Current.Shutdown();
                return;
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "Launching update_orchestrator.bat");
            }
        }

        MessageBox.Show("Could not find updater utility to launch the installation.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static void WriteCurrentPathFile(string? customTarget = null)
    {
        try
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            string resolvedTarget = !string.IsNullOrWhiteSpace(customTarget)
                ? customTarget
                : Services.GithubUpdateService.ResolveAppropriateInstallLocation("release", baseDir);

            string? pathTxt = ResolveStartupFilePath("path.txt");
            string targetFile = pathTxt ?? Path.Combine(baseDir, "path.txt");
            File.WriteAllText(targetFile, resolvedTarget);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WriteCurrentPathFile");
        }
    }

    private static string? ResolveStartupFilePath(string filename)



    {



        string baseDir = AppDomain.CurrentDomain.BaseDirectory;



        string candidate = Path.Combine(baseDir, filename);



        if (File.Exists(candidate)) return candidate;



        string? dir = baseDir;



        while (dir != null)



        {



            if (File.Exists(Path.Combine(dir, "start_mapper.bat")))



            {



                string nested = Path.Combine(dir, filename);



                if (File.Exists(nested)) return nested;



                break;



            }



            dir = Directory.GetParent(dir)?.FullName;



        }



        return null;



    }



    public MainWindow(string? startUrl = null, bool isWebApp = false)



    {



        try { SettingsService.Load(); }



        catch (Exception ex) { LogService.RecordCrash(ex, "Startup"); }



        try { SiteNotificationPermissionService.Load(); }



        catch (Exception ex) { LogService.RecordCrash(ex, "Startup"); }



        



        _ = Task.Run(() =>



        {



            try



            {



                VaultService.Initialize();



                HistoryService.Load();



                if (!string.IsNullOrEmpty(SettingsService.Current.DownloadsPath))



                    FluxJanitorService.Initialize();



            }



            catch (Exception ex) { LogService.RecordCrash(ex, "Background Startup"); }



        });



        if (SettingsService.Current.SilentUpdateCheckEnabled)



            _ = RunSilentUpdateCheckAsync();



        WriteCurrentPathFile();



        GithubUpdateService.UpdateReadyToInstall += (path) =>



        {



            if (_closedForReal) return;



            Dispatcher.Invoke(() => ShowUpdateInstallBanner(path));



        };



        if (!string.IsNullOrEmpty(SettingsService.Current.PendingUpdateInstallerPath))
        {
            if (File.Exists(SettingsService.Current.PendingUpdateInstallerPath) &&
                GithubUpdateService.VerifyInstallerIntegrity(SettingsService.Current.PendingUpdateInstallerPath))
            {
                ShowUpdateInstallBanner(SettingsService.Current.PendingUpdateInstallerPath);
            }
            else
            {
                if (File.Exists(SettingsService.Current.PendingUpdateInstallerPath))
                {
                    try { File.Delete(SettingsService.Current.PendingUpdateInstallerPath); } catch { }
                }
                SettingsService.Current.PendingUpdateInstallerPath = "";
                SettingsService.Save();
            }
        }



        _isWebAppMode = isWebApp;



        // FIX: When launched via the default-browser protocol (e.g. opening an HTML file



        // or a URL handler), startUrl is a one-time launch target — NOT the new homepage.



        // Previously this line permanently overwrote SettingsService.Current.HomePage,



        // so every protocol-open would silently change the user's home page.



        // Now we keep HomePage untouched and route the launch URL directly to CreateNewTab.



        string _initialTabUrl = !string.IsNullOrEmpty(startUrl)



            ? startUrl



            : SettingsService.Current.HomePage;



        InitializeComponent();
        RegisterPillCrxHandlers();
        Services.BottomEdgeGuard.Attach(this);



        if (!string.IsNullOrEmpty(_pendingUpdateInstallerPath))



            if (PanelUpdateBanner != null) PanelUpdateBanner.Visibility = Visibility.Visible;



        InitHeaderAmbientGlow();



        InitSidebarAmbientGlow();
        HomeGlassService.BannerGlowBrush = _sidebarGlowBrush;
        BannerStrip.Background = HomeGlassService.BuildBannerStripBrush(TryFindResource("Brush_DeepBackground") as Brush ?? Brushes.Black, _headerGlowBrush);
        InitBannerOverlay();
        



        InitHeaderWallpaperGlass();



        InitSidebarWallpaperGlass();
        InitCompactTabHover();
        InitOverflowWallpaperGlass();
        SettleChromeEffects();



        Horizon.Stealth.Controls.HomeGlassMotion.BlurSettingChanged += () => Dispatcher.BeginInvoke(new Action(() =>



        {



            if (!_closedForReal) ApplyNoBlurChrome();



        }));



        ApplyNoBlurChrome();



        ApplyLocalization();



        Services.LocalizationService.Instance.LanguageChanged += () => Dispatcher.BeginInvoke(new Action(() =>



        {



            if (!_closedForReal) ApplyLocalization();



        }));



        this.Closing += MainWindow_Closing;



        BackgroundKeepAliveService.Initialize(this);



        BackgroundKeepAliveService.OnMediaCommandReceived = ExecuteMediaWidgetCommand;



        BackgroundKeepAliveService.OnOpenUrlReceived = url => CreateNewTab(url);



        BackgroundKeepAliveService.OnOpenWebAppReceived = id =>



        {



            var m = WebAppService.Load(id);



            if (m != null) WebAppHostService.OpenOrActivate(m);



        };



        this.StateChanged += MainWindow_StateChanged;



        Application.Current.SessionEnding += (s, e) =>
        {
            LogService.Write("SYSTEM", $"SessionEnding fired: Reason={e.ReasonSessionEnding}");
            SaveCurrentSession();
        };



        Application.Current.Exit += (s, e) => { if (!Controls.BrowserView.IsRestartPending) SaveCurrentSession(); };



        Controls.BrowserView.SaveSessionBeforeRestart = SaveCurrentSession;



        _sessionAutoSaveTimer.Tick += (s, e) => SaveCurrentSession();



        _sessionAutoSaveTimer.Start();



        DataContext = this;



        OmniboxControl.NavigateRequested += (s, url) =>



        {



            if (GetCurrentTabViewModel() is TabViewModel tab && !tab.IsLoading)



            {



                tab.IsLoading = true;



                StartLoadingAnimation(tab);



            }



            CurrentBrowser?.Navigate(url);



        };



        MobileOmniboxControl.NavigateRequested += (s, url) =>



        {



            if (GetCurrentTabViewModel() is TabViewModel tab && !tab.IsLoading)



            {



                tab.IsLoading = true;



                StartLoadingAnimation(tab);



            }



            CurrentBrowser?.Navigate(url);



        };



        RightSidebar.RequestAddPin += (s, e) =>



        {



            if (CurrentBrowser?.MainWebView != null && !CurrentBrowser.IsProcessCrashed && CurrentBrowser.MainWebView.Source != null)



            {



                string title;



                try { title = CurrentBrowser.MainWebView.CoreWebView2?.DocumentTitle ?? ""; }



                catch (InvalidOperationException) { title = ""; }



                RightSidebar.AddPin(CurrentBrowser.MainWebView.Source.ToString(), title);



            }



        };



        RightSidebar.RequestNavigate += (s, url) => CurrentBrowser?.Navigate(url);



        RightSidebar.RequestExtensionPopup += RightSidebar_RequestExtensionPopup;
        RequestExtensionPopupGlobal = (ext) => RightSidebar_RequestExtensionPopup(this, ext);
        Controls.FluxSidebar.PinnedExtensionsChanged += () => Dispatcher.Invoke(RefreshPinnedHeaderExtensions);
        Controls.FluxSidebar.HeaderWidgetExtensionChanged += (addedKey) => Dispatcher.Invoke(() => OnHeaderWidgetExtensionChanged(addedKey));
        MigrateLegacyPinnedHeaderStackExtensions();
        RefreshPinnedHeaderExtensions();



        RightSidebar.PauseDownloadRequested  += () => _activeDownloadBrowser?.ToggleDownloadPause();



        RightSidebar.CancelDownloadRequested += () => _activeDownloadBrowser?.CancelCurrentDownload();

        RightSidebar.MiniModeToggled += (mini) =>
        {
            SettingsService.Current.SidebarMiniMode = mini;
            SettingsService.Save();
            ApplySidebarMode();
        };



        SetupGhostTrigger();



        SetupDynamicIsland();



        HeaderContainer.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };



        MobileHeaderContainer.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };



        this.ContentRendered += (s, e) => ApplyNarrowWindowMode();



        HeaderContainer.MouseRightButtonUp  += HeaderContainer_RightClick;



        this.SizeChanged += (s, e) =>



        {



            if (ActualWidth < 100) return;



            ScheduleReflow();



            ApplyNarrowWindowMode();



            if (SidebarContainer.Width > 10)
            {
                bool isMini = SettingsService.Current.SidebarMiniMode;
                double target = isMini ? SidebarMiniWidth : GetTargetSidebarWidth();
                LogService.Debug("sidebar", () => $"SizeChanged actualW={ActualWidth:F0} state={WindowState} target={target:F0} containerW={SidebarContainer.Width:F0} rightW={RightSidebar?.Width:F0} hostW={SidebarSlideHost?.Width:F0}");
                SyncOpenSidebarWidth(target, isMini);
            }



        };



        ListTabs.SizeChanged += (s, e) =>



        {



            if (e.WidthChanged && ListTabs.ActualWidth >= 50)



            {



                _lastGoodTabBarWidth = ListTabs.ActualWidth;



                ScheduleReflow();



            }



        };



        this.ContentRendered += (s, e) => ScheduleReflow();



        this.ContentRendered += (s, e) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(ScheduleReflow));

        this.ContentRendered += (s, e) =>
        {
            UpdateHeaderAmbientGlow(GetCurrentTabViewModel());
            RefreshHeaderWallpaperCrop();
            _sidebarWallpaperGlassRefresh?.Invoke();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (_closedForReal) return;
                UpdateHeaderAmbientGlow(GetCurrentTabViewModel());
                RefreshHeaderWallpaperCrop();
                _sidebarWallpaperGlassRefresh?.Invoke();
            }));
        };



        this.PreviewKeyDown  += Window_PreviewKeyDown;

        this.PreviewKeyUp    += Window_PreviewKeyUp;

        System.Windows.Interop.ComponentDispatcher.ThreadPreprocessMessage += OnComponentDispatcherPreprocessMessage;
        this.Closed += (_, _) => System.Windows.Interop.ComponentDispatcher.ThreadPreprocessMessage -= OnComponentDispatcherPreprocessMessage;



        ApplyLayoutState();



        CreateNewTab(_initialTabUrl);



        LogService.Write("UI", "MainWindow Ready (Multi-Instance + Shortcuts).");



        this.Loaded += (s, e) => CheckSessionRestore();
        this.Loaded += (s, e) => RestorePinnedTabs();



        this.Loaded += (s, e) => InitWidget();



        this.Loaded += (s, e) => InitNotificationsWidget();



        this.Loaded += (s, e) => InitSleepingTabs();



        this.Loaded += (s, e) => CheckExistingInstallationsWarning();
        this.Loaded += (s, e) => UpdateSidebarDockMode();



        



    }



    private async void CheckExistingInstallationsWarning()
    {
        try
        {
            await Task.Delay(2000);

            var detected = ConfigService.IsDevMode
                ? new System.Collections.Generic.List<HorizonInstallationInfo>()
                : await Task.Run(() => InstallationDiscoveryService.DiscoverInstallations());

            var backups = await Task.Run(() => BackupService.GetAvailableBackups()
                .Where(b => b.Name != "pre_restore_snapshot")
                .ToList());

            bool recovery = BackupService.RecoveryNeeded;
            if (!recovery && SettingsService.Current.DismissedAllInstallationPrompts) return;

            var shown = recovery
                ? detected
                : detected.Where(d => !SettingsService.Current.DismissedInstallationPaths.Any(p =>
                    string.Equals(
                        InstallationDiscoveryService.NormalizePath(p),
                        InstallationDiscoveryService.NormalizePath(d.Path),
                        StringComparison.OrdinalIgnoreCase))).ToList();

            if (shown.Count == 0 && backups.Count == 0) return;

            new ExistingInstallationDialog(shown, backups) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "MainWindow.CheckExistingInstallationsWarning");
        }
    }

    private void UpdateCurrentTabInfo(string title, string url)



    {



        if (ListTabs.SelectedItem is TabViewModel pTab) { pTab.Title = title; pTab.Url = url; }



        else if (ListOverflowTabs.SelectedItem is TabViewModel oTab) { oTab.Title = title; oTab.Url = url; }



    }



    private void SetupGhostTrigger()



    {



        _sidebarDwellTimer.Interval = TimeSpan.FromMilliseconds(100);



        _sidebarDwellTimer.Tick += GhostTrigger_Tick;



        // ── Sensor poll: bypasses WebView2 HWND airspace by polling cursor position ──



        // Fires every 100ms. When mouse is in the rightmost 20px and sidebar is hidden,



        // starts the dwell timer (same as the old SensorRight.MouseEnter did).



        bool _sensorWasHot = false;



        bool _headerPollWasHot = false;



        _sensorPollTimer.Interval = TimeSpan.FromMilliseconds(16);



        _sensorPollTimer.Tick += (s, e) =>
        {
            if (!this.IsVisible || PresentationSource.FromVisual(this) == null) return;
            GetCursorPos(out var screenPt);
            var clientPt = this.PointFromScreen(new Point(screenPt.X, screenPt.Y));

            short lButton = GetAsyncKeyState(0x01);
            bool isMouseDown = (lButton & 0x8000) != 0;
            bool mouseClickStarted = isMouseDown && !_lastHeaderWasMouseDown;
            _lastHeaderWasMouseDown = isMouseDown;

            // ── Dynamic Island Pill Auto-Collapse on Outside Click ──────────
            if (mouseClickStarted && _isDynamicIslandExpanded && DynamicIslandPill != null && DynamicIslandPill.IsVisible)
            {
                try
                {
                    var pillScreenPt = DynamicIslandPill.PointToScreen(new Point(0, 0));
                    var pillRect = new Rect(pillScreenPt.X, pillScreenPt.Y, DynamicIslandPill.ActualWidth, DynamicIslandPill.ActualHeight);
                    if (!pillRect.Contains(screenPt.X, screenPt.Y))
                    {
                        ExpandDynamicIsland(false);
                    }
                }
                catch { }
            }

            // ── Header top-edge poll ───────────────────────────────────────
            bool headerAutoHide = SettingsService.Current.AutoHideHeader && !_isFullscreen;
            bool headerHidden   = !_isHeaderOpen || (HeaderContainer != null && (HeaderContainer.ActualHeight <= 4 || HeaderContainer.Height == 0));

            // Reliable Dynamic Island pill header sync on every sensor tick
            UpdateDynamicIslandVisibility();

            // ── Proximity Glow: Header (Microsoft Store soft blur reveal) ──
            double maxHeaderTriggerX = this.ActualWidth * (2.0 / 3.0);
            if (headerAutoHide && headerHidden && !_isWebAppMode && HeaderProximityGlow != null)
            {
                // Only show in the zone where moving cursor to top edge actually reveals the header!
                if (clientPt.Y >= 0 && clientPt.Y <= 80 && clientPt.X >= 0 && clientPt.X < maxHeaderTriggerX)
                {
                    double factor = (80.0 - clientPt.Y) / 80.0;
                    double taper = Math.Clamp((maxHeaderTriggerX - clientPt.X) / 60.0, 0.0, 1.0);
                    HeaderProximityGlow.Opacity = Math.Clamp(Math.Pow(factor, 1.3) * 0.95 * taper, 0.0, 1.0);
                    double glowW = HeaderProximityGlow.ActualWidth > 0 ? HeaderProximityGlow.ActualWidth : 1105.0;
                    double targetX = clientPt.X - glowW / 2.0;

                    if (HeaderProximityGlowTransform != null)
                    {
                        HeaderProximityGlowTransform.X = targetX;
                    }
                    else
                    {
                        HeaderProximityGlow.Margin = new Thickness(targetX, 0, 0, 0);
                    }
                }
                else
                {
                    HeaderProximityGlow.Opacity = 0;
                }
            }
            else if (HeaderProximityGlow != null && HeaderProximityGlow.Opacity > 0)
            {
                HeaderProximityGlow.Opacity = 0;
            }

            if (headerAutoHide && !_isWebAppMode)
            {
                if (headerHidden)
                {
                    bool headerHot = clientPt.Y <= 2
                                  && clientPt.X >= 0
                                  && clientPt.X < this.ActualWidth * (2.0 / 3.0);
                    if (headerHot  && !_headerPollWasHot) { _headerPollWasHot = true;  _headerTimer.Start(); }
                    if (!headerHot && _headerPollWasHot)  { _headerPollWasHot = false; _headerTimer.Stop();  }
                    _lastHeaderActivityTick = Environment.TickCount64;
                    _lastCursorOutsideHeaderTick = 0;
                }
                else
                {
                    if (_headerPollWasHot)
                    {
                        _headerPollWasHot = false;
                        _headerTimer.Stop();
                    }

                    double headerH = (HeaderContainer != null && HeaderContainer.ActualHeight > 0) ? HeaderContainer.ActualHeight : 60.0;
                    bool cursorInHeader = clientPt.X >= 0 
                                       && clientPt.X <= this.ActualWidth 
                                       && clientPt.Y >= 0 
                                       && clientPt.Y <= headerH;

                    bool isMouseMoving = Math.Abs(screenPt.X - _lastHeaderScreenPt.X) > 1 || Math.Abs(screenPt.Y - _lastHeaderScreenPt.Y) > 1;
                    if (isMouseMoving || isMouseDown)
                    {
                        _lastHeaderActivityTick = Environment.TickCount64;
                    }

                    if (mouseClickStarted && !cursorInHeader)
                    {
                        _isHeaderLockedOpen = false;
                    }

                    bool isInteracting = _isDragging
                                      || isMouseDown
                                      || Mouse.Captured != null
                                      || (HeaderContainer != null && HeaderContainer.IsKeyboardFocusWithin);

                    if (isInteracting)
                    {
                        _lastHeaderActivityTick = Environment.TickCount64;
                        _lastCursorOutsideHeaderTick = 0;
                    }
                    else
                    {
                        long now = Environment.TickCount64;
                        if (!cursorInHeader)
                        {
                            if (_lastCursorOutsideHeaderTick == 0)
                            {
                                _lastCursorOutsideHeaderTick = now;
                            }
                            if (now - _lastCursorOutsideHeaderTick > 350)
                            {
                                _isHeaderLockedOpen = false;
                                ToggleHeader(false);
                                _lastCursorOutsideHeaderTick = 0;
                            }
                        }
                        else
                        {
                            _lastCursorOutsideHeaderTick = 0;
                            if (now - _lastHeaderActivityTick > 3000)
                            {
                                _isHeaderLockedOpen = false;
                                ToggleHeader(false);
                            }
                        }
                    }
                }
            }
            else if (_headerPollWasHot)
            {
                _headerPollWasHot = false;
                _headerTimer.Stop();
            }
            _lastHeaderScreenPt = new Point(screenPt.X, screenPt.Y);

            // ── Sidebar right-edge poll & Proximity Glow ───────────────────
            bool autoHide = SettingsService.Current.AutoHideSidebar && !_isFullscreen;
            bool sidebarHidden = SidebarContainer.Width < 10;

            if (autoHide && sidebarHidden && SidebarProximityArc != null)
            {
                double distFromRight = this.ActualWidth - clientPt.X;
                if (distFromRight >= 0 && distFromRight <= 100 && clientPt.Y >= 0 && clientPt.Y <= this.ActualHeight)
                {
                    double sFactor = (100.0 - distFromRight) / 100.0;
                    double sOpacity = Math.Clamp(Math.Pow(sFactor, 1.3) * 0.95, 0.0, 1.0);
                    var arcHost = (FrameworkElement)SidebarProximityArc.Parent;
                    double arcStrength = Math.Pow(sFactor, 1.15);
                    double arcApexY = this.TranslatePoint(new Point(clientPt.X, clientPt.Y), arcHost).Y;
                    SidebarProximityArcShift.Y = arcApexY - SidebarProximityArc.Height / 2.0;
                    SidebarProximityArcScale.ScaleX = 0.3 + 0.7 * arcStrength;
                    SidebarProximityArc.Opacity = Math.Clamp(arcStrength, 0.0, 1.0);
                    if (SidebarProximityGlowTop != null) SidebarProximityGlowTop.Opacity = 0;
                }
                else
                {
                    if (SidebarProximityGlowTop != null) SidebarProximityGlowTop.Opacity = 0;
                    SidebarProximityArc.Opacity = 0;
                }
            }
            else
            {
                if (SidebarProximityArc != null && SidebarProximityArc.Opacity > 0) SidebarProximityArc.Opacity = 0;
                if (SidebarProximityGlowBottom != null && SidebarProximityGlowBottom.Opacity > 0) SidebarProximityGlowBottom.Opacity = 0;
            }

            if (_sidebarEdgeHold && !IsInWindowRightEdge(clientPt))
            {
                _sidebarEdgeHold = false;
                if (!SidebarContainer.IsMouseOver && !RightSidebar.IsAnyPopupOpen && !ShouldKeepSidebarForManager())
                {
                    bool holdHide = (SettingsService.Current.AutoHideSidebar && !_isSidebarLocked) || _isFullscreen;
                    if (holdHide) ToggleSidebar(false);
                }
            }

            if (!autoHide || !sidebarHidden)
            {
                if (_sensorWasHot) { _sensorWasHot = false; _sidebarDwellTimer.Stop(); }
                return;
            }

            double sensorBottom = Math.Max(HeaderContainer?.ActualHeight ?? 0, 60);
            bool hot = clientPt.X >= this.ActualWidth - 20
                    && clientPt.X <= this.ActualWidth
                    && clientPt.Y >= 0
                    && clientPt.Y <= sensorBottom;
            if (hot && !_sensorWasHot)  { _sensorWasHot = true;  _sidebarDwellTimer.Start(); }
            if (!hot && _sensorWasHot)  { _sensorWasHot = false; _sidebarDwellTimer.Stop();  }
        };



        _sensorPollTimer.Start();



        // ── Context-menu guard: ContextMenu popup fires spurious MouseLeave ──



        bool _ctxOpen = false;



        SidebarContainer.ContextMenuOpening += (s, e) => _ctxOpen = true;



        SidebarContainer.ContextMenuClosing += (s, e) =>



        {



            _ctxOpen = false;



            if (!SidebarContainer.IsMouseOver && !RightSidebar.IsAnyPopupOpen && !ShouldKeepSidebarForManager())



            {



                bool shouldHide = (SettingsService.Current.AutoHideSidebar && !_isSidebarLocked) || _isFullscreen;



                if (shouldHide) ToggleSidebar(false);



            }



        };



        SidebarContainer.MouseLeave += (s, e) =>



        {



            if (_ctxOpen) return;
            GetCursorPos(out var leavePt);
            if (IsInWindowRightEdge(this.PointFromScreen(new Point(leavePt.X, leavePt.Y))))
            {
                _sidebarEdgeHold = true;
                return;
            }
            if (ShouldKeepSidebarForManager()) return;



            if (RightSidebar.IsAnyPopupOpen) return;



            bool shouldHide = (SettingsService.Current.AutoHideSidebar && !_isSidebarLocked) || _isFullscreen;



            if (shouldHide) ToggleSidebar(false);



        };



        // ── WebApp bar auto-hide timer ─────────────────────────────────────



        _webAppBarTimer.Interval = TimeSpan.FromMilliseconds(2500);



        _webAppBarTimer.Tick += (s, e) => { _webAppBarTimer.Stop(); FadeWebAppBar(false); };



        _headerTimer.Interval = TimeSpan.FromMilliseconds(50);



        _headerTimer.Tick += (s, e) =>



        {



            _headerTimer.Stop();



            ToggleHeader(true);



        };



        _headerHideTimer.Interval = TimeSpan.FromMilliseconds(200);



        _headerHideTimer.Tick += (s, e) =>



        {



            _headerHideTimer.Stop();



            if (!_isHeaderLockedOpen) ToggleHeader(false);



        };



        // Click anywhere outside the header clears the lock



        this.PreviewMouseDown += (s, e) =>



        {



            if (_isDynamicIslandExpanded)
            {
                ExpandDynamicIsland(false);
            }

            if (!_isHeaderLockedOpen) return;



            var hit = e.OriginalSource as DependencyObject;



            bool insideHeader = hit != null && IsVisualChild(HeaderContainer, hit);



            if (!insideHeader) _isHeaderLockedOpen = false;



        };



        HeaderContainer.PreviewMouseLeftButtonDown += (s, e) =>



        {



            _lastHeaderActivityTick = Environment.TickCount64;



            _headerHideTimer.Stop();



        };



        SensorTop.MouseEnter += (s, e) =>



        {



            if (_isWebAppMode)



            {



                if (IsCursorInWebAppBarZone()) ShowWebAppBar("SensorTop.MouseEnter");



                return;



            }



            _headerHideTimer.Stop();



            if (SettingsService.Current.AutoHideHeader && !_isFullscreen && HeaderContainer.Height == 0)



                _headerTimer.Start();



        };



        HeaderContainer.MouseEnter += (s, e) => _headerHideTimer.Stop();



        SensorTop.MouseLeave += (s, e) =>



        {



            if (_isWebAppMode) return;



            _headerTimer.Stop();



        };



        SensorPillLeft.MouseEnter += (s, e) =>



        {



            if (_isWebAppMode) return;



            if (SettingsService.Current.AutoHideHeader && !_isFullscreen && HeaderContainer.Height == 0)



                _headerTimer.Start();



        };



        SensorPillLeft.MouseLeave += (s, e) =>



        {



            if (_isWebAppMode) return;



            _headerTimer.Stop();



        };



        SensorTop.MouseMove += (s, e) =>



        {



            if (_isWebAppMode && IsCursorInWebAppBarZone()) ShowWebAppBar("SensorTop.MouseMove");



        };



        WebAppBar.MouseEnter += (s, e) => _webAppBarTimer.Stop();



        WebAppBar.MouseLeave += (s, e) => { _webAppBarTimer.Stop(); _webAppBarTimer.Start(); };



        WebAppDragGrip.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };



    }



    private void GhostTrigger_Tick(object? sender, EventArgs e)



    {



        _sidebarDwellTimer.Stop();



        ToggleSidebar(true);



    }



    private static bool IsVisualChild(DependencyObject parent, DependencyObject child)



    {



        var current = child;



        while (current != null)



        {



            if (current == parent) return true;



            current = System.Windows.Media.VisualTreeHelper.GetParent(current)



                   ?? System.Windows.LogicalTreeHelper.GetParent(current);



        }



        return false;



    }



    private void StartLoadingAnimation(TabViewModel tab)



    {



        if (tab.LoadingTimer != null) return;



        tab.LoadingOpacity = 0.0;



        tab.LoadingProgress = 0.05;



        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };



        timer.Tick += (s, e) =>



        {



            if (tab.LoadingOpacity < 1.0)



                tab.LoadingOpacity = Math.Min(1.0, tab.LoadingOpacity + (40.0 / 860.0));



            if (tab.LoadingProgress < 0.85)



                tab.LoadingProgress += 0.015;



        };



        tab.LoadingTimer = timer;



        timer.Start();



    }



    private void StopLoadingAnimation(TabViewModel tab)



    {



        if (tab.LoadingTimer != null)



        {



            tab.LoadingTimer.Stop();



            tab.LoadingTimer = null;



        }



        tab.LoadingProgress = 1.0;



        int steps = 8;



        int stepIndex = 0;



        double initialOpacity = tab.LoadingOpacity;



        var fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(107.5) };



        fadeTimer.Tick += (s, e) =>



        {



            if (!_tabViews.ContainsKey(tab)) { fadeTimer.Stop(); tab.LoadingTimer = null; return; }



            stepIndex++;



            double alpha = 1.0 - (stepIndex / (double)steps);



            tab.LoadingOpacity = initialOpacity * alpha;



            if (stepIndex >= steps)



            {



                tab.LoadingOpacity = 0;



                fadeTimer.Stop();



                tab.LoadingTimer = null;



            }



        };



        tab.LoadingTimer = fadeTimer;



        fadeTimer.Start();



    }



    private static double TAB_DEFAULT_WIDTH => Math.Max(90.0, SettingsService.Current.TabDefaultWidth);



    private static double TAB_MEDIA_WIDTH   => TAB_DEFAULT_WIDTH + 2.7;



    private const  double TAB_MIN_WIDTH     =  90.0;
    private const  double TAB_COMPACT_WIDTH =  56.0;



    private const  double TAB_MARGIN        =   3.8;

    private const  double TAB_MAX_WIDTH     = 340.0;

    private static readonly Typeface TabTitleTypeface = new Typeface(
        new FontFamily("Segoe UI, Segoe UI Variable, Arial"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    /// <summary>
    /// Computes the desired natural width of a tab to fully incorporate its title,
    /// accounting for typography and tab chrome (container badges, close button, margins).
    /// </summary>
    private double ComputeDesiredTabWidth(TabViewModel tab)
    {
        string title = tab.DisplayTitle ?? tab.Title ?? "";
        if (string.IsNullOrWhiteSpace(title)) return TAB_DEFAULT_WIDTH;

        double dpiScale = 1.0;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            dpiScale = dpi.PixelsPerDip;
        }
        catch { }

        var ft = new FormattedText(
            title,
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            TabTitleTypeface,
            12.0,
            Brushes.White,
            dpiScale);

        // Chrome spacing: left margin (8px), close button & right margin (26px),
        // borders (4px), inner padding (10px).
        double chrome = 48.0;
        if (tab.ContainerBadgeVisibility == Visibility.Visible) chrome += 32.0;
        if (tab.IsSleeping) chrome += 14.0;

        double natural = Math.Ceiling(ft.Width + chrome);
        return Math.Clamp(natural, TAB_DEFAULT_WIDTH, TAB_MAX_WIDTH);
    }

    /// <summary>
    /// Calculates how many regular tabs fit in the primary bar and their individual widths,
    /// dynamically widening tabs to incorporate their titles when space permits,
    /// and scaling them proportionally when space is constrained.
    /// </summary>
    private (int RegularFit, Dictionary<TabViewModel, double> TabWidths) GetDynamicRegularTabLayout(
        int protectedCount,
        List<TabViewModel> regularTabs,
        double protectedSpace)
    {
        double available = GetTabBarAvailableWidth();
        double remaining = Math.Max(0, available - protectedSpace);
        foreach (var tab in regularTabs) tab.IsCompact = false;
        var result = new Dictionary<TabViewModel, double>();

        if (regularTabs.Count == 0)
            return (0, result);

        var desiredWidths = new Dictionary<TabViewModel, double>();
        double totalDesired = 0;
        foreach (var t in regularTabs)
        {
            double d = ComputeDesiredTabWidth(t);
            desiredWidths[t] = d;
            totalDesired += d + TAB_MARGIN * 2;
        }

        double totalMin = regularTabs.Count * (TAB_MIN_WIDTH + TAB_MARGIN * 2);

        if (totalMin > remaining && regularTabs.Count >= 2 && SettingsService.Current.CompactTabsEnabled)
        {
            double compactSlot = remaining / regularTabs.Count - TAB_MARGIN * 2;
            if (compactSlot >= TAB_COMPACT_WIDTH)
            {
                double compactWidth = Math.Round(Math.Min(TAB_MIN_WIDTH, compactSlot), 1);
                _compactBaseWidth = compactWidth;
                _compactExpandedTab = null;
                foreach (var ct in regularTabs)
                {
                    ct.IsCompact = true;
                    result[ct] = compactWidth;
                }
                return (regularTabs.Count, result);
            }
        }

        // Case 1: All regular tabs fit at their full desired width (auto-widened to incorporate full title)
        if (totalDesired <= remaining)
        {
            foreach (var t in regularTabs)
                result[t] = desiredWidths[t];
            return (regularTabs.Count, result);
        }

        // Case 2: All regular tabs fit, scaled down proportionally between TAB_MIN_WIDTH and desired width
        if (totalMin <= remaining)
        {
            double excessNeeded = totalDesired - totalMin;
            double excessAvailable = remaining - totalMin;
            double ratio = excessNeeded > 0.001 ? Math.Clamp(excessAvailable / excessNeeded, 0.0, 1.0) : 0.0;
            foreach (var t in regularTabs)
            {
                double d = desiredWidths[t];
                result[t] = Math.Round(TAB_MIN_WIDTH + (d - TAB_MIN_WIDTH) * ratio, 1);
            }
            return (regularTabs.Count, result);
        }

        // Case 3: Space constrained — only the first N fit even at TAB_MIN_WIDTH
        int fit = Math.Max(0, (int)(remaining / (TAB_MIN_WIDTH + TAB_MARGIN * 2)));
        if (fit == 0 && protectedCount == 0 && regularTabs.Count > 0)
            fit = 1;

        fit = Math.Min(fit, regularTabs.Count);
        double fitWidth = fit > 0 ? Math.Max(TAB_MIN_WIDTH, remaining / fit - TAB_MARGIN * 2) : TAB_MIN_WIDTH;
        for (int i = 0; i < regularTabs.Count; i++)
        {
            var t = regularTabs[i];
            result[t] = i < fit ? fitWidth : TAB_DEFAULT_WIDTH;
        }

        return (fit, result);
    }



    private double GetTabBarAvailableWidth()



    {



        double available = ListTabs.ActualWidth;



        if (available >= 50)



        {



            _lastGoodTabBarWidth = available;



            return available;



        }



        // Use last known good measurement — prevents all tabs from vanishing



        // during layout invalidation (resize, add/remove tab, etc.)



        if (_lastGoodTabBarWidth >= 50)



            return _lastGoodTabBarWidth;



        // Last resort: estimate from window width



        double reserved = 136 + 290 + 84 + 250;



        available = ActualWidth - reserved;



        return available < 50 ? 50 : available;



    }



    /// <summary>



    /// Calculates how many regular (non-protected) tabs fit in the primary bar



    /// and at what width, after reserving space for protected tabs at TAB_DEFAULT_WIDTH.



    /// Protected tabs = media-mode (HasEverPlayedAudio) or download-mode (HasEverDownloaded).



    /// </summary>



    private (int RegularFit, double RegularWidth) GetRegularTabLayout(int protectedCount, int regularCount)



    {



        double available      = GetTabBarAvailableWidth();



        double protectedSpace = protectedCount * (TAB_DEFAULT_WIDTH + TAB_MARGIN * 2);



        double remaining      = Math.Max(0, available - protectedSpace);



        if (regularCount == 0) return (0, TAB_DEFAULT_WIDTH);



        double exact = remaining / regularCount - TAB_MARGIN * 2;



        if (exact >= TAB_DEFAULT_WIDTH) return (regularCount, TAB_DEFAULT_WIDTH);



        if (exact >= TAB_MIN_WIDTH)     return (regularCount, exact);



        int fit = Math.Max(0, (int)(remaining / (TAB_MIN_WIDTH + TAB_MARGIN * 2)));



        if (fit == 0) return (protectedCount == 0 && regularCount > 0 ? 1 : 0, TAB_MIN_WIDTH);



        double fitWidth = Math.Min(TAB_DEFAULT_WIDTH, remaining / fit - TAB_MARGIN * 2);



        return (fit, Math.Max(TAB_MIN_WIDTH, fitWidth));



    }



    private static void SyncTabCollection(ObservableCollection<TabViewModel> target, List<TabViewModel> desired)



    {



        for (int i = target.Count - 1; i >= 0; i--)



            if (!desired.Contains(target[i])) target.RemoveAt(i);



        for (int i = 0; i < desired.Count; i++)



        {



            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;



            int existing = target.IndexOf(desired[i]);



            if (existing >= 0) target.Move(existing, i);



            else target.Insert(i, desired[i]);



        }



    }



    private void ReflowTabs()



    {



        if (_isNarrowMode) { RefreshCompactBadge(); RefreshMobileTabBadge(); }



        if (_allTabs.Count == 0) return;



        var selectedItem = ListTabs.SelectedItem ?? ListOverflowTabs.SelectedItem;



        var previousOverflow = new HashSet<TabViewModel>(OverflowTabs);



        _isReflowing = true;



        var desiredPrimary  = new List<TabViewModel>();



        var desiredOverflow = new List<TabViewModel>();



        // Protected tabs (media-mode or download-mode) always stay at TAB_DEFAULT_WIDTH.



        // Regular tabs get the remaining space and can shrink or overflow.



        int pinnedCount = _allTabs.Count(t => t.IsPinned && !t.HasEverPlayedAudio && !t.HasEverDownloaded);
        bool stackPinned = ShouldStackPinnedTabs(pinnedCount);

        if (stackPinned)
        {
            if (BtnPinnedTabsStack != null) BtnPinnedTabsStack.Visibility = Visibility.Visible;
            if (TxtPinnedStackCount != null) TxtPinnedStackCount.Text = pinnedCount.ToString();
            ListTabs.Margin = new Thickness(124, 0, 0, 0);
            HidePinnedPreviewPill();
        }
        else
        {
            if (BtnPinnedTabsStack != null) BtnPinnedTabsStack.Visibility = Visibility.Collapsed;
            ListTabs.Margin = new Thickness(84, 0, 0, 0);
        }

        int protectedCount = _allTabs.Count(t => (t.IsPinned && !stackPinned) || t.HasEverPlayedAudio || t.HasEverDownloaded);
        var regularTabs    = _allTabs.Where(t => !t.IsPinned && !t.HasEverPlayedAudio && !t.HasEverDownloaded).ToList();

        var mediaWidths = ComputeMediaTabWidths(true);

        double protectedSpace = 0;
        foreach (var t in _allTabs)
        {
            if (t.HasEverPlayedAudio)
                protectedSpace += (mediaWidths.TryGetValue(t, out var mTarget) ? mTarget : TAB_MEDIA_WIDTH) + TAB_MARGIN * 2;
            else if (t.HasEverDownloaded)
                protectedSpace += TAB_DEFAULT_WIDTH + TAB_MARGIN * 2;
            else if (t.IsPinned && !stackPinned)
                protectedSpace += (ReferenceEquals(t, _hoveredPinnedTab) ? Math.Clamp(ComputeDesiredTabWidth(t), 110.0, TAB_EXPAND_MAX_WIDTH) : PINNED_TAB_WIDTH) + TAB_MARGIN * 2;
        }

        foreach (var protectedTab in _allTabs.Where(t => t.HasEverPlayedAudio || t.HasEverDownloaded))
            protectedTab.IsCompact = false;
        var (regularFit, regularWidths) = GetDynamicRegularTabLayout(protectedCount, regularTabs, protectedSpace);



        var titleGroups = _allTabs



            .GroupBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase)



            .Where(g => g.Count() > 1)



            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);



        int regularPrimary = 0;



        foreach (var tab in _allTabs)



        {



            bool isProtected  = tab.HasEverPlayedAudio || tab.HasEverDownloaded;



            bool goesToPrimary;



            if (isProtected)



            {



                // Protected tabs: always primary, always default width — no shrinking



                if (tab.HasEverPlayedAudio)



                    AnimateTabWidth(tab, mediaWidths.TryGetValue(tab, out var mediaTarget) ? mediaTarget : TAB_MEDIA_WIDTH);



                else



                {



                    _tabWidthTargets.Remove(tab);



                    tab.TabWidth = TAB_DEFAULT_WIDTH;



                }



                goesToPrimary  = true;



            }



            else if (tab.IsPinned)
            {
                if (stackPinned) continue;
                goesToPrimary = true;
                if (!ReferenceEquals(tab, _hoveredPinnedTab))
                {
                    tab.IsCompact = true;
                    _tabWidthTargets.Remove(tab);
                    tab.TabWidth = PINNED_TAB_WIDTH;
                }
            }

            else



            {



                // Regular tabs: fill remaining space; auto-widen to incorporate full titles
                goesToPrimary = regularPrimary < regularFit;
                double w = regularWidths.TryGetValue(tab, out var rw) ? rw : TAB_DEFAULT_WIDTH;
                _tabWidthTargets.Remove(tab);
                tab.TabWidth = goesToPrimary ? w : TAB_DEFAULT_WIDTH;
                if (goesToPrimary) regularPrimary++;



            }



            if (titleGroups.TryGetValue(tab.DisplayTitle, out var group))



                tab.DuplicateTitleIndex = group.IndexOf(tab) + 1;



            else



                tab.DuplicateTitleIndex = 0;



            if (goesToPrimary) desiredPrimary.Add(tab);



            else



            {



                desiredOverflow.Add(tab);



                if (!previousOverflow.Contains(tab)) AnimateOverflowTabIn(tab);



            }



        }



        SyncTabCollection(Tabs, desiredPrimary);



        SyncTabCollection(OverflowTabs, desiredOverflow);



        if (selectedItem != null)



        {



            if (Tabs.Contains(selectedItem))



            { ListTabs.SelectedItem = selectedItem; ListOverflowTabs.SelectedItem = null; }



            else if (OverflowTabs.Contains(selectedItem))



            { ListOverflowTabs.SelectedItem = selectedItem; ListTabs.SelectedItem = null; }



        }



        bool hasOverflow = OverflowTabs.Count > 0;



        if (!hasOverflow) _overflowBarHidden = false;



        ListOverflowTabs.Visibility = hasOverflow && !_overflowBarHidden && !_isFullscreen ? Visibility.Visible : Visibility.Collapsed;



        BtnExpandOverflow.Visibility = hasOverflow ? Visibility.Visible : Visibility.Collapsed;



        UpdateExpandButtonLayout();



        



        if (!hasOverflow && _overflowExpanded)



        {



            _overflowExpanded = false;



            ListOverflowTabs.Height = 50;



            BtnExpandOverflow.Content = "▼";



        }



        _isReflowing = false;



        var reflowSel = ListTabs.SelectedItem as TabViewModel



                     ?? ListOverflowTabs.SelectedItem as TabViewModel;



        if (reflowSel != null && _tabViews.TryGetValue(reflowSel, out var reflowView))



            reflowView.Visibility = Visibility.Visible;



        



        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ResetPrimaryScrollToStart);



        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateMediaWidgetLayout);



    }



    private readonly Dictionary<TabViewModel, double> _tabWidthTargets = new();



    private void RefitMediaTabWidths()



    {



        if (_isReflowing || _allTabs.Count == 0) return;



        int protectedCount = _allTabs.Count(t => t.HasEverPlayedAudio || t.HasEverDownloaded);



        int regularCount   = _allTabs.Count - protectedCount;



        var (regularFit, regularWidth) = GetRegularTabLayout(protectedCount, regularCount);



        var widths = ComputeMediaTabWidths(regularFit == regularCount && regularWidth >= TAB_DEFAULT_WIDTH - 0.01);



        foreach (var pair in widths)



            AnimateTabWidth(pair.Key, pair.Value);



        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateMediaWidgetLayout);



    }



    private DispatcherTimer? _tabWidthTimer;



    private double MeasureMediaTabText(TabViewModel tab)



    {



        var ft = new System.Windows.Media.FormattedText(



            tab.Title ?? "",



            System.Globalization.CultureInfo.CurrentCulture,



            FlowDirection.LeftToRight,



            new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),



            11, Brushes.White,



            VisualTreeHelper.GetDpi(this).PixelsPerDip);



        return ft.Width;



    }



    private Dictionary<TabViewModel, double> ComputeMediaTabWidths(bool canGrow)



    {



        var result = new Dictionary<TabViewModel, double>();



        var mediaTabs = _allTabs.Where(t => t.HasEverPlayedAudio).ToList();



        if (mediaTabs.Count == 0) return result;



        double spare = 0;



        if (canGrow && !_isNarrowMode)



        {



            double atDefaultWidget = GetTabBarAvailableWidth() + (2.0 / 3.0) * Math.Max(0, (HeaderWidgetBorder?.ActualWidth ?? _widgetDefaultWidth) - _widgetDefaultWidth);



            spare = Math.Max(0, atDefaultWidget - GetTabsNaturalDemand() - 8);



        }



        foreach (var tab in mediaTabs)



        {



            double wanted = MeasureMediaTabText(tab) + 50;



            double extra  = Math.Max(0, Math.Min(wanted - TAB_MEDIA_WIDTH, spare));



            spare -= extra;



            result[tab] = TAB_MEDIA_WIDTH + extra;



        }



        return result;



    }



    private void AnimateTabWidth(TabViewModel tab, double target)



    {



        target = Math.Round(target);



        if (Math.Abs(tab.TabWidth - target) < 0.5)



        {



            tab.TabWidth = target;



            _tabWidthTargets.Remove(tab);



            return;



        }



        _tabWidthTargets[tab] = target;



        if (_tabWidthTimer == null)



        {



            _tabWidthTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };



            _tabWidthTimer.Tick += TabWidthTimer_Tick;



        }



        if (!_tabWidthTimer.IsEnabled) _tabWidthTimer.Start();



    }



    private void TabWidthTimer_Tick(object? sender, EventArgs e)



    {



        foreach (var pair in _tabWidthTargets.ToList())



        {



            var tab = pair.Key;



            if (!_allTabs.Contains(tab))



            {



                _tabWidthTargets.Remove(tab);



                continue;



            }



            double diff = pair.Value - tab.TabWidth;



            if (Math.Abs(diff) < 0.5)



            {



                tab.TabWidth = pair.Value;



                _tabWidthTargets.Remove(tab);



                continue;



            }



            tab.TabWidth += diff * 0.44;



        }



        if (_tabWidthTargets.Count == 0)



        {



            _tabWidthTimer?.Stop();



            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateMediaWidgetLayout);



        }



    }



    private void ResetPrimaryScrollToStart()



    {



        if (FindVisualChild<ScrollViewer>(ListTabs) is ScrollViewer sv)



            sv.ScrollToHorizontalOffset(0);



    }



    private int GetMaxPrimaryTabs()



    {



        int prot = _allTabs.Count(t => t.HasEverPlayedAudio || t.HasEverDownloaded);



        int reg  = _allTabs.Count - prot;



        return prot + GetRegularTabLayout(prot, reg).RegularFit;



    }



    /// <summary>Slides a newly created primary-bar tab in from width=0.</summary>



    private void AnimateTabIn(TabViewModel tab)



    {



        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>



        {



            if (ListTabs.ItemContainerGenerator.ContainerFromItem(tab) is not ListBoxItem lbi) return;



            var bb  = lbi.Template?.FindName("BaseBorder", lbi) as Border;



            var tb2 = lbi.Template?.FindName("TabBorder",  lbi) as Border;



            if (bb == null || tb2 == null) return;



            var fadeAnim = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.28))



            {



                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },



                FillBehavior   = FillBehavior.Stop



            };



            bb.BeginAnimation(UIElement.OpacityProperty, fadeAnim);



            tb2.BeginAnimation(UIElement.OpacityProperty, fadeAnim);



        });



    }



    private void AnimateOverflowTabIn(TabViewModel tab)



    {



        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>



        {



            if (ListOverflowTabs.ItemContainerGenerator.ContainerFromItem(tab) is not ListBoxItem lbi) return;



            var tb = lbi.Template?.FindName("TabBorder", lbi) as Border;



            if (tb == null) return;



            tb.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.28))



            {



                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }



            });



        });



    }



    private double GetOverflowTabBarAvailableWidth()



    {



        double w = ListOverflowTabs.ActualWidth;



        if (w < 100) w = ActualWidth - 16; // pre-layout fallback



        return Math.Max(TAB_MIN_WIDTH * 2, w);



    }



    private bool _overflowExpanded = false;



    private bool _overflowBarHidden = false;



    private void BtnExpandOverflow_Click(object sender, RoutedEventArgs e)



    {



        if (_overflowBarHidden)



        {



            _overflowBarHidden = false;



            ListOverflowTabs.Visibility = Visibility.Visible;



            UpdateExpandButtonLayout();



            return;



        }



        _overflowExpanded = !_overflowExpanded;



        ListOverflowTabs.Height = _overflowExpanded ? double.NaN : 50;



        BtnExpandOverflow.Content = _overflowExpanded ? "▲" : "▼";



    }



    private void BtnExpandOverflow_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)



    {



        e.Handled = true;



        if (_overflowBarHidden)



        {



            _overflowBarHidden = false;



            ListOverflowTabs.Visibility = Visibility.Visible;



        }



        else



        {



            _overflowBarHidden = true;



            _overflowExpanded = false;



            ListOverflowTabs.Height = 50;



            ListOverflowTabs.Visibility = Visibility.Collapsed;



            BtnExpandOverflow.Content = "▼";



        }



        UpdateExpandButtonLayout();



    }



    private void UpdateExpandButtonLayout()



    {



        if (_overflowBarHidden)



        {



            Grid.SetRow(BtnExpandOverflow, 0);



            BtnExpandOverflow.VerticalAlignment = VerticalAlignment.Bottom;



            BtnExpandOverflow.Height = 20;



        }



        else



        {



            Grid.SetRow(BtnExpandOverflow, 1);



            BtnExpandOverflow.VerticalAlignment = VerticalAlignment.Top;



            BtnExpandOverflow.Height = 50;



        }



    }



    public void CreateNewTab(string initialUrl = "", bool activate = true, string? containerId = null, string? containerName = null, System.Windows.Media.Color? containerColor = null)



{



    string targetUrl = !string.IsNullOrEmpty(initialUrl) ? initialUrl : SettingsService.Current.HomePage;



    if (string.IsNullOrEmpty(targetUrl)) targetUrl = "https://www.startpage.com";



    string initialTitle = string.Equals(targetUrl, Controls.BrowserView.HomeSentinel, StringComparison.OrdinalIgnoreCase)



        ? "Home" : "New Tab";



    var newTab = new TabViewModel { 
        Title = initialTitle, 
        MediaTitle = "", 
        Url = targetUrl,
        ContainerId = containerId,
        ContainerName = containerName,
        ContainerColor = containerColor
    };

    newTab.PropertyChanged += (s, e) =>
    {
        if (e.PropertyName == nameof(TabViewModel.DisplayTitle) ||
            e.PropertyName == nameof(TabViewModel.Title) ||
            e.PropertyName == nameof(TabViewModel.ContainerBadgeVisibility))
        {
            ScheduleReflow();
        }
    };

    var newBrowser = new Controls.BrowserView { ContainerId = containerId };
    WireKeyboardNavForBrowser(newBrowser);



    newBrowser.NewTabRequested += (s, url) => CreateNewTab(url);



    newBrowser.HomeStateChanged += () =>



    {



        if (newBrowser.IsHomeActive)



        {



            newTab.Title = "Home";



            newTab.Url = Controls.BrowserView.HomeSentinel;



        }



        else if (newTab.Title == "Home")



        {



            newTab.Title = "New Tab";



        }



        if (CurrentBrowser == newBrowser)



        {



            if (newBrowser.IsHomeActive)



            {



                OmniboxControl.SetText(Controls.BrowserView.HomeSentinel);



                MobileOmniboxControl.SetText(Controls.BrowserView.HomeSentinel);



            }



            UpdateHeaderHomeState();



            UpdateBackButtonVisibility();



        }



    };



    // ── Download progress indicator ─────────────────────────────────────────



    newBrowser.DownloadProgressChanged += (s, info) =>



    {



        Dispatcher.Invoke(() =>



        {



            if (info.IsComplete)



            {



                if (!newTab.IsLoading) { StopLoadingAnimation(newTab); newTab.LoadingProgress = 0; }



                newTab.IsActiveDownload      = false;



                newTab.HasEverDownloaded     = false;



                newTab.DownloadProgressValue = 0;



                newTab.DownloadSpeedMBs      = 0;



                newTab.DownloadEtaSecs       = 0;



                if (_activeDownloadBrowser == newBrowser) _activeDownloadBrowser = null;
                if (info.Progress >= 1.0) OnDownloadFinished(info.FilePath);



                ScheduleReflow();



            }



            else



            {



                if (!newTab.IsLoading)



                {



                    newTab.LoadingProgress = info.Progress;



                    if (newTab.LoadingOpacity < 0.4) newTab.LoadingOpacity = 0.55;



                }



                newTab.IsActiveDownload      = true;



                newTab.HasEverDownloaded     = true;



                newTab.DownloadProgressValue = info.Progress;



                newTab.DownloadSpeedMBs      = info.SpeedMBs;



                newTab.DownloadEtaSecs       = info.EtaSecs;



                _activeDownloadBrowser       = newBrowser;



                if (newBrowser.IsDownloadPaused) newBrowser.ToggleDownloadPause(); // safety: never inherit stale pause state



                if (!string.IsNullOrEmpty(info.FilePath))



                    newTab.DownloadFileName = System.IO.Path.GetFileName(info.FilePath);



            }



            RightSidebar.NotifyDownloadProgress(info);
            OnDownloadPillUpdate(newBrowser, info);



        });



    };



    bool _audioHooked = false;



    newBrowser.MainWebView.NavigationStarting += (s, e) =>



    {



        newTab.IsLoading = true;



        newTab.IsPlayingAudio        = false;



        newTab.MediaTitle            = "";



        newTab.IsActiveDownload      = false;



        newTab.HasEverDownloaded     = false;



        newTab.DownloadFileName      = "";



        newTab.DownloadProgressValue = 0;



        newTab.DownloadSpeedMBs      = 0;



        newTab.DownloadEtaSecs       = 0;



        newTab.MediaTabOriginalIndex = -1;



        Dispatcher.Invoke(() => {



                newTab.ImageUrl = null;



                newTab.Thumbnail = null;



                if (GetCurrentTabViewModel() == newTab) HideImageOverlay();



                StartLoadingAnimation(newTab);



                ScheduleReflow();



            });



    };



    newBrowser.MainWebView.NavigationCompleted += async (s, e) =>



{



    try



    {



        if (!_tabViews.ContainsKey(newTab)) return;



        if (newBrowser.MainWebView == null || newBrowser.MainWebView.CoreWebView2 == null) return;



        string title = newBrowser.MainWebView.CoreWebView2?.DocumentTitle ?? "New Tab";



        string url = newBrowser.MainWebView.Source?.ToString() ?? string.Empty;



        if (newBrowser.IsHomeActive)



        {



            title = "Home";



            url = Controls.BrowserView.HomeSentinel;



        }



        if (newTab.IsSleeping) { newTab.IsLoading = false; return; }



        if (!newTab.HasEverPlayedAudio && !newTab.HasCustomTitle)



        {



            newTab.Title = title;



        }



        



        newTab.Url = url;



        if (newTab.HasEverPlayedAudio && !string.IsNullOrEmpty(newTab.MediaOriginHost))



        {



            try



            {



                string newHost = new Uri(url).Host;



                if (!string.IsNullOrEmpty(newHost) && newHost != newTab.MediaOriginHost)



                {



                    if (newTab.MediaDeactivationTimer != null)



                    {



                        newTab.MediaDeactivationTimer.Stop();



                        newTab.MediaDeactivationTimer = null;



                    }



                    var deactivateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };



                    deactivateTimer.Tick += (_, _) =>



                    {



                        deactivateTimer.Stop();



                        newTab.MediaDeactivationTimer = null;



                        newTab.MediaOriginHost = null;



                        newTab.HasEverPlayedAudio = false;



                        newTab.MediaTitle = "";



                        StopColorAnimation(newTab, fadeOut: true);



                        ScheduleReflow();



                    };



                    newTab.MediaDeactivationTimer = deactivateTimer;



                    deactivateTimer.Start();



                }



                else if (newHost == newTab.MediaOriginHost)



                {



                    if (newTab.MediaDeactivationTimer != null)



                    {



                        newTab.MediaDeactivationTimer.Stop();



                        newTab.MediaDeactivationTimer = null;



                    }



                }



            }



            catch { }



        }



        TabSleepRulesService.ApplyIfExists(newTab); // reapply saved domain rule after each nav



        newTab.IsLoading = false;



        Dispatcher.Invoke(() => StopLoadingAnimation(newTab));



        if (CurrentBrowser == newBrowser)



        {



            OmniboxControl.SetText(url);



            MobileOmniboxControl.SetText(url);



            UpdateInstallButtonVisibility(url);



            UpdateBackButtonVisibility();



        }



        if (e.IsSuccess && !newBrowser.IsHomeActive) HistoryService.Add(title, url);



        // Reapply per-tab volume setting after each navigation



        if (!newBrowser.IsProcessCrashed && newTab.HasCustomVolume && newTab.Volume < 1.0 && newBrowser.MainWebView.CoreWebView2 != null)



        {



            try



            {



                string volStr = newTab.Volume.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);



                await newBrowser.MainWebView.CoreWebView2.ExecuteScriptAsync(



                    $"(() => {{ const v = document.querySelector('video, audio'); if(v) v.volume = {volStr}; }})()");



            }



            catch (InvalidOperationException) { }



            catch { }



        }



        // Image-only page detection - runs on every navigation



        try



        {



            if (!newBrowser.IsProcessCrashed && newBrowser.MainWebView.CoreWebView2 != null)



            {



                string js = @"(() => {



                    if (document.contentType && document.contentType.startsWith('image/')) return document.location.href;



                    if (document.body && document.body.children.length === 1 && document.body.children[0].tagName === 'IMG') return document.body.children[0].src;



                    let allText = document.body ? document.body.innerText.trim() : '';



                    let imgs = document.querySelectorAll('img');



                    if (imgs.length === 1 && allText.length === 0) return imgs[0].src;



                    return null;



                })()";



                string res = await newBrowser.MainWebView.CoreWebView2.ExecuteScriptAsync(js);



                if (!string.IsNullOrEmpty(res) && res != "null")



                {



                    string imageUrl = System.Text.Json.JsonSerializer.Deserialize<string>(res) ?? "";



                    if (!string.IsNullOrEmpty(imageUrl))



                    {



                        Dispatcher.Invoke(() => {



                            newTab.ImageUrl = imageUrl;



                            if (GetCurrentTabViewModel() == newTab)



                                ShowImageOverlay(imageUrl);



                        });



                    }



                }



            }



        }



        catch { }



        if (!_audioHooked && !newBrowser.IsProcessCrashed && newBrowser.MainWebView.CoreWebView2 != null)



        {



            _audioHooked = true;



            if (!_cookiesLoadedOnce && newBrowser.MainWebView.CoreWebView2.CookieManager != null)



            {



                _cookiesLoadedOnce = true;



                _ = LoadPersistedCookiesAsync(newBrowser.MainWebView.CoreWebView2.CookieManager);



            }



            newBrowser.MainWebView.CoreWebView2.ProcessFailed += (sender2, args2) =>



            {



                Dispatcher.Invoke(() =>



                {



                    try



                    {



                        if (args2.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited &&
                            args2.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited)
                        {
                            LogService.Write("PERF", $"WebView2 non-fatal process event [{newTab.Title}]: Kind={args2.ProcessFailedKind} | Reason={args2.Reason} | Exit={args2.ExitCode}");
                            return;
                        }

                        LogService.Write("CRASH", $"WebView2 process failed [{newTab.Title}]: Kind={args2.ProcessFailedKind} | Reason={args2.Reason} | Exit={args2.ExitCode} | Process='{args2.ProcessDescription}'");



                        foreach (var fi in args2.FrameInfosForFailedProcess ?? Array.Empty<CoreWebView2FrameInfo>())



                            LogService.Write("CRASH", $"  FrameFailed: name='{fi.Name}' src='{fi.Source}'");



                        string lastUrl = newTab.Url ?? string.Empty;



                        if (string.IsNullOrEmpty(lastUrl) || lastUrl == "about:blank")



                            lastUrl = SettingsService.Current.HomePage;



                        newTab.Title    = "⚠ Crashed";



                        newTab.IsLoading = false;



                        if (args2.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)



                        {



                            int crashCount = ++newTab.CrashCount;



                            if (crashCount > 2)



                            {



                                newTab.Title = "⚠ Crash Loop";



                                LogService.Write("CRASH", $"Circuit breaker: tab '{lastUrl}' crashed {crashCount}x, halting auto-recovery.");



                            }



                            else



                            {



                                _ = Dispatcher.InvokeAsync(async () =>



                                {



                                    try



                                    {



                                        await Task.Delay(400);



                                        await newBrowser.MainWebView.EnsureCoreWebView2Async(Core.HorizonEnvironment.Instance);



                                        newBrowser.MainWebView.Source = new Uri(lastUrl);



                                    }



                                    catch (Exception reinitEx)



                                    {



                                        LogService.Write("CRASH", $"WebView2 reinit failed: {reinitEx.Message}");



                                    }



                                });



                            }



                        }



                        else
                        {
                            if (newBrowser.IsCrashLoopHalted)
                            {
                                newTab.Title = "\u26A0 Crash Loop";
                            }
                        }



                    }



                    catch (Exception recEx)



                    {



                        LogService.RecordCrash(recEx, "ProcessFailed recovery");



                    }



                });



            };



            newBrowser.MainWebView.CoreWebView2.IsDocumentPlayingAudioChanged += (sender2, args2) =>



                Dispatcher.Invoke(() => HandleMediaStateChanged(newTab, newBrowser));



            newBrowser.MainWebView.CoreWebView2.PermissionRequested += (sender2, args2) =>



            {



                if (args2.PermissionKind == CoreWebView2PermissionKind.Geolocation ||



                    args2.PermissionKind == CoreWebView2PermissionKind.Camera      ||



                    args2.PermissionKind == CoreWebView2PermissionKind.Microphone)



                {



                    args2.State = CoreWebView2PermissionState.Allow;



                }



                // Notifications: left to WebView2's native permission flow, same as the main tab handler.



            };



            newBrowser.MainWebView.CoreWebView2.DocumentTitleChanged += (sender2, args2) =>



            {



                try 



                {



                    if (newTab.IsSleeping) return;



                    if (newTab.HasCustomTitle) return;



                    if (newBrowser.IsHomeActive) return; 



                    if (newTab.IsPlayingAudio || newTab.HasEverPlayedAudio)



                    {



                        _ = UpdateTabMediaMetadataAsync(newTab, newBrowser);



                        _ = RefreshMediaTabPaletteAsync(newTab, newBrowser);



                    }



                    else



                    {



                        string pageTitle = newBrowser.MainWebView.CoreWebView2?.DocumentTitle ?? string.Empty;



                        if (!string.IsNullOrEmpty(pageTitle))



                            Dispatcher.Invoke(() => newTab.Title = pageTitle);



                    }



                }



                catch (ObjectDisposedException) { }



            };



        }



        try



        {



            if (newBrowser.MainWebView.CoreWebView2 == null) return;



            await newBrowser.MainWebView.CoreWebView2.ExecuteScriptAsync(@"



(() => {



    if (window._ytAdBoost) return;



    window._ytAdBoost = true;



    setInterval(() => {



        if (window.location.hostname.includes('youtube.com')) {



            const ad = document.querySelector('.ad-showing video') || document.querySelector('.html5-video-player.ad-showing video');



            



        }



    }, 300);



})();



");



            string paletteJson = await newBrowser.MainWebView.CoreWebView2.ExecuteScriptAsync(@"



(() => {



const colors = [];



const add = (v) => {



    if (!v) return;



    v = v.trim();



    if (v === 'transparent' || v === 'rgba(0, 0, 0, 0)') return;



    if (!v.startsWith('#') && !v.startsWith('rgb')) return;



    if (!colors.includes(v)) colors.push(v);



};



add(document.querySelector('meta[name=""theme-color""]')?.content);



add(document.querySelector('meta[name=""msapplication-TileColor""]')?.content);



const rs = getComputedStyle(document.documentElement);



for (const v of ['--primary-color','--brand-color','--color-primary','--accent-color',



                 '--main-color','--primary','--brand','--theme-color','--color-accent',



                 '--color-brand','--ui-primary','--color-link','--color-highlight']) {



    add(rs.getPropertyValue(v));



    if (colors.length >= 4) break;



}



if (colors.length < 3) {



    for (const sel of ['header','nav','[role=""banner""]','#header','#navbar',



                       '.navbar','.header','.app-header','.site-header','.top-bar']) {



        const el = document.querySelector(sel);



        if (!el) continue;



        const bg = getComputedStyle(el).backgroundColor;



        add(bg);



        if (colors.length >= 4) break;



    }



}



return colors.length > 0 ? colors : null;



})()



");



            UpdateTabPalette(newTab, paletteJson);



            



        }



        catch { }



        if (e.IsSuccess && !newTab.IsSleeping)



            _ = BackgroundCaptureAfterNavAsync(newTab);



    }



    catch (ObjectDisposedException)



    {



        // Safe exit: The tab was closed by the user while an async operation was yielding.



        LogService.Write("UI", $"NavigationCompleted silently aborted for '{newTab.Title}' - tab was disposed.");



    }



    catch (Exception ex)



    {



        LogService.RecordCrash(ex, "NavigationCompleted");



    }



};



    newBrowser.FullscreenChanged += on => OnTabFullscreenChanged(newTab, newBrowser, on);



    _allTabs.Add(newTab);



    _tabViews[newTab] = newBrowser;



    if (_isNarrowMode) RefreshCompactBadge();



    newBrowser.Visibility = Visibility.Collapsed;



    ViewContainer.Children.Add(newBrowser);



    // FIX: Defer reflow by one layout cycle so WPF has committed the new item's



    // width before we compute how many tabs fit. Without this, the last tab gets



    // sized based on pre-layout ActualWidth and overflows by one tab width.



    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
    {
        ReflowTabs();
        if (activate)
        {
            if (newBrowser.IsHomeActive && !newBrowser.NativeHomePage.IsWallpaperReady) BeginPreloadActivate(newTab, newBrowser);
            else if (Tabs.Contains(newTab)) ListTabs.SelectedItem = newTab;
            else if (OverflowTabs.Contains(newTab)) ListOverflowTabs.SelectedItem = newTab;
        }
        AnimateTabIn(newTab);
    });



    newBrowser.Navigate(targetUrl);



}



    private void BeginPreloadActivate(TabViewModel tab, Controls.BrowserView view)
    {
        view.Opacity = 0;
        view.IsHitTestVisible = false;
        Panel.SetZIndex(view, -1);
        WeatherBridge.HoldThemeUpdates();
        view.Visibility = Visibility.Visible;

        long started = Environment.TickCount64;
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        timer.Tick += (_, _) =>
        {
            bool ready = view.NativeHomePage.IsWallpaperReady
                         || !view.IsHomeActive
                         || Environment.TickCount64 - started > 800;
            if (!ready) return;

            timer.Stop();
            if (_closedForReal || !_tabViews.ContainsKey(tab))
            {
                WeatherBridge.ReleaseThemeUpdates();
                return;
            }

            view.Opacity = 1;
            view.IsHitTestVisible = true;
            Panel.SetZIndex(view, 0);
            if (Tabs.Contains(tab)) ListTabs.SelectedItem = tab;
            else if (OverflowTabs.Contains(tab)) ListOverflowTabs.SelectedItem = tab;
            WeatherBridge.ReleaseThemeUpdates();
        };
        timer.Start();
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)



    {



        if (_isReflowing) return;



        TabViewModel? selectedTab = null;



        if (sender == ListTabs) selectedTab = ListTabs.SelectedItem as TabViewModel;



        else if (sender == ListOverflowTabs) selectedTab = ListOverflowTabs.SelectedItem as TabViewModel;



        if (selectedTab != null && _tabViews.ContainsKey(selectedTab))
            ActivateTabCore(selectedTab);

        _isReflowing = true;



        if (sender == ListTabs && ListTabs.SelectedItem != null) ListOverflowTabs.SelectedItem = null;



        if (sender == ListOverflowTabs && ListOverflowTabs.SelectedItem != null) ListTabs.SelectedItem = null;



        _isReflowing = false;



        UpdateHeaderAmbientGlow(selectedTab);



        UpdateHeaderHomeState();



        if (selectedTab != null)



        {



            if (!string.IsNullOrEmpty(selectedTab.ImageUrl))



            {



                ShowImageOverlay(selectedTab.ImageUrl);



            }



            else



            {



                HideImageOverlay();



            }



        }



    }

    private TabTransitionOverlay? _tabTransitionOverlay;

    private TabTransitionOverlay TabTransition => _tabTransitionOverlay ??= new TabTransitionOverlay(ViewContainer);



    private void FadeInHomeView(Controls.BrowserView view)
    {
        view.BeginAnimation(UIElement.OpacityProperty, null);
        view.Opacity = 1;
        view.BeginAnimation(
            UIElement.OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
                FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
            });
    }

    private void ActivateTabCore(TabViewModel selectedTab)
    {
        ImageSource? outgoingSnapshot = null;
        bool exactFit = false;
        try
        {
            if (_activeTabView != null && !_splitActive && _fullscreenTab == null && IsActive
                && _tabViews.TryGetValue(selectedTab, out var incoming)
                && !ReferenceEquals(_activeTabView, incoming))
            {
                exactFit = _activeTabView.IsHomeActive;
                outgoingSnapshot = TakeOutgoingSnapshot();
            }
        }
        catch (Exception ex)
        {
            LogService.Write("TABANIM", "Outgoing snapshot failed: " + ex.Message);
        }

        _chromeSwitching = true;
        try { ActivateTabCoreInner(selectedTab); }
        finally { _chromeSwitching = false; }

        if (outgoingSnapshot != null)
        {
            DissolveCover(outgoingSnapshot, exactFit, selectedTab);

        }
    }

    private System.Windows.Controls.Image? _tabCover;
    private bool _chromeSwitching;

    private void DissolveCover(ImageSource snapshot, bool exact, TabViewModel incoming)
    {
        try
        {
            bool known = _tabViews.TryGetValue(incoming, out var view);
            LogService.Write("TABANIM", "Dissolve requested, known=" + known + ", incomingHome=" + (known && view!.IsHomeActive) + ", snapshot=" + snapshot.Width + "x" + snapshot.Height);
            if (!known || !view!.IsHomeActive) return;

            if (_tabCover != null)
            {
                _tabCover.BeginAnimation(UIElement.OpacityProperty, null);
                ViewContainer.Children.Remove(_tabCover);
                _tabCover = null;
            }

            var cover = new System.Windows.Controls.Image
            {
                Source = snapshot,
                Stretch = exact ? Stretch.Fill : Stretch.UniformToFill,
                IsHitTestVisible = false
            };
            Panel.SetZIndex(cover, 1000);
            ViewContainer.Children.Add(cover);
            _tabCover = cover;

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            fade.Completed += (_, _) =>
            {
                if (!ReferenceEquals(_tabCover, cover)) return;
                ViewContainer.Children.Remove(cover);
                _tabCover = null;
            };
            cover.BeginAnimation(UIElement.OpacityProperty, fade);
            LogService.Write("TABANIM", "Dissolve started, container=" + ViewContainer.ActualWidth + "x" + ViewContainer.ActualHeight);
        }
        catch (Exception ex)
        {
            LogService.Write("TABANIM", "Dissolve failed: " + ex.Message);
        }
    }

    private ImageSource? RenderContainerSnapshot()
    {
        try
        {
            double w = ViewContainer.ActualWidth;
            double h = ViewContainer.ActualHeight;
            if (w < 2 || h < 2) return null;
            var presentation = PresentationSource.FromVisual(ViewContainer);
            double scaleX = presentation?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = presentation?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            const double quality = 0.5;
            int pixelW = Math.Max(1, (int)Math.Round(w * scaleX * quality));
            int pixelH = Math.Max(1, (int)Math.Round(h * scaleY * quality));
            var target = new System.Windows.Media.Imaging.RenderTargetBitmap(
                pixelW, pixelH, 96 * scaleX * quality, 96 * scaleY * quality, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(
                    new VisualBrush(ViewContainer)
                    {
                        Stretch = Stretch.None,
                        AlignmentX = AlignmentX.Left,
                        AlignmentY = AlignmentY.Top
                    },
                    null,
                    new Rect(0, 0, w, h));
            }
            target.Render(visual);
            target.Freeze();
            return target;
        }
        catch (Exception ex)
        {
            LogService.Write("TABANIM", "Container snapshot failed: " + ex.Message);
            return null;
        }
    }

    private ImageSource? TakeOutgoingSnapshot()
    {
        var view = _activeTabView;
        if (view == null) return null;
        if (view.IsHomeActive) return RenderContainerSnapshot();
        var tab = _tabViews.FirstOrDefault(kv => ReferenceEquals(kv.Value, view)).Key;
        return tab?.Thumbnail;
    }

    private void ActivateTabCoreInner(TabViewModel selectedTab)
    {
        if (!_tabViews.ContainsKey(selectedTab)) return;

        if (_activeTabView != null && !_splitActive && _fullscreenTab == null && !ReferenceEquals(_activeTabView, _tabViews[selectedTab]))
            if (!IsActive) { }
            else if (_tabViews[selectedTab].IsHomeActive) { }
            else { }

        if (_fullscreenTab != null && !ReferenceEquals(_fullscreenTab, selectedTab))
        {
            var fsView = _tabViews.TryGetValue(_fullscreenTab, out var fv) ? fv : null;
            _fullscreenTab = null;
            ApplyFullscreenState(false);
            if (fsView != null) _ = ExitTabFullscreenAsync(fsView);
        }

        if (_activeTabView != null && _activeTabView.IsHomeActive)
        {
            var leavingTab = _tabViews.FirstOrDefault(kv => ReferenceEquals(kv.Value, _activeTabView)).Key;
            if (leavingTab != null)
            {
                ImageSource? leavingSnap = null;
                if (leavingSnap != null) leavingTab.Thumbnail = leavingSnap;
            }
        }
        if (_activeTabView != null && !SplitViewPrepareSwitch(selectedTab)) _activeTabView.Visibility = Visibility.Collapsed;

        _headerWallpaperGlassRefresh?.Invoke();
        _headerHomeBlurBleedRefresh?.Invoke();
        _sidebarWallpaperGlassRefresh?.Invoke();
        _sidebarHomeBlurBleedRefresh?.Invoke();

        var activeView = _tabViews[selectedTab];
        activeView.Visibility = Visibility.Visible;
        _activeTabView = activeView;

        if (_isNativeHintsActive)
        {
            if (!_isNativeStickyMode)
            {
                HideNativeHints();
            }
            else
            {
                _ = Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(100);
                    if (_isNativeHintsActive && _isNativeStickyMode)
                    {
                        RenderNativeHints();
                        CurrentBrowser?.ToggleKeyboardNavigation(true);
                    }
                });
            }
        }

        _mruTabs.Remove(selectedTab);
        _mruTabs.Insert(0, selectedTab);
        selectedTab.LastActiveUtc = DateTime.UtcNow;
        selectedTab.ClickCount++;
        WakeTab(selectedTab);

        if (!string.IsNullOrEmpty(selectedTab.Language))
            TrySwitchKeyboardLayout(selectedTab.Language);

        if (activeView.IsHomeActive || activeView.MainWebView?.Source != null)
        {
            string tabUrl = activeView.IsHomeActive ? Controls.BrowserView.HomeSentinel : activeView.MainWebView!.Source.ToString();
            OmniboxControl.SetText(tabUrl);
            MobileOmniboxControl.SetText(tabUrl);
            UpdateInstallButtonVisibility(tabUrl);
        }
        UpdateBackButtonVisibility();
    }



    public bool ReopenLastClosedTab()
    {
        if (_closedTabHistory.Count == 0) return false;
        var (url, _) = _closedTabHistory[^1];
        _closedTabHistory.RemoveAt(_closedTabHistory.Count - 1);
        CreateNewTab(url, activate: true);
        return true;
    }

    private void CloseTab(TabViewModel tabToClose)



    {



        if (_closingTabs.Contains(tabToClose)) return;
        SplitViewOnTabClosing(tabToClose);



        if (ListTabs.ItemContainerGenerator.ContainerFromItem(tabToClose) is ListBoxItem lbi)



        {



            var bb  = lbi.Template?.FindName("BaseBorder", lbi) as Border;



            var tb2 = lbi.Template?.FindName("TabBorder",  lbi) as Border;



            if (bb != null)



            {



                _closingTabs.Add(tabToClose);



                var anim = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(0.15))



                    { FillBehavior = FillBehavior.HoldEnd };



                anim.Completed += (_, _) => { _closingTabs.Remove(tabToClose); DoCloseTab(tabToClose); };



                bb.BeginAnimation(UIElement.OpacityProperty, anim);



                tb2?.BeginAnimation(UIElement.OpacityProperty, anim);



                return;



            }



        }



        if (ListOverflowTabs.ItemContainerGenerator.ContainerFromItem(tabToClose) is ListBoxItem olbi)



        {



            var tb = olbi.Template?.FindName("TabBorder", olbi) as Border;



            if (tb != null)



            {



                _closingTabs.Add(tabToClose);



                var anim = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(0.15))



                    { FillBehavior = FillBehavior.HoldEnd };



                anim.Completed += (_, _) => { _closingTabs.Remove(tabToClose); DoCloseTab(tabToClose); };



                tb.BeginAnimation(UIElement.OpacityProperty, anim);



                return;



            }



        }



        DoCloseTab(tabToClose);



    }



    private void DoCloseTab(TabViewModel tabToClose)
    {
        if (tabToClose.IsPinned && !string.IsNullOrEmpty(tabToClose.Url))
        {
            SettingsService.Current.PermanentPinnedTabUrls.Remove(tabToClose.Url);
            SettingsService.Save();
        }

        // Track for Reopen Last Closed Tab (Ctrl+Shift+T / header context menu)



        string _ctUrl = tabToClose.Url ?? "";



        if (!string.IsNullOrEmpty(_ctUrl) && !_ctUrl.StartsWith("about:"))



        {



            _closedTabHistory.Add((_ctUrl, tabToClose.Title ?? "Closed Tab"));



            if (_closedTabHistory.Count > MaxClosedTabHistory)



                _closedTabHistory.RemoveAt(0);



        }



        if (ReferenceEquals(_fullscreenTab, tabToClose))



        {



            _fullscreenTab = null;



            ApplyFullscreenState(false);



        }



        if (_multiSelectedTabs.Remove(tabToClose))



            tabToClose.IsMultiSelected = false;



        if (!_splitActive && (ListTabs.SelectedItem == tabToClose || ListOverflowTabs.SelectedItem == tabToClose))
            TabTransition.Cancel();

        int  indexToRemove = _allTabs.IndexOf(tabToClose);



        bool wasSelected   = ListTabs.SelectedItem == tabToClose



                          || ListOverflowTabs.SelectedItem == tabToClose;



        _allTabs.Remove(tabToClose);



        _mruTabs.Remove(tabToClose);



        if (_isNarrowMode) RefreshCompactBadge();



        if (_tabViews.TryGetValue(tabToClose, out var view))



        {



            ViewContainer.Children.Remove(view);



            view.Teardown();



            _tabViews.Remove(tabToClose);



        }



        tabToClose.Dispose();



        ReflowTabs();



        GC.Collect(2, GCCollectionMode.Optimized, false);



        if (_allTabs.Count == 0)



        {



            CreateNewTab();



        }



        else if (wasSelected)



        {



            int newIndex = Math.Clamp(indexToRemove - 1, 0, _allTabs.Count - 1);



            var newSelected = _allTabs[newIndex];



            if      (Tabs.Contains(newSelected))         ListTabs.SelectedItem         = newSelected;



            else if (OverflowTabs.Contains(newSelected)) ListOverflowTabs.SelectedItem = newSelected;



        }



        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ResetPrimaryScrollToStart);



    }



    private void BtnTabDlPause_Click(object sender, RoutedEventArgs e)



    {



        if (sender is FrameworkElement fe && fe.DataContext is TabViewModel tab



            && _tabViews.TryGetValue(tab, out var browser))



        {



            browser.ToggleDownloadPause();



            if (fe.Parent is StackPanel sp)



                foreach (var child in sp.Children.OfType<Button>())



                    if (child.Tag?.ToString() == "DlPause")



                        child.Content = browser.IsDownloadPaused ? "▶" : "⏸";



        }



        e.Handled = true;



    }



    private void BtnTabDlCancel_Click(object sender, RoutedEventArgs e)



    {



        if (sender is FrameworkElement fe && fe.DataContext is TabViewModel tab



            && _tabViews.TryGetValue(tab, out var browser))



            browser.CancelCurrentDownload();



        e.Handled = true;



    }



    private void BtnCloseTab_Click(object sender, RoutedEventArgs e)



    {



        if (sender is Button btn && btn.DataContext is TabViewModel tabToClose)



        {



            CloseTab(tabToClose);



        }



    }



    private void BtnNewTab_Click(object sender, RoutedEventArgs e) => CreateNewTab();



    private void ApplyLayoutState()



    {



        if (_isWebAppMode)



        {



            HeaderContainer.Height = 0; RowHeader.Height = new GridLength(0);



            SidebarContainer.Width = 0; ColSidebar.Width = new GridLength(0);



            SensorTop.Visibility = Visibility.Collapsed;



            SensorPillLeft.Visibility = Visibility.Collapsed;



            SensorRight.Visibility = Visibility.Collapsed;



            // Re-enable sensor top as a thin invisible strip for bar reveal



            SensorTop.Visibility = Visibility.Visible;



            WebAppBar.Visibility = Visibility.Visible;



            return;



        }



        WebAppBar.Visibility = Visibility.Collapsed;



        if (SettingsService.Current.AutoHideHeader) { HeaderContainer.Height = 0; RowHeader.Height = GridLength.Auto; }



        else { HeaderContainer.Height = 60; RowHeader.Height = GridLength.Auto; }



        if (SettingsService.Current.AutoHideSidebar)



        {



            // Auto-hide: sidebar starts fully collapsed. It MUST stay in Column 1 (not Column 0).



            // Reason: WebView2 is a Win32 HWND and always paints above every WPF visual



            // regardless of Panel.ZIndex — the column-0 overlay approach is invisible because



            // the HWND covers it. When the sidebar opens, ColSidebar expands to Auto and the



            // * column (ViewContainer) gives way — which is the only approach that works.



            SidebarContainer.Width = 0;



            ColSidebar.Width = new GridLength(0);



            Grid.SetColumn(SidebarContainer, 1);



            Grid.SetColumnSpan(SidebarContainer, 1);



            SidebarContainer.HorizontalAlignment = HorizontalAlignment.Stretch;



            Panel.SetZIndex(SidebarContainer, 0);
            RightSidebar?.SetMiniMode(SettingsService.Current.SidebarMiniMode);



        }



        else



        {



            SidebarContainer.Width = GetTargetSidebarWidth();



            ColSidebar.Width = GridLength.Auto;



            Grid.SetColumn(SidebarContainer, 1);



            Grid.SetColumnSpan(SidebarContainer, 1);



            SidebarContainer.HorizontalAlignment = HorizontalAlignment.Stretch;



            Panel.SetZIndex(SidebarContainer, 0);



        }



    }



    private double GetTargetSidebarWidth()
    {
        if (SettingsService.Current.SidebarMiniMode)
            return SidebarMiniWidth;

        return ActualWidth > 100 && ActualWidth < 960
            ? Math.Clamp(Math.Round(ActualWidth * 0.34), 236, 320)
            : 320;
    }



    // ── WebApp bar helpers ────────────────────────────────────────────────────



    private readonly Dictionary<string, List<(string Url, string Title)>> _navHistories = new();



    private readonly Dictionary<string, int> _navHistoryIndex = new();



    private bool IsCursorInWebAppBarZone()



    {



        var p = Mouse.GetPosition(this);



        return p.X >= ActualWidth * 0.75 && p.X <= ActualWidth;



    }



    private void ShowWebAppBar(string source = "unknown")



    {



        LogService.Debug("webappbar", () => $"ShowWebAppBar source={source} opacity={WebAppBar.Opacity:F2} hitTest={WebAppBar.IsHitTestVisible} cursorX={Mouse.GetPosition(this).X:F0}");



        if (WebAppBar.Opacity < 0.5)



            LogService.Write("WEBAPPBAR", $"MainWindow bar shown via {source} cursorX={Mouse.GetPosition(this).X:F0} width={ActualWidth:F0}");



        _webAppBarTimer.Stop();



        WebAppBar.IsHitTestVisible = true;



        FadeWebAppBar(true);



        _webAppBarTimer.Start();



    }



    private void FadeWebAppBar(bool fadeIn)



    {



        var anim = new System.Windows.Media.Animation.DoubleAnimation



        {



            To       = fadeIn ? 1.0 : 0.0,



            Duration = TimeSpan.FromMilliseconds(fadeIn ? 150 : 400),



            FillBehavior = System.Windows.Media.Animation.FillBehavior.HoldEnd,



        };



        if (!fadeIn)



            anim.Completed += (s, e) => WebAppBar.IsHitTestVisible = false;



        LogService.Debug("webappbar", () => $"FadeWebAppBar fadeIn={fadeIn} from={WebAppBar.Opacity:F2} webAppMode={_isWebAppMode}");



        WebAppBar.BeginAnimation(UIElement.OpacityProperty, anim);



    }



    private void BtnWebAppMin_Click(object sender, RoutedEventArgs e)



        => WindowState = WindowState.Minimized;



    private void BtnWebAppMax_Click(object sender, RoutedEventArgs e)



        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;



    private void BtnWebAppClose_Click(object sender, RoutedEventArgs e)



        => Close();



    private void ToggleHeader(bool isOpen)
    {
        _isHeaderOpen = isOpen;
        _headerTimer.Stop();



        var storyboardName = isOpen ? "Anim_HeaderOpen" : "Anim_HeaderClose";



        if (isOpen)



        {



            RowHeader.Height = GridLength.Auto;



            if (DynamicIslandPopup != null) DynamicIslandPopup.IsOpen = false;



        }



        var sb = this.FindResource(storyboardName) as System.Windows.Media.Animation.Storyboard;



        if (sb != null)



        {



            if (!isOpen)



            {



                void OnHeaderCloseCompleted(object? sender, EventArgs e)



                {



                    sb.Completed -= OnHeaderCloseCompleted;



                    UpdateDynamicIslandVisibility();



                }



                sb.Completed += OnHeaderCloseCompleted;



            }



            sb.Begin();



        }



        if (!isOpen)
        {
            ExpandDynamicIsland(false);
            UpdateDynamicIslandVisibility();
        }



        if (isOpen)



        {



            HeaderContainer.MouseLeave -= HeaderContainer_MouseLeave;



            HeaderContainer.MouseLeave += HeaderContainer_MouseLeave;



        }



        else



        {



            HeaderContainer.MouseLeave -= HeaderContainer_MouseLeave;



        }



    }



    private void HeaderContainer_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)



    {



        bool shouldHide = SettingsService.Current.AutoHideHeader || _isFullscreen;



        if (shouldHide && !_isHeaderLockedOpen) _headerHideTimer.Start();



    }



    private bool _sidebarEdgeHold;

    private bool IsInWindowRightEdge(Point clientPt)
        => clientPt.X >= ActualWidth - 8 && clientPt.X <= ActualWidth + 8 && clientPt.Y >= 0 && clientPt.Y <= ActualHeight;

    private bool IsSidebarOpen()
    {
        if (SidebarContainer == null) return false;
        if (SidebarContainer.Width <= 10) return false;
        if (SidebarSlideTransform != null && SidebarSlideTransform.X > 50) return false;
        return true;
    }

    private bool ShouldKeepSidebarForManager()
    {
        if (!Services.FullscreenGlassHelper.HasOpenMenu) return false;
        double sidebarW = GetVisibleSidebarWidth();
        if (sidebarW <= 0) return false;
        return ActualWidth - sidebarW >= Services.FullscreenGlassHelper.MinWindowWidth;
    }

    private void HideSidebarAfterManagerClosed()
    {
        if (Services.FullscreenGlassHelper.HasOpenMenu) return;
        if (SidebarContainer == null || SidebarContainer.IsMouseOver) return;
        if (RightSidebar != null && RightSidebar.IsAnyPopupOpen) return;
        bool shouldHide = SettingsService.Current.AutoHideSidebar && !_isSidebarLocked;
        if (shouldHide && IsSidebarOpen()) ToggleSidebar(false);
    }

    private bool _widenArrowHooked;
    private bool _widenArrowOpen;
    private static readonly System.Windows.Media.Geometry WidenArrowClosedGeometry = System.Windows.Media.Geometry.Parse("M 8,2 L 2,8 L 8,14");
    private static readonly System.Windows.Media.Geometry WidenArrowOpenGeometry = System.Windows.Media.Geometry.Parse("M 2,2 L 8,8 L 2,14");

    private void BtnWidenToMenu_Loaded(object sender, RoutedEventArgs e)
    {
        if (_widenArrowHooked) return;
        _widenArrowHooked = true;
        Services.FullscreenGlassHelper.MenuStateChanged += open => Dispatcher.BeginInvoke(new Action(() =>
        {
            SetWidenArrowState(open);
            if (!open) HideSidebarAfterManagerClosed();
        }));
    }

    private void SetWidenArrowState(bool open)
    {
        if (BtnWidenToMenu == null) return;
        if (_widenArrowOpen == open) return;
        BtnWidenToMenu.ApplyTemplate();
        if (BtnWidenToMenu.Template.FindName("ArrowPath", BtnWidenToMenu) is not System.Windows.Shapes.Path arrow) return;
        _widenArrowOpen = open;

        var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(arrow.Opacity, 0, TimeSpan.FromMilliseconds(110))
        {
            FillBehavior = System.Windows.Media.Animation.FillBehavior.HoldEnd
        };
        fadeOut.Completed += (_, _) =>
        {
            arrow.Data = _widenArrowOpen ? WidenArrowOpenGeometry : WidenArrowClosedGeometry;
            var fadeIn = new System.Windows.Media.Animation.DoubleAnimation(0, 0.92, TimeSpan.FromMilliseconds(170))
            {
                FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
            };
            arrow.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        };
        arrow.BeginAnimation(UIElement.OpacityProperty, fadeOut);
    }

    private void BtnWidenToMenu_Click(object sender, RoutedEventArgs e)
    {
        RightSidebar?.OpenActiveTabFullMenu();
    }

    private void BtnWidenToMenu_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (BtnWidenToMenu != null && RightSidebar != null)
            BtnWidenToMenu.ToolTip = RightSidebar.GetWidenTooltip();
    }

    private EventHandler? _sidebarRenderHandler;
    private IntPtr _clippedWebViewHwnd = IntPtr.Zero;

    private IntPtr GetActiveWebViewHwnd()
    {
        if (IsHomeActive()) return IntPtr.Zero;
        return CurrentBrowser?.MainWebView?.Handle ?? IntPtr.Zero;
    }

    private void ApplyWebViewRightClip(IntPtr hwnd, double visibleWidthDip, double heightDip)
    {
        if (hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int wPx = (int)Math.Round(Math.Max(0, visibleWidthDip) * dpi.DpiScaleX);
        int hPx = (int)Math.Round(Math.Max(0, heightDip) * dpi.DpiScaleY);
        IntPtr rgn = CreateRectRgn(0, 0, wPx, hPx);
        if (SetWindowRgn(hwnd, rgn, true) == 0 && rgn != IntPtr.Zero)
            DeleteObject(rgn);
        _clippedWebViewHwnd = hwnd;
    }

    private void ClearWebViewRightClip()
    {
        if (_clippedWebViewHwnd != IntPtr.Zero)
        {
            try { SetWindowRgn(_clippedWebViewHwnd, IntPtr.Zero, true); } catch { }
            _clippedWebViewHwnd = IntPtr.Zero;
        }
    }

    private void ToggleSidebar(bool isOpen)
    {
        if (_sidebarRenderHandler != null)
        {
            CompositionTarget.Rendering -= _sidebarRenderHandler;
            _sidebarRenderHandler = null;
        }

        bool wasOpen = SidebarContainer.ActualWidth > 1.0;
        bool isHome = IsHomeActive();
        bool useOverlay = isHome && SettingsService.Current.HomeSidebarFloatingOverlay;
        if (isOpen)
        {
            RightSidebar?.SetMiniMode(SettingsService.Current.SidebarMiniMode);
        }
        if (BtnWidenToMenu != null)
        {
            BtnWidenToMenu.Visibility = SettingsService.Current.SidebarMiniMode ? Visibility.Collapsed : Visibility.Visible;
        }
        double contentW = GetTargetSidebarWidth();

        LogService.Debug("sidebar", () => $"Toggle isOpen={isOpen} actualW={ActualWidth:F0} targetW={(isOpen ? contentW : 0):F0} contentW={contentW:F0} overlay={useOverlay}");
        if (RightSidebar != null) RightSidebar.Width = contentW;
        if (SidebarSlideHost != null) SidebarSlideHost.Width = contentW;

        IsSidebarAnimating = true;
        int generation = ++_sidebarToggleGeneration;

        // Determine starting X before switching to temporary overlay slide
        double fromX;
        if (wasOpen && SidebarSlideTransform != null && Grid.GetColumnSpan(SidebarContainer) == 2)
            fromX = SidebarSlideTransform.X;
        else
            fromX = isOpen ? contentW : 0.0;
        double toX = isOpen ? 0.0 : contentW;

        // Place SidebarContainer in overlay mode during the slide so Chromium never resizes per frame
        double viewFullW = ViewContainer.ActualWidth + (ColSidebar.ActualWidth > 0 ? ColSidebar.ActualWidth : 0);
        if (viewFullW <= 0) viewFullW = ActualWidth;
        double viewFullH = Math.Max(ViewContainer.ActualHeight, ActualHeight);

        Grid.SetColumn(SidebarContainer, 0);
        Grid.SetColumnSpan(SidebarContainer, 2);
        SidebarContainer.HorizontalAlignment = HorizontalAlignment.Right;
        Panel.SetZIndex(SidebarContainer, 100);
        SidebarContainer.BeginAnimation(FrameworkElement.WidthProperty, null);
        SidebarContainer.Width = contentW;
        SidebarContainer.ClipToBounds = true;
        if (SidebarSlideHost != null) SidebarSlideHost.HorizontalAlignment = HorizontalAlignment.Right;

        IntPtr webHwnd = useOverlay ? IntPtr.Zero : GetActiveWebViewHwnd();
        if (!isOpen && !useOverlay)
        {
            // Closing on a web page: clip WebView2 to the currently visible width BEFORE resetting ColSidebar to 0,
            // so the single Chromium resize happens hidden behind the sidebar with zero flicker.
            double visibleSidebarW = Math.Max(0, contentW - fromX);
            if (webHwnd != IntPtr.Zero)
                ApplyWebViewRightClip(webHwnd, Math.Max(0, viewFullW - visibleSidebarW), viewFullH);
            ColSidebar.Width = new GridLength(0);
        }
        else if (useOverlay)
        {
            ColSidebar.Width = new GridLength(0);
        }

        if (SidebarSlideTransform != null)
        {
            SidebarSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            SidebarSlideTransform.X = fromX;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            const double durationMs = 220.0;

            _sidebarRenderHandler = (_, _) =>
            {
                if (generation != _sidebarToggleGeneration)
                {
                    if (_sidebarRenderHandler != null)
                    {
                        CompositionTarget.Rendering -= _sidebarRenderHandler;
                        _sidebarRenderHandler = null;
                    }
                    return;
                }

                double p = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / durationMs);
                double ease = 1.0 - Math.Pow(1.0 - p, 3.0);
                double x = fromX + (toX - fromX) * ease;
                SidebarSlideTransform.X = x;

                if (webHwnd != IntPtr.Zero)
                {
                    double visibleSidebarW = Math.Max(0, contentW - x);
                    ApplyWebViewRightClip(webHwnd, Math.Max(0, viewFullW - visibleSidebarW), viewFullH);
                }

                if (p >= 1.0)
                {
                    if (_sidebarRenderHandler != null)
                    {
                        CompositionTarget.Rendering -= _sidebarRenderHandler;
                        _sidebarRenderHandler = null;
                    }
                    IsSidebarAnimating = false;

                    if (useOverlay)
                    {
                        ClearWebViewRightClip();
                        SidebarSlideTransform.X = toX;
                        if (!isOpen) SidebarContainer.Width = 0;
                        try { CurrentBrowser?.NativeHomePage?.OnSidebarAnimationCompleted(); } catch { }
                        _sidebarWallpaperGlassRefresh?.Invoke();
                    }
                    else
                    {
                        Grid.SetColumn(SidebarContainer, 1);
                        Grid.SetColumnSpan(SidebarContainer, 1);
                        SidebarContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
                        Panel.SetZIndex(SidebarContainer, 0);
                        SidebarSlideTransform.X = 0;
                        if (isOpen)
                        {
                            ColSidebar.Width = new GridLength(contentW);
                            SidebarContainer.Width = contentW;
                            if (SidebarSlideHost != null)
                            {
                                SidebarSlideHost.Width = contentW;
                                SidebarSlideHost.HorizontalAlignment = HorizontalAlignment.Right;
                            }
                        }
                        else
                        {
                            ColSidebar.Width = new GridLength(0);
                            SidebarContainer.Width = 0;
                        }

                        // Keep SetWindowRgn for 1 render frame so the WebView2 resize settles behind the sidebar
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (generation == _sidebarToggleGeneration)
                                ClearWebViewRightClip();
                        }), System.Windows.Threading.DispatcherPriority.Render);
                    }
                }
            };

            CompositionTarget.Rendering += _sidebarRenderHandler;
        }
        else
        {
            IsSidebarAnimating = false;
            ClearWebViewRightClip();
            SidebarContainer.Width = isOpen ? contentW : 0.0;
            try { CurrentBrowser?.NativeHomePage?.OnSidebarAnimationCompleted(); } catch { }
        }
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e)



    {



        CurrentBrowser?.GoBackOrHome();



    }



    private void BtnForward_Click(object sender, RoutedEventArgs e)



    {



        NavigateForward();



    }



    private void NavigateForward()



    {



        var browser = CurrentBrowser;



        if (browser == null) return;



        if (!browser.GoForwardOrSite()) return;



        string? src = browser.MainWebView?.Source?.ToString();



        string? ttl = browser.MainWebView?.CoreWebView2?.DocumentTitle;



        var tab = GetCurrentTabViewModel();



        if (tab != null)



        {



            if (!string.IsNullOrEmpty(src)) tab.Url = src;



            if (!tab.HasCustomTitle && !string.IsNullOrEmpty(ttl)) { tab.Title = ttl; ScheduleReflow(); }



        }



        if (!string.IsNullOrEmpty(src))



        {



            OmniboxControl.SetText(src);



            MobileOmniboxControl.SetText(src);



            UpdateInstallButtonVisibility(src);



        }



        UpdateBackButtonVisibility();



    }



    private void BtnBack_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)



    {



        e.Handled = true;



        ShowNavHistoryMenu(sender as UIElement, isBack: true);



    }



    private void BtnForward_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)



    {



        e.Handled = true;



        ShowNavHistoryMenu(sender as UIElement, isBack: false);



    }



    



    private void ShowNavHistoryMenu(UIElement? anchor, bool isBack)



    {



        // CoreWebView2 does not expose a BackForwardList API.



        // Right-click nav history requires manual history tracking — not yet implemented.



    }



    private async void BtnReload_Click(object sender, RoutedEventArgs e)



    {



        var browser = CurrentBrowser;



        if (browser == null) return;



        try



        {



            CoreWebView2? core = null;



        try { core = browser.MainWebView?.CoreWebView2; } catch { }



        if (core != null)



        {



            browser.MainWebView!.Reload();



        }



        else



        {



            string url = GetCurrentTabViewModel()?.Url ?? string.Empty;



            if (string.IsNullOrEmpty(url) || url == "about:blank")



                url = SettingsService.Current.HomePage;



            await Task.Delay(400);



            await browser.MainWebView!.EnsureCoreWebView2Async(Core.HorizonEnvironment.Instance);



            browser.Navigate(url);



        }



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "BtnReload recovery");



        }



    }



    private void HeaderContainer_RightClick(object sender, MouseButtonEventArgs e)



    {



        // Only fire on the bare header background — tabs have their own XAML ContextMenu.



        // Walk the visual tree from the click source; if we're inside a ListBoxItem, it's a tab.



        var src = e.OriginalSource as DependencyObject;



        while (src != null)



        {



            if (src is System.Windows.Controls.ListBoxItem) return;



            src = System.Windows.Media.VisualTreeHelper.GetParent(src);



        }



        e.Handled = true;



        var cm = new ContextMenu { StaysOpen = false, Style = FindResource("HeaderContextMenuStyle") as Style };



        // ── Reopen Last Closed Tab ───────────────────────────────────────────



        bool hasHistory  = _closedTabHistory.Count > 0;



        string rawTitle  = hasHistory ? _closedTabHistory[^1].Title : "";



        string shortTitle = rawTitle.Length > 30 ? rawTitle[..30] + "…" : rawTitle;



        var miReopen = new MenuItem



        {



            Header           = hasHistory ? $"↩  Reopen \"{shortTitle}\"" : "↩  Reopen Last Closed Tab",



            IsEnabled        = hasHistory,



            InputGestureText = "Ctrl+Shift+T"



        };



        miReopen.Click += (_, _) =>



        {



            if (_closedTabHistory.Count > 0)



            {



                var (url, _) = _closedTabHistory[^1];



                _closedTabHistory.RemoveAt(_closedTabHistory.Count - 1);



                CreateNewTab(url);



            }



        };



        cm.Items.Add(miReopen);



        cm.Items.Add(new Separator());



        // ── Developer Tools ──────────────────────────────────────────────────



        var miDevTools = new MenuItem { Header = "🔧  Developer Tools", InputGestureText = "F12" };



        miDevTools.Click += (_, _) =>



            CurrentBrowser?.MainWebView?.CoreWebView2?.OpenDevToolsWindow();



        cm.Items.Add(miDevTools);



        // ── Browser Task Manager ─────────────────────────────────────────────



        var miTaskMgr = new MenuItem { Header = "📊  Browser Task Manager", InputGestureText = "Shift+Esc" };



        miTaskMgr.Click += (_, _) =>



            CurrentBrowser?.MainWebView?.CoreWebView2?.OpenTaskManagerWindow();



        cm.Items.Add(miTaskMgr);



        // ── Downloads Manager ────────────────────────────────────────────────



        var miDownloads = new MenuItem { Header = "⬇  Downloads Manager" };



        miDownloads.Click += (_, _) =>



            OpenDownloadsManager();



        cm.Items.Add(miDownloads);



        // ── View Page Source ─────────────────────────────────────────────────



        var miSource = new MenuItem { Header = "📄  View Page Source" };



        miSource.Click += (_, _) =>



        {



            string srcUrl = CurrentBrowser?.MainWebView?.Source?.ToString() ?? "";



            if (!string.IsNullOrEmpty(srcUrl) && !srcUrl.StartsWith("view-source:"))



                CreateNewTab("view-source:" + srcUrl);



        };



        cm.Items.Add(miSource);



        // ── Share Page ───────────────────────────────────────────────────────



        var miShare = new MenuItem { Header = "📤  Share Page" };



        miShare.Click += (_, _) => Dispatcher.InvokeAsync(



            () => BtnShare_Click(miShare, new RoutedEventArgs()),



            System.Windows.Threading.DispatcherPriority.ContextIdle);



        cm.Items.Add(miShare);



        var miInstallApp = new MenuItem { Header = "📱  Install as Web App", IsEnabled = _canInstallWebApp };



        miInstallApp.Click += (_, _) => Dispatcher.InvokeAsync(



            () => BtnInstallWebApp_Click(miInstallApp, new RoutedEventArgs()),



            System.Windows.Threading.DispatcherPriority.ContextIdle);



        cm.Items.Add(miInstallApp);



        cm.Items.Add(new Separator());



        // ── Zoom sub-menu ────────────────────────────────────────────────────



        double curZoom   = CurrentBrowser?.MainWebView?.ZoomFactor ?? 1.0;



        var miZoomParent = new MenuItem { Header = $"🔍  Zoom  ({(int)(curZoom * 100)}%)" };



        var miZoomIn = new MenuItem { Header = "Zoom In  (+10%)", InputGestureText = "Ctrl++" };



        miZoomIn.Click += (_, _) =>



        {



            if (CurrentBrowser?.MainWebView is { } wv)



                wv.ZoomFactor = Math.Min(5.0, wv.ZoomFactor + 0.10);



        };



        var miZoomOut = new MenuItem { Header = "Zoom Out  (−10%)", InputGestureText = "Ctrl+−" };



        miZoomOut.Click += (_, _) =>



        {



            if (CurrentBrowser?.MainWebView is { } wv)



                wv.ZoomFactor = Math.Max(0.25, wv.ZoomFactor - 0.10);



        };



        var miZoomReset = new MenuItem { Header = "Reset Zoom  (100%)", InputGestureText = "Ctrl+0" };



        miZoomReset.Click += (_, _) =>



        {



            if (CurrentBrowser?.MainWebView is { } wv)



                wv.ZoomFactor = 1.0;



        };



        miZoomParent.Items.Add(miZoomIn);



        miZoomParent.Items.Add(miZoomOut);



        miZoomParent.Items.Add(new Separator());



        miZoomParent.Items.Add(miZoomReset);



        cm.Items.Add(miZoomParent);



        cm.Placement       = System.Windows.Controls.Primitives.PlacementMode.MousePoint;



        cm.PlacementTarget = sender as UIElement;



        cm.IsOpen          = true;



    }



    private void BtnShare_Click(object sender, RoutedEventArgs e)
    {
        Rect? anchorRect = null;
        if (sender is FrameworkElement fe && fe.IsLoaded)
        {
            try
            {
                Point p = fe.PointToScreen(new Point(0, 0));
                double scaleX = 1.0, scaleY = 1.0;
                var src = PresentationSource.FromVisual(fe);
                if (src?.CompositionTarget != null)
                {
                    scaleX = src.CompositionTarget.TransformToDevice.M11;
                    scaleY = src.CompositionTarget.TransformToDevice.M22;
                }
                anchorRect = new Rect(p.X, p.Y, fe.ActualWidth * scaleX, fe.ActualHeight * scaleY);
            }
            catch { }
        }
        ShowSystemShare(anchorScreenRect: anchorRect);
    }

    private void OnShareDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        try
        {
            var request = args.Request;
            string? title = _pendingShareTitle;
            if (string.IsNullOrWhiteSpace(title))
            {
                title = CurrentBrowser?.MainWebView?.CoreWebView2?.DocumentTitle;
                if (string.IsNullOrWhiteSpace(title)) title = CurrentTab?.Title;
                if (string.IsNullOrWhiteSpace(title)) title = "Horizon Browser";
            }

            string? url = _pendingShareUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                url = CurrentBrowser?.MainWebView?.Source?.ToString();
            }

            request.Data.Properties.Title = title ?? "Horizon Browser";
            request.Data.Properties.Description = "Shared via Horizon";

            if (!string.IsNullOrWhiteSpace(url) &&
                Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                request.Data.SetWebLink(uri);
            }

            string text = !string.IsNullOrWhiteSpace(url) ? url : (title ?? "Horizon Browser");
            request.Data.SetText(text);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "OnShareDataRequested");
        }
    }



    private Views.SettingsWindow? _openSettingsWindow;

    public void OpenSettings(int tabIndex = 0)
    {
        if (_openSettingsWindow != null)
        {
            if (_openSettingsWindow.WindowState == WindowState.Minimized)
                _openSettingsWindow.WindowState = WindowState.Normal;
            try { _openSettingsWindow.TabsMain.SelectedIndex = tabIndex; } catch { }
            _openSettingsWindow.Activate();
            return;
        }

        var settingsWin = new Views.SettingsWindow();
        settingsWin.SettingsApplied += () =>
        {
            ApplyLayoutState();
            ThemeService.ApplyTheme(SettingsService.Current.Theme);
        };
        settingsWin.Closed += (_, _) => _openSettingsWindow = null;
        _openSettingsWindow = settingsWin;
        try { settingsWin.TabsMain.SelectedIndex = tabIndex; } catch { }
        settingsWin.Show();
    }

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_openSettingsWindow != null)
        {
            _openSettingsWindow.Close();
            return;
        }
        OpenSettings(0);
    }



    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)



    {



        if (IsSidebarOpen()) { _isSidebarLocked = false; ToggleSidebar(false); }



        else { _isSidebarLocked = true; ToggleSidebar(true); }



    }



    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;



    private void CloseOpenSettingsWindowIfAny() => _openSettingsWindow?.Close();



    private void BtnMaximize_Click(object sender, RoutedEventArgs e) => WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;



    private void BtnClose_Click(object sender, RoutedEventArgs e)



    {



        if (SettingsService.Current.BackgroundKeepAliveEnabled)
            this.Close(); // triggers Closing → intercepted by BackgroundKeepAliveService
        else
            Application.Current.Shutdown();



    }



    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    private void OnComponentDispatcherPreprocessMessage(ref System.Windows.Interop.MSG msg, ref bool handled)
    {
        if (handled) return;
        const int WM_KEYDOWN = 0x0100;
        if (msg.message != WM_KEYDOWN) return;

        // Only intercept when this MainWindow is the active foreground window
        // (works even when a WebView2 Win32 child HWND has keyboard focus, while
        // never interfering with child dialogs like CommandBar, Settings, or History).
        IntPtr mainHwnd = new WindowInteropHelper(this).Handle;
        if (mainHwnd == IntPtr.Zero || GetActiveWindow() != mainHwnd) return;

        bool ctrl = (GetKeyState(0x11) & 0x8000) != 0;   // VK_CONTROL
        bool alt  = (GetKeyState(0x12) & 0x8000) != 0;   // VK_MENU
        bool shift = (GetKeyState(0x10) & 0x8000) != 0;  // VK_SHIFT
        if (!ctrl || alt) return;

        int vk = msg.wParam.ToInt32();
        bool isRepeat = (msg.lParam.ToInt64() & 0x40000000) != 0;

        switch (vk)
        {
            case 0x54: // T -> Ctrl+T (Command Bar) or Ctrl+Shift+T (Reopen Closed Tab)
                if (isRepeat) { handled = true; return; }
                handled = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (shift) ReopenLastClosedTab();
                    else Horizon.Stealth.Views.CommandBarWindow.ShowCommandBar(this);
                }));
                return;

            case 0x48: // H -> Ctrl+H (History Manager)
                if (shift) return;
                if (isRepeat) { handled = true; return; }
                handled = true;
                Dispatcher.BeginInvoke(new Action(() =>
                    Horizon.Stealth.Views.HistoryManagerWindow.ShowSingleton(this)));
                return;

            case 0x4A: // J -> Ctrl+J (Downloads in Sidebar)
                if (shift) return;
                if (isRepeat) { handled = true; return; }
                handled = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (SidebarContainer == null || SidebarContainer.ActualWidth <= 10)
                            ToggleSidebar_Click(this, new RoutedEventArgs());
                        RightSidebar?.ShowDownloadsTab();
                    }
                    catch { }
                }));
                return;

            case 0x57: // W -> Ctrl+W (Close Tab)
                if (shift) return;
                if (isRepeat) { handled = true; return; }
                handled = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_multiSelectedTabs.Count > 1)
                    {
                        foreach (var t in _multiSelectedTabs.ToList()) CloseTab(t);
                    }
                    else
                    {
                        var current = GetCurrentTabViewModel();
                        if (current != null) CloseTab(current);
                    }
                }));
                return;

            case 0x09: // Tab -> Ctrl+Tab / Ctrl+Shift+Tab (Tab Switcher)
                handled = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_tabSwitcherWindow == null) OpenTabSwitcher();
                    StepTabSwitcher(shift ? -1 : +1);
                }));
                return;

            default:
                if (!shift && vk >= 0x31 && vk <= 0x39) // Ctrl+1..9
                {
                    if (isRepeat) { handled = true; return; }
                    int idx = vk - 0x31;
                    handled = true;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (idx >= 0 && idx < Tabs.Count)
                            ListTabs.SelectedItem = Tabs[idx];
                    }));
                }
                return;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)



    {



        bool ctrl  = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;



        bool alt   = (Keyboard.Modifiers & ModifierKeys.Alt)     == ModifierKeys.Alt;



        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift)   == ModifierKeys.Shift;



        if (HomePageView.OwnsDumpHotkey(e))
        {
            return;
        }

        if (e.Key == Key.Tab)
        {
            _lastTabPressTime = DateTime.UtcNow;
        }

        if (e.Key == Key.OemTilde || e.Key == Key.Oem3)
        {
            if (!OmniboxControl.IsKeyboardFocusWithin)
            {
                bool hasTab = Keyboard.IsKeyDown(Key.Tab) || 
                              (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ||
                              (DateTime.UtcNow - _lastTabPressTime).TotalMilliseconds < 1500;
                ToggleAllKeyboardNavigation(hasTab);
                e.Handled = true;
                return;
            }
        }

        if (_isNativeHintsActive)
        {
            if (e.Key == Key.Escape)
            {
                HideNativeHints();
                CurrentBrowser?.DismissKeyboardNavigation();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Back)
            {
                ProcessKeyboardNavKey("BACKSPACE");
                CurrentBrowser?.SendKeyboardNavKey("BACKSPACE");
                e.Handled = true;
                return;
            }

            string keyStr = e.Key.ToString().ToUpperInvariant();
            if (keyStr.Length == 1 && "SADFJKLEWCMPGH".Contains(keyStr))
            {
                ProcessKeyboardNavKey(keyStr);
                CurrentBrowser?.SendKeyboardNavKey(keyStr);
                e.Handled = true;
                return;
            }
        }

        if (CustomShortcutService.TryExecuteHotkey(e, this))
        {
            return;
        }

        if (ctrl && shift && e.Key == Key.F)
        {
            string? exHost = null;
            try
            {
                var exCore = CurrentBrowser?.MainWebView?.CoreWebView2;
                if (exCore != null) exHost = new Uri(exCore.Source).Host;
            }
            catch { }

            if (!string.IsNullOrEmpty(exHost))
            {
                _ = Dispatcher.InvokeAsync(async () =>
                {
                    bool nowExempt = await FingerprintProfile.ToggleAsync(exHost);
                    LogService.Write("FP", nowExempt ? $"Spoofing off for {exHost}" : $"Spoofing back on for {exHost}");
                    CurrentBrowser?.MainWebView?.Reload();
                });
            }
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.T && !shift)
        {
            Horizon.Stealth.Views.CommandBarWindow.ShowCommandBar(this);
            e.Handled = true;
            return;
        }

        if (ctrl && shift && e.Key == Key.T)
        {
            ReopenLastClosedTab();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.H)
        {
            Horizon.Stealth.Views.HistoryManagerWindow.ShowSingleton(this);
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.J)
        {
            try
            {
                if (SidebarContainer == null || SidebarContainer.ActualWidth <= 10)
                    ToggleSidebar_Click(this, new RoutedEventArgs());
                RightSidebar?.ShowDownloadsTab();
            }
            catch { }
            e.Handled = true;
            return;
        }



        if (ctrl && e.Key == Key.W)



        {



            // If multiple tabs are selected, close them all at once



            if (_multiSelectedTabs.Count > 1)



            {



                var toClose = _multiSelectedTabs.ToList();



                foreach (var t in toClose) CloseTab(t);



            }



            else



            {



                var current = GetCurrentTabViewModel();



                if (current != null) CloseTab(current);



            }



            e.Handled = true;



            return;



        }



        if ((ctrl && e.Key == Key.R) || e.Key == Key.F5)



        {



            CurrentBrowser?.MainWebView?.Reload();



            e.Handled = true;



            return;



        }



        if (alt && e.Key == Key.Left)



        {



            CurrentBrowser?.GoBackOrHome();



            e.Handled = true;



            return;



        }



        if (alt && e.Key == Key.Right)



        {



            NavigateForward();



            e.Handled = true;



            return;



        }



        // ── Tab Switcher: navigation delegated to TabSwitcherWindow ──────────



        if (_tabSwitcherWindow != null)



        {



            if (e.Key == Key.Escape)



            { CancelTabSwitcher(); e.Handled = true; return; }



            if (e.Key == Key.Return || e.Key == Key.Space)



            { CommitTabSwitcher(); e.Handled = true; return; }



            if (e.Key == Key.Right || e.Key == Key.Down)



            { StepTabSwitcher(+1); e.Handled = true; return; }



            if (e.Key == Key.Left  || e.Key == Key.Up)



            { StepTabSwitcher(-1); e.Handled = true; return; }



        }



        // ── Ctrl+Tab: open/step the switcher ─────────────────────────────────



        if (ctrl && e.Key == Key.Tab)



        {



            if (_tabSwitcherWindow == null) OpenTabSwitcher();



            StepTabSwitcher(shift ? -1 : +1);



            e.Handled = true;



            return;



        }



        // ── Ctrl+1-9: jump directly to tab by position ───────────────────────



        if (ctrl && e.Key >= Key.D1 && e.Key <= Key.D9)



        {



            int idx = e.Key - Key.D1; // 0-based



            if (idx < _allTabs.Count)



            {



                var t = _allTabs[idx];



                if (Tabs.Contains(t))              ListTabs.SelectedItem         = t;



                else if (OverflowTabs.Contains(t)) ListOverflowTabs.SelectedItem = t;



            }



            e.Handled = true;



            return;



        }



        }



    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)



    {



        // Fast path — fires when WPF owns focus. Poller in TabSwitcherWindow handles the fallback.



        if (_tabSwitcherWindow != null && !IsCtrlPhysicallyDown())



        {



            CommitTabSwitcher();



            e.Handled = true;



        }



    }



    private TabViewModel? GetCurrentTabViewModel()



    {



        if (ListTabs.SelectedItem is TabViewModel t1) return t1;



        if (ListOverflowTabs.SelectedItem is TabViewModel t2) return t2;

        if (_activeTabView != null)
        {
            foreach (var kv in _tabViews)
                if (ReferenceEquals(kv.Value, _activeTabView))
                    return kv.Key;
        }

        return null;



    }



    // ── Header ambient glow ──────────────────────────────────────────────────



    // A per-site color wash behind the header, blending a theme-neutral top



    // edge into the active tab's brand/palette color at the bottom edge.



    // Colors are driven entirely by TabViewModel.PaletteColors, which is



    // already populated generically for every page (BrowserView.xaml.cs's



    // meta/og:image extraction) and refined further for playing media



    // (RefreshMediaTabPaletteAsync / RefreshThumbnailPaletteAsync). This code



    // does not do any extraction itself — it only ever reads PaletteColors



    // and repaints. If colors ever look wrong, check the extraction paths



    // above, not this section.



    private LinearGradientBrush? _headerGlowBrush;



    private TabViewModel? _headerGlowSubscribedTab;



    private Action? _headerWallpaperGlassUnbind;



    private Action? _headerWallpaperGlassRefresh;



    private Action? _headerHomeBlurBleedUnbind;



    private Action? _headerHomeBlurBleedRefresh;



    private Action? _sidebarWallpaperGlassUnbind;



    private Action? _sidebarWallpaperGlassRefresh;



    // private Action? _sidebarHomeBlurBleedUnbind;



    private Action? _sidebarHomeBlurBleedRefresh;



    private void FadeReflowHeaderLeft(Action applyNewLayout)



    {



        var fadeOut = new DoubleAnimation



        {



            To = 0.0,



            Duration = new Duration(TimeSpan.FromMilliseconds(120)),



            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }



        };



        fadeOut.Completed += (_, _) =>



        {



            applyNewLayout();



            PnlHeaderNavButtons.UpdateLayout();



            var fadeIn = new DoubleAnimation



            {



                To = 1.0,



                Duration = new Duration(TimeSpan.FromMilliseconds(220)),



                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }



            };



            PnlHeaderNavButtons.BeginAnimation(UIElement.OpacityProperty, fadeIn);



        };



        PnlHeaderNavButtons.BeginAnimation(UIElement.OpacityProperty, fadeOut);



    }



    private void UpdateBackButtonVisibility()



    {



        if (BtnBack == null || PnlHeaderNavButtons == null) return;



        bool canGoBack = CurrentBrowser?.MainWebView?.CanGoBack == true || CurrentBrowser?.CanGoBackToHome == true;



        bool currentlyVisible = BtnBack.Visibility == Visibility.Visible;



        if (canGoBack == currentlyVisible) return;



        FadeReflowHeaderLeft(() =>



        {



            BtnBack.Visibility = canGoBack ? Visibility.Visible : Visibility.Collapsed;



        });



    }



    private ImageBrush? _headerOwnBlurBrush;



    private ImageBrush? _headerSidebarStripBrush;



    private LinearGradientBrush? _headerWallpaperBWBrush;



    private const double HeaderWallpaperBWFadeFraction = 0.32;



    // Single source of truth for "is the homepage currently showing", driven by



    // BrowserView.IsHomeActive/HomeStateChanged — NOT by any geometry/overlap



    // calculation. This is the same signal used for the header's non-homepage



    // ambient glow, so the two states can never disagree or flicker independently.



    private bool IsHomeActive() => CurrentBrowser?.IsHomeActive == true;

    private Brush? _bannerStripBackground;

    private void ApplyBannerHomeMode(bool home)
    {
        HomeGlassService.BannerHomeMode = home;
        BannerStrip.HorizontalAlignment = HorizontalAlignment.Stretch;
        RestoreBanner.HorizontalAlignment = HorizontalAlignment.Center;
        OverlaySingleImage.HorizontalAlignment = HorizontalAlignment.Center;
        if (home)
        {
            if (!ReferenceEquals(BannerStrip.Background, Brushes.Transparent)) _bannerStripBackground = BannerStrip.Background;
            BannerStrip.Background = Brushes.Transparent;
            Grid.SetRow(BannerStrip, 3);
            BannerStrip.VerticalAlignment = VerticalAlignment.Top;
            Panel.SetZIndex(BannerStrip, 60);
        }
        else
        {
            if (_bannerStripBackground != null) BannerStrip.Background = _bannerStripBackground;
            Grid.SetRow(BannerStrip, 2);
            BannerStrip.VerticalAlignment = VerticalAlignment.Stretch;
            Panel.SetZIndex(BannerStrip, 0);
        }
    }



    private void EnsureHeaderWallpaperBWBrush()



    {



        if (_headerWallpaperBWBrush != null) return;



        _headerWallpaperBWBrush = new LinearGradientBrush



        {



            StartPoint = new Point(0, 0.5),



            EndPoint = new Point(1, 0.5)



        };



        _headerWallpaperBWBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));



        _headerWallpaperBWBrush.GradientStops.Add(new GradientStop(Colors.Transparent, HeaderWallpaperBWFadeFraction));



        _headerWallpaperBWBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0 - HeaderWallpaperBWFadeFraction));



        _headerWallpaperBWBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));



        HeaderWallpaperBWOverlay.Fill = _headerWallpaperBWBrush;



    }



    private void UpdateHeaderHomeState()



    {
        UpdateSidebarDockMode();



        bool homeActive = IsHomeActive();
        ApplyBannerHomeMode(homeActive);



        bool glowWasHidden = HeaderAmbientGlow.Visibility != Visibility.Visible;



        bool glassWasHidden = HeaderWallpaperGlass.Visibility != Visibility.Visible;



        bool sidebarGlowWasHidden = SidebarSiteGlow.Visibility != Visibility.Visible;



        HeaderAmbientGlow.Visibility = homeActive ? Visibility.Collapsed : Visibility.Visible;



        HeaderWallpaperGlass.Visibility = homeActive ? Visibility.Visible : Visibility.Collapsed;



        SidebarSiteGlow.Visibility = homeActive ? Visibility.Collapsed : Visibility.Visible;



        if (!homeActive) SidebarWallpaperGlass.Visibility = Visibility.Collapsed;
        bool overflowGlowWasHidden = OverflowAmbientGlow.Visibility != Visibility.Visible;
        bool overflowGlassWasHidden = OverflowWallpaperGlass.Visibility != Visibility.Visible;
        OverflowAmbientGlow.Visibility = homeActive ? Visibility.Collapsed : Visibility.Visible;
        OverflowWallpaperGlass.Visibility = homeActive ? Visibility.Visible : Visibility.Collapsed;
        if (!homeActive && overflowGlowWasHidden) FadeGlassIn(OverflowAmbientGlow);
        if (homeActive && overflowGlassWasHidden) FadeGlassIn(OverflowWallpaperGlass);
        if (homeActive) RefreshOverflowWallpaperCrop();



        if (!homeActive && glowWasHidden) FadeGlassIn(HeaderAmbientGlow);



        if (!homeActive && sidebarGlowWasHidden) FadeGlassIn(SidebarSiteGlow);



        if (homeActive && glassWasHidden) FadeGlassIn(HeaderWallpaperGlass);



        UpdateHeaderButtonContrastForHome(homeActive);
        ApplyHomeHeaderForeground(homeActive);



        if (!homeActive) return;



        RefreshHeaderWallpaperCrop();



        EnsureHeaderWallpaperBWBrush();



        Color fallback = CurrentBrowser?.NativeHomePage.SearchBarTextColor ?? Colors.White;



        Color left  = HomeGlassService.ToGrayscale(SampleWallpaperRegionColor(PnlHeaderNavButtons, fallback));



        Color right = HomeGlassService.ToGrayscale(SampleWallpaperRegionColor(PnlHeaderRightIcons, fallback));



        bool flat = SettingsService.Current.DisableBlurEffects;



        byte edgeAlpha = flat ? (byte)255 : (byte)235;



        byte midAlpha = flat ? (byte)255 : (byte)0;



        _headerWallpaperBWBrush!.GradientStops[0].Color = Color.FromArgb(edgeAlpha, left.R, left.G, left.B);



        _headerWallpaperBWBrush.GradientStops[1].Color  = Color.FromArgb(midAlpha, left.R, left.G, left.B);



        _headerWallpaperBWBrush.GradientStops[2].Color  = Color.FromArgb(midAlpha, right.R, right.G, right.B);



        _headerWallpaperBWBrush.GradientStops[3].Color  = Color.FromArgb(edgeAlpha, right.R, right.G, right.B);



        if (flat)



        {



            Color side = HomeGlassService.ToGrayscale(SampleWallpaperRegionColor(SidebarContainer, fallback));



            SidebarWallpaperGlassBlur.Background = new SolidColorBrush(side);



        }



    }



    private static System.Windows.Media.Effects.BlurEffect MakeChromeBlur(double radius)



    {



        return new System.Windows.Media.Effects.BlurEffect



        {



            Radius = radius,



            KernelType = System.Windows.Media.Effects.KernelType.Gaussian,



            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance



        };



    }



    private void ApplyNoBlurChrome()



    {



        bool flat = SettingsService.Current.DisableBlurEffects;



        HeaderWallpaperGlassBlur.Effect = flat ? null : MakeChromeBlur(HomeGlassService.DefaultEdgeGlassBlurRadius);



        HeaderSidebarStripBlur.Effect = flat ? null : MakeChromeBlur(HomeGlassService.DefaultEdgeGlassBlurRadius);



        SidebarWallpaperGlassBlur.Effect = flat ? null : MakeChromeBlur(HomeGlassService.SidebarSearchBarBlurRadius);



        HeaderAmbientGlow.Effect = flat ? null : MakeChromeBlur(28);



        SidebarSiteGlowFill.Effect = flat ? null : MakeChromeBlur(60);
        OverflowAmbientGlow.Effect = flat ? null : MakeChromeBlur(60);
        OverflowWallpaperGlassBlur.Effect = flat ? null : MakeChromeBlur(HomeGlassService.SidebarSearchBarBlurRadius);
        OverflowWallpaperGlassBlur.Background = flat ? null : _overflowOwnBlurBrush;



        HeaderHomeBlurBleed.Opacity = flat ? 0 : 1;



        // SidebarHomeBlurBleedBorder removed in overlay mode



        HeaderWallpaperGlassBlur.Background = flat ? null : _headerOwnBlurBrush;



        HeaderSidebarStripBlur.Background = flat ? null : _headerSidebarStripBrush;



        SidebarWallpaperGlassBlur.Background = flat ? null : _sidebarOwnBlurBrush;



        UpdateHeaderHomeState();



        UpdateHeaderAmbientGlow(GetCurrentTabViewModel());



    }



    private void ApplyLocalization()



    {



        var loc = Services.LocalizationService.Instance;



        if (BtnBack != null) BtnBack.ToolTip = loc.GetString("Navigation.Back", "Back") + " (Alt + Left) \u2022 " + loc.GetString("Navigation.History", "Right-click for history");



        if (BtnForward != null) BtnForward.ToolTip = loc.GetString("Navigation.Forward", "Forward") + " (Alt + Right) \u2022 " + loc.GetString("Navigation.History", "Right-click for history");



        if (BtnReload != null) BtnReload.ToolTip = loc.GetString("Navigation.Reload", "Reload") + " (F5 / Ctrl + R)";



        if (BtnNewTab != null) BtnNewTab.ToolTip = loc.GetString("Navigation.NewTab", "New Tab") + " (Ctrl + T)";



        if (BtnSettings != null) BtnSettings.ToolTip = loc.GetString("Common.Settings", "Configuration");



        if (OmniboxControl != null) OmniboxControl.ToolTip = loc.GetString("Omnibox.SearchPlaceholder", "Search or enter web address...");



        if (MBtnBack != null) MBtnBack.ToolTip = loc.GetString("Navigation.Back", "Back");



        if (MBtnForward != null) MBtnForward.ToolTip = loc.GetString("Navigation.Forward", "Forward");



        if (MBtnReload != null) MBtnReload.ToolTip = loc.GetString("Navigation.Reload", "Reload");



        if (MBtnNewTab != null) MBtnNewTab.ToolTip = loc.GetString("Navigation.NewTab", "New Tab");



        if (MBtnSettings != null) MBtnSettings.ToolTip = loc.GetString("Common.Settings", "Settings");



        if (MobileOmniboxControl != null) MobileOmniboxControl.ToolTip = loc.GetString("Omnibox.SearchPlaceholder", "Search or enter web address...");



    }



    private void FlattenGlowColors(Color? site)



    {



        if (!SettingsService.Current.DisableBlurEffects || _headerGlowBrush == null) return;



        Color bw;



        if (site.HasValue)



        {



            Color s = site.Value;



            double brightness = (0.299 * s.R + 0.587 * s.G + 0.114 * s.B) / 255.0;



            bw = brightness >= 0.5 ? Color.FromRgb(0xF5, 0xF5, 0xF5) : Color.FromRgb(0x0A, 0x0A, 0x0A);



        }



        else



        {



            bw = GetHeaderGlowOuterNeutral();



        }



        for (int i = 0; i < 3; i++)



        {



            _headerGlowBrush.GradientStops[i].Color = Color.FromArgb(255, bw.R, bw.G, bw.B);



            if (_sidebarGlowBrush != null)



                _sidebarGlowBrush.GradientStops[i].Color = Color.FromArgb(255, bw.R, bw.G, bw.B);



        }



    }



    private void RefreshHeaderWallpaperCrop()
    {
        if (_headerOwnBlurBrush == null) return;
        if (IsSidebarAnimating) return;

        double headerHeightDip = HeaderContainer.ActualHeight;
        double headerWidthDip = HeaderContainer.ActualWidth;
        if (headerHeightDip <= 0 || headerWidthDip <= 0) return;

        var frame = HomeGlassService.GetWallpaperFrameDip(HeaderContainer);
        var (xStart, xVisibleFraction, yStart, yVisibleFraction) = HomeGlassService.GetWallpaperVisibleFraction(HeaderContainer);

        double widthFraction = xVisibleFraction;
        double heightFraction = Math.Min(0.12, yVisibleFraction);
        if (frame != null && frame.Value.Height > 0)
        {
            heightFraction = Math.Clamp(headerHeightDip / frame.Value.Height, 0.01, yVisibleFraction);
        }

        // The header wallpaper blur spans 100% of header width and never shrinks, splits, or updates when sidebar is shown
        HeaderMainCropHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        HeaderMainCropHost.Width = double.NaN;

        var crop = new Rect(xStart, yStart, widthFraction, heightFraction);
        _headerOwnBlurBrush.Viewbox = HomeGlassService.ExpandViewboxForBleedMargin(
            crop, headerWidthDip, headerHeightDip, bleedPadDip: 48.0);

        if (HeaderSidebarStripHost != null)
        {
            HeaderSidebarStripHost.Visibility = Visibility.Collapsed;
        }
    }

    private void InitHeaderWallpaperGlass()



    {



        HeaderWallpaperGlassBlur.Effect = new System.Windows.Media.Effects.BlurEffect



        {



            Radius = HomeGlassService.DefaultEdgeGlassBlurRadius,



            KernelType = System.Windows.Media.Effects.KernelType.Gaussian,



            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance



        };



        // Same cutout-and-mirror treatment as the sidebar: a clean (non-zoomed)



        // top-left crop of the wallpaper, mirrored vertically, stretched to fill



        // (not UniformToFill, which would re-crop/zoom the slice further).



        _headerOwnBlurBrush = new ImageBrush



        {



            Stretch = Stretch.Fill,



            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,



            ImageSource = WeatherBridge.ThemeWallpaper,



            RelativeTransform = new ScaleTransform(1, -1, 0.5, 0.5)



        };



        HeaderWallpaperGlassBlur.Background = _headerOwnBlurBrush;



        HeaderSidebarStripBlur.Effect = new System.Windows.Media.Effects.BlurEffect



        {



            Radius = HomeGlassService.DefaultEdgeGlassBlurRadius,



            KernelType = System.Windows.Media.Effects.KernelType.Gaussian,



            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance



        };



        // Same crop the sidebar itself uses for its own right-edge slice



        // (see RefreshHeaderWallpaperCrop), so the strip above the sidebar



        // shows the identical selection instead of a stretched guess.



        _headerSidebarStripBrush = new ImageBrush



        {



            Stretch = Stretch.Fill,



            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,



            ImageSource = WeatherBridge.ThemeWallpaper,



            RelativeTransform = new ScaleTransform(-1, -1, 0.5, 0.5)



        };



        HeaderSidebarStripBlur.Background = _headerSidebarStripBrush;



        WeatherBridge.ThemeUpdated += () => Dispatcher.BeginInvoke(new Action(() =>



        {



            if (_closedForReal) return;



            bool headerWallpaperChanged = !ReferenceEquals(_headerOwnBlurBrush!.ImageSource, WeatherBridge.ThemeWallpaper);



            _headerOwnBlurBrush!.ImageSource = WeatherBridge.ThemeWallpaper;



            _headerSidebarStripBrush!.ImageSource = WeatherBridge.ThemeWallpaper;







            UpdateHeaderHomeState();

            if (IsHomeActive()) UpdateHeaderAmbientGlow(GetCurrentTabViewModel());



        }));



        HeaderContainer.SizeChanged += (s, e) => { if (IsHomeActive()) { RefreshHeaderWallpaperCrop(); _sidebarWallpaperGlassRefresh?.Invoke(); } };



                UpdateHeaderHomeState();



        var (glassUnbind, glassRefresh) = HomeGlassService.Bind(



            HeaderContainer,



            new ImageBrush(),



            HomeGlassService.DefaultEdgeGlassPad,



            overlap =>



            {



                if (_chromeSwitching) return;
                bool headerGlassWasHidden = HeaderWallpaperGlass.Visibility != Visibility.Visible;



                HomeGlassService.ApplyOverlap(HeaderWallpaperGlass, IsHomeActive() ? overlap : null);



                if (headerGlassWasHidden && HeaderWallpaperGlass.Visibility == Visibility.Visible) FadeGlassIn(HeaderWallpaperGlass);



                RefreshHeaderWallpaperCrop();
                if (IsHomeActive()) UpdateHeaderAmbientGlow(GetCurrentTabViewModel());



            },



            requireOverlap: false);



        _headerWallpaperGlassUnbind = glassUnbind;



        _headerWallpaperGlassRefresh = glassRefresh;



        var (bleedUnbind, bleedRefresh) = HomeGlassService.AttachWallpaperEdgeGlass(



            HeaderHomeBlurBleedBorder,



            HeaderHomeBlurBleed,



            HeaderHomeBlurBleedBorder,



            padDip: 24,



            blurRadius: 32);



        _headerHomeBlurBleedUnbind = bleedUnbind;



        _headerHomeBlurBleedRefresh = bleedRefresh;



    }



    private LinearGradientBrush? _sidebarGlowBrush;



    private void InitSidebarAmbientGlow()



    {



        _sidebarGlowBrush = new LinearGradientBrush



        {



            StartPoint = new Point(0, 0),



            EndPoint = new Point(1, 1)



        };



        _sidebarGlowBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));



        _sidebarGlowBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.5));



        _sidebarGlowBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));



        SidebarSiteGlowFill.Fill = _sidebarGlowBrush;
        OverflowAmbientGlow.Fill = _sidebarGlowBrush;
        OverflowAmbientGlow.Height = double.NaN;
        OverflowAmbientGlow.Margin = new Thickness(-60);
        OverflowAmbientGlow.Effect = SettingsService.Current.DisableBlurEffects ? null : MakeChromeBlur(60);



    }



    private ImageBrush? _overflowOwnBlurBrush;

    private void RefreshOverflowWallpaperCrop()
    {
        if (_overflowOwnBlurBrush == null) return;
        double w = OverflowContainer.ActualWidth;
        double h = OverflowContainer.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var frame = HomeGlassService.GetWallpaperFrameDip(HeaderContainer);
        var (xStart, xVisibleFraction, yStart, yVisibleFraction) = HomeGlassService.GetWallpaperVisibleFraction(HeaderContainer);
        if (frame == null || frame.Value.Height <= 0 || frame.Value.Width <= 0) return;
        double headerFraction = HeaderContainer.ActualHeight / frame.Value.Height;
        double cropH = Math.Clamp(h / frame.Value.Height, 0.01, 1.0);
        double cropY = Math.Clamp(yStart + headerFraction, 0.0, 1.0 - cropH);
        var crop = new Rect(xStart, cropY, xVisibleFraction, cropH);
        _overflowOwnBlurBrush.Viewbox = HomeGlassService.ExpandViewboxForBleedMargin(
            crop, w, h, bleedPadDip: 48.0);
    }

    private void SettleChromeEffects()
    {
        int ticks = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            if (_closedForReal || ++ticks > 12)
            {
                timer.Stop();
                return;
            }
            ApplyChromeEffects();
        };
        ContentRendered += (_, _) => timer.Start();
        WeatherBridge.ThemeUpdated += () => Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(ApplyChromeEffects));
    }

    private void ApplyChromeEffects()
    {
        if (_closedForReal || IsSidebarAnimating) return;
        UpdateHeaderHomeState();
        _headerWallpaperGlassRefresh?.Invoke();
        _headerHomeBlurBleedRefresh?.Invoke();
        _sidebarWallpaperGlassRefresh?.Invoke();
        RefreshHeaderWallpaperCrop();
        UpdateHeaderAmbientGlow(GetCurrentTabViewModel());
    }

    private void InitOverflowWallpaperGlass()
    {
        bool flat = SettingsService.Current.DisableBlurEffects;
        _overflowOwnBlurBrush = new ImageBrush
        {
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            ImageSource = WeatherBridge.ThemeWallpaper
        };
        OverflowWallpaperGlassBlur.Effect = flat ? null : MakeChromeBlur(HomeGlassService.SidebarSearchBarBlurRadius);
        OverflowWallpaperGlassBlur.Background = flat ? null : _overflowOwnBlurBrush;
        OverflowContainer.SizeChanged += (_, _) => { if (IsHomeActive()) RefreshOverflowWallpaperCrop(); };
        WeatherBridge.ThemeUpdated += () => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closedForReal) return;
            bool changed = !ReferenceEquals(_overflowOwnBlurBrush!.ImageSource, WeatherBridge.ThemeWallpaper);
            _overflowOwnBlurBrush.ImageSource = WeatherBridge.ThemeWallpaper;

            RefreshOverflowWallpaperCrop();
        }));
    }

    private const double TAB_SQUISH_MIN = 34.0;
    private const double TAB_EXPAND_MAX_WIDTH = 190.0;


    private const double PINNED_TAB_WIDTH = 38.0;
    private TabViewModel? _hoveredPinnedTab;
    private TabViewModel? _hoveredPinnedPreviewTab;
    private DispatcherTimer? _previewDelayTimer;
    private TabViewModel? _previewPendingTab;
    private ListBoxItem? _previewPendingContainer;
    private bool _tabContextMenuOpen;
    private const int PreviewHoverDelayMs = 400;
    private Window? _pinnedPreviewWindow;
    private Border? _pinnedPreviewRoot;
    private Border? _pinnedPreviewSnapshotFrame;
    private int _previewAnimGen;
    private bool _isPreviewVisible;
    private System.Windows.Controls.Image? _pinnedPreviewImage;
    private System.Windows.Controls.Image? _pinnedPreviewFavicon;
    private TextBlock? _pinnedPreviewTitle;
    private TextBlock? _pinnedPreviewDomain;
    private ContextMenu? _pinnedStackMenu;
    private DateTime _pinnedStackClosedUtc = DateTime.MinValue;
    private Dictionary<TabViewModel, double>? _pinnedHoverSavedWidths;
    private TabViewModel? _compactExpandedTab;
    private double _compactBaseWidth;

    private static bool ShouldStackPinnedTabs(int pinnedCount)
    {
        return SettingsService.Current.PinnedTabMode switch
        {
            "Hybrid" => pinnedCount > Math.Clamp(SettingsService.Current.PinnedTabStackThreshold, 1, 20),
            "AlwaysStackButton" => pinnedCount > 0,
            _ => false
        };
    }

    private void EnsurePinnedPreviewWindow()
    {
        if (_pinnedPreviewWindow != null) return;

        _pinnedPreviewImage = new System.Windows.Controls.Image
        {
            Stretch = Stretch.UniformToFill
        };
        RenderOptions.SetBitmapScalingMode(_pinnedPreviewImage, BitmapScalingMode.HighQuality);

        var snapshotFrame = new Border
        {
            Width = 220,
            Height = 124,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Background = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00)),
            Child = _pinnedPreviewImage
        };

        _pinnedPreviewSnapshotFrame = snapshotFrame;

        _pinnedPreviewFavicon = new System.Windows.Controls.Image
        {
            Width = 14,
            Height = 14,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(_pinnedPreviewFavicon, BitmapScalingMode.HighQuality);

        _pinnedPreviewDomain = new TextBlock
        {
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _pinnedPreviewTitle = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center
        };
        textStack.Children.Add(_pinnedPreviewDomain);
        textStack.Children.Add(_pinnedPreviewTitle);

        var infoRow = new Grid
        {
            Margin = new Thickness(0, 7, 0, 0)
        };
        infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        infoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_pinnedPreviewFavicon, 0);
        Grid.SetColumn(textStack, 1);
        infoRow.Children.Add(_pinnedPreviewFavicon);
        infoRow.Children.Add(textStack);

        var contentStack = new StackPanel
        {
            Width = 220
        };
        contentStack.Children.Add(snapshotFrame);
        contentStack.Children.Add(infoRow);

        _pinnedPreviewRoot = new Border
        {
            Background = new SolidColorBrush(SettingsService.Current.DisableBlurEffects
                ? Color.FromArgb(0xF2, 0x12, 0x12, 0x12)
                : Color.FromArgb(0x8C, 0x0E, 0x0E, 0x0E)),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.96, 0.96),
            Child = contentStack
        };

        _pinnedPreviewWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = false,
            Background = Brushes.Transparent,
            ShowActivated = false,
            Topmost = true,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            IsHitTestVisible = false,
            Content = _pinnedPreviewRoot
        };

        _pinnedPreviewWindow.SourceInitialized += (_, _) =>
        {
            if (!SettingsService.Current.DisableBlurEffects && _pinnedPreviewWindow != null && _pinnedPreviewRoot != null)
                EnableNativeBlur(_pinnedPreviewWindow, _pinnedPreviewRoot);
        };

        this.Closed += (_, _) =>
        {
            _pinnedPreviewWindow?.Close();
            _pinnedPreviewWindow = null;
        };
    }

    private bool IsHomeTab(TabViewModel tab)
    {
        if (_tabViews.TryGetValue(tab, out var bv) && bv.IsHomeActive) return true;
        string u = tab.Url ?? "";
        return u.StartsWith("horizon://home", StringComparison.OrdinalIgnoreCase);
    }

    private async Task CapturePinnedPreviewSnapshotAsync(TabViewModel tab)
    {
        try
        {
            if (tab.Thumbnail != null) return;
            if (!_tabViews.TryGetValue(tab, out var browser)) return;
            var core = browser.MainWebView?.CoreWebView2;
            if (core == null) return;

            using var ms = new System.IO.MemoryStream();
            var captureTask = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
            if (await Task.WhenAny(captureTask, Task.Delay(2500)) != captureTask) return;
            await captureTask;

            ms.Position = 0;
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            tab.Thumbnail ??= bmp;

            if (ReferenceEquals(_hoveredPinnedPreviewTab, tab) && _pinnedPreviewWindow?.IsVisible == true && _pinnedPreviewImage != null)
                _pinnedPreviewImage.Source = tab.Thumbnail;
        }
        catch { }
    }

    private void ShowPinnedPreviewPill(TabViewModel tab, ListBoxItem container)
    {
        string previewMode = SettingsService.Current.TabPreviewMode ?? "Snapshot";
        if (previewMode == "Off" || IsHomeTab(tab))
        {
            HidePinnedPreviewPill();
            return;
        }

        EnsurePinnedPreviewWindow();
        bool showSnapshot = previewMode != "TextOnly";
        if (_pinnedPreviewSnapshotFrame != null)
            _pinnedPreviewSnapshotFrame.Visibility = showSnapshot ? Visibility.Visible : Visibility.Collapsed;

        string title = string.IsNullOrWhiteSpace(tab.DisplayTitle) ? tab.DomainTitle : tab.DisplayTitle;
        string domain = tab.DomainTitle;
        _pinnedPreviewTitle!.Text = string.IsNullOrWhiteSpace(title) ? "Pinned Tab" : title;
        _pinnedPreviewDomain!.Text = domain;
        _pinnedPreviewDomain.Visibility = string.IsNullOrWhiteSpace(domain) || string.Equals(domain, title, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (tab.CompactFavicon is ImageSource faviconImg)
        {
            _pinnedPreviewFavicon!.Source = faviconImg;
            _pinnedPreviewFavicon.Visibility = Visibility.Visible;
        }
        else
        {
            _pinnedPreviewFavicon!.Source = null;
            _pinnedPreviewFavicon.Visibility = Visibility.Collapsed;
        }

        _hoveredPinnedPreviewTab = tab;
        _pinnedPreviewImage!.Source = showSnapshot ? tab.Thumbnail : null;
        if (showSnapshot && tab.Thumbnail == null)
            _ = CapturePinnedPreviewSnapshotAsync(tab);

        _pinnedPreviewRoot!.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double previewW = _pinnedPreviewRoot.DesiredSize.Width > 0 ? _pinnedPreviewRoot.DesiredSize.Width : 238;
        double previewH = _pinnedPreviewRoot.DesiredSize.Height > 0 ? _pinnedPreviewRoot.DesiredSize.Height : 185;

        double targetLeft = 0;
        double targetTop = 0;
        try
        {
            Point screenPx = container.PointToScreen(new Point(0, container.ActualHeight));
            var source = PresentationSource.FromVisual(this);
            Matrix fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            Point dipPt = fromDevice.Transform(screenPx);

            var waPx = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)screenPx.X, (int)screenPx.Y)).WorkingArea;
            Point waTopLeft = fromDevice.Transform(new Point(waPx.Left, waPx.Top));
            Point waBottomRight = fromDevice.Transform(new Point(waPx.Right, waPx.Bottom));

            targetLeft = dipPt.X + (container.ActualWidth - previewW) * 0.5;
            targetTop = dipPt.Y + 6;
            targetLeft = Math.Max(waTopLeft.X + 6, Math.Min(targetLeft, waBottomRight.X - previewW - 6));
            targetTop = Math.Max(waTopLeft.Y + 6, Math.Min(targetTop, waBottomRight.Y - previewH - 6));
        }
        catch { }

        _previewAnimGen++;
        bool alreadyShowing = _isPreviewVisible && _pinnedPreviewWindow!.IsVisible;
        _isPreviewVisible = true;

        if (!alreadyShowing)
        {
            _pinnedPreviewRoot.BeginAnimation(UIElement.OpacityProperty, null);
            _pinnedPreviewRoot.Opacity = 0;
            _pinnedPreviewWindow!.BeginAnimation(Window.LeftProperty, null);
            _pinnedPreviewWindow.BeginAnimation(Window.TopProperty, null);
            _pinnedPreviewWindow.Left = targetLeft;
            _pinnedPreviewWindow.Top = targetTop - 10;
            _pinnedPreviewWindow.Show();

            var dur = TimeSpan.FromMilliseconds(115);
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            _pinnedPreviewWindow.BeginAnimation(Window.TopProperty, new System.Windows.Media.Animation.DoubleAnimation(targetTop - 10, targetTop, dur) { EasingFunction = ease });
            _pinnedPreviewRoot.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, dur) { EasingFunction = ease });
            if (_pinnedPreviewRoot.RenderTransform is ScaleTransform st)
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(0.96, 1.0, dur) { EasingFunction = ease });
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.96, 1.0, dur) { EasingFunction = ease });
            }
        }
        else
        {
            var glideDur = TimeSpan.FromMilliseconds(95);
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            _pinnedPreviewWindow!.BeginAnimation(Window.LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(_pinnedPreviewWindow.Left, targetLeft, glideDur) { EasingFunction = ease });
            _pinnedPreviewWindow.BeginAnimation(Window.TopProperty, null);
            _pinnedPreviewWindow.Top = targetTop;
            _pinnedPreviewRoot.BeginAnimation(UIElement.OpacityProperty, null);
            _pinnedPreviewRoot.Opacity = 1;
            if (_pinnedPreviewRoot.RenderTransform is ScaleTransform st)
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                st.ScaleX = 1.0;
                st.ScaleY = 1.0;
            }
        }
    }

    private void HidePinnedPreviewPill()
    {
        CancelPendingPreview();
        HidePinnedPreviewPillCore();
    }

    private void RequestPinnedPreviewPill(TabViewModel tab, ListBoxItem container)
    {
        if (_tabContextMenuOpen || Mouse.RightButton == MouseButtonState.Pressed) return;

        if (_isPreviewVisible && _pinnedPreviewWindow?.IsVisible == true)
        {
            CancelPendingPreview();
            ShowPinnedPreviewPill(tab, container);
            return;
        }

        if (ReferenceEquals(_previewPendingTab, tab)) return;

        CancelPendingPreview();
        _previewPendingTab = tab;
        _previewPendingContainer = container;

        if (_previewDelayTimer == null)
        {
            _previewDelayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PreviewHoverDelayMs) };
            _previewDelayTimer.Tick += OnPreviewDelayTick;
        }
        _previewDelayTimer.Start();
    }

    private void OnPreviewDelayTick(object? sender, EventArgs e)
    {
        _previewDelayTimer?.Stop();
        var tab = _previewPendingTab;
        var container = _previewPendingContainer;
        _previewPendingTab = null;
        _previewPendingContainer = null;

        if (tab == null || container == null) return;
        if (_tabContextMenuOpen) return;
        if (Mouse.RightButton == MouseButtonState.Pressed || Mouse.LeftButton == MouseButtonState.Pressed) return;
        if (!container.IsMouseOver) return;

        ShowPinnedPreviewPill(tab, container);
    }

    private void CancelPendingPreview()
    {
        _previewDelayTimer?.Stop();
        _previewPendingTab = null;
        _previewPendingContainer = null;
    }

    private void HidePinnedPreviewPillCore()
    {
        _hoveredPinnedPreviewTab = null;
        if (_pinnedPreviewWindow == null || !_pinnedPreviewWindow.IsVisible || !_isPreviewVisible) return;

        _isPreviewVisible = false;
        int gen = ++_previewAnimGen;
        var dur = TimeSpan.FromMilliseconds(90);
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn };
        double curTop = _pinnedPreviewWindow.Top;

        _pinnedPreviewWindow.BeginAnimation(Window.TopProperty, new System.Windows.Media.Animation.DoubleAnimation(curTop, curTop - 8, dur) { EasingFunction = ease });
        if (_pinnedPreviewRoot?.RenderTransform is ScaleTransform st)
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.96, dur) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.96, dur) { EasingFunction = ease });
        }
        var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(_pinnedPreviewRoot?.Opacity ?? 1.0, 0, dur) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            if (gen == _previewAnimGen && !_isPreviewVisible)
            {
                try { _pinnedPreviewWindow?.Hide(); } catch { }
            }
        };
        _pinnedPreviewRoot?.BeginAnimation(UIElement.OpacityProperty, fadeOut);
    }

    private void BtnPinnedTabsStack_Click(object sender, RoutedEventArgs e)
    {
        if (_pinnedStackMenu?.IsOpen == true)
        {
            _pinnedStackMenu.IsOpen = false;
            return;
        }
        if ((DateTime.UtcNow - _pinnedStackClosedUtc).TotalMilliseconds < 250) return;

        var pinnedTabs = _allTabs.Where(t => t.IsPinned && !t.HasEverPlayedAudio && !t.HasEverDownloaded).ToList();
        if (pinnedTabs.Count == 0) return;

        var cm = new ContextMenu
        {
            StaysOpen = false,
            PlacementTarget = BtnPinnedTabsStack,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            Style = FindResource("HeaderContextMenuStyle") as Style
        };
        cm.Closed += (_, _) =>
        {
            _pinnedStackClosedUtc = DateTime.UtcNow;
            _pinnedStackMenu = null;
        };

        var current = GetCurrentTabViewModel();
        foreach (var tab in pinnedTabs)
        {
            string domain = tab.DomainTitle;
            string title = string.IsNullOrWhiteSpace(tab.DisplayTitle) ? domain : tab.DisplayTitle;
            string label = !string.IsNullOrWhiteSpace(domain) && !title.Contains(domain, StringComparison.OrdinalIgnoreCase)
                ? $"{domain} \u2014 {title}"
                : title;
            bool isCurrent = ReferenceEquals(tab, current);

            var mi = new MenuItem
            {
                Header = isCurrent ? $"\u2713  {label}" : label,
                FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal
            };
            if (tab.CompactFavicon is ImageSource faviconImg)
            {
                mi.Icon = new System.Windows.Controls.Image
                {
                    Source = faviconImg,
                    Width = 16,
                    Height = 16
                };
            }
            var captured = tab;
            mi.Click += (_, _) =>
            {
                _isReflowing = true;
                ListTabs.SelectedItem = null;
                ListOverflowTabs.SelectedItem = null;
                _isReflowing = false;
                ActivateTabCore(captured);
                UpdateHeaderAmbientGlow(captured);
                UpdateHeaderHomeState();
                if (!string.IsNullOrEmpty(captured.ImageUrl)) ShowImageOverlay(captured.ImageUrl);
                else HideImageOverlay();
            };
            cm.Items.Add(mi);
        }

        cm.Items.Add(new Separator());
        var miUnpinAll = new MenuItem { Header = "\U0001F4CC  Unpin All" };
        miUnpinAll.Click += (_, _) =>
        {
            foreach (var pt in pinnedTabs)
            {
                pt.IsPinned = false;
                pt.IsCompact = false;
                if (!string.IsNullOrEmpty(pt.Url))
                    SettingsService.Current.PermanentPinnedTabUrls.Remove(pt.Url);
            }
            SettingsService.Save();
            ScheduleReflow();
        };
        cm.Items.Add(miUnpinAll);
        _pinnedStackMenu = cm;
        cm.IsOpen = true;
    }

    private void InitCompactTabHover()
    {
        ListTabs.PreviewMouseMove += ListTabs_CompactPreviewMouseMove;
        ListTabs.PreviewMouseLeftButtonDown += (_, _) => HidePinnedPreviewPill();
        ListTabs.PreviewMouseRightButtonDown += (_, _) => HidePinnedPreviewPill();
        ListTabs.ContextMenuOpening += (_, _) =>
        {
            _tabContextMenuOpen = true;
            HidePinnedPreviewPill();
        };
        ListTabs.ContextMenuClosing += (_, _) => _tabContextMenuOpen = false;
        ListTabs.MouseLeave += (_, _) => ResetCompactHover(true);
    }

    private TabViewModel? GetCompactTabUnderCursor(MouseEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return null;
        var container = ItemsControl.ContainerFromElement(ListTabs, source) as ListBoxItem;
        return container?.DataContext as TabViewModel;
    }

    private void RestorePinnedHover(bool restore)
    {
        var prevPinned = _hoveredPinnedTab;
        _hoveredPinnedTab = null;
        if (restore && prevPinned != null && prevPinned.IsPinned && !prevPinned.HasEverPlayedAudio && !prevPinned.HasEverDownloaded)
        {
            prevPinned.IsCompact = true;
            AnimateTabWidth(prevPinned, PINNED_TAB_WIDTH);
        }

        if (_pinnedHoverSavedWidths != null)
        {
            if (restore)
            {
                foreach (var kv in _pinnedHoverSavedWidths)
                {
                    if (Tabs.Contains(kv.Key) && !kv.Key.IsPinned && !kv.Key.HasEverPlayedAudio && !kv.Key.HasEverDownloaded)
                    {
                        AnimateTabWidth(kv.Key, kv.Value);
                    }
                }
            }
            _pinnedHoverSavedWidths = null;
        }
    }

    private void ApplyPinnedHoverExpansion(TabViewModel tab)
    {
        if (_compactExpandedTab != null)
            ResetCompactHover(true);

        if (_hoveredPinnedTab != null && !ReferenceEquals(_hoveredPinnedTab, tab))
            RestorePinnedHover(true);

        double wantedWidth = Math.Clamp(ComputeDesiredTabWidth(tab), TAB_MIN_WIDTH, TAB_EXPAND_MAX_WIDTH);
        double extra = Math.Max(0, wantedWidth - PINNED_TAB_WIDTH);
        double freeSpace = Math.Max(0, GetTabBarAvailableWidth() - Tabs.Sum(x => x.TabWidth + TAB_MARGIN * 2));
        double give = extra;

        if (extra > freeSpace)
        {
            double deficit = extra - freeSpace;
            var neighbors = Tabs.Where(x => !x.IsPinned && !x.HasEverPlayedAudio && !x.HasEverDownloaded).ToList();
            double capacity = neighbors.Sum(x => Math.Max(0, x.TabWidth - TAB_SQUISH_MIN));
            double borrow = Math.Min(deficit, capacity);
            give = freeSpace + borrow;

            if (borrow > 0 && neighbors.Count > 0)
            {
                _pinnedHoverSavedWidths = new Dictionary<TabViewModel, double>();
                double ratio = borrow / capacity;
                foreach (var n in neighbors)
                {
                    double origW = n.TabWidth;
                    double nCap = Math.Max(0, origW - TAB_SQUISH_MIN);
                    if (nCap <= 0) continue;
                    _pinnedHoverSavedWidths[n] = origW;
                    AnimateTabWidth(n, origW - nCap * ratio);
                }
            }
        }

        _hoveredPinnedTab = tab;
        tab.IsCompact = false;
        AnimateTabWidth(tab, PINNED_TAB_WIDTH + give);
    }

    private void ListTabs_CompactPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) return;

        var tab = GetCompactTabUnderCursor(e);
        if (tab == null)
        {
            HidePinnedPreviewPill();
            if (_hoveredPinnedTab != null) RestorePinnedHover(true);
            return;
        }

        if (tab.IsPinned && !tab.HasEverPlayedAudio && !tab.HasEverDownloaded)
        {
            if (SettingsService.Current.PinnedTabMode == "InlineExpand")
            {
                HidePinnedPreviewPill();
                if (!ReferenceEquals(tab, _hoveredPinnedTab))
                    ApplyPinnedHoverExpansion(tab);
            }
            else
            {
                if (_hoveredPinnedTab != null)
                    RestorePinnedHover(true);
                if (!ReferenceEquals(tab, _hoveredPinnedPreviewTab) &&
                    e.OriginalSource is DependencyObject src &&
                    ItemsControl.ContainerFromElement(ListTabs, src) is ListBoxItem container)
                {
                    RequestPinnedPreviewPill(tab, container);
                }
            }
            return;
        }

        if (_hoveredPinnedTab != null)
            RestorePinnedHover(true);

        if (!ReferenceEquals(tab, _hoveredPinnedPreviewTab) &&
            e.OriginalSource is DependencyObject regSrc &&
            ItemsControl.ContainerFromElement(ListTabs, regSrc) is ListBoxItem regContainer)
        {
            RequestPinnedPreviewPill(tab, regContainer);
        }

        if (!SettingsService.Current.CompactTabsEnabled) return;
        if (ReferenceEquals(tab, _compactExpandedTab) || !tab.IsCompact) return;

        ApplyCompactExpansion(tab);
    }

    private void ApplyCompactExpansion(TabViewModel target)
    {
        double baseWidth = _compactBaseWidth;
        if (baseWidth <= TAB_SQUISH_MIN) return;

        var strip = Tabs.Where(x => !x.IsPinned && !x.HasEverPlayedAudio && !x.HasEverDownloaded).ToList();
        if (strip.Count < 2 || !strip.Contains(target)) return;

        var others = strip.Where(x => !ReferenceEquals(x, target)).ToList();
        double wantedWidth = Math.Clamp(ComputeDesiredTabWidth(target), TAB_MIN_WIDTH, TAB_EXPAND_MAX_WIDTH);
        double extra = wantedWidth - baseWidth;
        double capacity = others.Count * (baseWidth - TAB_SQUISH_MIN);
        double give = Math.Min(extra, capacity);
        if (give <= 0) return;

        double otherWidth = baseWidth - give / others.Count;

        target.IsCompact = false;
        _compactExpandedTab = target;
        AnimateTabWidth(target, baseWidth + give);

        foreach (var other in others)
        {
            other.IsCompact = true;
            AnimateTabWidth(other, otherWidth);
        }
    }

    private void ResetCompactHover(bool restore)
    {
        HidePinnedPreviewPill();
        RestorePinnedHover(restore);

        var expanded = _compactExpandedTab;
        _compactExpandedTab = null;

        if (!restore || expanded == null || _compactBaseWidth <= 0) return;
        if (!Tabs.Any(x => !x.IsPinned && x.IsCompact)) return;

        foreach (var tab in Tabs.Where(x => !x.IsPinned && !x.HasEverPlayedAudio && !x.HasEverDownloaded).ToList())
        {
            tab.IsCompact = true;
            AnimateTabWidth(tab, _compactBaseWidth);
        }
    }

    private const double SidebarBlurFallbackCropStart = 0.93;



    private ImageBrush? _sidebarOwnBlurBrush;



    private void InitSidebarWallpaperGlass()



    {



        // Sidebar glass does NOT sample the exact wallpaper region behind it like the



        // header does — it's a side element, not one that already sits over the



        // wallpaper. Instead it takes a dynamically-sized slice of the homepage



        // background: exactly as wide (in DIP) as the sidebar itself currently is,



        // taken from the right edge of the wallpaper as it's actually displayed



        // (UniformToFill) behind the homepage, vertically matched to whatever



        // vertical band of the image the homepage itself shows, then mirrored



        // horizontally. Blur radius matches the homepage search bar's own glass



        // blur so the two reference the exact same visual language.



        SidebarWallpaperGlassBlur.Effect = new System.Windows.Media.Effects.BlurEffect



        {



            Radius = HomeGlassService.SidebarSearchBarBlurRadius,



            KernelType = System.Windows.Media.Effects.KernelType.Gaussian,



            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance



        };



        _sidebarOwnBlurBrush = new ImageBrush



        {



            Stretch = Stretch.Fill,



            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,



            Viewbox = new Rect(SidebarBlurFallbackCropStart, 0.0, 1.0 - SidebarBlurFallbackCropStart, 1.0),



            RelativeTransform = null



        };



        SidebarWallpaperGlassBlur.Background = _sidebarOwnBlurBrush;
        HomeGlassService.BannerWallpaperBrush = _sidebarOwnBlurBrush;



        void RefreshSidebarBlurCrop()
        {
            if (_sidebarOwnBlurBrush == null) return;
            _sidebarOwnBlurBrush.RelativeTransform = null;

            double sidebarWidthDip = SidebarContainer.ActualWidth > 0 ? SidebarContainer.ActualWidth : 320.0;
            double headerHeightDip = HeaderContainer.ActualHeight;
            double totalHeightDip = ActualHeight > 0 ? ActualHeight : 1080.0;
            double sidebarHeightDip = SidebarContainer.ActualHeight > 0 ? SidebarContainer.ActualHeight : Math.Max(100.0, totalHeightDip - headerHeightDip);

            var frame = HomeGlassService.GetWallpaperFrameDip(SidebarContainer);
            var (xStart, xVisibleFraction, yStart, yVisibleFraction) = HomeGlassService.GetWallpaperVisibleFraction(SidebarContainer);

            if (frame != null && frame.Value.Height > 0 && frame.Value.Width > 0)
            {
                double cropW = Math.Min(xVisibleFraction, sidebarWidthDip / frame.Value.Width);
                double cropX = (xStart + xVisibleFraction) - cropW;

                                double sidebarTopInSurfaceDip = 0.0;

                try
                {
                    var wallpaperSurface = WeatherBridge.WallpaperSurface;
                    if (wallpaperSurface != null && wallpaperSurface.IsVisible && SidebarContainer.IsVisible)
                        sidebarTopInSurfaceDip = SidebarContainer.TransformToVisual(wallpaperSurface).Transform(new Point(0, 0)).Y;
                }
                catch
                {
                    sidebarTopInSurfaceDip = 0.0;
                }

                double cropY = yStart + (sidebarTopInSurfaceDip / frame.Value.Height);
                double cropH = Math.Min(yVisibleFraction, sidebarHeightDip / frame.Value.Height);

                var crop = new Rect(cropX, cropY, cropW, cropH);
                _sidebarOwnBlurBrush.Viewbox = HomeGlassService.ExpandViewboxForBleedMargin(
                    crop, sidebarWidthDip, sidebarHeightDip, bleedPadDip: 48.0);
            }
        }

        void RefreshSidebarBlurSource()



        {



            bool sidebarWallpaperChanged = !ReferenceEquals(_sidebarOwnBlurBrush!.ImageSource, WeatherBridge.ThemeWallpaper);



            _sidebarOwnBlurBrush!.ImageSource = WeatherBridge.ThemeWallpaper;







            RefreshSidebarBlurCrop();



        }



        RefreshSidebarBlurSource();



        WeatherBridge.ThemeUpdated += () =>



        {



            if (_closedForReal) return;



            Dispatcher.BeginInvoke(new Action(RefreshSidebarBlurSource));



        };



        var (unbind, refresh) = HomeGlassService.Bind(



            SidebarContainer,



            new ImageBrush(),



            HomeGlassService.DefaultEdgeGlassPad,



            overlap =>



            {



                bool homeNow = IsHomeActive();



                if (_chromeSwitching) return;
                bool sidebarGlassWasHidden = SidebarWallpaperGlass.Visibility != Visibility.Visible;



                HomeGlassService.ApplyOverlap(SidebarWallpaperGlass, homeNow ? overlap : null);



                if (sidebarGlassWasHidden && SidebarWallpaperGlass.Visibility == Visibility.Visible) FadeGlassIn(SidebarWallpaperGlass);



                SidebarSiteGlow.Visibility = homeNow ? Visibility.Collapsed : Visibility.Visible;



                RefreshSidebarBlurCrop();



            },



            requireOverlap: false);



        _sidebarWallpaperGlassUnbind = unbind;



        _sidebarWallpaperGlassRefresh = refresh;



        // SidebarHomeBlurBleedBorder replaced by SidebarWallpaperGlass



        



        _sidebarHomeBlurBleedRefresh = null;



    }



        private void UpdateHeaderButtonContrastForHome(bool homeActive)



    {



        if (!homeActive)



        {



            Resources["Brush_HeaderButtonScrim"] = new SolidColorBrush(Colors.Transparent);



            return;



        }



        if (ThemeService.IsLight)
        {
            Resources["Brush_HeaderButtonScrim"] = new SolidColorBrush(Colors.Transparent);
            return;
        }

        Color centerColor = CurrentBrowser?.NativeHomePage.SearchBarTextColor ?? Colors.White;



        Color leftZone = SampleWallpaperRegionColor(PnlHeaderNavButtons, centerColor);



        Color rightZone = SampleWallpaperRegionColor(PnlHeaderRightIcons, centerColor);



        // The scrim resource is shared by every header button, so use whichever



        // zone is actually harder to read against — sampling only one zone left



        // the other one's buttons with no scrim at all.



        Color zoneColor = ContrastRatio(leftZone, HeaderButtonForegroundApprox) <= ContrastRatio(rightZone, HeaderButtonForegroundApprox)



            ? leftZone



            : rightZone;



        UpdateHeaderButtonContrastTint(zoneColor);



    }   



    private static Color SampleWallpaperRegionColor(FrameworkElement? el, Color fallback, double padDip = 8)



    {



        try



        {



            if (el == null) return fallback;



            var wp = WeatherBridge.ThemeWallpaper;



            if (wp == null) return fallback;



            var viewbox = HomeGlassService.GetViewbox(el, padDip);



            if (viewbox == null) return fallback;



            var v = viewbox.Value;



            int px = (int)Math.Clamp(v.X * wp.PixelWidth, 0, wp.PixelWidth - 1);



            int py = (int)Math.Clamp(v.Y * wp.PixelHeight, 0, wp.PixelHeight - 1);



            int pw = (int)Math.Clamp(v.Width * wp.PixelWidth, 1, wp.PixelWidth - px);



            int ph = (int)Math.Clamp(v.Height * wp.PixelHeight, 1, wp.PixelHeight - py);



            var cropped = new System.Windows.Media.Imaging.CroppedBitmap(wp, new Int32Rect(px, py, pw, ph));



            var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(cropped, PixelFormats.Bgra32, null, 0);



            int w = converted.PixelWidth, h = converted.PixelHeight;



            if (w <= 0 || h <= 0) return fallback;



            int stride = w * 4;



            var pixels = new byte[stride * h];



            converted.CopyPixels(pixels, stride, 0);



            long r = 0, g = 0, b = 0;



            int count = w * h;



            for (int i = 0; i < pixels.Length; i += 4)



            {



                b += pixels[i];



                g += pixels[i + 1];



                r += pixels[i + 2];



            }



            return Color.FromRgb((byte)(r / count), (byte)(g / count), (byte)(b / count));



        }



        catch



        {



            return fallback;



        }



    }



    private static Color HeaderButtonForegroundApprox =>
        Application.Current?.TryFindResource("Brush_HeaderButtonForeground") is SolidColorBrush hbf
            ? hbf.Color
            : Color.FromRgb(0xEE, 0xEE, 0xEE);



    private void ApplyHomeHeaderForeground(bool homeActive)
    {
        if (!homeActive || !ThemeService.IsLight) return;
        Color fb = CurrentBrowser?.NativeHomePage.SearchBarTextColor ?? Colors.White;
        Color l = SampleWallpaperRegionColor(PnlHeaderNavButtons, fb);
        Color r = SampleWallpaperRegionColor(PnlHeaderRightIcons, fb);
        Color avg = Color.FromRgb((byte)((l.R + r.R) / 2), (byte)((l.G + r.G) / 2), (byte)((l.B + r.B) / 2));
        SetHeaderButtonForeground(ChooseContrastingBW(avg));
    }

    private const double HeaderButtonMinContrast = 3.5; // was 2.2 — too low to catch genuinely unreadable icons



    private static double RelativeLuminance(Color c)



    {



        double Lin(byte v)



        {



            double s = v / 255.0;



            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);



        }



        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);



    }



    private static double ContrastRatio(Color a, Color b)



    {



        double la = RelativeLuminance(a) + 0.05;



        double lb = RelativeLuminance(b) + 0.05;



        return la > lb ? la / lb : lb / la;



    }



    private void UpdateHeaderButtonContrastTint(Color backdropColor)



    {



        double ratio = ContrastRatio(backdropColor, HeaderButtonForegroundApprox);



        if (ratio < HeaderButtonMinContrast)



        {



            double backdropLuma = RelativeLuminance(backdropColor);



            // Adaptive strength: the closer the backdrop sits to pure white/black,



            // the weaker a fixed-alpha scrim reads against it, so scale alpha up



            // toward the extremes instead of using one constant value.



            double extremity = backdropLuma > 0.5



                ? (backdropLuma - 0.5) / 0.5



                : (0.5 - backdropLuma) / 0.5;



            byte alpha = (byte)Math.Clamp(90 + extremity * 120, 90, 210);



            Color scrim = RelativeLuminance(HeaderButtonForegroundApprox) < 0.5



                ? Color.FromArgb(alpha, 0x00, 0x00, 0x00)



                : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);



            Resources["Brush_HeaderButtonScrim"] = new SolidColorBrush(scrim);



        }



        else



        {



            Resources["Brush_HeaderButtonScrim"] = new SolidColorBrush(Colors.Transparent);



        }



    }



    private void InitHeaderAmbientGlow()



    {



        _headerGlowBrush = new LinearGradientBrush



        {



            StartPoint = new Point(0, 0.5),



            EndPoint = new Point(1, 0.5)



        };



        _headerGlowBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));



        _headerGlowBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.5));



        _headerGlowBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));



        HeaderAmbientGlow.Fill = _headerGlowBrush;



        UpdateHeaderAmbientGlow(GetCurrentTabViewModel());



    }



    // Theme-neutral outer color: derived from the live Brush_DeepBackground



    // resource's luminance rather than hardcoded theme names, so a future



    // theme (beyond Horizon/Light/Redmond) is handled automatically.



    private static Color GetHeaderGlowOuterNeutral()



    {



        Color bg = Colors.Black;



        if (Application.Current.Resources["Brush_DeepBackground"] is SolidColorBrush b)



            bg = b.Color;



        double luminance = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;



        return luminance > 0.5 ? Color.FromRgb(0xF5, 0xF5, 0xF5) : Color.FromRgb(0x0A, 0x0A, 0x0A);



    }



    private static Color BlendColor(Color a, Color b, double t)



    {



        t = Math.Max(0, Math.Min(1, t));



        return Color.FromRgb(



            (byte)(a.R + (b.R - a.R) * t),



            (byte)(a.G + (b.G - a.G) * t),



            (byte)(a.B + (b.B - a.B) * t));



    }



    private void UpdateHeaderAmbientGlow(TabViewModel? tab)



    {



        if (_headerGlowBrush == null) return;



        if (!ReferenceEquals(_headerGlowSubscribedTab, tab))



        {



            if (_headerGlowSubscribedTab != null)



                _headerGlowSubscribedTab.PropertyChanged -= HeaderGlowTab_PropertyChanged;



            _headerGlowSubscribedTab = tab;



            if (_headerGlowSubscribedTab != null)



                _headerGlowSubscribedTab.PropertyChanged += HeaderGlowTab_PropertyChanged;



        }



        var glowFrom = CaptureGlowColors();



        var palette = tab?.PaletteColors;



        if (palette == null || palette.Count == 0)



        {



            Color fallbackNeutral = GetHeaderGlowOuterNeutral();



            _headerGlowBrush.GradientStops[0].Color = Color.FromArgb(60, fallbackNeutral.R, fallbackNeutral.G, fallbackNeutral.B);



            _headerGlowBrush.GradientStops[1].Color = Color.FromArgb(0, fallbackNeutral.R, fallbackNeutral.G, fallbackNeutral.B);



            _headerGlowBrush.GradientStops[2].Color = Color.FromArgb(60, fallbackNeutral.R, fallbackNeutral.G, fallbackNeutral.B);



            if (_sidebarGlowBrush != null)



            {



                _sidebarGlowBrush.GradientStops[0].Color = Color.FromArgb(140, fallbackNeutral.R, fallbackNeutral.G, fallbackNeutral.B);



                _sidebarGlowBrush.GradientStops[1].Color = Color.FromArgb(60, fallbackNeutral.R, fallbackNeutral.G, fallbackNeutral.B);



                _sidebarGlowBrush.GradientStops[2].Color = Color.FromArgb(140, fallbackNeutral.R, fallbackNeutral.G, fallbackNeutral.B);



            }



            SetHeaderButtonForeground(null);



            SetSidebarSecondaryAccent(null);



            FlattenGlowColors(null);



            PlayGlowFade(glowFrom);



            return;



        }



        Color main = palette[0];



        Color neutralBW = IsPaletteDarkMode(palette) ? Colors.Black : ChooseContrastingBW(main);



        _headerGlowBrush.GradientStops[0].Color = Color.FromArgb(235, main.R, main.G, main.B);



        _headerGlowBrush.GradientStops[1].Color = Color.FromArgb(220, neutralBW.R, neutralBW.G, neutralBW.B);



        _headerGlowBrush.GradientStops[2].Color = Color.FromArgb(235, main.R, main.G, main.B);



        if (_sidebarGlowBrush != null)



        {



            _sidebarGlowBrush.GradientStops[0].Color = Color.FromArgb(200, main.R, main.G, main.B);



            _sidebarGlowBrush.GradientStops[1].Color = Color.FromArgb(200, neutralBW.R, neutralBW.G, neutralBW.B);



            _sidebarGlowBrush.GradientStops[2].Color = Color.FromArgb(200, main.R, main.G, main.B);



        }



        SetHeaderButtonForeground(ChooseContrastingBW(main));



        SetSidebarSecondaryAccent(main);



        FlattenGlowColors(main);



        PlayGlowFade(glowFrom);



    }



    // Off-homepage, the sidebar's accent ("Brush.Neon") tracks the same



    // per-site palette color the header glow uses. On the homepage (no



    // palette) it falls back to the theme's neutral accent instead of a



    // hardcoded color.



    private static void SetSidebarSecondaryAccent(Color? siteColor)
    {
        Color defaultAccent = Color.FromRgb(0x3D, 0x68, 0xFF);
        Color? resCol = (Application.Current.Resources["Brush_Accent"] as SolidColorBrush)?.Color;
        Color accent = siteColor ?? ((resCol.HasValue && resCol.Value != Color.FromRgb(0x60, 0x60, 0x60)) ? resCol.Value : defaultAccent);
        Color dim = Color.FromRgb((byte)(accent.R * 0.35), (byte)(accent.G * 0.35), (byte)(accent.B * 0.35));



        if (Application.Current.Resources["Brush.Neon"] is SolidColorBrush neon && !neon.IsFrozen)



            neon.Color = accent;



        else



            Application.Current.Resources["Brush.Neon"] = new SolidColorBrush(accent);



        if (Application.Current.Resources["Brush.NeonDim"] is SolidColorBrush neonDim && !neonDim.IsFrozen)



            neonDim.Color = dim;



        else



            Application.Current.Resources["Brush.NeonDim"] = new SolidColorBrush(dim);



    }



    private const int GlowFadeMs = 140;



    private static Duration GlowFadeDuration => new Duration(TimeSpan.FromMilliseconds(GlowFadeMs));



    private static Color CaptureStopColor(GradientStop stop)



    {



        Color current = stop.Color;



        stop.BeginAnimation(GradientStop.ColorProperty, null);



        return current;



    }



    private static Color CaptureBrushColor(string key)



    {



        if (Application.Current.Resources[key] is SolidColorBrush brush)



        {



            Color current = brush.Color;



            if (!brush.IsFrozen) brush.BeginAnimation(SolidColorBrush.ColorProperty, null);



            return current;



        }



        return Colors.Transparent;



    }



    private Color[] CaptureGlowColors()



    {



        var colors = new Color[9];



        for (int i = 0; i < 3; i++)



        {



            colors[i] = _headerGlowBrush != null ? CaptureStopColor(_headerGlowBrush.GradientStops[i]) : Colors.Transparent;



            colors[3 + i] = _sidebarGlowBrush != null ? CaptureStopColor(_sidebarGlowBrush.GradientStops[i]) : Colors.Transparent;



        }



        colors[6] = CaptureBrushColor("Brush_HeaderButtonForeground");



        colors[7] = CaptureBrushColor("Brush.Neon");



        colors[8] = CaptureBrushColor("Brush.NeonDim");



        return colors;



    }



    private static void FadeColorFrom(Animatable target, DependencyProperty property, Color from)



    {



        Color to = (Color)target.GetValue(property);



        if (from == to) return;



        Color animFrom = from.A == 0 ? Color.FromArgb(0, to.R, to.G, to.B) : from;



        Color animTo = to.A == 0 ? Color.FromArgb(0, from.R, from.G, from.B) : to;



        var anim = new ColorAnimation(animFrom, animTo, GlowFadeDuration)



        {



            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },



            FillBehavior = FillBehavior.Stop



        };



        target.BeginAnimation(property, anim);



    }



    private static void FadeResourceBrush(string key, Color from)



    {



        if (Application.Current.Resources[key] is SolidColorBrush brush && !brush.IsFrozen)



            FadeColorFrom(brush, SolidColorBrush.ColorProperty, from);



    }



    private void PlayGlowFade(Color[] from)



    {



        for (int i = 0; i < 3; i++)



        {



            if (_headerGlowBrush != null) FadeColorFrom(_headerGlowBrush.GradientStops[i], GradientStop.ColorProperty, from[i]);



            if (_sidebarGlowBrush != null) FadeColorFrom(_sidebarGlowBrush.GradientStops[i], GradientStop.ColorProperty, from[3 + i]);



        }



        FadeResourceBrush("Brush_HeaderButtonForeground", from[6]);



        FadeResourceBrush("Brush.Neon", from[7]);



        FadeResourceBrush("Brush.NeonDim", from[8]);



    }



    private static void FadeGlassIn(UIElement element)



    {



        var anim = new DoubleAnimation(0.0, 1.0, GlowFadeDuration)



        {



            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },



            FillBehavior = FillBehavior.Stop



        };



        element.BeginAnimation(UIElement.OpacityProperty, anim);



    }



    private static bool IsPaletteDarkMode(List<Color> palette)



    {



        return palette.Average(GetLuminance) < 0.4;



    }



    private static Color ChooseContrastingBW(Color c)



    {



        double luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;



        double contrastWithBlack = luminance + 0.05;



        double contrastWithWhite = 1.05 - luminance;



        return contrastWithWhite >= contrastWithBlack ? Colors.White : Colors.Black;



    }



    private static void SetHeaderButtonForeground(Color? contrastColor)



    {



        Color fg = contrastColor ?? ((Application.Current.Resources["Brush_Text"] as SolidColorBrush)?.Color ?? Colors.White);



        if (Application.Current.Resources["Brush_HeaderButtonForeground"] is SolidColorBrush existing && !existing.IsFrozen)



            existing.Color = fg;



        else



            Application.Current.Resources["Brush_HeaderButtonForeground"] = new SolidColorBrush(fg);



                ContrastGuard.RequestRefresh();



    }



    private void HeaderGlowTab_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)



    {



        if (e.PropertyName != nameof(TabViewModel.PaletteColors)) return;



        if (sender is TabViewModel tab && tab == GetCurrentTabViewModel())



            Dispatcher.Invoke(() => UpdateHeaderAmbientGlow(tab));



    }



    private void CycleTabs(int direction)



    {



        if (_allTabs.Count <= 1) return;



        var current = GetCurrentTabViewModel();



        if (current == null) return;



        int index = _allTabs.IndexOf(current);



        if (index == -1) return;



        int newIndex = index + direction;



        if (newIndex >= _allTabs.Count) newIndex = 0;



        if (newIndex < 0) newIndex = _allTabs.Count - 1;



        var newTab = _allTabs[newIndex];



        if (Tabs.Contains(newTab)) ListTabs.SelectedItem = newTab;



        else if (OverflowTabs.Contains(newTab)) ListOverflowTabs.SelectedItem = newTab;



    }



    // ════════════════════════════════════════════════════════════════════════



    // CTRL+TAB  TAB SWITCHER



    // ════════════════════════════════════════════════════════════════════════



    private void OpenTabSwitcher()



    {



        if (_allTabs.Count <= 1 || _tabSwitcherWindow != null) return;



        // Build MRU-ordered list: most-recently-used tab first.



        // Any tabs not yet recorded in _mruTabs are appended at the end.



        var currentTab = GetCurrentTabViewModel();



        List<TabViewModel> mruOrder;



        if (SettingsService.Current.TabSwitcherOrder == 1)



        {



            mruOrder = new List<TabViewModel>(_allTabs);



        }



        else



        {



            mruOrder = _mruTabs.Where(t => _allTabs.Contains(t)).ToList();



            foreach (var t in _allTabs)



                if (!mruOrder.Contains(t)) mruOrder.Add(t);



            if (currentTab != null && mruOrder.Remove(currentTab)) mruOrder.Insert(0, currentTab);



        }



        int startIndex = currentTab != null ? Math.Max(0, mruOrder.IndexOf(currentTab)) : 0;



        var win = new Views.TabSwitcherWindow(



            tabs:         mruOrder,



            initialIndex: startIndex,



            captureFunc:  CaptureTabSnapshotAsync



        );



        win.TabCommitted += idx =>



        {



            _tabSwitcherWindow = null;



            var target = idx >= 0 && idx < mruOrder.Count ? mruOrder[idx] : null;



            if (target == null) return;



            if (Tabs.Contains(target))              ListTabs.SelectedItem         = target;



            else if (OverflowTabs.Contains(target)) ListOverflowTabs.SelectedItem = target;



        };



        win.Cancelled += () => { _tabSwitcherWindow = null; };



        win.Closed    += (_, _) => { _tabSwitcherWindow = null; _tabSwitcherClosedUtc = DateTime.UtcNow; };



        SubscribeSwitcherEvents(win);



        _tabSwitcherWindow = win;



        win.Show();



        _ = PreWarmSwitcherThumbnailsAsync(mruOrder, startIndex);



    }



    private async Task PreWarmSwitcherThumbnailsAsync(System.Collections.Generic.List<TabViewModel> tabs, int startIndex)



    {



        var order = new System.Collections.Generic.List<int>();



        for (int d = 0; d < tabs.Count; d++)



        {



            int fwd = (startIndex + d) % tabs.Count;



            int bwd = ((startIndex - d) % tabs.Count + tabs.Count) % tabs.Count;



            if (!order.Contains(fwd)) order.Add(fwd);



            if (!order.Contains(bwd)) order.Add(bwd);



        }



        foreach (int i in order)



        {



            if (_tabSwitcherWindow == null) break;



            if (tabs[i].Thumbnail == null)



                await CaptureTabSnapshotAsync(tabs[i]);



            await Task.Yield();



        }



    }



    private void StepTabSwitcher(int direction)



    {



        _tabSwitcherWindow?.Step(direction);



    }



    private void CommitTabSwitcher()



    {



        _tabSwitcherWindow?.CommitCurrent();



    }



    private void CancelTabSwitcher()



    {



        _tabSwitcherWindow?.CancelSelf();



        _tabSwitcherWindow = null;



    }



    private void Switcher_TabDuplicate(TabViewModel tab)



    {



        CreateNewTab(tab.Url);



        var newTab = _allTabs.LastOrDefault();



        if (newTab != null && newTab != tab)



        {



            int from = _allTabs.IndexOf(newTab);



            int to   = _allTabs.IndexOf(tab) + 1;



            if (from >= 0 && to <= _allTabs.Count && from != to)



            {



                _allTabs.RemoveAt(from);



                _allTabs.Insert(Math.Min(to, _allTabs.Count), newTab);



            }



            ReflowTabs();



        }



    }



    private void Switcher_TabRename(TabViewModel tab)



    {



        string? newTitle = ShowInputDialog("Rename Tab", "Enter new tab name:", tab.Title);



        if (!string.IsNullOrWhiteSpace(newTitle))



        {



            tab.Title = newTitle.Trim();



            tab.HasCustomTitle = true;



        }



    }



    private void Switcher_TabChangePosition(TabViewModel tab)



    {



        int total   = _allTabs.Count;



        int current = _allTabs.IndexOf(tab) + 1;



        string? input = ShowInputDialog("Change Tab Position",



            $"Enter position (1–{total}):\nCurrent position: {current}",



            current.ToString());



        if (input == null || !int.TryParse(input.Trim(), out int pos)) return;



        int targetIdx = Math.Clamp(pos - 1, 0, total - 1);



        int from = _allTabs.IndexOf(tab);



        if (from == targetIdx) return;



        _allTabs.RemoveAt(from);



        _allTabs.Insert(targetIdx, tab);



        ReflowTabs();



    }



    private void Switcher_TabBringToTop(TabViewModel tab)



    {



        int from = _allTabs.IndexOf(tab);



        if (from <= 0) return;



        _allTabs.RemoveAt(from);



        _allTabs.Insert(0, tab);



        ReflowTabs();



    }



    private void Switcher_TabMuteToggle(TabViewModel tab)



    {



        if (!_tabViews.TryGetValue(tab, out var bv)) return;



        var core = bv.MainWebView?.CoreWebView2;



        if (core == null) return;



        core.IsMuted = !core.IsMuted;



        tab.IsMuted  = core.IsMuted;



    }



    private void Switcher_TabSleepToggle(TabViewModel tab)



    {



        if (tab.IsSleeping) WakeTab(tab);



        else if (!tab.IsPlayingAudio && !tab.NeverSleep) SleepTab(tab);



    }



    private void Switcher_MultiDuplicate(IReadOnlyList<TabViewModel> tabs)



    {



        foreach (var tab in tabs)



        {



            CreateNewTab(tab.Url);



            var newTab = _allTabs.LastOrDefault();



            if (newTab != null && newTab != tab)



            {



                int from = _allTabs.IndexOf(newTab);



                int to   = _allTabs.IndexOf(tab) + 1;



                if (from >= 0 && to <= _allTabs.Count && from != to)



                {



                    _allTabs.RemoveAt(from);



                    _allTabs.Insert(Math.Min(to, _allTabs.Count), newTab);



                }



            }



        }



        ReflowTabs();



    }



    private void Switcher_MultiRename(IReadOnlyList<TabViewModel> tabs)



    {



        if (tabs.Count == 0) return;



        string? newTitle = ShowInputDialog("Rename All Selected Tabs",



            $"Enter a name for all {tabs.Count} selected tabs:", tabs[0].Title);



        if (string.IsNullOrWhiteSpace(newTitle)) return;



        foreach (var tab in tabs)



        {



            tab.Title = newTitle.Trim();



            tab.HasCustomTitle = true;



        }



    }



    private void Switcher_MultiBringToTop(IReadOnlyList<TabViewModel> tabs)



    {



        var ordered = tabs.OrderBy(t => _allTabs.IndexOf(t)).ToList();



        foreach (var t in ordered) _allTabs.Remove(t);



        for (int i = ordered.Count - 1; i >= 0; i--)



            _allTabs.Insert(0, ordered[i]);



        ReflowTabs();



    }



    private void Switcher_MultiSendToEnd(IReadOnlyList<TabViewModel> tabs)



    {



        var ordered = tabs.OrderBy(t => _allTabs.IndexOf(t)).ToList();



        foreach (var t in ordered) _allTabs.Remove(t);



        foreach (var t in ordered) _allTabs.Add(t);



        ReflowTabs();



    }



    private void Switcher_MultiGroup(IReadOnlyList<TabViewModel> tabs)



    {



        if (tabs.Count < 2) return;



        string? existingGroup = null;



        if (tabs.All(t => t.Title.StartsWith("[") && t.Title.Contains("] ")))



        {



            var gname = tabs[0].Title[1..tabs[0].Title.IndexOf("] ")].Trim();



            if (tabs.All(t => t.Title.StartsWith($"[{gname}] ")))



                existingGroup = gname;



        }



        string? groupName = ShowInputDialog("Group Tabs",



            $"Enter a group name for {tabs.Count} tabs:", existingGroup ?? "Group");



        if (string.IsNullOrWhiteSpace(groupName)) return;



        var anchor = tabs[0];



        int insertIdx = _allTabs.IndexOf(anchor) + 1;



        for (int i = 1; i < tabs.Count; i++)



        {



            _allTabs.Remove(tabs[i]);



            _allTabs.Insert(Math.Min(insertIdx++, _allTabs.Count), tabs[i]);



        }



        foreach (var tab in tabs)



        {



            string baseTitle = tab.Title;



            if (baseTitle.StartsWith("[") && baseTitle.Contains("] "))



                baseTitle = baseTitle[(baseTitle.IndexOf("] ") + 2)..];



            tab.Title = $"[{groupName.Trim()}] {baseTitle}";



            tab.HasCustomTitle = true;



        }



        ReflowTabs();



    }



    private void Switcher_MultiSleepAll(IReadOnlyList<TabViewModel> tabs)



    {



        foreach (var tab in tabs)



            if (!tab.IsSleeping && !tab.NeverSleep) SleepTab(tab);



    }



    private void Switcher_MultiWakeAll(IReadOnlyList<TabViewModel> tabs)



    {



        foreach (var tab in tabs)



            if (tab.IsSleeping) WakeTab(tab);



    }



    private void SubscribeSwitcherEvents(Views.TabSwitcherWindow win)



    {



        win.TabDuplicateRequested      += Switcher_TabDuplicate;



        win.TabRenameRequested         += Switcher_TabRename;



        win.TabChangePositionRequested += Switcher_TabChangePosition;



        win.TabBringToTopRequested     += Switcher_TabBringToTop;



        win.TabMuteToggleRequested     += Switcher_TabMuteToggle;



        win.TabSleepToggleRequested    += Switcher_TabSleepToggle;



        win.MultiDuplicateRequested    += Switcher_MultiDuplicate;



        win.MultiRenameRequested       += Switcher_MultiRename;



        win.MultiBringToTopRequested   += Switcher_MultiBringToTop;



        win.MultiSendToEndRequested    += Switcher_MultiSendToEnd;



        win.MultiGroupRequested        += Switcher_MultiGroup;



        win.MultiSleepAllRequested     += Switcher_MultiSleepAll;



        win.MultiWakeAllRequested      += Switcher_MultiWakeAll;



    }



    public void ApplyNarrowWindowMode()



    {



        int mode      = SettingsService.Current.NarrowWindowMode;



        int threshold = SettingsService.Current.NarrowWindowThresholdPx;



        if (mode == 0)



        {



            this.MinWidth  = Math.Max(400, threshold);



            if (_isNarrowMode) { _isNarrowMode = false; HeaderContainer.Visibility = Visibility.Visible; MobileHeaderContainer.Visibility = Visibility.Collapsed; ListTabs.Visibility = Visibility.Visible; BtnCompactTabsBadge.Visibility = Visibility.Collapsed; }



            return;



        }



        bool shouldBeNarrow = mode == 2 || (mode == 1 && ActualWidth < threshold);



        if (shouldBeNarrow == _isNarrowMode) return;



        _isNarrowMode                  = shouldBeNarrow;



        HeaderContainer.Visibility     = shouldBeNarrow ? Visibility.Collapsed : Visibility.Visible;



        MobileHeaderContainer.Visibility = shouldBeNarrow ? Visibility.Visible : Visibility.Collapsed;



        // Tab list is inside the normal header; keep it for when we restore



        ListTabs.Visibility            = Visibility.Visible;



        BtnCompactTabsBadge.Visibility = Visibility.Collapsed;



        if (shouldBeNarrow) RefreshMobileTabBadge();



        else                MobileHeaderContainer.Visibility = Visibility.Collapsed;



    }



    private void RefreshCompactBadge()



    {



        int count = _allTabs?.Count ?? 0;



        BtnCompactTabsBadge.Content = $"🗂 {count}";



    }



    private void RefreshMobileTabBadge()



    {



        int count = _allTabs?.Count ?? 0;



        MBtnTabBadge.Content = $"🗂 {count}";



    }



    private DateTime _tabSwitcherClosedUtc = DateTime.MinValue;

    private void BtnCompactTabsBadge_Click(object sender, RoutedEventArgs e)
    {
        if (_tabSwitcherWindow != null) { _tabSwitcherWindow.Close(); return; }
        if ((DateTime.UtcNow - _tabSwitcherClosedUtc).TotalMilliseconds < 250) return;

        OpenTabSwitcherPersistent();
    }



    private void OpenTabSwitcherPersistent()



    {



        if (_tabSwitcherWindow != null) { _tabSwitcherWindow.Activate(); return; }



        if (_allTabs.Count == 0) return;



        var cur = GetCurrentTabViewModel();



        int startIndex = cur != null ? _allTabs.IndexOf(cur) : 0;



        var win = new Views.TabSwitcherWindow(



            tabs:         new System.Collections.Generic.List<TabViewModel>(_allTabs),



            initialIndex: startIndex,



            captureFunc:  CaptureTabSnapshotAsync,



            persistent:   true



        );



        win.TabCommitted += idx =>



        {



            _tabSwitcherWindow = null;



            var target = idx < _allTabs.Count ? _allTabs[idx] : null;



            if (target == null) return;



            if (Tabs.Contains(target))              ListTabs.SelectedItem         = target;



            else if (OverflowTabs.Contains(target)) ListOverflowTabs.SelectedItem = target;



        };



        win.TabCloseRequested += vm => CloseTab(vm);



        win.Cancelled += () => { _tabSwitcherWindow = null; };



        win.Closed    += (_, _) => { _tabSwitcherWindow = null; _tabSwitcherClosedUtc = DateTime.UtcNow; };



        SubscribeSwitcherEvents(win);



        _tabSwitcherWindow = win;



        win.Show();



        _ = PreWarmSwitcherThumbnailsAsync(new System.Collections.Generic.List<TabViewModel>(_allTabs), startIndex);



    }



    private async Task BackgroundCaptureAfterNavAsync(TabViewModel tab)



    {



        await Task.Delay(2000);



        if (!_tabViews.ContainsKey(tab) || tab.IsSleeping || tab.IsLoading) return;



        tab.Thumbnail = null;



        var diskPath = GetThumbCachePath(tab);



        if (diskPath != null) { try { File.Delete(diskPath); } catch { } }



        await CaptureTabSnapshotAsync(tab);



    }



    private string? GetThumbCachePath(TabViewModel tab)



    {



        if (string.IsNullOrEmpty(tab.Url) || tab.Url == "about:blank") return null;



        string urlHash = Math.Abs(tab.Url.GetHashCode()).ToString("X8");



        return Path.Combine(Path.GetTempPath(), "HorizonThumb", $"{tab.TabId:N}_{urlHash}.png");



    }



        public static bool IsSidebarAnimating { get; set; } = false;
    internal const string TrackPrevScript = "(() => { const s=['ytmusic-player-bar .previous-button','.ytp-prev-button','[data-testid=\"previous-button\"]','.skipControl__previous','tp-yt-paper-icon-button#previous-button','.previous-button','[aria-label=\"Previous\"]','[aria-label=\"Previous track\"]','[title=\"Previous\"]']; for(const q of s){const b=document.querySelector(q); if(b){b.click();return;}} const m=document.querySelector('video,audio'); if(m)m.currentTime=0; })()";
    internal const string TrackNextScript = "(() => { const s=['ytmusic-player-bar .next-button','.ytp-next-button','[data-testid=\"next-button\"]','.skipControl__next','tp-yt-paper-icon-button#next-button','.next-button','[aria-label=\"Next\"]','[aria-label=\"Next track\"]','[title=\"Next\"]']; for(const q of s){const b=document.querySelector(q); if(b){b.click();return;}} const m=document.querySelector('video,audio'); if(m&&isFinite(m.duration))m.currentTime=m.duration-0.1; })()";
    private int _sidebarToggleGeneration;



    public TabViewModel? CurrentTab => GetCurrentTabViewModel();



    public Controls.BrowserView? GetBrowserViewForTab(TabViewModel tab) => _tabViews.TryGetValue(tab, out var bv) ? bv : null;



    private ImageSource? RenderHomeSnapshot(Controls.BrowserView browser)
    {
        try
        {
            var home = browser.NativeHomePage;
            double w = home.ActualWidth;
            double h = home.ActualHeight;
            if (w < 2 || h < 2) return null;
            var presentation = PresentationSource.FromVisual(home);
            double scaleX = presentation?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = presentation?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            int pixelW = Math.Max(1, (int)Math.Round(w * scaleX * 0.25));
            int pixelH = Math.Max(1, (int)Math.Round(h * scaleY * 0.25));
            var target = new System.Windows.Media.Imaging.RenderTargetBitmap(pixelW, pixelH, 24 * scaleX, 24 * scaleY, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(
                    new VisualBrush(home)
                    {
                        Stretch = Stretch.None,
                        AlignmentX = AlignmentX.Left,
                        AlignmentY = AlignmentY.Top
                    },
                    null,
                    new Rect(0, 0, w, h));
            }
            target.Render(visual);
            target.Freeze();
            return target;
        }
        catch (Exception ex)
        {
            LogService.Write("SWITCHER", $"Home snapshot failed: {ex.Message}");
            return null;
        }
    }

    internal async Task<ImageSource?> CaptureTabSnapshotAsync(TabViewModel tab)



    {



        try



        {



            if (_tabViews.TryGetValue(tab, out var homeBrowser) && homeBrowser.IsHomeActive)
            {
                var homeSnap = RenderHomeSnapshot(homeBrowser);
                if (homeSnap != null) tab.Thumbnail = homeSnap;
                return tab.Thumbnail;
            }
            if (tab.Thumbnail != null) return tab.Thumbnail;



            var diskPath = GetThumbCachePath(tab);



            if (diskPath != null && File.Exists(diskPath))



            {



                var diskBmp = new System.Windows.Media.Imaging.BitmapImage();



                diskBmp.BeginInit();



                using var diskFs = File.OpenRead(diskPath);



                diskBmp.StreamSource = diskFs;



                diskBmp.CacheOption  = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;



                diskBmp.EndInit();



                diskBmp.Freeze();



                tab.Thumbnail = diskBmp;



                return diskBmp;



            }



            if (!_tabViews.TryGetValue(tab, out var browser)) return null;



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return null;



            var ms          = new System.IO.MemoryStream();



            var captureTask = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);



            var timeoutTask = Task.Delay(2500);



            if (await Task.WhenAny(captureTask, timeoutTask) == timeoutTask)



            {



                _ = captureTask.ContinueWith(t => { _ = t.Exception; ms.Dispose(); }, TaskContinuationOptions.None);



                LogService.Write("SWITCHER", $"Snapshot timed out for: {tab.DisplayTitle}");



                return null;



            }



            await captureTask;



            ms.Position = 0;



            var bmp = new System.Windows.Media.Imaging.BitmapImage();



            bmp.BeginInit();



            bmp.CacheOption  = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;



            bmp.StreamSource = ms;



            bmp.EndInit();



            bmp.Freeze();



            ms.Dispose();



            tab.Thumbnail = bmp;



            if (diskPath != null)



            {



                try



                {



                    Directory.CreateDirectory(Path.GetDirectoryName(diskPath)!);



                    using var fs  = File.Create(diskPath);



                    var encoder   = new System.Windows.Media.Imaging.PngBitmapEncoder();



                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));



                    encoder.Save(fs);



                }



                catch { }



            }



            return bmp;



        }



        catch (Exception ex)



        {



            LogService.Write("SWITCHER", $"Snapshot failed: {ex.Message}");



            return null;



        }



    }



    private async void HandleMediaStateChanged(TabViewModel tab, Controls.BrowserView browser)



    {



        bool isAudioReported = browser.MainWebView.CoreWebView2?.IsDocumentPlayingAudio == true;



        bool isPlaying = isAudioReported;



        if (isAudioReported)



        {



            try



            {



                var core = browser.MainWebView.CoreWebView2;



                if (core != null)



                {



                    string check = await core.ExecuteScriptAsync(



                        "(() => { const m = [...document.querySelectorAll('video,audio')].filter(x => !x.paused && !x.ended && x.readyState > 2); if(m.length===0) return '{\"isPlaying\":false}'; const hasVid = m.some(x => x.tagName === 'VIDEO' && x.videoWidth > 0); return JSON.stringify({isPlaying:true, hasVideo:hasVid}); })()");



                    



                    if (check != "null" && !string.IsNullOrEmpty(check))



                    {



                        try 



                        {



                            var unescaped = System.Text.Json.JsonSerializer.Deserialize<string>(check);



                            var st = System.Text.Json.JsonDocument.Parse(unescaped!);



                            isPlaying = st.RootElement.GetProperty("isPlaying").GetBoolean();



                            if (isPlaying && st.RootElement.TryGetProperty("hasVideo", out var hv))



                                tab.HasVideo = hv.GetBoolean();



                        }



                        catch { isPlaying = false; }



                    }



                }



            }



            catch { }



        }



        tab.IsPlayingAudio = isPlaying;



        Dispatcher.Invoke(RefreshWidgetDisplay);



        if (isPlaying)



        {



            tab.IsMediaPaused = false;



            try



            {



                var mediaUrl = browser.MainWebView?.Source?.ToString();



                if (!string.IsNullOrEmpty(mediaUrl))



                    tab.MediaOriginHost = new Uri(mediaUrl).Host;



                if (tab.MediaDeactivationTimer != null)



                {



                    tab.MediaDeactivationTimer.Stop();



                    tab.MediaDeactivationTimer = null;



                }



            }



            catch { }



            try



            {



                if (browser.MainWebView?.CoreWebView2 != null)



                {



                    if (tab.HasCustomVolume)
                    {
                        await browser.MainWebView.CoreWebView2.ExecuteScriptAsync(
                            $"(() => {{ const v = document.querySelector('video, audio'); if(v) {{ v.muted = {(tab.IsMuted ? "true" : "false")}; v.volume = {tab.Volume.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}; }} }})()");
                    }
                    else if (tab.IsMuted)
                    {
                        await browser.MainWebView.CoreWebView2.ExecuteScriptAsync(
                            $"(() => {{ const v = document.querySelector('video, audio'); if(v) {{ v.muted = true; }} }})()");
                    }



                        



                    if (tab.IsAudioOnlyMode)



                    {



                        await browser.MainWebView.CoreWebView2.ExecuteScriptAsync("(() => { document.querySelectorAll('video').forEach(v => v.style.opacity = '0'); })()");



                    }



                    _ = UpdateTabMediaMetadataAsync(tab, browser);



                }



            }



            catch { }



            if (tab.MediaTabOriginalIndex < 0)



            {



                tab.MediaTabOriginalIndex = _allTabs.IndexOf(tab);



                



                int maxPrimary = GetMaxPrimaryTabs();



                int currentIndex = _allTabs.IndexOf(tab);



                if (currentIndex >= maxPrimary)



                {



                    int targetIndex = -1;



                    for (int i = maxPrimary - 1; i >= 0; i--)



                    {



                        if (!_allTabs[i].IsPlayingAudio)



                        {



                            targetIndex = i;



                            break;



                        }



                    }



                    if (targetIndex != -1)



                    {



                        _allTabs.Remove(tab);



                        _allTabs.Insert(targetIndex, tab);



                    }



                }



                var previouslySelected = GetCurrentTabViewModel();



                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>



                {



                    ReflowTabs();



                    if (previouslySelected != null && previouslySelected != tab)



                    {



                        if (Tabs.Contains(previouslySelected))              ListTabs.SelectedItem         = previouslySelected;



                        else if (OverflowTabs.Contains(previouslySelected)) ListOverflowTabs.SelectedItem = previouslySelected;



                        if (_tabViews.TryGetValue(previouslySelected, out var prevView))



                            prevView.Visibility = Visibility.Visible;



                    }



                    else



                    {



                        if (Tabs.Contains(tab))              ListTabs.SelectedItem         = tab;



                        else if (OverflowTabs.Contains(tab)) ListOverflowTabs.SelectedItem = tab;



                    }



                });



            }



            StartColorAnimation(tab);



            _ = RefreshMediaTabPaletteAsync(tab, browser);



        }



        else



        {



            tab.IsMediaPaused = true;



            StopColorAnimation(tab, fadeOut: true);



        }



    }



    private async Task RefreshThumbnailPaletteAsync(TabViewModel tab, Controls.BrowserView browser)



    {



        if (browser.MainWebView?.CoreWebView2 == null || !tab.IsPlayingAudio) return;



        try



        {



            string js = @"(() => {



                const v = document.querySelector('video');



                if (!v || v.videoWidth === 0) return null;



                const c = document.createElement('canvas');



                c.width = 128; c.height = 72;



                c.getContext('2d').drawImage(v, 0, 0, c.width, c.height);



                return c.toDataURL('image/jpeg', 0.5);



            })()";



            string res = await browser.MainWebView.CoreWebView2.ExecuteScriptAsync(js);



            if (!string.IsNullOrEmpty(res) && res != "null")



            {



                string b64 = System.Text.Json.JsonSerializer.Deserialize<string>(res) ?? "";



                var extracted = await Core.TabColorPaletteExtractor.ExtractFromBase64Async(b64);



                if (extracted.Count > 0)



                {



                    if (tab.PaletteColors.Count >= 2 && tab.ColorAnimTimer != null) { tab.PrevPaletteColors = tab.PaletteColors; tab.PaletteBlendT = 0.0; }



                    tab.PaletteColors = extracted;



                    tab.SingleColorBrush = new SolidColorBrush(extracted[0]);



                }



            }



        }



        catch { }



    }



    private async Task RefreshMediaTabPaletteAsync(TabViewModel tab, Controls.BrowserView browser)



    {



        try



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null || tab.IsSleeping) return;



            string res = await core.ExecuteScriptAsync(@"(() => {



                if (!location.hostname.includes('youtube.com')) {



                    const hzArt = navigator.mediaSession?.metadata?.artwork;



                    if (hzArt && hzArt.length) {



                        const hzBest = hzArt[hzArt.length - 1];



                        if (hzBest?.src?.startsWith('http')) return hzBest.src;



                    }



                }



                const ytmList = document.querySelectorAll('ytmusic-player-bar img.image, ytmusic-player-bar yt-img-shadow img, #song-image yt-img-shadow img, #song-image img, ytmusic-player-bar img');



                for (const ytm of ytmList) {



                    const s = ytm.currentSrc || ytm.src || '';



                    if (s.startsWith('http')) return s.replace(/=w\d+-h\d+[^&]*$/, '=w544-h544-l90-rj');



                }



                const sp = document.querySelector('[data-testid=""CoverSlotExpanded""] img, .cover-art img');



                if (sp?.src?.startsWith('http')) return sp.src;



                const sc = document.querySelector('.playbackSoundBadge__artworkLink img, .sc-artwork img');



                if (sc?.src?.startsWith('http')) return sc.src;



                const msArt = navigator.mediaSession?.metadata?.artwork;



                if (msArt && msArt.length) {



                    const msBest = msArt[msArt.length - 1];



                    if (msBest?.src?.startsWith('http')) return msBest.src;



                }



                const og = document.querySelector('meta[property=""og:image""]')?.content;



                if (og?.startsWith('http')) return og;



                return null;



            })()");



            if (string.IsNullOrEmpty(res) || res == "null") return;



            string imgUrl = System.Text.Json.JsonSerializer.Deserialize<string>(res) ?? "";



            if (string.IsNullOrEmpty(imgUrl)) return;



            var colors = await Core.TabColorPaletteExtractor.ExtractFromImageUrlAsync(imgUrl);



            if (colors.Count < 2) return;



            if (tab.PaletteColors.Count >= 2 && tab.ColorAnimTimer != null) { tab.PrevPaletteColors = tab.PaletteColors; tab.PaletteBlendT = 0.0; }



            tab.PaletteColors = colors;



            tab.SingleColorBrush = new SolidColorBrush(colors[0]);



            // If already animating, swap the palette — blend transition is handled in the tick.



            if (tab.ColorAnimTimer == null)



                StartColorAnimation(tab);



        }



        catch { }



    }



    private void UpdateTabPalette(TabViewModel tab, string paletteJson)



    {



        var colors = new List<System.Windows.Media.Color>();



        try



        {



            if (paletteJson != "null" && !string.IsNullOrEmpty(paletteJson))



            {



                var rawList = System.Text.Json.JsonSerializer.Deserialize<List<string>>(paletteJson);



                if (rawList != null)



                {



                    foreach (var raw in rawList)



                    {



                        var c = ParseCssColor(raw);



                        if (c.HasValue) colors.Add(c.Value);



                    }



                }



            }



        }



        catch { }



        if (colors.Count == 0 && !string.IsNullOrEmpty(tab.Url))



        {



            try



            {



                var host = new Uri(tab.Url).Host;



                int seed = host.Aggregate(0, (acc, ch) => acc * 31 + ch);



                double baseHue = Math.Abs(seed % 360) / 360.0;



                colors.Add(HslToRgb(baseHue, 0.75, 0.50));



                colors.Add(HslToRgb((baseHue + 0.33) % 1.0, 0.75, 0.50));



                colors.Add(HslToRgb((baseHue + 0.66) % 1.0, 0.75, 0.50));



            }



            catch { }



        }



        if (colors.Count == 0) return;



        for (int i = 0; i < colors.Count; i++)



        {



            RgbToHsl(colors[i], out double h, out double s, out double l);



            s = Math.Max(s, 0.65);



            l = Math.Max(0.40, Math.Min(0.62, l));



            colors[i] = HslToRgb(h, s, l);



        }



        if (colors.Count == 1)



        {



            RgbToHsl(colors[0], out double h, out double s, out double l);



            colors.Add(HslToRgb((h + 0.30) % 1.0, s, l));



            colors.Add(HslToRgb((h + 0.60) % 1.0, s, l));



        }



        else if (colors.Count == 2)



        {



            RgbToHsl(colors[0], out double h, out _, out _);



            colors.Add(HslToRgb((h + 0.50) % 1.0, 0.70, 0.52));



        }



        tab.PaletteColors = colors;



        tab.SingleColorBrush = colors.Count > 0 



            ? new SolidColorBrush(colors[0]) 



            : new SolidColorBrush(Color.FromRgb(80, 80, 80));



    }



    private static System.Windows.Media.Color? ParseCssColor(string raw)



    {



        if (string.IsNullOrEmpty(raw)) return null;



        raw = raw.Trim();



        try



        {



            if (raw.StartsWith("#"))



                return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(raw);



            if (raw.StartsWith("rgb"))



            {



                var inner = raw.Substring(raw.IndexOf('(') + 1).TrimEnd(')');



                var parts = inner.Split(',');



                if (parts.Length >= 3 &&



                    byte.TryParse(parts[0].Trim(), out byte r) &&



                    byte.TryParse(parts[1].Trim(), out byte g) &&



                    byte.TryParse(parts[2].Trim().Split('.')[0], out byte b))



                    return System.Windows.Media.Color.FromRgb(r, g, b);



            }



        }



        catch { }



        return null;



    }



    private const double PaletteTickMs        = 28.0;



    private static double PaletteSampleRateSec => SettingsService.Current.PaletteSampleRateSec > 0 ? SettingsService.Current.PaletteSampleRateSec : 0.9;



    private static readonly double[] _bandFreq = { 0.15, 0.40, 0.75 };



    private static readonly double[] _bandPhase = { 0.0, 1.1, 2.4 };



    private void StartColorAnimation(TabViewModel tab)



    {



        if (tab.ColorAnimTimer != null) return;



        if (tab.PaletteColors.Count < 2) return;



        tab.ColorAnimT   = 0.0;



        tab.ColorAnimPhase = 0;



        tab.VizTime      = 0.0;



        tab.VizSmoothedAmps = new double[3];



        tab.ColorAnimFade = 0.0; 



        const double phaseStep     = 0.006;



        double ticksPerSample      = PaletteSampleRateSec * 1000.0 / PaletteTickMs;



        double paletteBlendStep    = 1.0 / (ticksPerSample * 0.90);



        double fadeStep            = 1.0 / (ticksPerSample * 0.45);



        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PaletteTickMs) }; 



        timer.Tick += (s, e) =>



        {



            var palette = tab.PaletteColors;



            if (palette.Count < 2) return;



            int n = palette.Count;



            tab.ColorAnimT += phaseStep;



            if (tab.ColorAnimT >= 1.0)



            {



                tab.ColorAnimT = 0.0;



                tab.ColorAnimPhase = (tab.ColorAnimPhase + 1) % n;



            }



            tab.VizTime += 1.0; 



            if (tab.ColorAnimFade < 1.0)



            {



                tab.ColorAnimFade = Math.Min(1.0, tab.ColorAnimFade + fadeStep);



            }



            double fadeAlpha = tab.ColorAnimFade;



            double t  = tab.ColorAnimT;



            double vt = tab.VizTime;



            int    p  = tab.ColorAnimPhase;



            var baseC0 = LerpColor(palette[p % n],         palette[(p + 1) % n], t);



            var baseC1 = LerpColor(palette[(p + 1) % n],   palette[(p + 2) % n], t);



            var baseC2 = LerpColor(palette[(p + 2) % n],   palette[p % n],       t);



            if (tab.PrevPaletteColors != null && tab.PrevPaletteColors.Count >= 2)



            {



                double bt = tab.PaletteBlendT;



                if (bt < 1.0)



                {



                    bt = Math.Min(1.0, bt + paletteBlendStep);



                    tab.PaletteBlendT = bt;



                    int pn = tab.PrevPaletteColors.Count;



                    var prevC0 = LerpColor(tab.PrevPaletteColors[p % pn],         tab.PrevPaletteColors[(p + 1) % pn], t);



                    var prevC1 = LerpColor(tab.PrevPaletteColors[(p + 1) % pn],   tab.PrevPaletteColors[(p + 2) % pn], t);



                    var prevC2 = LerpColor(tab.PrevPaletteColors[(p + 2) % pn],   tab.PrevPaletteColors[p % pn],       t);



                    baseC0 = LerpColor(prevC0, baseC0, bt);



                    baseC1 = LerpColor(prevC1, baseC1, bt);



                    baseC2 = LerpColor(prevC2, baseC2, bt);



                }



                else



                {



                    tab.PrevPaletteColors = null;



                }



            }



            double amp0 = ComputeBandAmplitude(vt, _bandFreq[0], _bandPhase[0]);



            double amp1 = ComputeBandAmplitude(vt, _bandFreq[1], _bandPhase[1]);



            double amp2 = ComputeBandAmplitude(vt, _bandFreq[2], _bandPhase[2]);



            const double smoothAlpha = 0.88;



            var sa = tab.VizSmoothedAmps;



            sa[0] += (amp0 - sa[0]) * smoothAlpha;



            sa[1] += (amp1 - sa[1]) * smoothAlpha;



            sa[2] += (amp2 - sa[2]) * smoothAlpha;



            amp0 = sa[0];



            amp1 = sa[1];



            amp2 = sa[2];



            var c0 = ModulateVisualizerColor(baseC0, amp0);



            var c1 = ModulateVisualizerColor(baseC1, amp1);



            var c2 = ModulateVisualizerColor(baseC2, amp2);



            c0.A = (byte)(255 * fadeAlpha);



            c1.A = (byte)((190 + (int)(amp1 * 65)) * fadeAlpha);  



            c2.A = (byte)(255 * fadeAlpha);



            tab.AnimatedBrush.GradientStops[0].Color = c0;



            tab.AnimatedBrush.GradientStops[1].Color = c1;



            tab.AnimatedBrush.GradientStops[2].Color = c2;



            double midOffset = 0.25 + 0.5 * ((Math.Sin(vt * 0.031) * 0.5) + 0.5);



            tab.AnimatedBrush.GradientStops[1].Offset = midOffset;



            double lum = GetLuminance(c0) * 0.5 + GetLuminance(c1) * 0.3 + GetLuminance(c2) * 0.2;



            System.Windows.Media.Color fg;



            if (lum > 0.45)



            {



                RgbToHsl(c0, out double h, out _, out _);



                fg = HslToRgb(h, 0.25, 0.10);



            }



            else



            {



                fg = System.Windows.Media.Color.FromRgb(240, 240, 235);



            }



            tab.TitleForeground.Color = fg;



            if (tab.IsPlayingAudio)



                MediaBridge.PublishGradient(c0, c1, c2, midOffset);



        };



        timer.Start();



        tab.ColorAnimTimer = timer;



        if (tab.PaletteRefreshTimer == null)



        {



            var prt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(PaletteSampleRateSec) };



            prt.Tick += async (_, _) =>



            {



                if (!tab.HasEverPlayedAudio || !_tabViews.TryGetValue(tab, out var bv)) return;



                await RefreshMediaTabPaletteAsync(tab, bv);



                if (MusicSites.IsMusicHost(bv.MainWebView?.Source?.Host))



                    await UpdateTabMediaMetadataAsync(tab, bv);



            };



            prt.Start();



            tab.PaletteRefreshTimer = prt;



        }



    }



    private static double ComputeBandAmplitude(double tick, double freq, double phase)



    {



        double primary   = (Math.Sin(tick * freq + phase) + 1.0) * 0.5;             



        double harmonic  = (Math.Sin(tick * freq * 1.4 + phase * 0.7) + 1.0) * 0.5; 



        double noise     = _vizRng.NextDouble();



        return (primary * 0.70 + harmonic * 0.20 + noise * 0.10) * 0.200;



    }



    private static System.Windows.Media.Color ModulateVisualizerColor(



        System.Windows.Media.Color baseColor, double amplitude)



    {



        RgbToHsl(baseColor, out double h, out double s, out double l);



        s = Math.Min(1.0, s * (0.55 + amplitude * 0.90));



        l = Math.Max(0.18, Math.Min(0.78, l * (0.45 + amplitude * 1.10)));



        return HslToRgb(h, s, l);



    }



    private void StopColorAnimation(TabViewModel tab, bool fadeOut = false)



    {



        if (tab.ColorAnimTimer == null) return;



        tab.ColorAnimTimer.Stop();



        tab.ColorAnimTimer = null;



        if (tab.PaletteRefreshTimer != null)



        {



            tab.PaletteRefreshTimer.Stop();



            tab.PaletteRefreshTimer = null;



        }



        tab.PrevPaletteColors = null;



        if (fadeOut)



        {



            int steps = 8;



            int stepIndex = 0;



            var fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };



            fade.Tick += (s, e) =>



            {



                stepIndex++;



                double alpha = 1.0 - (stepIndex / (double)steps);



                byte a = (byte)(alpha * 210);



                foreach (var stop in tab.AnimatedBrush.GradientStops)



                    stop.Color = System.Windows.Media.Color.FromArgb(a, stop.Color.R, stop.Color.G, stop.Color.B);



                if (stepIndex >= steps)



                {



                    fade.Stop();



                    foreach (var stop in tab.AnimatedBrush.GradientStops)



                        stop.Color = Colors.Transparent;



                    tab.AnimatedBrush.GradientStops[1].Offset = 0.5;



                    tab.TitleForeground.Color = TabViewModel.BaseTitleColor;



                }



            };



            fade.Start();



        }



        else



        {



            foreach (var stop in tab.AnimatedBrush.GradientStops)



                stop.Color = Colors.Transparent;



            tab.AnimatedBrush.GradientStops[1].Offset = 0.5;



            tab.TitleForeground.Color = Colors.White;



        }



    }



    private static System.Windows.Media.Color LerpColor(



        System.Windows.Media.Color a, System.Windows.Media.Color b, double t)



    {



        double s = t * t * (3 - 2 * t); 



        return System.Windows.Media.Color.FromArgb(



            (byte)(a.A + (b.A - a.A) * s),



            (byte)(a.R + (b.R - a.R) * s),



            (byte)(a.G + (b.G - a.G) * s),



            (byte)(a.B + (b.B - a.B) * s));



    }



    private static double GetLuminance(System.Windows.Media.Color c)



    {



        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;



        r = r < 0.04045 ? r / 12.92 : Math.Pow((r + 0.055) / 1.055, 2.4);



        g = g < 0.04045 ? g / 12.92 : Math.Pow((g + 0.055) / 1.055, 2.4);



        b = b < 0.04045 ? b / 12.92 : Math.Pow((b + 0.055) / 1.055, 2.4);



        return 0.2126 * r + 0.7152 * g + 0.0722 * b;



    }



    private static void RgbToHsl(System.Windows.Media.Color c,



        out double h, out double s, out double l)



    {



        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;



        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));



        l = (max + min) / 2.0;



        if (max == min) { h = s = 0; return; }



        double d = max - min;



        s = l > 0.5 ? d / (2 - max - min) : d / (max + min);



        if      (max == r) h = ((g - b) / d + (g < b ? 6 : 0)) / 6.0;



        else if (max == g) h = ((b - r) / d + 2) / 6.0;



        else               h = ((r - g) / d + 4) / 6.0;



    }



    private static System.Windows.Media.Color HslToRgb(double h, double s, double l)



    {



        double r, g, b;



        if (s == 0) { r = g = b = l; }



        else



        {



            double q = l < 0.5 ? l * (1 + s) : l + s - l * s;



            double p = 2 * l - q;



            r = Hue2Rgb(p, q, h + 1.0 / 3);



            g = Hue2Rgb(p, q, h);



            b = Hue2Rgb(p, q, h - 1.0 / 3);



        }



        return System.Windows.Media.Color.FromRgb(



            (byte)(r * 255), (byte)(g * 255), (byte)(b * 255));



    }



    private static double Hue2Rgb(double p, double q, double t)



    {



        if (t < 0) t += 1; if (t > 1) t -= 1;



        if (t < 1.0 / 6) return p + (q - p) * 6 * t;



        if (t < 1.0 / 2) return q;



        if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;



        return p;



    }



    // Prevents right-click on any media playback button from opening the tab's context menu.



    // PreviewMouseRightButtonUp tunnels before WPF's context-menu trigger fires.



    private void HoverMediaPanel_SuppressContextMenu(object sender, MouseButtonEventArgs e)



        => e.Handled = true;



    private async void BtnMediaPlayPause_Click(object sender, RoutedEventArgs e)



    {



        e.Handled = true;



        if (sender is Button btn && btn.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return;



            await core.ExecuteScriptAsync(



                "(() => { const m = document.querySelector('video, audio'); if(m) { if(m.paused) m.play().catch(()=>{}); else m.pause(); } })()");



        }



    }



    private void BtnMediaMute_Click(object sender, RoutedEventArgs e)



    {



        e.Handled = true;



        if (sender is Button btn && btn.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return;



            // Use CoreWebView2.IsMuted so the state stays in sync with the IsMutedChanged event



            core.IsMuted = !core.IsMuted;



            tab.IsMuted = core.IsMuted;



        }



    }



    private async void BtnMediaBack_Click(object sender, RoutedEventArgs e)



    {



        e.Handled = true;



        if (sender is Button btn && btn.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return;



            await core.ExecuteScriptAsync(



                "(() => { const v = document.querySelector('video'); if(v) v.currentTime = Math.max(0, v.currentTime - 10); })()");



        }



    }



    private async void BtnMediaForward_Click(object sender, RoutedEventArgs e)



    {



        e.Handled = true;



        if (sender is Button btn && btn.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return;



            await core.ExecuteScriptAsync(



                "(() => { const v = document.querySelector('video'); if(v) v.currentTime = Math.min(v.duration || v.currentTime, v.currentTime + 10); })()");



        }



    }



    private async void BtnMediaBack_RightClick(object sender, MouseButtonEventArgs e)



    {



        System.Diagnostics.Debug.WriteLine("[RCLICK] BtnMediaBack_RightClick fired.");



        e.Handled = true;



        if (sender is Button btn && btn.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return;



            // Right-click ⏮ = Previous Track (Spotify, YouTube Music, YouTube Playlist, SoundCloud, HTML5 fallback)



            await core.ExecuteScriptAsync(@"(() => {



                // 1. Spotify Web



                const spotify = document.querySelector('button[data-testid=""control-button-skip-back""]');



                if (spotify) { spotify.click(); return; }



                // 2. YouTube Music



                const ytMusic = document.querySelector('ytmusic-player-bar .previous-button, #previous-button');



                if (ytMusic) {



                    (ytMusic.querySelector('button') || ytMusic).click();



                    return;



                }



                // 3. YouTube standard playlist previous button



                const ytp = document.querySelector('.ytp-prev-button');



                if (ytp && ytp.getAttribute('aria-disabled') !== 'true') {



                    ytp.click();



                    return;



                }



                // 4. SoundCloud & other standard players



                const b = document.querySelector('.playControls__prev, .skipControl__previous, [data-testid=""previous-button""], [aria-label=""Previous""], [aria-label=""Previous track""], [title=""Previous""]');



                if (b) {



                    (b.querySelector('button') || b).click();



                    return;



                }



                // 5. If on YouTube without a playlist, history.back navigates to previous video



                if (window.location.hostname.includes('youtube.com') && window.history.length > 1) {



                    window.history.back();



                    return;



                }



                // 6. Generic media restart



                const m = document.querySelector('video, audio');



                if (m) m.currentTime = 0;



            })()");



        }



    }



    private async void BtnMediaForward_RightClick(object sender, MouseButtonEventArgs e)



    {



        e.Handled = true;



        if (sender is Button btn && btn.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return;



            // Right-click ⏭ = Next Track (Spotify, YouTube Music, YouTube, SoundCloud)



            await core.ExecuteScriptAsync(@"(() => {



                // 1. Spotify Web



                const spotify = document.querySelector('button[data-testid=""control-button-skip-forward""]');



                if (spotify) { spotify.click(); return; }



                // 2. YouTube Music



                const ytMusic = document.querySelector('ytmusic-player-bar .next-button, #next-button');



                if (ytMusic) {



                    (ytMusic.querySelector('button') || ytMusic).click();



                    return;



                }



                // 3. YouTube & General players



                const b = document.querySelector('.ytp-next-button, .playControls__next, .skipControl__next, [data-testid=""next-button""], [aria-label=""Next""], [aria-label=""Next track""], [title=""Next""]');



                if (b) {



                    (b.querySelector('button') || b).click();



                    return;



                }



                // 4. Generic media advance



                const m = document.querySelector('video, audio');



                if (m && isFinite(m.duration)) m.currentTime = m.duration - 0.1;



            })()");



        }



    }



    // ── Extension popup (clicking card in sidebar = open popup like Chrome/Edge toolbar click) ──
    public static Action<ExtensionRecord>? RequestExtensionPopupGlobal;

    private void OnHeaderWidgetExtensionChanged(string? addedKey = null)
    {
        RefreshPinnedHeaderExtensions();
        var m = SettingsService.Current.WidgetModes;
        if (!string.IsNullOrEmpty(addedKey) && m.Contains(addedKey))
        {
            _widgetModeIndex = m.IndexOf(addedKey);
        }
        else if (_widgetModeIndex >= m.Count)
        {
            _widgetModeIndex = Math.Max(0, m.Count - 1);
        }
        RestartWidgetCycleTimer();
        RefreshWidgetDisplay();
        SyncWidgetCheckboxes();
    }

    private void MigrateLegacyPinnedHeaderStackExtensions()
    {
        var legacy = SettingsService.Current.PinnedHeaderStackExtensionIds;
        if (legacy != null && legacy.Count > 0)
        {
            var modes = SettingsService.Current.WidgetModes ??= new List<string> { "Clock" };
            foreach (var id in legacy)
            {
                string key = $"Ext:{id}";
                if (!modes.Contains(key, StringComparer.OrdinalIgnoreCase))
                    modes.Add(key);
            }
            legacy.Clear();
            SettingsService.Save();
        }
    }

    private void RefreshPinnedHeaderExtensions()
    {
        if (PnlPinnedHeaderExtensions == null) return;
        PnlPinnedHeaderExtensions.Children.Clear();

        var pinnedToolbar = SettingsService.Current.PinnedHeaderExtensionIds ?? new List<string>();
        foreach (var id in pinnedToolbar)
        {
            var ext = ExtensionService.Find(id);
            if (ext == null || !ext.Enabled) continue;
            var btn = new Button
            {
                Content = CreateExtensionIconContent(ext, 20, 15),
                Width = 36,
                Height = 36,
                FontSize = 15,
                Margin = new Thickness(2, 0, 2, 0),
                Style = (Style)FindResource("Style_StealthButton"),
                ToolTip = $"{ext.Name} (Extension)",
                Cursor = Cursors.Hand
            };
            var captureExt = ext;
            btn.Click += (_, _) => RightSidebar_RequestExtensionPopup(this, captureExt);
            PnlPinnedHeaderExtensions.Children.Add(btn);
        }
    }

    private static object CreateExtensionIconContent(ExtensionRecord ext, double size, double fontSize)
    {
        if (!string.IsNullOrEmpty(ext.IconPath) && System.IO.File.Exists(ext.IconPath))
        {
            try
            {
                var bi = new System.Windows.Media.Imaging.BitmapImage();
                bi.BeginInit();
                bi.UriSource = new Uri(ext.IconPath, UriKind.Absolute);
                bi.DecodePixelWidth = (int)(size * 2);
                bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bi.EndInit();
                bi.Freeze();

                var img = new Image
                {
                    Source = bi,
                    Width = size,
                    Height = size,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                return img;
            }
            catch { }
        }

        return new TextBlock
        {
            Text = !string.IsNullOrEmpty(ext.Icon) ? ext.Icon : "🧩",
            FontSize = fontSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }



    private async void RightSidebar_RequestExtensionPopup(object? sender, ExtensionRecord ext)



    {



        var browser = CurrentBrowser;



        if (browser?.MainWebView?.CoreWebView2 == null) return;



        try



        {



            // Look up the browser-assigned extension ID that was stored at load time.



            string? extId = null;



            if (Controls.BrowserView.LoadedExtensionIds.TryGetValue(ext.FolderName.ToLowerInvariant(), out var s1))



                extId = s1;



            else if (Controls.BrowserView.LoadedExtensionIds.TryGetValue(ext.Id.ToLowerInvariant(), out var s2))



                extId = s2;



            else if (Controls.BrowserView.LoadedExtensionIds.TryGetValue(ext.Name, out var s3))



                extId = s3;



            else if (Controls.BrowserView.LoadedExtensionIds.TryGetValue(ext.Name.ToLowerInvariant(), out var s4))



                extId = s4;



            // Fallback: query the profile live (covers extensions loaded before this session's



            // BrowserView version, or manually installed extensions)



            if (string.IsNullOrEmpty(extId))
            {
                var wv2Extensions = await browser.MainWebView.CoreWebView2.Profile.GetBrowserExtensionsAsync();
                var match = wv2Extensions.FirstOrDefault(e =>
                    e.Id.Equals(ext.Id, StringComparison.OrdinalIgnoreCase) ||
                    e.Name.Equals(ext.Name, StringComparison.OrdinalIgnoreCase) ||
                    e.Name.IndexOf(ext.Name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    ext.Name.IndexOf(e.Name, StringComparison.OrdinalIgnoreCase) >= 0);
                extId = match?.Id;
            }

            if (string.IsNullOrEmpty(extId))
            {
                // Try dynamic on-demand loading so users never need to restart to open newly installed extensions
                string folder = ExtensionService.GetInstallFolder(ext.FolderName);
                if (System.IO.Directory.Exists(folder) && System.IO.File.Exists(System.IO.Path.Combine(folder, "manifest.json")))
                {
                    try
                    {
                        var loaded = await browser.MainWebView.CoreWebView2.Profile.AddBrowserExtensionAsync(folder);
                        if (loaded != null)
                        {
                            extId = loaded.Id;
                            Controls.BrowserView.RegisterLoadedExtension(ext.FolderName, loaded.Id, loaded.Name);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogService.Write("EXT", $"On-demand AddBrowserExtensionAsync failed for '{ext.FolderName}': {ex.Message}");
                    }
                }
            }

            if (string.IsNullOrEmpty(extId))
            {
                RightSidebar.ShowStatus($"⚡ Restart Horizon to activate '{ext.Name}'.");
                LogService.Write("EXT", $"Extension '{ext.Name}' ({ext.FolderName}) not loaded in this session.");
                return;
            }

            string manifestPath = System.IO.Path.Combine(ExtensionService.InstallRoot, ext.FolderName, "manifest.json");
            string popupRelPath = ReadExtensionPopupPath(manifestPath);

            if (string.IsNullOrEmpty(popupRelPath))
            {
                RightSidebar.ShowStatus($"'{ext.Name}' is active and running in the background.");
                LogService.Write("EXT", $"'{ext.Name}' has no popup defined; runs as background service.");
                return;
            }

            // Pre-register WebView2 internal extension ID to official Chrome Web Store ID mapping
            Horizon.Stealth.Core.ExtensionNetworkProxyService.RegisterIdMapping(extId, ext.FolderName);
            Horizon.Stealth.Core.ExtensionNetworkProxyService.RegisterIdMapping(ext.FolderName, ext.FolderName);
            Horizon.Stealth.Core.ExtensionNetworkProxyService.RegisterIdMapping(ext.Id, ext.FolderName);

            string popupUrl = $"chrome-extension://{extId}/{popupRelPath.TrimStart('/')}";
            LogService.Write("EXT", $"Opening popup: {popupUrl} (Store ID: {ext.FolderName})");
            await OpenExtensionPopupWindowAsync(popupUrl, ext.Name, extId, ext.FolderName);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "ExtensionPopup");
            RightSidebar.ShowStatus($"Unable to open '{ext.Name}'. Check logs.");
        }



    }



    /// <summary>



    /// Reads action.default_popup (MV3) or browser_action.default_popup (MV2) or options page from a manifest.json.



    /// </summary>



    private static string ReadExtensionPopupPath(string manifestPath)
    {
        string dir = System.IO.Path.GetDirectoryName(manifestPath) ?? "";
        if (System.IO.File.Exists(manifestPath))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(manifestPath));
                var root = doc.RootElement;

                // 1. Manifest V3 action default_popup
                if (root.TryGetProperty("action", out var action) &&
                    action.TryGetProperty("default_popup", out var p3))
                {
                    string? s = p3.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }

                // 2. Manifest V2 browser_action default_popup
                if (root.TryGetProperty("browser_action", out var ba) &&
                    ba.TryGetProperty("default_popup", out var p2))
                {
                    string? s = p2.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }

                // 3. side_panel default_path (e.g. AI Usage Tracker)
                if (root.TryGetProperty("side_panel", out var sp) &&
                    sp.TryGetProperty("default_path", out var spPath))
                {
                    string? s = spPath.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }

                // 4. page_action default_popup
                if (root.TryGetProperty("page_action", out var pa) &&
                    pa.TryGetProperty("default_popup", out var pp))
                {
                    string? s = pp.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }

                // 5. Options page fallback (options_ui.page)
                if (root.TryGetProperty("options_ui", out var optUi) &&
                    optUi.TryGetProperty("page", out var optPage))
                {
                    string? s = optPage.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }

                // 6. Options page fallback (options_page)
                if (root.TryGetProperty("options_page", out var op))
                {
                    string? s = op.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
            catch { }
        }

        // 7. Directory file scan fallback (e.g. Remove Paywalls, index.html, popup.html)
        if (System.IO.Directory.Exists(dir))
        {
            string[] commonCandidates =
            {
                "popup.html", "index.html", "options.html", "settings.html", "sidebar.html",
                System.IO.Path.Combine("pages", "popup.html"),
                System.IO.Path.Combine("pages", "popup", "popup.html"),
                System.IO.Path.Combine("src", "popup.html"),
                System.IO.Path.Combine("dist", "popup.html")
            };

            foreach (var c in commonCandidates)
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, c)))
                    return c.Replace('\\', '/');
            }

            var htmlFiles = System.IO.Directory.GetFiles(dir, "*.html");
            if (htmlFiles.Length > 0)
            {
                return System.IO.Path.GetFileName(htmlFiles[0]);
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Opens a small floating window containing a WebView2 that navigates to the extension's popup URL.
    /// Shares the same CoreWebView2Environment as the main browser so extensions are available.
    /// </summary>
    private async Task OpenExtensionPopupWindowAsync(string popupUrl, string extName, string extId = "", string storeId = "")



    {



        var popupWin = new Window



        {



            Title            = extName,



            Width            = 380,



            Height           = 500,



            MinWidth         = 250,



            MinHeight        = 200,



            WindowStyle      = WindowStyle.ToolWindow,



            ResizeMode       = ResizeMode.CanResize,



            Background       = new System.Windows.Media.SolidColorBrush(



                                   System.Windows.Media.Color.FromRgb(0x1a, 0x1a, 0x1a)),



            Owner            = this,



            ShowInTaskbar    = false,



        };



        var wv = new Microsoft.Web.WebView2.Wpf.WebView2



        {



            



            DefaultBackgroundColor = System.Drawing.Color.White,



        };



        popupWin.Content = wv;



        popupWin.Show();



        // Share the same environment (profile) as the main browser — required for extension access



        var env = CurrentBrowser?.MainWebView?.CoreWebView2?.Environment ?? Core.HorizonEnvironment.Instance;



        await wv.EnsureCoreWebView2Async(env);



        wv.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;



        wv.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = true;



        wv.CoreWebView2.Settings.IsWebMessageEnabled = true;

        wv.CoreWebView2.Settings.AreHostObjectsAllowed = true;

        // Auto-allow permissions for extension popups (song recognition audio, microphone, storage, clipboard, notifications)
        wv.CoreWebView2.PermissionRequested += (s, e) =>
        {
            e.State = Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow;
        };

        string resolvedExtId = !string.IsNullOrWhiteSpace(storeId) ? storeId : extId;
        if (string.IsNullOrWhiteSpace(resolvedExtId))
        {
            try
            {
                var pUri = new Uri(popupUrl);
                if (pUri.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase))
                    resolvedExtId = pUri.Host;
            }
            catch { }
        }

        if (!string.IsNullOrEmpty(extId) && !string.IsNullOrEmpty(storeId))
        {
            Horizon.Stealth.Core.ExtensionNetworkProxyService.RegisterIdMapping(extId, storeId);
        }

        // Attach transparent extension network proxy so all outgoing fetch/XHR API requests
        // (e.g. Song Finder, translation, cloud sync) carry the authorized extension Origin header
        Horizon.Stealth.Core.ExtensionNetworkProxyService.Attach(wv.CoreWebView2, resolvedExtId);



        // Handle NewWindowRequested: extension popups that open OAuth flows (Google, etc.)



        // need their target=_blank and window.open() calls to open in a real navigable window.



        wv.CoreWebView2.NewWindowRequested += (nwSender, nwArgs) =>



        {



            nwArgs.Handled = true;



            string targetUrl = nwArgs.Uri ?? "";



            LogService.Write("EXT", $"Extension popup NewWindow: {targetUrl}");



            Dispatcher.InvokeAsync(async () =>



            {



                try



                {



                    bool isOAuth = targetUrl.Contains("accounts.google.com") ||



                                   targetUrl.Contains("oauth") ||



                                   targetUrl.Contains("login") ||



                                   targetUrl.Contains("signin") ||



                                   targetUrl.Contains("auth");



                    var authWin = new Window



                    {



                        Title         = isOAuth ? "Sign In" : "Extension",



                        Width         = 500,



                        Height        = 700,



                        WindowStyle   = WindowStyle.ToolWindow,



                        ResizeMode    = ResizeMode.CanResize,



                        Owner         = popupWin,



                        ShowInTaskbar = false,



                    };



                    var authWv = new Microsoft.Web.WebView2.Wpf.WebView2();



                    authWin.Content = authWv;



                    authWin.Show();



                    await authWv.EnsureCoreWebView2Async(wv.CoreWebView2.Environment);



                    // Allow Google sign-in and third-party cookies so OAuth flows complete



                    authWv.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = true;



                    // When auth redirects back into the extension scheme or closes, relay it



                    authWv.CoreWebView2.NavigationStarting += (_, navArgs) =>



                    {



                        string url = navArgs.Uri ?? "";



                        // chromiumapp.org is the standard Chrome extension OAuth redirect host



                        if (url.Contains(".chromiumapp.org") || url.StartsWith("chrome-extension://"))



                        {



                            navArgs.Cancel = true;



                            // Post the redirect URL back to the extension popup as a message



                            string escaped = System.Text.Json.JsonSerializer.Serialize(url);



                            wv.CoreWebView2.ExecuteScriptAsync(



                                $"window._horizonOAuthRedirect && window._horizonOAuthRedirect({escaped})");



                            Dispatcher.Invoke(() => authWin.Close());



                        }



                    };



                    authWv.CoreWebView2.Navigate(targetUrl);



                }



                catch (Exception ex)



                {



                    LogService.Write("EXT", $"Failed to open extension auth window: {ex.Message}");



                }



            });



        };



        string tabUrl   = CurrentBrowser?.MainWebView?.Source?.ToString() ?? "";
        string tabTitle = CurrentBrowser?.MainWebView?.CoreWebView2?.DocumentTitle ?? "";
        await wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
            Horizon.Stealth.Core.ExtensionPolyfillService.GetUniversalPolyfillScript(tabUrl, tabTitle, resolvedExtId));



        // Resize window to match the extension popup's natural dimensions after load



        wv.CoreWebView2.NavigationCompleted += async (s, args) =>



        {



            try



            {



                string json = await wv.CoreWebView2.ExecuteScriptAsync(@"



(function() {



    var b = document.body;



    if (!b) return JSON.stringify({w:0,h:0});



    return JSON.stringify({ w: b.scrollWidth, h: b.scrollHeight });



})()");



                // ExecuteScriptAsync returns a JSON-encoded string — unwrap it



                string inner = System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? "{}";



                var dims = System.Text.Json.JsonDocument.Parse(inner);



                double w = dims.RootElement.GetProperty("w").GetDouble();



                double h = dims.RootElement.GetProperty("h").GetDouble();



                if (w > 50 && h > 50)



                    Dispatcher.Invoke(() =>



                    {



                        popupWin.Width  = Math.Clamp(w + 20, 200, 800);



                        popupWin.Height = Math.Clamp(h + 40, 150, 700);



                    });



            }



            catch { }



        };



        wv.CoreWebView2.Navigate(popupUrl);



    }



    /// <summary>Injects a wheel-event override into a CoreWebView2 so scroll speed matches ScrollSpeedMultiplier.</summary>



    private static async Task InjectScrollSpeedAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core)



    {



        double mult = SettingsService.Current.ScrollSpeedMultiplier;



        string multStr = mult.ToString("F4", System.Globalization.CultureInfo.InvariantCulture);



        await core.AddScriptToExecuteOnDocumentCreatedAsync($@"



(function() {{



    var _m = {multStr};



    if (Math.abs(_m - 1.0) < 0.005) return; // effectively 1× — leave Chromium native



    window.addEventListener('wheel', function(e) {{



        if (e.ctrlKey || e.metaKey) return; // don't interfere with zoom



        e.preventDefault();



        window.scrollBy({{



            top:  e.deltaY * _m,



            left: e.deltaX * _m,



            behavior: 'auto'



        }});



    }}, {{ passive: false, capture: true }});



}})();



");



    }



    private async void BtnMediaMiniPlayer_Click(object sender, RoutedEventArgs e)



    {



        e.Handled = true;



        if (sender is Button btn && btn.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return;



            string hideOpacity = tab.IsAudioOnlyMode ? "'0'" : "'1'";



            await core.ExecuteScriptAsync(



                $"(() => {{ const v = document.querySelector('video'); if(!v) return; " +



                $"v.style.opacity = {hideOpacity}; " +



                "document.pictureInPictureElement ? document.exitPictureInPicture() : v.requestPictureInPicture().catch(()=>{}); })()");



        }



    }



    



    private async void BtnMediaAudioOnly_Click(object sender, RoutedEventArgs e)



    {



        e.Handled = true;



        if (sender is Button btn && btn.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            var core = browser.MainWebView?.CoreWebView2;



            if (core == null) return;



            tab.IsAudioOnlyMode = !tab.IsAudioOnlyMode;



            await core.ExecuteScriptAsync(



                "(() => { document.querySelectorAll('video').forEach(v => v.style.opacity = v.style.opacity === '0' ? '1' : '0'); })()");



        }



    }



    private void BtnMediaTools_Click(object sender, RoutedEventArgs e) => e.Handled = true;



    private void SliderVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)



    {



        // Guard: fires during XAML binding before CoreWebView2 is ready



        if (sender is Slider slider && slider.DataContext is TabViewModel tab && _tabViews.TryGetValue(tab, out var browser))



        {



            tab.Volume = slider.Value / 100.0;
            tab.HasCustomVolume = true;



            // FIX #4 – Debounce: coalesce rapid slider drags into one JS call



            if (tab.VolumeDebounceTimer != null)



            {



                tab.VolumeDebounceTimer.Stop();



                tab.VolumeDebounceTimer = null;



            }



            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };



            timer.Tick += async (s, args) =>



            {



                timer.Stop();



                tab.VolumeDebounceTimer = null;



                if (browser.MainWebView?.CoreWebView2 != null)



                {



                    await browser.MainWebView.CoreWebView2.ExecuteScriptAsync(



                        $"(() => {{ const v = document.querySelector('video, audio'); if(v) v.volume = {tab.Volume.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}; }})()");



                }



            };



            tab.VolumeDebounceTimer = timer;



            timer.Start();



        }



    }



    private int _fsChromeToken;



    private bool _fsEnterPending;



    private Stopwatch? _fsChromeSw;



    private static readonly TimeSpan FsChromeDuration = TimeSpan.FromMilliseconds(300);



    private const double FsHeaderSlide = 14.0;



    private const double FsSidebarSlide = 24.0;



    private bool FsAnimationAllowed()



    {



        return !_isWebAppMode



            && IsVisible



            && WindowState != WindowState.Minimized



            && SystemParameters.ClientAreaAnimation;



    }



    private bool FsHasAnimatableChrome()



    {



        return HeaderContainer.Height > 0 || SidebarContainer.Width > 0;



    }



    private static DoubleAnimation FsAnim(double from, double to)



    {



        return new DoubleAnimation(from, to, new Duration(FsChromeDuration))



        {



            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },



            FillBehavior = FillBehavior.HoldEnd



        };



    }



    private static TranslateTransform FsTranslate(UIElement el)



    {



        if (el.RenderTransform is TranslateTransform existing && !existing.IsFrozen) return existing;



        var created = new TranslateTransform();



        el.RenderTransform = created;



        return created;



    }



    private void FsResetChrome()



    {



        foreach (var el in new UIElement[] { HeaderContainer, SidebarContainer })



        {



            el.BeginAnimation(UIElement.OpacityProperty, null);



            el.Opacity = 1.0;



            if (el.RenderTransform is TranslateTransform t && !t.IsFrozen)



            {



                t.BeginAnimation(TranslateTransform.XProperty, null);



                t.BeginAnimation(TranslateTransform.YProperty, null);



                t.X = 0;



                t.Y = 0;



            }



        }



    }



    private void FsCancelChrome(string reason)



    {



        _fsChromeToken++;



        bool wasPending = _fsEnterPending;



        var sw = _fsChromeSw;



        if (!wasPending && sw == null) return;



        _fsEnterPending = false;



        _fsChromeSw = null;



        FsResetChrome();



        LogService.Debug("fullscreen", () => $"Chrome cancel reason={reason} wasPendingEnter={wasPending} ms={sw?.ElapsedMilliseconds}");



    }



    private void FsRunChrome(bool hide, Action onDone)



    {



        int token = ++_fsChromeToken;



        bool doHeader = HeaderContainer.Height > 0;



        bool doSidebar = SidebarContainer.Width > 0;



        var sw = Stopwatch.StartNew();



        _fsChromeSw = sw;



        string dir = hide ? "out" : "in";



        LogService.Debug("fullscreen", () => $"Chrome fade-{dir} start header={doHeader} sidebar={doSidebar}");



        DoubleAnimation? headerOp = doHeader ? FsAnim(hide ? 1.0 : 0.0, hide ? 0.0 : 1.0) : null;



        DoubleAnimation? sidebarOp = doSidebar ? FsAnim(hide ? 1.0 : 0.0, hide ? 0.0 : 1.0) : null;



        var clock = headerOp ?? sidebarOp;



        if (clock == null)



        {



            _fsChromeSw = null;



            onDone();



            return;



        }



        clock.Completed += (_, _) =>



        {



            if (token != _fsChromeToken) return;



            _fsChromeSw = null;



            LogService.Debug("fullscreen", () => $"Chrome fade-{dir} end ms={sw.ElapsedMilliseconds}");



            onDone();



        };



        if (headerOp != null)



        {



            var t = FsTranslate(HeaderContainer);



            if (!hide)



            {



                HeaderContainer.Opacity = 0.0;



                t.Y = -FsHeaderSlide;



            }



            HeaderContainer.BeginAnimation(UIElement.OpacityProperty, headerOp);



            t.BeginAnimation(TranslateTransform.YProperty,



                FsAnim(hide ? 0.0 : -FsHeaderSlide, hide ? -FsHeaderSlide : 0.0));



        }



        if (sidebarOp != null)



        {



            var t = FsTranslate(SidebarContainer);



            if (!hide)



            {



                SidebarContainer.Opacity = 0.0;



                t.X = FsSidebarSlide;



            }



            SidebarContainer.BeginAnimation(UIElement.OpacityProperty, sidebarOp);



            t.BeginAnimation(TranslateTransform.XProperty,



                FsAnim(hide ? 0.0 : FsSidebarSlide, hide ? FsSidebarSlide : 0.0));



        }



    }



    private void ApplyFullscreenState(bool on)



    {



        if (on) ExitSplitView();
        RequestFullscreen(on);



    }



    private void ApplyFullscreenToggle()



    {



        bool enter = !_isFullscreen;



        if (!enter && _fullscreenTab != null)



        {



            var tab = _fullscreenTab;



            _fullscreenTab = null;



            if (_tabViews.TryGetValue(tab, out var view)) _ = ExitTabFullscreenAsync(view);



        }



        ApplyFullscreenStateRaw(enter);



    }



    private void FsBeginEnter()



    {



        FsCancelChrome("enter restart");



        if (!FsAnimationAllowed() || !FsHasAnimatableChrome())



        {



            LogService.Debug("fullscreen", () => "Chrome fade skipped on enter");



            ApplyFullscreenStateCore(true);



            return;



        }



        _fsEnterPending = true;



        FsRunChrome(true, () =>



        {



            _fsEnterPending = false;



            FsResetChrome();



            if (_fullscreenTab == null)



            {



                LogService.Debug("fullscreen", () => "Enter aborted: fullscreen tab cleared during fade");



                return;



            }



            ApplyFullscreenStateCore(true);



        });



    }



    private void FsBeginExitFade()



    {



        if (_fsCoverActive) return;



        FsBeginExitFadeNow();



    }



    private void FsBeginExitFadeNow()



    {



        if (!FsAnimationAllowed() || !FsHasAnimatableChrome())



        {



            LogService.Debug("fullscreen", () => "Chrome fade skipped on exit");



            return;



        }



        FsRunChrome(false, FsResetChrome);



    }



    [DllImport("user32.dll", EntryPoint = "SetWindowPos")]



    private static extern bool FsSetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);



    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]



    private static extern int FsGetWindowLong(IntPtr hWnd, int nIndex);



    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]



    private static extern int FsSetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);



    private Window? _fsCover;



    private int _fsCoverToken;



    private bool _fsCoverEnterWait;



    private bool _fsCoverActive;



    private DateTime _fsLastResizeUtc = DateTime.MinValue;



    private DispatcherTimer? _fsSettleTimer;



    private const int FsCoverInMs = 15;
    private const int FsCoverOutMs = 35;
    private const int FsSettleMinMs = 20;
    private const int FsSettleQuietMs = 15;
    private const int FsSettleMaxMs = 70;



    private bool FsHoldAllowed()



    {



        return !_isWebAppMode



            && IsVisible



            && WindowState != WindowState.Minimized



            && _activeTabView != null;



    }



    private Window FsEnsureCover()



    {



        if (_fsCover != null) return _fsCover;



        var w = new Window



        {



            WindowStyle = WindowStyle.None,



            ResizeMode = ResizeMode.NoResize,



            AllowsTransparency = true,



            Background = Brushes.Black,



            ShowInTaskbar = false,



            ShowActivated = false,



            Focusable = false,



            Owner = this,



            Opacity = 0.0,



            WindowStartupLocation = WindowStartupLocation.Manual,



            Left = 0,



            Top = 0,



            Width = 1,



            Height = 1



        };



        w.SourceInitialized += (_, _) =>



        {



            var h = new WindowInteropHelper(w).Handle;



            int ex = FsGetWindowLong(h, -20);



            FsSetWindowLong(h, -20, ex | 0x00000020 | 0x00000080 | 0x08000000);



        };



        ViewContainer.SizeChanged += (_, _) => _fsLastResizeUtc = DateTime.UtcNow;



        _fsCover = w;



        return w;



    }



    private void FsPlaceCover(Window cover, int left, int top, int right, int bottom)



    {



        var h = new WindowInteropHelper(cover).Handle;



        if (h == IntPtr.Zero) return;



        FsSetWindowPos(h, IntPtr.Zero, left, top, right - left, bottom - top, 0x0004 | 0x0010);



    }



    private bool FsMonitorRect(out WRC rc)



    {



        rc = default;



        var hwnd = new WindowInteropHelper(this).Handle;



        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);



        if (monitor == IntPtr.Zero) return false;



        var mi = new WMI { cbSize = Marshal.SizeOf(typeof(WMI)) };



        if (!GetMonitorInfo(monitor, ref mi)) return false;



        rc = mi.rcMonitor;



        return true;



    }



    private void FsFadeOutCover(Window cover, int token)



    {



        var anim = new DoubleAnimation(cover.Opacity, 0.0, new Duration(TimeSpan.FromMilliseconds(FsCoverOutMs)))



        {



            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }



        };



        anim.Completed += (_, _) =>



        {



            if (token != _fsCoverToken) return;



            cover.BeginAnimation(UIElement.OpacityProperty, null);



            cover.Opacity = 0.0;



            cover.Hide();



        };



        cover.BeginAnimation(UIElement.OpacityProperty, anim);



    }



    private void FsCoverAbortPending()



    {



        if (!_fsCoverEnterWait) return;



        _fsCoverEnterWait = false;



        _fsCoverActive = false;



        int token = ++_fsCoverToken;



        var cover = _fsCover;



        if (cover == null) return;



        LogService.Debug("fullscreen", () => "Cover enter aborted by exit request");



        FsFadeOutCover(cover, token);



    }



    private const int FsProbeIntervalMs = 20;

    private const int FsProbeStableMs = 269;

    private const string FsProbeScript = "(function(){var d=document,f=d.fullscreenElement,p=f||d.getElementById('movie_player'),v=d.querySelector('video'),sec=d.querySelector('#secondary,#related,ytd-watch-flexy #secondary');function g(e){if(!e)return[0,0,0,0];var r=e.getBoundingClientRect();return[Math.round(r.left),Math.round(r.top),Math.round(r.width),Math.round(r.height)];}var sIn=sec?1:0,sH=sec?Math.round(sec.getBoundingClientRect().height):0;return [innerWidth,innerHeight].concat(g(p),g(v),[f?1:0,sIn,sH]).join(',');})()";

    private static bool FsProbeFilled(string raw, bool on)
    {
        try
        {
            var parts = raw.Trim('"').Split(',');
            if (parts.Length < 11) return true;

            double iw = double.Parse(parts[0], CultureInfo.InvariantCulture);
            double ih = double.Parse(parts[1], CultureInfo.InvariantCulture);
            double pw = double.Parse(parts[4], CultureInfo.InvariantCulture);
            double ph = double.Parse(parts[5], CultureInfo.InvariantCulture);
            bool isFs = parts[10] == "1";

            if (on)
            {
                // Entering fullscreen: element must be fullscreen and fill screen
                if (!isFs) return false;
                return pw >= iw - 2 && ph >= ih - 2;
            }
            else
            {
                // Exiting fullscreen: document must not be fullscreen
                if (isFs) return false;

                // If player exists, it must have shrunk away from full screen width
                if (pw > 0 && pw >= iw - 2) return false;

                // On YouTube watch page, if #secondary is present in DOM, wait until it has reflowed and height > 50
                // (before reflow finishes, #secondary height is 0, showing an ugly black void)
                if (parts.Length >= 13)
                {
                    int secInDom = int.Parse(parts[11], CultureInfo.InvariantCulture);
                    double secH = double.Parse(parts[12], CultureInfo.InvariantCulture);
                    if (secInDom == 1 && secH < 50) return false;
                }

                return true;
            }
        }
        catch
        {
            return true;
        }
    }



    private void FsStartSettle(int token, bool on)



    {



        var core = _activeTabView?.MainWebView?.CoreWebView2;



        if (core == null)



        {



            FsStartSettleTimed(token, on);



            return;



        }



        var started = DateTime.UtcNow;



        _fsLastResizeUtc = started;



        string? lastSig = null;



        DateTime sigSince = started;



        bool busy = false;



        _fsSettleTimer?.Stop();



        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FsProbeIntervalMs) };



        _fsSettleTimer = timer;



        timer.Tick += async (_, _) =>



        {



            if (token != _fsCoverToken)



            {



                timer.Stop();



                return;



            }



            if (busy) return;



            busy = true;



            try



            {



                string raw = await core.ExecuteScriptAsync(FsProbeScript);



                if (token != _fsCoverToken)



                {



                    timer.Stop();



                    return;



                }



                var now = DateTime.UtcNow;



                if (raw != lastSig)



                {



                    lastSig = raw;



                    sigSince = now;



                }



                double total = (now - started).TotalMilliseconds;



                double stable = (now - sigSince).TotalMilliseconds;



                double quiet = (now - _fsLastResizeUtc).TotalMilliseconds;



                bool filled = FsProbeFilled(raw, on);



                bool done = total >= FsSettleMinMs && stable >= FsProbeStableMs && quiet >= FsSettleQuietMs && filled;



                if (done || total >= FsSettleMaxMs)



                {



                    timer.Stop();



                    LogService.Debug("fullscreen", () => $"Probe settled done={done} sig={raw} stableMs={stable:F0} quietMs={quiet:F0} filled={filled}");



                    FsCoverRelease(token, on, total);



                }



            }



            catch (Exception ex)



            {



                timer.Stop();



                LogService.Debug("fullscreen", () => "Probe failed, using timed settle: " + ex.Message);



                FsStartSettleTimed(token, on);



            }



            finally



            {



                busy = false;



            }



        };



        timer.Start();



    }



    private void FsStartSettleTimed(int token, bool on)



    {



        var started = DateTime.UtcNow;



        _fsLastResizeUtc = started;



        _fsSettleTimer?.Stop();



        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };



        _fsSettleTimer = timer;



        timer.Tick += (_, _) =>



        {



            if (token != _fsCoverToken)



            {



                timer.Stop();



                return;



            }



            var now = DateTime.UtcNow;



            double total = (now - started).TotalMilliseconds;



            double quiet = (now - _fsLastResizeUtc).TotalMilliseconds;



            if (total < FsSettleMinMs) return;



            if (quiet < FsSettleQuietMs && total < FsSettleMaxMs) return;



            timer.Stop();



            FsCoverRelease(token, on, total);



        };



        timer.Start();



    }



    private void FsCoverRelease(int token, bool on, double heldMs)



    {



        var cover = _fsCover;



        if (cover == null || token != _fsCoverToken) return;



        _fsCoverActive = false;



        LogService.Debug("fullscreen", () => $"Cover release on={on} heldMs={heldMs:F0}");



        if (!on) FsBeginExitFadeNow();



        FsFadeOutCover(cover, token);



    }



    private void FsCoverRunRaw(bool on, int token)



    {



        var cover = _fsCover;



        if (cover == null) return;



        _fsEnterPending = false;



        _fsCoverEnterWait = false;



        if (on && _fullscreenTab == null)



        {



            FsResetChrome();



            _fsCoverActive = false;



            LogService.Debug("fullscreen", () => "Cover enter aborted: fullscreen tab cleared");



            FsFadeOutCover(cover, token);



            return;



        }



        if (FsMonitorRect(out var mon))



            FsPlaceCover(cover, mon.left, mon.top, mon.right, mon.bottom);



        var sw = Stopwatch.StartNew();



        ApplyFullscreenStateRaw(on);



        FsResetChrome();



        var hwnd = new WindowInteropHelper(this).Handle;



        if (GetWindowRect(hwnd, out var end))



            FsPlaceCover(cover, end.left, end.top, end.right, end.bottom);



        LogService.Debug("fullscreen", () => $"Cover raw on={on} ms={sw.ElapsedMilliseconds}");



        FsStartSettle(token, on);



    }



    private void ApplyFullscreenStateCore(bool on)



    {



        if (on == _isFullscreen) return;



        if (!FsHoldAllowed() || !SettingsService.Current.ShowFullscreenOverlay)
        {
            ApplyFullscreenStateRaw(on);
            return;
        }



        int token = ++_fsCoverToken;



        _fsEnterPending = on;



        _fsCoverEnterWait = on;



        _fsCoverActive = true;



        if (on)



        {



            HeaderContainer.Opacity = 0.0;



            SidebarContainer.Opacity = 0.0;



        }



        var cover = FsEnsureCover();



        var hwnd = new WindowInteropHelper(this).Handle;



        double from = cover.IsVisible ? cover.Opacity : 0.0;



        cover.BeginAnimation(UIElement.OpacityProperty, null);



        cover.Opacity = from;



        if (!cover.IsVisible) cover.Show();



        if (GetWindowRect(hwnd, out var start))



            FsPlaceCover(cover, start.left, start.top, start.right, start.bottom);



        var fadeIn = new DoubleAnimation(from, 1.0, new Duration(TimeSpan.FromMilliseconds(FsCoverInMs)))



        {



            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }



        };



        fadeIn.Completed += (_, _) =>



        {



            if (token != _fsCoverToken) return;



            FsCoverRunRaw(on, token);



        };



        LogService.Debug("fullscreen", () => $"Cover fade-in start on={on} from={from:F2}");



        cover.BeginAnimation(UIElement.OpacityProperty, fadeIn);



    }



    private void ApplyFullscreenStateRaw(bool on)



    {



        if (on == _isFullscreen) return;



        LogService.Debug("fullscreen", () => $"ApplyFullscreenState on={on} state={WindowState} L={Left:F0} T={Top:F0} W={Width:F0} H={Height:F0} actualW={ActualWidth:F0} actualH={ActualHeight:F0} rowHeader={RowHeader.Height} sidebarW={SidebarContainer.Width} headerH={HeaderContainer.Height}");



        if (on)



        {



            _previousWindowState = WindowState;



            _fsPrevBounds = WindowState == WindowState.Maximized



                ? RestoreBounds



                : new System.Windows.Rect(Left, Top, Width, Height);



            _fsPrevResize = ResizeMode;



            var hwnd = new WindowInteropHelper(this).Handle;



            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);



            var mi = new WMI { cbSize = Marshal.SizeOf(typeof(WMI)) };



            bool haveMonitor = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref mi);



            _isFullscreen = true;



            RowHeader.Height = new GridLength(0);



            HeaderContainer.Height = 0;



            SidebarContainer.Width = 0;



            ListOverflowTabs.Visibility = Visibility.Collapsed;



            ResizeMode = ResizeMode.NoResize;



            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;



            if (haveMonitor)



            {



                var src = PresentationSource.FromVisual(this);



                double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;



                double sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;



                Left   = mi.rcMonitor.left * sx;



                Top    = mi.rcMonitor.top * sy;



                Width  = (mi.rcMonitor.right - mi.rcMonitor.left) * sx;



                Height = (mi.rcMonitor.bottom - mi.rcMonitor.top) * sy;
                int fsX = mi.rcMonitor.left;
                int fsY = mi.rcMonitor.top;
                int fsW = mi.rcMonitor.right - mi.rcMonitor.left;
                int fsH = mi.rcMonitor.bottom - mi.rcMonitor.top;
                FsSetWindowPos(hwnd, new IntPtr(-2), fsX, fsY, fsW, fsH, 0x0013);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_isFullscreen) FsSetWindowPos(hwnd, new IntPtr(-2), fsX, fsY, fsW, fsH, 0x0010);
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);



            }



            else



            {



                WindowState = WindowState.Maximized;



            }



            BorderThickness = new Thickness(0);



        }



        else



        {



            _isFullscreen = false;



            ApplyLayoutState();



            ReflowTabs();



            ResizeMode = _fsPrevResize;



            if (WindowState == WindowState.Normal && !_fsPrevBounds.IsEmpty)



            {



                Left   = _fsPrevBounds.Left;



                Top    = _fsPrevBounds.Top;



                Width  = _fsPrevBounds.Width;



                Height = _fsPrevBounds.Height;



            }



            if (_previousWindowState != WindowState.Normal) WindowState = _previousWindowState;



            else BorderThickness = new Thickness(1);



            LogService.Debug("fullscreen", () => $"Exit restored state={WindowState} L={Left:F0} T={Top:F0} W={Width:F0} H={Height:F0} prevBounds={_fsPrevBounds} prevState={_previousWindowState}");



        }



    }



    private void OnTabFullscreenChanged(TabViewModel tab, Controls.BrowserView view, bool on)



    {



        try



        {



            if (on)



            {



                if (!ReferenceEquals(_activeTabView, view))



                {



                    _ = ExitTabFullscreenAsync(view);



                    return;



                }



                _fullscreenTab = tab;



                ApplyFullscreenState(true);



            }



            else if (ReferenceEquals(_fullscreenTab, tab))



            {



                _fullscreenTab = null;



                ApplyFullscreenState(false);



            }



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "OnTabFullscreenChanged");



        }



    }



    private async Task ExitTabFullscreenAsync(Controls.BrowserView view)



    {



        try



        {



            var core = view.MainWebView?.CoreWebView2;



            if (core != null)



                await core.ExecuteScriptAsync("if (document.fullscreenElement) document.exitFullscreen();");



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "ExitTabFullscreenAsync");



        }



    }



    // ────────────────────────────────────────────────────────────────



    // TAB DRAG & DROP



    // ────────────────────────────────────────────────────────────────



    // ────────────────────────────────────────────────────────────────



    // TAB DRAG & DROP  — proper animated mouse drag



    // ────────────────────────────────────────────────────────────────



    private void TabHeader_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)



    {



        bool overButton = e.OriginalSource is DependencyObject d && FindAncestor<Button>(d) != null;



        System.Diagnostics.Debug.WriteLine($"[RCLICK] TabHeader preview fired. overButton={overButton} source={e.OriginalSource}");



        if (overButton) return;



        e.Handled = true;



    }



    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject



    {



        while (d != null)



        {



            if (d is T match) return match;



            d = System.Windows.Media.VisualTreeHelper.GetParent(d);



        }



        return null;



    }



    public void TabHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)



    {



        if (sender is not FrameworkElement fe || fe.DataContext is not TabViewModel tab) return;



        _dragStartPoint = e.GetPosition(null);



        _draggedTab     = tab;



        _isDragging     = false;



        bool ctrl  = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;



        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift)   == ModifierKeys.Shift;



        if (ctrl)



        {



            // Toggle tab in/out of multi-selection (like Ctrl-click in File Explorer)



            if (_multiSelectedTabs.Contains(tab))



            {



                _multiSelectedTabs.Remove(tab);



                tab.IsMultiSelected = false;



            }



            else



            {



                _multiSelectedTabs.Add(tab);



                tab.IsMultiSelected = true;



            }



            _lastClickedTab = tab;



            e.Handled = true; // don't hand off to ListBox selection



            return;



        }



        if (shift && _lastClickedTab != null)



        {



            // Range-select from last clicked to this tab (like Shift-click in File Explorer)



            int from = _allTabs.IndexOf(_lastClickedTab);



            int to   = _allTabs.IndexOf(tab);



            if (from < 0 || to < 0) goto ClearAndContinue;



            if (from > to) (from, to) = (to, from);



            foreach (var t in _multiSelectedTabs) t.IsMultiSelected = false;



            _multiSelectedTabs.Clear();



            for (int i = from; i <= to; i++)



            {



                _multiSelectedTabs.Add(_allTabs[i]);



                _allTabs[i].IsMultiSelected = true;



            }



            e.Handled = true;



            return;



        }



        ClearAndContinue:



        // Plain click — clear any multi-selection and proceed normally



        foreach (var t in _multiSelectedTabs) t.IsMultiSelected = false;



        _multiSelectedTabs.Clear();



        _lastClickedTab = tab;



        // DO NOT call CaptureMouse here — it swallows all button clicks inside the tab.



        // Mouse capture is set only once we confirm a real drag has started in MouseMove.



        e.Handled = false;



    }



    public void TabHeader_MouseMove(object sender, MouseEventArgs e)



    {



        if (_draggedTab == null || e.LeftButton != MouseButtonState.Pressed) return;



        var pos   = e.GetPosition(null);



        var delta = pos - _dragStartPoint;



        if (!_isDragging)



        {



            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&



                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;



            _isDragging = true;



            // Only capture mouse once we are sure a drag is happening



            if (sender is FrameworkElement fe2) fe2.CaptureMouse();



            CreateDragGhost(_draggedTab, pos);



        }



        if (_dragGhost != null)



        {



            var cursorDip = GetCursorScreenDip();
            _dragGhost.Left = cursorDip.X + 10;



            _dragGhost.Top  = cursorDip.Y - 24;



        }



        if (SplitDragUpdate()) return;
        UpdateDropIndicator(e.GetPosition(ListTabs));



    }



    public void TabHeader_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)



    {



        if (sender is FrameworkElement fe) fe.ReleaseMouseCapture();



        bool splitDropped = _isDragging && _draggedTab != null && SplitDragDrop(_draggedTab);
        SplitDragEnd();
        if (!splitDropped && _isDragging && _draggedTab != null && _dragInsertIndex >= 0)



        {



            // If multiple tabs are selected, move them all as a group



            var toMove = _multiSelectedTabs.Count >= 2



                ? _multiSelectedTabs.OrderBy(t => _allTabs.IndexOf(t)).ToList()



                : new List<TabViewModel> { _draggedTab };



            int insertAt = _dragInsertIndex;



            // Remove all from current positions (track lowest index for correction)



            var originalIndices = toMove.Select(t => _allTabs.IndexOf(t)).OrderBy(i => i).ToList();



            foreach (var t in toMove) _allTabs.Remove(t);



            // Adjust insert position for removed items that were before it



            int removedBefore = originalIndices.Count(i => i < insertAt);



            insertAt = Math.Clamp(insertAt - removedBefore, 0, _allTabs.Count);



            // Re-insert preserving relative order



            for (int i = 0; i < toMove.Count; i++)



                _allTabs.Insert(Math.Min(insertAt + i, _allTabs.Count), toMove[i]);



            ReflowTabs();



            var dropped = _draggedTab;



            Dispatcher.BeginInvoke(() => {



                if (Tabs.Contains(dropped))              ListTabs.SelectedItem = dropped;



                else if (OverflowTabs.Contains(dropped)) ListOverflowTabs.SelectedItem = dropped;



            });



        }



        DestroyDragGhost();



        _draggedTab      = null;



        _isDragging      = false;



        _dragInsertIndex = -1;



    }



    public void TabHeader_DragOver(object sender, DragEventArgs e)



    {



        e.Effects = e.Data.GetDataPresent("HorizonTab") ? DragDropEffects.Move : DragDropEffects.None;



        e.Handled = true;



    }



    public void TabHeader_Drop(object sender, DragEventArgs e)



    {



        // Handled entirely by MouseLeftButtonUp for mouse drag.



        // This handles the edge case of OS DragDrop being used.



        if (!e.Data.GetDataPresent("HorizonTab")) return;



        if (sender is FrameworkElement fe && fe.DataContext is TabViewModel target)



        {



            var source = (TabViewModel)e.Data.GetData("HorizonTab");



            if (source != null && source != target) DoTabReorder(source, target);



        }



        e.Handled = true;



    }



    private void CreateDragGhost(TabViewModel tab, Point screenPos)



    {



        DestroyDragGhost();



        _dragGhost = new Window



        {



            WindowStyle           = WindowStyle.None,



            AllowsTransparency    = true,



            Background            = System.Windows.Media.Brushes.Transparent,



            IsHitTestVisible      = false,



            ShowInTaskbar         = false,



            Topmost               = true,



            SizeToContent         = SizeToContent.WidthAndHeight,



            Left                  = GetCursorScreenDip().X + 10,



            Top                   = GetCursorScreenDip().Y - 24,



            Opacity               = 0.82



        };



        var border = new Border



        {



            Background      = new System.Windows.Media.SolidColorBrush(



                                  System.Windows.Media.Color.FromArgb(230, 68, 68, 68)),



            CornerRadius    = new CornerRadius(8),



            Padding         = new Thickness(14, 6, 14, 6),



            MinWidth        = 120,



            Effect          = new System.Windows.Media.Effects.DropShadowEffect



                              { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.6 }



        };



        var txt = new TextBlock



        {



            Text            = tab.Title,



            Foreground      = System.Windows.Media.Brushes.White,



            FontWeight      = FontWeights.SemiBold,



            FontSize        = 12,



            MaxWidth        = 160,



            TextTrimming    = TextTrimming.CharacterEllipsis



        };



        border.Child      = txt;



        _dragGhost.Content = border;



        _dragGhost.Show();



    }



    private Point GetCursorScreenDip()
    {
        var devicePoint = PointToScreen(Mouse.GetPosition(this));
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget != null
            ? source.CompositionTarget.TransformFromDevice.Transform(devicePoint)
            : devicePoint;
    }

    private void DestroyDragGhost()



    {



        ClearTabDropGhost();
        _dragGhost?.Close();



        _dragGhost = null;



    }



    private sealed class TabDropGhostAdorner : System.Windows.Documents.Adorner
    {
        private Rect _rect = Rect.Empty;
        private readonly Brush _fill;
        private readonly Pen _pen;

        public TabDropGhostAdorner(UIElement adorned, Color accent) : base(adorned)
        {
            IsHitTestVisible = false;
            var fill = new SolidColorBrush(Color.FromArgb(0x38, accent.R, accent.G, accent.B));
            fill.Freeze();
            _fill = fill;
            var stroke = new SolidColorBrush(Color.FromArgb(0xE6, accent.R, accent.G, accent.B));
            stroke.Freeze();
            var pen = new Pen(stroke, 1.6);
            pen.Freeze();
            _pen = pen;
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = accent,
                BlurRadius = 18,
                ShadowDepth = 0,
                Opacity = 0.9
            };
            BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.7, 1.0, TimeSpan.FromMilliseconds(550))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });
        }

        public Rect GhostRect
        {
            get => _rect;
            set
            {
                if (_rect == value) return;
                _rect = value;
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            if (_rect.IsEmpty || _rect.Width <= 0 || _rect.Height <= 0) return;
            drawingContext.DrawRoundedRectangle(_fill, _pen, _rect, 8, 8);
        }
    }

    private TabDropGhostAdorner? _tabDropGhostPrimary;
    private TabDropGhostAdorner? _tabDropGhostSecondary;
    private ListBox? _tabDropActiveList;
    private int _tabDropActiveSlot = -1;

    private Color GetTabDropGhostAccent()
    {
        if (TryFindResource("Brush_Accent") is SolidColorBrush brush) return brush.Color;
        return Color.FromRgb(0x00, 0xE6, 0x76);
    }

    private static Rect GetTabItemLayoutBounds(ListBox list, FrameworkElement container)
    {
        var parent = VisualTreeHelper.GetParent(container) as FrameworkElement;
        var origin = parent != null ? parent.TransformToAncestor(list).Transform(new Point(0, 0)) : new Point(0, 0);
        var offset = VisualTreeHelper.GetOffset(container);
        return new Rect(origin.X + offset.X, origin.Y + offset.Y, container.ActualWidth, container.ActualHeight);
    }

    private int FindTabDropSlot(ListBox list, Point pos, bool rowAware)
    {
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;
            var b = GetTabItemLayoutBounds(list, container);
            if (rowAware)
            {
                bool earlierRow = pos.Y < b.Top;
                bool sameRow = pos.Y >= b.Top && pos.Y <= b.Bottom;
                if (earlierRow || (sameRow && pos.X < b.X + b.Width / 2)) return i;
            }
            else if (pos.X < b.X + b.Width / 2)
            {
                return i;
            }
        }
        return list.Items.Count;
    }

    private int MapTabDropSlotToIndex(bool secondary, int slot)
    {
        if (!secondary)
        {
            if (slot < ListTabs.Items.Count && ListTabs.Items[slot] is TabViewModel primaryTab)
            {
                int idx = _allTabs.IndexOf(primaryTab);
                if (idx >= 0) return idx;
            }
            if (OverflowTabs.Count > 0)
            {
                int firstOverflow = _allTabs.IndexOf(OverflowTabs[0]);
                if (firstOverflow >= 0) return firstOverflow;
            }
            return _allTabs.Count;
        }

        if (slot < OverflowTabs.Count)
        {
            int idx = _allTabs.IndexOf(OverflowTabs[slot]);
            if (idx >= 0) return idx;
        }
        return _allTabs.Count;
    }

    private TabDropGhostAdorner? GetTabDropGhostAdorner(ListBox list)
    {
        bool secondary = ReferenceEquals(list, ListOverflowTabs);
        var existing = secondary ? _tabDropGhostSecondary : _tabDropGhostPrimary;
        if (existing != null) return existing;
        var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(list);
        if (layer == null) return null;
        var created = new TabDropGhostAdorner(list, GetTabDropGhostAccent());
        layer.Add(created);
        if (secondary) _tabDropGhostSecondary = created; else _tabDropGhostPrimary = created;
        return created;
    }

    private static void ApplyTabDropShift(FrameworkElement container, double target)
    {
        var tt = container.RenderTransform as TranslateTransform;
        if (tt == null || tt.IsFrozen)
        {
            tt = new TranslateTransform();
            container.RenderTransform = tt;
        }
        tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static void ResetTabDropShift(ListBox? list)
    {
        if (list == null) return;
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement container
                && container.RenderTransform is TranslateTransform tt && !tt.IsFrozen)
            {
                tt.BeginAnimation(TranslateTransform.XProperty, null);
                tt.X = 0;
            }
        }
    }

    private void ShowTabDropGhost(ListBox list, int slot)
    {
        if (!ReferenceEquals(list, _tabDropActiveList))
        {
            ResetTabDropShift(_tabDropActiveList);
            var previous = ReferenceEquals(_tabDropActiveList, ListOverflowTabs) ? _tabDropGhostSecondary : _tabDropGhostPrimary;
            if (previous != null) previous.GhostRect = Rect.Empty;
            _tabDropActiveList = list;
            _tabDropActiveSlot = -1;
        }

        if (slot == _tabDropActiveSlot) return;

        var adorner = GetTabDropGhostAdorner(list);
        if (adorner == null) return;

        double slotWidth = TAB_DEFAULT_WIDTH + TAB_MARGIN * 2;
        int n = list.Items.Count;
        var containers = new FrameworkElement?[n];
        var bounds = new Rect[n];
        for (int i = 0; i < n; i++)
        {
            containers[i] = list.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
            bounds[i] = containers[i] != null ? GetTabItemLayoutBounds(list, containers[i]!) : Rect.Empty;
        }

        double refX = 0, refTop = 0, refHeight = 47;
        if (slot < n && !bounds[slot].IsEmpty)
        {
            refX = bounds[slot].X;
            refTop = bounds[slot].Top;
            refHeight = bounds[slot].Height;
        }
        else
        {
            for (int i = n - 1; i >= 0; i--)
            {
                if (bounds[i].IsEmpty) continue;
                refX = bounds[i].Right;
                refTop = bounds[i].Top;
                refHeight = bounds[i].Height;
                break;
            }
        }

        for (int i = 0; i < n; i++)
        {
            if (containers[i] == null) continue;
            bool shift = i >= slot && Math.Abs(bounds[i].Top - refTop) < 2.0;
            ApplyTabDropShift(containers[i]!, shift ? slotWidth : 0.0);
        }

        double ghostHeight = 47.0;
        double ghostY = refHeight > ghostHeight ? refTop + (refHeight - ghostHeight) / 2.0 : refTop;
        adorner.GhostRect = new Rect(refX + TAB_MARGIN, ghostY, TAB_DEFAULT_WIDTH, ghostHeight);
        _tabDropActiveSlot = slot;
    }

    private void ClearTabDropGhost()
    {
        ResetTabDropShift(ListTabs);
        ResetTabDropShift(ListOverflowTabs);
        if (_tabDropGhostPrimary != null)
        {
            System.Windows.Documents.AdornerLayer.GetAdornerLayer(ListTabs)?.Remove(_tabDropGhostPrimary);
            _tabDropGhostPrimary = null;
        }
        if (_tabDropGhostSecondary != null)
        {
            System.Windows.Documents.AdornerLayer.GetAdornerLayer(ListOverflowTabs)?.Remove(_tabDropGhostSecondary);
            _tabDropGhostSecondary = null;
        }
        _tabDropActiveList = null;
        _tabDropActiveSlot = -1;
    }

    private void UpdateDropIndicator(Point posRelativeToTabList)
    {
        bool useSecondary = false;
        Point secondaryPos = default;
        if (OverflowContainer.Visibility == Visibility.Visible && OverflowTabs.Count > 0)
        {
            secondaryPos = Mouse.GetPosition(ListOverflowTabs);
            useSecondary = secondaryPos.X >= 0 && secondaryPos.X <= ListOverflowTabs.ActualWidth
                        && secondaryPos.Y >= 0 && secondaryPos.Y <= ListOverflowTabs.ActualHeight;
        }

        var list = useSecondary ? ListOverflowTabs : ListTabs;
        var pos = useSecondary ? secondaryPos : posRelativeToTabList;
        int slot = FindTabDropSlot(list, pos, useSecondary);
        _dragInsertIndex = MapTabDropSlotToIndex(useSecondary, slot);
        ShowTabDropGhost(list, slot);
    }

    private void UpdateDropIndicatorLegacy(Point posRelativeToTabList)



    {



        // Walk through _allTabs that are in the primary strip (Tabs collection)



        // and figure out which slot the cursor is currently over



        int bestIdx = _allTabs.Count; // default: append at end



        var items = ListTabs.Items;



        for (int i = 0; i < items.Count; i++)



        {



            var container = ListTabs.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;



            if (container == null) continue;



            var bounds = container.TransformToAncestor(ListTabs)



                                   .TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));



            if (posRelativeToTabList.X < bounds.X + bounds.Width / 2)



            {



                bestIdx = i;



                break;



            }



        }



        _dragInsertIndex = bestIdx;



    }



    // Correct reorder — for external callers



    private void ReorderTab(TabViewModel source, TabViewModel target) => DoTabReorder(source, target);



    private void DoTabReorder(TabViewModel source, TabViewModel target)



    {



        int from = _allTabs.IndexOf(source);



        int to   = _allTabs.IndexOf(target);



        if (from < 0 || to < 0 || from == to) return;



        _allTabs.RemoveAt(from);



        if (to > from) to--;   // adjust for the removal



        _allTabs.Insert(to, source);



        ReflowTabs();



        // Keep selection



        if (Tabs.Contains(source))         ListTabs.SelectedItem = source;



        else if (OverflowTabs.Contains(source)) ListOverflowTabs.SelectedItem = source;



    }



    // ────────────────────────────────────────────────────────────────



    // TAB CONTEXT MENU



    // ────────────────────────────────────────────────────────────────



    private TabViewModel? GetTabFromContextMenuSender(object sender)



    {



        if (sender is MenuItem mi)



        {



            // Walk up: MenuItem → ContextMenu → PlacementTarget (Grid or Border)



            if (mi.Parent is ContextMenu cm && cm.PlacementTarget is FrameworkElement el)



                return el.DataContext as TabViewModel;



            // Also handle sub-menu items whose parent is another MenuItem



            if (mi.Parent is MenuItem parentMi)



            {



                if (parentMi.Parent is ContextMenu cm2 && cm2.PlacementTarget is FrameworkElement el2)



                    return el2.DataContext as TabViewModel;



            }



        }



        return null;



    }



    public void TogglePinTab(TabViewModel tab)
    {
        if (tab == null) return;
        tab.IsPinned = !tab.IsPinned;
        if (tab.IsPinned)
        {
            tab.IsCompact = true;
            int insertIdx = _allTabs.TakeWhile(t => t.IsPinned && !ReferenceEquals(t, tab)).Count();
            int curIdx = _allTabs.IndexOf(tab);
            if (curIdx >= 0 && curIdx != insertIdx)
            {
                _allTabs.RemoveAt(curIdx);
                _allTabs.Insert(Math.Min(insertIdx, _allTabs.Count), tab);
            }
            if (!string.IsNullOrEmpty(tab.Url) && !tab.Url.StartsWith("about:") && !SettingsService.Current.PermanentPinnedTabUrls.Contains(tab.Url))
            {
                SettingsService.Current.PermanentPinnedTabUrls.Add(tab.Url);
                SettingsService.Save();
            }
        }
        else
        {
            tab.IsCompact = false;
            if (!string.IsNullOrEmpty(tab.Url))
            {
                SettingsService.Current.PermanentPinnedTabUrls.Remove(tab.Url);
                SettingsService.Save();
            }
        }
        ScheduleReflow();
    }

    public void DuplicateAndPinTab(TabViewModel tab)
    {
        if (tab == null) return;
        string url = string.IsNullOrWhiteSpace(tab.Url) ? "about:blank" : tab.Url;
        CreateNewTab(url, activate: false);
        var created = _allTabs.LastOrDefault();
        if (created != null && !ReferenceEquals(created, tab) && !created.IsPinned)
        {
            TogglePinTab(created);
        }
    }

    private void RestorePinnedTabs()
    {
        var pinnedUrls = SettingsService.Current.PermanentPinnedTabUrls?.ToList();
        if (pinnedUrls == null || pinnedUrls.Count == 0) return;

        foreach (var url in pinnedUrls)
        {
            if (string.IsNullOrWhiteSpace(url)) continue;
            var existing = _allTabs.FirstOrDefault(t => t.Url == url);
            if (existing != null)
            {
                existing.IsPinned = true;
                existing.IsCompact = true;
            }
            else
            {
                CreateNewTab(url, activate: false);
                var created = _allTabs.LastOrDefault();
                if (created != null)
                {
                    created.IsPinned = true;
                    created.IsCompact = true;
                }
            }
        }

        var pinnedList = _allTabs.Where(t => t.IsPinned).ToList();
        for (int i = 0; i < pinnedList.Count; i++)
        {
            int curIdx = _allTabs.IndexOf(pinnedList[i]);
            if (curIdx >= 0 && curIdx != i)
            {
                var pTab = pinnedList[i];
                _allTabs.RemoveAt(curIdx);
                _allTabs.Insert(Math.Min(i, _allTabs.Count), pTab);
            }
        }
        ScheduleReflow();
    }

    public void TabMenu_Duplicate(object sender, RoutedEventArgs e)



    {



        var tab = GetTabFromContextMenuSender(sender);



        if (tab == null) return;



        string currentUrl = tab.Url;



        CreateNewTab(currentUrl);



        // Move the new tab right after the original



        var newTab = _allTabs.LastOrDefault();



        if (newTab != null && newTab != tab)



        {



            int from = _allTabs.IndexOf(newTab);



            int to   = _allTabs.IndexOf(tab) + 1;



            if (from >= 0 && to <= _allTabs.Count && from != to)



            {



                _allTabs.RemoveAt(from);



                _allTabs.Insert(Math.Min(to, _allTabs.Count), newTab);



            }



            ReflowTabs();



        }



    }



    public void TabMenu_Rename(object sender, RoutedEventArgs e)



    {



        var tab = GetTabFromContextMenuSender(sender);



        if (tab == null) return;



        string? newTitle = ShowInputDialog("Rename Tab", "Enter new tab name:", tab.Title);



        if (newTitle != null && newTitle.Trim().Length > 0)



        {



            tab.Title = newTitle.Trim();



            tab.HasCustomTitle = true; // Prevent automatic page-title overwrites



        }



    }



    public void TabMenu_ChangePosition(object sender, RoutedEventArgs e)



    {



        var tab = GetTabFromContextMenuSender(sender);



        if (tab == null) return;



        int total    = _allTabs.Count;



        int current  = _allTabs.IndexOf(tab) + 1;



        string? input = ShowInputDialog("Change Tab Position",



            $"Enter position (1–{total}), or 'row,col' (e.g. 2,3)\n" +



            $"Row×Col takes priority over flat position.\n" +



            $"Current position: {current}",



            current.ToString());



        if (input == null) return;



        input = input.Trim();



        int targetIdx; // 0-based



        if (input.Contains(','))



        {



            var parts = input.Split(',');



            if (parts.Length >= 2 &&



                int.TryParse(parts[0].Trim(), out int row) &&



                int.TryParse(parts[1].Trim(), out int col))



            {



                int tabsPerRow = SettingsService.Current.TabsPerRow;



                targetIdx = Math.Clamp(((row - 1) * tabsPerRow) + (col - 1), 0, total - 1);



            }



            else return;



        }



        else if (int.TryParse(input, out int pos))



        {



            targetIdx = Math.Clamp(pos - 1, 0, total - 1);



        }



        else return;



        int from = _allTabs.IndexOf(tab);



        if (from == targetIdx) return;



        _allTabs.RemoveAt(from);



        _allTabs.Insert(targetIdx, tab);



        ReflowTabs();



        if (Tabs.Contains(tab))              ListTabs.SelectedItem = tab;



        else if (OverflowTabs.Contains(tab)) ListOverflowTabs.SelectedItem = tab;



    }



    public void TabMenu_BringToTop(object sender, RoutedEventArgs e)



    {



        var tab = GetTabFromContextMenuSender(sender);



        if (tab == null) return;



        int from = _allTabs.IndexOf(tab);



        if (from <= 0) return;



        _allTabs.RemoveAt(from);



        _allTabs.Insert(0, tab);



        ReflowTabs();



        if (Tabs.Contains(tab))              ListTabs.SelectedItem = tab;



        else if (OverflowTabs.Contains(tab)) ListOverflowTabs.SelectedItem = tab;



    }



    // ── Multi-tab actions ──────────────────────────────────────────────────────



    private List<TabViewModel> GetMultiTargets()



    {



        // If ≥2 multi-selected, operate on those; otherwise fall back to the active tab



        if (_multiSelectedTabs.Count >= 2)



            return _multiSelectedTabs.OrderBy(t => _allTabs.IndexOf(t)).ToList();



        if (GetCurrentTabViewModel() is TabViewModel cur)



            return new List<TabViewModel> { cur };



        return new List<TabViewModel>();



    }



    public void MultiTab_Duplicate(object sender, RoutedEventArgs e)



    {



        MultiTabContextPopup.IsOpen = false;



        foreach (var tab in GetMultiTargets())



        {



            CreateNewTab(tab.Url);



            var newTab = _allTabs.LastOrDefault();



            if (newTab != null && newTab != tab)



            {



                int from = _allTabs.IndexOf(newTab);



                int to   = _allTabs.IndexOf(tab) + 1;



                if (from >= 0 && to <= _allTabs.Count && from != to)



                {



                    _allTabs.RemoveAt(from);



                    _allTabs.Insert(Math.Min(to, _allTabs.Count), newTab);



                }



            }



        }



        ReflowTabs();



    }



    public void MultiTab_Rename(object sender, RoutedEventArgs e)



    {



        MultiTabContextPopup.IsOpen = false;



        var targets = GetMultiTargets();



        if (targets.Count == 0) return;



        string? newTitle = ShowInputDialog("Rename All Selected Tabs",



            $"Enter a name for all {targets.Count} selected tabs:", targets[0].Title);



        if (string.IsNullOrWhiteSpace(newTitle)) return;



        foreach (var tab in targets)



        {



            tab.Title = newTitle.Trim();



            tab.HasCustomTitle = true;



        }



    }



    public void MultiTab_BringToTop(object sender, RoutedEventArgs e)



    {



        MultiTabContextPopup.IsOpen = false;



        // Move all selected tabs to the front, preserving their relative order



        var targets = GetMultiTargets();



        foreach (var tab in targets) _allTabs.Remove(tab);



        for (int i = targets.Count - 1; i >= 0; i--)



            _allTabs.Insert(0, targets[i]);



        ReflowTabs();



    }



    public void MultiTab_SendToEnd(object sender, RoutedEventArgs e)



    {



        MultiTabContextPopup.IsOpen = false;



        var targets = GetMultiTargets();



        foreach (var tab in targets) _allTabs.Remove(tab);



        foreach (var tab in targets) _allTabs.Add(tab);



        ReflowTabs();



    }



    public void MultiTab_Group(object sender, RoutedEventArgs e)



    {



        MultiTabContextPopup.IsOpen = false;



        var targets = GetMultiTargets();



        if (targets.Count < 2) return;



        // Gather current group name if all tabs share one (prefix "[ name ] ")



        string? existingGroup = null;



        if (targets.All(t => t.Title.StartsWith("[") && t.Title.Contains("] ")))



        {



            var gname = targets[0].Title[1..targets[0].Title.IndexOf("] ")].Trim();



            if (targets.All(t => t.Title.StartsWith($"[{gname}] ")))



                existingGroup = gname;



        }



        string? groupName = ShowInputDialog("Group Tabs",



            $"Enter a group name for {targets.Count} tabs:",



            existingGroup ?? "Group");



        if (string.IsNullOrWhiteSpace(groupName)) return;



        // Move all grouped tabs together (right after the first one) then prefix titles



        var anchor = targets[0];



        int insertIdx = _allTabs.IndexOf(anchor) + 1;



        for (int i = 1; i < targets.Count; i++)



        {



            _allTabs.Remove(targets[i]);



            _allTabs.Insert(Math.Min(insertIdx++, _allTabs.Count), targets[i]);



        }



        foreach (var tab in targets)



        {



            // Strip any existing group prefix first



            string baseTitle = tab.Title;



            if (baseTitle.StartsWith("[") && baseTitle.Contains("] "))



                baseTitle = baseTitle[(baseTitle.IndexOf("] ") + 2)..];



            tab.Title = $"[{groupName.Trim()}] {baseTitle}";



            tab.HasCustomTitle = true;



        }



        ReflowTabs();



    }



    public void MultiTab_SleepAll(object sender, RoutedEventArgs e)



    {



        MultiTabContextPopup.IsOpen = false;



        foreach (var tab in GetMultiTargets().ToList())



            if (!tab.IsSleeping && !tab.NeverSleep) SleepTab(tab);



    }



    public void MultiTab_WakeAll(object sender, RoutedEventArgs e)



    {



        MultiTabContextPopup.IsOpen = false;



        foreach (var tab in GetMultiTargets().ToList())



            if (tab.IsSleeping) WakeTab(tab);



    }



    public void MultiTab_Cancel(object sender, RoutedEventArgs e)



        => MultiTabContextPopup.IsOpen = false;



    public void MultiTab_CloseAll(object sender, RoutedEventArgs e)



    {



        MultiTabContextPopup.IsOpen = false;



        var targets = GetMultiTargets().Where(t => !t.IsPinned).ToList();

        foreach (var tab in targets) CloseTab(tab);



    }



    private void ApplyKeyboardLayout(string langTag)



    {



        if (string.IsNullOrEmpty(langTag)) return;



        try



        {



            var mgr = System.Windows.Input.InputLanguageManager.Current;



            foreach (System.Globalization.CultureInfo ci in mgr.AvailableInputLanguages)



            {



                if (ci.IetfLanguageTag.Equals(langTag, StringComparison.OrdinalIgnoreCase) ||



                    ci.IetfLanguageTag.StartsWith(langTag + "-", StringComparison.OrdinalIgnoreCase) ||



                    ci.TwoLetterISOLanguageName.Equals(langTag, StringComparison.OrdinalIgnoreCase))



                {



                    mgr.CurrentInputLanguage = ci;



                    return;



                }



            }



        }



        catch { }



    }



    public void TabMenu_SetLanguage(object sender, RoutedEventArgs e)



    {



        var tab = GetTabFromContextMenuSender(sender);



        if (tab == null || sender is not MenuItem mi) return;



        string lang = mi.Tag?.ToString() ?? SettingsService.Current.DefaultLanguage;



        tab.Language = lang;



        // Apply immediately to the live browser view



        if (_tabViews.TryGetValue(tab, out var browser))



            _ = browser.ApplyLanguageAsync(lang);



        TrySwitchKeyboardLayout(lang);



    }



    /// <summary>



    /// Activates the Windows keyboard layout matching the given IETF language tag.



    /// Only switches if the language is installed as a Windows input language.



    /// </summary>



    private void TrySwitchKeyboardLayout(string languageTag)



    {



        try



        {



            if (string.IsNullOrEmpty(languageTag)) return;



            string rootTag = languageTag.Split('-')[0];



            int count = GetKeyboardLayoutList(0, Array.Empty<IntPtr>());



            if (count > 0)



            {



                var layouts = new IntPtr[count];



                GetKeyboardLayoutList(count, layouts);



                foreach (var hkl in layouts)



                {



                    int langId = (int)((long)hkl & 0xFFFF);



                    try



                    {



                        var culture = new System.Globalization.CultureInfo(langId);



                        if (culture.TwoLetterISOLanguageName.Equals(rootTag, StringComparison.OrdinalIgnoreCase) ||



                            culture.IetfLanguageTag.Equals(languageTag, StringComparison.OrdinalIgnoreCase))



                        {



                            ActivateKeyboardLayout(hkl, 0);



                            System.Windows.Input.InputLanguageManager.Current.CurrentInputLanguage = culture;



                            IntPtr hWnd = new WindowInteropHelper(this).Handle;



                            if (hWnd != IntPtr.Zero)



                                PostMessage(hWnd, 0x0050 /* WM_INPUTLANGCHANGEREQUEST */, IntPtr.Zero, hkl);



                            IntPtr fg = GetForegroundWindow();



                            if (fg != IntPtr.Zero && fg != hWnd)



                                PostMessage(fg, 0x0050, IntPtr.Zero, hkl);



                            return;



                        }



                    }



                    catch { }



                }



            }



            // Fallback via InputLanguageManager if layout is not yet in the active thread list



            foreach (System.Globalization.CultureInfo culture in



                System.Windows.Input.InputLanguageManager.Current.AvailableInputLanguages)



            {



                if (culture.TwoLetterISOLanguageName.Equals(rootTag, StringComparison.OrdinalIgnoreCase) ||



                    culture.IetfLanguageTag.Equals(languageTag, StringComparison.OrdinalIgnoreCase))



                {



                    var hkl = LoadKeyboardLayout(culture.LCID.ToString("X8"), 1); // KLF_ACTIVATE



                    if (hkl != IntPtr.Zero)



                    {



                        ActivateKeyboardLayout(hkl, 0);



                        System.Windows.Input.InputLanguageManager.Current.CurrentInputLanguage = culture;



                        IntPtr hWnd = new WindowInteropHelper(this).Handle;



                        if (hWnd != IntPtr.Zero)



                            PostMessage(hWnd, 0x0050, IntPtr.Zero, hkl);



                    }



                    return;



                }



            }



        }



        catch { }



    }



    /// <summary>



    /// Builds a language submenu populated from the user's installed Windows input languages,



    /// with any extras from a curated fallback list that aren't already installed.



    /// </summary>



    private List<MenuItem> BuildLanguageMenuItems()



    {



        // Returns parentless MenuItems — callers add them directly to avoid logical-parent conflicts.



        var installed = new List<(string DisplayName, string Tag)>();



        try



        {



            foreach (System.Globalization.CultureInfo lang in System.Windows.Input.InputLanguageManager.Current.AvailableInputLanguages)



            {



                string ietf = lang.IetfLanguageTag;



                string name = lang.DisplayName;



                if (!installed.Any(x => x.Tag == ietf))



                    installed.Add((name, ietf));



            }



        }



        catch { /* fallback to curated only */ }



        var curated = new (string Name, string Tag)[]



        {



            ("English",   "en"), ("Deutsch",   "de"), ("Français",  "fr"),



            ("Español",   "es"), ("Italiano",  "it"), ("Polski",    "pl"),



            ("Português", "pt"), ("Русский",   "ru"), ("中文",        "zh"),



            ("日本語",      "ja"), ("한국어",      "ko"), ("Български", "bg"),



            ("العربية",   "ar"), ("Türkçe",    "tr"), ("Nederlands","nl"),



        };



        var all = new List<(string DisplayName, string Tag)>(installed);



        foreach (var (name, tag) in curated)



        {



            if (!all.Any(x => x.Tag.StartsWith(tag, StringComparison.OrdinalIgnoreCase)))



                all.Add((name, tag));



        }



        all = all



            .OrderByDescending(x => installed.Any(y => y.Tag == x.Tag))



            .ThenBy(x => x.DisplayName)



            .ToList();



        var items = new List<MenuItem>();



        foreach (var (displayName, tag) in all)



        {



            var mi = new MenuItem { Header = displayName, Tag = tag };



            mi.Click += TabMenu_SetLanguage;



            items.Add(mi);



        }



        return items;



    }



        // ── Container & Profile Isolation Engine ────────────────────────────────
    public void SetTabContainer(TabViewModel tab, string? containerId, string? containerName = null, System.Windows.Media.Color? containerColor = null)
    {
        if (tab == null) return;
        if (string.Equals(containerId, "default", StringComparison.OrdinalIgnoreCase))
        {
            containerId = null;
            containerName = null;
            containerColor = null;
        }

        tab.ContainerId = containerId;
        tab.ContainerName = containerName;
        tab.ContainerColor = containerColor;

        if (_tabViews.TryGetValue(tab, out var oldBrowser))
        {
            oldBrowser.ContainerId = containerId;
            string srcUrl = oldBrowser.MainWebView?.Source?.ToString() ?? "";
            string targetUrl = oldBrowser.IsHomeActive 
                ? Controls.BrowserView.HomeSentinel 
                : (!string.IsNullOrEmpty(srcUrl) ? srcUrl : tab.Url);

            if (oldBrowser.MainWebView?.CoreWebView2 != null)
            {
                var newBrowser = new Controls.BrowserView { ContainerId = containerId };
    WireKeyboardNavForBrowser(newBrowser);

                newBrowser.NewTabRequested += (s, url) => CreateNewTab(url);
                newBrowser.HomeStateChanged += () =>
                {
                    if (newBrowser.IsHomeActive)
                    {
                        tab.Title = "Home";
                        tab.Url = Controls.BrowserView.HomeSentinel;
                    }
                    else if (tab.Title == "Home")
                    {
                        tab.Title = "New Tab";
                    }
                    if (CurrentBrowser == newBrowser)
                    {
                        if (newBrowser.IsHomeActive)
                        {
                            OmniboxControl.SetText(Controls.BrowserView.HomeSentinel);
                            MobileOmniboxControl.SetText(Controls.BrowserView.HomeSentinel);
                        }
                        UpdateHeaderHomeState();
                        UpdateBackButtonVisibility();
                    }
                };

                newBrowser.DownloadProgressChanged += (s, info) => Dispatcher.Invoke(() =>
                {
                    RightSidebar.NotifyDownloadProgress(info);
                    OnDownloadPillUpdate(newBrowser, info);
                });
                int idx = ViewContainer.Children.IndexOf(oldBrowser);
                if (idx >= 0)
                {
                    ViewContainer.Children.RemoveAt(idx);
                    ViewContainer.Children.Insert(idx, newBrowser);
                }
                else
                {
                    ViewContainer.Children.Add(newBrowser);
                }

                _tabViews[tab] = newBrowser;
                newBrowser.Visibility = oldBrowser.Visibility;
                if (ReferenceEquals(_activeTabView, oldBrowser)) _activeTabView = newBrowser;
                try { oldBrowser.Teardown(); } catch { }
                newBrowser.Navigate(targetUrl);
            }
        }
    }

    private List<Control> BuildAccountContainerMenuItems(TabViewModel tab)
    {
        var items = new List<Control>();

        var miDefault = new MenuItem
        {
            Header = "\U0001F310  Default (No Container Isolation)",
            IsChecked = !tab.IsIsolatedContainer
        };
        miDefault.Click += (_, _) => SetTabContainer(tab, null);
        items.Add(miDefault);

        var accounts = SettingsService.GetAvailableAccountProfiles();
        if (accounts.Count > 0)
        {
            items.Add(new Separator());
            foreach (var acct in accounts)
            {
                string icon = acct.Provider switch
                {
                    "Google" => "\U0001F7E2",
                    "Microsoft" => "\U0001F535",
                    "Apple" => "\U0001F7E3",
                    _ => "\U0001F536"
                };
                Color col;
                try { col = (Color)ColorConverter.ConvertFromString(acct.ColorHex); }
                catch { col = Color.FromArgb(0xEE, 0x00, 0xE5, 0xFF); }

                var miA = new MenuItem
                {
                    Header = $"{icon}  {acct.DisplayName} ({acct.Email})",
                    IsChecked = string.Equals(tab.ContainerId, acct.ContainerId, StringComparison.OrdinalIgnoreCase)
                };
                string cid = acct.ContainerId;
                string cname = acct.DisplayName;
                miA.Click += (_, _) => SetTabContainer(tab, cid, cname, col);
                items.Add(miA);
            }
        }

        items.Add(new Separator());

        var miIsolated = new MenuItem
        {
            Header = "\U0001F6E1  Isolate in Unique Container",
            ToolTip = "Creates a private container sandbox exclusive to this tab"
        };
        miIsolated.Click += (_, _) =>
        {
            string newId = Guid.NewGuid().ToString("N")[..8];
            SetTabContainer(tab, newId, "Isolated", Color.FromArgb(0xEE, 0x00, 0xE5, 0xFF));
        };
        items.Add(miIsolated);

        var miAddNew = new MenuItem { Header = "\u2795  Add Account Container\u2026" };
        miAddNew.Click += (_, _) =>
        {
            string? email = ShowInputDialog("New Account Profile", "Enter account email (e.g. user@gmail.com, work@company.com):", "");
            if (!string.IsNullOrWhiteSpace(email))
            {
                string name = email.Split('@')[0];
                string prov = email.Contains("gmail") ? "Google" : (email.Contains("outlook") || email.Contains("hotmail") ? "Microsoft" : "Custom");
                string colHex = prov == "Google" ? "#4285F4" : (prov == "Microsoft" ? "#00A4EF" : "#10B981");
                var newProfile = new AccountContainerProfile
                {
                    Email = email.Trim(),
                    DisplayName = name,
                    Provider = prov,
                    ColorHex = colHex
                };
                SettingsService.Current.AccountProfiles.Add(newProfile);
                SettingsService.Save();
                Color col = (Color)ColorConverter.ConvertFromString(colHex);
                SetTabContainer(tab, newProfile.ContainerId, newProfile.DisplayName, col);
            }
        };
        items.Add(miAddNew);

        return items;
    }

    private void TabContextMenu_Opened(object sender, RoutedEventArgs e)



    {



        if (sender is not ContextMenu cm) return;

        cm.Style ??= FindResource("HeaderContextMenuStyle") as Style;



        // If ≥2 tabs are selected, suppress the normal menu and show the multi-tab popup instead



        if (_multiSelectedTabs.Count >= 2)



        {



            cm.IsOpen = false;



            OpenMultiTabContextPopup();



            return;
        }

        var tabTarget = (cm.PlacementTarget as FrameworkElement)?.DataContext as TabViewModel;
        var oldPin = cm.Items.OfType<FrameworkElement>().FirstOrDefault(x => x.Tag?.ToString() == "__pinopt__");
        if (oldPin != null) cm.Items.Remove(oldPin);
        var oldDupPin = cm.Items.OfType<FrameworkElement>().FirstOrDefault(x => x.Tag?.ToString() == "__duppin__");
        if (oldDupPin != null) cm.Items.Remove(oldDupPin);
        if (tabTarget != null)
        {
            var miPin = new MenuItem
            {
                Header = tabTarget.IsPinned ? "\U0001F4CC  Unpin Tab" : "\U0001F4CC  Pin Tab",
                Tag = "__pinopt__"
            };
            miPin.Click += (_, _) => TogglePinTab(tabTarget);
            cm.Items.Insert(0, miPin);

            var miDupPin = new MenuItem
            {
                Header = "\U0001F4CC  Duplicate and Pin Tab",
                Tag = "__duppin__"
            };
            miDupPin.Click += (_, _) => DuplicateAndPinTab(tabTarget);
            cm.Items.Insert(1, miDupPin);
        }

        foreach (var itemObj in cm.Items)



        {



            if (itemObj is MenuItem miCheck)



            {



                if (miCheck.Tag?.ToString() == "multi")



                    miCheck.Visibility = _multiSelectedTabs.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;



                if (miCheck.Tag?.ToString() == "__lang_parent__" && miCheck.Items.Count == 0)
                {
                    foreach (var child in BuildLanguageMenuItems())
                        miCheck.Items.Add(child);
                }
                if (miCheck.Tag?.ToString() == "__account_container_parent__")
                {
                    miCheck.Items.Clear();
                    var acctTab = (cm.PlacementTarget as FrameworkElement)?.DataContext as TabViewModel;
                    if (acctTab != null)
                    {
                        foreach (var child in BuildAccountContainerMenuItems(acctTab))
                            miCheck.Items.Add(child);
                    }
                }



            }



        }



        // ── Sleep options (re-built every open so checkmarks/labels stay in sync) ─



        var sleepOldItems = cm.Items.OfType<FrameworkElement>()



                                    .Where(x => x.Tag?.ToString() == "__sleepopt__")



                                    .ToList();



        foreach (var r in sleepOldItems) cm.Items.Remove(r);



        var sleepTab = (cm.PlacementTarget as FrameworkElement)?.DataContext as TabViewModel;



        if (SettingsService.Current.SleepingTabsEnabled)



        {



            // Insert just before the "__lang_parent__" item so sleep options sit



            // between the standard tab actions and the language submenu.



            int langIdx = -1;



            for (int si = 0; si < cm.Items.Count; si++)



                if (cm.Items[si] is MenuItem smi && smi.Tag?.ToString() == "__lang_parent__")



                { langIdx = si; break; }



            int insertAt = langIdx >= 0 ? langIdx : cm.Items.Count;



            var miSleep = new MenuItem { Header = "💤 Sleep Settings", Tag = "__sleepopt__" };



            // ── Sleep Now ────────────────────────────────────────────────────────



            bool isAlreadySleeping = sleepTab?.IsSleeping == true;



            var miSleepNow = new MenuItem



            {



                Header    = isAlreadySleeping ? "☀️ Wake Tab Now" : "💤 Sleep Tab Now",



                IsEnabled = sleepTab != null && (isAlreadySleeping || (sleepTab?.NeverSleep == false && sleepTab?.IsPlayingAudio == false))



            };



            miSleepNow.Click += (s2, e2) =>



            {



                if (sleepTab == null) return;



                if (sleepTab.IsSleeping) WakeTab(sleepTab);



                else SleepTab(sleepTab);



            };



            miSleep.Items.Add(miSleepNow);



            miSleep.Items.Add(new Separator());



            // ── Never Sleep toggle ───────────────────────────────────────────────



            bool isNeverSleep = sleepTab?.NeverSleep == true;



            var miNever = new MenuItem



            {



                Header    = (isNeverSleep ? "✓ " : "    ") + "Never Sleep This Tab",



                IsEnabled = sleepTab != null



            };



            miNever.Click += (s2, e2) =>



            {



                if (sleepTab == null) return;



                sleepTab.NeverSleep = !sleepTab.NeverSleep;



                if (sleepTab.NeverSleep && sleepTab.IsSleeping) WakeTab(sleepTab);



            };



            miSleep.Items.Add(miNever);



            miSleep.Items.Add(new Separator());



            // ── Custom idle timeout ──────────────────────────────────────────────



            string idleLabel = sleepTab?.SleepIdleMinutesOverride.HasValue == true



                ? $"⏱ Idle Timeout: {sleepTab.SleepIdleMinutesOverride} min  (custom)"



                : $"⏱ Idle Timeout: {SettingsService.Current.SleepingTabsMinutes} min  (global)";



            var miIdle = new MenuItem { Header = idleLabel, IsEnabled = sleepTab != null };



            miIdle.Click += (s2, e2) =>



            {



                if (sleepTab == null) return;



                string? val = ShowInputDialog("Custom Idle Timeout",



                    "Minutes of idle time before this tab sleeps (1–240).\n" +



                    "Leave blank to revert to the global setting.",



                    sleepTab.SleepIdleMinutesOverride?.ToString()



                        ?? SettingsService.Current.SleepingTabsMinutes.ToString());



                if (val == null) return;



                if (string.IsNullOrWhiteSpace(val)) { sleepTab.SleepIdleMinutesOverride = null; return; }



                if (int.TryParse(val, out int mins) && mins >= 1 && mins <= 240)



                    sleepTab.SleepIdleMinutesOverride = mins;



            };



            miSleep.Items.Add(miIdle);



            // ── Custom RAM threshold ─────────────────────────────────────────────



            string ramLabel = sleepTab?.SleepRamThresholdMbOverride.HasValue == true



                ? $"📊 RAM Threshold: {sleepTab.SleepRamThresholdMbOverride} MB  (custom)"



                : $"📊 RAM Threshold: global  ({SLEEP_RAM_MODERATE_MB} MB)";



            var miRam = new MenuItem { Header = ramLabel, IsEnabled = sleepTab != null };



            miRam.Click += (s2, e2) =>



            {



                if (sleepTab == null) return;



                string? val = ShowInputDialog("Custom RAM Threshold",



                    "Sleep this tab only when app RAM (MB) is above this value.\n" +



                    "Leave blank to revert to the global setting.",



                    sleepTab.SleepRamThresholdMbOverride?.ToString() ?? SLEEP_RAM_MODERATE_MB.ToString());



                if (val == null) return;



                if (string.IsNullOrWhiteSpace(val)) { sleepTab.SleepRamThresholdMbOverride = null; return; }



                if (long.TryParse(val, out long rmb) && rmb >= 100 && rmb <= 32768)



                    sleepTab.SleepRamThresholdMbOverride = rmb;



            };



            miSleep.Items.Add(miRam);



            miSleep.Items.Add(new Separator());



            // ── Apply rule to a tab index range ──────────────────────────────────



            var miRange = new MenuItem



            {



                Header    = "↩ Apply Rule to Tab Range…",



                IsEnabled = sleepTab != null && _allTabs.Count > 1



            };



            miRange.Click += (s2, e2) =>



            {



                if (sleepTab == null) return;



                int total = _allTabs.Count;



                string? val = ShowInputDialog("Apply Rule to Tab Range",



                    $"Apply this tab's sleep settings to a range of tab positions.\n" +



                    $"Format: 'start-end' (e.g. '2-6'), or a single number.\n" +



                    $"Total tabs open: {total}",



                    $"1-{total}");



                if (string.IsNullOrWhiteSpace(val)) return;



                int rfrom = 1, rto = total;



                if (val.Contains('-'))



                {



                    var rp = val.Split('-');



                    if (rp.Length == 2



                        && int.TryParse(rp[0].Trim(), out int ra)



                        && int.TryParse(rp[1].Trim(), out int rb))



                    { rfrom = Math.Clamp(ra, 1, total); rto = Math.Clamp(rb, 1, total); }



                }



                else if (int.TryParse(val.Trim(), out int rs))



                    rfrom = rto = Math.Clamp(rs, 1, total);



                for (int ri = rfrom - 1; ri < rto && ri < _allTabs.Count; ri++)



                {



                    _allTabs[ri].NeverSleep                = sleepTab.NeverSleep;



                    _allTabs[ri].SleepIdleMinutesOverride  = sleepTab.SleepIdleMinutesOverride;



                    _allTabs[ri].SleepRamThresholdMbOverride = sleepTab.SleepRamThresholdMbOverride;



                }



            };



            miSleep.Items.Add(miRange);



            miSleep.Items.Add(new Separator());



            // ── Reset / Save ─────────────────────────────────────────────────────



            var miReset = new MenuItem { Header = "↺ Reset to Default", IsEnabled = sleepTab != null };



            miReset.Click += (s2, e2) =>



            {



                if (sleepTab == null) return;



                sleepTab.NeverSleep                = false;



                sleepTab.SleepIdleMinutesOverride  = null;



                sleepTab.SleepRamThresholdMbOverride = null;



                TabSleepRulesService.RemoveRule(sleepTab.Url);



            };



            miSleep.Items.Add(miReset);



            string? sleepDomain = null;



            try



            {



                if (sleepTab != null && Uri.TryCreate(sleepTab.Url, UriKind.Absolute, out var su))



                    sleepDomain = su.Host;



            }



            catch { }



            if (!string.IsNullOrEmpty(sleepDomain))



            {



                var miSave = new MenuItem { Header = $"💾 Save Rule for '{sleepDomain}'" };



                miSave.Click += (s2, e2) =>



                {



                    if (sleepTab == null) return;



                    TabSleepRulesService.SetRule(sleepTab.Url, new TabSleepRulesService.DomainRule



                    {



                        NeverSleep     = sleepTab.NeverSleep,



                        IdleMinutes    = sleepTab.SleepIdleMinutesOverride,



                        RamThresholdMb = sleepTab.SleepRamThresholdMbOverride



                    });



                };



                miSleep.Items.Add(miSave);



            }



            cm.Items.Insert(insertAt, miSleep);



        }



        // ── Media-tab options (re-built every open so labels stay in sync) ──────



        var toRemove = cm.Items.OfType<FrameworkElement>()



                                .Where(x => x.Tag?.ToString() == "__mediaopt__")



                                .ToList();



        foreach (var r in toRemove) cm.Items.Remove(r);



        var tab = (cm.PlacementTarget as FrameworkElement)?.DataContext as TabViewModel;
        if (tab != null)
        {
            var miMute = new MenuItem { Header = tab.IsMuted ? "\U0001F50A  Unmute Tab" : "\U0001F507  Mute Tab", Tag = "__mediaopt__" };
            miMute.Click += (s2, e2) => Switcher_TabMuteToggle(tab);
            cm.Items.Add(miMute);
        }



        if (tab?.HasEverPlayedAudio == true)



        {



            cm.Items.Add(new Separator { Tag = "__mediaopt__" });



            // Tab widening removed



            // ── Marquee toggle ──────────────────────────────────────────────────



            var miMarquee = new MenuItem



            {



                Header = tab.IsMarqueeEnabled ? "Disable Marquee Text"



                                              : "Enable Marquee Text",



                Tag    = "__mediaopt__"



            };



            miMarquee.Click += (s2, e2) => { tab.IsMarqueeEnabled = !tab.IsMarqueeEnabled; };
            cm.Items.Add(miMarquee);
        }
        if (tab != null)
        {
            cm.Items.Add(new Separator { Tag = "__mediaopt__" });
            var miCloseTab = new MenuItem { Header = "\u2715  Close Tab", InputGestureText = "Ctrl+W", Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7B, 0x7B)), Tag = "__mediaopt__" };
            miCloseTab.Click += (s2, e2) => CloseTab(tab);
            if (false)
            {



            }
            cm.Items.Add(miCloseTab);



        }



    }



    public void TabMenu_OpenMultiContext(object sender, RoutedEventArgs e)



        => OpenMultiTabContextPopup();



    private void OpenMultiTabContextPopup()



    {



        int count = Math.Max(_multiSelectedTabs.Count, 2);



        TxtMultiTabHeader.Text = $"{count} TABS SELECTED";



        MultiTabContextPopup.IsOpen = true;



    }



    private string? ShowInputDialog(string title, string prompt, string defaultValue = "")



    {



        var dlg    = new Window



        {



            Title                 = title,



            Width                 = 360,



            SizeToContent         = SizeToContent.Height,



            ResizeMode            = ResizeMode.NoResize,



            WindowStartupLocation = WindowStartupLocation.CenterOwner,



            Owner                 = this,



            Background            = System.Windows.Media.Brushes.Black,



            WindowStyle           = WindowStyle.ToolWindow



        };



        var panel  = new StackPanel { Margin = new Thickness(16) };



        var lbl    = new TextBlock { Text = prompt, Foreground = System.Windows.Media.Brushes.White,



                                     TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };



        var box    = new TextBox  { Text = defaultValue, Background = new System.Windows.Media.SolidColorBrush(



                                        System.Windows.Media.Color.FromRgb(40, 40, 40)),



                                    Foreground = System.Windows.Media.Brushes.White,



                                    BorderThickness = new Thickness(1),



                                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                                    Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 12) };



        var btnRow = new StackPanel { Orientation = Orientation.Horizontal,



                                      HorizontalAlignment = HorizontalAlignment.Right };



        var btnOk  = new Button { Content = "OK",     Width = 70, Margin = new Thickness(0, 0, 8, 0),



                                   IsDefault = true };



        var btnCan = new Button { Content = "Cancel", Width = 70, IsCancel = true };



        string? result = null;



        btnOk.Click  += (s, e2) => { result = box.Text; dlg.DialogResult = true; };



        btnRow.Children.Add(btnOk);



        btnRow.Children.Add(btnCan);



        panel.Children.Add(lbl);



        panel.Children.Add(box);



        panel.Children.Add(btnRow);



        dlg.Content = panel;



        box.SelectAll();



        box.Focus();



        dlg.ShowDialog();



        return result;



    }



    private void MediaTab_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)



    {



        // Hover tab widening removed



    }



    private void MediaTab_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)



    {



        // Hover tab widening removed



    }



    private void MarqueeBorder_SizeChanged(object sender, SizeChangedEventArgs e)



    {



        if (sender is Border border && border.DataContext is TabViewModel tab)



        {



            if (border.Child is StackPanel sp && sp.Children.Count > 0 && sp.Children[0] is TextBlock tb)



            {



                // Marquee only if text is wider than the available space in the expanded tab



                // Available space ≈ expanded width (181) minus controls column (≈130) minus margins



                tab.IsMarqueeNeeded = tb.ActualWidth > border.ActualWidth;



            }



        }



    }



    private void HoverMarquee_SizeChanged(object sender, SizeChangedEventArgs e)



    {



        if (sender is TextBlock tb && tb.DataContext is TabViewModel tab)



        {



            if (VisualTreeHelper.GetParent(tb) is StackPanel sp &&



                VisualTreeHelper.GetParent(sp) is Border border)



            {



                tab.IsMarqueeNeeded = tb.ActualWidth > border.ActualWidth;



            }



        }



    }



    // Web App Install



    private bool _canInstallWebApp;



    private string _lastWebAppUrl = "";



    private WebAppManifest? _matchedWebApp;



    private void UpdateInstallButtonVisibility(string url)



    {



        _lastWebAppUrl = url ?? "";



        _canInstallWebApp =



            !string.IsNullOrEmpty(url) &&



            (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||



             url.StartsWith("http://",  StringComparison.OrdinalIgnoreCase));



        _matchedWebApp = _canInstallWebApp ? WebAppService.FindForUrl(url) : null;



        LogService.Debug("webapp", () => $"InstallButton url={url} canInstall={_canInstallWebApp} matched={(_matchedWebApp == null ? "none" : _matchedWebApp.Id)} buttonPresent={BtnCreateWebApp != null} glyph={(_matchedWebApp != null ? "manage" : "install")}");



        if (BtnCreateWebApp != null)



        {



            BtnCreateWebApp.IsEnabled = _canInstallWebApp;



            BtnCreateWebApp.Opacity   = _canInstallWebApp ? 1.0 : 0.4;



            if (BtnCreateWebApp.Content is TextBlock glyph)



            {



                if (_matchedWebApp != null)



                {



                    glyph.Text = "\uE73E";



                    glyph.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xD9, 0xFF));



                    BtnCreateWebApp.ToolTip = "Manage Web App: " + _matchedWebApp.Name;



                }



                else



                {



                    glyph.Text = "\uE71D";



                    glyph.ClearValue(TextBlock.ForegroundProperty);



                    BtnCreateWebApp.ToolTip = "Install this page as a Web App";



                }



            }



        }



    }



    private static bool IsShortcutPresent(string? path)



    {



        return !string.IsNullOrEmpty(path) && File.Exists(path);



    }



    private void ReportWebAppResult(string action, bool ok, List<string> errors)



    {



        LogService.Write("WEBAPP", $"Manage '{action}' ok={ok} errors={errors.Count}" + (errors.Count > 0 ? " :: " + string.Join(" | ", errors) : ""));



        if (ok && errors.Count == 0) return;



        MessageBox.Show(action + (ok ? " finished with warnings:\n" : " failed:\n") + string.Join("\n", errors),



            "Web App", MessageBoxButton.OK, ok ? MessageBoxImage.Warning : MessageBoxImage.Error);



    }



    private async Task ResetWebAppDataAsync(WebAppManifest m)



    {



        try



        {



            var browser = CurrentBrowser;



            var core = browser?.MainWebView?.CoreWebView2;



            string currentUrl = browser?.MainWebView?.Source?.ToString() ?? "";



            if (core == null || WebAppService.FindForUrl(currentUrl)?.Id != m.Id)



            {



                LogService.Write("WEBAPP", $"Reset data blocked: current tab not on app site. id={m.Id} url={currentUrl}");



                MessageBox.Show("Open this Web App's site in the current tab first, then run Reset data.", "Web App",



                    MessageBoxButton.OK, MessageBoxImage.Information);



                return;



            }



            if (MessageBox.Show(



                    "Reset data for '" + m.Name + "'?\n\nCookies, local storage, IndexedDB, cache and service workers for this site are deleted. " +



                    "You will be signed out of this site everywhere in Horizon, and cookies shared with other sites on the same domain are removed too.\n\nThe Web App itself stays installed.",



                    "Horizon", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)



                return;



            var swReset = Stopwatch.StartNew();



            WebAppHostService.CloseById(m.Id);



            var scopeUri = new Uri(string.IsNullOrEmpty(m.Scope) ? m.StartUrl : m.Scope);



            string origin = scopeUri.GetLeftPart(UriPartial.Authority);



            int cookiesDeleted = 0;



            var cookies = await core.CookieManager.GetCookiesAsync(origin + "/");



            foreach (var c in cookies)



            {



                core.CookieManager.DeleteCookie(c);



                cookiesDeleted++;



            }



            string cdpParams = JsonSerializer.Serialize(new { origin, storageTypes = "all" });



            await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", cdpParams);



            LogService.Write("WEBAPP", $"Reset data done. id={m.Id} origin={origin} cookies={cookiesDeleted}");



            LogService.Debug("webapp", () => $"ResetData id={m.Id} origin={origin} cookies={cookiesDeleted} ms={swReset.ElapsedMilliseconds}");



            core.Reload();



            MessageBox.Show("Data cleared for " + origin + "\nCookies deleted: " + cookiesDeleted, "Web App",



                MessageBoxButton.OK, MessageBoxImage.Information);



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "WebAppManage.ResetData");



            MessageBox.Show("Reset data failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



        }



    }



    private static string TaskbarPinnedDir => Path.Combine(



        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),



        "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");



    private static string? ResolveWebAppShortcut(WebAppManifest m)



    {



        if (IsShortcutPresent(m.StartMenuShortcutPath)) return m.StartMenuShortcutPath;



        if (IsShortcutPresent(m.DesktopShortcutPath)) return m.DesktopShortcutPath;



        return null;



    }



    private static string? FindPinnedTaskbarShortcut(WebAppManifest m)



    {



        try



        {



            string dir = TaskbarPinnedDir;



            if (!Directory.Exists(dir)) return null;



            Type? wsh = Type.GetTypeFromProgID("WScript.Shell");



            if (wsh == null) return null;



            dynamic shell = Activator.CreateInstance(wsh)!;



            string needle = "--webapp-id=" + m.Id;



            foreach (string lnk in Directory.GetFiles(dir, "*.lnk"))



            {



                try



                {



                    dynamic sc = shell.CreateShortcut(lnk);



                    string args = (string)(sc.Arguments ?? "");



                    if (args.Contains(needle, StringComparison.OrdinalIgnoreCase)) return lnk;



                }



                catch (Exception ex)



                {



                    LogService.Write("WEBAPP", "Pinned lnk read failed: " + lnk + " :: " + ex.Message);



                }



            }



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "WebAppManage.FindPinned");



        }



        return null;



    }



    private static bool TryInvokeTaskbarVerb(string lnkPath, bool pin)



    {



        try



        {



            Type? t = Type.GetTypeFromProgID("Shell.Application");



            if (t == null) return false;



            dynamic shell = Activator.CreateInstance(t)!;



            dynamic folder = shell.NameSpace(Path.GetDirectoryName(lnkPath));



            dynamic item = folder.ParseName(Path.GetFileName(lnkPath));



            item.InvokeVerb(pin ? "taskbarpin" : "taskbarunpin");



            return true;



        }



        catch (Exception ex)



        {



            LogService.Write("WEBAPP", "Taskbar verb threw: " + ex.Message);



            return false;



        }



    }



    private async Task ToggleWebAppTaskbarPinAsync(WebAppManifest m)



    {



        try



        {



            bool wasPinned = FindPinnedTaskbarShortcut(m) != null;



            LogService.Debug("webapp", () => $"TaskbarPin start id={m.Id} wasPinned={wasPinned}");



            bool wantPin = !wasPinned;



            string? lnk = ResolveWebAppShortcut(m);



            bool verbWorked = false;



            if (lnk != null)



            {



                bool invoked = TryInvokeTaskbarVerb(lnk, wantPin);



                await Task.Delay(900);



                verbWorked = invoked && (FindPinnedTaskbarShortcut(m) != null) == wantPin;



                LogService.Write("WEBAPP", $"Taskbar {(wantPin ? "pin" : "unpin")} verb invoked={invoked} effective={verbWorked} id={m.Id} lnk={lnk}");



            }



            else



            {



                LogService.Write("WEBAPP", $"Taskbar {(wantPin ? "pin" : "unpin")}: no shortcut available, using guide. id={m.Id}");



            }



            if (verbWorked) return;



            if (wantPin)



            {



                WebAppHostService.OpenOrActivate(m);



                MessageBox.Show(



                    "Windows does not let apps pin themselves to the taskbar.\n\n" +



                    "'" + m.Name + "' was opened. Right-click its icon on the taskbar and choose 'Pin to taskbar'.",



                    "Pin to taskbar", MessageBoxButton.OK, MessageBoxImage.Information);



            }



            else



            {



                MessageBox.Show(



                    "Windows does not let apps unpin themselves.\n\n" +



                    "Right-click the pinned '" + m.Name + "' icon on the taskbar and choose 'Unpin from taskbar'.",



                    "Unpin from taskbar", MessageBoxButton.OK, MessageBoxImage.Information);



            }



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "WebAppManage.TaskbarPin");



            MessageBox.Show("Taskbar pin failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



        }



    }



    private void ShowWebAppManageMenu(WebAppManifest m)



    {



        var cm = new ContextMenu



        {



            StaysOpen = false,



            Style = FindResource("HeaderContextMenuStyle") as Style,
            PlacementTarget = BtnCreateWebApp,



            Placement = PlacementMode.Bottom



        };



        LogService.Debug("webapp", () => $"ManageMenu open id={m.Id} name={m.Name} desktop={IsShortcutPresent(m.DesktopShortcutPath)} startMenu={IsShortcutPresent(m.StartMenuShortcutPath)}");



        bool hasDesktop = IsShortcutPresent(m.DesktopShortcutPath);



        bool hasMenu = IsShortcutPresent(m.StartMenuShortcutPath);



        var miOpen = new MenuItem { Header = "🚀  Open app" };



        miOpen.Click += (_, _) =>



        {



            try { var swOpen = Stopwatch.StartNew(); WebAppHostService.OpenOrActivate(m); LogService.Debug("webapp", () => $"Open id={m.Id} ms={swOpen.ElapsedMilliseconds}"); }



            catch (Exception ex)



            {



                LogService.RecordCrash(ex, "WebAppManage.Open");



                MessageBox.Show("Open failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



            }



        };



        cm.Items.Add(miOpen);



        var miRename = new MenuItem { Header = "✏  Rename…" };



        miRename.Click += (_, _) => Dispatcher.InvokeAsync(() =>



        {



            try



            {



                string? n = ShowInputDialog("Rename Web App", "Enter new name:", m.Name);



                if (string.IsNullOrWhiteSpace(n) || n == m.Name) return;



                var errors = new List<string>();



                bool ok = WebAppService.Rename(m.Id, n, errors);



                ReportWebAppResult("Rename", ok, errors);



            }



            catch (Exception ex)



            {



                LogService.RecordCrash(ex, "WebAppManage.Rename");



                MessageBox.Show("Rename failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



            }



        }, DispatcherPriority.ContextIdle);



        cm.Items.Add(miRename);



        cm.Items.Add(new Separator());



        var miDesktop = new MenuItem { Header = "🖥  Desktop shortcut", IsCheckable = true, IsChecked = hasDesktop, StaysOpenOnClick = false };



        miDesktop.Click += (_, _) =>



        {



            try



            {



                var errors = new List<string>();



                bool ok = WebAppService.SetShortcut(m.Id, true, !hasDesktop, errors);



                ReportWebAppResult("Desktop shortcut " + (!hasDesktop ? "create" : "remove"), ok, errors);



            }



            catch (Exception ex)



            {



                LogService.RecordCrash(ex, "WebAppManage.DesktopShortcut");



                MessageBox.Show("Shortcut change failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



            }



        };



        cm.Items.Add(miDesktop);



        var miStart = new MenuItem { Header = "📋  Start Menu shortcut", IsCheckable = true, IsChecked = hasMenu, StaysOpenOnClick = false };



        miStart.Click += (_, _) =>



        {



            try



            {



                var errors = new List<string>();



                bool ok = WebAppService.SetShortcut(m.Id, false, !hasMenu, errors);



                ReportWebAppResult("Start Menu shortcut " + (!hasMenu ? "create" : "remove"), ok, errors);



            }



            catch (Exception ex)



            {



                LogService.RecordCrash(ex, "WebAppManage.StartMenuShortcut");



                MessageBox.Show("Shortcut change failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



            }



        };



        cm.Items.Add(miStart);



        bool isPinned = FindPinnedTaskbarShortcut(m) != null;



        var miPin = new MenuItem { Header = isPinned ? "📌  Unpin from taskbar" : "📌  Pin to taskbar" };



        miPin.Click += (_, _) => Dispatcher.InvokeAsync(



            async () => await ToggleWebAppTaskbarPinAsync(m),



            DispatcherPriority.ContextIdle);



        cm.Items.Add(miPin);



        cm.Items.Add(new Separator());



        var miIcon = new MenuItem { Header = "🖼  Update icon from this page" };



        miIcon.Click += async (_, _) =>



        {



            var core = CurrentBrowser?.MainWebView?.CoreWebView2;



            if (core == null) return;



            try



            {



                var r = await WebAppService.InstallAsync(



                    m.StartUrl,



                    m.Name,



                    () => WebAppService.FetchHighResIconFromPageAsync(core, new Uri(m.StartUrl)),



                    hasDesktop,



                    hasMenu);



                var errors = new List<string>(r.Errors);



                if (r.Manifest != null && r.Manifest.Name != m.Name)



                    WebAppService.Rename(m.Id, m.Name, errors);



                if (!r.IconOk) errors.Add("No icon could be read from this page.");



                ReportWebAppResult("Update icon", r.Manifest != null && r.IconOk, errors);



            }



            catch (Exception ex)



            {



                LogService.RecordCrash(ex, "WebAppManage.UpdateIcon");



                MessageBox.Show("Icon update failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



            }



        };



        cm.Items.Add(miIcon);



        var miReset = new MenuItem { Header = "🧹  Reset data…" };



        miReset.Click += (_, _) => Dispatcher.InvokeAsync(



            async () => await ResetWebAppDataAsync(m),



            DispatcherPriority.ContextIdle);



        cm.Items.Add(miReset);



        var miFolder = new MenuItem { Header = "📂  Open folder" };



        miFolder.Click += (_, _) =>



        {



            try



            {



                string dir = WebAppService.GetAppDir(m.Id);



                if (!Directory.Exists(dir))



                {



                    LogService.Write("WEBAPP", "Open folder: missing " + dir);



                    MessageBox.Show("Folder not found:\n" + dir, "Web App", MessageBoxButton.OK, MessageBoxImage.Warning);



                    return;



                }



                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });



            }



            catch (Exception ex)



            {



                LogService.RecordCrash(ex, "WebAppManage.OpenFolder");



                MessageBox.Show("Open folder failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



            }



        };



        cm.Items.Add(miFolder);



        cm.Items.Add(new Separator());



        var miUninstall = new MenuItem { Header = "🗑  Uninstall" };



        miUninstall.Click += (_, _) => Dispatcher.InvokeAsync(() =>



        {



            try



            {



                if (MessageBox.Show("Uninstall '" + m.Name + "'?\n\nIts shortcuts and saved files will be deleted.",



                        "Horizon", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)



                    return;



                var errors = new List<string>();



                bool ok = WebAppService.Uninstall(m.Id, errors);



                ReportWebAppResult("Uninstall", ok, errors);



            }



            catch (Exception ex)



            {



                LogService.RecordCrash(ex, "WebAppManage.Uninstall");



                MessageBox.Show("Uninstall failed: " + ex.Message, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



            }



        }, DispatcherPriority.ContextIdle);



        cm.Items.Add(miUninstall);



        cm.IsOpen = true;



    }



    private async void BtnInstallWebApp_Click(object sender, RoutedEventArgs e)



    {



        if (_matchedWebApp != null)



        {



            ShowWebAppManageMenu(_matchedWebApp);



            return;



        }



        var browser = CurrentBrowser;



        var core = browser?.MainWebView?.CoreWebView2;



        if (browser == null || core == null) return;



        string url   = browser.MainWebView.Source?.ToString() ?? "";



        string title = core.DocumentTitle;



        if (string.IsNullOrEmpty(url) || !url.StartsWith("http")) return;



        try



        {



            var s = SettingsService.Current;
            string suggestedName = string.IsNullOrWhiteSpace(title)
                ? (Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "Web App")
                : title.Trim();
            if (suggestedName.Length > 40) suggestedName = suggestedName.Substring(0, 40).Trim();

            var dlg = new Views.WebAppCreateDialog(
                suggestedName,
                url,
                s.WebAppShortcutDesktop,
                s.WebAppShortcutStartMenu)
            {
                Owner = this
            };

            if (dlg.ShowDialog() != true) return;

            var r = await WebAppService.InstallAsync(
                url,
                title,
                () => WebAppService.FetchHighResIconFromPageAsync(core, new Uri(url)),
                dlg.CreateDesktopShortcut,
                dlg.CreateStartMenuShortcut,
                dlg.RegisterInShareMenu,
                dlg.AppName);



            if (r.Manifest == null)



            {



                string err = r.Errors.Count > 0 ? string.Join("\n", r.Errors) : "Unknown error.";



                LogService.Write("WEBAPP", "Install failed: " + err);



                MessageBox.Show("Web App install failed:\n" + err, "Web App", MessageBoxButton.OK, MessageBoxImage.Error);



                return;



            }



            new Views.WebAppInstalledDialog(r) { Owner = this }.ShowDialog();



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "InstallWebApp");



            MessageBox.Show("Failed to install Web App: " + ex.Message, "Error",



                MessageBoxButton.OK, MessageBoxImage.Error);



        }



    }



    // ══════════════════════════════════════════════════════════════════════════



    // HEADER WIDGET



    // ══════════════════════════════════════════════════════════════════════════



    private void InitWidget()



    {



        var modes = SettingsService.Current.WidgetModes;



        int mediaIdx = modes.IndexOf("Media");



        if (mediaIdx >= 0) { modes[mediaIdx] = "Music"; SettingsService.Save(); }



        SyncWidgetCheckboxes();



        SliderWidgetCycle.Value    = SettingsService.Current.WidgetCycleSecs;



        TxtWidgetCycleSecs.Text    = SettingsService.Current.WidgetCycleSecs == 0



                                     ? "Off" : $"{SettingsService.Current.WidgetCycleSecs}s";



        TxtWeatherCity.Text        = SettingsService.Current.WidgetWeatherCity;



        PnlWeatherCity.Visibility  = SettingsService.Current.WidgetModes.Contains("Weather")



                                     ? Visibility.Visible : Visibility.Collapsed;



        _clockTimer.Tick += (s, e) => RefreshWidgetDisplay();



        _clockTimer.Start();



        _clockMode = SettingsService.Current.ClockMode;



        var proc = Process.GetCurrentProcess();



        proc.Refresh();



        _cpuLastTotal = proc.TotalProcessorTime;



        _cpuLastCheck = DateTime.UtcNow;



        {



            string _initCity = SettingsService.Current.WidgetWeatherCity;



            _ = Task.Delay(1800).ContinueWith(_ =>



            {



                if (string.IsNullOrWhiteSpace(_initCity))



                {



                    _initCity = AutoDetectCityAsync().GetAwaiter().GetResult();



                    if (!string.IsNullOrWhiteSpace(_initCity))



                    {



                        Dispatcher.Invoke(() =>



                        {



                            SettingsService.Current.WidgetWeatherCity = _initCity;



                            SettingsService.Save();



                            TxtWeatherCity.Text = _initCity;



                        });



                    }



                }



                if (!string.IsNullOrWhiteSpace(_initCity))



                {



                    Dispatcher.Invoke(() => _ = FetchWeatherAsync(_initCity));



                    Dispatcher.Invoke(() => StartWeatherRefreshTimer(_initCity));



                }



            });



        }



        Services.BatteryBridge.Start();



        Services.BatteryBridge.Updated += () => Dispatcher.Invoke(() =>



        {



            if (CurrentWidgetMode() == "Battery")



            {



                TxtWidget.Text = GetWidgetText();



                UpdateBatteryWidgetVisual();



            }



        });



        RestartWidgetCycleTimer();



        RefreshWidgetDisplay();



        _videoWidgetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };



        _videoWidgetTimer.Tick += VideoWidgetTimer_Tick;



        _videoWidgetTimer.Start();



    }



    



    private void VideoWidgetTimer_Tick(object? sender, EventArgs e)



    {



        string mode = CurrentWidgetMode();



        bool isMedia = mode is "Media" or "Music" or "Video";



        if (!isMedia)



        {



            WidgetVideoImage.Visibility = Visibility.Collapsed;



            return;



        }



        var vidTab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio && t.HasVideo && !t.IsAudioOnlyMode);



        if (vidTab != null)



        {



            if (_tabViews.TryGetValue(vidTab, out var vidBv) && vidBv.MainWebView?.CoreWebView2 != null)



            {



                _ = UpdateTabMediaMetadataAsync(vidTab, vidBv);



            }



            string currentTitle = vidTab.CleanMediaTitle ?? vidTab.Title;
            WidgetVideoImage.Visibility = Visibility.Collapsed;
            TxtWidget.Visibility        = Visibility.Visible;
            TxtWidget.ToolTip           = currentTitle;
            if (!_widgetFading && !string.IsNullOrEmpty(currentTitle))
            {
                TxtWidget.Text = "🎬 " + currentTitle;
            }
            return;
        }

        // Refresh MediaTitle for audio tabs — title changes on services like Spotify/YouTube Music
        // don't reliably fire DocumentTitleChanged, so we poll here every 4 s.
        var audTab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio);
        if (audTab != null && _tabViews.TryGetValue(audTab, out var _aoBv) && _aoBv.MainWebView?.CoreWebView2 != null)
        {
            _ = UpdateTabMediaMetadataAsync(audTab, _aoBv);
        }

        WidgetVideoImage.Visibility = Visibility.Collapsed;
        TxtWidget.Visibility        = Visibility.Visible;
        if (audTab != null)
        {
            string clean = !string.IsNullOrEmpty(audTab.CleanMediaTitle) ? audTab.CleanMediaTitle : (audTab.Title ?? "");
            TxtWidget.ToolTip = clean;
            if (!_widgetFading && !string.IsNullOrEmpty(clean))
            {
                TxtWidget.Text = "🎵 " + clean;
            }
        }
        else
        {
            TxtWidget.ToolTip = null;
        }
    }



    



    private void SyncWidgetCheckboxes()
    {
        var m = SettingsService.Current.WidgetModes;

        // Dynamic extension widgets present in saved modes
        var extDefs = new List<(string Key, string Label)>();
        foreach (var k in m.Where(k => k.StartsWith("Ext:", StringComparison.OrdinalIgnoreCase)))
        {
            string extId = k.Substring(4);
            var ext = ExtensionService.Find(extId);
            string name = ext?.Name ?? "Extension";
            extDefs.Add((k, $"🧩  {name}"));
        }

        var allDefs = _allWidgetDefs.Concat(extDefs).ToList();

        // Enabled widgets appear first in their saved cycle order; disabled ones follow in canonical order
        var enabled  = m.Where(k => allDefs.Any(d => string.Equals(d.Key, k, StringComparison.OrdinalIgnoreCase))).ToList();
        var disabled = _allWidgetDefs.Where(d => !enabled.Any(k => string.Equals(k, d.Key, StringComparison.OrdinalIgnoreCase))).Select(d => d.Key);

        LstWidgetOrder.Items.Clear();

        foreach (var key in enabled.Concat(disabled))
        {
            var entry    = allDefs.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
            string label = entry.Label ?? key;
            bool isOn    = m.Any(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase)) || (key == "Media" && (m.Contains("Music") || m.Contains("Video")));
            LstWidgetOrder.Items.Add(BuildWidgetListItem(key, label, isOn));
        }

        PnlWeatherCity.Visibility = m.Contains("Weather") ? Visibility.Visible : Visibility.Collapsed;
        ChkWidgetDisableCycle.IsChecked = SettingsService.Current.WidgetDisableCycle;
        PnlWidgetCycle.Visibility = (m.Count > 1 && !SettingsService.Current.WidgetDisableCycle)
                                    ? Visibility.Visible : Visibility.Collapsed;
    }



    private ListBoxItem BuildWidgetListItem(string key, string label, bool isChecked)



    {



        var handle = new TextBlock



        {



            Text              = "≡",



            Foreground        = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),



            FontSize          = 14,



            Margin            = new Thickness(0, 0, 8, 0),



            VerticalAlignment = VerticalAlignment.Center,



            Cursor            = Cursors.SizeNS,



            ToolTip           = "Drag to reorder"



        };



        var cb = new CheckBox



        {



            Content           = label,



            Tag               = key,



            IsChecked         = isChecked,



            Foreground        = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),



            VerticalAlignment = VerticalAlignment.Center,



        };



        cb.Click += WidgetModeCheck_Click;



        var grid = new Grid { Margin = new Thickness(2, 2, 2, 2) };



        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });



        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



        Grid.SetColumn(handle, 0);



        Grid.SetColumn(cb, 1);



        grid.Children.Add(handle);



        grid.Children.Add(cb);



        return new ListBoxItem { Content = grid, Tag = key, Background = Brushes.Transparent };



    }



    // Persist the current list order → WidgetModes



    private void SaveWidgetOrder()



    {



        var modes = SettingsService.Current.WidgetModes;



        modes.Clear();



        foreach (ListBoxItem lbi in LstWidgetOrder.Items)



            if (lbi.Content is Grid g &&



                g.Children.OfType<CheckBox>().FirstOrDefault() is CheckBox cb &&



                cb.IsChecked == true && cb.Tag is string key)



                modes.Add(key);



        if (modes.Count == 0) modes.Add("Clock");



        if (_widgetModeIndex >= modes.Count) _widgetModeIndex = 0;



        SettingsService.Save();



        RestartWidgetCycleTimer();



        RefreshWidgetDisplay();



        PnlWidgetCycle.Visibility = (modes.Count > 1 && !SettingsService.Current.WidgetDisableCycle)



                                    ? Visibility.Visible : Visibility.Collapsed;



    }



    private void BtnWidgetMoveUp_Click(object sender, RoutedEventArgs e)



    {



        if (LstWidgetOrder.SelectedItem is not ListBoxItem lbi) return;



        int idx = LstWidgetOrder.Items.IndexOf(lbi);



        if (idx <= 0) return;



        LstWidgetOrder.Items.Remove(lbi);



        LstWidgetOrder.Items.Insert(idx - 1, lbi);



        LstWidgetOrder.SelectedItem = lbi;



        LstWidgetOrder.ScrollIntoView(lbi);



        SaveWidgetOrder();



    }



    private void BtnWidgetMoveDown_Click(object sender, RoutedEventArgs e)



    {



        if (LstWidgetOrder.SelectedItem is not ListBoxItem lbi) return;



        int idx = LstWidgetOrder.Items.IndexOf(lbi);



        if (idx >= LstWidgetOrder.Items.Count - 1) return;



        LstWidgetOrder.Items.Remove(lbi);



        LstWidgetOrder.Items.Insert(idx + 1, lbi);



        LstWidgetOrder.SelectedItem = lbi;



        LstWidgetOrder.ScrollIntoView(lbi);



        SaveWidgetOrder();



    }



    // ── Widget list drag-drop reorder ─────────────────────────────────────────



    private void WidgetList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)



    {



        _widgetDragOrigin = e.GetPosition(null);



        _widgetDragging   = false;



    }



    private void WidgetList_PreviewMouseMove(object sender, MouseEventArgs e)



    {



        if (e.LeftButton != MouseButtonState.Pressed || _widgetDragging) return;



        var pos = e.GetPosition(null);



        if (Math.Abs(pos.X - _widgetDragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&



            Math.Abs(pos.Y - _widgetDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance) return;



        if (LstWidgetOrder.SelectedItem is ListBoxItem lbi)



        {



            _widgetDragging = true;



            DragDrop.DoDragDrop(LstWidgetOrder, new DataObject(typeof(ListBoxItem), lbi), DragDropEffects.Move);



            _widgetDragging = false;



        }



    }



    private void WidgetList_Drop(object sender, DragEventArgs e)



    {



        if (e.Data.GetData(typeof(ListBoxItem)) is not ListBoxItem dragged) return;



        var target = WidgetListFindAncestorItem((DependencyObject)e.OriginalSource);



        if (target == null || ReferenceEquals(target, dragged)) return;



        int fromIdx = LstWidgetOrder.Items.IndexOf(dragged);



        int toIdx   = LstWidgetOrder.Items.IndexOf(target);



        if (fromIdx < 0 || toIdx < 0) return;



        LstWidgetOrder.Items.Remove(dragged);



        LstWidgetOrder.Items.Insert(toIdx, dragged);



        LstWidgetOrder.SelectedItem = dragged;



        SaveWidgetOrder();



    }



    private static ListBoxItem? WidgetListFindAncestorItem(DependencyObject? obj)



    {



        while (obj != null)



        {



            if (obj is ListBoxItem lbi) return lbi;



            obj = VisualTreeHelper.GetParent(obj);



        }



        return null;



    }



    private void RestartWidgetCycleTimer()



    {



        _widgetCycleTimer?.Stop();



        _widgetCycleTimer = null;



        if (SettingsService.Current.WidgetDisableCycle) return; // user disabled auto-cycling



        if (SettingsService.Current.WidgetModes.Count <= 1) return;



        int secs = SettingsService.Current.WidgetCycleSecs;



        if (secs <= 0) return; // 0 = auto-cycling disabled



        _widgetCycleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(secs) };



        _widgetCycleTimer.Tick += (s, e) => CycleWidgetMode(+1);



        _widgetCycleTimer.Start();



    }



    private void CycleWidgetMode(int direction)
    {
        var modes = SettingsService.Current.WidgetModes;
        if (modes.Count == 0) return;
        _widgetModeIndex = (_widgetModeIndex + direction + modes.Count) % modes.Count;
        FadeWidgetContent(GetWidgetText());
        RefreshWidgetDisplay();
    }

    private string CurrentWidgetMode()
    {
        var m = SettingsService.Current.WidgetModes;
        if (m.Count == 0) return "Clock";
        return m[Math.Clamp(_widgetModeIndex, 0, m.Count - 1)];
    }

    private string GetWidgetText()
    {
        string mode = CurrentWidgetMode();
        if (mode.StartsWith("Ext:", StringComparison.OrdinalIgnoreCase))
        {
            string extId = mode.Substring(4);
            var ext = ExtensionService.Find(extId);
            return ext != null ? WidgetTruncate(ext.Name, "Extension") : "Extension";
        }

        return mode switch
        {
            "Clock"         => GetClockText(),
            "CPU"           => $"CPU  {GetCpuPercent():F1}%",
            "RAM"           => $"RAM  {GetCachedRamMb()} MB",
            "Media"         => GetWidgetMediaText(),
            "Music"         => GetWidgetMediaText(),   // legacy alias
            "Weather"       => _weatherCache,
            "Notes"         => WidgetTruncate(SettingsService.Current.WidgetNotes, "📝 (empty)"),
            "Calculator"    => "🧮  Calculator",
            "Converter"     => "⇄   Converter",
            "Calendar"      => DateTime.Now.ToString("dd MMM"),
            "Notifications" => GetNotificationsWidgetText(),
            "Battery"       => GetBatteryWidgetText(),
            _               => "--"
        };
    }



    private string GetBatteryWidgetText()
    {
        if (!Services.BatteryBridge.HasBattery) return "\U0001F50B N/A";
        string icon = Services.BatteryBridge.IsCharging ? "\u26A1" : "\U0001F50B";
        return $"{icon} {Services.BatteryBridge.Percent}%";
    }

    private static Color BatteryColorFor(int percent)
    {
        if (Services.BatteryBridge.IsCharging)
            return Color.FromRgb(0x38, 0xBD, 0xF8); // Electric Cyan
        if (percent <= 20)
            return Color.FromRgb(0xEF, 0x44, 0x44); // Red
        if (percent <= 35)
            return Color.FromRgb(0xFB, 0xBF, 0x24); // Amber
        return Color.FromRgb(0x10, 0xB9, 0x81); // Emerald Green
    }

    private void UpdateBatteryWidgetVisual()
    {
        if (BatteryFillRect == null) return;
        if (!Services.BatteryBridge.HasBattery)
        {
            if (BatteryTrackBorder != null) BatteryTrackBorder.Visibility = Visibility.Collapsed;
            BatteryFillRect.Visibility = Visibility.Collapsed;
            StopBatteryFlash();
            return;
        }

        if (BatteryTrackBorder != null) BatteryTrackBorder.Visibility = Visibility.Visible;

        int percent = Math.Clamp(Services.BatteryBridge.Percent, 0, 100);
        double trackW = BatteryTrackBorder != null && BatteryTrackBorder.ActualWidth > 0 
            ? BatteryTrackBorder.ActualWidth 
            : ((HeaderWidgetBorder.ActualWidth > 0 ? HeaderWidgetBorder.ActualWidth : _widgetDefaultWidth) - 16);
        
        var color = BatteryColorFor(percent);
        BatteryFillRect.Visibility = Visibility.Visible;
        BatteryFillRect.Width      = Math.Max(2, trackW * (percent / 100.0));
        BatteryFillRect.Background = new SolidColorBrush(color);

        string timeInfo = Services.BatteryBridge.TimeRemaining is TimeSpan t && t.TotalMinutes > 0 && t.TotalHours < 24
            ? $" ({FormatTimeSpan(t)} remaining)"
            : "";
        string chargingInfo = Services.BatteryBridge.IsCharging ? "Charging" : "On Battery";
        HeaderWidgetBorder.ToolTip = $"Battery: {percent}% \u00B7 {chargingInfo}{timeInfo}\nClick to open Power & Battery controls";

        if (percent <= BatteryRedThreshold && !Services.BatteryBridge.IsCharging)
            StartBatteryFlash();
        else
            StopBatteryFlash();
    }



    private void StartBatteryFlash()



    {



        if (_batteryFlashTimer != null) return;



        _batteryFlashOn    = false;



        _batteryFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };



        _batteryFlashTimer.Tick += (s, e) =>



        {



            _batteryFlashOn = !_batteryFlashOn;



            BatteryFillRect.Opacity = _batteryFlashOn ? 0.35 : 1.0;



        };



        _batteryFlashTimer.Start();



    }



    private void StopBatteryFlash()



    {



        if (_batteryFlashTimer == null) return;



        _batteryFlashTimer.Stop();



        _batteryFlashTimer = null;



        if (BatteryFillRect != null) BatteryFillRect.Opacity = 1.0;



    }



    private Window? _batteryWidgetWindow = null;



    private void OpenBatteryMenu()



    {



        if (_batteryWidgetWindow != null)



        {



            _batteryWidgetWindow.Activate();



            return;



        }



        Services.BatteryBridge.Refresh();



        var win = new Window



        {



            Width = 300, SizeToContent = SizeToContent.Height,



            WindowStyle = WindowStyle.None, AllowsTransparency = true,



            Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,



            Owner = null, ShowInTaskbar = false, Topmost = true



        };



        ApplyWindowRoundedCorners(win);



        _batteryWidgetWindow = win;



        var shell = new Grid();



        var backdrop = BuildWidgetBackdrop(win);



        shell.Children.Add(backdrop.Root);



        var outerBorder = new Border



        {



            CornerRadius = new CornerRadius(14),



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            BorderThickness = new Thickness(1),



            ClipToBounds = true



        };



        shell.Children.Add(outerBorder);



        var content = new StackPanel { Margin = new Thickness(20, 14, 20, 18) };



        outerBorder.Child = content;



        var titleRow = new Grid();



        var glyphs = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };



        TextBlock MakeGlyph(string g) => new TextBlock



        {



            Text = g, FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center



        };



        var closeGlyph    = MakeGlyph("✕");



        var minimizeGlyph = MakeGlyph("—");



        var pinGlyph      = MakeGlyph("[ ]");



        closeGlyph.PreviewMouseLeftButtonDown    += (s, e) => e.Handled = true;



        minimizeGlyph.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;



        pinGlyph.PreviewMouseLeftButtonDown      += (s, e) => e.Handled = true;



        closeGlyph.MouseLeftButtonUp    += (s, e) => { e.Handled = true; win.Close(); };



        minimizeGlyph.MouseLeftButtonUp += (s, e) => { e.Handled = true; win.ShowInTaskbar = true; win.WindowState = WindowState.Minimized; };



        pinGlyph.MouseLeftButtonUp      += (s, e) => { e.Handled = true; win.Topmost = !win.Topmost; };



        glyphs.Children.Add(closeGlyph);



        glyphs.Children.Add(minimizeGlyph);



        glyphs.Children.Add(pinGlyph);



        titleRow.Children.Add(glyphs);



        titleRow.Background = Brushes.Transparent;



        titleRow.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) win.DragMove(); };



        content.Children.Add(titleRow);



        content.Children.Add(new TextBlock



        {



            Text = "BATTERY STATUS", FontSize = 12, FontWeight = FontWeights.Bold,



            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 6, 0, 12)



        });



        content.Children.Add(new Border



        {



            Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 0, 0, 16)



        });



        var glowColor = Color.FromRgb(0x4D, 0xE8, 0xE0);



        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };



        var percentTb = new TextBlock



        {



            FontSize = 34, FontWeight = FontWeights.SemiBold,



            Foreground = new SolidColorBrush(glowColor),



            TextWrapping = TextWrapping.NoWrap,



            Effect = new System.Windows.Media.Effects.DropShadowEffect



            {



                Color = glowColor, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.85



            }



        };



        var boltTb = new TextBlock



        {



            Text = "⚡", FontSize = 20, Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)),



            Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom



        };



        statusRow.Children.Add(percentTb);



        statusRow.Children.Add(boltTb);



        content.Children.Add(statusRow);



        var statusLabelTb = new TextBlock



        {



            FontSize = 13, FontWeight = FontWeights.Normal,



            Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 0, 0, 16), TextWrapping = TextWrapping.Wrap



        };



        content.Children.Add(statusLabelTb);



        content.Children.Add(new Border



        {



            Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 0, 0, 16)



        });



        Border MakeGlassButton(string label, Action onClick)



        {



            var normalBg = new SolidColorBrush(Color.FromArgb(0x40, 0x30, 0xC0, 0xC8));



            var hoverBg  = new SolidColorBrush(Color.FromArgb(0x60, 0x30, 0xC0, 0xC8));



            var border = new Border



            {



                Height = 38, CornerRadius = new CornerRadius(13),



                Background = normalBg,



                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                BorderThickness = new Thickness(1.2), Margin = new Thickness(0, 0, 0, 10),



                Cursor = Cursors.Hand



            };



            border.Child = new TextBlock



            {



                Text = label, Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,



                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center



            };



            border.MouseEnter += (s, e) => border.Background = hoverBg;



            border.MouseLeave += (s, e) => border.Background = normalBg;



            border.MouseLeftButtonUp += (s, e) => onClick();



            return border;



        }



        var moreInfoHeader = new TextBlock



        {



            Text = "›  More info", FontSize = 11,



            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 10, 0, 0), Cursor = Cursors.Hand



        };



        var moreInfoBody = new TextBlock



        {



            FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap,



            Visibility = Visibility.Collapsed



        };



        bool moreInfoExpanded = false;



        moreInfoHeader.MouseLeftButtonUp += (s, e) =>



        {



            moreInfoExpanded = !moreInfoExpanded;



            moreInfoHeader.Text = (moreInfoExpanded ? "⌄  " : "›  ") + "More info";



            moreInfoBody.Visibility = moreInfoExpanded ? Visibility.Visible : Visibility.Collapsed;



        };



        void UpdateBatteryDisplay()



        {



            if (!Services.BatteryBridge.HasBattery)



            {



                percentTb.Text = "N/A";



                statusLabelTb.Text = "";



                boltTb.Visibility = Visibility.Collapsed;



                moreInfoBody.Text = "No battery detected on this system.";



                return;



            }



            string status = Services.BatteryBridge.IsCharging ? "Charging" : "On battery";



            percentTb.Text = $"{Services.BatteryBridge.Percent}%";



            statusLabelTb.Text = status;



            boltTb.Visibility = Services.BatteryBridge.IsCharging ? Visibility.Visible : Visibility.Collapsed;



            string time = Services.BatteryBridge.TimeRemaining is TimeSpan t ? FormatTimeSpan(t) : "unknown";



            moreInfoBody.Text = Services.BatteryBridge.IsCharging



                ? "Plugged in and charging."



                : $"Time remaining: {time}";



        }



        UpdateBatteryDisplay();



        var refreshBtn = MakeGlassButton("🔄  Refresh", () =>



        {



            Services.BatteryBridge.Refresh();



            RefreshWidgetDisplay();



            UpdateBatteryDisplay();



        });



        content.Children.Add(refreshBtn);



        var settingsBtn = MakeGlassButton("⚙  Windows Battery Settings", () =>



        {



            try { Process.Start(new ProcessStartInfo("ms-settings:batterysaver") { UseShellExecute = true }); }



            catch (Exception ex) { LogService.RecordCrash(ex, "OpenBatterySettings"); }



        });



        content.Children.Add(settingsBtn);



        content.Children.Add(moreInfoHeader);



        content.Children.Add(moreInfoBody);



        win.Content = shell;



        win.Left = Left + (Width - win.Width) / 2;



        win.Top  = Top + 90;



        win.Closing += (s, e) => { win.Owner = null; };



        win.Closed  += (s, e) =>



        {



            _batteryWidgetWindow = null;



            backdrop.Detach();



            Dispatcher.BeginInvoke(new Action(() => { try { if (WindowState != WindowState.Minimized) Activate(); } catch { } }));



        };



        win.Show();



    }



    private string GetNotificationsWidgetText()



    {



        int unread = Services.NotificationCenterService.UnreadCount;



        if (unread == 0) return "🔔  --";



        var latest = Services.NotificationCenterService.History.Count > 0



            ? Services.NotificationCenterService.History[0]



            : null;



        string label = latest != null ? WidgetTruncate(latest.Title, "New") : "New";



        return unread > 1 ? $"🔔  {label}  (+{unread - 1})" : $"🔔  {label}";



    }



    private void InitNotificationsWidget()



    {



        Services.NotificationCenterService.NotificationAdded += entry =>



        {



            Dispatcher.InvokeAsync(() =>



            {



                RefreshWidgetDisplay();



                ShowNotificationToast(entry);



            });



        };



    }



    private void ShowNotificationToast(Services.NotificationEntry entry)



    {



        try



        {



            var toast = new Views.NotificationToast(entry.Origin, entry.Title, entry.Body);



            toast.Show();



        }



        catch (Exception ex)



        {



            LogService.RecordCrash(ex, "ShowNotificationToast");



        }



    }



    private static string RelativeAgo(DateTime t)



    {



        var span = DateTime.Now - t;



        if (span.TotalMinutes < 1) return "just now";



        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} mins ago";



        if (span.TotalHours < 24) return $"{(int)span.TotalHours} hrs ago";



        return $"{(int)span.TotalDays} days ago";



    }



    private static string NotifGlyph(string title) =>



        title.Contains("Calendar", StringComparison.OrdinalIgnoreCase) ? "📅" :



        title.Contains("System", StringComparison.OrdinalIgnoreCase)   ? "🛈" : "📰";



    private void OpenNotificationsListPopup()



    {



        var win = new Window



        {



            Width = 340, MinHeight = 200, MaxHeight = 620, SizeToContent = SizeToContent.Height,



            WindowStyle = WindowStyle.None, AllowsTransparency = true,



            Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,



            Owner = null, ShowInTaskbar = false, Topmost = true



        };



        ApplyWindowRoundedCorners(win);



        var shell = new Grid();



        var backdrop = BuildWidgetBackdrop(win);



        shell.Children.Add(backdrop.Root);



        var outerBorder = new Border



        {



            CornerRadius = new CornerRadius(14),



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            BorderThickness = new Thickness(1),



            ClipToBounds = true



        };



        shell.Children.Add(outerBorder);



        var notifAccent = Color.FromRgb(0x22, 0xE5, 0xFF);



        var outerStack = new DockPanel();



        outerBorder.Child = outerStack;



        // ── Title row ────────────────────────────────────────────────────────



        var titleRow = new Grid { Margin = new Thickness(16, 12, 16, 10) };



        titleRow.Children.Add(new TextBlock { Text = "Notifications", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brushes.White });



        var glyphs = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };



        TextBlock MakeGlyph(string g) => new TextBlock



        {



            Text = g, FontSize = 13, Foreground = new SolidColorBrush(notifAccent),



            Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center



        };



        var minGlyph = MakeGlyph("—"); var expGlyph = MakeGlyph("⤢"); var closeGlyph = MakeGlyph("✕");



        minGlyph.PreviewMouseLeftButtonDown   += (s, e) => e.Handled = true;



        expGlyph.PreviewMouseLeftButtonDown   += (s, e) => e.Handled = true;



        closeGlyph.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;



        minGlyph.MouseLeftButtonUp   += (s, e) => { e.Handled = true; win.Hide(); };



        expGlyph.MouseLeftButtonUp   += (s, e) => { e.Handled = true; win.Topmost = !win.Topmost; };



        closeGlyph.MouseLeftButtonUp += (s, e) => { e.Handled = true; win.Close(); };



        glyphs.Children.Add(minGlyph); glyphs.Children.Add(expGlyph); glyphs.Children.Add(closeGlyph);



        titleRow.Children.Add(glyphs);



        titleRow.Background = Brushes.Transparent;



        titleRow.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) win.DragMove(); };



        DockPanel.SetDock(titleRow, Dock.Top);



        outerStack.Children.Add(titleRow);



        DockPanel.SetDock(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) }, Dock.Top);



        outerStack.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) });



        var scroll = new ScrollViewer



        {



            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,



            MaxHeight = 480



        };



        var root = new StackPanel { Margin = new Thickness(16, 10, 16, 16) };



        scroll.Content = root;



        outerStack.Children.Add(scroll);



        if (Services.NotificationCenterService.History.Count == 0)



        {



            root.Children.Add(new TextBlock



            {



                Text = "No notifications yet",



                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),



                Margin = new Thickness(4, 8, 4, 8)



            });



        }



        else



        {



            foreach (var n in Services.NotificationCenterService.History.ToList())



            {



                var row = new Grid { Margin = new Thickness(0, 0, 0, 14) };



                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



                var iconDot = new Border



                {



                    Width = 40, Height = 40, CornerRadius = new CornerRadius(20),



                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent), BorderThickness = new Thickness(1.4),



                    Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top,



                    Child = new TextBlock { Text = NotifGlyph(n.Title), FontSize = 16, Foreground = new SolidColorBrush(notifAccent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }



                };



                Grid.SetColumn(iconDot, 0);



                row.Children.Add(iconDot);



                var textCol = new StackPanel();



                var headerRow = new Grid();



                headerRow.Children.Add(new TextBlock



                {



                    Text = n.Title + ":", FontSize = 15, Foreground = new SolidColorBrush(notifAccent),



                    TextWrapping = TextWrapping.Wrap



                });



                var rightBit = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };



                rightBit.Children.Add(new TextBlock



                {



                    Text = RelativeAgo(n.Time), FontSize = 10,



                    Foreground = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),



                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)



                });



                var dismissBtn = new Border



                {



                    Width = 18, Height = 18, CornerRadius = new CornerRadius(9),



                    Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),



                    Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,



                    Child = new TextBlock { Text = "✕", FontSize = 8, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }



                };



                var capturedEntry = n;



                dismissBtn.MouseLeftButtonUp += (s, e) =>



                {



                    Services.NotificationCenterService.Remove(capturedEntry);



                    win.Close();



                    OpenNotificationsListPopup();



                };



                rightBit.Children.Add(dismissBtn);



                headerRow.Children.Add(rightBit);



                textCol.Children.Add(headerRow);



                if (!string.IsNullOrEmpty(n.Body))



                {



                    textCol.Children.Add(new TextBlock



                    {



                        Text = n.Body, TextWrapping = TextWrapping.Wrap,



                        Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),



                        Margin = new Thickness(0, 3, 0, 0)



                    });



                }



                Grid.SetColumn(textCol, 1);



                row.Children.Add(textCol);



                root.Children.Add(row);



            }



            var clearBtn = new Border



            {



                CornerRadius = new CornerRadius(14),



                Background = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x00, 0x00)),



                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                BorderThickness = new Thickness(1), Cursor = Cursors.Hand,



                HorizontalAlignment = HorizontalAlignment.Center,



                Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 4, 0, 12),



                Child = new TextBlock { Text = "🗑  Clear all", FontSize = 11, Foreground = Brushes.White }



            };



            clearBtn.MouseLeftButtonUp += (s, e) =>



            {



                Services.NotificationCenterService.Clear();



                RefreshWidgetDisplay();



                win.Close();



            };



            root.Children.Add(clearBtn);



        }



        if (Services.SiteNotificationPermissionService.Entries.Count == 0)



        {



            root.Children.Add(new TextBlock



            {



                Text = "No sites have requested notification access yet",



                Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99)),



                Margin = new Thickness(4, 8, 4, 8)



            });



        }



        else



        {



            foreach (var entry in Services.SiteNotificationPermissionService.Entries.Values)



            {



                var row = new DockPanel { Margin = new Thickness(4, 4, 4, 4) };



                var label = new TextBlock



                {



                    Text = entry.Origin,



                    VerticalAlignment = VerticalAlignment.Center,



                    TextTrimming = TextTrimming.CharacterEllipsis



                };



                DockPanel.SetDock(label, Dock.Left);



                var toggleBtn = MenuButton(entry.Allow ? "🔔 Allowed" : "🔕 Blocked", entry.Allow);



                toggleBtn.Padding = new Thickness(8, 3, 8, 3);



                toggleBtn.HorizontalAlignment = HorizontalAlignment.Right;



                toggleBtn.Click += (s, e) =>



                {



                    Services.SiteNotificationPermissionService.SetAllow(entry.Origin, !entry.Allow);



                    win.Close();



                    OpenNotificationsListPopup();



                };



                row.Children.Add(toggleBtn);



                row.Children.Add(label);



                root.Children.Add(row);



            }



        }



        Services.NotificationCenterService.MarkAllRead();



        RefreshWidgetDisplay();



        win.Closing += (s, e) => { win.Owner = null; backdrop.Detach(); };



        win.Closed  += (s, e) => Dispatcher.BeginInvoke(new Action(() => { try { if (WindowState != WindowState.Minimized) Activate(); } catch { } }));



        win.Content = shell;



        win.Show();



    }



    // Combined media text: prefers video then audio



    internal long GetCachedRamMb()



    {



        if ((DateTime.UtcNow - _ramCacheTime).TotalSeconds >= 5)



        {



            _cachedRamMb  = GetProcessTreeWorkingSetBytes() / 1048576;



            _ramCacheTime = DateTime.UtcNow;



        }



        return _cachedRamMb;



    }



    private string GetWidgetMediaText()



    {



        // Video playing?



        var vidTab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio && t.HasVideo && !t.IsAudioOnlyMode)



                  ?? _allTabs.FirstOrDefault(t => t.HasVideo && !t.IsAudioOnlyMode);



        if (vidTab != null)



            return WidgetTruncate("🎬 " + (vidTab.CleanMediaTitle ?? vidTab.Title), "🎬 No Video");



        // Audio only?



        var audTab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio && (!t.HasVideo || t.IsAudioOnlyMode) && !string.IsNullOrEmpty(t.CleanMediaTitle))



                  ?? _allTabs.FirstOrDefault(t => (!t.HasVideo || t.IsAudioOnlyMode) && !string.IsNullOrEmpty(t.CleanMediaTitle));



        if (audTab != null)



            return WidgetTruncate("🎵 " + audTab.CleanMediaTitle, "🎵 No Audio");



        return "🎵 No Media";



    }



    private static string WidgetTruncate(string text, string fallback)



    {



        if (string.IsNullOrWhiteSpace(text)) return fallback;



        string first = text.Split('\n')[0].Trim();



        return first.Length > 18 ? first[..15] + "…" : first;



    }



    private void RefreshWidgetDisplay()



    {



        string mode = CurrentWidgetMode();



        if (mode != "Media" && mode != "Music") StopMediaWidgetMarquee();



        var _mediaVidTab    = _allTabs.FirstOrDefault(t => t.IsPlayingAudio && t.HasVideo && !t.IsAudioOnlyMode);



        var _mediaAudTab    = _allTabs.FirstOrDefault(t => t.IsPlayingAudio && (!t.HasVideo || t.IsAudioOnlyMode));



        var _mediaActiveTab = _mediaVidTab ?? _mediaAudTab ?? _allTabs.FirstOrDefault(t => t.HasEverPlayedAudio);



        string activeArtist = _mediaActiveTab?.MediaArtist ?? "";



        string activeHost = "";



        if (_mediaActiveTab != null && !string.IsNullOrEmpty(_mediaActiveTab.Url) && Uri.TryCreate(_mediaActiveTab.Url, UriKind.Absolute, out var _mediaUri))



            activeHost = _mediaUri.Host;



        MediaBridge.Publish(



            _mediaActiveTab != null ? (_mediaActiveTab.CleanMediaTitle ?? _mediaActiveTab.Title) : "",



            _mediaActiveTab?.IsPlayingAudio ?? false,



            _mediaActiveTab?.IsMuted ?? false,



            _mediaActiveTab?.HasVideo ?? false,



            _mediaActiveTab != null,



            _mediaActiveTab?.IsAudioOnlyMode ?? false,



            activeArtist,



            activeHost,



            _mediaActiveTab?.PaletteColors);



        bool wantMarquee = mode == "Weather" && SettingsService.Current.WeatherWidgetMarquee;



        bool mediaAuto = IsMediaAutoMode();



        if (!wantMarquee)



        {



            if (_isMarqueeRunning) StopWidgetMarquee();



            if (!_widgetFading && !mediaAuto) TxtWidget.Text = GetWidgetText();



        }



        else



        {



            string marqueeText = mode == "Weather" ? _weatherCache : GetWidgetMediaTextFull();



            double marqueeWidth = mode == "Weather" ? _widgetDefaultWidth : GetMediaMarqueeWidth(marqueeText);



            if (!_isMarqueeRunning || TxtWidget.Text != marqueeText || Math.Abs(_marqueeViewportWidth - (marqueeWidth - 12)) > 0.5)



            {



                StopWidgetMarquee();



                if (!_widgetFading) StartWidgetMarquee(marqueeText, marqueeWidth);



            }



        }



        if (TxtWidgetSub != null)



            TxtWidgetSub.Text = mode == "Clock" ? GetClockSubText() : "";



        if (mode == "Weather" && _weatherWmoCode >= 0)



            StartWeatherWidgetAnimation();



        else if (mode != "Weather")



            StopWeatherWidgetAnimation();



        if (mode == "Battery")
        {
            if (BatteryTrackBorder != null) BatteryTrackBorder.Visibility = Visibility.Visible;
            UpdateBatteryWidgetVisual();
        }
        else
        {
            StopBatteryFlash();
            if (BatteryTrackBorder != null) BatteryTrackBorder.Visibility = Visibility.Collapsed;
            if (BatteryFillRect != null) BatteryFillRect.Visibility = Visibility.Collapsed;
            HeaderWidgetBorder.ToolTip = "Click or swipe \u2191: open controls \u00B7 Swipe \u2190/\u2192: cycle modes \u00B7 Scroll: cycle modes \u00B7 Right-click or swipe \u2193: options";
        }

        if (mode.StartsWith("Ext:", StringComparison.OrdinalIgnoreCase))
        {
            string extId = mode.Substring(4);
            var ext = ExtensionService.Find(extId);
            if (ext != null)
            {
                HeaderWidgetBorder.ToolTip = $"{ext.Name} (Extension Widget)\nClick to open popup \u00B7 Scroll or swipe to cycle \u00B7 Right-click: options";
                if (WidgetExtIcon != null)
                {
                    if (!string.IsNullOrEmpty(ext.IconPath) && System.IO.File.Exists(ext.IconPath))
                    {
                        try
                        {
                            var bi = new System.Windows.Media.Imaging.BitmapImage();
                            bi.BeginInit();
                            bi.UriSource = new Uri(ext.IconPath, UriKind.Absolute);
                            bi.DecodePixelWidth = 36;
                            bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                            bi.EndInit();
                            bi.Freeze();
                            WidgetExtIcon.Source = bi;
                            WidgetExtIcon.Visibility = Visibility.Visible;
                        }
                        catch
                        {
                            WidgetExtIcon.Visibility = Visibility.Collapsed;
                            WidgetExtIcon.Source = null;
                        }
                    }
                    else
                    {
                        WidgetExtIcon.Visibility = Visibility.Collapsed;
                        WidgetExtIcon.Source = null;
                    }
                }
            }
            else
            {
                if (WidgetExtIcon != null)
                {
                    WidgetExtIcon.Visibility = Visibility.Collapsed;
                    WidgetExtIcon.Source = null;
                }
                HeaderWidgetBorder.ToolTip = "Extension Widget\nClick to open \u00B7 Scroll or swipe to cycle \u00B7 Right-click: options";
            }
            if (TxtWidget != null) TxtWidget.FontSize = 13;
        }
        else
        {
            if (WidgetExtIcon != null)
            {
                WidgetExtIcon.Visibility = Visibility.Collapsed;
                WidgetExtIcon.Source = null;
            }
            if (TxtWidget != null) TxtWidget.FontSize = 16;
        }



        if (mode == "Weather")



        {



            if (SettingsService.Current.WeatherWidgetMarquee || SettingsService.Current.WeatherWidgetHoverWiden)



                AnimateWidgetWidth(_widgetDefaultWidth);



            else



                UpdateWeatherWidgetWidth();



        }



        else if (mediaAuto)



            UpdateMediaWidgetLayout();



        else



        {



            StopMediaWidgetMarquee();



            AnimateWidgetWidth(_widgetDefaultWidth);



        }



    }



    private double _sidebarScrollTarget = 0.0;



    private void FadeWidgetContent(string newText)



    {



        if (_widgetFading) { TxtWidget.Text = newText; return; }



        _widgetFading = true;



        var fadeOut = new DoubleAnimation(1.0, 0.0, new Duration(TimeSpan.FromMilliseconds(300)));



        fadeOut.Completed += (s, e) =>



        {



            TxtWidget.Text = newText;



            var fadeIn = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(300)));



            fadeIn.Completed += (s2, e2) => _widgetFading = false;



            TxtWidget.BeginAnimation(UIElement.OpacityProperty, fadeIn);



        };



        TxtWidget.BeginAnimation(UIElement.OpacityProperty, fadeOut);



    }



    internal double GetCpuPercent()



    {



        var now  = DateTime.UtcNow;



        var proc = Process.GetCurrentProcess();



        proc.Refresh();



        double elapsedMs = (now - _cpuLastCheck).TotalMilliseconds;



        if (elapsedMs < 300) return _cpuLastPct;



        double cpuMs   = (proc.TotalProcessorTime - _cpuLastTotal).TotalMilliseconds;



        _cpuLastCheck  = now;



        _cpuLastTotal  = proc.TotalProcessorTime;



        _cpuLastPct    = Math.Clamp(



            Math.Round(cpuMs / elapsedMs / Environment.ProcessorCount * 100.0, 1), 0, 100);



        return _cpuLastPct;



    }



    // ── Weather: shared HTTP client + resilient cache ─────────────────────────



    private static readonly HttpClient _widgetHttp = new(new WeatherRetryHandler()) { Timeout = TimeSpan.FromSeconds(30) };



private sealed class WeatherRetryHandler : DelegatingHandler



{



    public WeatherRetryHandler() : base(new HttpClientHandler()) { }



    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)



    {



        Exception? last = null;



        for (int attempt = 0; attempt < 3; attempt++)



        {



            if (attempt > 0) await Task.Delay(500 * attempt, cancellationToken);



            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);



            cts.CancelAfter(TimeSpan.FromSeconds(8));



            var attemptRequest = new HttpRequestMessage(request.Method, request.RequestUri);



            foreach (var h in request.Headers) attemptRequest.Headers.TryAddWithoutValidation(h.Key, h.Value);



            try



            {



                var response = await base.SendAsync(attemptRequest, cts.Token);



                int code = (int)response.StatusCode;



                if (code < 500 && code != 429) return response;



                last = new HttpRequestException($"HTTP {code}");



                response.Dispose();



            }



            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)



            {



                last = ex;



            }



        }



        throw last ?? new HttpRequestException("Request failed");



    }



}



    private string _weatherLastGood = "";



    private DispatcherTimer? _weatherRefreshTimer;



    private void StartWeatherRefreshTimer(string city)



    {



        _weatherRefreshTimer?.Stop();



        _weatherWidgetAnimTimer?.Stop();



        _weatherRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };



        _weatherRefreshTimer.Tick += (s, e) => _ = FetchWeatherAsync(city);



        _weatherRefreshTimer.Start();



    }



    private async Task FetchWeatherAsync(string city)



    {



        // ── Provider 1: wttr.in (compact format) ─────────────────────────────



        for (int attempt = 0; attempt < 2; attempt++)



        {



            try



            {



                string raw = await _widgetHttp.GetStringAsync(



                    $"https://wttr.in/{Uri.EscapeDataString(city)}?format=3");



                raw = raw.Trim();



                if (raw.Length > 0 && !raw.StartsWith("<") && !raw.StartsWith("Unknown"))



                {



                    _weatherCache    = raw;



                    _weatherLastGood = _weatherCache;



                    WeatherBridge.Publish(_weatherCache, _weatherWmoCode, city);



                    Dispatcher.Invoke(RefreshWidgetDisplay);



                    return;



                }



            }



            catch { if (attempt == 0) await Task.Delay(2500); }



        }



        // ── Provider 2: Open-Meteo (free, no key, very reliable) ─────────────



        try



        {



            // Step 1 — geocode



            string geoJson = await _widgetHttp.GetStringAsync(



                $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language=en&format=json");



            using var geoDoc = JsonDocument.Parse(geoJson);



            if (geoDoc.RootElement.TryGetProperty("results", out var geoResults) && geoResults.GetArrayLength() > 0)



            {



                var loc     = geoResults[0];



                double lat  = loc.GetProperty("latitude").GetDouble();



                double lon  = loc.GetProperty("longitude").GetDouble();



                string name = loc.TryGetProperty("name", out var nm) ? nm.GetString() ?? city : city;



                // Step 2 — current conditions



                string wxJson = await _widgetHttp.GetStringAsync(



                    $"https://api.open-meteo.com/v1/forecast" +



                    $"?latitude={lat.ToString(CultureInfo.InvariantCulture)}" +



                    $"&longitude={lon.ToString(CultureInfo.InvariantCulture)}" +



                    $"&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,relative_humidity_2m" +



                    $"&wind_speed_unit=kmh&timezone=auto&forecast_days=1");



                using var wxDoc  = JsonDocument.Parse(wxJson);



                var cur          = wxDoc.RootElement.GetProperty("current");



                double temp      = cur.GetProperty("temperature_2m").GetDouble();



                int    wmoCode   = cur.GetProperty("weather_code").GetInt32();



                string icon      = WmoCodeToIcon(wmoCode);



                string result    = $"{name}: {icon} {temp:F0}°C";



                _weatherCache    = result;



                _weatherLastGood = _weatherCache;



                _weatherWmoCode  = wmoCode;



                WeatherBridge.Publish(_weatherCache, _weatherWmoCode, name);



                Dispatcher.Invoke(() => { RefreshWidgetDisplay(); UpdateWeatherWidgetAnimation(); });



                return;



            }



        }



        catch { }



        // ── Provider 3: wttr.in JSON fallback (different endpoint) ───────────



        try



        {



            string raw2 = await _widgetHttp.GetStringAsync(



                $"https://wttr.in/{Uri.EscapeDataString(city)}?format=%l:+%C+%t");



            raw2 = raw2.Trim();



            if (raw2.Length > 0 && !raw2.StartsWith("<") && !raw2.StartsWith("Unknown"))



            {



                _weatherCache    = raw2;



                _weatherLastGood = _weatherCache;



                Dispatcher.Invoke(RefreshWidgetDisplay);



                return;



            }



        }



        catch { }



        // ── All providers failed ──────────────────────────────────────────────



        _weatherCache = !string.IsNullOrEmpty(_weatherLastGood) ? _weatherLastGood + " ⚠" : "⛅ N/A";



        Dispatcher.Invoke(() =>



        {



            if (CurrentWidgetMode() == "Weather") FadeWidgetContent(_weatherCache);



        });



    }



    private static string WmoCodeToDescription(int code) => code switch



    {



        0                         => "Clear sky",



        1                         => "Mainly clear",



        2                         => "Partly cloudy",



        3                         => "Overcast",



        45 or 48                  => "Fog",



        51 or 53 or 55            => "Drizzle",



        61                        => "Slight rain",



        63                        => "Moderate rain",



        65                        => "Heavy rain",



        71                        => "Slight snow",



        73                        => "Moderate snow",



        75                        => "Heavy snow",



        77                        => "Snow grains",



        80 or 81 or 82            => "Rain showers",



        85 or 86                  => "Snow showers",



        95                        => "Thunderstorm",



        96 or 99                  => "Thunderstorm + hail",



        _                         => "Unknown"



    };



    private static string WindDirectionToString(int degrees)



    {



        string[] compass = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };



        return compass[((degrees + 22) / 45) % 8];



    }



    private static string WmoCodeToIcon(int code) => code switch



    {



        0                         => "☀️",



        1 or 2                    => "🌤",



        3                         => "☁️",



        45 or 48                  => "🌫",



        51 or 53 or 55            => "🌦",



        61 or 63 or 65            => "🌧",



        71 or 73 or 75 or 77      => "❄️",



        80 or 81 or 82            => "🌧",



        85 or 86                  => "🌨",



        95                        => "⛈",



        96 or 99                  => "⛈",



        _                         => "⛅"



    };



    private static System.Windows.Media.Color WmoCodeToIconColor(int code) => code switch



    {



        0                                            => Color.FromRgb(0xff, 0xcc, 0x00), // sunny gold



        1 or 2                                       => Color.FromRgb(0x88, 0xcc, 0xff), // partly-cloudy sky blue



        3                                            => Color.FromRgb(0xaa, 0xaa, 0xcc), // overcast muted blue-grey



        45 or 48                                     => Color.FromRgb(0xcc, 0xcc, 0xaa), // fog warm grey



        51 or 53 or 55                               => Color.FromRgb(0x77, 0xcc, 0xff), // drizzle light blue



        61 or 63 or 65 or 80 or 81 or 82             => Color.FromRgb(0x44, 0x99, 0xff), // rain blue



        71 or 73 or 75 or 77 or 85 or 86             => Color.FromRgb(0xcc, 0xee, 0xff), // snow icy white-blue



        95 or 96 or 99                               => Color.FromRgb(0xcc, 0x88, 0xff), // thunderstorm violet



        _                                            => Color.FromRgb(0x88, 0xbb, 0xdd),



    };



    // Returns a color-emoji-font TextBlock for a WMO weather icon



    private static TextBlock WeatherIconBlock(int wmoCode, double fontSize, Thickness? margin = null) =>



        new TextBlock



        {



            Text             = WmoCodeToIcon(wmoCode),



            FontSize         = fontSize,



            FontFamily       = new FontFamily("Segoe UI Emoji"),



            Foreground       = new SolidColorBrush(WmoCodeToIconColor(wmoCode)),



            VerticalAlignment = VerticalAlignment.Center,



            Margin           = margin ?? new Thickness(0),



        };



    private static string WmoCodeToAnimatedIcon(int code) => code switch



    {



        0                    => "sunny.gif",



        1                    => "mostly_sunny_author_jason_dwayne.gif",



        2 or 3               => "cloudy.gif",



        45 or 48             => "foggy.gif",



        51 or 53 or 55       => "drizzle.gif",



        56 or 57             => "rain_snow_author_jason_dwayne.gif",



        61 or 63             => "rainy_author_jason_dwayne.gif",



        65 or 80 or 81 or 82 => "heavy_rain.gif",



        66 or 67             => "rain_snow_author_jason_dwayne.gif",



        71 or 73 or 75 or 77 or 85 or 86 => "snowy_author_jason_dwayne.gif",



        95                   => "thunderstorm_author_jason_dwayne.gif",



        96 or 99             => "hail.gif",



        _                    => "cloudy.gif",



    };



    private static FrameworkElement BuildAnimatedWeatherIcon(int wmoCode, double size, Thickness? margin = null)



    {



        string file = WmoCodeToAnimatedIcon(wmoCode);



        string path = System.IO.Path.Combine(AppContext.BaseDirectory, "src", "animated_icons", file);



        var image = new Image



        {



            Width = size, Height = size,



            Stretch = Stretch.Uniform,



            VerticalAlignment = VerticalAlignment.Center,



            Margin = margin ?? new Thickness(0),



        };



        if (System.IO.File.Exists(path))



        {



            ImageBehavior.SetAnimatedSource(image, new BitmapImage(new Uri(path, UriKind.Absolute)));



            ImageBehavior.SetRepeatBehavior(image, System.Windows.Media.Animation.RepeatBehavior.Forever);



        }



        else



        {



            return WeatherIconBlock(wmoCode, size * 0.7, margin);



        }



        return image;



    }



    // ── Current-conditions row helpers ────────────────────────────────────────



    private static string WxHumidityComfort(int h) =>



        h < 25 ? "Very dry — may irritate airways" :



        h < 45 ? "Comfortable" :



        h < 65 ? "Slightly humid — comfortable" :



        h < 80 ? "Humid — may feel muggy" : "Very humid — oppressive";



    private static string WxBeaufort(double kmh) =>



        kmh < 2   ? "Beaufort 0 — Calm" :



        kmh < 12  ? "Beaufort 1-2 — Light air / breeze" :



        kmh < 29  ? "Beaufort 3-4 — Gentle to moderate breeze" :



        kmh < 50  ? "Beaufort 5-6 — Fresh to strong breeze" :



        kmh < 75  ? "Beaufort 7-8 — Near gale / Gale" :



        kmh < 103 ? "Beaufort 9-10 — Severe / Storm" : "Beaufort 11-12 — Violent storm / Hurricane";



    private static string WxPressureTip(double hpa) =>



        hpa > 1022 ? "High pressure — fair weather likely" :



        hpa < 1000 ? "Low pressure — rain / unsettled likely" : "Normal pressure";



    private static string WxUvLabel(double uv) =>



        uv < 3  ? $"UV {uv:F0}  Low" :



        uv < 6  ? $"UV {uv:F0}  Moderate" :



        uv < 8  ? $"UV {uv:F0}  High" :



        uv < 11 ? $"UV {uv:F0}  Very High" : $"UV {uv:F0}  Extreme";



    private static string WxUvProtection(double uv) =>



        uv < 3  ? "No protection needed" :



        uv < 6  ? "Wear sunscreen SPF 30+" :



        uv < 8  ? "SPF 50+, hat recommended" :



                  "Avoid direct sun 10–16h — full protection";



    // Builds the Now-tab structured rows from cached structured fields



    private IEnumerable<UIElement> BuildCurrentConditionsRows()



    {



        var rows = new List<UIElement>();



        if (_weatherWmoCode < 0 || string.IsNullOrEmpty(_cachedWxLoc))



        {



            rows.Add(new TextBlock



            {



                Text = string.IsNullOrWhiteSpace(_weatherDetailCache) ? _weatherCache : _weatherDetailCache,



                Foreground = new SolidColorBrush(WxRowText), FontSize = 12, FontFamily = new FontFamily("Consolas"),



                TextWrapping = TextWrapping.Wrap



            });



            return rows;



        }



        var mono = new FontFamily("Consolas");



        var emoji = new FontFamily("Segoe UI Emoji");



        var iconBrush = new SolidColorBrush(WeatherBridge.ThemeAccentSubtle);



        var labelBrush = new SolidColorBrush(WxMuted);



        TextBlock Icon(string glyph) => new TextBlock



        {



            Text = glyph, FontSize = 13, FontFamily = emoji, Foreground = iconBrush,



            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0)



        };



        TextBlock Val(string text, Brush? fg = null, FontWeight? weight = null) => new TextBlock



        {



            Text = text, FontSize = 12, FontFamily = mono, Foreground = fg ?? new SolidColorBrush(WxRowText),



            FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap



        };



        Grid Cols()



        {



            var g = new Grid();



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



            return g;



        }



        Border Wrap(Grid g, string tip)



        {



            var row = new Border



            {



                Padding = new Thickness(4, 2, 4, 2), CornerRadius = new CornerRadius(3),



                Background = Brushes.Transparent, Child = g



            };



            if (!string.IsNullOrEmpty(tip)) row.ToolTip = tip;



            row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));



            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;



            return row;



        }



        Border Header(UIElement icon, string text, FontWeight weight)



        {



            var g = Cols();



            Grid.SetColumn(icon, 0);



            g.Children.Add(icon);



            var t = Val(text, null, weight);



            Grid.SetColumn(t, 1);



            Grid.SetColumnSpan(t, 2);



            g.Children.Add(t);



            return Wrap(g, "");



        }



        Border Row(UIElement? icon, string label, UIElement value, string tip)



        {



            var g = Cols();



            if (icon != null)



            {



                Grid.SetColumn(icon, 0);



                g.Children.Add(icon);



            }



            var l = new TextBlock



            {



                Text = label, FontSize = 12, FontFamily = mono, Foreground = labelBrush,



                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 0)



            };



            Grid.SetColumn(l, 1);



            g.Children.Add(l);



            Grid.SetColumn(value, 2);



            g.Children.Add(value);



            return Wrap(g, tip);



        }



        rows.Add(Header(Icon("📍"), _cachedWxLoc, FontWeights.SemiBold));



        rows.Add(Header(WeatherIconBlock(_weatherWmoCode, 13), WmoCodeToDescription(_weatherWmoCode), FontWeights.Normal));



        rows.Add(new Border { Height = 8 });



        rows.Add(Row(Icon("🌡"), "Temp", Val($"{_cachedWxTemp:F1}°C  (feels {_cachedWxFeelsLike:F1}°C)"), ""));



        rows.Add(Row(null, "Hi / Lo", Val($"{_cachedWxTempMax:F1}°C  /  {_cachedWxTempMin:F1}°C"), ""));



        rows.Add(Row(Icon("💧"), "Humidity", Val($"{_cachedWxHumidity}%"), WxHumidityComfort(_cachedWxHumidity)));



        rows.Add(Row(Icon("🌬"), "Wind",



            Val($"{_cachedWxWindSpd:F0} km/h {WindDirectionToString(_cachedWxWindDir)}" +



                (_cachedWxWindGust > _cachedWxWindSpd + 5 ? $"  (gusts {_cachedWxWindGust:F0})" : "")),



            WxBeaufort(_cachedWxWindSpd)));



        rows.Add(Row(Icon("🌧"), "Precip",



            Val($"{_cachedWxPrecip:F1} mm now  |  {_cachedWxDailyPrecip:F1} mm today  ({_cachedWxRainChance:F0}% chance)"), ""));



        rows.Add(Row(Icon("🔍"), "Visibility",



            Val(_cachedWxVisM >= 1000 ? $"{_cachedWxVisM / 1000.0:F1} km" : $"{_cachedWxVisM:F0} m"), ""));



        rows.Add(Row(Icon("⏱"), "Pressure", Val($"{_cachedWxPressure:F0} hPa"), WxPressureTip(_cachedWxPressure)));



        rows.Add(Row(Icon("☀"), "UV Index",



            Val($"{_cachedWxUv:F0}  {WxUvLevel(_cachedWxUv)}", new SolidColorBrush(WxUvColor(_cachedWxUv))),



            WxUvProtection(_cachedWxUv)));



        var sun = new StackPanel { Orientation = Orientation.Horizontal };



        sun.Children.Add(Val(_cachedWxSunrise));



        var sunsetIcon = Icon("🌇");



        sunsetIcon.Margin = new Thickness(18, 1, 6, 0);



        sun.Children.Add(sunsetIcon);



        sun.Children.Add(Val("Sunset " + _cachedWxSunset));



        rows.Add(Row(Icon("🌅"), "Sunrise", sun, ""));



        return rows;



    }



    // ── Widget event handlers ─────────────────────────────────────────────────



    public void HeaderWidget_LeftClick(object sender, MouseButtonEventArgs e)
    {
        string mode = CurrentWidgetMode();
        if (mode.StartsWith("Ext:", StringComparison.OrdinalIgnoreCase))
        {
            string extId = mode.Substring(4);
            var ext = ExtensionService.Find(extId);
            if (ext != null)
            {
                RightSidebar_RequestExtensionPopup(this, ext);
            }
            return;
        }

        switch (mode)
        {
            case "Clock":         OpenClockModeMenu();          break;
            case "Notes":         OpenNotesWindow();            break;
            case "Calculator":    OpenCalculatorWindow();       break;
            case "Converter":     OpenConverterWindow();        break;
            case "Calendar":      OpenCalendarWindow();         break;
            case "Weather":       OpenWeatherDetailPopup();     break;
            case "Media":
            case "Music":
            case "Video":         OpenMusicControlsPopup();     break;
            case "CPU":
            case "RAM":           OpenSystemDetailPopup();      break;
            case "Notifications": OpenNotificationsListPopup();  break;
            case "Battery":       OpenBatteryMenu();            break;
        }
    }

    private Window? _systemInfoWindow = null;



    private void OpenSystemDetailPopup()



    {



        if (_systemInfoWindow != null) { _systemInfoWindow.Activate(); return; }



        var win = new Window



        {



            Width = 300, SizeToContent = SizeToContent.Height,



            WindowStyle = WindowStyle.None, AllowsTransparency = true,



            Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,



            Owner = null, ShowInTaskbar = false, Topmost = true



        };



        ApplyWindowRoundedCorners(win);



        _systemInfoWindow = win;



        var shell = new Grid();



        var backdrop = BuildWidgetBackdrop(win);



        shell.Children.Add(backdrop.Root);



        var outerBorder = new Border



        {



            CornerRadius = new CornerRadius(14),



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            BorderThickness = new Thickness(1),



            ClipToBounds = true



        };



        shell.Children.Add(outerBorder);



        var content = new StackPanel { Margin = new Thickness(20, 14, 20, 18) };



        outerBorder.Child = content;



        var titleRow = new Grid();



        var glyphs = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };



        TextBlock MakeGlyph(string g) => new TextBlock



        {



            Text = g, FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center



        };



        var closeGlyph    = MakeGlyph("✕");



        var minimizeGlyph = MakeGlyph("—");



        var pinGlyph      = MakeGlyph("[ ]");



        closeGlyph.PreviewMouseLeftButtonDown    += (s, e) => e.Handled = true;



        minimizeGlyph.PreviewMouseLeftButtonDown += (s, e) => e.Handled = true;



        pinGlyph.PreviewMouseLeftButtonDown      += (s, e) => e.Handled = true;



        closeGlyph.MouseLeftButtonUp    += (s, e) => { e.Handled = true; win.Close(); };



        minimizeGlyph.MouseLeftButtonUp += (s, e) => { e.Handled = true; win.Hide(); };



        pinGlyph.MouseLeftButtonUp      += (s, e) => { e.Handled = true; win.Topmost = !win.Topmost; };



        glyphs.Children.Add(closeGlyph);



        glyphs.Children.Add(minimizeGlyph);



        glyphs.Children.Add(pinGlyph);



        titleRow.Children.Add(new TextBlock



        {



            Text = "SYSTEM INFO", FontSize = 13, FontWeight = FontWeights.Bold,



            Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center



        });



        titleRow.Children.Add(glyphs);



        titleRow.Background = Brushes.Transparent;



        titleRow.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) win.DragMove(); };



        content.Children.Add(titleRow);



        content.Children.Add(new Border



        {



            Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 10, 0, 16)



        });



        var glowColor = Color.FromRgb(0x22, 0xE5, 0xFF);



        TextBlock MakeLabel(string t) => new TextBlock



        {



            Text = t, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center,



            Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 0, 0, 4)



        };



        TextBlock MakeSub(string t) => new TextBlock



        {



            Text = t, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center,



            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 2, 0, 0)



        };



        TextBlock MakeStat() => new TextBlock



        {



            FontSize = 40, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center,



            Foreground = new SolidColorBrush(glowColor),



            Effect = new System.Windows.Media.Effects.DropShadowEffect



            {



                Color = glowColor, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.85



            }



        };



        Border MakeDivider() => new Border



        {



            Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x25, 0xFF, 0xFF, 0xFF)),



            Margin = new Thickness(0, 14, 0, 14)



        };



        content.Children.Add(MakeLabel("CPU Usage"));



        var cpuTb = MakeStat();



        content.Children.Add(cpuTb);



        var cpuSub = MakeSub($"({Environment.ProcessorCount} Cores)");



        content.Children.Add(cpuSub);



        content.Children.Add(MakeDivider());



        content.Children.Add(MakeLabel("RAM Memory"));



        var ramTb = MakeStat();



        content.Children.Add(ramTb);



        content.Children.Add(MakeSub("(incl. WebView2)"));



        content.Children.Add(MakeDivider());



        content.Children.Add(MakeLabel("Total Threads"));



        var threadsTb = MakeStat();



        content.Children.Add(threadsTb);



        void Refresh()



        {



            var proc = Process.GetCurrentProcess(); proc.Refresh();



            cpuTb.Text     = $"{GetCpuPercent():F1}%";



            ramTb.Text     = $"{GetProcessTreeWorkingSetBytes() / 1048576:F0} MB";



            threadsTb.Text = proc.Threads.Count.ToString();



        }



        Refresh();



        var refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };



        refreshTimer.Tick += (_, _) => Refresh();



        refreshTimer.Start();



        content.Children.Add(new Border { Height = 1, Background = Brushes.Transparent, Margin = new Thickness(0, 16, 0, 0) });



        Border MakeGlassButton(string label, Action onClick)



        {



            var normalBg = new SolidColorBrush(Color.FromArgb(0x40, 0x22, 0xE5, 0xFF));



            var hoverBg  = new SolidColorBrush(Color.FromArgb(0x60, 0x22, 0xE5, 0xFF));



            var border = new Border



            {



                Height = 38, CornerRadius = new CornerRadius(19),



                Background = normalBg,



                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                BorderThickness = new Thickness(1.2)



            };



            border.Child = new TextBlock



            {



                Text = label, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,



                Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 13



            };



            border.MouseEnter += (s, e) => border.Background = hoverBg;



            border.MouseLeave += (s, e) => border.Background = normalBg;



            border.Cursor = Cursors.Hand;



            border.MouseLeftButtonUp += (s, e) => onClick();



            return border;



        }



        content.Children.Add(MakeGlassButton("OK", () => win.Close()));



        win.Closing += (s, e) => { win.Owner = null; refreshTimer.Stop(); backdrop.Detach(); };



        win.Closed  += (s, e) =>



        {



            _systemInfoWindow = null;



            Dispatcher.BeginInvoke(new Action(() => { try { if (WindowState != WindowState.Minimized) Activate(); } catch { } }));



        };



        win.Content = shell;



        win.Show();



    }



    // ── XAML Popup stubs (Music/Video widget inline popup) ───────────────────



    // These forward to the same full-featured Window-based controls popup.



    private void MusicPopupBack_Click(object sender, RoutedEventArgs e)    { e.Handled = true; OpenMusicControlsPopup(); }



    private void MusicPopupPlay_Click(object sender, RoutedEventArgs e)    { e.Handled = true; OpenMusicControlsPopup(); }



    private void MusicPopupForward_Click(object sender, RoutedEventArgs e) { e.Handled = true; OpenMusicControlsPopup(); }



    private void MusicPopupMute_Click(object sender, RoutedEventArgs e)    { e.Handled = true; OpenMusicControlsPopup(); }



    private void MusicPopupGoToTab_Click(object sender, RoutedEventArgs e)



    {



        e.Handled = true;



        var tab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio) ?? _allTabs.FirstOrDefault(t => t.HasEverPlayedAudio);



        if (tab == null) return;



        if (Tabs.Contains(tab))              ListTabs.SelectedItem         = tab;



        else if (OverflowTabs.Contains(tab)) ListOverflowTabs.SelectedItem = tab;



    }



    // ── Widget swipe / click dispatcher ──────────────────────────────────────



    // MouseDown records the press origin; MouseMove arms the swipe flag once



    // movement exceeds the threshold; MouseUp dispatches:



    //   • No movement          → left-click action  (open widget control)



    //   • Horizontal swipe →   → next widget mode



    //   • Horizontal swipe ←   → previous widget mode



    //   • Vertical   swipe ↑   → open widget control (same as click)



    //   • Vertical   swipe ↓   → open settings popup (same as right-click)



    public void HeaderWidget_MouseDown(object sender, MouseButtonEventArgs e)



    {



        if (sender is not UIElement el) return;



        _widgetSwipeStart = e.GetPosition(el);



        _widgetSwiping    = false;



        el.CaptureMouse();



        e.Handled = true;



    }



    public void HeaderWidget_MouseMove(object sender, MouseEventArgs e)



    {



        if (e.LeftButton != MouseButtonState.Pressed || sender is not UIElement el) return;



        var pos = e.GetPosition(el);



        if (Math.Abs(pos.X - _widgetSwipeStart.X) > _widgetSwipePx ||



            Math.Abs(pos.Y - _widgetSwipeStart.Y) > _widgetSwipePx)



            _widgetSwiping = true;



    }



    public void HeaderWidget_MouseUp(object sender, MouseButtonEventArgs e)



    {



        if (sender is not UIElement el) return;



        el.ReleaseMouseCapture();



        var pos = e.GetPosition(el);



        double dx = pos.X - _widgetSwipeStart.X;



        double dy = pos.Y - _widgetSwipeStart.Y;



        if (!_widgetSwiping)



        {



            // Short tap — open the widget's control window



            HeaderWidget_LeftClick(sender, e);



        }



        else if (Math.Abs(dx) >= Math.Abs(dy))



        {



            // Horizontal swipe: right→ = previous (−1), left← = next (+1)



            CycleWidgetMode(dx < 0 ? +1 : -1);



        }



        else



        {



            // Vertical swipe: up↑ = open control, down↓ = settings popup



            if (dy < 0) HeaderWidget_LeftClick(sender, e);



            else        HeaderWidget_RightClick(sender, e);



        }



        _widgetSwiping = false;



        e.Handled = true;



    }



    public void HeaderWidget_RightClick(object sender, MouseButtonEventArgs e)



    {



        SyncWidgetCheckboxes();



        SliderWidgetCycle.Value   = SettingsService.Current.WidgetCycleSecs;



        TxtWidgetCycleSecs.Text   = $"{SettingsService.Current.WidgetCycleSecs}s";



        TxtWeatherCity.Text       = SettingsService.Current.WidgetWeatherCity;



        PnlWeatherCity.Visibility = SettingsService.Current.WidgetModes.Contains("Weather")



                                    ? Visibility.Visible : Visibility.Collapsed;



        WidgetContextPopup.IsOpen = true;



        e.Handled = true;



    }



    public void HeaderWidget_MouseWheel(object sender, MouseWheelEventArgs e)



        => CycleWidgetMode(e.Delta > 0 ? -1 : +1);



    private void BtnWidgetPrev_Click(object sender, RoutedEventArgs e)



        => CycleWidgetMode(-1);



    private void BtnWidgetNext_Click(object sender, RoutedEventArgs e)



        => CycleWidgetMode(+1);



    private void BtnWidgetNav_RightClick(object sender, MouseButtonEventArgs e)



    {



        WidgetContextPopup.IsOpen = true;



        e.Handled = true;



    }



    private void WidgetModeCheck_Click(object sender, RoutedEventArgs e)



    {



        if (sender is not CheckBox cb) return;



        // DisableCycle is a special toggle, not a widget mode



        if (cb.Name == "ChkWidgetDisableCycle")



        {



            SettingsService.Current.WidgetDisableCycle = cb.IsChecked == true;



            SettingsService.Save();



            RestartWidgetCycleTimer();



            SyncWidgetCheckboxes();



            return;



        }



        if (cb.Tag is not string mode) return;



        var modes = SettingsService.Current.WidgetModes;



        if (cb.IsChecked == true)



        {



            if (!modes.Contains(mode)) modes.Add(mode);



            if (mode == "Weather")



            {



                PnlWeatherCity.Visibility = Visibility.Visible;



                if (!string.IsNullOrWhiteSpace(SettingsService.Current.WidgetWeatherCity))



                    _ = FetchWeatherAsync(SettingsService.Current.WidgetWeatherCity);



            }



        }



        else



        {



            modes.Remove(mode);



            if (mode == "Weather") PnlWeatherCity.Visibility = Visibility.Collapsed;



            // Always keep at least Clock



            if (modes.Count == 0)



            {



                modes.Add("Clock");



                foreach (ListBoxItem lbi in LstWidgetOrder.Items)



                    if (lbi.Tag is string k && k == "Clock" && lbi.Content is Grid g)



                        if (g.Children.OfType<CheckBox>().FirstOrDefault() is CheckBox ck)



                            ck.IsChecked = true;



            }



            if (_widgetModeIndex >= modes.Count) _widgetModeIndex = 0;



        }



        SettingsService.Save();



        RestartWidgetCycleTimer();



        RefreshWidgetDisplay();



        PnlWidgetCycle.Visibility = (modes.Count > 1 && !SettingsService.Current.WidgetDisableCycle)



                                    ? Visibility.Visible : Visibility.Collapsed;



    }



    private void SliderWidgetCycle_Changed(object sender,



        System.Windows.RoutedPropertyChangedEventArgs<double> e)



    {



        int secs = (int)Math.Round(e.NewValue);



        SettingsService.Current.WidgetCycleSecs = secs;



        if (TxtWidgetCycleSecs != null)



            TxtWidgetCycleSecs.Text = secs == 0 ? "Off" : $"{secs}s";



        SettingsService.Save();



        RestartWidgetCycleTimer();



    }



    private void TxtWeatherCity_KeyDown(object sender, KeyEventArgs e)



    {



        if (e.Key != Key.Return) return;



        string city = TxtWeatherCity.Text.Trim();



        SettingsService.Current.WidgetWeatherCity = city;



        SettingsService.Save();



        if (!string.IsNullOrEmpty(city)) _ = FetchWeatherAsync(city);



        WidgetContextPopup.IsOpen = false;



    }



    private void TxtWeatherCity_LostFocus(object sender, RoutedEventArgs e)



    {



        string city = TxtWeatherCity.Text.Trim();



        if (city == SettingsService.Current.WidgetWeatherCity) return;



        SettingsService.Current.WidgetWeatherCity = city;



        SettingsService.Save();



        if (!string.IsNullOrEmpty(city)) _ = FetchWeatherAsync(city);



    }



    // ── Music Controls popup (left-click on Music/Video widget) ──────────────



    private void OpenMusicControlsPopup()



    {



        if (_mediaWidgetWindow != null)



        {



            _mediaWidgetWindow.ShowInTaskbar = false;



            _mediaWidgetWindow.WindowState    = WindowState.Normal;



            _mediaWidgetWindow.Activate();



            return;



        }



        // Find the best candidate tab (currently playing, or last that played)



        var tab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio)



               ?? _allTabs.FirstOrDefault(t => t.HasEverPlayedAudio);



        var win = new Window



        {



            Width            = 320,



            SizeToContent    = SizeToContent.Height,



            WindowStyle      = WindowStyle.None, AllowsTransparency = true,



            Background       = Brushes.Transparent,



            ResizeMode       = ResizeMode.NoResize,



            Owner            = null,



            ShowInTaskbar    = false,



            Topmost          = true,



        };



        _mediaWidgetWindow = win;



        ApplyWindowRoundedCorners(win);



        var shell = new Grid();



        var backdrop = BuildWidgetBackdrop(win);



        shell.Children.Add(backdrop.Root);



        var outerBorder = new Border



        {



            CornerRadius = new CornerRadius(14),



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            BorderThickness = new Thickness(1),



            ClipToBounds = true



        };



        shell.Children.Add(outerBorder);



        var root = new StackPanel { Margin = new Thickness(14, 10, 14, 14) };



        outerBorder.Child = root;



        var mediaAccent = Color.FromRgb(0x22, 0xE5, 0xFF);



        var titleRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };



        titleRow.Children.Add(new TextBlock



        {



            Text = "Music Playing", FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),



            VerticalAlignment = VerticalAlignment.Center



        });



        var titleBtnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };



        var minimizeGlyph = new TextBlock



        {



            Text = "🗕", FontSize = 13, Foreground = new SolidColorBrush(mediaAccent),



            Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 10, 0)



        };



        minimizeGlyph.PreviewMouseLeftButtonDown += (s, e) => { e.Handled = true; };



        minimizeGlyph.MouseLeftButtonUp += (s, e) =>



        {



            e.Handled = true;



            win.ShowInTaskbar = true;



            win.WindowState   = WindowState.Minimized;



        };



        var closeGlyph = new TextBlock



        {



            Text = "✕", FontSize = 13, Foreground = new SolidColorBrush(mediaAccent),



            Cursor = Cursors.Hand



        };



        closeGlyph.PreviewMouseLeftButtonDown += (s, e) => { e.Handled = true; };



        closeGlyph.MouseLeftButtonUp += (s, e) => { e.Handled = true; win.Close(); };



        titleBtnRow.Children.Add(minimizeGlyph);



        titleBtnRow.Children.Add(closeGlyph);



        titleRow.Children.Add(titleBtnRow);



        titleRow.Background = Brushes.Transparent;



        titleRow.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) win.DragMove(); };



        root.Children.Add(titleRow);



        root.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 0, 0, 12) });



        // Track title



        var titleBlock = new TextBlock



        {



            Text         = tab != null ? (tab.CleanMediaTitle ?? tab.Title) : "Nothing playing",



            Foreground   = new SolidColorBrush(mediaAccent),



            FontSize     = 20,



            FontWeight   = FontWeights.Bold,



            TextWrapping = TextWrapping.Wrap,



            TextTrimming = TextTrimming.CharacterEllipsis,



            MaxWidth     = 280,



            Margin       = new Thickness(0, 0, 0, 4),



            Effect = new System.Windows.Media.Effects.DropShadowEffect



            {



                Color = mediaAccent, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.75



            }



        };



        root.Children.Add(titleBlock);  



        // Tab name (artist/source - avoid title duplication)
        string initialArtist = !string.IsNullOrWhiteSpace(tab?.MediaArtist)
            ? tab.MediaArtist
            : (!string.IsNullOrWhiteSpace(tab?.MediaOriginHost)
                ? tab.MediaOriginHost
                : (!string.IsNullOrWhiteSpace(tab?.DomainTitle)
                    ? tab.DomainTitle
                    : (tab != null && !string.IsNullOrEmpty(tab.Title) && tab.Title != titleBlock.Text ? tab.Title : "")));

        var sourceBlock = new TextBlock
        {
            Text         = initialArtist,
            Foreground   = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)),
            FontSize     = 11,
            Margin       = new Thickness(0, 0, 0, 10),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        root.Children.Add(sourceBlock);



        // Controls row



        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };



        Style MakePillStyle(double cornerRadius)



        {



            var pillBg     = new SolidColorBrush(Color.FromArgb(0x50, 0x20, 0x20, 0x20));



            var pillBorder = new SolidColorBrush(Color.FromArgb(0x80, 0x22, 0xE5, 0xFF));



            var hoverBg    = new SolidColorBrush(Color.FromArgb(0x30, 0x22, 0xE5, 0xFF));



            var borderFactory = new FrameworkElementFactory(typeof(Border), "PillBorder");



            borderFactory.SetValue(Border.BackgroundProperty, pillBg);



            borderFactory.SetValue(Border.BorderBrushProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent));



            borderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));



            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(cornerRadius));



            var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));



            presenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);



            presenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);



            borderFactory.AppendChild(presenterFactory);



            var template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };



            var hoverTrigger = new Trigger { Property = Button.IsMouseOverProperty, Value = true };



            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "PillBorder"));



            template.Triggers.Add(hoverTrigger);



            var style = new Style(typeof(Button));



            style.Setters.Add(new Setter(Button.TemplateProperty, template));



            style.Setters.Add(new Setter(Button.ForegroundProperty, System.Windows.Media.Brushes.White));



            style.Setters.Add(new Setter(Button.CursorProperty, System.Windows.Input.Cursors.Hand));



            style.Setters.Add(new Setter(Button.BorderThicknessProperty, new Thickness(0)));



            style.Setters.Add(new Setter(Button.PaddingProperty, new Thickness(0)));



            return style;



        }



        var ctrlPillStyle = MakePillStyle(17);



        var widePillStyle  = MakePillStyle(15);



        Button MakeCtrlBtn(string symbol, string tooltip) => new Button



        {



            Content  = symbol,



            Width    = 38,



            Height   = 34,



            FontSize = 15,



            Margin   = new Thickness(3, 0, 3, 0),



            Style    = ctrlPillStyle,



            ToolTip  = tooltip,



        };



        var btnPrev    = MakeCtrlBtn("⏮", "Previous Track");



        var btnBack    = MakeCtrlBtn("⏪", "-10s");



        var btnPP      = MakeCtrlBtn(tab?.IsPlayingAudio == true ? "⏸" : "▶", "Play / Pause");



        var btnFwd     = MakeCtrlBtn("⏩", "+10s");



        var btnNext    = MakeCtrlBtn("⏭", "Next Track");



        var btnMute    = MakeCtrlBtn(tab?.IsMuted == true ? "🔇" : "🔊", "Toggle Mute");



        if (tab != null && _tabViews.TryGetValue(tab, out var browser))



        {



            const string prevScript = TrackPrevScript;
            const string prevScriptLegacy =



                "(() => { const b = document.querySelector(" +



                "'.ytp-prev-button,[data-testid=\"previous-button\"],.skipControl__previous," +



                "tp-yt-paper-icon-button#previous-button,#previous-button,.previous-button," +



                "[aria-label=\"Previous\"],[aria-label=\"Previous track\"],[title=\"Previous\"]'); " +



                "if(b){b.click();}else{const m=document.querySelector('video,audio');if(m)m.currentTime=0;}})()";



            const string nextScript = TrackNextScript;
            const string nextScriptLegacy =



                "(() => { const b = document.querySelector(" +



                "'.ytp-next-button,[data-testid=\"next-button\"],.skipControl__next," +



                "tp-yt-paper-icon-button#next-button,#next-button,.next-button," +



                "[aria-label=\"Next\"],[aria-label=\"Next track\"],[title=\"Next\"]'); " +



                "if(b){b.click();}else{const m=document.querySelector('video,audio');if(m&&isFinite(m.duration))m.currentTime=m.duration-0.1;}})()";



            btnPrev.Click += async (s, e) =>



            {



                e.Handled = true;



                await (browser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(prevScript) ?? Task.CompletedTask);



            };



            btnBack.Click += async (s, e) =>



            {



                e.Handled = true;



                await (browser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(



                    "(() => { const v=document.querySelector('video,audio'); if(v) v.currentTime=Math.max(0,v.currentTime-10); })()") ?? Task.CompletedTask);



            };



            btnBack.PreviewMouseRightButtonUp += async (s, e) =>



            {



                e.Handled = true;



                await (browser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(prevScript) ?? Task.CompletedTask);



            };



            btnPP.Click += async (s, e) =>



            {



                e.Handled = true;



                await (browser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(



                    "(() => { const m=document.querySelector('video,audio'); if(m){if(m.paused)m.play().catch(()=>{});else m.pause();} })()") ?? Task.CompletedTask);



                btnPP.Content = tab.IsPlayingAudio ? "⏸" : "▶";



            };



            btnFwd.Click += async (s, e) =>



            {



                e.Handled = true;



                await (browser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(



                    "(() => { const v=document.querySelector('video,audio'); if(v) v.currentTime=Math.min(v.duration||v.currentTime,v.currentTime+10); })()") ?? Task.CompletedTask);



            };



            btnNext.Click += async (s, e) =>



            {



                e.Handled = true;



                await (browser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(nextScript) ?? Task.CompletedTask);



            };



            btnFwd.MouseRightButtonUp += async (s, e) =>



            {



                e.Handled = true;



                await (browser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(nextScript) ?? Task.CompletedTask);



            };



            btnMute.Click += (s, e) =>



            {



                e.Handled = true;



                if (browser.MainWebView?.CoreWebView2 != null)



                {



                    browser.MainWebView.CoreWebView2.IsMuted = !browser.MainWebView.CoreWebView2.IsMuted;



                    tab.IsMuted = browser.MainWebView.CoreWebView2.IsMuted;



                    btnMute.Content = tab.IsMuted ? "🔇" : "🔊";



                }



            };



        }



        else



        {



            foreach (var b in new[] { btnPrev, btnBack, btnPP, btnFwd, btnNext, btnMute })



                b.IsEnabled = false;



        }



        foreach (var b in new[] { btnPrev, btnBack, btnPP, btnFwd, btnNext, btnMute })



            btnRow.Children.Add(b);



        root.Children.Add(btnRow);



        var progressRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };



        var timeElapsed = new TextBlock { Text = "0:00", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Foreground = System.Windows.Media.Brushes.White, Width = 32, TextAlignment = TextAlignment.Right };



        var progressSlider = new Slider { Minimum = 0, Maximum = 1000, Value = 0, Width = 130, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };



        var timeTotal = new TextBlock { Text = "0:00", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Foreground = System.Windows.Media.Brushes.White, Width = 32 };



        progressRow.Children.Add(timeElapsed);



        progressRow.Children.Add(progressSlider);



        progressRow.Children.Add(timeTotal);



        root.Children.Add(progressRow);



        string FormatMediaTime(double seconds)



        {



            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) seconds = 0;



            var ts = TimeSpan.FromSeconds(seconds);



            return ts.Hours > 0 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");



        }



        bool userSeeking = false;



        progressSlider.PreviewMouseLeftButtonDown += (s, e) => userSeeking = true;



        if (tab != null && _tabViews.TryGetValue(tab, out var progressBrowser))



        {



            progressSlider.PreviewMouseLeftButtonUp += (s, e) =>



            {



                userSeeking = false;



                if (progressSlider.Tag is double dur && dur > 0)



                {



                    double seekTime = (progressSlider.Value / 1000.0) * dur;



                    _ = progressBrowser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(



                        $"(() => {{ const v=document.querySelector('video,audio'); if(v) v.currentTime={seekTime.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}; }})()");



                }



            };



            var progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };



            progressTimer.Tick += async (s, e) =>



            {



                var core = progressBrowser.MainWebView?.CoreWebView2;



                if (core == null) return;



                try



                {



                    string raw = await core.ExecuteScriptAsync(



                        "(() => { const v=document.querySelector('video,audio'); return v ? JSON.stringify({t:v.currentTime||0,d:v.duration||0}) : '{}'; })()");



                    string json = System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? "{}";



                    using var doc = System.Text.Json.JsonDocument.Parse(json);



                    double t = doc.RootElement.TryGetProperty("t", out var tp) ? tp.GetDouble() : 0;



                    double d = doc.RootElement.TryGetProperty("d", out var dp) ? dp.GetDouble() : 0;



                    timeElapsed.Text = FormatMediaTime(t);



                    timeTotal.Text   = FormatMediaTime(d);



                    progressSlider.Tag = d;



                    if (!userSeeking && d > 0)
                        progressSlider.Value = Math.Min(1000, (t / d) * 1000.0);

                    if (tab != null)
                    {
                        _ = UpdateTabMediaMetadataAsync(tab, progressBrowser);
                        string curTitle = !string.IsNullOrEmpty(tab.CleanMediaTitle) ? tab.CleanMediaTitle : (tab.Title ?? "");
                        string curArtist = !string.IsNullOrWhiteSpace(tab.MediaArtist)
                            ? tab.MediaArtist
                            : (!string.IsNullOrWhiteSpace(tab.MediaOriginHost)
                                ? tab.MediaOriginHost
                                : (!string.IsNullOrWhiteSpace(tab.DomainTitle)
                                    ? tab.DomainTitle
                                    : (tab.Title != curTitle ? (tab.Title ?? "") : "")));

                        if (!string.IsNullOrEmpty(curTitle) && titleBlock.Text != curTitle)
                        {
                            titleBlock.Text = curTitle;
                            RefreshWidgetDisplay();
                        }
                        if (!string.IsNullOrEmpty(curArtist) && sourceBlock.Text != curArtist)
                        {
                            sourceBlock.Text = curArtist;
                        }
                    }
                }
                catch { }



            };



            progressTimer.Start();



            win.Closed += (s, e) => progressTimer.Stop();



        }



        else



        {



            progressSlider.IsEnabled = false;



        }



        // Audio Only toggle + Mini-player (PiP)



        if (tab != null && _tabViews.TryGetValue(tab, out var aoBrowser))



        {



            var aoRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };



            var aoBtn = new Button



            {



                Content  = tab.IsAudioOnlyMode ? "🎵 Audio Only: ON" : "🎵 Audio Only: OFF",



                Width    = 140,



                Height   = 30,



                FontSize = 12,



                Margin   = new Thickness(0, 4, 3, 0),



                Style    = widePillStyle,



            };



            aoBtn.Click += async (s, e) =>



            {



                tab.IsAudioOnlyMode = !tab.IsAudioOnlyMode;



                aoBtn.Content = tab.IsAudioOnlyMode ? "🎵 Audio Only: ON" : "🎵 Audio Only: OFF";



                await (aoBrowser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(



                    "(() => { document.querySelectorAll('video').forEach(v => v.style.opacity = v.style.opacity === '0' ? '1' : '0'); })()") ?? Task.CompletedTask);



            };



            var pipBtn = new Button



            {



                Content  = "🗔  Mini Player",



                Width    = 140,



                Height   = 30,



                FontSize = 12,



                Margin   = new Thickness(3, 4, 0, 0),



                Style    = widePillStyle,



            };



            pipBtn.Click += async (s, e) =>



            {



                var core = aoBrowser.MainWebView?.CoreWebView2;



                if (core == null) return;



                string hideOpacity = tab.IsAudioOnlyMode ? "'0'" : "'1'";



                await core.ExecuteScriptAsync(



                    $"(() => {{ const v = document.querySelector('video'); if(!v) return; " +



                    $"v.style.opacity = {hideOpacity}; " +



                    "document.pictureInPictureElement ? document.exitPictureInPicture() : v.requestPictureInPicture().catch(()=>{}); })()");



            };



            aoRow.Children.Add(aoBtn);



            aoRow.Children.Add(pipBtn);



            root.Children.Add(aoRow);



        }



        var minRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };



        var volRowLabel = new TextBlock { Text = "🔊", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Foreground = System.Windows.Media.Brushes.White };



        var volSlider = new Slider { Minimum = 0, Maximum = 100, Value = tab != null ? tab.Volume * 100 : 100, Width = 90, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };



        var volSliderRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };



        volSliderRow.Children.Add(volRowLabel);



        volSliderRow.Children.Add(volSlider);



        if (tab != null && _tabViews.TryGetValue(tab, out var volBrowser))



        {



            volSlider.ValueChanged += (s, ev) =>



            {



                tab.Volume = volSlider.Value / 100.0;
                tab.HasCustomVolume = true;



                _ = volBrowser.MainWebView?.CoreWebView2?.ExecuteScriptAsync(



                    $"(() => {{ const v=document.querySelector('video,audio'); if(v) v.volume={tab.Volume.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}; }})()");



            };



        }



        else



        {



            volSlider.IsEnabled = false;



        }



        var gotoBtn = new Button



        {



            Content  = "↪  Go to Tab",



            Width    = 140,



            Height   = 30,



            FontSize = 12,



            Margin   = new Thickness(3, 0, 0, 0),



            Style    = widePillStyle,



        };



        gotoBtn.Click += (s2, e2) => GoToMediaTabAndFocus(tab);



        minRow.Children.Add(volSliderRow);



        minRow.Children.Add(gotoBtn);



        root.Children.Add(minRow);



        win.SourceInitialized += (s2, e2) => SetupMediaWidgetTaskbarThumb(win, tab);



        win.Closing += (s2, e2) => backdrop.Detach();



        win.Closed += (s2, e2) =>



        {



            _mediaWidgetWindow  = null;



            _mediaWidgetTaskbar = null;



            Dispatcher.BeginInvoke(new Action(() => { try { if (WindowState != WindowState.Minimized) Activate(); } catch { } }));



        };



        win.Content = shell;



        win.Show();



    }



    private void SetupMediaWidgetTaskbarThumb(Window win, TabViewModel? tab)



    {



        try



        {



            var hwnd = new WindowInteropHelper(win).Handle;



            if (hwnd == IntPtr.Zero) return;



            // Distinct AppUserModelID so Windows stops grouping this window under



            // the browser's taskbar button — without this, same-process windows



            // are combined into one button/thumbnail flyout regardless of icon.



            SetWindowAppUserModelId(hwnd, "Horizon.Stealth.MediaWidget");



            // Give the taskbar button its own identity (icon) instead of inheriting



            // the browser window's icon, so it reads as a separate app entry.



            bool isVideo = tab != null && tab.HasVideo && !tab.IsAudioOnlyMode;



            ApplyMediaWidgetIcon(hwnd, isVideo);



            BuildMediaWidgetSystemMenu(hwnd, tab);



            BuildMediaWidgetJumpList(tab);



            _mediaWidgetTaskbar = (ITaskbarList3)new TaskbarInstance();



            _mediaWidgetTaskbar.HrInit();



            bool enabled = tab != null;



            var buttons = new[]



            {



                new THUMBBUTTON { iId = 1, szTip = "Previous",     dwMask = ThumbButtonMask.Tooltip | ThumbButtonMask.Flags, dwFlags = enabled ? ThumbButtonFlags.Enabled : ThumbButtonFlags.Disabled },



                new THUMBBUTTON { iId = 2, szTip = "Play / Pause", dwMask = ThumbButtonMask.Tooltip | ThumbButtonMask.Flags, dwFlags = enabled ? ThumbButtonFlags.Enabled : ThumbButtonFlags.Disabled },



                new THUMBBUTTON { iId = 3, szTip = "Next",         dwMask = ThumbButtonMask.Tooltip | ThumbButtonMask.Flags, dwFlags = enabled ? ThumbButtonFlags.Enabled : ThumbButtonFlags.Disabled },



                new THUMBBUTTON { iId = 4, szTip = "Mute",         dwMask = ThumbButtonMask.Tooltip | ThumbButtonMask.Flags, dwFlags = enabled ? ThumbButtonFlags.Enabled : ThumbButtonFlags.Disabled },



            };



            _mediaWidgetTaskbar.ThumbBarAddButtons(hwnd, (uint)buttons.Length, buttons);



            var src = HwndSource.FromHwnd(hwnd);



            src?.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>



            {



                const int WM_COMMAND    = 0x0111;



                const int WM_SYSCOMMAND = 0x0112;



                if (msg == WM_COMMAND && tab != null && _tabViews.TryGetValue(tab, out var browser)



                    && browser.MainWebView?.CoreWebView2 != null)



                {



                    var core = browser.MainWebView.CoreWebView2;



                    int btnId = (int)(wParam.ToInt64() & 0xFFFF);



                    switch (btnId)



                    {



                        case 1:



                            _ = core.ExecuteScriptAsync(TrackPrevScript);



                            handled = true; break;



                        case 2:



                            _ = core.ExecuteScriptAsync("(() => { const m=document.querySelector('video,audio'); if(m){if(m.paused)m.play().catch(()=>{});else m.pause();} })()");



                            handled = true; break;



                        case 3:



                            _ = core.ExecuteScriptAsync(TrackNextScript);



                            handled = true; break;



                        case 4:



                            core.IsMuted = !core.IsMuted;



                            tab.IsMuted  = core.IsMuted;



                            handled = true; break;



                    }



                }



                else if (msg == WM_SYSCOMMAND)



                {



                    uint cmd = (uint)(wParam.ToInt64() & 0xFFF0);



                    if (cmd == SC_MEDIA_RETURNTAB)



                    {



                        GoToMediaTabAndFocus(tab);



                        handled = true;



                    }



                    else if (tab != null && _tabViews.TryGetValue(tab, out var browser2) && browser2.MainWebView?.CoreWebView2 != null)



                    {



                        var core2 = browser2.MainWebView.CoreWebView2;



                        if (cmd == SC_MEDIA_PLAYPAUSE)



                        {



                            _ = core2.ExecuteScriptAsync("(() => { const m=document.querySelector('video,audio'); if(m){if(m.paused)m.play().catch(()=>{});else m.pause();} })()");



                            handled = true;



                        }



                        else if (cmd == SC_MEDIA_PREV)



                        {



                            _ = core2.ExecuteScriptAsync("(() => { const b=document.querySelector('.ytp-prev-button,[data-testid=\"previous-button\"],.skipControl__previous'); if(b){b.click();}else{const m=document.querySelector('video,audio');if(m)m.currentTime=0;}})()");



                            handled = true;



                        }



                        else if (cmd == SC_MEDIA_NEXT)



                        {



                            _ = core2.ExecuteScriptAsync("(() => { const b=document.querySelector('.ytp-next-button,[data-testid=\"next-button\"],.skipControl__next'); if(b){b.click();}else{const m=document.querySelector('video,audio');if(m&&isFinite(m.duration))m.currentTime=m.duration-0.1;}})()");



                            handled = true;



                        }



                        else if (cmd == SC_MEDIA_MUTE)



                        {



                            core2.IsMuted = !core2.IsMuted;



                            tab.IsMuted   = core2.IsMuted;



                            handled = true;



                        }



                        else if (cmd == SC_MEDIA_AUDIOONLY)



                        {



                            tab.IsAudioOnlyMode = !tab.IsAudioOnlyMode;



                            _ = core2.ExecuteScriptAsync("(() => { document.querySelectorAll('video').forEach(v => v.style.opacity = v.style.opacity === '0' ? '1' : '0'); })()");



                            ApplyMediaWidgetIcon(hwnd, tab.HasVideo && !tab.IsAudioOnlyMode);



                            handled = true;



                        }



                    }



                }



                return IntPtr.Zero;



            });



        }



        catch { }



    }



    /// <summary>



    /// Shared entry point for a media-control command, regardless of whether it



    /// came from the widget popup, the taskbar thumbnail buttons, the system-menu



    /// right-click items, or a Jump List task relaunch relayed over the pipe.



    /// Always resolves the tab fresh, since the widget window may not be open.



    /// </summary>



    private void ExecuteMediaWidgetCommand(string cmd)



    {



        var tab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio)



               ?? _allTabs.FirstOrDefault(t => t.HasEverPlayedAudio);



        if (cmd == "RETURNTAB")



        {



            GoToMediaTabAndFocus(tab);



            return;



        }



        if (tab == null || !_tabViews.TryGetValue(tab, out var browser) || browser.MainWebView?.CoreWebView2 == null)



            return;



        var core = browser.MainWebView.CoreWebView2;



        switch (cmd)



        {



            case "PLAYPAUSE":



                _ = core.ExecuteScriptAsync("(() => { const m=document.querySelector('video,audio'); if(m){if(m.paused)m.play().catch(()=>{});else m.pause();} })()");



                break;



            case "PREV":



                _ = core.ExecuteScriptAsync("(() => { const b=document.querySelector('.ytp-prev-button,[data-testid=\"previous-button\"],.skipControl__previous'); if(b){b.click();}else{const m=document.querySelector('video,audio');if(m)m.currentTime=0;}})()");



                break;



            case "NEXT":



                _ = core.ExecuteScriptAsync("(() => { const b=document.querySelector('.ytp-next-button,[data-testid=\"next-button\"],.skipControl__next'); if(b){b.click();}else{const m=document.querySelector('video,audio');if(m&&isFinite(m.duration))m.currentTime=m.duration-0.1;}})()");



                break;



            case "MUTE":



                core.IsMuted = !core.IsMuted;



                tab.IsMuted  = core.IsMuted;



                break;



            case "AUDIOONLY":



                tab.IsAudioOnlyMode = !tab.IsAudioOnlyMode;



                _ = core.ExecuteScriptAsync("(() => { document.querySelectorAll('video').forEach(v => v.style.opacity = v.style.opacity === '0' ? '1' : '0'); })()");



                break;



        }



    }



    private void GoToMediaTabAndFocus(TabViewModel? tab)



    {



        if (tab == null) return;



        if (Tabs.Contains(tab))              ListTabs.SelectedItem         = tab;



        else if (OverflowTabs.Contains(tab)) ListOverflowTabs.SelectedItem = tab;



        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;



        Show();



        Activate();



    }



    private void BuildMediaWidgetJumpList(TabViewModel? tab)



    {



        try



        {



            var dl = (ICustomDestinationList)new CustomDestinationList();



            dl.SetAppID("Horizon.Stealth.MediaWidget");



            var removedIid = typeof(IObjectArray).GUID;



            dl.BeginList(out _, ref removedIid, out _);



            var collection = (IObjectCollection)new EnumerableObjectCollection();



            string exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName



                             ?? System.Reflection.Assembly.GetExecutingAssembly().Location;



            void AddTask(string title, string cmd)



            {



                var link = (IShellLinkW)new ShellLink();



                link.SetPath(exePath);



                link.SetArguments($"--media-cmd={cmd}");



                link.SetIconLocation(exePath, 0);



                var pps = (IPropertyStore)link;



                var key = PKEY_Title;



                var pv  = new PropVariant { vt = 31, pointerValue = Marshal.StringToCoTaskMemUni(title) }; // VT_LPWSTR



                try { pps.SetValue(ref key, ref pv); pps.Commit(); }



                finally { PropVariantClear(ref pv); }



                collection.AddObject(link);



            }



            AddTask(tab?.IsPlayingAudio == true ? "Pause" : "Play", "PLAYPAUSE");



            AddTask("Previous Track", "PREV");



            AddTask("Next Track", "NEXT");



            AddTask(tab?.IsMuted == true ? "Unmute" : "Mute", "MUTE");



            AddTask(tab?.IsAudioOnlyMode == true ? "Audio Only: Off" : "Audio Only: On", "AUDIOONLY");



            AddTask("Return to Media Tab", "RETURNTAB");



            dl.AddUserTasks((IObjectArray)collection);



            dl.CommitList();



        }



        catch { }



    }



    private static readonly PROPERTYKEY PKEY_Title = new PROPERTYKEY



    {



        fmtid = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"),



        pid   = 2



    };



    [ComImport, Guid("6332debf-87b5-4670-90c0-5e57b408a49e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]



    private interface ICustomDestinationList



    {



        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);



        void BeginList(out uint cMaxSlots, ref Guid riid, out IObjectArray? ppv);



        void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string pszCategory, IObjectArray poa);



        void AppendKnownCategory(int category);



        void AddUserTasks(IObjectArray poa);



        void CommitList();



        void GetRemovedDestinations(ref Guid riid, out object ppv);



        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);



        void AbortList();



    }



    [ComImport, Guid("77f10cf0-3db5-4966-b520-b7c54fd35ed6")]



    private class CustomDestinationList { }



    [ComImport, Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]



    private interface IObjectArray



    {



        void GetCount(out uint cObjects);



        void GetAt(uint uiIndex, ref Guid riid, out object ppv);



    }



    [ComImport, Guid("5632b1a4-e38a-400a-928a-d4cd63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]



    private interface IObjectCollection



    {



        void GetCount(out uint cObjects);



        void GetAt(uint uiIndex, ref Guid riid, out object ppv);



        void AddObject([MarshalAs(UnmanagedType.IUnknown)] object punk);



        void AddFromArray(IObjectArray poaSource);



        void RemoveObjectAt(uint uiIndex);



        void Clear();



    }



    [ComImport, Guid("2d3468c1-36a7-43b6-ac24-d3f02fd9607a")]



    private class EnumerableObjectCollection { }



    [ComImport, Guid("000214f9-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]



    private interface IShellLinkW



    {



        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);



        void GetIDList(out IntPtr ppidl);



        void SetIDList(IntPtr pidl);



        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);



        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);



        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);



        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);



        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);



        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);



        void GetHotkey(out short pwHotkey);



        void SetHotkey(short wHotkey);



        void GetShowCmd(out int piShowCmd);



        void SetShowCmd(int iShowCmd);



        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);



        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);



        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);



        void Resolve(IntPtr hwnd, uint fFlags);



        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);



    }



    [ComImport, Guid("00021401-0000-0000-c000-000000000046")]



    private class ShellLink { }



    private void BuildMediaWidgetSystemMenu(IntPtr hwnd, TabViewModel? tab)



    {



        var hMenu = GetSystemMenu(hwnd, false);



        if (hMenu == IntPtr.Zero) return;



        AppendMenu(hMenu, MF_SEPARATOR, 0, "");



        AppendMenu(hMenu, MF_STRING, SC_MEDIA_RETURNTAB,  "Return to Media Tab");



        AppendMenu(hMenu, MF_STRING, SC_MEDIA_PLAYPAUSE,  tab?.IsPlayingAudio == true ? "Pause" : "Play");



        AppendMenu(hMenu, MF_STRING, SC_MEDIA_PREV,       "Previous Track");



        AppendMenu(hMenu, MF_STRING, SC_MEDIA_NEXT,       "Next Track");



        AppendMenu(hMenu, MF_STRING, SC_MEDIA_MUTE,       tab?.IsMuted == true ? "Unmute" : "Mute");



        AppendMenu(hMenu, MF_STRING, SC_MEDIA_AUDIOONLY,  tab?.IsAudioOnlyMode == true ? "Audio Only: ON" : "Audio Only: OFF");



    }



    private void ApplyMediaWidgetIcon(IntPtr hwnd, bool isVideo)



    {



        try



        {



            using var icon = CreateMediaWidgetIcon(isVideo);



            const int WM_SETICON = 0x0080;



            const int ICON_SMALL = 0;



            const int ICON_BIG   = 1;



            SendMessage(hwnd, WM_SETICON, (IntPtr)ICON_SMALL, icon.Handle);



            SendMessage(hwnd, WM_SETICON, (IntPtr)ICON_BIG,   icon.Handle);



        }



        catch { }



    }



    private static System.Drawing.Icon CreateMediaWidgetIcon(bool isVideo)



    {



        using var bmp = new System.Drawing.Bitmap(32, 32);



        using (var g = System.Drawing.Graphics.FromImage(bmp))



        {



            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;



            g.Clear(System.Drawing.Color.Transparent);



            var bg = isVideo



                ? System.Drawing.Color.FromArgb(255, 0x2e, 0x6a, 0xa0)



                : System.Drawing.Color.FromArgb(255, 0x2a, 0x6a, 0x2a);



            using var bgBrush = new System.Drawing.SolidBrush(bg);



            g.FillEllipse(bgBrush, 1, 1, 30, 30);



            using var fgPen   = new System.Drawing.Pen(System.Drawing.Color.White, 2.2f);



            using var fgBrush = new System.Drawing.SolidBrush(System.Drawing.Color.White);



            if (isVideo)



            {



                var pts = new[]



                {



                    new System.Drawing.Point(12, 9),



                    new System.Drawing.Point(12, 23),



                    new System.Drawing.Point(24, 16),



                };



                g.FillPolygon(fgBrush, pts);



            }



            else



            {



                g.FillEllipse(fgBrush, 9, 18, 7, 6);



                g.FillEllipse(fgBrush, 17, 15, 7, 6);



                g.DrawLine(fgPen, 15.5f, 8, 15.5f, 21);



                g.DrawLine(fgPen, 23.5f, 8, 23.5f, 18);



                g.DrawLine(fgPen, 15.5f, 8, 23.5f, 10.5f);



            }



        }



        var hIcon = bmp.GetHicon();



        return System.Drawing.Icon.FromHandle(hIcon);



    }



    [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]



    private class TaskbarInstance { }



    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]



    private interface ITaskbarList3



    {



        void HrInit();



        void AddTab(IntPtr hwnd);



        void DeleteTab(IntPtr hwnd);



        void ActivateTab(IntPtr hwnd);



        void SetActiveAlt(IntPtr hwnd);



        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);



        void SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);



        void SetProgressState(IntPtr hwnd, int tbpFlags);



        void RegisterTab(IntPtr hwndTab, IntPtr hwndMDI);



        void UnregisterTab(IntPtr hwndTab);



        void SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);



        void SetTabActive(IntPtr hwndTab, IntPtr hwndMDI, int tbatFlags);



        void ThumbBarAddButtons(IntPtr hwnd, uint cButtons, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] pButtons);



        void ThumbBarUpdateButtons(IntPtr hwnd, uint cButtons, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] pButtons);



        void ThumbBarSetImageList(IntPtr hwnd, IntPtr himl);



        void SetOverlayIcon(IntPtr hwnd, IntPtr hIcon, [MarshalAs(UnmanagedType.LPWStr)] string pszDescription);



        void SetThumbnailTooltip(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] string pszTip);



        void SetThumbnailClip(IntPtr hwnd, ref RECT prcClip);



    }



    [StructLayout(LayoutKind.Sequential)]



    private struct THUMBBUTTON



    {



        public ThumbButtonMask dwMask;



        public uint iId;



        public uint iBitmap;



        public IntPtr hIcon;



        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]



        public string szTip;



        public ThumbButtonFlags dwFlags;



    }



    [Flags]



    private enum ThumbButtonMask : uint { Bitmap = 0x1, Icon = 0x2, Tooltip = 0x4, Flags = 0x8 }



    [Flags]



    private enum ThumbButtonFlags : uint { Enabled = 0, Disabled = 0x1, DismissOnClick = 0x2, NoBackground = 0x4, Hidden = 0x8, NonInteractive = 0x10 }



    [StructLayout(LayoutKind.Sequential)]



    private struct RECT { public int Left, Top, Right, Bottom; }



    [DllImport("user32.dll")] private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);



    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);



    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);



    private const uint MF_STRING    = 0x00000000;



    private const uint MF_SEPARATOR = 0x00000800;



    private const uint SC_MEDIA_PLAYPAUSE = 0x1000;



    private const uint SC_MEDIA_PREV      = 0x1010;



    private const uint SC_MEDIA_NEXT      = 0x1020;



    private const uint SC_MEDIA_MUTE      = 0x1030;



    private const uint SC_MEDIA_AUDIOONLY = 0x1040;



    private const uint SC_MEDIA_RETURNTAB = 0x1050;



    private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new PROPERTYKEY



    {



        fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),



        pid   = 5



    };



    private static void SetWindowAppUserModelId(IntPtr hwnd, string aumid)



    {



        try



        {



            var riid = typeof(IPropertyStore).GUID;



            int hr = SHGetPropertyStoreForWindow(hwnd, ref riid, out IPropertyStore? store);



            if (hr != 0 || store == null) return;



            var pkey = PKEY_AppUserModel_ID;



            var pv = new PropVariant { vt = 31, pointerValue = Marshal.StringToCoTaskMemUni(aumid) }; // VT_LPWSTR



            try



            {



                store.SetValue(ref pkey, ref pv);



                store.Commit();



            }



            finally



            {



                PropVariantClear(ref pv);



            }



            Marshal.ReleaseComObject(store);



        }



        catch { }



    }



    [DllImport("shell32.dll")]



    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore? propertyStore);



    [DllImport("ole32.dll")]



    private static extern int PropVariantClear(ref PropVariant pvar);



    [StructLayout(LayoutKind.Sequential)]



    private struct PROPERTYKEY



    {



        public Guid fmtid;



        public uint pid;



    }



    [StructLayout(LayoutKind.Explicit)]



    private struct PropVariant



    {



        [FieldOffset(0)] public ushort vt;



        [FieldOffset(2)] public ushort wReserved1;



        [FieldOffset(4)] public ushort wReserved2;



        [FieldOffset(6)] public ushort wReserved3;



        [FieldOffset(8)] public IntPtr pointerValue;



    }



    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]



    private interface IPropertyStore



    {



        int GetCount(out uint cProps);



        int GetAt(uint iProp, out PROPERTYKEY pkey);



        int GetValue(ref PROPERTYKEY key, out PropVariant pv);



        int SetValue(ref PROPERTYKEY key, ref PropVariant pv);



        int Commit();



    }



    // ── Weather Detail popup (left-click on Weather widget) ──────────────────



    private static Color WxBlend(Color a, Color b, double t) =>



        Color.FromRgb(



            (byte)Math.Round(a.R + (b.R - a.R) * t),



            (byte)Math.Round(a.G + (b.G - a.G) * t),



            (byte)Math.Round(a.B + (b.B - a.B) * t));



    private static Color WxPillOpaque =>



        Color.FromRgb(WeatherBridge.ThemePill.R, WeatherBridge.ThemePill.G, WeatherBridge.ThemePill.B);



    private static Color WxPanel        => WeatherBridge.ThemeDarkWallpaper



        ? WxBlend(WeatherBridge.ThemeAverage, Colors.Black, 0.82)



        : WxBlend(WeatherBridge.ThemeAverage, Colors.White, 0.82);



    private static Color WxMuted        => WxBlend(WeatherBridge.ThemeAccentSubtle, WxPanel, 0.35);



    private static Color WxRowText      => WeatherBridge.ThemeDarkWallpaper ? Colors.White : Color.FromRgb(0x14, 0x14, 0x14);



    private static Color WxTabInactive  => WxBlend(WeatherBridge.ThemeAccentSubtle, Colors.White, 0.55);



    private static Color WxButtonBg     => WxBlend(WxPillOpaque, WxPanel, 0.55);



    private static Color WxButtonBorder => WxBlend(WxPillOpaque, Colors.White, 0.12);



    private static double WxScale(Window w) => w.Tag is true ? 1.34 : 1.44;



    private static double WxPaneWidth(Window w) => w.Tag is true ? 380 : 340;



    private static double WxClosedWidth(Window w) => 400 * WxScale(w);



    private static double WxOpenWidth(Window w) => (400 + WxPaneWidth(w)) * WxScale(w);



    private static double WxFavPaneWidth(Window w) => w.Tag is true ? 240 : 200;



    private static double WxTotalWidth(Window w, bool leftOpen, bool rightOpen) =>



        Math.Min(SystemParameters.WorkArea.Width - 20,



            (400 + (leftOpen ? WxFavPaneWidth(w) : 0) + (rightOpen ? WxPaneWidth(w) : 0)) * WxScale(w));



    private static Color WxSurface => Color.FromArgb(0x58, 0x00, 0x00, 0x00);



    private static Color WxBorder => Color.FromArgb(0x48, WeatherBridge.ThemeAccent.R, WeatherBridge.ThemeAccent.G, WeatherBridge.ThemeAccent.B);



    private static string WxUvLevel(double uv) =>



        uv < 3 ? "Low" : uv < 6 ? "Moderate" : uv < 8 ? "High" : uv < 11 ? "Very High" : "Extreme";



    private static Color WxUvColor(double uv) =>



        uv < 3  ? Color.FromRgb(0x8B, 0xC3, 0x4A) :



        uv < 6  ? Color.FromRgb(0xF5, 0xC5, 0x18) :



        uv < 8  ? Color.FromRgb(0xF5, 0x8A, 0x1F) :



        uv < 11 ? Color.FromRgb(0xE5, 0x4B, 0x4B) :



                  Color.FromRgb(0xB3, 0x6B, 0xFF);



    private static void WxTabStyle(Button btn, bool active)



    {



        btn.Foreground      = new SolidColorBrush(active ? WeatherBridge.ThemeAccent : WxTabInactive);



        btn.BorderBrush     = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



        btn.BorderThickness = active ? new Thickness(0, 0, 0, 2) : new Thickness(0);



    }



    private (Grid Root, Action Detach) BuildWidgetBackdrop(Window owner)



    {



        var root = new Grid { ClipToBounds = true, IsHitTestVisible = false };



        var baseLayer = new Border();



        var wallBrush = new ImageBrush();



        var wallLayer = new Border



        {



            RenderTransformOrigin = new Point(0.5, 0.5),



            RenderTransform = new ScaleTransform(1.08, 1.08),



            Background = wallBrush,



            Effect = new System.Windows.Media.Effects.BlurEffect



            {



                Radius = 32,



                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,



                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance



            }



        };



        var tintLayer = new Border();



        var shadeLayer = new Border



        {



            Background = new LinearGradientBrush(Color.FromArgb(0x0F, 0, 0, 0), Color.FromArgb(0x1A, 0, 0, 0), 90)



        };



        var glassHost = new Grid { Visibility = Visibility.Collapsed };



        glassHost.Children.Add(wallLayer);



        glassHost.Children.Add(tintLayer);



        glassHost.Children.Add(shadeLayer);



        root.Children.Add(baseLayer);



        root.Children.Add(glassHost);



        var unbind = WidgetBackdropService.Bind(owner, wallBrush, overlap =>



        {



            glassHost.Clip = null;



            glassHost.Visibility = (overlap == null || !CommandBarGlass.IsHomeActive()) ? Visibility.Collapsed : Visibility.Visible;



        });



        void Apply()



        {



            baseLayer.Background = CommandBarGlass.ShouldUse() ? Brushes.Transparent : new SolidColorBrush(WxPanel);



            wallLayer.Opacity = WeatherBridge.ThemeWallpaper != null



                ? Math.Clamp(0.55 * SettingsService.Current.BackgroundOpacity, 0.0, 1.0)



                : 0.0;



            byte bgAlpha = TintService.Apply(0xD9);



            Color searchBg = WeatherBridge.ThemeDarkWallpaper



                ? Color.FromArgb(bgAlpha, 0x1A, 0x1A, 0x1A)



                : Color.FromArgb(bgAlpha, 0xFF, 0xFF, 0xFF);



            tintLayer.Background = HomePageView.CreateSearchBarBackgroundBrush(searchBg);



        }



        Apply();



        Action handler = () => Dispatcher.BeginInvoke(new Action(Apply));



        WeatherBridge.ThemeUpdated += handler;



        var detachCmdGlass = CommandBarGlass.Attach(owner, root, _ => { glassHost.Visibility = Visibility.Collapsed; Apply(); }); return (root, () => { WeatherBridge.ThemeUpdated -= handler; unbind(); detachCmdGlass(); });



    }



    private void OpenWeatherDetailPopup()



    {



        var win = new Window



        {



            Title = "Weather", Width = 400, MinHeight = 400, MaxHeight = 860,



            SizeToContent = SizeToContent.Height,



            WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.CanResizeWithGrip,



            Owner = null, ShowInTaskbar = false, Topmost = true,



        };



        ApplyWindowRoundedCorners(win);



        var animBrush = new LinearGradientBrush



        {



            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),



            GradientStops = new GradientStopCollection



            {



                new GradientStop(Colors.Transparent, 0.0),



                new GradientStop(Colors.Transparent, 0.5),



                new GradientStop(Colors.Transparent, 1.0),



            }



        };



        var bgGrid = new Grid { ClipToBounds = true };



        var backdrop = BuildWidgetBackdrop(win);



        bgGrid.Children.Add(backdrop.Root);



        _ = HomePageView.EnsureWeatherThemeAsync();



        var animBgBorder = new Border { Background = animBrush };



        bgGrid.Children.Add(animBgBorder);



        double popupFade = 0, popupT = 0, popupViz = 0;



        int    popupPhase = 0;



        double[] popupAmps = { 0, 0, 0 };



        DispatcherTimer? popupAnimTimer = null;



        void StartPopupAnim()



        {



            if (_weatherWmoCode < 0) return;



            var pal = GetWeatherPalette(_weatherWmoCode);



            if (pal.Count < 3) return;



            double fadeStep = 1.0 / (1500.0 / PaletteTickMs);



            popupAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PaletteTickMs) };



            popupAnimTimer.Tick += (_, _) =>



            {



                var p = GetWeatherPalette(_weatherWmoCode);



                int n = p.Count; if (n < 3) return;



                popupT += 0.004;



                if (popupT >= 1.0) { popupT = 0.0; popupPhase = (popupPhase + 1) % n; }



                popupViz += 1.0;



                if (popupFade < 1.0) popupFade = Math.Min(1.0, popupFade + fadeStep);



                double fa = popupFade; int ph = popupPhase;



                var c0 = LerpColor(p[ph % n],       p[(ph+1) % n], popupT);



                var c1 = LerpColor(p[(ph+1) % n],   p[(ph+2) % n], popupT);



                var c2 = LerpColor(p[(ph+2) % n],   p[ph    % n],  popupT);



                double a0 = ComputeBandAmplitude(popupViz, _bandFreq[0], _bandPhase[0]);



                double a1 = ComputeBandAmplitude(popupViz, _bandFreq[1], _bandPhase[1]);



                double a2 = ComputeBandAmplitude(popupViz, _bandFreq[2], _bandPhase[2]);



                const double sm = 0.88;



                popupAmps[0] += (a0 - popupAmps[0]) * sm;



                popupAmps[1] += (a1 - popupAmps[1]) * sm;



                popupAmps[2] += (a2 - popupAmps[2]) * sm;



                c0 = ModulateVisualizerColor(c0, popupAmps[0]); c1 = ModulateVisualizerColor(c1, popupAmps[1]); c2 = ModulateVisualizerColor(c2, popupAmps[2]);



                c0.A = (byte)(46 * fa); c1.A = (byte)(30 * fa); c2.A = (byte)(46 * fa);



                var freshPopupBrush = new LinearGradientBrush



                {



                    StartPoint    = new Point(0, 0),



                    EndPoint      = new Point(1, 1),



                    GradientStops = new GradientStopCollection



                    {



                        new GradientStop(c0, 0.0),



                        new GradientStop(c1, 0.25 + 0.5 * ((Math.Sin(popupViz * 0.031) * 0.5) + 0.5)),



                        new GradientStop(c2, 1.0),



                    }



                };



                animBgBorder.Background = freshPopupBrush;



            };



            popupAnimTimer.Start();



        }



        win.Loaded += (_, _) => StartPopupAnim();



        win.Closed += (_, _) => { popupAnimTimer?.Stop(); Dispatcher.BeginInvoke(new Action(() => { try { if (WindowState != WindowState.Minimized) Activate(); } catch { } })); };



        var outerDock = new DockPanel();



        bgGrid.Children.Add(outerDock);



        var tabBar = new StackPanel { Orientation = Orientation.Horizontal, Background = new SolidColorBrush(Color.FromArgb(0x50, 0x00, 0x00, 0x00)) };



        DockPanel.SetDock(tabBar, Dock.Top);



        outerDock.Children.Add(tabBar);



        string city = SettingsService.Current.WidgetWeatherCity;



        // ── Current tab ──────────────────────────────────────────────────────



        var panelCurrent = new Grid();



        var leftCol  = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };



        var rightCol = new ColumnDefinition { Width = new GridLength(0) };



        var favCol   = new ColumnDefinition { Width = new GridLength(0) };



        panelCurrent.ColumnDefinitions.Add(leftCol);



        



        var leftScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };



        Grid.SetColumn(leftScroll, 0);



        panelCurrent.Children.Add(leftScroll);



        var hourlyScroll = new ScrollViewer



        {



            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,



            Visibility = Visibility.Collapsed,



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            BorderThickness = new Thickness(1, 0, 0, 0)



        };



        Grid.SetColumn(hourlyScroll, 2);



        var favScroll = new ScrollViewer



        {



            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,



            Visibility = Visibility.Collapsed,



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            BorderThickness = new Thickness(0, 0, 1, 0)



        };



        Grid.SetColumn(favScroll, 0);



        



        var currentInner = new StackPanel { Margin = new Thickness(12) };



        leftScroll.Content = currentInner;



        var cityInput = new TextBox



        {



            Text = city, Background = new SolidColorBrush(Color.FromArgb(180, 0x10, 0x10, 0x10)),



            Foreground = new SolidColorBrush(Color.FromRgb(0xcc, 0xcc, 0xcc)),



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            BorderThickness = new Thickness(1), Padding = new Thickness(4, 3, 4, 3),



            FontSize = 12, Margin = new Thickness(0, 0, 0, 8)



        };



        var conditionsHolder = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };



        void ShowLoading()



        {



            conditionsHolder.Children.Clear();



            conditionsHolder.Children.Add(new TextBlock



            {



                Text = "Loading…",



                Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x99, 0xaa)),



                FontSize = 11, Margin = new Thickness(0, 4, 0, 4)



            });



        }



        void RebuildConditions()



        {



            conditionsHolder.Children.Clear();



            foreach (var row in BuildCurrentConditionsRows())



                conditionsHolder.Children.Add(row);



        }



        RebuildConditions();



        var refreshBtn = AccentButton("↻  Refresh", WxButtonBg, WxButtonBorder, 110);



        var hourlyHolder = new StackPanel { Margin = new Thickness(8) };



        hourlyScroll.Content = hourlyHolder;



        bool hourlyLoaded = false;



        bool hourlyExpanded = false;



        var favHolder = new StackPanel { Margin = new Thickness(8) };



        favScroll.Content = favHolder;



        bool favExpanded = false;



        DateTime paneDate = DateTime.Today;



        int paneCode = 0;



        double paneMax = 0, paneMin = 0;



        bool paneUseLive = true;



        async Task LoadCityAsync(string nc)



        {



            if (string.IsNullOrEmpty(nc)) return;



            cityInput.Text = nc;



            SettingsService.Current.WidgetWeatherCity = nc;



            SettingsService.Save();



            ShowLoading();



            await FetchWeatherDetailAsync(nc);



            RebuildConditions();



            _ = FetchWeatherAsync(nc);



            hourlyLoaded = false;



            if (hourlyExpanded) { hourlyLoaded = true; await LoadTodayHourly(); }



        }



        void RebuildFavorites()



        {



            favHolder.Children.Clear();



            var addBtn = AccentButton("★  Add current city", WxButtonBg, WxButtonBorder, 170);



            addBtn.HorizontalAlignment = HorizontalAlignment.Stretch;



            addBtn.Margin = new Thickness(0, 0, 0, 8);



            addBtn.Click += (_, _) =>



            {



                string nc = cityInput.Text.Trim();



                if (string.IsNullOrEmpty(nc)) return;



                var list = SettingsService.Current.WeatherFavoriteCities;



                if (!list.Contains(nc, StringComparer.OrdinalIgnoreCase))



                {



                    list.Add(nc);



                    SettingsService.Save();



                    RebuildFavorites();



                }



            };



            favHolder.Children.Add(addBtn);



            foreach (var fc in SettingsService.Current.WeatherFavoriteCities)



            {



                var row = new Border



                {



                    Background = new SolidColorBrush(WxSurface),



                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                    BorderThickness = new Thickness(1),



                    CornerRadius = new CornerRadius(4),



                    Margin = new Thickness(0, 0, 0, 6),



                    Padding = new Thickness(8, 6, 6, 6),



                    Cursor = Cursors.Hand



                };



                var rowGrid = new Grid();



                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



                var label = new TextBlock



                {



                    Text = fc, FontSize = 12, FontFamily = new FontFamily("Consolas"),



                    Foreground = new SolidColorBrush(Colors.White),



                    VerticalAlignment = VerticalAlignment.Center



                };



                Grid.SetColumn(label, 0);



                rowGrid.Children.Add(label);



                var removeBtn = new TextBlock



                {



                    Text = "✕", FontSize = 11,



                    Foreground = new SolidColorBrush(WxMuted),



                    VerticalAlignment = VerticalAlignment.Center,



                    Margin = new Thickness(8, 0, 0, 0),



                    Cursor = Cursors.Hand



                };



                Grid.SetColumn(removeBtn, 1);



                rowGrid.Children.Add(removeBtn);



                row.Child = rowGrid;



                row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));



                row.MouseLeave += (_, _) => row.Background = new SolidColorBrush(WxSurface);



                row.MouseLeftButtonUp += async (_, e) =>



                {



                    if (e.OriginalSource == removeBtn)



                    {



                        SettingsService.Current.WeatherFavoriteCities.Remove(fc);



                        SettingsService.Save();



                        RebuildFavorites();



                        return;



                    }



                    await LoadCityAsync(fc);



                };



                favHolder.Children.Add(row);



            }



        }



        RebuildFavorites();



        async Task LoadTodayHourly()



        {



            hourlyHolder.Children.Clear();



            hourlyHolder.Children.Add(new TextBlock



            {



                Text = "Loading…", Foreground = new SolidColorBrush(WxMuted), FontSize = 11,



                Margin = new Thickness(2, 6, 0, 6)



            });



            string paneCity = cityInput.Text.Trim();



            await EnsureWeatherGeoAsync(paneCity);



            var dayDate = paneDate;



            var hourlyTask = FetchWeatherHourlyAsync(dayDate);



            var uvTask = FetchWeatherHourlyUvAsync(dayDate);



            await Task.WhenAll(hourlyTask, uvTask);



            if (dayDate != paneDate) return;



            if (paneUseLive && dayDate == DateTime.Today)



            {



                if (_weatherWmoCode >= 0) paneCode = _weatherWmoCode;



                paneMax = _cachedWxTempMax;



                paneMin = _cachedWxTempMin;



            }



            hourlyHolder.Children.Clear();



            BuildDayPane(hourlyHolder, dayDate, paneCode, paneMax, paneMin, hourlyTask.Result, uvTask.Result);



        }



        cityInput.KeyDown += async (s, e) =>



        {



            if (e.Key == Key.Return)



            {



                await LoadCityAsync(cityInput.Text.Trim());



            }



        };



        refreshBtn.Click += async (s, e) =>



        {



            string rc = cityInput.Text.Trim();



            if (!string.IsNullOrEmpty(rc))



            {



                refreshBtn.IsEnabled = false; refreshBtn.Content = "Loading…";



                ShowLoading();



                await FetchWeatherDetailAsync(rc);



                RebuildConditions();



                if (hourlyExpanded) { hourlyLoaded = true; await LoadTodayHourly(); }



                refreshBtn.Content = "↻  Refresh"; refreshBtn.IsEnabled = true;



            }



        };



        currentInner.Children.Add(cityInput);



        cityInput.Background = new SolidColorBrush(Color.FromArgb(0x70, 0x00, 0x00, 0x00));



        cityInput.Foreground = Brushes.White;



        cityInput.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



        cityInput.CaretBrush = new SolidColorBrush(WeatherBridge.ThemeAccent);



        cityInput.FontFamily = new FontFamily("Consolas");



        refreshBtn.Margin = new Thickness(0, 12, 0, 0);



        var bodyGrid = new Grid();



        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });



        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });



        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });



        var calendarHolder = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };



        Grid.SetColumn(conditionsHolder, 0);



        Grid.SetRow(conditionsHolder, 0);



        Grid.SetColumn(calendarHolder, 0);



        Grid.SetRow(calendarHolder, 1);



        bodyGrid.Children.Add(conditionsHolder);



        bodyGrid.Children.Add(calendarHolder);



        currentInner.Children.Add(bodyGrid);



        bool nowSide = false;



        void ArrangeNow()



        {



            bool useSide = leftScroll.ActualWidth >= 570;



            if (useSide == nowSide) return;



            nowSide = useSide;



            bodyGrid.ColumnDefinitions[1].Width = useSide ? new GridLength(290) : new GridLength(0);



            Grid.SetColumn(calendarHolder, useSide ? 1 : 0);



            Grid.SetRow(calendarHolder, useSide ? 0 : 1);



            calendarHolder.Margin = useSide ? new Thickness(12, 0, 0, 0) : new Thickness(0, 6, 0, 0);



        }



        leftScroll.SizeChanged += (_, _) => ArrangeNow();



        var monthAnchor = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);



        void ReloadCalendar()



        {



            string cityNow = cityInput.Text.Trim();



            if (string.IsNullOrEmpty(cityNow)) return;



            _ = BuildMonthCalendarView(calendarHolder, cityNow, monthAnchor);



        }



        cityInput.KeyDown += (_, args) => { if (args.Key == Key.Return) ReloadCalendar(); };



        refreshBtn.Click += (_, _) => ReloadCalendar();



        ReloadCalendar();



        currentInner.Children.Add(refreshBtn);



        var hourlyToggleBtn = new Button



        {



            Content = ">  Today — Hourly",



            HorizontalAlignment = HorizontalAlignment.Stretch,



            HorizontalContentAlignment = HorizontalAlignment.Left,



            Background = new SolidColorBrush(Color.FromArgb(100, 0x0a, 0x16, 0x28)),



            Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0xaa, 0xdd)),



            BorderThickness = new Thickness(0, 1, 0, 0),



            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



            FontSize = 11, FontWeight = FontWeights.SemiBold,



            Padding = new Thickness(6, 8, 6, 8),



            Cursor = Cursors.Hand,



            Margin = new Thickness(0, 10, 0, 0)



        };



        hourlyToggleBtn.Click += async (s, e) =>



        {



            hourlyExpanded = !hourlyExpanded;



            if (hourlyExpanded)



            {



                rightCol.Width = new GridLength(WxPaneWidth(win));



                hourlyScroll.Visibility = Visibility.Visible;



                win.Width = WxTotalWidth(win, favExpanded, true);



                hourlyToggleBtn.Content = "<  Today — Hourly";



            }



            else



            {



                hourlyScroll.Visibility = Visibility.Collapsed;



                rightCol.Width = new GridLength(0);



                win.Width = WxTotalWidth(win, favExpanded, false);



                hourlyToggleBtn.Content = ">  Today — Hourly";



            }



            if (hourlyExpanded && !hourlyLoaded)



            {



                hourlyLoaded = true;



                await LoadTodayHourly();



            }



        };



        hourlyToggleBtn.Background = new SolidColorBrush(WxSurface);



        hourlyToggleBtn.Foreground = new SolidColorBrush(WeatherBridge.ThemeAccentSubtle);



        hourlyToggleBtn.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



        hourlyToggleBtn.ContextMenu = MakeDefaultOpenMenu(



            () => SettingsService.Current.WeatherRightPaneDefaultOpen,



            v => SettingsService.Current.WeatherRightPaneDefaultOpen = v);



        currentInner.Children.Add(hourlyToggleBtn);



        // ── Forecast tab builder ─────────────────────────────────────────────



        ScrollViewer MakeForecastTab()



        {



            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };



            sv.Content = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };



            return sv;



        }



        var panel7   = MakeForecastTab();



        var panel16  = MakeForecastTab();



        var panelMon = MakeForecastTab();



        var panelYr  = MakeForecastTab();



        async Task<bool> LoadForecastTab(ScrollViewer sv, int days)



        {



            var sp = (StackPanel)sv.Content;



            sp.Children.Clear();



            sp.Children.Add(new TextBlock { Text = "Loading…", Foreground = new SolidColorBrush(WxMuted), FontSize = 11, Margin = new Thickness(0, 6, 0, 6) });



            string fc = cityInput.Text.Trim();



            if (string.IsNullOrEmpty(fc))



            {



                sp.Children.Clear();



                sp.Children.Add(new TextBlock { Text = "Enter a city on the Now tab.", Foreground = new SolidColorBrush(WxMuted), FontSize = 11, Margin = new Thickness(0, 6, 0, 6) });



                return false;



            }



            var data = await FetchWeatherForecastAsync(fc, days);



            sp.Children.Clear();



            if (data.Count > 1)



            {



                var graph = BuildTemperatureGraph(data, 370, 80);



                sp.Children.Add(graph);



                sp.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(WxBorder), Margin = new Thickness(0, 4, 0, 6) });



            }



            var rowsHolder = new StackPanel();



            sp.Children.Add(rowsHolder);



            BuildForecastRows(rowsHolder, data);



            if (data.Count == 0)



            {



                var retryBtn = AccentButton("↻  Retry", WxButtonBg, WxButtonBorder, 110);



                retryBtn.HorizontalAlignment = HorizontalAlignment.Left;



                retryBtn.Margin = new Thickness(0, 8, 0, 0);



                retryBtn.Click += async (_, _) => await LoadForecastTab(sv, days);



                sp.Children.Add(retryBtn);



                return false;



            }



            return true;



        }



        async Task LoadMonthlyTab(ScrollViewer sv)



        {



            var sp = (StackPanel)sv.Content;



            sp.Children.Clear();



            sp.Children.Add(new TextBlock { Text = "Loading…", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x99, 0xaa)), FontSize = 11, Margin = new Thickness(0, 6, 0, 6) });



            string fc = cityInput.Text.Trim();



            if (string.IsNullOrEmpty(fc)) return;



            await EnsureWeatherGeoAsync(fc);



            var today = DateTime.Today;



            var cur = new DateTime(today.Year, today.Month, 1);



            await BuildMonthCalendarView(sp, fc, cur);



        }



        async Task LoadYearlyTab(ScrollViewer sv)



        {



            var sp = (StackPanel)sv.Content;



            sp.Children.Clear();



            sp.Children.Add(new TextBlock { Text = "Loading…", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x99, 0xaa)), FontSize = 11, Margin = new Thickness(0, 6, 0, 6) });



            string fc = cityInput.Text.Trim();



            if (string.IsNullOrEmpty(fc)) return;



            await EnsureWeatherGeoAsync(fc);



            await BuildYearlyView(sp, fc, DateTime.Today.Year);



        }



        // ── Tab management ───────────────────────────────────────────────────



        UIElement[] panels = { panelCurrent, panel7, panel16, panelMon, panelYr };



        string[]    labels = { "⛅ Now", "📅 7d", "📅 16d", "🗓 Month", "📆 Year" };



        var tabBtns = new Button[panels.Length];



        bool[] loaded = new bool[panels.Length];



        var contentHolder = new Grid();



        foreach (var p in panels) contentHolder.Children.Add(p);



        var bodyRoot = new Grid();



        bodyRoot.ColumnDefinitions.Add(favCol);



        bodyRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



        bodyRoot.ColumnDefinitions.Add(rightCol);



        Grid.SetColumn(contentHolder, 1);



        bodyRoot.Children.Add(contentHolder);



        var favSlide = new TranslateTransform();



        favScroll.RenderTransform = favSlide;



        bodyRoot.Children.Add(favScroll);



        hourlyScroll.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



        hourlyScroll.Background = new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00));



        var paneSlide = new TranslateTransform();



        hourlyScroll.RenderTransform = paneSlide;



        bodyRoot.Children.Add(hourlyScroll);



        outerDock.Children.Add(bodyRoot);



        hourlyToggleBtn.Click += (_, _) =>



        {



            if (hourlyExpanded)



            {



                paneSlide.BeginAnimation(TranslateTransform.XProperty,



                    new DoubleAnimation(WxPaneWidth(win) * 0.5, 0, TimeSpan.FromMilliseconds(240))



                    {



                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }



                    });



                hourlyScroll.BeginAnimation(UIElement.OpacityProperty,



                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));



            }



            else



            {



                paneDate = DateTime.Today;



                paneUseLive = true;



                hourlyLoaded = false;



            }



        };



        async Task OpenPaneForDay(DateTime date, int code, double max, double min)



        {



            paneDate = date.Date;



            paneCode = code;



            paneMax = max;



            paneMin = min;



            paneUseLive = false;



            if (!hourlyExpanded)



            {



                hourlyLoaded = false;



                hourlyToggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));



                return;



            }



            hourlyLoaded = true;



            await LoadTodayHourly();



        }



        Func<DateTime, int, double, double, Task> paneOpener = OpenPaneForDay;



        _weatherPaneOpener = paneOpener;



        win.Closed += (_, _) =>



        {



            if (ReferenceEquals(_weatherPaneOpener, paneOpener)) _weatherPaneOpener = null;



        };



        bool wxUserAdjusted = false;



        bool wxProgrammaticResize = false;



        void WxBeginProgrammaticResize()



        {



            wxProgrammaticResize = true;



            win.Dispatcher.BeginInvoke(new Action(() => wxProgrammaticResize = false), System.Windows.Threading.DispatcherPriority.Background);



        }



        void SelectTab(int idx)



        {



            for (int i = 0; i < panels.Length; i++)



            {



                panels[i].Visibility = i == idx ? Visibility.Visible : Visibility.Collapsed;



                WxTabStyle(tabBtns[i], i == idx);



            }



        }



        void ApplyTabStretch()



        {



            if (tabBtns.Length < 2) return;



            if (wxUserAdjusted || win.WindowState != WindowState.Normal)



            {



                foreach (var b in tabBtns) b.Margin = new Thickness(0);



                return;



            }



            tabBar.UpdateLayout();



            double sum = 0;



            foreach (var b in tabBtns) sum += b.ActualWidth;



            double extra = tabBar.ActualWidth - sum;



            double gap = extra > 0 ? extra / (tabBtns.Length - 1) : 0;



            for (int i = 0; i < tabBtns.Length; i++)



                tabBtns[i].Margin = new Thickness(0, 0, i == tabBtns.Length - 1 ? 0 : gap, 0);



        }



        for (int i = 0; i < labels.Length; i++)



        {



            var btn = TabButton(labels[i], i == 0);



            WxTabStyle(btn, i == 0);



            btn.Padding = new Thickness(9, 0, 9, 0);



            tabBtns[i] = btn;



            var ci = i;



            btn.Click += async (s, e) =>



            {



                SelectTab(ci);



                if (loaded[ci]) return;



                loaded[ci] = true;



                if      (ci == 1) loaded[ci] = await LoadForecastTab(panel7,   7);



                else if (ci == 2) loaded[ci] = await LoadForecastTab(panel16, 16);



                else if (ci == 3) await LoadMonthlyTab(panelMon);



                else if (ci == 4) await LoadYearlyTab(panelYr);



            };



            tabBar.Children.Add(btn);



        }



        panelCurrent.Visibility = Visibility.Visible;



        loaded[0] = true;



        tabBar.SizeChanged += (_, _) => ApplyTabStretch();



        ApplyTabStretch();



        async Task ReloadTabAsync(int idx)



        {



            if (idx == 1) loaded[1] = await LoadForecastTab(panel7, 7);



            else if (idx == 2) loaded[2] = await LoadForecastTab(panel16, 16);



            else if (idx == 3) { await LoadMonthlyTab(panelMon); loaded[3] = true; }



            else if (idx == 4) { await LoadYearlyTab(panelYr); loaded[4] = true; }



        }



        void WxLiveReapply()



        {



            win.Background = new SolidColorBrush(WxPanel);



            cityInput.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



            refreshBtn.Background = new SolidColorBrush(WxButtonBg);



            refreshBtn.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



            hourlyToggleBtn.Background = new SolidColorBrush(WxSurface);



            hourlyToggleBtn.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



            hourlyScroll.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



            RebuildFavorites();



            RebuildConditions();



            int visibleIdx = 0;



            for (int i = 0; i < tabBtns.Length; i++)



            {



                bool active = panels[i].Visibility == Visibility.Visible;



                WxTabStyle(tabBtns[i], active);



                if (active) visibleIdx = i;



                if (i != 0 && !active) loaded[i] = false;



            }



            if (visibleIdx != 0) _ = ReloadTabAsync(visibleIdx);



        }



        WeatherBridge.ThemeUpdated += WxLiveReapply;



        win.Closed += (_, _) => WeatherBridge.ThemeUpdated -= WxLiveReapply;



        win.SizeToContent = SizeToContent.Manual;



        win.MaxHeight = double.PositiveInfinity;



        win.Height = Math.Min(980, SystemParameters.WorkArea.Height - 36);



        win.MinWidth = 460;



        win.WindowStyle = WindowStyle.None;



        win.ResizeMode = ResizeMode.CanResize;



        win.ShowInTaskbar = true;



        win.Background = new SolidColorBrush(WxPanel);



        System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome



        {



            CaptionHeight = 40,



            ResizeBorderThickness = new Thickness(6),



            GlassFrameThickness = new Thickness(0),



            CornerRadius = new CornerRadius(0),



            UseAeroCaptionButtons = false



        });



        var titleBar = new Grid { Height = 40, Background = new SolidColorBrush(Color.FromArgb(0x50, 0x00, 0x00, 0x00)) };



        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



        var titleText = new TextBlock



        {



            Text = "Weather", FontSize = 15,



            Foreground = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)),



            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0)



        };



        Grid.SetColumn(titleText, 0);



        titleBar.Children.Add(titleText);



        var captionButtons = new StackPanel { Orientation = Orientation.Horizontal };



        Grid.SetColumn(captionButtons, 1);



        titleBar.Children.Add(captionButtons);



        (Border Box, TextBlock Glyph) MakeCaptionButton(string glyph, bool danger, Action onClick)



        {



            var glyphTb = new TextBlock



            {



                Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12,



                Foreground = Brushes.White,



                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center



            };



            var box = new Border { Width = 50, Height = 40, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = glyphTb };



            var hover = danger ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);



            box.MouseEnter += (_, _) => box.Background = new SolidColorBrush(hover);



            box.MouseLeave += (_, _) => box.Background = Brushes.Transparent;



            box.MouseLeftButtonUp += (_, _) => onClick();



            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(box, true);



            captionButtons.Children.Add(box);



            return (box, glyphTb);



        }



        void ToggleFavPane()



        {



            favExpanded = !favExpanded;



            if (favExpanded)



            {



                favCol.Width = new GridLength(WxFavPaneWidth(win));



                favScroll.Visibility = Visibility.Visible;



                if (win.WindowState == WindowState.Normal)



                    win.Width = WxTotalWidth(win, true, hourlyExpanded);



                favSlide.BeginAnimation(TranslateTransform.XProperty,



                    new DoubleAnimation(-WxFavPaneWidth(win) * 0.5, 0, TimeSpan.FromMilliseconds(240))



                    {



                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }



                    });



                favScroll.BeginAnimation(UIElement.OpacityProperty,



                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));



            }



            else



            {



                favScroll.Visibility = Visibility.Collapsed;



                favCol.Width = new GridLength(0);



                if (win.WindowState == WindowState.Normal)



                    win.Width = WxTotalWidth(win, false, hourlyExpanded);



            }



        }



        ContextMenu MakeDefaultOpenMenu(Func<bool> getter, Action<bool> setter)



        {



            var mi = new MenuItem



            {



                Header = "Open by default in Wide mode",



                IsCheckable = true,



                IsChecked = getter(),



                Foreground = Brushes.White,



                Background = Brushes.Transparent



            };



            mi.Click += (_, _) =>



            {



                setter(mi.IsChecked);



                SettingsService.Save();



            };



            var cm = new ContextMenu { Background = new SolidColorBrush(WxPanel), BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent) };



            cm.Items.Add(mi);



            return cm;



        }



        var (favBox, _) = MakeCaptionButton("\uE734", false, ToggleFavPane);



        favBox.ContextMenu = MakeDefaultOpenMenu(



            () => SettingsService.Current.WeatherLeftPaneDefaultOpen,



            v => SettingsService.Current.WeatherLeftPaneDefaultOpen = v);



        var (paneBox, paneGlyph) = MakeCaptionButton("\uE76B", false, () => hourlyToggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));



        paneBox.ContextMenu = MakeDefaultOpenMenu(



            () => SettingsService.Current.WeatherRightPaneDefaultOpen,



            v => SettingsService.Current.WeatherRightPaneDefaultOpen = v);



        bool wxFullscreen = false;



        WindowState wxPrevState = WindowState.Normal;



        TextBlock fsGlyph = null!;



        Border exitFsBtn = null!;



        bool layoutApplying = false;



        ScaleTransform wxScale = null!;



        TextBlock layoutGlyph = null!;



        MakeCaptionButton("\uE921", false, () => win.WindowState = WindowState.Minimized);



        var (_, maxGlyph) = MakeCaptionButton("\uE922", false, () => win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);



        (_, fsGlyph) = MakeCaptionButton("\uE740", false, () => SetFullscreen(!wxFullscreen));



        MakeCaptionButton("\uE8BB", true, () => win.Close());



        hourlyToggleBtn.Click += (_, _) => paneGlyph.Text = hourlyExpanded ? "\uE76C" : "\uE76B";



        win.StateChanged += (_, _) =>



        {



            bool maximized = win.WindowState == WindowState.Maximized;



            win.BorderThickness = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);



            maxGlyph.Text = maximized ? "\uE923" : "\uE922";



            ApplyTabStretch();



        };



        win.Closed += (_, _) => backdrop.Detach();



        DockPanel.SetDock(titleBar, Dock.Top);



        outerDock.Children.Insert(0, titleBar);



        exitFsBtn = new Border



        {



            Background = new SolidColorBrush(Color.FromArgb(0xA0, 0x00, 0x00, 0x00)),



            CornerRadius = new CornerRadius(4),



            Padding = new Thickness(12, 6, 12, 6),



            Margin = new Thickness(0, 12, 12, 0),



            HorizontalAlignment = HorizontalAlignment.Right,



            VerticalAlignment = VerticalAlignment.Top,



            Cursor = Cursors.Hand,



            Visibility = Visibility.Collapsed,



            Child = new TextBlock { Text = "✕  Exit Fullscreen", FontSize = 14, Foreground = Brushes.White }



        };



        bgGrid.Children.Add(exitFsBtn);



        void SetFullscreen(bool on)



        {



            wxFullscreen = on;



            titleBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;



            exitFsBtn.Visibility = on ? Visibility.Visible : Visibility.Collapsed;



            fsGlyph.Text = on ? "\uE73F" : "\uE740";



            if (on)



            {



                wxPrevState = win.WindowState;



                win.WindowState = WindowState.Maximized;



            }



            else if (wxPrevState != WindowState.Maximized)



            {



                win.WindowState = wxPrevState;



            }



            ApplyLayout(false);



        }



        exitFsBtn.MouseLeftButtonUp += (_, _) => SetFullscreen(false);



        win.KeyDown += (s, e) =>



        {



            if (e.Key == Key.Escape && wxFullscreen) SetFullscreen(false);



        };



        const double WxWideEnter = 1180;



        const double WxWideExit = 1100;



        layoutApplying = false;



        wxScale = new ScaleTransform(1, 1);



        tabBar.LayoutTransform = wxScale;



        bodyRoot.LayoutTransform = wxScale;



        (var layoutBox, layoutGlyph) = MakeCaptionButton("", false, () => { });



        captionButtons.Children.Remove(layoutBox);



        captionButtons.Children.Insert(0, layoutBox);



        layoutBox.Width = 90;



        layoutBox.ToolTip = "Layout: click to switch Auto / Compact / Wide";



        layoutGlyph.FontFamily = new FontFamily("Segoe UI");



        layoutGlyph.FontSize = 13;



        string LayoutMode()



        {



            string m = SettingsService.Current.WeatherLayoutMode;



            return m == "Compact" || m == "Wide" ? m : "Auto";



        }



        bool ResolveWide()



        {



            string m = LayoutMode();



            if (m == "Wide") return true;



            if (m == "Compact") return false;



            double w = win.ActualWidth;



            bool wasWide = win.Tag is true;



            if (w <= 0) return wasWide;



            return wasWide ? w >= WxWideExit : w >= WxWideEnter;



        }



        void ApplyLayout(bool resizeWindow)



        {



            if (layoutApplying) return;



            layoutApplying = true;



            try



            {



                bool wide = ResolveWide();



                bool changed = (win.Tag is true) != wide;



                win.Tag = wide;



                wxScale.ScaleX = WxScale(win);



                wxScale.ScaleY = WxScale(win);



                layoutGlyph.Text = LayoutMode();



                if (changed && wide)



                {



                    if (!hourlyExpanded && SettingsService.Current.WeatherRightPaneDefaultOpen)



                        hourlyToggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));



                    if (!favExpanded && SettingsService.Current.WeatherLeftPaneDefaultOpen)



                        ToggleFavPane();



                }



                if (changed && hourlyExpanded) rightCol.Width = new GridLength(WxPaneWidth(win));



                if (changed && favExpanded) favCol.Width = new GridLength(WxFavPaneWidth(win));



                if (resizeWindow && changed && win.WindowState == WindowState.Normal)



                {



                    WxBeginProgrammaticResize();



                    win.Width = WxTotalWidth(win, favExpanded, hourlyExpanded);



                }



            }



            finally



            {



                layoutApplying = false;



            }



        }



        win.Tag = LayoutMode() == "Wide";



        WxBeginProgrammaticResize();



        win.Width = WxTotalWidth(win, false, false);



        ApplyLayout(false);



        layoutBox.MouseLeftButtonUp += (_, _) =>



        {



            wxUserAdjusted = true;



            string current = LayoutMode();



            SettingsService.Current.WeatherLayoutMode = current == "Auto" ? "Compact" : current == "Compact" ? "Wide" : "Auto";



            SettingsService.Save();



            ApplyLayout(true);



            ApplyTabStretch();



        };



        win.SizeChanged += (_, _) =>



        {



            if (!wxProgrammaticResize && win.WindowState == WindowState.Normal) wxUserAdjusted = true;



            ApplyLayout(false);



            ApplyTabStretch();



        };



        win.Content = bgGrid;



        win.Show();



        if (!string.IsNullOrEmpty(city))



        {



            ShowLoading();



            _ = FetchWeatherDetailAsync(city).ContinueWith(_ =>



                Dispatcher.Invoke(() =>



                {



                    RebuildConditions();



                }));



        }



    }



    private async Task EnsureWeatherGeoAsync(string city)



{



    for (int attempt = 0; attempt < 3; attempt++)



    {



        await EnsureWeatherGeoOnceAsync(city);



        if (_cachedWeatherCity == city && _cachedWeatherLat != 0) return;



        await Task.Delay(400 * (attempt + 1));



    }



}



private async Task EnsureWeatherGeoOnceAsync(string city)



    {



        if (_cachedWeatherCity == city && _cachedWeatherLat != 0) return;



        try



        {



            string geoJson = await _widgetHttp.GetStringAsync(



                $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language=en&format=json");



            using var doc = JsonDocument.Parse(geoJson);



            if (doc.RootElement.TryGetProperty("results", out var res) && res.GetArrayLength() > 0)



            {



                var loc = res[0];



                _cachedWeatherLat  = loc.GetProperty("latitude").GetDouble();



                _cachedWeatherLon  = loc.GetProperty("longitude").GetDouble();



                _cachedWeatherTz   = loc.TryGetProperty("timezone", out var tz) ? tz.GetString() ?? "auto" : "auto";



                _cachedWeatherCity = city;



            }



        }



        catch { }



    }



    private async Task<List<(DateTime Date, int WmoCode, double Max, double Min, double RainPct, double PrecipMm)>>



        FetchWeatherRangeAsync(DateTime startDate, DateTime endDate)



    {



        var result = new List<(DateTime, int, double, double, double, double)>();



        if (_cachedWeatherLat == 0) return result;



        var today = DateTime.Today;



        string latS = _cachedWeatherLat.ToString(CultureInfo.InvariantCulture);



        string lonS = _cachedWeatherLon.ToString(CultureInfo.InvariantCulture);



        string tz   = Uri.EscapeDataString(_cachedWeatherTz);



        string fields = "weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,precipitation_sum";



        async Task<List<(DateTime, int, double, double, double, double)>> FetchPart(string baseUrl, string timeParams)



        {



            var r = new List<(DateTime, int, double, double, double, double)>();



            try



            {



                string url = $"{baseUrl}?latitude={latS}&longitude={lonS}&daily={fields}&timezone={tz}{timeParams}";



                string json = await _widgetHttp.GetStringAsync(url);



                using var doc   = JsonDocument.Parse(json);



                var daily  = doc.RootElement.GetProperty("daily");



                var dates  = daily.GetProperty("time");



                var codes  = daily.GetProperty("weather_code");



                var maxes  = daily.GetProperty("temperature_2m_max");



                var mines  = daily.GetProperty("temperature_2m_min");



                var rainP  = daily.TryGetProperty("precipitation_probability_max", out var rp) ? rp : daily.GetProperty("weather_code");



                var prec   = daily.GetProperty("precipitation_sum");



                bool hasRain = daily.TryGetProperty("precipitation_probability_max", out _);



                int count = dates.GetArrayLength();



                for (int i = 0; i < count; i++)



                {



                    if (!DateTime.TryParse(dates[i].GetString(), out var d)) continue;



                    r.Add((d, codes[i].GetInt32(), maxes[i].GetDouble(), mines[i].GetDouble(),



                        hasRain && rainP[i].ValueKind == JsonValueKind.Number ? rainP[i].GetDouble() : 0,



                        prec[i].ValueKind == JsonValueKind.Number ? prec[i].GetDouble() : 0));



                }



            }



            catch { }



            return r;



        }



        if (startDate < today)



        {



            var archiveEnd = endDate < today.AddDays(-1) ? endDate : today.AddDays(-1);



            var past = await FetchPart("https://archive-api.open-meteo.com/v1/archive", $"&start_date={startDate:yyyy-MM-dd}&end_date={archiveEnd:yyyy-MM-dd}");



            result.AddRange(past);



        }



        if (endDate >= today)



        {



            var fcastStart = startDate > today ? startDate : today;



            int fcastDays  = (endDate - fcastStart).Days + 1;



            if (fcastDays > 0)



            {



                var future = await FetchPart("https://api.open-meteo.com/v1/forecast", $"&forecast_days={Math.Min(fcastDays, 16)}");



                result.AddRange(future);



            }



        }



        return result.OrderBy(x => x.Item1).DistinctBy(x => x.Item1.Date).ToList();



    }



    private async Task<List<(DateTime Time, double Temp, double Precip, double WindKmh, int Wmo, int Humidity)>>



        FetchWeatherHourlyAsync(DateTime date)



    {



        var result = new List<(DateTime, double, double, double, int, int)>();



        if (_cachedWeatherLat == 0) return result;



        string latS   = _cachedWeatherLat.ToString(CultureInfo.InvariantCulture);



        string lonS   = _cachedWeatherLon.ToString(CultureInfo.InvariantCulture);



        string tz     = Uri.EscapeDataString(_cachedWeatherTz);



        string fields = "temperature_2m,precipitation,wind_speed_10m,weather_code,relative_humidity_2m";



        string baseUrl = date < DateTime.Today



            ? "https://archive-api.open-meteo.com/v1/archive"



            : "https://api.open-meteo.com/v1/forecast";



        try



        {



            string url  = baseUrl +



                $"?latitude={latS}&longitude={lonS}&hourly={fields}" +



                $"&timezone={tz}&start_date={date:yyyy-MM-dd}&end_date={date:yyyy-MM-dd}";



            string json = await _widgetHttp.GetStringAsync(url);



            using var doc   = JsonDocument.Parse(json);



            var hourly = doc.RootElement.GetProperty("hourly");



            var times  = hourly.GetProperty("time");



            var temps  = hourly.GetProperty("temperature_2m");



            var prec   = hourly.GetProperty("precipitation");



            var wind   = hourly.GetProperty("wind_speed_10m");



            var codes  = hourly.GetProperty("weather_code");



            var hum    = hourly.GetProperty("relative_humidity_2m");



            int cnt    = times.GetArrayLength();



            for (int i = 0; i < cnt; i++)



            {



                if (!DateTime.TryParse(times[i].GetString(), out var t)) continue;



                result.Add((t,



                    temps[i].ValueKind == JsonValueKind.Number ? temps[i].GetDouble() : 0,



                    prec[i].ValueKind  == JsonValueKind.Number ? prec[i].GetDouble()  : 0,



                    wind[i].ValueKind  == JsonValueKind.Number ? wind[i].GetDouble()  : 0,



                    codes[i].ValueKind == JsonValueKind.Number ? codes[i].GetInt32()  : 0,



                    hum[i].ValueKind   == JsonValueKind.Number ? hum[i].GetInt32()    : 0));



            }



        }



        catch { }



        return result;



    }



    private Canvas BuildTemperatureGraph(



        List<(DateTime Date, int WmoCode, double Max, double Min, double RainPct, double PrecipMm)> days,



        double width, double height)



    {



        var canvas = new Canvas { Width = width, Height = height, Margin = new Thickness(0, 4, 0, 4) };



        if (days.Count < 2) return canvas;



        double allMax = days.Max(d => d.Max);



        double allMin = days.Min(d => d.Min);



        double range  = allMax - allMin;



        if (range < 1) range = 1;



        double barW   = (width - 4) / days.Count;



        double padTop = 14, padBot = 18;



        double graphH = height - padTop - padBot;



        for (int i = 0; i < days.Count; i++)



        {



            var (date, code, max, min, rain, _) = days[i];



            double x     = 2 + i * barW;



            double yMax  = padTop + (1 - (max - allMin) / range) * graphH;



            double yMin  = padTop + (1 - (min - allMin) / range) * graphH;



            double barH  = Math.Max(3, yMin - yMax);



            byte alpha = (byte)(rain > 0 ? 220 : 180);



            var topC = WeatherBridge.ThemeAccent;



            var botC = WeatherBridge.ThemeAccentSecondary;



            var fill = new LinearGradientBrush



            {



                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),



                GradientStops = new GradientStopCollection



                {



                    new GradientStop(Color.FromArgb(alpha, topC.R, topC.G, topC.B), 0),



                    new GradientStop(Color.FromArgb(alpha, botC.R, botC.G, botC.B), 1),



                }



            };



            var bar = new System.Windows.Shapes.Rectangle



            {



                Width = Math.Max(2, barW - 2), Height = barH,



                Fill = fill, RadiusX = 2, RadiusY = 2



            };



            Canvas.SetLeft(bar, x); Canvas.SetTop(bar, yMax);



            canvas.Children.Add(bar);



            if (rain > 20)



            {



                var rainBar = new System.Windows.Shapes.Rectangle



                {



                    Width = Math.Max(2, barW - 2), Height = Math.Max(2, (rain / 100.0) * graphH * 0.3),



                    Fill = new SolidColorBrush(Color.FromArgb(140, 0x44, 0xaa, 0xff)),



                    RadiusX = 1, RadiusY = 1



                };



                Canvas.SetLeft(rainBar, x); Canvas.SetTop(rainBar, height - padBot - rainBar.Height);



                canvas.Children.Add(rainBar);



            }



            var maxLbl = new TextBlock



            {



                Text = $"{max:F0}°", FontSize = 8, Foreground = new SolidColorBrush(Color.FromRgb(0xff, 0xaa, 0x66)),



                TextAlignment = TextAlignment.Center, Width = barW



            };



            Canvas.SetLeft(maxLbl, x); Canvas.SetTop(maxLbl, Math.Max(0, yMax - 13));



            canvas.Children.Add(maxLbl);



            if (i % Math.Max(1, days.Count / 8) == 0 || i == days.Count - 1)



            {



                var dateLbl = new TextBlock



                {



                    Text = date.ToString("M/d"), FontSize = 7.5,



                    Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0x88, 0xaa)),



                    TextAlignment = TextAlignment.Center, Width = barW * 2



                };



                Canvas.SetLeft(dateLbl, x - barW * 0.5); Canvas.SetTop(dateLbl, height - padBot + 2);



                canvas.Children.Add(dateLbl);



            }



        }



        var border = new System.Windows.Shapes.Rectangle



        {



            Width = width, Height = height,



            Stroke = new SolidColorBrush(WxBorder),



            StrokeThickness = 1, Fill = Brushes.Transparent, RadiusX = 4, RadiusY = 4



        };



        Canvas.SetLeft(border, 0); Canvas.SetTop(border, 0);



        canvas.Children.Add(border);



        return canvas;



    }



    private void BuildForecastRows(StackPanel panel,



        List<(DateTime Date, int WmoCode, double Max, double Min, double RainPct, double PrecipMm)> days)



    {



        panel.Children.Clear();



        if (days.Count == 0)



        {



            panel.Children.Add(new TextBlock



            {



                Text = "Could not load forecast.",



                Foreground = new SolidColorBrush(WxMuted),



                FontSize = 11, Margin = new Thickness(0, 4, 0, 0)



            });



            return;



        }



        bool alt = false;



        foreach (var item in days)



        {



            var (date, code, max, min, rainPct, precipMm) = item;



            var restBrush = new SolidColorBrush(alt ? Color.FromArgb(0x28, 0x00, 0x00, 0x00) : Color.FromArgb(0x48, 0x00, 0x00, 0x00));



            var hoverBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));



            var row = new Border



            {



                Background      = restBrush,



                BorderBrush     = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),



                Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(8, 5, 8, 5),



                Cursor = Cursors.Hand



            };



            alt = !alt;



            row.MouseEnter += (_, _) => row.Background = hoverBrush;



            row.MouseLeave += (_, _) => row.Background = restBrush;



            var captureDate = date; var captureCode = code;



            var captureMax  = max;  var captureMin  = min;



            row.MouseLeftButtonUp += (_, _) => _ = OpenWeatherDayDetailAsync(captureDate, captureCode, captureMax, captureMin);



            var g = new Grid();



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });



            var dayLbl = new TextBlock



            {



                Text = date.ToString("ddd dd"), FontSize = 11,



                Foreground = new SolidColorBrush(WeatherBridge.ThemeAccent),



                VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas")



            };



            var iconLbl = WeatherIconBlock(code, 14, new Thickness(2, 0, 2, 0));



            var tempLbl = new TextBlock



            {



                Text = $"{max:F0}° / {min:F0}°", FontSize = 11,



                Foreground = Brushes.White,



                VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas")



            };



            var rainLbl = new TextBlock



            {



                Text = rainPct > 0 ? $"💧{rainPct:F0}%" : "",



                FontSize = 10,



                Foreground = new SolidColorBrush(rainPct >= 60 ? WxUvColor(3) : WeatherBridge.ThemeAccentSecondary),



                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right



            };



            var arrow = new TextBlock



            {



                Text = "›", FontSize = 14, Foreground = new SolidColorBrush(WxMuted),



                VerticalAlignment = VerticalAlignment.Center



            };



            Grid.SetColumn(dayLbl,  0); Grid.SetColumn(iconLbl, 1); Grid.SetColumn(tempLbl, 2);



            Grid.SetColumn(rainLbl, 3); Grid.SetColumn(arrow,   4);



            g.Children.Add(dayLbl); g.Children.Add(iconLbl); g.Children.Add(tempLbl);



            g.Children.Add(rainLbl); g.Children.Add(arrow);



            row.Child = g;



            panel.Children.Add(row);



        }



    }



    private Func<DateTime, int, double, double, Task>? _weatherPaneOpener;



    private async Task OpenWeatherDayDetailAsync(DateTime date, int wmoCode, double max, double min)



    {



        var opener = _weatherPaneOpener;



        if (opener != null) await opener(date, wmoCode, max, min);



    }



    private async Task<Dictionary<int, double>> FetchWeatherHourlyUvAsync(DateTime date)



    {



        var result = new Dictionary<int, double>();



        if (_cachedWeatherLat == 0 || date.Date < DateTime.Today) return result;



        string latS = _cachedWeatherLat.ToString(CultureInfo.InvariantCulture);



        string lonS = _cachedWeatherLon.ToString(CultureInfo.InvariantCulture);



        string tz = Uri.EscapeDataString(_cachedWeatherTz);



        try



        {



            string url = $"https://api.open-meteo.com/v1/forecast?latitude={latS}&longitude={lonS}" +



                         $"&hourly=uv_index&timezone={tz}&start_date={date:yyyy-MM-dd}&end_date={date:yyyy-MM-dd}";



            string json = await _widgetHttp.GetStringAsync(url);



            using var doc = JsonDocument.Parse(json);



            var hourly = doc.RootElement.GetProperty("hourly");



            var times = hourly.GetProperty("time");



            var uv = hourly.GetProperty("uv_index");



            int count = times.GetArrayLength();



            for (int i = 0; i < count; i++)



            {



                if (!DateTime.TryParse(times[i].GetString(), out var t)) continue;



                if (uv[i].ValueKind == JsonValueKind.Number) result[t.Hour] = uv[i].GetDouble();



            }



        }



        catch { }



        return result;



    }



    private static Color WxTempColor(double t) =>



        t < 10 ? Color.FromRgb(0x7C, 0xC4, 0xFF) :



        t < 18 ? Color.FromRgb(0xCF, 0xEA, 0xFF) :



        t < 25 ? Color.FromRgb(0xFF, 0xD2, 0x7A) :



        t < 30 ? Color.FromRgb(0xFF, 0x9A, 0x5C) :



                 Color.FromRgb(0xFF, 0x6B, 0x6B);



    private static readonly (string Name, string Unit, Color Color)[] WxMetricDefs =



    {



        ("Temperature", "°", Color.FromRgb(0xFF, 0x99, 0x44)),



        ("Precipitation", " mm", Color.FromRgb(0x4F, 0xA8, 0xFF)),



        ("Wind", " km/h", Color.FromRgb(0x7C, 0xE3, 0xB0)),



        ("Humidity", "%", Color.FromRgb(0xB1, 0x8C, 0xFF)),



        ("UV Index", "", Color.FromRgb(0xFF, 0xD4, 0x4D)),



    };



    private const int WxMetricCount = 5;



    private static double WxMetricValue(



        int categoryIndex, int i,



        List<(DateTime Time, double Temp, double Precip, double WindKmh, int Wmo, int Humidity)> hourly,



        Dictionary<int, double> uvByHour)



    {



        return categoryIndex switch



        {



            0 => hourly[i].Temp,



            1 => hourly[i].Precip,



            2 => hourly[i].WindKmh,



            3 => hourly[i].Humidity,



            4 => uvByHour.TryGetValue(hourly[i].Time.Hour, out var v) ? v : 0,



            _ => hourly[i].Temp,



        };



    }



    private static Canvas BuildDayCurve(



        List<(DateTime Time, double Temp, double Precip, double WindKmh, int Wmo, int Humidity)> hourly,



        DateTime date, int categoryIndex, Dictionary<int, double> uvByHour)



    {



        const double width = 360, height = 130, padTop = 34, padBot = 16, padX = 8;



        var canvas = new Canvas { Width = width, Height = height };



        int n = hourly.Count;



        if (n < 2) return canvas;



        categoryIndex = Math.Clamp(categoryIndex, 0, WxMetricCount - 1);



        var metric = WxMetricDefs[categoryIndex];



        var accent = metric.Color;



        double allMax = Enumerable.Range(0, n).Max(i => WxMetricValue(categoryIndex, i, hourly, uvByHour));



        double allMin = Enumerable.Range(0, n).Min(i => WxMetricValue(categoryIndex, i, hourly, uvByHour));



        double range = Math.Max(allMax - allMin, 1.0);



        double graphH = height - padTop - padBot;



        double segW = (width - padX * 2) / (n - 1);



        double baseY = height - padBot;



        var pts = new PointCollection();



        for (int i = 0; i < n; i++)



            pts.Add(new Point(padX + i * segW, padTop + (1 - (WxMetricValue(categoryIndex, i, hourly, uvByHour) - allMin) / range) * graphH));



        var areaPts = new PointCollection(pts);



        areaPts.Add(new Point(padX + (n - 1) * segW, baseY));



        areaPts.Add(new Point(padX, baseY));



        canvas.Children.Add(new System.Windows.Shapes.Polygon



        {



            Points = areaPts,



            Fill = new LinearGradientBrush(



                Color.FromArgb(0x60, accent.R, accent.G, accent.B),



                Color.FromArgb(0x00, accent.R, accent.G, accent.B), 90)



        });



        canvas.Children.Add(new System.Windows.Shapes.Polyline



        {



            Points = pts, Stroke = new SolidColorBrush(accent),



            StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round



        });



        var baseLine = new System.Windows.Shapes.Rectangle



        {



            Width = width - padX * 2, Height = 1, Fill = new SolidColorBrush(WxBorder)



        };



        Canvas.SetLeft(baseLine, padX);



        Canvas.SetTop(baseLine, baseY);



        canvas.Children.Add(baseLine);



        var categoryLbl = new TextBlock



        {



            Text = metric.Name, FontSize = 11, FontWeight = FontWeights.Bold,



            Foreground = new SolidColorBrush(WxMuted)



        };



        Canvas.SetLeft(categoryLbl, padX);



        Canvas.SetTop(categoryLbl, 2);



        canvas.Children.Add(categoryLbl);



        for (int i = 0; i < n; i += 3)



        {



            var hourLbl = new TextBlock



            {



                Text = hourly[i].Time.ToString("HH"), FontSize = 11, FontWeight = FontWeights.SemiBold,



                Foreground = new SolidColorBrush(WxMuted)



            };



            Canvas.SetLeft(hourLbl, padX + i * segW - 8);



            Canvas.SetTop(hourLbl, baseY + 3);



            canvas.Children.Add(hourLbl);



        }



        void PlaceValueLabel(int index, double value)



        {



            if (index < 0) return;



            var valueLbl = new TextBlock



            {



                Text = $"{value:F1}{metric.Unit}", FontSize = 13, FontWeight = FontWeights.Bold,



                Foreground = new SolidColorBrush(accent)



            };



            Canvas.SetLeft(valueLbl, Math.Clamp(pts[index].X - 16, 0, width - 40));



            Canvas.SetTop(valueLbl, Math.Max(0, pts[index].Y - 20));



            canvas.Children.Add(valueLbl);



        }



        int maxIdx = Enumerable.Range(0, n).OrderByDescending(i => WxMetricValue(categoryIndex, i, hourly, uvByHour)).First();



        int minIdx = Enumerable.Range(0, n).OrderBy(i => WxMetricValue(categoryIndex, i, hourly, uvByHour)).First();



        PlaceValueLabel(maxIdx, allMax);



        if (allMax - allMin >= 1) PlaceValueLabel(minIdx, allMin);



        int startIdx = date.Date == DateTime.Today



            ? Math.Max(0, hourly.FindIndex(h => h.Time.Hour == DateTime.Now.Hour))



            : n / 2;



        var readout = new TextBlock



        {



            FontSize = 15, FontWeight = FontWeights.Bold,



            Foreground = Brushes.White,



            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.9 }



        };



        canvas.Children.Add(readout);



        var dot = new System.Windows.Shapes.Ellipse



        {



            Width = 18, Height = 18, Fill = Brushes.White,



            Stroke = new SolidColorBrush(accent), StrokeThickness = 3,



            Cursor = Cursors.Hand,



            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = accent, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.8 }



        };



        canvas.Children.Add(dot);



        void MoveDotTo(int idx)



        {



            idx = Math.Clamp(idx, 0, n - 1);



            var p = pts[idx];



            Canvas.SetLeft(dot, p.X - 9);



            Canvas.SetTop(dot, p.Y - 9);



            double v = WxMetricValue(categoryIndex, idx, hourly, uvByHour);



            readout.Text = $"{hourly[idx].Time:HH:mm}  ·  {v:F1}{metric.Unit}";



            Canvas.SetLeft(readout, Math.Clamp(p.X - 30, 0, width - 90));



            Canvas.SetTop(readout, Math.Max(0, p.Y - 30));



        }



        MoveDotTo(startIdx);



        bool dragging = false;



        void UpdateFromPointer(Point pos)



        {



            int idx = (int)Math.Round((pos.X - padX) / segW);



            MoveDotTo(idx);



        }



        dot.MouseLeftButtonDown += (s, e) =>



        {



            dragging = true;



            dot.CaptureMouse();



            e.Handled = true;



        };



        dot.MouseMove += (s, e) =>



        {



            if (!dragging) return;



            UpdateFromPointer(e.GetPosition(canvas));



        };



        dot.MouseLeftButtonUp += (s, e) =>



        {



            dragging = false;



            dot.ReleaseMouseCapture();



        };



        return canvas;



    }



    private static void BuildDayPane(StackPanel panel, DateTime date, int code, double max, double min,



        List<(DateTime Time, double Temp, double Precip, double WindKmh, int Wmo, int Humidity)> hourly,



        Dictionary<int, double> uvByHour)



    {



        var mono = new FontFamily("Consolas");



        var mutedBrush = new SolidColorBrush(WxMuted);



        var header = new Grid { Margin = new Thickness(2, 2, 2, 10) };



        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



        var headerIcon = BuildAnimatedWeatherIcon(code, 46, new Thickness(0, 0, 12, 0));



        Grid.SetColumn(headerIcon, 0);



        header.Children.Add(headerIcon);



        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };



        info.Children.Add(new TextBlock



        {



            Text = WmoCodeToDescription(code), Foreground = new SolidColorBrush(WxRowText),



            FontSize = 17, FontWeight = FontWeights.SemiBold



        });



        info.Children.Add(new TextBlock



        {



            Text = $"Hi {max:F1}°C  /  Lo {min:F1}°C", FontFamily = mono, FontSize = 12,



            Foreground = new SolidColorBrush(WeatherBridge.ThemeAccent)



        });



        info.Children.Add(new TextBlock



        {



            Text = date.ToString("dddd, d MMMM"), FontSize = 11, Foreground = mutedBrush



        });



        Grid.SetColumn(info, 1);



        header.Children.Add(info);



        panel.Children.Add(header);



        if (hourly.Count == 0)



        {



            panel.Children.Add(new TextBlock



            {



                Text = "No hourly data available.", Foreground = mutedBrush, FontSize = 11,



                Margin = new Thickness(2, 4, 0, 0)



            });



            return;



        }



        int dayCategoryIndex = 0;



        var curveHost = new Viewbox { Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 6) };



        void RebuildCurve() { curveHost.Child = BuildDayCurve(hourly, date, dayCategoryIndex, uvByHour); }



        RebuildCurve();



        var prevCatBtn = new TextBlock



        {



            Text = "‹", FontSize = 22, FontWeight = FontWeights.Bold,



            Foreground = new SolidColorBrush(WeatherBridge.ThemeAccent),



            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,



            Margin = new Thickness(4, 0, 8, 0)



        };



        var nextCatBtn = new TextBlock



        {



            Text = "›", FontSize = 22, FontWeight = FontWeights.Bold,



            Foreground = new SolidColorBrush(WeatherBridge.ThemeAccent),



            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,



            Margin = new Thickness(8, 0, 4, 0)



        };



        prevCatBtn.MouseLeftButtonUp += (_, _) =>



        {



            dayCategoryIndex = (dayCategoryIndex - 1 + WxMetricCount) % WxMetricCount;



            RebuildCurve();



        };



        nextCatBtn.MouseLeftButtonUp += (_, _) =>



        {



            dayCategoryIndex = (dayCategoryIndex + 1) % WxMetricCount;



            RebuildCurve();



        };



        var curveRow = new Grid();



        curveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



        curveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



        curveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



        Grid.SetColumn(prevCatBtn, 0);



        Grid.SetColumn(curveHost, 1);



        Grid.SetColumn(nextCatBtn, 2);



        curveRow.Children.Add(prevCatBtn);



        curveRow.Children.Add(curveHost);



        curveRow.Children.Add(nextCatBtn);



        panel.Children.Add(curveRow);



        panel.Children.Add(new Border



        {



            Height = 1, Background = new SolidColorBrush(WxBorder), Margin = new Thickness(0, 4, 0, 8)



        });



        panel.Children.Add(new TextBlock



        {



            Text = "HOURLY BREAKDOWN", Foreground = mutedBrush, FontSize = 12.5,



            FontWeight = FontWeights.Bold, FontFamily = mono, Margin = new Thickness(4, 0, 0, 6)



        });



        bool alt = false;



        foreach (var (time, temp, prec, wind, hWmo, hum) in hourly)



        {



            bool isNow = date.Date == DateTime.Today && time.Hour == DateTime.Now.Hour;



            var restBrush = new SolidColorBrush(alt ? Color.FromArgb(0x28, 0x00, 0x00, 0x00) : Color.FromArgb(0x48, 0x00, 0x00, 0x00));



            var hoverBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));



            alt = !alt;



            double? tipUv = uvByHour.TryGetValue(time.Hour, out double tipUvVal) ? tipUvVal : (double?)null;



            var row = new Border



            {



                Background = restBrush, CornerRadius = new CornerRadius(4),



                Margin = new Thickness(0, 1, 0, 1), Padding = new Thickness(6, 4, 6, 4),



                BorderThickness = new Thickness(1),



                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                Cursor = Cursors.Hand,



                ToolTip = $"{time:HH:mm} · {WmoCodeToDescription(hWmo)}\n🌡 {temp:F1}°C  ·  💧 Humidity {hum}%  ·  💨 Wind {wind:F0} km/h  ·  🌧 Precip {prec:F1} mm" +



                          (tipUv.HasValue ? $"  ·  ☀ UV {tipUv:F0}" : "")



            };



            var g = new Grid();



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



            var timeTb = new TextBlock



            {



                Text = time.ToString("HH:mm"), FontSize = 13, FontFamily = mono,



                Foreground = new SolidColorBrush(WxRowText), VerticalAlignment = VerticalAlignment.Center



            };



            var iconTb = WeatherIconBlock(hWmo, 15, new Thickness(2, 0, 2, 0));



            var tempTb = new TextBlock



            {



                Text = $"{temp:F1}°C", FontSize = 14, FontFamily = mono,



                Foreground = new SolidColorBrush(WxTempColor(temp)), VerticalAlignment = VerticalAlignment.Center



            };



            var extra = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };



            if (prec > 0)



            {



                extra.Children.Add(new TextBlock



                {



                    Text = $"💧{prec:F1}mm", FontSize = 12,



                    Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0xAA, 0xDD)),



                    Margin = new Thickness(0, 0, 8, 0)



                });



            }



            extra.Children.Add(new TextBlock



            {



                Text = $"💨{wind:F0}", FontSize = 12,



                Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0xCC, 0x88))



            });



            Grid.SetColumn(timeTb, 0);



            Grid.SetColumn(iconTb, 1);



            Grid.SetColumn(tempTb, 2);



            Grid.SetColumn(extra, 3);



            g.Children.Add(timeTb);



            g.Children.Add(iconTb);



            g.Children.Add(tempTb);



            g.Children.Add(extra);



            if (uvByHour.TryGetValue(time.Hour, out double uvValue))



            {



                var badge = new Border



                {



                    Width = 24, Height = 20, CornerRadius = new CornerRadius(4),



                    Background = new SolidColorBrush(WxUvColor(uvValue)),



                    VerticalAlignment = VerticalAlignment.Center,



                    Child = new TextBlock



                    {



                        Text = Math.Round(uvValue).ToString("0"), FontSize = 12, FontWeight = FontWeights.Bold,



                        Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)),



                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center



                    }



                };



                Grid.SetColumn(badge, 4);



                g.Children.Add(badge);



            }



            var detail = new TextBlock



            {



                Text = $"{time:HH:mm} · {WmoCodeToDescription(hWmo)}  ·  🌡 {temp:F1}°C  ·  💧 Humidity {hum}%  ·  💨 Wind {wind:F0} km/h  ·  🌧 Precip {prec:F1} mm" +



                       (tipUv.HasValue ? $"  ·  ☀ UV {tipUv:F0}" : ""),



                FontSize = 11, Foreground = new SolidColorBrush(WeatherBridge.ThemeAccentSubtle),



                Margin = new Thickness(44, 3, 4, 2), TextWrapping = TextWrapping.Wrap,



                Visibility = Visibility.Collapsed



            };



            var rowStack = new StackPanel();



            rowStack.Children.Add(g);



            rowStack.Children.Add(detail);



            row.Child = rowStack;



            bool expanded = false;



            row.MouseEnter += (_, _) => row.Background = hoverBrush;



            row.MouseLeave += (_, _) => row.Background = restBrush;



            row.MouseLeftButtonUp += (_, _) =>



            {



                expanded = !expanded;



                detail.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;



            };



            panel.Children.Add(row);



        }



    }



    private async Task BuildMonthCalendarView(StackPanel sp, string city, DateTime month)



    {



        int token = (sp.Tag is int t0 ? t0 : 0) + 1;



        sp.Tag = token;



        sp.Children.Clear();



        sp.Children.Add(new TextBlock



        {



            Text = "Loading…", Foreground = new SolidColorBrush(WxMuted), FontSize = 11,



            Margin = new Thickness(0, 6, 0, 6)



        });



        await EnsureWeatherGeoAsync(city);



        int daysInMonth = DateTime.DaysInMonth(month.Year, month.Month);



        var startDate = new DateTime(month.Year, month.Month, 1);



        var endDate = startDate.AddDays(daysInMonth - 1);



        var data = await FetchWeatherRangeAsync(startDate, endDate);



        if (!(sp.Tag is int current && current == token)) return;



        var dataDict = data.ToDictionary(d => d.Date.Date, d => d);



        sp.Children.Clear();



        var nav = new Grid { Margin = new Thickness(0, 2, 0, 6) };



        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



        var prevBtn = NavBtn("‹");



        var nextBtn = NavBtn("›");



        foreach (var nb in new[] { prevBtn, nextBtn })



        {



            nb.Background = new SolidColorBrush(WxSurface);



            nb.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



        }



        var monthLbl = new TextBlock



        {



            Text = month.ToString("MMMM yyyy"),



            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,



            Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.Bold



        };



        Grid.SetColumn(prevBtn, 0);



        Grid.SetColumn(monthLbl, 1);



        Grid.SetColumn(nextBtn, 2);



        nav.Children.Add(prevBtn);



        nav.Children.Add(monthLbl);



        nav.Children.Add(nextBtn);



        sp.Children.Add(nav);



        var dowRow = new UniformGrid { Rows = 1, Columns = 7, Margin = new Thickness(0, 0, 0, 3) };



        string[] dows = { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };



        for (int di = 0; di < 7; di++)



        {



            dowRow.Children.Add(new TextBlock



            {



                Text = dows[di], HorizontalAlignment = HorizontalAlignment.Center, FontSize = 10,



                FontWeight = FontWeights.Bold,



                Foreground = new SolidColorBrush(di >= 5 ? WeatherBridge.ThemeAccent : WxMuted)



            });



        }



        sp.Children.Add(dowRow);



        int startDow = ((int)startDate.DayOfWeek + 6) % 7;



        int weekRows = (startDow + daysInMonth + 6) / 7;



        var dayGrid = new UniformGrid { Rows = weekRows, Columns = 7 };



        for (int i = 0; i < weekRows * 7; i++)



        {



            int dn = i - startDow + 1;



            var cell = new Border { Margin = new Thickness(1), CornerRadius = new CornerRadius(4), MinHeight = 42 };



            if (dn >= 1 && dn <= daysInMonth)



            {



                var d2 = startDate.AddDays(dn - 1);



                bool isTd = d2.Date == DateTime.Today;



                bool isWk = d2.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;



                var restBrush = new SolidColorBrush(isTd ? WxBlend(WxPillOpaque, WxPanel, 0.35) : WxSurface);



                var hoverBrush = new SolidColorBrush(isTd ? WxBlend(WxPillOpaque, WxPanel, 0.2) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));



                cell.Background = restBrush;



                cell.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);



                cell.BorderThickness = new Thickness(1);



                cell.Cursor = Cursors.Hand;



                var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };



                content.Children.Add(new TextBlock



                {



                    Text = dn.ToString(), FontSize = 11,



                    FontWeight = isTd ? FontWeights.Bold : FontWeights.Normal,



                    HorizontalAlignment = HorizontalAlignment.Center,



                    Foreground = isTd ? Brushes.White : new SolidColorBrush(isWk ? WeatherBridge.ThemeAccent : Color.FromRgb(0xDD, 0xDD, 0xDD))



                });



                bool hasDay = dataDict.TryGetValue(d2.Date, out var dd);



                if (hasDay)



                {



                    var dayIcon = WeatherIconBlock(dd.WmoCode, 11);



                    dayIcon.HorizontalAlignment = HorizontalAlignment.Center;



                    content.Children.Add(dayIcon);



                    content.Children.Add(new TextBlock



                    {



                        Text = $"{dd.Max:F0}/{dd.Min:F0}", FontSize = 8.5,



                        HorizontalAlignment = HorizontalAlignment.Center,



                        Foreground = new SolidColorBrush(WeatherBridge.ThemeAccentSubtle)



                    });



                }



                cell.Child = content;



                var captureDate = d2;



                int captureCode = hasDay ? dd.WmoCode : 1;



                double captureMax = hasDay ? dd.Max : 0;



                double captureMin = hasDay ? dd.Min : 0;



                cell.MouseEnter += (_, _) => cell.Background = hoverBrush;



                cell.MouseLeave += (_, _) => cell.Background = restBrush;



                cell.MouseLeftButtonUp += (_, _) => _ = OpenWeatherDayDetailAsync(captureDate, captureCode, captureMax, captureMin);



            }



            else



            {



                cell.Background = Brushes.Transparent;



            }



            dayGrid.Children.Add(cell);



        }



        sp.Children.Add(dayGrid);



        prevBtn.Click += async (_, _) => await BuildMonthCalendarView(sp, city, month.AddMonths(-1));



        nextBtn.Click += async (_, _) => await BuildMonthCalendarView(sp, city, month.AddMonths(1));



    }



    private async Task BuildYearlyView(StackPanel sp, string city, int year)



    {



        sp.Children.Clear();



        var yearNav = new Grid { Margin = new Thickness(0, 2, 0, 10) };



        yearNav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



        yearNav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



        yearNav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



        var yPrev = NavBtn("‹"); var yNext = NavBtn("›");



        var yLbl  = new TextBlock



        {



            Text = year.ToString(), HorizontalAlignment = HorizontalAlignment.Center,



            VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.Bold



        };



        Grid.SetColumn(yPrev, 0); Grid.SetColumn(yLbl, 1); Grid.SetColumn(yNext, 2);



        yearNav.Children.Add(yPrev); yearNav.Children.Add(yLbl); yearNav.Children.Add(yNext);



        sp.Children.Add(yearNav);



        sp.Children.Add(new TextBlock { Text = "Loading yearly data…", Foreground = new SolidColorBrush(WxMuted), FontSize = 11, Margin = new Thickness(0, 0, 0, 8) });



        var startY = new DateTime(year, 1, 1);



        var endY   = new DateTime(year, 12, 31);



        var yearData = await FetchWeatherRangeAsync(startY, endY);



        var byMonth  = yearData.GroupBy(d => d.Date.Month).ToDictionary(g => g.Key, g => g.ToList());



        var loadingTx = sp.Children.OfType<TextBlock>().FirstOrDefault(t => t.Text.StartsWith("Loading yearly"));



        if (loadingTx != null) sp.Children.Remove(loadingTx);



        string[] monthNames = { "January","February","March","April","May","June","July","August","September","October","November","December" };



        for (int m = 1; m <= 12; m++)



        {



            var mMonth = m;



            var mPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };



            var mBorder = new Border



            {



                Background      = new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00)),



                BorderBrush     = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),



                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),



                Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 1, 0, 1),



                Cursor = Cursors.Hand



            };



            var mg = new Grid();



            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });



            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });



            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });



            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });



            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });



            bool hasData = byMonth.TryGetValue(m, out var mDays) && mDays.Count > 0;



            int  domCode = hasData ? mDays!.GroupBy(d => d.WmoCode).OrderByDescending(g => g.Count()).First().Key : 1;



            double avgHi = hasData ? mDays!.Average(d => d.Max) : 0;



            double avgLo = hasData ? mDays!.Average(d => d.Min) : 0;



            var mNameLbl = new TextBlock { Text = monthNames[m - 1], Foreground = Brushes.White, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };



            var mIconLbl = WeatherIconBlock(domCode, 14, new Thickness(4, 0, 4, 0));



            var mTempLbl = new TextBlock



            {



                Text = hasData ? $"avg {avgHi:F0}° / {avgLo:F0}°" : "No data",



                Foreground = new SolidColorBrush(Color.FromRgb(0xdd, 0xdd, 0xdd)), FontSize = 11,



                VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas")



            };



            var mDaysLbl = new TextBlock



            {



                Text = hasData ? $"{mDays!.Count} days" : "",



                Foreground = new SolidColorBrush(WxMuted), FontSize = 10,



                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right



            };



            var mArrow = new TextBlock { Text = "›", FontSize = 14, Foreground = new SolidColorBrush(WxMuted), VerticalAlignment = VerticalAlignment.Center };



            Grid.SetColumn(mNameLbl, 0); Grid.SetColumn(mIconLbl, 1); Grid.SetColumn(mTempLbl, 2); Grid.SetColumn(mDaysLbl, 3); Grid.SetColumn(mArrow, 4);



            mg.Children.Add(mNameLbl); mg.Children.Add(mIconLbl); mg.Children.Add(mTempLbl); mg.Children.Add(mDaysLbl); mg.Children.Add(mArrow);



            mBorder.Child = mg;



            mPanel.Children.Add(mBorder);



            bool expanded = false;



            var mBorderRest = new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00));



            var mBorderHover = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));



            mBorder.MouseEnter += (_, _) => mBorder.Background = mBorderHover;



            mBorder.MouseLeave += (_, _) => mBorder.Background = mBorderRest;



            mBorder.MouseLeftButtonUp += async (_, _) =>



            {



                expanded = !expanded;



                mArrow.Text = expanded ? "⌄" : "›";



                if (expanded)



                {



                    var subSv  = new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(4, 4, 4, 0) };



                    var subSp  = new StackPanel();



                    subSv.Content = subSp;



                    mPanel.Children.Add(subSv);



                    subSp.Children.Add(new TextBlock { Text = "Loading…", Foreground = new SolidColorBrush(WxMuted), FontSize = 11 });



                    var monthDate = new DateTime(year, mMonth, 1);



                    await BuildMonthCalendarView(subSp, city, monthDate);



                }



                else



                {



                    if (mPanel.Children.Count > 1) mPanel.Children.RemoveAt(1);



                }



            };



            sp.Children.Add(mPanel);



        }



        yPrev.Click += async (_, _) => await BuildYearlyView(sp, city, year - 1);



        yNext.Click += async (_, _) => await BuildYearlyView(sp, city, year + 1);



    }



    private async Task FetchWeatherDetailAsync(string city)



    {



        // ── Primary: Open-Meteo geocoding + comprehensive forecast ────────────



        try



        {



            string geoJson = await _widgetHttp.GetStringAsync(



                $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language=en&format=json");



            using var geoDoc = JsonDocument.Parse(geoJson);



            if (geoDoc.RootElement.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)



            {



                var    loc     = results[0];



                double lat     = loc.GetProperty("latitude").GetDouble();



                double lon     = loc.GetProperty("longitude").GetDouble();



                string name    = loc.TryGetProperty("name",    out var nm) ? nm.GetString() ?? city : city;



                string country = loc.TryGetProperty("country", out var ct) ? ct.GetString() ?? ""   : "";



                string tz      = loc.TryGetProperty("timezone", out var tz2) ? tz2.GetString() ?? "auto" : "auto";



                string wxJson = await _widgetHttp.GetStringAsync(



                    $"https://api.open-meteo.com/v1/forecast" +



                    $"?latitude={lat.ToString(CultureInfo.InvariantCulture)}" +



                    $"&longitude={lon.ToString(CultureInfo.InvariantCulture)}" +



                    $"&current=temperature_2m,apparent_temperature,weather_code," +



                    $"wind_speed_10m,wind_direction_10m,wind_gusts_10m," +



                    $"relative_humidity_2m,precipitation,surface_pressure,visibility,uv_index,is_day" +



                    $"&daily=sunrise,sunset,temperature_2m_max,temperature_2m_min," +



                    $"precipitation_sum,wind_speed_10m_max,uv_index_max,precipitation_probability_max" +



                    $"&wind_speed_unit=kmh&timezone={Uri.EscapeDataString(tz)}&forecast_days=1");



                using var wxDoc = JsonDocument.Parse(wxJson);



                var cur   = wxDoc.RootElement.GetProperty("current");



                var daily = wxDoc.RootElement.GetProperty("daily");



                double temp      = cur.GetProperty("temperature_2m").GetDouble();



                double feelsLike = cur.GetProperty("apparent_temperature").GetDouble();



                int    wmoCode   = cur.GetProperty("weather_code").GetInt32();



                double windSpd   = cur.GetProperty("wind_speed_10m").GetDouble();



                int    windDir   = (int)cur.GetProperty("wind_direction_10m").GetDouble();



                double windGust  = cur.TryGetProperty("wind_gusts_10m",       out var wg)  ? wg.GetDouble()  : 0;



                int    humidity  = (int)cur.GetProperty("relative_humidity_2m").GetDouble();



                double pressure  = cur.GetProperty("surface_pressure").GetDouble();



                double precip    = cur.GetProperty("precipitation").GetDouble();



                double uv        = cur.TryGetProperty("uv_index",   out var uvp)  ? uvp.GetDouble()  : 0;



                double visM      = cur.TryGetProperty("visibility",  out var visp) ? visp.GetDouble() : 0;



                string sunriseRaw = "", sunsetRaw = "";



                double tempMax = 0, tempMin = 0, dailyPrecip = 0, rainChance = 0, uvMax = 0;



                try



                {



                    sunriseRaw  = daily.GetProperty("sunrise")[0].GetString()               ?? "";



                    sunsetRaw   = daily.GetProperty("sunset")[0].GetString()                ?? "";



                    tempMax     = daily.GetProperty("temperature_2m_max")[0].GetDouble();



                    tempMin     = daily.GetProperty("temperature_2m_min")[0].GetDouble();



                    dailyPrecip = daily.GetProperty("precipitation_sum")[0].GetDouble();



                    uvMax       = daily.TryGetProperty("uv_index_max", out var uvmx)                         ? uvmx[0].GetDouble() : uv;



                    rainChance  = daily.TryGetProperty("precipitation_probability_max", out var rcp) ? rcp[0].GetDouble()  : 0;



                }



                catch { }



                string sunriseStr = sunriseRaw.Length >= 5 ? sunriseRaw[^5..] : sunriseRaw;



                string sunsetStr  = sunsetRaw.Length  >= 5 ? sunsetRaw[^5..]  : sunsetRaw;



                string visStr     = visM >= 1000 ? $"{visM / 1000.0:F1} km" : $"{visM:F0} m";



                string windLine   = $"{windSpd:F0} km/h {WindDirectionToString(windDir)}" +



                                    (windGust > windSpd + 5 ? $"  (gusts {windGust:F0})" : "");



                string uvLine     = uvMax >= 8 ? $"{uvMax:F0}  ⚠ Very High" :



                                    uvMax >= 6 ? $"{uvMax:F0}  High"         :



                                    uvMax >= 3 ? $"{uvMax:F0}  Moderate"     :



                                                 $"{uvMax:F0}  Low";



                string loc2Line   = name + (string.IsNullOrEmpty(country) ? "" : $", {country}");



                _cachedWeatherLat  = lat;



                _cachedWeatherLon  = lon;



                _cachedWeatherTz   = tz;



                _cachedWeatherCity = city;



                _cachedWxTemp = temp; _cachedWxFeelsLike = feelsLike;



                _cachedWxTempMax = tempMax; _cachedWxTempMin = tempMin;



                _cachedWxHumidity = humidity; _cachedWxWindDir = windDir;



                _cachedWxWindSpd = windSpd; _cachedWxWindGust = windGust;



                _cachedWxPrecip = precip; _cachedWxDailyPrecip = dailyPrecip; _cachedWxRainChance = rainChance;



                _cachedWxPressure = pressure; _cachedWxUv = uvMax; _cachedWxVisM = visM;



                _cachedWxSunrise = sunriseStr; _cachedWxSunset = sunsetStr;



                _cachedWxLoc = name + (string.IsNullOrEmpty(country) ? "" : $", {country}");



                _weatherDetailCache =



                    $"📍 {loc2Line}\n" +



                    $"{WmoCodeToIcon(wmoCode)} {WmoCodeToDescription(wmoCode)}\n\n" +



                    $"🌡  Temp       {temp:F1}°C  (feels {feelsLike:F1}°C)\n" +



                    $"   Hi / Lo    {tempMax:F1}°C  /  {tempMin:F1}°C\n" +



                    $"💧  Humidity   {humidity}%\n" +



                    $"🌬  Wind       {windLine}\n" +



                    $"🌧  Precip     {precip:F1} mm now  |  {dailyPrecip:F1} mm today  ({rainChance:F0}% chance)\n" +



                    $"🔍  Visibility {visStr}\n" +



                    $"⏱  Pressure   {pressure:F0} hPa\n" +



                    $"☀  UV Index   {uvLine}\n" +



                    $"🌅  Sunrise    {sunriseStr}     🌇 Sunset  {sunsetStr}";



                return;



            }



        }



        catch { }



        // ── Fallback: wttr.in (simplified format avoids URL encoding issues) ─



        try



        {



            string raw = await _widgetHttp.GetStringAsync(



                $"https://wttr.in/{Uri.EscapeDataString(city)}?format=4");



            raw = raw.Trim();



            if (raw.Length > 0 && !raw.StartsWith("<") && !raw.StartsWith("Unknown"))



            { _weatherDetailCache = raw; return; }



        }



        catch { }



        _weatherDetailCache = _weatherCache;



    }



    private async Task<List<(DateTime Date, int WmoCode, double Max, double Min, double RainPct, double PrecipMm)>>



        FetchWeatherForecastAsync(string city, int days)



    {



        await EnsureWeatherGeoAsync(city);



        if (_cachedWeatherLat == 0) return new();



        var end = DateTime.Today.AddDays(Math.Clamp(days, 1, 16) - 1);



        return await FetchWeatherRangeAsync(DateTime.Today, end);



    }



    private static List<System.Windows.Media.Color> GetWeatherPalette(int wmoCode)



    {



        if (wmoCode == 0)



            return new() { C(0x2a1200), C(0xffcc00), C(0xff7700), C(0xcc2200), C(0x1e0e00) };



        if (wmoCode is 1 or 2)



            return new() { C(0x0a1e38), C(0x3a9ae0), C(0xffe890), C(0x1a5080) };



        if (wmoCode == 3)



            return new() { C(0x141820), C(0x607088), C(0x404858), C(0x141820) };



        if (wmoCode is 45 or 48)



            return new() { C(0x1e1a10), C(0xb0a078), C(0x706050), C(0x1e1a10) };



        if (wmoCode is 51 or 53 or 55)



            return new() { C(0x0a1828), C(0x3888b8), C(0x204458), C(0x0a1828) };



        if (wmoCode is 61 or 63 or 65 or 80 or 81 or 82)



            return new() { C(0x040c1c), C(0x1a6cd4), C(0x0e2e5c), C(0x2a88e8), C(0x060e20) };



        if (wmoCode is 71 or 73 or 75 or 77 or 85 or 86)



            return new() { C(0x101828), C(0x88b8d8), C(0xc8dce8), C(0x304060), C(0x101828) };



        if (wmoCode is 95 or 96 or 99)



            return new() { C(0x04041a), C(0x180650), C(0xe8de00), C(0x0a0430), C(0x28087a) };



        return new() { C(0x141820), C(0x3a4860), C(0x141820) };



    }



    private void UpdateWeatherWidgetAnimation()



    {



        if (CurrentWidgetMode() != "Weather") return;



        if (_weatherWmoCode < 0) return;



        StopWeatherWidgetAnimation(fadeOut: false);



        StartWeatherWidgetAnimation();



    }



    private void StartWeatherWidgetAnimation()



    {



        if (_weatherWidgetAnimTimer != null) return;



        if (_weatherWmoCode < 0) return;



        var palette = GetWeatherPalette(_weatherWmoCode);



        if (palette.Count < 3) return;



        _weatherWidgetT       = 0.0;



        _weatherWidgetPhase   = 0;



        _weatherWidgetVizTime = 0.0;



        _weatherWidgetAmps    = new double[3];



        _weatherWidgetFade    = 0.0;



        _weatherWidgetBrush = new LinearGradientBrush



        {



            StartPoint = new System.Windows.Point(0, 0),



            EndPoint   = new System.Windows.Point(1, 1),



            GradientStops = new GradientStopCollection



            {



                new GradientStop(Colors.Transparent, 0.0),



                new GradientStop(Colors.Transparent, 0.5),



                new GradientStop(Colors.Transparent, 1.0),



            }



        };



        HeaderWidgetBorder.Background = _weatherWidgetBrush;



        double fadeStep = 1.0 / (1500.0 / PaletteTickMs);



        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PaletteTickMs) };



        timer.Tick += (s, e) =>



        {



            var pal = GetWeatherPalette(_weatherWmoCode);



            int n   = pal.Count;



            if (n < 3) return;



            _weatherWidgetT += 0.0018;



            if (_weatherWidgetT >= 1.0)



            {



                _weatherWidgetT = 0.0;



                _weatherWidgetPhase = (_weatherWidgetPhase + 1) % n;



            }



            _weatherWidgetVizTime += 1.0;



            if (_weatherWidgetFade < 1.0)



                _weatherWidgetFade = Math.Min(1.0, _weatherWidgetFade + fadeStep);



            double fa = _weatherWidgetFade;



            double t  = _weatherWidgetT;



            double vt = _weatherWidgetVizTime;



            int    p  = _weatherWidgetPhase;



            var c0 = LerpColor(pal[p % n],         pal[(p + 1) % n], t);



            var c1 = LerpColor(pal[(p + 1) % n],   pal[(p + 2) % n], t);



            var c2 = LerpColor(pal[(p + 2) % n],   pal[p % n],       t);



            double amp1 = ComputeBandAmplitude(vt, _bandFreq[1], _bandPhase[1]);



            const double sa = 0.88;



            _weatherWidgetAmps[1] += (amp1 - _weatherWidgetAmps[1]) * sa;



            amp1 = _weatherWidgetAmps[1];



            c0.A = (byte)(230 * fa);



            c1.A = (byte)((185 + (int)(amp1 * 70)) * fa);



            c2.A = (byte)(220 * fa);



            var freshBrush = new LinearGradientBrush



            {



                StartPoint    = new System.Windows.Point(0, 0),



                EndPoint      = new System.Windows.Point(1, 1),



                GradientStops = new GradientStopCollection



                {



                    new GradientStop(c0, 0.0),



                    new GradientStop(c1, 0.25 + 0.5 * ((Math.Sin(vt * 0.031) * 0.5) + 0.5)),



                    new GradientStop(c2, 1.0),



                }



            };



            _weatherWidgetBrush = freshBrush;



            HeaderWidgetBorder.Background = freshBrush;



        };



        timer.Start();



        _weatherWidgetAnimTimer = timer;



    }



    private void StopWeatherWidgetAnimation(bool fadeOut = false)



    {



        if (_weatherWidgetAnimTimer == null) return;



        if (!fadeOut)



        {



            _weatherWidgetAnimTimer.Stop();



            _weatherWidgetAnimTimer = null;



            HeaderWidgetBorder.Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));



            _weatherWidgetBrush = null;



            return;



        }



        var timerRef = _weatherWidgetAnimTimer;



        var brushRef = _weatherWidgetBrush;



        _weatherWidgetAnimTimer = null;



        _weatherWidgetBrush     = null;



        timerRef.Stop();



        if (brushRef == null)



        {



            HeaderWidgetBorder.Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));



            return;



        }



        int steps = 8; int step = 0;



        HeaderWidgetBorder.Background = brushRef;



        var fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };



        fade.Tick += (s, e) =>



        {



            step++;



            double alpha = 1.0 - step / (double)steps;



            byte a = (byte)(alpha * 255);



            var fadedBrush = new LinearGradientBrush



            {



                StartPoint    = brushRef.StartPoint,



                EndPoint      = brushRef.EndPoint,



                GradientStops = new GradientStopCollection(brushRef.GradientStops.Select(gs =>



                    new GradientStop(Color.FromArgb(a, gs.Color.R, gs.Color.G, gs.Color.B), gs.Offset)))



            };



            HeaderWidgetBorder.Background = fadedBrush;



            if (step >= steps)



            {



                fade.Stop();



                HeaderWidgetBorder.Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));



            }



        };



        fade.Start();



    }



    // ── Weather widget: adaptive width animation ──────────────────────────────



    // ── Widget marquee & hover-widen ─────────────────────────────────────────



    private void StartWidgetMarquee(string fullText, double widgetWidth)



    {



        if (string.IsNullOrEmpty(fullText)) return;



        TxtWidget.Text = fullText;



        TxtWidget.HorizontalAlignment = HorizontalAlignment.Left;



        WidgetTextHost.HorizontalAlignment = HorizontalAlignment.Left;



        TxtWidget.Margin = new Thickness(6, 0, 0, 0);



        var ft = new System.Windows.Media.FormattedText(



            fullText,



            System.Globalization.CultureInfo.CurrentCulture,



            FlowDirection.LeftToRight,



            new Typeface(TxtWidget.FontFamily, TxtWidget.FontStyle,



                         TxtWidget.FontWeight, TxtWidget.FontStretch),



            TxtWidget.FontSize, Brushes.White,



            VisualTreeHelper.GetDpi(this).PixelsPerDip);



        _marqueeTextWidth = ft.Width;



        double containerW = widgetWidth - 12;



        _marqueeViewportWidth = containerW;



        if (_marqueeTextWidth <= containerW)



        {



            TxtWidget.HorizontalAlignment = HorizontalAlignment.Center;



            WidgetTextHost.HorizontalAlignment = HorizontalAlignment.Center;



            TxtWidget.Margin = new Thickness(0);



            return;



        }



        TxtWidget.RenderTransform = new TranslateTransform(0, 0);



        _marqueeOffset    = -40;



        _isMarqueeRunning = true;



        if (_marqueeTimer == null)



        {



            _marqueeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };



            _marqueeTimer.Tick += MarqueeTimer_Tick;



        }



        _marqueeTimer.Start();



    }



    private void MarqueeTimer_Tick(object? sender, EventArgs e)



    {



        _marqueeOffset += 1.5;



        double travel = _marqueeTextWidth - _marqueeViewportWidth;



        if (_marqueeOffset > travel + 50) _marqueeOffset = -40;



        if (TxtWidget?.RenderTransform is TranslateTransform tt)



            tt.X = -Math.Max(0, _marqueeOffset);



    }



    private void StopWidgetMarquee()



    {



        _marqueeTimer?.Stop();



        _isMarqueeRunning = false;



        _marqueeOffset    = 0;



        if (TxtWidget == null) return;



        TxtWidget.RenderTransform     = Transform.Identity;



        TxtWidget.HorizontalAlignment = HorizontalAlignment.Center;



        WidgetTextHost.HorizontalAlignment = HorizontalAlignment.Center;



        TxtWidget.Margin              = new Thickness(0);



    }



    private TranslateTransform? _widgetMediaTT;



    private double _widgetMediaMarqueeText = -1;



    private double _widgetMediaMarqueeContainer = -1;



    private bool IsMediaAutoMode()



    {



        string mode = CurrentWidgetMode();



        return (mode == "Media" || mode == "Music") && !SettingsService.Current.MediaWidgetHoverWiden;



    }



    private double GetMaxMediaWidgetWidth()



    {



        if (_isNarrowMode) return _widgetDefaultWidth;



        double current = HeaderWidgetBorder.ActualWidth > 0 ? HeaderWidgetBorder.ActualWidth : _widgetDefaultWidth;



        double usedByTabs = Tabs.Sum(t => (_tabWidthTargets.TryGetValue(t, out var targetW) ? targetW : t.TabWidth) + TAB_MARGIN * 2);



        double tabAreaAtDefault = GetTabBarAvailableWidth() + (2.0 / 3.0) * (current - _widgetDefaultWidth);



        double spare = tabAreaAtDefault - usedByTabs - 8;



        double max = _widgetDefaultWidth + Math.Max(0, spare) * 1.5;



        return max;



    }



    private void UpdateMediaWidgetLayout()



    {



        if (HeaderWidgetBorder == null || !IsMediaAutoMode()) return;



        string fullText = GetWidgetMediaTextFull();



        if (!_widgetFading) TxtWidget.Text = fullText;



        double textWidth = Controls.MarqueeText.Measure(TxtWidget, fullText);



        double target = _widgetDefaultWidth;



        if (!SettingsService.Current.MediaWidgetMarquee)



            target = Math.Max(_widgetDefaultWidth, Math.Min(Math.Ceiling(textWidth) + 24, GetMaxMediaWidgetWidth()));



        target = Math.Round(target);



        AnimateWidgetWidth(target);



        if (!Controls.MarqueeText.IsNeeded(textWidth, target - 24 + 1.0))



        {



            StopMediaWidgetMarquee();



            return;



        }



        double container = target - 2;



        bool alive = _widgetMediaTT != null && ReferenceEquals(TxtWidget.RenderTransform, _widgetMediaTT);



        WidgetTextHost.HorizontalAlignment = HorizontalAlignment.Left;



        if (alive



            && Math.Abs(textWidth - _widgetMediaMarqueeText) < 0.5



            && Math.Abs(container - _widgetMediaMarqueeContainer) < 2) return;



        if (!alive)



        {



            _widgetMediaTT = new TranslateTransform();



            TxtWidget.RenderTransform = _widgetMediaTT;



        }



        _widgetMediaMarqueeText = textWidth;



        _widgetMediaMarqueeContainer = container;



        Controls.MarqueeText.Start(_widgetMediaTT!, textWidth, container);



    }



    private void StopMediaWidgetMarquee()



    {



        if (_widgetMediaTT == null) return;



        Controls.MarqueeText.Reset(_widgetMediaTT);



        if (ReferenceEquals(TxtWidget.RenderTransform, _widgetMediaTT))



            TxtWidget.RenderTransform = Transform.Identity;



        _widgetMediaTT = null;



        _widgetMediaMarqueeText = -1;



        _widgetMediaMarqueeContainer = -1;



        WidgetTextHost.HorizontalAlignment = HorizontalAlignment.Center;



    }



    private string GetWidgetMediaTextFull()



    {



        var vidTab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio && t.HasVideo && !t.IsAudioOnlyMode)



                  ?? _allTabs.FirstOrDefault(t => t.HasVideo && !t.IsAudioOnlyMode);



        if (vidTab != null)



        {



            string title = (vidTab.CleanMediaTitle ?? vidTab.Title ?? "").Split('\n')[0].Trim();



            return string.IsNullOrEmpty(title) ? "🎬 No Video" : "🎬 " + title;



        }



        var audTab = _allTabs.FirstOrDefault(t => t.IsPlayingAudio && (!t.HasVideo || t.IsAudioOnlyMode)



                                                   && !string.IsNullOrEmpty(t.CleanMediaTitle))



                  ?? _allTabs.FirstOrDefault(t => (!t.HasVideo || t.IsAudioOnlyMode)



                                                   && !string.IsNullOrEmpty(t.CleanMediaTitle));



        return audTab != null ? "🎵 " + audTab.CleanMediaTitle : "🎵 No Media";



    }



    private void UpdateMediaWidgetWidth()



    {



        if (HeaderWidgetBorder == null) return;



        string fullText = GetWidgetMediaTextFull();



        var ft = new System.Windows.Media.FormattedText(



            fullText,



            System.Globalization.CultureInfo.CurrentCulture,



            FlowDirection.LeftToRight,



            new Typeface(TxtWidget.FontFamily, TxtWidget.FontStyle,



                         TxtWidget.FontWeight, TxtWidget.FontStretch),



            TxtWidget.FontSize, Brushes.White,



            VisualTreeHelper.GetDpi(this).PixelsPerDip);



        double target = Math.Max(_widgetDefaultWidth, Math.Min(ft.Width + 24, 320));



        AnimateWidgetWidth(target);



    }



    private double MeasureWidgetTextWidth(string text)



    {



        var ft = new System.Windows.Media.FormattedText(



            text,



            System.Globalization.CultureInfo.CurrentCulture,



            FlowDirection.LeftToRight,



            new Typeface(TxtWidget.FontFamily, TxtWidget.FontStyle,



                         TxtWidget.FontWeight, TxtWidget.FontStretch),



            TxtWidget.FontSize, Brushes.White,



            VisualTreeHelper.GetDpi(this).PixelsPerDip);



        return ft.Width;



    }



    private double GetTabColumnShare()



    {



        if (ListTabs.Parent is Grid headerGrid && headerGrid.ColumnDefinitions.Count > 2)



        {



            double omniW = headerGrid.ColumnDefinitions[1].ActualWidth;



            double tabsW = headerGrid.ColumnDefinitions[2].ActualWidth;



            if (omniW + tabsW > 0) return Math.Clamp(tabsW / (omniW + tabsW), 0.25, 1.0);



        }



        return 2.0 / 3.0;



    }



    private double GetTabsNaturalDemand()



    {



        double demand = 0;



        foreach (var t in _allTabs)



            demand += (t.HasEverPlayedAudio ? TAB_MEDIA_WIDTH : TAB_DEFAULT_WIDTH) + TAB_MARGIN * 2;



        return demand;



    }



    private double GetWidgetMaxWidth()



    {



        if (HeaderWidgetBorder == null || ListTabs == null) return _widgetDefaultWidth;



        double widgetNow = HeaderWidgetBorder.ActualWidth;



        double tabsNow   = ListTabs.ActualWidth;



        if (widgetNow < 1 || tabsNow < 50) return _widgetDefaultWidth;



        double spare = tabsNow - GetTabsNaturalDemand() - _widgetTabGap;



        if (spare <= 0) return _widgetDefaultWidth;



        return Math.Max(_widgetDefaultWidth, widgetNow + spare / GetTabColumnShare());



    }



    private double GetMediaMarqueeWidth(string fullText)



    {



        double wanted = MeasureWidgetTextWidth(fullText) + 24;



        return Math.Min(Math.Max(_widgetDefaultWidth, wanted), GetWidgetMaxWidth());



    }



    private void UpdateMediaWidgetFit()



    {



        string mode = CurrentWidgetMode();



        if ((mode == "Media" || mode == "Music") && SettingsService.Current.MediaWidgetMarquee)



            RefreshWidgetDisplay();



    }



    private void HeaderWidget_MouseEnter(object sender, MouseEventArgs e)



    {



        string mode = CurrentWidgetMode();



        if (mode == "Weather" && SettingsService.Current.WeatherWidgetHoverWiden)



            UpdateWeatherWidgetWidth();



        else if ((mode == "Media" || mode == "Music") && SettingsService.Current.MediaWidgetHoverWiden)



            UpdateMediaWidgetWidth();



    }



    private void HeaderWidget_MouseLeave(object sender, MouseEventArgs e)



    {



        string mode = CurrentWidgetMode();



        bool shouldCollapse = (mode == "Weather" && SettingsService.Current.WeatherWidgetHoverWiden)



                           || ((mode == "Media" || mode == "Music") && SettingsService.Current.MediaWidgetHoverWiden);



        if (shouldCollapse) AnimateWidgetWidth(_widgetDefaultWidth);



    }



    private void LstWidgetOrder_RightClick(object sender, MouseButtonEventArgs e)



    {



        var hit = e.OriginalSource as DependencyObject;



        while (hit != null && hit is not ListBoxItem)



            hit = VisualTreeHelper.GetParent(hit);



        if (hit is not ListBoxItem lbi || lbi.Tag is not string key) return;



        if (key != "Weather" && key != "Media" && key != "Music") return;



        bool isWeather  = key == "Weather";



        bool marquee    = isWeather ? SettingsService.Current.WeatherWidgetMarquee    : SettingsService.Current.MediaWidgetMarquee;



        bool hoverWiden = isWeather ? SettingsService.Current.WeatherWidgetHoverWiden : SettingsService.Current.MediaWidgetHoverWiden;



        var  menuFg     = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC));



        var menu = new ContextMenu



        {



            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)),



            Placement  = System.Windows.Controls.Primitives.PlacementMode.MousePoint



        };



        var miMarquee = new MenuItem



        {



            Header      = isWeather ? "Marquee text (no auto-widen)" : "Marquee text (auto-widen, scroll only if tabs need the room)",



            IsCheckable = true,



            IsChecked   = marquee,



            Foreground  = menuFg,



            Background  = Brushes.Transparent



        };



        miMarquee.Click += (s, _) =>



        {



            bool v = ((MenuItem)s!).IsChecked;



            if (isWeather) { SettingsService.Current.WeatherWidgetMarquee = v; if (v) SettingsService.Current.WeatherWidgetHoverWiden = false; }



            else           { SettingsService.Current.MediaWidgetMarquee   = v; if (v) SettingsService.Current.MediaWidgetHoverWiden   = false; }



            SettingsService.Save();



            if (!v) StopWidgetMarquee();



            RefreshWidgetDisplay();



        };



        var miHover = new MenuItem



        {



            Header      = "Widen on hover only",



            IsCheckable = true,



            IsChecked   = hoverWiden,



            Foreground  = menuFg,



            Background  = Brushes.Transparent



        };



        miHover.Click += (s, _) =>



        {



            bool v = ((MenuItem)s!).IsChecked;



            if (isWeather) { SettingsService.Current.WeatherWidgetHoverWiden = v; if (v) SettingsService.Current.WeatherWidgetMarquee = false; }



            else           { SettingsService.Current.MediaWidgetHoverWiden   = v; if (v) SettingsService.Current.MediaWidgetMarquee   = false; }



            SettingsService.Save();



            StopWidgetMarquee();



            RefreshWidgetDisplay();



        };



        menu.Items.Add(miMarquee);



        menu.Items.Add(miHover);



        if (isWeather)



        {



            menu.Items.Add(new Separator());



            foreach (var layoutMode in new[] { "Auto", "Compact", "Wide" })



            {



                var mode = layoutMode;



                var miLayout = new MenuItem



                {



                    Header      = "Weather layout: " + mode,



                    IsCheckable = true,



                    IsChecked   = SettingsService.Current.WeatherLayoutMode == mode,



                    Foreground  = menuFg,



                    Background  = Brushes.Transparent



                };



                miLayout.Click += (_, _) =>



                {



                    SettingsService.Current.WeatherLayoutMode = mode;



                    SettingsService.Save();



                };



                menu.Items.Add(miLayout);



            }



        }



        menu.IsOpen = true;



        e.Handled   = true;



    }



    private void AnimateWidgetWidth(double targetWidth)



    {



        if (HeaderWidgetBorder == null) return;



        if (Math.Abs(HeaderWidgetBorder.Width - targetWidth) < 1.0) return;



        var anim = new DoubleAnimation(targetWidth,



            new Duration(TimeSpan.FromMilliseconds(300)))



        {



            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }



        };



        HeaderWidgetBorder.BeginAnimation(FrameworkElement.WidthProperty, anim);



    }



    private void UpdateWeatherWidgetWidth()



    {



        if (HeaderWidgetBorder == null || string.IsNullOrEmpty(_weatherCache)) return;



        var ft = new System.Windows.Media.FormattedText(



            _weatherCache,



            System.Globalization.CultureInfo.CurrentCulture,



            FlowDirection.LeftToRight,



            new Typeface(TxtWidget.FontFamily, TxtWidget.FontStyle,



                         TxtWidget.FontWeight, TxtWidget.FontStretch),



            TxtWidget.FontSize,



            Brushes.White,



            VisualTreeHelper.GetDpi(this).PixelsPerDip);



        double needed = ft.Width + 24; // 12 px padding each side



        double target = Math.Max(_widgetDefaultWidth, Math.Min(needed, 320));



        AnimateWidgetWidth(target);



    }



    // ══════════════════════════════════════════════════════════════════════════



    // SLEEPING TABS  (Edge-style: suspend background tabs after inactivity)



    // ══════════════════════════════════════════════════════════════════════════



    private void InitSleepingTabs()



    {



        TabSleepRulesService.Load();



        _sleepTimer.Tick += (s, e) => CheckSleepingTabs();



        _sleepTimer.Start();



        // Mark the initial active tab as recently active



        if (GetCurrentTabViewModel() is TabViewModel t) t.LastActiveUtc = DateTime.UtcNow;



    }



    private HashSet<TabViewModel> GetProtectedTabs()



    {



        return _allTabs



            .OrderByDescending(t => t.ClickCount)



            .Take(SLEEP_PROTECT_N)



            .ToHashSet();



    }



    private void CheckSleepingTabs()



    {



        if (!SettingsService.Current.SleepingTabsEnabled) return;



        long mb       = GetCachedRamMb();



        int  tabCount = _allTabs.Count;



        var  active   = GetCurrentTabViewModel();



        var  protect  = GetProtectedTabs();



        if (mb < SLEEP_RAM_MODERATE_MB && tabCount < SLEEP_MIN_TABS)



        {



            foreach (var tab in _allTabs)



                if (tab.IsSleeping && (tab == active || tab.IsPlayingAudio)) WakeTab(tab);



            CheckMemoryPressure();



            return;



        }



        double multiplier = mb >= SLEEP_RAM_HIGH_MB    ? 0.75



                          : mb >= SLEEP_RAM_MODERATE_MB ? 1.0



                          : 2.0;



        var threshold = TimeSpan.FromMinutes(Math.Max(1, SettingsService.Current.SleepingTabsMinutes) * multiplier);



        foreach (var tab in _allTabs)



        {



            if (tab == active || tab.IsPlayingAudio || tab.IsActiveDownload)



            {



                tab.LastActiveUtc = DateTime.UtcNow;



                WakeTab(tab);



                continue;



            }



            // NeverSleep: wake it if it somehow ended up sleeping, then always skip



            if (tab.NeverSleep)



            {



                if (tab.IsSleeping) WakeTab(tab);



                continue;



            }



            if (protect.Contains(tab))



            {



                continue;



            }



            // Per-tab idle threshold: custom override takes priority over global + RAM multiplier



            double tabIdleMinutes = tab.SleepIdleMinutesOverride.HasValue



                ? tab.SleepIdleMinutesOverride.Value



                : Math.Max(1, SettingsService.Current.SleepingTabsMinutes) * multiplier;



            var tabThreshold = TimeSpan.FromMinutes(tabIdleMinutes);



            // Per-tab RAM threshold: skip sleep when app RAM is below the tab's custom value



            if (tab.SleepRamThresholdMbOverride.HasValue && mb < tab.SleepRamThresholdMbOverride.Value)



                continue;



            if (DateTime.UtcNow - tab.LastActiveUtc > tabThreshold && !tab.IsSleeping)



                SleepTab(tab);



        }



        CheckMemoryPressure();



    }



    private void CheckMemoryPressure()



    {



        long mb = GetCachedRamMb();



        if (mb < SLEEP_RAM_HIGH_MB) return;



        int toSleep = Math.Min(4, (int)Math.Ceiling((mb - (SLEEP_RAM_HIGH_MB - 1)) / 200.0));



        var active  = GetCurrentTabViewModel();



        int total   = _allTabs.Count;



        var protect = GetProtectedTabs();



        var candidates = _allTabs



            .Select((tab, idx) =>



            {



                if (tab == active || tab.IsSleeping || tab.IsPlayingAudio || tab.IsActiveDownload || protect.Contains(tab) || tab.NeverSleep)



                    return (tab, score: -1.0);



                double idleMin = (DateTime.UtcNow - tab.LastActiveUtc).TotalMinutes;



                double clickPenalty  = tab.ClickCount * 0.5;



                double positionScore = total > 1 ? (double)idx / (total - 1) : 0.0;



                double score         = (idleMin * 3.0) + positionScore - clickPenalty;



                return (tab, score);



            })



            .Where(x => x.score >= 0)



            .OrderByDescending(x => x.score)



            .Take(toSleep)



            .Select(x => x.tab)



            .ToList();



        foreach (var tab in candidates)



            SleepTab(tab);



        if (candidates.Count > 0)



        {



            LogService.Write("MEM", $"Pressure: {mb} MB — queued {candidates.Count} tab(s) for sleep");



            GC.Collect(2, GCCollectionMode.Optimized, false);



        }



    }



    private async void SleepTab(TabViewModel tab)



    {



        if (tab.IsSleeping || tab.NeverSleep || SplitViewOwnsTab(tab)) return;



        if (!_tabViews.TryGetValue(tab, out var bv)) return;



        try



        {



            if (bv.MainWebView?.CoreWebView2 != null)



            {



                tab.SleepUrl = tab.Url;



                tab.IsSleeping = true;



                // Attempt soft suspend first — freezes renderer in place,



                // page state is preserved and wake is instant (no reload).



                bool suspended = await bv.MainWebView.CoreWebView2.TrySuspendAsync();



                if (!suspended)



                {



                    // Page refused soft suspend (active WebSocket, service worker, etc.)



                    // Fall back to hard discard so memory is still freed.



                    bv.MainWebView.CoreWebView2.Navigate("about:blank");



                }



                LogService.Write("SLEEP", $"Tab sleeping ({(suspended ? "soft" : "hard")}): {tab.Title}");



            }



        }



        catch { }



    }



    



    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject



    {



        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)



        {



            var child = VisualTreeHelper.GetChild(parent, i);



            if (child is T match) return match;



            var result = FindVisualChild<T>(child);



            if (result != null) return result;



        }



        return null;



    }



    



    private void WakeTab(TabViewModel tab)



    {



        if (!tab.IsSleeping) return;



        if (!_tabViews.TryGetValue(tab, out var bv)) return;



        try



        {



            string wakeUrl = !string.IsNullOrEmpty(tab.SleepUrl) ? tab.SleepUrl : tab.Url;



            // Guard: if the stored URL is blank (tab was still initialising when



            // sleep fired, or was already on about:blank), fall back to the homepage



            // so the tab always wakes to something navigable.



            if (string.IsNullOrEmpty(wakeUrl) || wakeUrl == "about:blank")



                wakeUrl = SettingsService.Current.HomePage;



            tab.SleepUrl = null;



            tab.IsSleeping = false;



            LogService.Write("SLEEP", $"Tab waking: {tab.Title}");



            if (bv.MainWebView?.CoreWebView2 != null)



            {



                if (bv.MainWebView.CoreWebView2.IsSuspended)



                {



                    // Soft-suspended: resume in place, page state intact, no reload



                    bv.MainWebView.CoreWebView2.Resume();



                    tab.SleepUrl = null;



                    return;



                }



                // Hard-discarded: navigate back to original URL



                bv.MainWebView.CoreWebView2.Navigate(wakeUrl);



            }



            else



            {



                // CoreWebView2 is null — the process crashed while this tab was



                // sleeping (about:blank) so there was no visible crash page and



                // no ProcessFailed auto-recovery triggered a Reload.



                // Reinitialize the environment and the control before navigating.



                string capturedUrl = wakeUrl;



                _ = Dispatcher.InvokeAsync(async () =>



                {



                    try



                    {



                        var env3 = CurrentBrowser?.MainWebView?.CoreWebView2?.Environment;



                        await bv.MainWebView!.EnsureCoreWebView2Async(env3);



                        bv.Navigate(capturedUrl);



                    }



                    catch (Exception ex)



                    {



                        LogService.RecordCrash(ex, "WakeTab reinit");



                    }



                });



            }



        }



        catch { }



    }



    private void AttachSidebarSmoothScroll()



    {



        var sv = FindVisualChild<ScrollViewer>(RightSidebar);



        if (sv == null) return;



        sv.PreviewMouseWheel += (sender, e) =>



        {



            if (sender is not ScrollViewer s) return;



            double scrollMultiplier = SettingsService.Current.ScrollSpeedMultiplier;



            _sidebarScrollTarget = Math.Clamp(



                _sidebarScrollTarget - e.Delta * (0.610 * scrollMultiplier),



                0, s.ScrollableHeight);



            s.ScrollToVerticalOffset(_sidebarScrollTarget);



            e.Handled = true;



        };



    }



    public const double SidebarMiniWidth = 52.0;



    public void UpdateSidebarDockMode()

    {

        if (SidebarContainer == null || ColSidebar == null) return;
        if (IsSidebarAnimating) return;
        ClearWebViewRightClip();



        bool isHome = IsHomeActive();

        bool useOverlay = isHome && SettingsService.Current.HomeSidebarFloatingOverlay;



        if (useOverlay)

        {

            Grid.SetColumn(SidebarContainer, 0);

            Grid.SetColumnSpan(SidebarContainer, 2);

            SidebarContainer.HorizontalAlignment = HorizontalAlignment.Right;

            Panel.SetZIndex(SidebarContainer, 100);

            ColSidebar.Width = new GridLength(0);

            if (SidebarSlideTransform != null)
            {
                SidebarSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
                SidebarSlideTransform.X = 0;
            }

            if (SidebarSlideHost != null)

            {

                SidebarSlideHost.HorizontalAlignment = HorizontalAlignment.Right;

            }

        }

        else

        {

            Grid.SetColumn(SidebarContainer, 1);

            Grid.SetColumnSpan(SidebarContainer, 1);

            SidebarContainer.HorizontalAlignment = HorizontalAlignment.Stretch;

            Panel.SetZIndex(SidebarContainer, 0);

            if (SidebarSlideTransform != null)
            {
                SidebarSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
                SidebarSlideTransform.X = 0;
            }

            if (SidebarSlideHost != null)

            {

                SidebarSlideHost.Width = double.NaN;

                SidebarSlideHost.HorizontalAlignment = HorizontalAlignment.Stretch;

            }



            bool isOpen = SidebarContainer.Width > 10;

            if (isOpen && !IsSidebarAnimating)

            {

                ColSidebar.Width = GridLength.Auto;

            }

            else if (!isOpen)

            {

                ColSidebar.Width = new GridLength(0);

            }

        }

        _sidebarWallpaperGlassRefresh?.Invoke();

    }



    public double GetVisibleSidebarWidth()



    {



        if (SidebarContainer == null || SidebarContainer.Visibility != Visibility.Visible) return 0.0;



        double w = SidebarContainer.Width;



        if (double.IsNaN(w) || w <= 0) w = SidebarContainer.ActualWidth;



        return Math.Max(0.0, w);



    }



    private void SyncOpenSidebarWidth(double target, bool isMini)
    {
        bool useOverlay = IsHomeActive() && SettingsService.Current.HomeSidebarFloatingOverlay;
        SidebarContainer?.BeginAnimation(FrameworkElement.WidthProperty, null);
        if (SidebarContainer != null) SidebarContainer.Width = target;
        if (SidebarSlideHost != null) SidebarSlideHost.Width = target;
        if (RightSidebar != null)
        {
            RightSidebar.Width = target;
            RightSidebar.SetMiniMode(isMini);
        }
        if (!useOverlay && ColSidebar != null)
            ColSidebar.Width = new GridLength(target);
        if (BtnWidenToMenu != null)
            BtnWidenToMenu.Visibility = isMini ? Visibility.Collapsed : Visibility.Visible;
        _sidebarWallpaperGlassRefresh?.Invoke();
    }

    public void ApplySidebarMode()
    {
        bool isMini = SettingsService.Current.SidebarMiniMode;
        bool isOpen = SidebarContainer != null && (SidebarContainer.Width > 10 || (ColSidebar != null && ColSidebar.Width.IsAbsolute && ColSidebar.Width.Value > 10));
        double target = isMini ? SidebarMiniWidth : GetTargetSidebarWidth();
        if (isOpen)
        {
            SyncOpenSidebarWidth(target, isMini);
        }
        else
        {
            RightSidebar?.SetMiniMode(isMini);
            if (BtnWidenToMenu != null)
                BtnWidenToMenu.Visibility = isMini ? Visibility.Collapsed : Visibility.Visible;
            _sidebarWallpaperGlassRefresh?.Invoke();
        }
    }



    private void BtnNewTab_MouseRightButtonUp(object sender, MouseButtonEventArgs e)



    {



        e.Handled = true;



        var cm = new ContextMenu { StaysOpen = false, Style = FindResource("HeaderContextMenuStyle") as Style };



        var miAcctParent = new MenuItem



        {



            Header = "\U0001F464  New Tab with Account Profile",



            ToolTip = "Select a dedicated profile container for this tab"



        };



        var accounts = SettingsService.GetAvailableAccountProfiles();



        foreach (var acct in accounts)



        {



            string icon = acct.Provider switch



            {



                "Google" => "\U0001F7E2",



                "Microsoft" => "\U0001F535",



                "Apple" => "\U0001F34E",



                _ => "\U0001F464"



            };



            var col = System.Windows.Media.ColorConverter.ConvertFromString(acct.ColorHex) is System.Windows.Media.Color c ? c : System.Windows.Media.Color.FromArgb(0xEE, 0x42, 0x85, 0xF4);



            var miA = new MenuItem



            {



                Header = $"{icon}  {acct.DisplayName} ({acct.Email})",



                ToolTip = $"Opens a new tab isolated to {acct.Email}."



            };



            string cid = acct.ContainerId;



            string cname = acct.DisplayName;



            miA.Click += (_, _) => CreateNewTab(containerId: cid, containerName: cname, containerColor: col);



            miAcctParent.Items.Add(miA);



        }



        if (accounts.Count > 0) miAcctParent.Items.Add(new Separator());



        var miAddNewAcct = new MenuItem { Header = "\u2795  Add Account Container\u2026" };



        miAddNewAcct.Click += (_, _) =>



        {



            string? email = ShowInputDialog("New Account Profile", "Enter account email (e.g. user@gmail.com, work@company.com):", "");



            if (!string.IsNullOrWhiteSpace(email))



            {



                string? name = ShowInputDialog("Account Name", "Enter a display name for this account:", email.Split('@')[0]);



                var newProfile = new AccountContainerProfile



                {



                    Email = email.Trim(),



                    DisplayName = !string.IsNullOrWhiteSpace(name) ? name.Trim() : email.Trim(),



                    Provider = email.Contains("google", StringComparison.OrdinalIgnoreCase) || email.Contains("gmail", StringComparison.OrdinalIgnoreCase) ? "Google" : (email.Contains("outlook", StringComparison.OrdinalIgnoreCase) || email.Contains("microsoft", StringComparison.OrdinalIgnoreCase) ? "Microsoft" : "Custom")



                };



                SettingsService.Current.AccountProfiles.Add(newProfile);



                SettingsService.Save();



                var col = System.Windows.Media.ColorConverter.ConvertFromString(newProfile.ColorHex) is System.Windows.Media.Color c ? c : System.Windows.Media.Color.FromArgb(0xEE, 0x42, 0x85, 0xF4);



                CreateNewTab(containerId: newProfile.ContainerId, containerName: newProfile.DisplayName, containerColor: col);



            }



        };



        miAcctParent.Items.Add(miAddNewAcct);



        cm.Items.Add(miAcctParent);



        var miNewIsolated = new MenuItem



        {



            Header = "\U0001F512  New Dedicated Isolated Tab",



            ToolTip = "Creates a fresh, completely disposable container. 0 cookies, 0 tracking."



        };



        miNewIsolated.Click += (_, _) =>



        {



            string newId = Guid.NewGuid().ToString("N")[..8];



            CreateNewTab(containerId: newId, containerName: "Isolated", containerColor: System.Windows.Media.Color.FromArgb(0xEE, 0x00, 0xE5, 0xFF));



        };



        cm.Items.Add(miNewIsolated);



        cm.Items.Add(new Separator());



        string clipText = "";



        try { if (System.Windows.Clipboard.ContainsText()) clipText = System.Windows.Clipboard.GetText().Trim(); } catch { }



        bool hasClipUrl = Uri.TryCreate(clipText, UriKind.Absolute, out _);



        var miClip = new MenuItem



        {



            Header = hasClipUrl 



                ? $"\U0001F4CB  New Tab with Clipboard ({clipText[..Math.Min(clipText.Length, 28)]}\u2026)" 



                : "\U0001F4CB  New Tab from Clipboard",



            IsEnabled = hasClipUrl



        };



        miClip.Click += (_, _) => { if (hasClipUrl) CreateNewTab(clipText); };



        cm.Items.Add(miClip);



        var miReopen = new MenuItem



        {



            Header = "\u21A9  Reopen Closed Tab",



            InputGestureText = "Ctrl+Shift+T",



            IsEnabled = _closedTabHistory.Count > 0



        };



        miReopen.Click += (_, _) =>



        {



            if (_closedTabHistory.Count > 0)



            {



                var (url, _) = _closedTabHistory[^1];



                _closedTabHistory.RemoveAt(_closedTabHistory.Count - 1);



                CreateNewTab(url);



            }



        };



        cm.Items.Add(miReopen);



        var miHome = new MenuItem
        {
            Header = "\U0001F3E0  New Tab on Homepage"
        };
        miHome.Click += (_, _) => CreateNewTab(Controls.BrowserView.HomeSentinel);
        cm.Items.Add(miHome);

        var miHistory = new MenuItem
        {
            Header = "\U0001F552  History",
            InputGestureText = "Ctrl+H"
        };
        miHistory.Click += (_, _) => Horizon.Stealth.Views.HistoryManagerWindow.ShowSingleton(this);
        cm.Items.Add(miHistory);



        cm.PlacementTarget = sender as UIElement;



        cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;



        cm.IsOpen = true;



    }



}


