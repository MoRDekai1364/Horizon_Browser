using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Horizon.Stealth.Services;

public static class ConfigService
{
    public static bool IsDevMode { get; private set; }
    public static string ProfileName { get; private set; } = "Default";

    public static string AppRoot { get; } = AppContext.BaseDirectory;
    public static string SourceDir { get; } = ResolveSourceDir();
    public static string InstanceSuffix => IsDevMode ? "." + ProfileName : "";
    public const string SharedFolderName = "Horizon_Browser";
    private const string PrimaryInstallDir = @"D:\Program Files\Horizon_Browser_Official_Release";
    public static bool IsPrimaryInstall { get; private set; }
    public static string DataFolderName { get; private set; } = SharedFolderName;
    public static string DataFolderNote { get; private set; } = "";
    private static string DataFoldersFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Horizon_DataFolders.txt");

    public static string KnownInstallationsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Horizon_Installations.txt");

    private static string ResolveSourceDir()
    {
        string baseDir = AppContext.BaseDirectory;
        try
        {
            string origin = Path.Combine(baseDir, "origin.txt");
            if (baseDir.Contains(@"\Horizon_Browser\WebAppRuntime\", StringComparison.OrdinalIgnoreCase) && File.Exists(origin))
                return File.ReadAllText(origin).Trim();
        }
        catch { }
        return baseDir;
    }

    private static bool IsTestCopy(string dir)
    {
        if (File.Exists(Path.Combine(dir, "portable-test.txt"))) return true;
        for (var current = new DirectoryInfo(dir); current != null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "Horizon.Browser.csproj"))) return true;
        }
        return false;
    }

    private static void RememberInstallation()
    {
        try
        {
            string dir = SourceDir.TrimEnd('\\', '/');
            var lines = File.Exists(KnownInstallationsFile)
                ? File.ReadAllLines(KnownInstallationsFile).Where(l => !l.StartsWith(dir + "|", StringComparison.OrdinalIgnoreCase)).ToList()
                : new System.Collections.Generic.List<string>();
            lines.Add(dir + "|" + Path.GetFileName(DataRoot));
            File.WriteAllLines(KnownInstallationsFile, lines);
        }
        catch { }
    }
    public static string DataRoot { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Horizon_Browser");
    public static string LogsRoot { get; private set; } = Path.Combine(DataRoot, "logs");
    public static string UserDataRoot { get; private set; } = Path.Combine(DataRoot, "HorizonData");
    public static string ExtensionsRoot { get; private set; } = Path.Combine(DataRoot, "Extensions");
    
    public static string UBlockPath => Path.Combine(ExtensionsRoot, "uBlockOrigin");
    public static string SponsorBlockPath => Path.Combine(ExtensionsRoot, "SponsorBlock");

    public static string DebugLogFile { get; private set; } = Path.Combine(LogsRoot, "debug_startup.log");
    public static string CrashTapeFile => Path.Combine(LogsRoot, "crash_tape.err");

    public static void Initialize(string[]? args = null, bool allowPrompt = true)
    {
        args ??= Environment.GetCommandLineArgs();

        // 1. Explicit command line flags
        bool forceDev = args.Any(a => a.Equals("--dev", StringComparison.OrdinalIgnoreCase) ||
                                      a.Equals("-dev", StringComparison.OrdinalIgnoreCase) ||
                                      a.Equals("--test", StringComparison.OrdinalIgnoreCase) ||
                                      a.Equals("-test", StringComparison.OrdinalIgnoreCase));

        string? customProfile = null;
        foreach (var arg in args)
        {
            if (arg.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
            {
                customProfile = arg.Substring("--profile=".Length).Trim('"', ' ');
                break;
            }
        }

        // 2. Check if running from development / build directories
        string baseDir = SourceDir;
        bool isDebugDir = baseDir.IndexOf(@"\bin\Debug", StringComparison.OrdinalIgnoreCase) >= 0;
        bool isRepoRelease = baseDir.IndexOf(@"\bin\Release", StringComparison.OrdinalIgnoreCase) >= 0 &&
                             (File.Exists(Path.Combine(baseDir, @"..\..\Horizon.Browser.csproj")) ||
                              File.Exists(Path.Combine(baseDir, @"..\..\..\Horizon.Browser.csproj")));

        // 3. Determine if Dev Mode should be active:
        // - Explicit flag (--dev / --test / --profile)
        // - Running from bin\Debug
        // - Running from bin\Release inside repo while main daily driver is already open
        if (forceDev || !string.IsNullOrEmpty(customProfile) || isDebugDir || IsTestCopy(SourceDir))
        {
            IsDevMode = true;
        }
        else if (isRepoRelease && BackgroundKeepAliveService.IsMainInstanceRunning())
        {
            IsDevMode = true;
        }

        string folderName = SharedFolderName;
        if (IsDevMode)
        {
            folderName = !string.IsNullOrEmpty(customProfile)
                ? $"Horizon_Browser_{customProfile}"
                : "Horizon_Browser_Dev";
            ProfileName = customProfile ?? "Dev";
            DataFolderNote = "Dev profile folder: " + folderName;
        }
        else
        {
            folderName = ResolveInstallFolder(allowPrompt);
        }
        DataFolderName = folderName;

        DataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folderName);
        LogsRoot = Path.Combine(DataRoot, "logs");
        UserDataRoot = Path.Combine(DataRoot, "HorizonData");
        ExtensionsRoot = Path.Combine(DataRoot, "Extensions");

        InitializeFileSystem();
        RememberInstallation();
    }

    private static string NormalizeDir(string dir) => Path.GetFullPath(dir).TrimEnd('\\', '/');

    private static string SeparateFolderName()
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(NormalizeDir(SourceDir).ToLowerInvariant()));
        return SharedFolderName + "_" + Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
    }

    private static Dictionary<string, string> ReadDataFolders()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(DataFoldersFile)) return map;
        foreach (string line in File.ReadAllLines(DataFoldersFile))
        {
            var parts = line.Split('|');
            if (parts.Length == 2 && parts[1].StartsWith(SharedFolderName, StringComparison.OrdinalIgnoreCase))
                map[parts[0]] = parts[1];
        }
        return map;
    }

    private static void WriteDataFolder(string dir, string folder)
    {
        var map = ReadDataFolders();
        map[dir] = folder;
        string temp = DataFoldersFile + ".tmp";
        File.WriteAllLines(temp, map.Select(p => p.Key + "|" + p.Value));
        File.Move(temp, DataFoldersFile, true);
    }

    public static bool SetSharedData(bool shared, out string error)
    {
        error = "";
        try
        {
            WriteDataFolder(NormalizeDir(SourceDir), shared ? SharedFolderName : SeparateFolderName());
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string ResolveInstallFolder(bool allowPrompt)
    {
        using var mutex = new System.Threading.Mutex(false, @"Local\Horizon.DataFolder.Choice");
        bool owned = false;
        try
        {
            try { owned = mutex.WaitOne(); }
            catch (System.Threading.AbandonedMutexException) { owned = true; }

            string dir = NormalizeDir(SourceDir);
            var map = ReadDataFolders();
            bool isPrimaryPath = string.Equals(dir, PrimaryInstallDir, StringComparison.OrdinalIgnoreCase);
            bool primaryPresent = File.Exists(Path.Combine(PrimaryInstallDir, "Horizon.Browser.exe"));
            bool claimed = map.Any(p => p.Value == SharedFolderName);
            IsPrimaryInstall = isPrimaryPath;

            if (map.TryGetValue(dir, out string? known))
            {
                IsPrimaryInstall = isPrimaryPath || (!primaryPresent && known == SharedFolderName
                    && map.First(p => p.Value == SharedFolderName).Key.Equals(dir, StringComparison.OrdinalIgnoreCase));
                DataFolderNote = $"Data folder for {dir}: {known}";
                return known;
            }

            if (isPrimaryPath || (!primaryPresent && !claimed))
            {
                IsPrimaryInstall = true;
                WriteDataFolder(dir, SharedFolderName);
                DataFolderNote = $"Primary install {dir} uses {SharedFolderName}";
                return SharedFolderName;
            }

            if (!allowPrompt)
            {
                DataFolderNote = $"No data folder chosen yet for {dir}; helper process uses {SharedFolderName}";
                return SharedFolderName;
            }

            string chosen = PromptForDataFolder();
            WriteDataFolder(dir, chosen);
            DataFolderNote = $"User chose data folder for {dir}: {chosen}";
            return chosen;
        }
        catch (Exception ex)
        {
            DataFolderNote = "Data folder selection failed, using " + SharedFolderName + ": " + ex;
            return SharedFolderName;
        }
        finally
        {
            if (owned) mutex.ReleaseMutex();
        }
    }

    private static string PromptForDataFolder()
    {
        var app = System.Windows.Application.Current;
        var previousMode = app.ShutdownMode;
        app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string separate = SeparateFolderName();
        string? result = null;
        bool busy = false;

        var status = new System.Windows.Controls.TextBlock { Margin = new System.Windows.Thickness(0, 10, 0, 4), TextWrapping = System.Windows.TextWrapping.Wrap };
        var bar = new System.Windows.Controls.ProgressBar { Height = 14, Maximum = 100, Visibility = System.Windows.Visibility.Collapsed };
        var panel = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(18) };
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "This is an additional Horizon installation. Which data should it use?\nClose other Horizon windows before copying.",
            TextWrapping = System.Windows.TextWrapping.Wrap,
            Margin = new System.Windows.Thickness(0, 0, 0, 12)
        });

        var window = new System.Windows.Window
        {
            Title = "Horizon - data folder",
            Width = 440,
            SizeToContent = System.Windows.SizeToContent.Height,
            ResizeMode = System.Windows.ResizeMode.NoResize,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
            Topmost = true,
            Content = panel
        };

        System.Windows.Controls.Button AddButton(string text)
        {
            var button = new System.Windows.Controls.Button { Content = text, Height = 32, Margin = new System.Windows.Thickness(0, 0, 0, 6) };
            panel.Children.Add(button);
            return button;
        }

        var empty = AddButton("Start with an empty profile");
        var copy = AddButton("Copy the current data once");
        var share = AddButton("Share data with the daily driver");
        panel.Children.Add(status);
        panel.Children.Add(bar);

        empty.Click += (_, __) => { result = separate; window.Close(); };
        share.Click += (_, __) => { result = SharedFolderName; window.Close(); };
        copy.Click += async (_, __) =>
        {
            busy = true;
            empty.IsEnabled = copy.IsEnabled = share.IsEnabled = false;
            bar.Visibility = System.Windows.Visibility.Visible;
            string logPath = Path.Combine(Path.GetTempPath(), "horizon_profile_copy.log");
            try
            {
                string target = Path.Combine(local, separate);
                int failed = await System.Threading.Tasks.Task.Run(() => CopyProfile(
                    Path.Combine(local, SharedFolderName), target, logPath,
                    percent => window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        bar.Value = percent;
                        status.Text = "[" + new string('#', percent / 5) + new string('.', 20 - percent / 5) + "] " + percent + "%";
                    }))));
                Directory.CreateDirectory(Path.Combine(target, "logs"));
                File.Copy(logPath, Path.Combine(target, "logs", "horizon_profile_copy.log"), true);
                if (failed > 0 && System.Windows.MessageBox.Show(window,
                        $"{failed} file(s) could not be copied.\nLog: {logPath}\n\nOpen the log?",
                        "Horizon", System.Windows.MessageBoxButton.YesNo) == System.Windows.MessageBoxResult.Yes)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(logPath) { UseShellExecute = true });
                result = separate;
                busy = false;
                window.Close();
            }
            catch (Exception ex)
            {
                busy = false;
                empty.IsEnabled = copy.IsEnabled = share.IsEnabled = true;
                bar.Visibility = System.Windows.Visibility.Collapsed;
                status.Text = "Copy failed: " + ex.Message + "\nLog: " + logPath;
                try { File.AppendAllText(logPath, DateTime.Now + " " + ex + Environment.NewLine); } catch { }
            }
        };
        window.Closing += (_, e) => e.Cancel = busy;

        window.ShowDialog();
        if (result == null) Environment.Exit(0);
        app.MainWindow = null;
        app.ShutdownMode = previousMode;
        return result!;
    }

    private static int CopyProfile(string source, string target, string logPath, Action<int> progress)
    {
        string[] skipped = { "Cache", "Code Cache", "GPUCache", "ShaderCache", "GrShaderCache", "Crashpad", "Service Worker" };
        var files = new List<FileInfo>();
        foreach (string name in new[] { "HorizonData", "Extensions" })
        {
            var root = new DirectoryInfo(Path.Combine(source, name));
            if (!root.Exists) continue;
            files.AddRange(root.EnumerateFiles("*", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(source, f.FullName)
                    .Split(Path.DirectorySeparatorChar)
                    .Any(part => skipped.Contains(part, StringComparer.OrdinalIgnoreCase))));
        }
        var sleepRules = new FileInfo(Path.Combine(source, "sleep_rules.json"));
        if (sleepRules.Exists) files.Add(sleepRules);

        long total = files.Sum(f => f.Length);
        var drive = new DriveInfo(Path.GetPathRoot(target)!);
        if (drive.AvailableFreeSpace < total + 512L * 1024 * 1024)
            throw new IOException($"Not enough free space on {drive.Name}: {total / 1048576} MB needed plus 512 MB reserve.");

        using var log = new StreamWriter(logPath, false) { AutoFlush = true };
        log.WriteLine($"{DateTime.Now} copying {files.Count} files from {source} to {target}");
        long done = 0;
        int failed = 0;
        int last = -1;
        foreach (var file in files)
        {
            string destination = Path.Combine(target, Path.GetRelativePath(source, file.FullName));
            long size = 0;
            try
            {
                size = file.Length;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                file.CopyTo(destination, true);
            }
            catch (Exception ex)
            {
                failed++;
                log.WriteLine($"FAILED {file.FullName}: {ex.Message}");
            }
            done += size;
            int percent = total == 0 ? 100 : (int)Math.Min(100, done * 100 / total);
            if (percent != last)
            {
                last = percent;
                progress(percent);
            }
        }
        log.WriteLine($"{DateTime.Now} finished, {failed} failed");
        return failed;
    }

    public static void InitializeFileSystem()
    {
        Directory.CreateDirectory(LogsRoot);
        Directory.CreateDirectory(UserDataRoot);
        Directory.CreateDirectory(ExtensionsRoot);

        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        DebugLogFile = Path.Combine(LogsRoot, "debug_" + timestamp + ".log");
    }
}
