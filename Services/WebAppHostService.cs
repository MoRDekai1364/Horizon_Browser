using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Horizon.Stealth.Views;

namespace Horizon.Stealth.Services;

public sealed class WebAppJournalEntry
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
    public double ScrollX { get; set; }
    public double ScrollY { get; set; }
    public double MediaTime { get; set; }
    public int Generation { get; set; }
    public string SavedUtc { get; set; } = "";
}

public static class WebAppJournalService
{
    private const string LogTag = "WEBAPP";
    private const int TickMs = 5000;
    private const int SnapshotEvery = 12;
    private const int WatcherCheckEvery = 3;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly Dictionary<string, WebAppJournalEntry> Last = new(StringComparer.OrdinalIgnoreCase);

    private static System.Windows.Threading.DispatcherTimer? _timer;
    private static Func<IReadOnlyList<WebAppWindow>>? _provider;
    private static bool _busy;
    private static bool _exitHooked;
    private static int _tick;

    public static bool CrashShutdown { get; set; }

    public static string JournalDir => Path.Combine(WebAppService.RootDir, "_journal");

    private static string PathFor(int pid) => Path.Combine(JournalDir, pid + ".json");

    private static string OwnPath => PathFor(Environment.ProcessId);

    private static string StandbyMutexName(int pid) => @"Local\Horizon.Stealth.WebAppStandby." + pid;

    public static void EnsureRunning(Func<IReadOnlyList<WebAppWindow>> provider)
    {
        _provider = provider;
        CleanupStale();

        if (!_exitHooked && Application.Current != null)
        {
            _exitHooked = true;
            Application.Current.Exit += (_, _) => OnAppExit();
        }

        if (_timer == null)
        {
            _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TickMs) };
            _timer.Tick += OnTick;
        }
        if (!_timer.IsEnabled) _timer.Start();

        EnsureWatcher();
    }

    public static void NotifyWindowClosed(string id, int remaining)
    {
        if (CrashShutdown) return;
        Last.Remove(id);
        if (remaining == 0)
        {
            DeleteOwn();
            return;
        }
        WriteOwn();
    }

    private static async void OnTick(object? sender, EventArgs e)
    {
        if (_busy || CrashShutdown) return;
        _busy = true;
        try
        {
            var windows = _provider?.Invoke() ?? new List<WebAppWindow>();
            if (windows.Count == 0)
            {
                _timer?.Stop();
                Last.Clear();
                DeleteOwn();
                return;
            }

            _tick++;
            bool snapshot = _tick % SnapshotEvery == 0;

            foreach (var w in windows)
            {
                var entry = await w.CaptureStateAsync(snapshot);
                if (entry != null) Last[entry.Id] = entry;
            }

            if (CrashShutdown) return;
            WriteOwn();
            if (_tick % WatcherCheckEvery == 0) EnsureWatcher();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppJournalService.OnTick");
        }
        finally
        {
            _busy = false;
        }
    }

    private static void WriteOwn()
    {
        try
        {
            Directory.CreateDirectory(JournalDir);
            string path = OwnPath;
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Last.Values.ToList(), JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppJournalService.WriteOwn");
        }
    }

    private static void DeleteOwn()
    {
        try { File.Delete(OwnPath); }
        catch { }
    }

    private static void OnAppExit()
    {
        _timer?.Stop();
        if (CrashShutdown)
        {
            LogService.Write(LogTag, "Crash shutdown. Journal kept for the standby watcher.");
            return;
        }
        DeleteOwn();
    }

    private static void EnsureWatcher()
    {
        try
        {
            int pid = Environment.ProcessId;
            if (Mutex.TryOpenExisting(StandbyMutexName(pid), out var existing))
            {
                existing.Dispose();
                return;
            }

            string exe = WebAppHostService.ResolveWebAppRuntimeExe();
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;
            if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase)) return;

            var psi = new ProcessStartInfo("cmd.exe", $"/c start \"\" \"{exe}\" --webapp-standby --parent-pid={pid}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi)?.Dispose();
            LogService.Write(LogTag, $"Standby watcher requested for pid {pid}.");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppJournalService.EnsureWatcher");
        }
    }

    public static Mutex? TryClaimStandby(int parentPid)
    {
        try
        {
            var m = new Mutex(true, StandbyMutexName(parentPid), out bool created);
            if (!created)
            {
                m.Dispose();
                return null;
            }
            return m;
        }
        catch
        {
            return null;
        }
    }

    private static void CleanupStale()
    {
        try
        {
            if (!Directory.Exists(JournalDir)) return;
            foreach (var file in Directory.GetFiles(JournalDir, "*.json"))
            {
                if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out int pid)) continue;
                if (pid == Environment.ProcessId) continue;
                if (File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddHours(-1)) continue;

                bool alive = false;
                try
                {
                    using var p = Process.GetProcessById(pid);
                    alive = !p.HasExited;
                }
                catch
                {
                }
                if (!alive) File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppJournalService.CleanupStale");
        }
    }

    public static bool JournalExists(int pid) => File.Exists(PathFor(pid));

    public static List<WebAppJournalEntry> Read(int pid)
    {
        try
        {
            string path = PathFor(pid);
            if (!File.Exists(path)) return new List<WebAppJournalEntry>();
            var list = JsonSerializer.Deserialize<List<WebAppJournalEntry>>(File.ReadAllText(path, Encoding.UTF8))
                       ?? new List<WebAppJournalEntry>();
            list.RemoveAll(x => !WebAppService.IsValidId(x.Id));
            return list;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppJournalService.Read");
            return new List<WebAppJournalEntry>();
        }
    }

    public static void Delete(int pid)
    {
        try { File.Delete(PathFor(pid)); }
        catch { }
    }
}

