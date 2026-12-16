using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Horizon.Stealth.Services;
using Microsoft.Web.WebView2.Core;
using Forms = System.Windows.Forms;

namespace Horizon.Stealth.Views;

internal enum WebAppLinkAction
{
    SameWindow = 0,
    Horizon = 1,
    SystemBrowser = 2
}

public partial class WebAppWindow : Window
{
    private const string LogTag = "WEBAPP";
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;
    private const long BarHoldMs = 80;    

    private readonly WebAppManifest _manifest;
    private readonly string _scopeHost;
    private readonly string _scopeSite;
    private readonly HashSet<string> _allowedSites = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _barTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };

    private string? _pendingOfferUrl;
    private WebAppManifest? _pendingTargetApp;
    private string? _bypassUrl;
    private WebAppOfferBannerWindow? _offerBannerWindow;
    private bool _coreHooked;
    private bool _barVisible;
    private int _barGlassToken;
    private long _barLastActive;
    private bool _barStartPending;
    private long _barStartUntil;
    private const long BarStartGraceMs = 2500;
    private const double BarMinHeight = 32;
    private const double BarMaxHeight = 160;
    private bool _headerMeasureStarted;
    private bool _cursorPlaced;
    private double _loadedLeft = double.NaN;
    private double _loadedTop = double.NaN;
    private bool _isFullscreen;
    private bool _fsDesired;
    private bool _fsBusy;
    private WindowState _prevState = WindowState.Normal;
    private ResizeMode _prevResize = ResizeMode.CanResize;
    private Rect _prevBounds;

    private readonly WebAppJournalEntry? _restore;
    private bool _restoreRevealed;
    private bool _isClosed;
    private int _generation;

    public WebAppManifest Manifest => _manifest;

    public WebAppWindow(WebAppManifest manifest, WebAppJournalEntry? restore = null)
    {
        _manifest = manifest;
        _restore = restore;
        _generation = restore?.Generation ?? 0;
        _scopeHost = Uri.TryCreate(manifest.StartUrl, UriKind.Absolute, out var startUri) ? startUri.Host : "";
        _scopeSite = RegistrableDomain(_scopeHost);

        InitializeComponent();
        Services.BottomEdgeGuard.Attach(this);

        Browser.WebAppId = manifest.Id;
        if (WebAppAccessService.RequiresIsolation(WebAppAccessService.Load(manifest.Id)))
            Browser.ContainerId = WebAppAccessService.ProfileKey(manifest.Id);

            if (_restore != null) PrepareRestore(_restore);

        Title = manifest.Name;
        BarTitle.Text = manifest.Name;
        ApplyIcon();

        Browser.NewTabRequested += OnNewTabRequested;
        Browser.MainWebView.CoreWebView2InitializationCompleted += OnCoreInitialized;

        SourceInitialized += (_, _) =>
        {
            ApplyWindowIdentity();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WebAppWndProc);
        };
        if (_restore == null) PlaceAtCursor();
        Loaded += (_, _) =>
        {
            _barStartPending = true;
            _loadedLeft = Left;
            _loadedTop = Top;
            _barTimer.Start();
        };
        LocationChanged += (_, _) => { if (!InStartGrace()) HideBar(true); _offerBannerWindow?.SyncToOwner(this); };
        SizeChanged += (_, _) => { if (!InStartGrace()) HideBar(true); _offerBannerWindow?.SyncToOwner(this); };
        StateChanged += (_, _) => { HideBar(true); _offerBannerWindow?.SyncToOwner(this); };
        Deactivated += (_, _) => HideBar(true);
        Closed += (_, _) =>
        {
            _isClosed = true;
            _barTimer.Stop();
            BarPopup.IsOpen = false;
            try { _offerBannerWindow?.Close(); } catch { }
            _offerBannerWindow = null;
            try { _managerWindow?.Close(); } catch { }
            _managerWindow = null;

            // Immediately silence and destroy the WebView2 controller so video/audio
            // never keeps playing in the background after the WebApp window closes.
            try
            {
                Browser.NewTabRequested -= OnNewTabRequested;
                var wv = Browser.MainWebView;
                if (wv != null)
                {
                    wv.CoreWebView2InitializationCompleted -= OnCoreInitialized;
                    var core = wv.CoreWebView2;
                    if (core != null)
                    {
                        try { core.IsMuted = true; } catch { }
                        try { core.Stop(); } catch { }
                        try { core.NavigationStarting -= OnNavigationStarting; } catch { }
                        try { core.NavigationCompleted -= OnNavigationCompletedForRestore; } catch { }
                    }
                    wv.Dispose();
                }
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "WebAppWindow.Closed.DisposeWebView");
            }
        };
        _barTimer.Tick += OnBarTick;

        Browser.Navigate(!string.IsNullOrEmpty(_restore?.Url) ? _restore!.Url : manifest.StartUrl);
        LogService.Write(LogTag, $"Window created. id={manifest.Id} start={manifest.StartUrl} scopeSite={_scopeSite}");
    }

    private void PlaceAtCursor()
    {
        try
        {
            if (!WindowPlacementService.TryGetCursor(out int cursorX, out int cursorY)) return;
            WindowStartupLocation = WindowStartupLocation.Manual;
            _cursorPlaced = WindowPlacementService.TryPlaceByHeaderCenter(this, BarRoot.Height / 2.0, cursorX, cursorY);
            if (!_cursorPlaced)
                LogService.Write(LogTag, $"Cursor placement not applied for {_manifest.Id}.");
        }
        catch (Exception ex)
        {
            LogService.Write(LogTag, $"Cursor placement failed for {_manifest.Id}: {ex.Message}");
        }
    }

    private void ApplyIcon()
    {
        try
        {
            if (string.IsNullOrEmpty(_manifest.Icon)) return;
            string path = Path.Combine(WebAppService.GetAppDir(_manifest.Id), _manifest.Icon);
            if (!File.Exists(path)) return;
            Icon = BitmapFrame.Create(new Uri(path, UriKind.Absolute), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.ApplyIcon");
        }
    }

    private void ApplyWindowIdentity()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            string exe = Path.Combine(ConfigService.SourceDir, "Horizon.Browser.exe");
            string iconResource = exe + ",0";
            if (!string.IsNullOrEmpty(_manifest.Icon))
            {
                string iconPath = Path.Combine(WebAppService.GetAppDir(_manifest.Id), _manifest.Icon);
                if (File.Exists(iconPath)) iconResource = iconPath + ",0";
            }

            string aumid = "Horizon.Stealth.WebApp." + _manifest.Id + ConfigService.InstanceSuffix;
            bool a = WindowPropertyStore.SetString(hwnd, WindowPropertyStore.PidRelaunchCommand, "\"" + exe + "\" --webapp-id=" + _manifest.Id);
            bool b = WindowPropertyStore.SetString(hwnd, WindowPropertyStore.PidRelaunchIconResource, iconResource);
            bool c = WindowPropertyStore.SetString(hwnd, WindowPropertyStore.PidRelaunchDisplayName, _manifest.Name);
            bool d = WindowPropertyStore.SetString(hwnd, WindowPropertyStore.PidAppUserModelId, aumid);
            LogService.Write(LogTag, $"Window identity set. aumid={aumid} relaunch={a} icon={b} name={c} id={d}");
            WebAppJumpList.Apply(aumid, exe, _manifest.Id);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.ApplyWindowIdentity");
        }
    }

    private void OnCoreInitialized(object? sender, CoreWebView2InitializationCompletedEventArgs e)
    {
        if (!e.IsSuccess || _coreHooked) return;
        _coreHooked = true;

        var core = Browser.MainWebView.CoreWebView2;
        Services.NativeAdBlockService.Attach(core);
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompletedForRestore;
        core.NavigationCompleted += OnNavigationCompletedForHeader;
        core.HistoryChanged += (_, _) => Dispatcher.BeginInvoke(UpdateNavButtons);
        core.DocumentTitleChanged += (_, _) => UpdateTitle();
        core.ContainsFullScreenElementChanged += (_, _) => RequestFullscreen(core.ContainsFullScreenElement);
        UpdateNavButtons();
    }

    private const string HeaderMeasureScript = """
        (function(){try{
        var vw=window.innerWidth,vh=window.innerHeight;if(!vw||!vh)return 0;
        function find(y){
        var best=0,xs=[vw*0.5,vw*0.25,vw*0.75,vw*0.1,vw*0.9];
        for(var i=0;i<xs.length;i++){
        var els=document.elementsFromPoint(xs[i],y);
        for(var j=0;j<els.length;j++){
        var el=els[j];
        while(el&&el!==document.body&&el!==document.documentElement){
        var r=el.getBoundingClientRect();
        if(r.width>=vw*0.6&&r.height>=16&&r.height<=vh*0.25&&r.top<=y+4&&r.bottom>y){
        var pos=getComputedStyle(el).position,tag=el.tagName;
        var sem=tag==='HEADER'||tag==='NAV'||el.getAttribute('role')==='banner';
        var gen=r.top<=1&&r.height<=120&&el.querySelectorAll('a,button').length>=3;
        if(pos==='fixed'||pos==='sticky'||sem||gen){if(r.bottom>best)best=r.bottom;}
        }
        el=el.parentElement;
        }
        }
        }
        return best;
        }
        var total=0,y=2;
        for(var k=0;k<3;k++){var b=find(y);if(!b||b<=total)break;total=b;y=b+2;}
        if(total>vh*0.3)return 0;
        return Math.round(total);
        }catch(e){return 0;}})()
        """;

    private void OnNavigationCompletedForHeader(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_headerMeasureStarted || !e.IsSuccess) return;
        _headerMeasureStarted = true;
        try { if (sender is CoreWebView2 c) c.NavigationCompleted -= OnNavigationCompletedForHeader; } catch { }
        _headerMeasureStarted = true;
    }

    private async System.Threading.Tasks.Task MeasureSiteHeaderAsync()
    {
        int[] delays = { 500, 1200, 2500 };
        foreach (int delay in delays)
        {
            await System.Threading.Tasks.Task.Delay(delay);
            try
            {
                var core = Browser?.MainWebView?.CoreWebView2;
                if (core == null) return;

                string res = await core.ExecuteScriptAsync(HeaderMeasureScript);
                if (!double.TryParse(res?.Trim('"'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double css) || css <= 0)
                    continue;

                double zoom = Browser!.MainWebView.ZoomFactor;
                double dip = Math.Round(css * (zoom > 0 ? zoom : 1.0));
                ApplyMeasuredBarHeight(dip);
                LogService.Write(LogTag, $"Site header measured for {_manifest.Id}: {css:F0}px -> bar {BarRoot.Height:F0} DIP.");
                return;
            }
            catch (Exception ex)
            {
                LogService.Write(LogTag, $"Site header measurement failed for {_manifest.Id}: {ex.Message}");
            }
        }
        LogService.Write(LogTag, $"No site header detected for {_manifest.Id}; bar stays at {BarRoot.Height:F0} DIP.");
    }

    private void ApplyMeasuredBarHeight(double measured)
    {
        double oldH = BarRoot.Height;
        double newH = Math.Clamp(measured, BarMinHeight, BarMaxHeight);
        if (Math.Abs(newH - oldH) < 0.5) return;

        bool shift = _cursorPlaced && _barVisible && WindowState == WindowState.Normal
            && !double.IsNaN(_loadedTop)
            && Math.Abs(Left - _loadedLeft) < 2 && Math.Abs(Top - _loadedTop) < 2;

        BarRoot.Height = newH;

        if (shift)
        {
            _barStartUntil = Math.Max(_barStartUntil, Environment.TickCount64 + 1200);
            double newTop = Top + (oldH - newH) / 2.0;
            try
            {
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget != null)
                {
                    var workArea = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).WorkingArea;
                    newTop = Math.Max(newTop, workArea.Top * source.CompositionTarget.TransformFromDevice.M22);
                }
            }
            catch (Exception ex)
            {
                LogService.Write(LogTag, $"Bar shift clamp failed for {_manifest.Id}: {ex.Message}");
            }
            Top = newTop;
            _loadedTop = Top;
        }

        if (_barVisible)
        {
            PrepareBarGlass();
            _ = RefreshBarGlassAsync();
        }
    }

    private const string StateScript =
        "(function(){try{var m=document.querySelector('video,audio');var t=0;" +
        "if(m&&isFinite(m.currentTime)&&m.currentTime>0&&!m.ended)t=m.currentTime;" +
        "return JSON.stringify({x:window.scrollX||0,y:window.scrollY||0,t:t});}catch(e){return null;}})()";

    private static bool IsOnAnyScreen(WebAppJournalEntry r)
    {
        double vl = SystemParameters.VirtualScreenLeft;
        double vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth;
        double vb = vt + SystemParameters.VirtualScreenHeight;
        return r.Left + 100 < vr && r.Left + r.Width - 100 > vl && r.Top + 50 < vb && r.Top + r.Height - 50 > vt;
    }

    private void PrepareRestore(WebAppJournalEntry r)
    {
        try
        {
            if (r.Width >= 300 && r.Height >= 200 && IsOnAnyScreen(r))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = r.Left;
                Top = r.Top;
                Width = r.Width;
                Height = r.Height;
            }
            if (r.Maximized) WindowState = WindowState.Maximized;

            string snapshotPath = Path.Combine(WebAppService.GetAppDir(_manifest.Id), "snapshot.png");
            if (File.Exists(snapshotPath))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(snapshotPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                SnapshotImage.Source = bmp;
                SnapshotImage.Visibility = Visibility.Visible;
                Browser.Visibility = Visibility.Hidden;
            }

            var revealTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            revealTimer.Tick += (_, _) =>
            {
                revealTimer.Stop();
                RevealBrowser();
            };
            revealTimer.Start();

            var stableTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            stableTimer.Tick += (_, _) =>
            {
                stableTimer.Stop();
                _generation = 0;
            };
            stableTimer.Start();

            LogService.Write(LogTag, $"Restore prepared for {_manifest.Id}. Generation={_generation}");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.PrepareRestore");
            RevealBrowser();
        }
    }

    private void RevealBrowser()
    {
        if (_restoreRevealed) return;
        _restoreRevealed = true;
        Browser.Visibility = Visibility.Visible;
        if (SnapshotImage.Visibility != Visibility.Visible || SnapshotImage.Source == null)
        {
            SnapshotImage.Visibility = Visibility.Collapsed;
            SnapshotImage.Source = null;
            return;
        }

        var fade = new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(150))
        {
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
        };
        fade.Completed += (_, _) =>
        {
            SnapshotImage.Visibility = Visibility.Collapsed;
            SnapshotImage.Source = null;
            SnapshotImage.Opacity = 1.0;
        };
        SnapshotImage.BeginAnimation(OpacityProperty, fade);
    }

    private async void OnNavigationCompletedForRestore(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_restore == null || _restoreRevealed) return;
        try
        {
            var core = Browser.MainWebView.CoreWebView2;
            if (e.IsSuccess && core != null)
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                string js =
                    "(function(){try{window.scrollTo(" + _restore.ScrollX.ToString(inv) + "," + _restore.ScrollY.ToString(inv) + ");}catch(e){}" +
                    "try{var t=" + _restore.MediaTime.ToString(inv) + ";if(t>0){var m=document.querySelector('video,audio');" +
                    "if(m){var s=function(){try{m.currentTime=t;}catch(e){}};" +
                    "if(m.readyState>0)s();else m.addEventListener('loadedmetadata',s,{once:true});}}}catch(e){}})()";
                await core.ExecuteScriptAsync(js);
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.RestoreScript");
        }
        finally
        {
            RevealBrowser();
        }
    }

    public async System.Threading.Tasks.Task<WebAppJournalEntry?> CaptureStateAsync(bool withSnapshot)
    {
        if (_isClosed) return null;
        try
        {
            if (_restore != null && !_restoreRevealed) return _restore;

            var wv = Browser?.MainWebView;
            if (wv == null) return null;
            var core = wv.CoreWebView2;

            Rect bounds;
            bool maximized;
            if (_isFullscreen)
            {
                bounds = _prevBounds;
                maximized = _prevState == WindowState.Maximized;
            }
            else if (WindowState == WindowState.Normal)
            {
                bounds = new Rect(Left, Top, Width, Height);
                maximized = false;
            }
            else
            {
                bounds = RestoreBounds;
                maximized = WindowState == WindowState.Maximized;
            }
            if (bounds.IsEmpty) bounds = new Rect(Left, Top, Width, Height);

            var entry = new WebAppJournalEntry
            {
                Id = _manifest.Id,
                Url = core != null && !string.IsNullOrEmpty(core.Source) ? core.Source : _manifest.StartUrl,
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = maximized,
                Generation = _generation,
                SavedUtc = DateTime.UtcNow.ToString("o")
            };

            if (core != null)
            {
                string res = await core.ExecuteScriptAsync(StateScript);
                string? inner = System.Text.Json.JsonSerializer.Deserialize<string>(res);
                if (!string.IsNullOrEmpty(inner))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(inner);
                    entry.ScrollX = doc.RootElement.GetProperty("x").GetDouble();
                    entry.ScrollY = doc.RootElement.GetProperty("y").GetDouble();
                    entry.MediaTime = doc.RootElement.GetProperty("t").GetDouble();
                }

                bool isVideoOrFullscreen = _isFullscreen || core.ContainsFullScreenElement || core.IsDocumentPlayingAudio;
                if (withSnapshot && !isVideoOrFullscreen && WindowState != WindowState.Minimized && IsVisible && Browser.Visibility == Visibility.Visible)
                    await SaveSnapshotAsync(core);
            }

            return entry;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.CaptureStateAsync");
            return null;
        }
    }

    private async System.Threading.Tasks.Task SaveSnapshotAsync(CoreWebView2 core)
    {
        string dir = WebAppService.GetAppDir(_manifest.Id);
        string tmpPath = Path.Combine(dir, "snapshot.png.tmp");
        string finalPath = Path.Combine(dir, "snapshot.png");
        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        }
        File.Move(tmpPath, finalPath, true);
    }

    private void UpdateTitle()
    {
        string t = Browser.MainWebView.CoreWebView2?.DocumentTitle ?? "";
        Title = string.IsNullOrWhiteSpace(t) ? _manifest.Name : t;
        BarTitle.Text = Title;
    }

    private static bool IsWebScheme(Uri uri)
        => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    private static string RegistrableDomain(string host)
    {
        host = (host ?? "").ToLowerInvariant().TrimEnd('.');
        if (host.Length == 0) return "";
        if (System.Net.IPAddress.TryParse(host, out _)) return host;

        var parts = host.Split('.');
        if (parts.Length <= 2) return host;

        string last = parts[parts.Length - 1];
        string second = parts[parts.Length - 2];
        bool twoLevel = last.Length == 2 &&
            (second == "co" || second == "com" || second == "org" || second == "net" ||
             second == "gov" || second == "edu" || second == "ac" || second == "or" ||
             second == "ne" || second == "go");
        int take = twoLevel ? 3 : 2;
        return string.Join(".", parts.Skip(parts.Length - take));
    }



    public void NavigateToUrl(string url)
    {
        Browser.Navigate(url);
    }

    private bool TryRouteToInstalledWebApp(string url)
    {
        try
        {
            if (!SettingsService.Current.WebAppOpenLinksInOwnApp) return false;
            if (!WebAppHostService.IsHostProcess) return false;
            string link = WebAppService.UnwrapLink(url);
            if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || !IsWebScheme(uri)) return false;

            var target = WebAppService.FindForUrl(link);
            if (target != null && string.Equals(target.Id, _manifest.Id, StringComparison.OrdinalIgnoreCase)) return false;
            if (target != null && WebAppAccessService.Load(target.Id).HandleLinks)
            {
                if (SettingsService.Current.WebAppAutoOpenIds.Contains(target.Id))
                    OpenInTargetApp(target, link);
                else
                    ShowOffer(link, target);
                return true;
            }

            string path = uri.AbsolutePath;
            if (IsInScope(uri) || Controls.BrowserView.IsAuthUrl(link) ||
                path.Contains("oauth", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("login", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("signin", StringComparison.OrdinalIgnoreCase))
                return false;

            OpenLink(link, WebAppLinkAction.Horizon);
            return true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.TryRouteToInstalledWebApp");
            return false;
        }
    }

    private bool IsInScope(Uri uri)
    {
        string site = RegistrableDomain(uri.Host);
        return string.Equals(site, _scopeSite, StringComparison.OrdinalIgnoreCase) || _allowedSites.Contains(site);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        try
        {
            if (!e.IsUserInitiated || e.IsRedirected) return;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !IsWebScheme(uri)) return;

            if (_bypassUrl != null && string.Equals(_bypassUrl, e.Uri, StringComparison.OrdinalIgnoreCase))
            {
                _bypassUrl = null;
                return;
            }



            if (TryRouteToInstalledWebApp(e.Uri))
            {
                e.Cancel = true;
                return;
            }

            if (IsInScope(uri)) return;
            if (!SettingsService.Current.WebAppOfferOnLeave)
            {
                var savedAction = (WebAppLinkAction)SettingsService.Current.WebAppOfferDefaultAction;
                if (savedAction == WebAppLinkAction.SameWindow) return;
                e.Cancel = true;
                OpenLink(e.Uri, savedAction);
                return;
            }

            e.Cancel = true;
            ShowOffer(e.Uri);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.OnNavigationStarting");
        }
    }

    private void OnNewTabRequested(object? sender, string url)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsWebScheme(uri))
                {
                    OpenLink(url, WebAppLinkAction.SameWindow);
                    return;
                }



                if (TryRouteToInstalledWebApp(url)) return;

                if (!IsInScope(uri))
                {
                    if (SettingsService.Current.WebAppOfferOnLeave)
                    {
                        ShowOffer(url);
                        return;
                    }

                    OpenLink(url, (WebAppLinkAction)SettingsService.Current.WebAppOfferDefaultAction);
                    return;
                }

                OpenLink(url, WebAppLinkAction.SameWindow);
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "WebAppWindow.OnNewTabRequested");
            }
        }));
    }

    private void ShowOffer(string url, WebAppManifest? targetApp = null)
    {
        _pendingOfferUrl = url;
        string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        _pendingTargetApp = targetApp;
        string msg = targetApp == null
            ? "This link leaves " + _scopeHost + " and goes to " + host + "."
            : "This link belongs to " + targetApp.Name + ".";

        try
        {
            if (_offerBannerWindow == null)
            {
                _offerBannerWindow = new WebAppOfferBannerWindow(this);
                _offerBannerWindow.AppClicked += ResolveAppOffer;
                _offerBannerWindow.StayClicked += () => ResolveOffer(WebAppLinkAction.SameWindow, false, _offerBannerWindow?.RememberChoice == true);
                _offerBannerWindow.HorizonClicked += () => ResolveOffer(WebAppLinkAction.Horizon, false, _offerBannerWindow?.RememberChoice == true);
                _offerBannerWindow.BrowserClicked += () => ResolveOffer(WebAppLinkAction.SystemBrowser, false, _offerBannerWindow?.RememberChoice == true);

                _offerBannerWindow.DismissClicked += () =>
                {
                    _pendingOfferUrl = null;
                    _offerBannerWindow?.Hide();
                };
            }
            OfferBar.Visibility = Visibility.Collapsed;
            _offerBannerWindow.SetTargetApp(targetApp?.Name);
            _offerBannerWindow.ShowOffer(msg, this);
        }
        catch
        {
            OfferText.Text = msg;
            ChkOfferRemember.IsChecked = false;
            OfferBar.Visibility = Visibility.Visible;
        }
        LogService.Write(LogTag, "Offer shown for: " + url);
    }

    private void OpenInTargetApp(WebAppManifest target, string url)
    {
        WebAppHostService.OpenAtUrl(target, url);
        LogService.Write(LogTag, "Link routed to installed Web App " + target.Id + ": " + url);
    }

    private void ResolveAppOffer(bool always)
    {
        string? url = _pendingOfferUrl;
        var target = _pendingTargetApp;
        _pendingOfferUrl = null;
        _pendingTargetApp = null;
        try { _offerBannerWindow?.Hide(); } catch { }
        if (string.IsNullOrEmpty(url) || target == null) return;

        if (always && !SettingsService.Current.WebAppAutoOpenIds.Contains(target.Id))
        {
            SettingsService.Current.WebAppAutoOpenIds.Add(target.Id);
            SettingsService.Save();
        }
        OpenInTargetApp(target, url);
    }

    private void ResolveOffer(WebAppLinkAction action, bool neverAskAgain, bool remember = false)
    {
        string? url = _pendingOfferUrl;
        _pendingOfferUrl = null;
        OfferBar.Visibility = Visibility.Collapsed;
        try { _offerBannerWindow?.Hide(); } catch { }

        if (neverAskAgain)
        {
            SettingsService.Current.WebAppOfferOnLeave = false;
            SettingsService.Current.WebAppOfferDefaultAction = (int)WebAppLinkAction.SameWindow;
            SettingsService.Save();
            LogService.Write(LogTag, "Offer permanently disabled by user.");
        }
        else if (remember)
        {
            SettingsService.Current.WebAppOfferOnLeave = false;
            SettingsService.Current.WebAppOfferDefaultAction = (int)action;
            SettingsService.Save();
            LogService.Write(LogTag, "Default link action saved: " + action);
        }

        if (string.IsNullOrEmpty(url)) return;
        OpenLink(url, action);
    }

    private void BtnOfferStay_Click(object sender, RoutedEventArgs e) => ResolveOffer(WebAppLinkAction.SameWindow, false, ChkOfferRemember.IsChecked == true);
    private void BtnOfferHorizon_Click(object sender, RoutedEventArgs e) => ResolveOffer(WebAppLinkAction.Horizon, false, ChkOfferRemember.IsChecked == true);
    private void BtnOfferBrowser_Click(object sender, RoutedEventArgs e) => ResolveOffer(WebAppLinkAction.SystemBrowser, false, ChkOfferRemember.IsChecked == true);

    private void OpenLink(string url, WebAppLinkAction start)
    {
        var order = new[] { WebAppLinkAction.SameWindow, WebAppLinkAction.Horizon, WebAppLinkAction.SystemBrowser };
        foreach (var step in order)
        {
            if (step < start) continue;
            if (TryOpen(step, url))
            {
                LogService.Write(LogTag, $"Link opened via {step}: {url}");
                return;
            }
            LogService.Write(LogTag, $"Link could not open via {step}, falling back: {url}");
        }
        LogService.Write(LogTag, "Link could not be opened by any method: " + url);
    }

    private bool TryOpen(WebAppLinkAction step, string url)
    {
        try
        {
            switch (step)
            {
                case WebAppLinkAction.SameWindow:
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var sameUri) || !IsWebScheme(sameUri)) return false;
                    var core = Browser.MainWebView.CoreWebView2;
                    if (core == null) return false;
                    _bypassUrl = url;
                    _allowedSites.Add(RegistrableDomain(sameUri.Host));
                    core.Navigate(url);
                    return true;
                }
                case WebAppLinkAction.Horizon:
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var horizonUri) || !IsWebScheme(horizonUri)) return false;
                    return BackgroundKeepAliveService.TryActivateExistingInstance("OPENURL:" + url);
                }
                case WebAppLinkAction.SystemBrowser:
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var sysUri)) return false;
                    string s = sysUri.Scheme;
                    if (s != Uri.UriSchemeHttp && s != Uri.UriSchemeHttps && s != Uri.UriSchemeMailto && s != "tel") return false;
                    Process.Start(new ProcessStartInfo(sysUri.AbsoluteUri) { UseShellExecute = true });
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.TryOpen." + step);
        }
        return false;
    }

    private async void RequestFullscreen(bool on)
    {
        _fsDesired = on;
        if (_fsBusy) return;
        _fsBusy = true;

        try
        {
            while (_isFullscreen != _fsDesired)
            {
                bool target = _fsDesired;
                try
                {
                    await RunFullscreenTransitionAsync(target);
                }
                catch (Exception ex)
                {
                    LogService.RecordCrash(ex, "WebAppWindow.FullscreenTransition");
                    if (_isFullscreen != target) ApplyFullscreenImmediate(target);
                }
            }
        }
        finally
        {
            _fsBusy = false;
        }
    }

    private async System.Threading.Tasks.Task RunFullscreenTransitionAsync(bool enter)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        bool canAnimate = hwnd != IntPtr.Zero && IsLoaded && IsVisible && WindowState != WindowState.Minimized;

        if (!canAnimate || !SettingsService.Current.ShowFullscreenOverlay)
        {
            ApplyFullscreenImmediate(enter);
            return;
        }

        using var curtain = FullscreenGlassCurtain.TryCreate(hwnd, enter ? "Entering fullscreen..." : "Exiting fullscreen...");
        if (curtain == null)
        {
            ApplyFullscreenImmediate(enter);
            return;
        }

        FullscreenTransitionHelper.SetOsWindowTransitions(hwnd, true);

        try
        {
            await curtain.FadeInAsync(FullscreenTransitionHelper.FsPreDarkenMs);

            if (!curtain.OwnerAlive || WindowState == WindowState.Minimized || !IsVisible)
            {
                ApplyFullscreenImmediate(enter);
                return;
            }

            curtain.CoverUnion();
            curtain.Flush();

            ApplyFullscreenImmediate(enter);
            UpdateLayout();

            await curtain.WaitForOwnerStableAsync(
                FullscreenTransitionHelper.FsStableMinMs,
                FullscreenTransitionHelper.FsStableMaxMs);
            if (!curtain.OwnerAlive) return;

            UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await FullscreenTransitionHelper.WaitForPageSettledAsync(Browser.MainWebView?.CoreWebView2, enter, curtain);
            if (!curtain.OwnerAlive) return;

            curtain.FitToOwner();
            curtain.Flush();

            int fadeOutMs = enter ? FullscreenTransitionHelper.FsFadeOutMs : 60;
            await curtain.FadeOutAsync(fadeOutMs);
        }
        finally
        {
            if (curtain.OwnerAlive) FullscreenTransitionHelper.SetOsWindowTransitions(hwnd, false);
        }
    }

    private void ApplyFullscreenImmediate(bool on)
    {
        try
        {
            if (on == _isFullscreen) return;
            _isFullscreen = on;

            var hwnd = new WindowInteropHelper(this).Handle;

            if (on)
            {
                _prevState = WindowState;
                _prevResize = ResizeMode;
                _prevBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                HideBar(true);

                var screen = Forms.Screen.FromHandle(hwnd);
                var source = PresentationSource.FromVisual(this);
                Matrix toDip = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                var tl = toDip.Transform(new Point(screen.Bounds.Left, screen.Bounds.Top));
                var br = toDip.Transform(new Point(screen.Bounds.Right, screen.Bounds.Bottom));

                ResizeMode = ResizeMode.NoResize;
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                Topmost = false;
                Left = tl.X;
                Top = tl.Y;
                Width = br.X - tl.X;
                Height = br.Y - tl.Y;

                // Explicitly ensure HWND_NOTOPMOST so other windows can always be shown over fullscreen video
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            }
            else
            {
                Topmost = false;
                ResizeMode = _prevResize;
                Left = _prevBounds.Left;
                Top = _prevBounds.Top;
                Width = _prevBounds.Width;
                Height = _prevBounds.Height;
                WindowState = _prevState;
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.ApplyFullscreenImmediate");
        }
    }

    private void OnBarTick(object? sender, EventArgs e)
    {
        try
        {
            if (!IsActive || WindowState == WindowState.Minimized || _isFullscreen)
            {
                HideBar(true);
                return;
            }

            if (_barStartPending && IsLoaded && IsVisible && RootGrid.ActualWidth > 0)
            {
                _barStartPending = false;
                _barStartUntil = Environment.TickCount64 + BarStartGraceMs;
                _barLastActive = Environment.TickCount64;
                if (!_barVisible) ShowBar();
                LogService.Write(LogTag, $"Bar shown at start for {_manifest.Id}.");
            }

            bool hot = InStartGrace() || IsCursorInTopEdge();
            if (hot)
            {
                _barLastActive = Environment.TickCount64;
                if (!_barVisible) ShowBar();
            }
            else if (_barVisible && Environment.TickCount64 - _barLastActive > BarHoldMs)
            {
                HideBar(false);
            }
        }
        catch (Exception ex)
        {
            _barTimer.Stop();
            LogService.RecordCrash(ex, "WebAppWindow.OnBarTick");
        }
    }

    private bool InStartGrace() => _barStartUntil != 0 && Environment.TickCount64 < _barStartUntil;

    private bool IsCursorInTopEdge()
    {
        if (!GetCursorPos(out var p)) return false;
        var source = PresentationSource.FromVisual(RootGrid);
        if (source?.CompositionTarget == null) return false;

        Matrix toDevice = source.CompositionTarget.TransformToDevice;
        Point tl = RootGrid.PointToScreen(new Point(0, 0));
        double width = RootGrid.ActualWidth * toDevice.M11;
        double edge = (_barVisible ? BarRoot.Height : 20) * toDevice.M22;
        double triggerWidth = Math.Min(width * 0.22, 250 * toDevice.M11);
        double zoneLeft = _barVisible ? tl.X : tl.X + Math.Max(0, width - triggerWidth);
        return p.X >= zoneLeft && p.X <= tl.X + width && p.Y >= tl.Y && p.Y <= tl.Y + edge;
    }

    private void ShowBar()
    {
        UpdateNavButtons();
        BarRoot.Width = RootGrid.ActualWidth;
        PrepareBarGlass();
        BarPopup.IsOpen = true;
        _barVisible = true;
        BarRoot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
        _ = RefreshBarGlassAsync();
    }

    private void UpdateNavButtons()
    {
        var wv = Browser?.MainWebView;
        bool canBack = wv?.CanGoBack == true;
        bool canFwd = wv?.CanGoForward == true;
        if (BtnBarBack != null)
            BtnBarBack.Visibility = canBack ? Visibility.Visible : Visibility.Collapsed;
        if (BtnBarForward != null)
            BtnBarForward.Visibility = canFwd ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnBarBack_Click(object sender, RoutedEventArgs e)
    {
        if (Browser?.MainWebView?.CanGoBack == true)
            Browser.MainWebView.GoBack();
    }

    private void BtnBarForward_Click(object sender, RoutedEventArgs e)
    {
        if (Browser?.MainWebView?.CanGoForward == true)
            Browser.MainWebView.GoForward();
    }

    private void PrepareBarGlass()
    {
        bool off = SettingsService.Current.DisableBlurEffects;
        BarGlassTint.Background = new SolidColorBrush(off
            ? Color.FromArgb(0xF2, 0x12, 0x12, 0x12)
            : Color.FromArgb(0x8C, 0x0E, 0x0E, 0x0E));
        BarGlassBlur.Visibility = off ? Visibility.Collapsed : Visibility.Visible;
        BarGlassBlur.BeginAnimation(UIElement.OpacityProperty, null);
        BarGlassBlur.Opacity = 0;
        BarGlassBlur.Clip = TopRoundedRect(BarRoot.Width, BarRoot.Height, 8);
    }

    private static Geometry TopRoundedRect(double w, double h, double r)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, r), true, true);
            c.ArcTo(new Point(r, 0), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(w - r, 0), true, false);
            c.ArcTo(new Point(w, r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(w, h), true, false);
            c.LineTo(new Point(0, h), true, false);
        }
        g.Freeze();
        return g;
    }

    private async System.Threading.Tasks.Task RefreshBarGlassAsync()
    {
        if (SettingsService.Current.DisableBlurEffects) return;
        int token = ++_barGlassToken;
        try
        {
            var core = Browser.MainWebView.CoreWebView2;
            if (core == null) return;
            using var ms = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
            if (token != _barGlassToken || !_barVisible) return;
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            double width = RootGrid.ActualWidth;
            if (width <= 0 || bmp.PixelWidth <= 0) return;
            double scale = bmp.PixelWidth / width;
            int h = Math.Min(bmp.PixelHeight, (int)Math.Ceiling((BarRoot.Height + 32.0) * scale));
            var strip = new CroppedBitmap(bmp, new Int32Rect(0, 0, bmp.PixelWidth, h));
            strip.Freeze();
            BarGlassImage.Source = strip;
            BarGlassBlur.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        }
        catch (Exception ex)
        {
            LogService.Write(LogTag, $"Bar glass capture failed: {ex.Message}");
        }
    }

    private void HideBar(bool immediate)
    {
        if (!_barVisible) return;
        _barVisible = false;

        if (immediate)
        {
            BarRoot.BeginAnimation(UIElement.OpacityProperty, null);
            BarRoot.Opacity = 0;
            BarPopup.IsOpen = false;
            return;
        }

        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
        anim.Completed += (_, _) =>
        {
            if (!_barVisible) BarPopup.IsOpen = false;
        };
        BarRoot.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private WebAppManagerWindow? _managerWindow;

    private void BtnBarInstall_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var menu = new System.Windows.Controls.ContextMenu();
            foreach (var pair in InstallationSwitcher.Others())
            {
                string dir = pair.Key;
                string data = pair.Value;
                var item = new System.Windows.Controls.MenuItem { Header = Path.GetFileName(dir).Replace("_", "__") };
                item.ToolTip = dir;
                item.Click += (_, _) =>
                {
                    try
                    {
                        InstallationSwitcher.Open(dir, data, _manifest.Id);
                        Close();
                    }
                    catch (Exception ex)
                    {
                        LogService.RecordCrash(ex, "WebAppWindow.SwitchInstallation");
                    }
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0)
                menu.Items.Add(new System.Windows.Controls.MenuItem { Header = "No other installations found", IsEnabled = false });
            menu.PlacementTarget = (UIElement)sender;
            menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppWindow.BtnBarInstall_Click");
        }
    }

    private void BtnBarSettings_Click(object sender, RoutedEventArgs e)
    {
        HideBar(true);
        if (_managerWindow != null)
        {
            if (_managerWindow.WindowState == WindowState.Minimized) _managerWindow.WindowState = WindowState.Normal;
            _managerWindow.Activate();
            return;
        }

        _managerWindow = new WebAppManagerWindow(_manifest.Id) { Owner = this };
        _managerWindow.Closed += (_, _) => _managerWindow = null;
        _managerWindow.Show();
    }

    private void BtnBarMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnBarMax_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void BtnBarClose_Click(object sender, RoutedEventArgs e) => Close();

    private void BarDragGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private const int WM_GETMINMAXINFO_WA = 0x0024;

    [StructLayout(LayoutKind.Sequential)]
    private struct WaPt { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaRect { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaMinMax { public WaPt ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaMonitorInfo { public int cbSize; public WaRect rcMonitor; public WaRect rcWork; public uint dwFlags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref WaMonitorInfo mi);

    private IntPtr WebAppWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_GETMINMAXINFO_WA || _isFullscreen) return IntPtr.Zero;
        var monitor = MonitorFromWindow(hwnd, 2);
        if (monitor == IntPtr.Zero) return IntPtr.Zero;
        var mi = new WaMonitorInfo { cbSize = Marshal.SizeOf(typeof(WaMonitorInfo)) };
        if (!GetMonitorInfo(monitor, ref mi)) return IntPtr.Zero;
        int bottom = Math.Min(mi.rcWork.bottom, mi.rcMonitor.bottom - 1);
        var mmi = (WaMinMax)Marshal.PtrToStructure(lParam, typeof(WaMinMax))!;
        mmi.ptMaxPosition.x = mi.rcWork.left - mi.rcMonitor.left;
        mmi.ptMaxPosition.y = mi.rcWork.top - mi.rcMonitor.top;
        mmi.ptMaxSize.x = mi.rcWork.right - mi.rcWork.left;
        mmi.ptMaxSize.y = bottom - mi.rcWork.top;
        Marshal.StructureToPtr(mmi, lParam, true);
        handled = true;
        return IntPtr.Zero;
    }
}

internal static class WindowPropertyStore
{
    public const uint PidRelaunchCommand = 2;
    public const uint PidRelaunchIconResource = 3;
    public const uint PidRelaunchDisplayName = 4;
    public const uint PidAppUserModelId = 5;

    private static readonly Guid AppUserModelFmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    public static bool SetString(IntPtr hwnd, uint pid, string value)
    {
        IPropertyStore? store = null;
        var pv = new PropVariant();
        try
        {
            var riid = typeof(IPropertyStore).GUID;
            int hr = SHGetPropertyStoreForWindow(hwnd, ref riid, out store);
            if (hr != 0 || store == null) return false;

            var key = new PropertyKey { fmtid = AppUserModelFmtid, pid = pid };
            pv.vt = 31;
            pv.pointerValue = Marshal.StringToCoTaskMemUni(value);
            store.SetValue(ref key, ref pv);
            store.Commit();
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            PropVariantClear(ref pv);
            if (store != null) Marshal.ReleaseComObject(store);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore? propertyStore);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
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
        int GetAt(uint iProp, out PropertyKey pkey);
        int GetValue(ref PropertyKey key, out PropVariant pv);
        int SetValue(ref PropertyKey key, ref PropVariant pv);
        int Commit();
    }
}