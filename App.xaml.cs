using System.Windows;
using System.Windows.Threading;
using Horizon.Stealth.Services;
using Horizon.Stealth.Core;
using Horizon.Stealth.Views;

namespace Horizon.Stealth;

public partial class App : Application
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    private static void ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        IntPtr foregroundWindow = GetForegroundWindow();
        uint foregroundThread = GetWindowThreadProcessId(foregroundWindow, IntPtr.Zero);
        uint currentThread = GetCurrentThreadId();

        bool attached = false;
        try
        {
            if (foregroundThread != currentThread)
                attached = AttachThreadInput(currentThread, foregroundThread, true);

            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
                AttachThreadInput(currentThread, foregroundThread, false);
        }
    }
    private static bool _isCrashReporterProcess;
    private static int _crashReporterLaunched;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 1. Fully independent out-of-process Self-Repair Overlay (--self-repair="<payload.json>")
        string? selfRepairPayload = null;
        int repairAttempt = 1;
        foreach (var arg in e.Args)
        {
            if (arg.StartsWith("--self-repair=", StringComparison.OrdinalIgnoreCase))
                selfRepairPayload = arg.Substring("--self-repair=".Length).Trim('"');
            else if (arg.StartsWith("--repair-attempt=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(arg.Substring("--repair-attempt=".Length).Trim('"'), out int parsedAttempt))
                repairAttempt = Math.Clamp(parsedAttempt, 1, SelfRepairService.MaxRepairAttempts);
        }
        if (!string.IsNullOrEmpty(selfRepairPayload))
        {
            _isCrashReporterProcess = true;
            RunStandaloneSelfRepair(e, selfRepairPayload, repairAttempt);
            return;
        }

        // 2. Fully independent out-of-process Crash Feedback Reporter (--crash-report="<payload.json>")
        // Runs before ConfigService/ExtensionService/MainWindow so it works even if browser state is corrupt.
        foreach (var arg in e.Args)
        {
            if (arg.StartsWith("--crash-report=", StringComparison.OrdinalIgnoreCase))
            {
                _isCrashReporterProcess = true;
                string payloadPath = arg.Substring("--crash-report=".Length).Trim('"');
                RunStandaloneCrashReporter(e, payloadPath);
                return;
            }
        }

        // 2. Headless background Debug Mode crash reproduction probe (--repro-crash="<payload.json>" --debug-output="<trace.log>")
        string? reproPayload = null;
        string? debugOutput = null;
        bool debugModeFlag = false;
        foreach (var arg in e.Args)
        {
            if (arg.Equals("--debug-mode", StringComparison.OrdinalIgnoreCase))
                debugModeFlag = true;
            else if (arg.StartsWith("--repro-crash=", StringComparison.OrdinalIgnoreCase))
                reproPayload = arg.Substring("--repro-crash=".Length).Trim('"');
            else if (arg.StartsWith("--debug-output=", StringComparison.OrdinalIgnoreCase))
                debugOutput = arg.Substring("--debug-output=".Length).Trim('"');
        }

        if (!string.IsNullOrEmpty(reproPayload))
        {
            _isCrashReporterProcess = true; // never spawn recursive crash reporters from a probe
            RunBackgroundCrashReproProbe(e, reproPayload, debugOutput ?? "");
            return;
        }

        ConfigService.Initialize(e.Args);
        LogService.Initialize();
        LogService.Write("BOOT", ConfigService.DataFolderNote);
        SelfRepairService.ScheduleHealthyReset();
        BackupService.StartAutomaticBackups();
        if (debugModeFlag)
        {
            DebugModeService.Enable(debugOutput, isReproProbe: false);
        }
        LogService.Write("BOOT", $"Horizon Browser is starting (Mode={(ConfigService.IsDevMode ? "Dev" : "Production")}, Profile={ConfigService.ProfileName})...");
        ExtensionService.EnsureInstalled();
        _ = Task.Run(() =>
        {
            try { if (!ConfigService.IsDevMode) DefaultBrowserService.EnsureRegistered(notifyShell: false); }
            catch (Exception ex) { LogService.RecordCrash(ex, "DefaultBrowserService.EnsureRegistered (startup)"); }
        });
        _ = Task.Run(() =>
        {
            try { BookmarkService.Initialize(); }
            catch (Exception ex) { LogService.RecordCrash(ex, "BookmarkService.Initialize (startup)"); }
        });

        this.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.ProcessExit += (s, e) =>
        {
            LogService.Write("BOOT", $"ProcessExit triggered! Stack: {Environment.StackTrace}");
        };

        bool maintenanceMode = false;
        bool trayStart = false;

        foreach (var arg in e.Args)
        {
            if (arg.Equals("--tray-start", StringComparison.OrdinalIgnoreCase))
            {
                trayStart = true;
                LogService.Write("BOOT", "Argument detected: --tray-start (auto-start on login)");
                break;
            }
        }
        
        if (e.Args.Length > 0)
        {
            foreach (var arg in e.Args)
            {
                if (arg.Equals("/maintenance", StringComparison.OrdinalIgnoreCase) || 
                    arg.Equals("-maintenance", StringComparison.OrdinalIgnoreCase))
                {
                    maintenanceMode = true;
                    LogService.Write("BOOT", "Argument detected: /maintenance");
                    break;
                }
            }
        }


        // Jump List media-control click: relay to the running instance (if any)
        // and exit immediately — never opens a browser window for these.
        string? mediaCmd = null;
        foreach (var arg in e.Args)
        {
            if (arg.StartsWith("--media-cmd=", StringComparison.OrdinalIgnoreCase))
            {
                mediaCmd = arg.Substring("--media-cmd=".Length);
                break;
            }
        }
        if (mediaCmd != null)
        {
            Horizon.Stealth.Services.BackgroundKeepAliveService.TryActivateExistingInstance("MEDIA:" + mediaCmd);
            Shutdown();
            return;
        }

        foreach (var standbyArg in e.Args)
        {
            if (standbyArg.Equals("--webapp-standby", StringComparison.OrdinalIgnoreCase))
            {
                RunStandby(e);
                return;
            }
        }

        string? uninstallId = null;
        foreach (var arg in e.Args)
        {
            if (arg.StartsWith("--webapp-uninstall=", StringComparison.OrdinalIgnoreCase))
            {
                uninstallId = arg.Substring("--webapp-uninstall=".Length).Trim('"');
                break;
            }
        }
        if (uninstallId != null)
        {
            RunWebAppUninstall(uninstallId);
            return;
        }

        System.Threading.Tasks.Task.Run(() => WebAppService.SyncAllWebAppsIfNeededAsync());

        string? webAppId = null;
        foreach (var arg in e.Args)
        {
            if (arg.StartsWith("--webapp-id=", StringComparison.OrdinalIgnoreCase))
            {
                webAppId = arg.Substring("--webapp-id=".Length).Trim('"');
                break;
            }
        }
        if (webAppId != null)
        {
            LaunchWebApp(e, webAppId);
            return;
        }

        // Single-instance: if a hidden Horizon is already running, wake it and exit.
        if (Horizon.Stealth.Services.BackgroundKeepAliveService.TryActivateExistingInstance())
        {
            Shutdown();
            return;
        }

        ContrastGuard.Initialize();
        base.OnStartup(e);

        if (maintenanceMode)
        {
            LogService.Write("BOOT", "Mode: Maintenance Dashboard");
            try 
            {
                var dash = new MaintenanceWindow();
                dash.Show();
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "Failed to launch MaintenanceWindow");
                MessageBox.Show("Could not launch Maintenance Mode.\n" + ex.Message);
                Shutdown();
            }
        }
        else
        {
            LogService.Write("BOOT", "Mode: Standard Browser");

            // Kick off WebView2 environment creation immediately — in parallel
            // with WPF window construction so the first tab is ready faster.
            try { SettingsService.Load(); }
            catch (Exception ex) { LogService.RecordCrash(ex, "Startup Settings Load"); }

            try { LocalizationService.Instance.SetLanguage(SettingsService.Current.AppLanguage); }
            catch (Exception ex) { LogService.RecordCrash(ex, "Startup Localization Load"); }

            _ = HorizonEnvironment.InitializeAsync();
            GeoIpService.KickOffBackgroundRefresh();
            VpnThroughputHistoryService.Start();
            WallpaperResolver.StartMigrationInBackground();
            StartupVideoResolver.StartMigrationInBackground();
            _mainServicesStarted = true;

            try
            {
                string? startUrl = null;
                bool isWebApp = false;
                Horizon.Stealth.Services.WebAppManifest? webAppManifest = null;

                for (int i = 0; i < e.Args.Length; i++)
                {
                    var arg = e.Args[i];

                    if (arg.StartsWith("--webapp-id=", StringComparison.OrdinalIgnoreCase))
                    {
                        string appId = arg.Substring("--webapp-id=".Length).Trim('"');
                        var appManifest = Horizon.Stealth.Services.WebAppService.Load(appId);
                        if (appManifest != null)
                        {
                            isWebApp = true;
                            startUrl = appManifest.StartUrl;
                            webAppManifest = appManifest;
                            LogService.Write("BOOT", $"WebApp manifest loaded: {appId} -> {startUrl}");
                        }
                        else
                        {
                            LogService.Write("BOOT", $"WebApp manifest not found or invalid: {appId}");
                        }
                        continue;
                    }

                    if (arg.StartsWith("--webapp="))
                    {
                        isWebApp = true;
                        startUrl = arg.Substring(9).Trim('"');
                        LogService.Write("BOOT", $"WebApp mode detected: {startUrl}");
                        continue;
                    }
                    if (arg.Equals("-webapp", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
                    {
                        isWebApp = true;
                        startUrl = e.Args[i + 1].Trim('"');
                        LogService.Write("BOOT", $"WebApp mode detected: {startUrl}");
                        i++;
                        continue;
                    }

                    if (arg.StartsWith("-") || arg.StartsWith("/")) continue;
                    if (startUrl == null)
                    {
                        startUrl = arg;
                        LogService.Write("BOOT", $"Launch argument detected: {arg}");
                    }
                }

                if (e.Args.Any(a => a.Equals("--phase0-benchmark", StringComparison.OrdinalIgnoreCase)))
                {
                    startUrl = PerformanceTelemetryService.BaselineWorkloads.InteractiveForegroundPage;
                }

                if (webAppManifest != null)
                {
                    LogService.Write("BOOT", $"Mode: WebApp window ({webAppManifest.Id})");
                    var webAppWindow = new Horizon.Stealth.Views.WebAppWindow(webAppManifest);
                    webAppWindow.Show();
                    return;
                }

                _isBrowserProcess = true;
                BackgroundKeepAliveService.OnMainWindowRequested = ShowNewMainWindow;

                var browser = new MainWindow(startUrl, isWebApp);

                if (trayStart)
                {
                    // Auto-start on login: never show the window or splash video.
                    // Go straight to the tray, same as a manual "keep alive" hide.
                    browser.WindowState = WindowState.Minimized;
                    browser.ShowInTaskbar = false;
                    browser.Show();
                    BackgroundKeepAliveService.StartHiddenInTray();
                }
                else
                {
                    // Show immediately but minimized, so layout/render/Loaded work
                    // happens in parallel with the splash video instead of cold
                    // at reveal time.
                    browser.WindowState = WindowState.Minimized;
                    browser.ShowInTaskbar = true;
                    browser.Show();

                    StartupVideoWindow.PlayIfEnabled(() =>
                    {
                        var unminimizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                        unminimizeTimer.Tick += (s, e) =>
                        {
                            unminimizeTimer.Stop();

                            if (WindowPlacementService.TryGetCursor(out int placeX, out int placeY))
                                WindowPlacementService.TryPlaceByHeaderCenter(browser, 30.0, placeX, placeY);

                            browser.WindowState = WindowState.Normal;
                            browser.Topmost = true;
                            browser.Activate();
                            browser.Topmost = false;

                            var hwnd = new System.Windows.Interop.WindowInteropHelper(browser).Handle;
                            ForceForeground(hwnd);
                        };
                        unminimizeTimer.Start();
                    });
                }

                if (e.Args.Any(a => a.Equals("--phase0-benchmark", StringComparison.OrdinalIgnoreCase)))
                {
                    int repeats = 10;
                    int dwell = 360;
                    int launchId = 1;
                    foreach (var arg in e.Args)
                    {
                        if (arg.StartsWith("--repeats=", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(arg.Substring("--repeats=".Length), out int r) && r > 0)
                        {
                            repeats = r;
                        }
                        else if (arg.StartsWith("--dwell-seconds=", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(arg.Substring("--dwell-seconds=".Length), out int d) && d >= 0)
                        {
                            dwell = d;
                        }
                        else if (arg.StartsWith("--launch-id=", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(arg.Substring("--launch-id=".Length), out int lid) && lid > 0)
                        {
                            launchId = lid;
                        }
                    }

                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(5000);
                        await PerformanceTelemetryService.RunAutomatedBaselineSuiteAsync(
                            openTabAsync: url => browser.Dispatcher.InvokeAsync(() => browser.CreateNewTab(url, activate: false)).Task,
                            evaluateScriptAsync: async script =>
                            {
                                return await browser.Dispatcher.InvokeAsync(async () =>
                                {
                                    var wv = browser.CurrentBrowser?.MainWebView?.CoreWebView2;
                                    return wv != null ? await wv.ExecuteScriptAsync(script) : "{}";
                                }).Task.Unwrap();
                            },
                            repeatsPerState: repeats,
                            hiddenDwellSeconds: dwell,
                            launchId: launchId,
                            progressCallback: msg => LogService.Write("BENCHMARK", msg)
                        );

                        if (e.Args.Any(a => a.Equals("--auto-exit-after-benchmark", StringComparison.OrdinalIgnoreCase)))
                        {
                            await Task.Delay(1000);
                            await browser.Dispatcher.InvokeAsync(() => Application.Current.Shutdown());
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "Failed to launch MainWindow");
                string detail = "";
                var inner = ex.InnerException;
                while (inner != null)
                {
                    detail += $"\n\nDetails: {inner.Message}";
                    inner = inner.InnerException;
                }
                MessageBox.Show("Could not launch Browser.\n" + ex.Message + detail + "\n\nAt: " + (ex.StackTrace ?? "").Split('\n')[0].Trim());
                Shutdown();
            }
        }
    }

    private async void RunStandby(StartupEventArgs e)
    {
        int parentPid = 0;
        foreach (var a in e.Args)
        {
            if (a.StartsWith("--parent-pid=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(a.Substring("--parent-pid=".Length), out var p))
                parentPid = p;
        }

        var claim = parentPid > 0 ? WebAppJournalService.TryClaimStandby(parentPid) : null;
        if (claim == null)
        {
            LogService.Write("BOOT", $"Standby not needed or already running (parent {parentPid}).");
            Shutdown();
            return;
        }

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        LogService.Write("BOOT", $"Mode: Web App standby watcher (parent {parentPid}).");

        try
        {
            System.Diagnostics.Process? parent = null;
            try { parent = System.Diagnostics.Process.GetProcessById(parentPid); }
            catch { }

            if (parent != null)
            {
                using var exitCts = new System.Threading.CancellationTokenSource();
                var waitExitTask = parent.WaitForExitAsync(exitCts.Token);
                while (!waitExitTask.IsCompleted)
                {
                    var completed = await System.Threading.Tasks.Task.WhenAny(
                        waitExitTask,
                        System.Threading.Tasks.Task.Delay(1500));
                    if (completed == waitExitTask) break;

                    if (!WebAppJournalService.JournalExists(parentPid))
                    {
                        exitCts.Cancel();
                        LogService.Write("BOOT", "Standby: parent has no Web Apps left. Watcher exiting.");
                        GC.KeepAlive(claim);
                        Shutdown();
                        return;
                    }
                }
            }
            GC.KeepAlive(claim);

            var entries = WebAppJournalService.Read(parentPid);
            WebAppJournalService.Delete(parentPid);
            if (entries.Count == 0)
            {
                LogService.Write("BOOT", "Standby: parent ended with nothing to restore.");
                Shutdown();
                return;
            }

            LogService.Write("BOOT", $"Standby: parent {parentPid} ended unexpectedly. Restoring {entries.Count} Web App window(s).");

            if (WebAppHostService.IsHostRunning())
            {
                foreach (var entry in entries)
                    WebAppHostService.TrySendToHost(entry.Id);
                LogService.Write("BOOT", "Standby: another Web App host is running. Forwarded the Web Apps to it.");
                Shutdown();
                return;
            }

            bool isHost = WebAppHostService.TryBecomeHost();
            for (int i = 0; !isHost && i < 10; i++)
            {
                await System.Threading.Tasks.Task.Delay(200);
                if (WebAppHostService.IsHostRunning())
                {
                    foreach (var entry in entries)
                        WebAppHostService.TrySendToHost(entry.Id);
                    LogService.Write("BOOT", "Standby: another host took over. Forwarded the Web Apps to it.");
                    Shutdown();
                    return;
                }
                isHost = WebAppHostService.TryBecomeHost();
            }

            if (!isHost)
            {
                LogService.Write("BOOT", "Standby: could not become the host. Giving up.");
                Shutdown();
                return;
            }

            foreach (var entry in entries) entry.Generation++;
            entries.RemoveAll(x => x.Generation >= 3);
            if (entries.Count == 0)
            {
                LogService.Write("BOOT", "Standby: restore loop guard reached. Nothing restored.");
                Shutdown();
                return;
            }

            try { SettingsService.Load(); }
            catch (Exception ex) { LogService.RecordCrash(ex, "Standby Settings Load"); }

            try { ThemeService.ApplyTheme(SettingsService.Current.Theme); }
            catch (Exception ex) { LogService.RecordCrash(ex, "Standby ApplyTheme"); }

            _ = HorizonEnvironment.InitializeAsync();

            int opened = WebAppHostService.RestoreHost(entries);
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            if (opened == 0) Shutdown();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "RunStandby");
            Shutdown();
        }
    }

    private static bool _mainServicesStarted;
    private static bool _isBrowserProcess;

    private static void ApplyBrowserWindowIdentity(Window window)
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            if (hwnd == IntPtr.Zero) return;

            string exe = Environment.ProcessPath ?? "";
            bool a = WindowPropertyStore.SetString(hwnd, WindowPropertyStore.PidRelaunchCommand, "\"" + exe + "\"");
            bool b = WindowPropertyStore.SetString(hwnd, WindowPropertyStore.PidRelaunchIconResource, exe + ",0");
            bool c = WindowPropertyStore.SetString(hwnd, WindowPropertyStore.PidRelaunchDisplayName, "Horizon Browser");
            bool d = WindowPropertyStore.SetString(hwnd, WindowPropertyStore.PidAppUserModelId, "Horizon.Stealth.Browser" + ConfigService.InstanceSuffix);
            LogService.Write("BOOT", $"Browser window identity set in host process. relaunch={a} icon={b} name={c} id={d}");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "ApplyBrowserWindowIdentity");
        }
    }

    private void ShowNewMainWindow(string? startUrl)
    {
        try
        {
            if (!_mainServicesStarted)
            {
                _mainServicesStarted = true;
                GeoIpService.KickOffBackgroundRefresh();
                VpnThroughputHistoryService.Start();
            }

            var browser = new MainWindow(startUrl, false);
            if (!_isBrowserProcess) ApplyBrowserWindowIdentity(browser);
            browser.Show();
            if (browser.WindowState == WindowState.Minimized) browser.WindowState = WindowState.Normal;
            browser.Activate();
            LogService.Write("BOOT", "Main window created in the running process.");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "ShowNewMainWindow");
            MessageBox.Show("Could not open the main window.\n" + ex.Message, "Horizon", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RunWebAppUninstall(string id)
    {
        try
        {
            var manifest = WebAppService.IsValidId(id) ? WebAppService.Load(id) : null;
            if (manifest == null)
            {
                MessageBox.Show("This Web App is no longer installed.", "Horizon", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var answer = MessageBox.Show(
                "Uninstall '" + manifest.Name + "'?\n\nIts shortcuts and saved files will be deleted.",
                "Horizon",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;

            if (WebAppHostService.TrySendCloseToHost(id) || BackgroundKeepAliveService.TryActivateExistingInstance("CLOSEWEBAPP:" + id))
                System.Threading.Thread.Sleep(800);

            var errors = new List<string>();
            if (!WebAppService.Uninstall(id, errors))
                MessageBox.Show("Uninstall incomplete: " + string.Join("; ", errors), "Horizon", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "App.RunWebAppUninstall");
        }
        finally
        {
            Shutdown();
        }
    }

    private void LaunchWebApp(StartupEventArgs e, string webAppId)
    {
        try
        {
            var manifest = WebAppService.Load(webAppId);
            if (manifest == null)
            {
                LogService.Write("BOOT", $"WebApp manifest not found or invalid: {webAppId}");
                MessageBox.Show("This Web App is no longer installed.", "Horizon Web App", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }

            WebAppHostService.AllowForeground();

            bool routed = WebAppHostService.TrySendToHost(webAppId);
            bool isHost = false;
            if (!routed)
            {
                isHost = WebAppHostService.TryBecomeHost();
                for (int i = 0; !routed && !isHost && i < 25; i++)
                {
                    System.Threading.Thread.Sleep(200);
                    routed = WebAppHostService.TrySendToHost(webAppId);
                    if (!routed) isHost = WebAppHostService.TryBecomeHost();
                }
            }

            if (routed)
            {
                LogService.Write("BOOT", $"WebApp {webAppId} routed to the running Web App host.");
                Shutdown();
                return;
            }

            if (!isHost)
            {
                LogService.Write("BOOT", $"WebApp {webAppId} could not be routed or hosted.");
                LogService.Write("BOOT", "Host diagnostics: " + WebAppHostService.DescribeHostState());
                var openLog = MessageBox.Show("Could not start the Web App host.\n\nLog:\n" + LogService.CurrentLogPath + "\n\nOpen the log folder?", "Horizon Web App", MessageBoxButton.YesNo, MessageBoxImage.Error);
                if (openLog == MessageBoxResult.Yes)
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + LogService.CurrentLogPath + "\"") { UseShellExecute = true }); }
                    catch { }
                }
                Shutdown();
                return;
            }

            LogService.Write("BOOT", "Mode: Web App Host");
            base.OnStartup(e);

            try { SettingsService.Load(); }
            catch (Exception ex) { LogService.RecordCrash(ex, "WebAppHost Settings Load"); }

            try { ThemeService.ApplyTheme(SettingsService.Current.Theme); }
            catch (Exception ex) { LogService.RecordCrash(ex, "WebAppHost ApplyTheme"); }

            _ = HorizonEnvironment.InitializeAsync();
            WebAppHostService.StartHost(manifest);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "LaunchWebApp");
            MessageBox.Show("Could not launch the Web App.\n" + ex.Message, "Horizon Web App", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private void RunStandaloneSelfRepair(StartupEventArgs e, string payloadPath, int attemptNumber)
    {
        try
        {
            base.OnStartup(e);
            ConfigService.Initialize(e.Args, allowPrompt: false);
            CrashReportPayload? payload = null;
            if (!string.IsNullOrWhiteSpace(payloadPath) && System.IO.File.Exists(payloadPath))
            {
                string json = System.IO.File.ReadAllText(payloadPath, System.Text.Encoding.UTF8);
                payload = System.Text.Json.JsonSerializer.Deserialize<CrashReportPayload>(json);
            }
            payload ??= new CrashReportPayload
            {
                TimestampUtc = DateTime.UtcNow.ToString("o"),
                BrowserVersion = "2.8.0",
                UpdateChannel = "release",
                ReleaseBuildId = BuildIdentityService.GetReleaseBuildId(),
                ExceptionType = "UnhandledException"
            };

            var win = new SelfRepairOverlayWindow(payload, payloadPath, attemptNumber);
            MainWindow = win;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            win.Show();
        }
        catch
        {
            Shutdown();
        }
    }

    private async void RunBackgroundCrashReproProbe(StartupEventArgs e, string payloadPath, string outputTracePath)
    {
        try
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ConfigService.Initialize(e.Args, allowPrompt: false);
            LogService.Initialize();

            string tracePath = string.IsNullOrWhiteSpace(outputTracePath)
                ? System.IO.Path.Combine(ConfigService.LogsRoot, $"repro_debug_{DateTime.Now:yyyyMMdd_HHmmss}.log")
                : outputTracePath;

            await DebugModeService.RunCrashReproProbeAsync(payloadPath, tracePath);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "RunBackgroundCrashReproProbe");
        }
        finally
        {
            Shutdown();
        }
    }

    private void RunStandaloneCrashReporter(StartupEventArgs e, string payloadPath)
    {
        try
        {
            base.OnStartup(e);
            CrashReportPayload? payload = null;
            if (!string.IsNullOrWhiteSpace(payloadPath) && System.IO.File.Exists(payloadPath))
            {
                string json = System.IO.File.ReadAllText(payloadPath, System.Text.Encoding.UTF8);
                payload = System.Text.Json.JsonSerializer.Deserialize<CrashReportPayload>(json);
            }

            payload ??= new CrashReportPayload
            {
                TimestampUtc = DateTime.UtcNow.ToString("o"),
                CrashSource = "Unknown",
                BrowserVersion = "2.8.0",
                UpdateChannel = "release",
                ReleaseBuildId = BuildIdentityService.GetReleaseBuildId(),
                ExceptionType = "UnhandledException",
                ExceptionMessage = "Crash payload could not be read."
            };

            var win = new CrashFeedbackWindow(payload, payloadPath);
            MainWindow = win;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            win.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Horizon Browser crashed and the standalone Crash Reporter could not start:\n\n{ex.Message}",
                "Horizon Crash Reporter",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogService.RecordCrash(e.Exception, "UI Dispatcher");
        e.Handled = true;
        WebAppJournalService.CrashShutdown = true;
        ShowCrashDialog(e.Exception, "UI Dispatcher");
        Shutdown();
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            LogService.RecordCrash(ex, "AppDomain (Critical)");
            if (e.IsTerminating)
                ShowCrashDialog(ex, "AppDomain (Fatal)");
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogService.RecordCrash(e.Exception, "Background Task");
        e.SetObserved();
    }

    private void ShowCrashDialog(Exception ex, string source = "UI Dispatcher")
    {
        if (!_isCrashReporterProcess && System.Threading.Interlocked.Exchange(ref _crashReporterLaunched, 1) == 0)
        {
            // Unified crash workflow: Attempt 1 & 2 run Self-Repair; Attempt 3+ escalates to Crash Feedback + Background Debug Mode
            if (SelfRepairService.HandleCrash(ex, source))
                return;
        }

        MessageBox.Show(
            $"A critical error occurred.\n\nError: {ex.Message}\n\nCheck the 'logs' folder for the Crash Tape.",
            "Horizon Black Box",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    public static void Restart()
    {
        try
        {
            Controls.BrowserView.SaveSessionBeforeRestart?.Invoke();
        }
        catch { }

        try
        {
            string? exe = Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exe))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "App.Restart");
        }

        Current?.Dispatcher.Invoke(() => Current.Shutdown());
    }
}