public static class WebAppHostService
{
    private const string LogTag = "WEBAPP";
    private static string MutexName => ConfigService.IsDevMode
        ? @"Local\Horizon.Stealth.WebAppHost.Dev." + new string(ConfigService.ProfileName.Where(char.IsLetterOrDigit).ToArray())
        : @"Local\Horizon.Stealth.WebAppHost." + InstallTag;

    private static string HostPipeName => ConfigService.IsDevMode
        ? $"HorizonWebAppHost_Dev_{ConfigService.ProfileName}_v1"
        : $"HorizonWebAppHost_{InstallTag}_v1";

    private static string InstallTag
    {
        get
        {
            try
            {
                string dir = Path.GetFullPath(ConfigService.SourceDir).TrimEnd('\\', '/').ToLowerInvariant();
                byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(dir));
                return Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
            }
            catch { return "default"; }
        }
    }

    private static readonly Dictionary<string, (WebAppManifest Manifest, WebAppWindow Window)> Windows =
        new(StringComparer.OrdinalIgnoreCase);

    private static Mutex? _mutex;
    private static CancellationTokenSource? _hostPipeCts;

    public static bool IsHostProcess { get; private set; }

    public static int OpenWindowCount => Windows.Count;

    public static IReadOnlyList<(string Id, string Name)> GetOpenApps()
        => Windows.Values.Select(v => (Id: v.Manifest.Id, Name: v.Manifest.Name)).ToList();

    public static bool ActivateById(string id)
    {
        if (!Windows.TryGetValue(id, out var entry)) return false;
        ActivateWindow(entry.Window);
        return true;
    }

    public static async System.Threading.Tasks.Task<bool> RestartByIdAsync(string id)
    {
        var app = Application.Current;
        if (app == null || !app.Dispatcher.CheckAccess()) return false;
        if (!Windows.TryGetValue(id, out var entry)) return false;

        var old = entry.Window;
        var manifest = WebAppService.Load(id) ?? entry.Manifest;
        var state = await old.CaptureStateAsync(false);
        if (!Windows.TryGetValue(id, out var current) || !ReferenceEquals(current.Window, old)) return false;

        try
        {
            var window = new WebAppWindow(manifest, state);
            Windows[id] = (manifest, window);
            window.Closed += (s, _) => OnWindowClosed(id, (Window)s!);
            window.Show();
            ActivateWindow(window);
            old.Close();
            LogService.Write(LogTag, "Restarted window: " + id);
            return true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppHostService.RestartByIdAsync");
            Windows[id] = entry;
            return false;
        }
    }

    public static void CloseById(string id)
    {
        if (!IsHostProcess)
        {
            TrySendCloseToHost(id);
            return;
        }

        var app = Application.Current;
        if (app == null) return;

        app.Dispatcher.Invoke(() =>
        {
            if (Windows.TryGetValue(id, out var entry)) entry.Window.Close();
        });
    }

    public static void AllowForeground()
    {
        try { AllowSetForegroundWindow(-1); }
        catch { }
    }

    private static bool TrySendCommandToHost(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", HostPipeName, PipeDirection.Out);
            client.Connect(250);
            using var w = new StreamWriter(client) { AutoFlush = true };
            w.WriteLine(command);
            return true;
        }
        catch { return false; }
    }

    public static bool TrySendToHost(string id)
    {
        AllowForeground();
        return TrySendCommandToHost("OPENWEBAPP:" + id);
    }

    public static bool TrySendCloseToHost(string id)
    {
        return TrySendCommandToHost("CLOSEWEBAPP:" + id);
    }

    public static bool IsHostRunning() => TrySendCommandToHost("PING");

    public static string DescribeHostState()
    {
        var sb = new StringBuilder();
        try
        {
            sb.Append("pipe=").Append(HostPipeName);
            sb.Append(" devMode=").Append(ConfigService.IsDevMode);
            bool mutexExists = false;
            try
            {
                if (Mutex.TryOpenExisting(MutexName, out var existing))
                {
                    mutexExists = true;
                    existing.Dispose();
                }
            }
            catch (Exception ex) { sb.Append(" mutexProbeError=").Append(ex.GetType().Name); }
            sb.Append(" hostMutexExists=").Append(mutexExists);
            sb.Append(" pingOk=").Append(IsHostRunning());
            sb.Append(" self=").Append(Environment.ProcessPath);
            string selfName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
            foreach (var p in Process.GetProcessesByName(selfName))
            {
                using (p)
                {
                    if (p.Id == Environment.ProcessId) continue;
                    string title = "";
                    string path = "";
                    bool responding = false;
                    try { title = p.MainWindowTitle; } catch { }
                    try { responding = p.Responding; } catch { }
                    try { path = p.MainModule?.FileName ?? ""; } catch { }
                    sb.Append(Environment.NewLine).Append("  other pid=").Append(p.Id)
                      .Append(" responding=").Append(responding)
                      .Append(" title='").Append(title).Append("' path=").Append(path);
                }
            }
        }
        catch (Exception ex)
        {
            sb.Append(" describeFailed=").Append(ex.Message);
        }
        return sb.ToString();
    }
    

    public static string ResolveWebAppRuntimeExe()
    {
        string currentExe = Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe)) return currentExe;
        if (string.Equals(Path.GetFileNameWithoutExtension(currentExe), "dotnet", StringComparison.OrdinalIgnoreCase))
            return currentExe;

        // If already running from a staged WebAppRuntime folder, reuse it directly
        if (currentExe.Contains(@"\Horizon_Browser\WebAppRuntime\", StringComparison.OrdinalIgnoreCase))
            return currentExe;

        try
        {
            string sourceDir = Path.GetDirectoryName(currentExe) ?? "";
            if (string.IsNullOrEmpty(sourceDir) || !Directory.Exists(sourceDir))
                return currentExe;

            var exeInfo = new FileInfo(currentExe);
            var dllInfo = new FileInfo(Path.ChangeExtension(currentExe, ".dll"));
            string stamp = $"{exeInfo.LastWriteTimeUtc.Ticks}_{exeInfo.Length}_{(dllInfo.Exists ? dllInfo.LastWriteTimeUtc.Ticks : 0)}";
            string runtimeRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Horizon_Browser",
                "WebAppRuntime");
            stamp += "_" + InstallTag;
            string stampDir = Path.Combine(runtimeRoot, stamp);
            string targetExe = Path.Combine(stampDir, Path.GetFileName(currentExe));
            string readyMarker = Path.Combine(stampDir, ".ready");

            if (File.Exists(targetExe) && File.Exists(readyMarker))
            {
                PruneOldRuntimeDirs(runtimeRoot, stamp);
                return targetExe;
            }

            using var stageMutex = new Mutex(false, @"Local\Horizon.WebAppRuntime.Stage");
            bool acquired = false;
            try
            {
                try { acquired = stageMutex.WaitOne(10000); }
                catch (AbandonedMutexException) { acquired = true; }

                if (File.Exists(targetExe) && File.Exists(readyMarker))
                {
                    PruneOldRuntimeDirs(runtimeRoot, stamp);
                    return targetExe;
                }

                Directory.CreateDirectory(stampDir);

                // Stage Horizon.Browser.exe
                File.Copy(currentExe, targetExe, overwrite: true);

                // Stage top-level runtime *.dll and *.json files (skipping user data/logs/cache)
                foreach (string file in Directory.EnumerateFiles(sourceDir, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    File.Copy(file, Path.Combine(stampDir, Path.GetFileName(file)), overwrite: true);
                }
                foreach (string file in Directory.EnumerateFiles(sourceDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    string fileName = Path.GetFileName(file);
                    if (fileName.Equals("settings.json", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("bookmarks.json", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("cookies.json", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("config.json", StringComparison.OrdinalIgnoreCase))
                        continue;
                    File.Copy(file, Path.Combine(stampDir, fileName), overwrite: true);
                }

                // Stage update.txt and version.txt if present
                foreach (string metaFile in new[] { "update.txt", "version.txt" })
                {
                    string srcMeta = Path.Combine(sourceDir, metaFile);
                    if (File.Exists(srcMeta))
                        File.Copy(srcMeta, Path.Combine(stampDir, metaFile), overwrite: true);
                }

                // Stage runtimes\ directory if present
                string srcRuntimes = Path.Combine(sourceDir, "runtimes");
                if (Directory.Exists(srcRuntimes))
                {
                    CopyDirectoryRecursive(srcRuntimes, Path.Combine(stampDir, "runtimes"));
                }

                File.WriteAllText(Path.Combine(stampDir, "origin.txt"), ConfigService.SourceDir, Encoding.UTF8);
                File.WriteAllText(readyMarker, stamp, Encoding.UTF8);
                PruneOldRuntimeDirs(runtimeRoot, stamp);
                return targetExe;
            }
            finally
            {
                if (acquired)
                {
                    try { stageMutex.ReleaseMutex(); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppHostService.ResolveWebAppRuntimeExe");
            return currentExe;
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (string subDir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            CopyDirectoryRecursive(subDir, Path.Combine(destDir, Path.GetFileName(subDir)));
        }
    }

    private static void PruneOldRuntimeDirs(string runtimeRoot, string currentStamp)
    {
        try
        {
            if (!Directory.Exists(runtimeRoot)) return;
            foreach (string dir in Directory.EnumerateDirectories(runtimeRoot))
            {
                string name = Path.GetFileName(dir);
                if (string.Equals(name, currentStamp, StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Split('_').Length == 4 && !name.EndsWith(InstallTag, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // Best-effort: skip folders still locked by running WebApps
                }
            }
        }
        catch { }
    }

    private static void SpawnHostProcess(string webAppId)
    {
        try
        {
            string exe = ResolveWebAppRuntimeExe();
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;
            if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase)) return;

            var sb = new StringBuilder();
            sb.Append("--webapp-id=\"").Append(webAppId).Append('"');

            if (ConfigService.IsDevMode)
            {
                foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
                {
                    if (arg.Equals("--dev", StringComparison.OrdinalIgnoreCase) ||
                        arg.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.Append(' ').Append(arg.Contains(' ') ? $"\"{arg}\"" : arg);
                    }
                }
            }

            Process.Start(new ProcessStartInfo(exe, sb.ToString()) { UseShellExecute = false })?.Dispose();
            LogService.Write(LogTag, $"Spawned independent WebApp host process for {webAppId}.");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppHostService.SpawnHostProcess");
        }
    }

    private static void StartHostPipeServer()
    {
        if (_hostPipeCts is { IsCancellationRequested: false }) return;

        _hostPipeCts = new CancellationTokenSource();
        var token = _hostPipeCts.Token;

        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        HostPipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    var cmd = await reader.ReadLineAsync(token);
                    if (string.IsNullOrEmpty(cmd) || cmd == "PING") continue;

                    if (cmd.StartsWith("OPENWEBAPP:", StringComparison.Ordinal))
                    {
                        var webAppId = cmd.Substring("OPENWEBAPP:".Length).Trim();
                        if (WebAppService.IsValidId(webAppId))
                        {
                            Application.Current?.Dispatcher.Invoke(() =>
                            {
                                var m = WebAppService.Load(webAppId);
                                if (m != null) OpenOrActivate(m);
                            });
                        }
                    }
                    else if (cmd.StartsWith("OPENWEBAPPURL:", StringComparison.Ordinal))
                    {
                        string payload = cmd.Substring("OPENWEBAPPURL:".Length);
                        int sep = payload.IndexOf('|');
                        if (sep > 0)
                        {
                            string urlId = payload.Substring(0, sep).Trim();
                            string urlTarget = payload.Substring(sep + 1).Trim();
                            if (WebAppService.IsValidId(urlId) &&
                                Uri.TryCreate(urlTarget, UriKind.Absolute, out var urlUri) &&
                                (urlUri.Scheme == Uri.UriSchemeHttp || urlUri.Scheme == Uri.UriSchemeHttps))
                            {
                                Application.Current?.Dispatcher.Invoke(() =>
                                {
                                    var urlManifest = WebAppService.Load(urlId);
                                    if (urlManifest != null) OpenAtUrl(urlManifest, urlTarget);
                                });
                            }
                        }
                    }
                    else if (cmd.StartsWith("CLOSEWEBAPP:", StringComparison.Ordinal))
                    {
                        var closeId = cmd.Substring("CLOSEWEBAPP:".Length).Trim();
                        if (WebAppService.IsValidId(closeId))
                        {
                            CloseById(closeId);
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { /* pipe reset — recreate on next loop */ }
            }
        }, token);
    }

    private static void StopHostPipeServer()
    {
        _hostPipeCts?.Cancel();
        _hostPipeCts = null;
    }

    public static bool TryBecomeHost()
    {
        try
        {
            if (_mutex != null) return true;
            var m = new Mutex(true, MutexName, out bool created);
            if (!created)
            {
                m.Dispose();
                return false;
            }
            _mutex = m;
            return true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppHostService.TryBecomeHost");
            return false;
        }
    }

    public static void StartHost(WebAppManifest first)
    {
        IsHostProcess = true;
        StartHostPipeServer();

        if (Application.Current != null)
            Application.Current.Exit += (_, _) =>
            {
                StopHostPipeServer();
                ReleaseHostMutex();
            };

        LogService.Write(LogTag, "Host started. First app: " + first.Id);
        OpenOrActivate(first);
    }

    public static int RestoreHost(IReadOnlyList<WebAppJournalEntry> entries)
    {
        IsHostProcess = true;
        StartHostPipeServer();

        if (Application.Current != null)
            Application.Current.Exit += (_, _) =>
            {
                StopHostPipeServer();
                ReleaseHostMutex();
            };

        int opened = 0;
        foreach (var entry in entries)
        {
            var m = WebAppService.Load(entry.Id);
            if (m == null)
            {
                LogService.Write(LogTag, "Restore skipped, manifest missing: " + entry.Id);
                continue;
            }
            OpenOrActivate(m, entry);
            opened++;
        }

        LogService.Write(LogTag, $"Restore host started. Restored {opened} of {entries.Count} window(s).");
        return opened;
    }

    public static void OpenOrActivate(WebAppManifest manifest, WebAppJournalEntry? restore = null)
    {
        if (!IsHostProcess)
        {
            AllowForeground();
            if (!TrySendToHost(manifest.Id))
                SpawnHostProcess(manifest.Id);
            return;
        }

        var app = Application.Current;
        if (app == null) return;

        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => OpenOrActivate(manifest, restore)));
            return;
        }

        try
        {
            if (Windows.TryGetValue(manifest.Id, out var existing))
            {
                ActivateWindow(existing.Window);
                LogService.Write(LogTag, "Activated existing window: " + manifest.Id);
                return;
            }

            var window = new WebAppWindow(manifest, restore);
            Windows[manifest.Id] = (manifest, window);
            window.Closed += (s, _) => OnWindowClosed(manifest.Id, (Window)s!);
            window.Show();
            ActivateWindow(window);
            WebAppJournalService.EnsureRunning(() => Windows.Values.Select(v => v.Window).ToList());
            LogService.Write(LogTag, $"Opened window: {manifest.Id}. Open windows: {Windows.Count}. Host={IsHostProcess}");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "WebAppHostService.OpenOrActivate");
            Windows.Remove(manifest.Id);
            if (Windows.Count == 0 && !BackgroundKeepAliveService.HasLiveMainWindow) app.Shutdown();
        }
    }



    public static void OpenAtUrl(WebAppManifest manifest, string url)
    {
        var app = Application.Current;
        if (app == null) return;

        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => OpenAtUrl(manifest, url)));
            return;
        }

        OpenOrActivate(manifest);
        if (Windows.TryGetValue(manifest.Id, out var entry)) entry.Window.NavigateToUrl(url);
    }

    public static void OpenAtUrlFromAnyProcess(WebAppManifest manifest, string url)
    {
        if (IsHostProcess)
        {
            OpenAtUrl(manifest, url);
            return;
        }

        AllowForeground();
        string command = "OPENWEBAPPURL:" + manifest.Id + "|" + url;
        if (TrySendCommandToHost(command)) return;

        SpawnHostProcess(manifest.Id);
        Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 50; attempt++)
            {
                await Task.Delay(300);
                if (TrySendCommandToHost(command)) return;
            }
        });
    }

    private static void ActivateWindow(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
        if (!window.Topmost)
        {
            window.Topmost = true;
            window.Topmost = false;
        }
        window.Focus();
    }

    private static void OnWindowClosed(string id, Window closed)
    {
        if (Windows.TryGetValue(id, out var current) && !ReferenceEquals(current.Window, closed)) return;
        OnWindowClosed(id);
    }

    private static void OnWindowClosed(string id)
    {
        Windows.Remove(id);
        WebAppJournalService.NotifyWindowClosed(id, Windows.Count);
        LogService.Write(LogTag, $"Window closed: {id}. Open windows: {Windows.Count}");

        if (Windows.Count == 0 && !BackgroundKeepAliveService.HasLiveMainWindow)
        {
            LogService.Write(LogTag, "No main window and no Web App windows left. Exiting.");
            Application.Current?.Shutdown();
        }
    }

    private static void ReleaseHostMutex()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        _mutex = null;
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);
}