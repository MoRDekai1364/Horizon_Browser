using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Horizon.Stealth.Core;
using Horizon.Stealth.Services;
using Horizon.Stealth.ViewModels;
using Horizon.Stealth.Views;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;
using System.Linq;
using System;

namespace Horizon.Stealth.Controls;

public partial class BrowserView : UserControl
{
    private string? _pendingUrl = null;
    private bool _processCrashed = false;
    private bool _recoveringBrowserProcess = false;
    public bool IsProcessCrashed => _processCrashed;
    private string? _pendingSaveTitle;
    private string? _pendingSaveUrl;
    private string? _pendingSaveUser;
    private string? _pendingSavePass;
    public event EventHandler<string>? NewTabRequested;
    /// <summary>Live download state fired on every bytes-received tick.</summary>
    public record DownloadInfo(
        double Progress,
        string FilePath,
        bool   IsComplete,
        double SpeedMBs,
        int    EtaSecs,
        string Uri = "");

    public event EventHandler<DownloadInfo>? DownloadProgressChanged;
    public event Action<bool>? FullscreenChanged;
    public event EventHandler<bool>? KeyboardNavToggleRequested;
    public event EventHandler<string>? KeyboardNavKeyReceived;
    public event EventHandler? KeyboardNavExited;

    private CoreWebView2DownloadOperation? _activeDownloadOp;
    private bool _dlPaused = false;

    private static readonly HashSet<string> _scriptWhitelist = new(StringComparer.OrdinalIgnoreCase);
    private static bool _whitelistLoaded = false;
    private static readonly object _whitelistLock = new();
    private string? _hostCheckScriptId = null;
    private string _lastNavHost = string.Empty;
    private readonly Queue<DateTime> _recentNavTimes = new();
    private string? _warningHost = null;
    private StorePageInfo? _currentStoreInfo;
    private bool _isInstalling = false;
    private bool _installSucceeded = false;
    private bool _googleDefaultAccountSwitchDone = false; 

    public void ToggleDownloadPause()
    {
        if (_activeDownloadOp == null) return;
        if (_dlPaused) { _activeDownloadOp.Resume(); _dlPaused = false; }
        else           { _activeDownloadOp.Pause();  _dlPaused = true;  }
    }

    public void CancelCurrentDownload()
    {
        _activeDownloadOp?.Cancel();
        _activeDownloadOp = null;
        _dlPaused = false;
    }

    public bool IsDownloadPaused => _dlPaused;

    // Extensions must only be loaded once per app session, not once per tab.
    private static bool _extensionsLoaded = false;
    private static readonly object _extensionLock = new object();

    // Cache janitor: only the first tab triggers the flush (profile is shared across all tabs).
    private static bool _cacheJanitorRan = false;
    private static readonly object _janitorLock = new object();

    /// <summary>
    /// Maps lowercase extension folder name → browser-assigned extension ID.
    /// Populated once during LoadExtensionsAsync so popup navigation can use the real IDs.
    /// </summary>
    public static IReadOnlyDictionary<string, string> LoadedExtensionIds => _loadedExtensionIds;
    private static readonly Dictionary<string, string> _loadedExtensionIds =
        new(StringComparer.OrdinalIgnoreCase);

    public static void RegisterLoadedExtension(string folderName, string extId, string? extName)
    {
        lock (_extensionLock)
        {
            if (!string.IsNullOrEmpty(folderName)) _loadedExtensionIds[folderName] = extId;
            if (!string.IsNullOrEmpty(extId)) _loadedExtensionIds[extId] = extId;
            if (!string.IsNullOrEmpty(extName))
            {
                _loadedExtensionIds[extName] = extId;
                _loadedExtensionIds[extName.ToLowerInvariant()] = extId;
            }

            if (!string.IsNullOrEmpty(folderName) && !string.IsNullOrEmpty(extId))
            {
                Horizon.Stealth.Core.ExtensionNetworkProxyService.RegisterIdMapping(extId, folderName);
                Horizon.Stealth.Core.ExtensionNetworkProxyService.RegisterIdMapping(folderName, folderName);
            }
        }
    }

    private TabViewModel? _tabViewModel;
    public TabViewModel? ViewModel
    {
        get => _tabViewModel;
        set
        {
            if (_tabViewModel != null)
            {
                _tabViewModel.IsActiveTab = false;
            }

            _tabViewModel = value;

            if (_tabViewModel != null && MainWebView?.CoreWebView2 != null)
                WireViewModelEvents();
        }
    }

    private class JsonCookie
    {
        public string name { get; set; } = string.Empty;
        public string value { get; set; } = string.Empty;
        public string domain { get; set; } = string.Empty;
        public string path { get; set; } = string.Empty;
        public bool secure { get; set; }
        public bool httpOnly { get; set; }
    }

    private bool TryRouteLinkToInstalledWebApp(string url)
    {
        try
        {
            if (!string.IsNullOrEmpty(WebAppId)) return false;
            if (!SettingsService.Current.RouteTabLinksToWebApps) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;

            var target = WebAppService.FindForUrl(url);
            if (target == null) return false;
            if (!WebAppAccessService.Load(target.Id).HandleLinks) return false;

            string? current = MainWebView?.Source?.ToString();
            if (!string.IsNullOrEmpty(current) &&
                string.Equals(WebAppService.FindForUrl(current)?.Id, target.Id, StringComparison.OrdinalIgnoreCase))
                return false;

            WebAppHostService.OpenAtUrlFromAnyProcess(target, url);
            LogService.Write("WEBAPP", "Tab link routed to installed Web App " + target.Id + ": " + url);
            return true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.TryRouteLinkToInstalledWebApp");
            return false;
        }
    }

    protected virtual void OnNewTabRequested(string url)
    {
        if (TryRouteLinkToInstalledWebApp(url)) return;
        NewTabRequested?.Invoke(this, url);
    }

    // Chrome headers needed to download CRX files from Google's servers.
    // Without these, Google rejects the request with a redirect to an error page.
    public static Func<string, Task<bool>>? CrxPromptHandler;
    public static Action<string, bool, string>? CrxNoticeHandler;

    private static void CrxNotice(string headline, bool ok, string detail, string fallbackTitle)
    {
        if (CrxNoticeHandler != null) CrxNoticeHandler(headline, ok, detail);
        else System.Windows.MessageBox.Show(detail, fallbackTitle, System.Windows.MessageBoxButton.OK,
            ok ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Warning);
    }

    private static readonly System.Net.Http.HttpClient _crxHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(60),
        DefaultRequestHeaders =
        {
            { "User-Agent",      "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36" },
            { "Accept",          "*/*" },
            { "Accept-Language", "en-US,en;q=0.9" },
        }
    };

    private static string? _pdfOpenPreference = null; // null = not set, "external", "browser"

    private static string GetPdfPreferencePath() =>
        System.IO.Path.Combine(ConfigService.DataRoot, "pdf_pref.txt");

    private static void LoadPdfPreference()
    {
        if (_pdfOpenPreference != null) return;
        try
        {
            string p = GetPdfPreferencePath();
            _pdfOpenPreference = System.IO.File.Exists(p) ? System.IO.File.ReadAllText(p).Trim() : "";
        }
        catch { _pdfOpenPreference = ""; }
    }

    public static void ResetPdfPreference()
    {
        _pdfOpenPreference = "";
        try { System.IO.File.Delete(GetPdfPreferencePath()); } catch { }
    }

    private static bool SavePdfPreference(string value)
    {
        _pdfOpenPreference = value;
        try
        {
            string p = GetPdfPreferencePath();
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllText(p, value);
            return true;
        }
        catch { return false; }
    }

    private bool IsPdfUri(string uri)
    {
        string u = uri.Split('?')[0].ToLowerInvariant();
        return u.EndsWith(".pdf");
    }

    private bool IsPdfMime(CoreWebView2DownloadOperation op)
    {
        try
        {
            string mime = op.MimeType ?? "";
            return mime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)
                || mime.Equals("application/x-pdf", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private void HandlePdfDownload(CoreWebView2DownloadStartingEventArgs e, string uri)
    {
        LoadPdfPreference();

        string suggestedName = System.IO.Path.GetFileName(e.ResultFilePath);
        if (string.IsNullOrEmpty(suggestedName))
            try { suggestedName = System.IO.Path.GetFileName(new Uri(uri).AbsolutePath); } catch { }
        if (string.IsNullOrEmpty(suggestedName)) suggestedName = "document.pdf";
        if (!suggestedName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            suggestedName += ".pdf";

        string? pickedPath = TakeSaveTarget(suggestedName);
        if (pickedPath == null)
        {
            e.Cancel = true;
            e.Handled = true;
            return;
        }
        string savePath = pickedPath;

        if (_pdfOpenPreference == "external")
        {
            e.ResultFilePath = savePath;
            e.Handled = true;
            WireExternalPdfOpen(e.DownloadOperation, savePath);
            return;
        }

        if (_pdfOpenPreference == "browser")
        {
            e.ResultFilePath = savePath;
            return;
        }

        // No preference — ask
        e.Handled = true;
        var deferral = e.GetDeferral();

        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                var dlg = new PdfOpenDialog();
                bool? result = dlg.ShowDialog();

                if (result == true && dlg.OpenExternal)
                {
                    if (dlg.Remember) SavePdfPreference("external");
                    e.ResultFilePath = savePath;
                    e.Handled = true;
                    WireExternalPdfOpen(e.DownloadOperation, savePath);
                }
                else
                {
                    if (dlg.Remember) SavePdfPreference("browser");
                    e.ResultFilePath = savePath;
                    e.Handled = false;
                }
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private void WireExternalPdfOpen(CoreWebView2DownloadOperation op, string savePath)
    {
        op.StateChanged += (s, args) =>
        {
            if (op.State == CoreWebView2DownloadState.Completed)
            {
                Dispatcher.Invoke(() =>
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(savePath)
                        {
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        LogService.Write("PDF", $"Failed to open PDF externally: {ex.Message}");
                    }
                });
            }
        };
    }

    public static string BuildUniqueDownloadPath(string folder, string fileName)
    {
        string candidate = System.IO.Path.Combine(folder, fileName);
        string stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
        string ext = System.IO.Path.GetExtension(fileName);
        int counter = 1;
        while (System.IO.File.Exists(candidate))
            candidate = System.IO.Path.Combine(folder, stem + $" ({counter++})" + ext);
        return candidate;
    }

    public static string? ResolveDownloadTarget(string suggestedName, System.Windows.Window? owner = null, bool forceNative = false)
    {
        string safeName = suggestedName ?? "";
        foreach (char invalid in System.IO.Path.GetInvalidFileNameChars())
            safeName = safeName.Replace(invalid, '_');
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "download";
        string defaultFolder = SettingsService.Current.DefaultDownloadFolder;
        if (!string.IsNullOrWhiteSpace(defaultFolder))
        {
            try
            {
                System.IO.Directory.CreateDirectory(defaultFolder);
                return BuildUniqueDownloadPath(defaultFolder, safeName);
            }
            catch (Exception ex)
            {
                LogService.Write("DL", $"Default download folder unusable: {ex.Message}");
            }
        }
        string initialDir = SettingsService.Current.DownloadsPath;
        if (!SettingsService.Current.UseNativeSaveDialog && !forceNative)
        {
            string startDir = System.IO.Directory.Exists(initialDir) ? initialDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var picked = Horizon.Stealth.Views.SaveAsWindow.PickModal(owner ?? System.Windows.Application.Current?.MainWindow, startDir, safeName);
            if (!picked.UseNative) return picked.Path;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = safeName,
            Title = "Save download",
            OverwritePrompt = true,
            CheckPathExists = true,
            InitialDirectory = System.IO.Directory.Exists(initialDir) ? initialDir : ""
        };
        string extension = System.IO.Path.GetExtension(safeName);
        if (!string.IsNullOrEmpty(extension))
        {
            dialog.DefaultExt = extension;
            dialog.Filter = $"{extension.TrimStart('.').ToUpperInvariant()} file (*{extension})|*{extension}|All files (*.*)|*.*";
        }
        else
        {
            dialog.Filter = "All files (*.*)|*.*";
        }
        owner ??= System.Windows.Application.Current?.MainWindow;
        bool? accepted = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return accepted == true ? dialog.FileName : null;
    }

    
    private string? _savePreset;
    private bool _savePresetSet;

    private string? TakeSaveTarget(string name)
    {
        return _savePresetSet ? _savePreset : ResolveDownloadTarget(name);
    }

    private bool TryDeferSaveAs(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (_savePresetSet) return false;
        if (SettingsService.Current.UseNativeSaveDialog) return false;
        if (!string.IsNullOrWhiteSpace(SettingsService.Current.DefaultDownloadFolder)) return false;
        var op = e.DownloadOperation;
        string uri = op.Uri ?? "";
        if (uri.Contains("clients2.google.com") || uri.Contains("/service/update2/crx") ||
            uri.EndsWith(".crx", StringComparison.OrdinalIgnoreCase)) return false;
        string name = "";
        try { name = System.IO.Path.GetFileName(e.ResultFilePath); } catch { }
        if (string.IsNullOrEmpty(name))
        {
            try { name = System.IO.Path.GetFileName(new Uri(uri).AbsolutePath); } catch { }
        }
        if (string.IsNullOrWhiteSpace(name)) name = "download";
        foreach (char invalid in System.IO.Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        if ((IsPdfUri(uri) || IsPdfMime(op)) && !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            name += ".pdf";
        string initialDir = SettingsService.Current.DownloadsPath;
        string startDir = System.IO.Directory.Exists(initialDir) ? initialDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var deferral = e.GetDeferral();
        RunSaveAs(sender, e, deferral, name, startDir);
        return true;
    }

    private async void RunSaveAs(object? sender, CoreWebView2DownloadStartingEventArgs e, Microsoft.Web.WebView2.Core.CoreWebView2Deferral deferral, string name, string startDir)
    {
        try
        {
            var owner = System.Windows.Application.Current?.MainWindow;
            var result = await Horizon.Stealth.Views.SaveAsWindow.PickAsync(owner, startDir, name);
            string? path = result.UseNative ? ResolveDownloadTarget(name, owner, true) : result.Path;
            if (path == null)
            {
                e.Cancel = true;
                return;
            }
            _savePreset = path;
            _savePresetSet = true;
            try { CoreWebView2_DownloadStartingCore(sender, e); }
            finally { _savePreset = null; _savePresetSet = false; }
        }
        catch (Exception ex)
        {
            LogService.Write("DL", $"Save As flow failed: {ex.Message}");
            e.Cancel = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void CoreWebView2_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (TryDeferSaveAs(sender, e)) return;
        CoreWebView2_DownloadStartingCore(sender, e);
    }

    private void CoreWebView2_DownloadStartingCore(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var op  = e.DownloadOperation;
        var uri = op.Uri ?? "";

        // ── CRX intercept ────────────────────────────────────────────────────
        // WebView2 cannot download .crx files from Google's update servers —
        // the request is rejected because it doesn't carry Chrome's internal
        // credentials.  Cancel the WebView2 download and re-fetch it ourselves
        // using an HttpClient that presents a real Chrome User-Agent.
        bool isCrx = uri.Contains("clients2.google.com") ||
                     uri.Contains("/service/update2/crx") ||
                     uri.EndsWith(".crx", StringComparison.OrdinalIgnoreCase);

        if (isCrx)
        {
            e.Cancel = true;    // stop WebView2 from attempting the download

            // We need to know the extension name/id so we can save it sensibly.
            // Try to get the page title as the filename.
            string pageTitle = MainWebView?.CoreWebView2?.DocumentTitle ?? "extension";
            // Sanitise for filesystem
            foreach (var ch in System.IO.Path.GetInvalidFileNameChars()) pageTitle = pageTitle.Replace(ch, '_');
            if (pageTitle.Length > 80) pageTitle = pageTitle[..80];

            string savePath = System.IO.Path.Combine(
                SettingsService.Current.DownloadsPath,
                pageTitle.Trim('_', ' ') + ".crx");

            // Ensure unique filename
            int n = 1;
            while (System.IO.File.Exists(savePath))
                savePath = System.IO.Path.Combine(
                    SettingsService.Current.DownloadsPath,
                    pageTitle.Trim('_', ' ') + $" ({n++}).crx");

            string downloadUrl = uri;

            // Fire-and-forget the manual download on a background thread
            _ = Task.Run(async () =>
            {
                try
                {
                    Dispatcher.Invoke(() =>
                        DownloadProgressChanged?.Invoke(this, new DownloadInfo(0.0, savePath, false, 0, 0, downloadUrl)));

                    var response = await _crxHttp.GetAsync(
                        downloadUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                    response.EnsureSuccessStatusCode();

                    long? total = response.Content.Headers.ContentLength;
                    await using var src  = await response.Content.ReadAsStreamAsync();
                    await using var dest = System.IO.File.Create(savePath);

                    byte[] buf = new byte[81920];
                    long downloaded = 0; int read;
                    double crxSpeed = 0; int crxEta = 0;
                    long crxLastBytes = 0; var crxLastTime = DateTime.UtcNow;
                    while ((read = await src.ReadAsync(buf)) > 0)
                    {
                        await dest.WriteAsync(buf.AsMemory(0, read));
                        downloaded += read;
                        double pct = total.HasValue && total.Value > 0
                            ? (double)downloaded / total.Value : 0.5;
                        var now = DateTime.UtcNow;
                        double elapsed = (now - crxLastTime).TotalSeconds;
                        if (elapsed >= 0.5)
                        {
                            crxSpeed = ((downloaded - crxLastBytes) / elapsed) / (1024.0 * 1024.0);
                            crxEta = crxSpeed > 0 && total.HasValue && total.Value > 0
                                ? (int)(((total.Value - downloaded) / (1024.0 * 1024.0)) / crxSpeed) : 0;
                            crxLastBytes = downloaded; crxLastTime = now;
                        }
                        Dispatcher.Invoke(() =>
                            DownloadProgressChanged?.Invoke(this, new DownloadInfo(pct, savePath, false, crxSpeed, crxEta, downloadUrl)));
                    }

                    FluxJanitorService.NotifyDownloadCompleted();
                    await Dispatcher.InvokeAsync(async () =>
                    {
                        DownloadProgressChanged?.Invoke(this, new DownloadInfo(1.0, savePath, true, 0, 0, downloadUrl));
                        LogService.Write("DL", $"CRX saved: {savePath}");

                        var promptResult = CrxPromptHandler != null
                            ? (await CrxPromptHandler(pageTitle) ? System.Windows.MessageBoxResult.Yes : System.Windows.MessageBoxResult.No)
                            : System.Windows.MessageBox.Show(
                            $"Extension downloaded:\n{pageTitle}\n\nWould you like to install and activate it into Horizon Browser now?",
                            "Install Extension",
                            System.Windows.MessageBoxButton.YesNo,
                            System.Windows.MessageBoxImage.Question);

                        if (promptResult == System.Windows.MessageBoxResult.Yes)
                        {
                            var record = await ExtensionInstaller.InstallFromCrxFileAsync(savePath, pageTitle);
                            if (record != null)
                            {
                                try
                                {
                                    string installDir = ExtensionService.GetInstallFolder(record.FolderName);
                                    if (MainWebView?.CoreWebView2?.Profile != null)
                                    {
                                        var ext = await MainWebView.CoreWebView2.Profile.AddBrowserExtensionAsync(installDir);
                                        if (ext != null && !ext.IsEnabled)
                                            await ext.EnableAsync(true);
                                    }
                                    CrxNotice("Extension installed", true, $"'{record.Name}' is now installed and active.", "Extension Installed"); 
                                }
                                catch (Exception loadEx)
                                {
                                    LogService.RecordCrash(loadEx, "CRX.AutoInstall.ProfileLoad");
                                }
                            }
                        }
                    });
                }
                catch (Exception ex)
                {
                    LogService.Write("DL", $"CRX download failed: {ex.Message}");
                    Dispatcher.Invoke(() =>
                    {
                        DownloadProgressChanged?.Invoke(this, new DownloadInfo(1.0, savePath, true, 0, 0, downloadUrl));
                        CrxNotice("Extension download failed", false, ex.Message, "Download Error");
                    });
                }
            });

            return; // do not wire up the normal progress events
        }

        if (IsPdfUri(uri) || IsPdfMime(op))
        {
            HandlePdfDownload(e, uri);
            if (e.Handled) return;
        }

        // ── Normal download progress wiring ──────────────────────────────────
        string requestedName = string.Empty;
        try { requestedName = System.IO.Path.GetFileName(e.ResultFilePath); } catch { }
        if (string.IsNullOrEmpty(requestedName))
        {
            try { requestedName = System.IO.Path.GetFileName(new Uri(uri).AbsolutePath); } catch { }
        }
        if (string.IsNullOrEmpty(requestedName)) requestedName = "download";
        string? chosenPath = TakeSaveTarget(requestedName);
        if (chosenPath == null)
        {
            e.Cancel = true;
            return;
        }
        e.ResultFilePath = chosenPath;
        e.Handled = !SettingsService.Current.ShowNativeDownloadPopup;
        _activeDownloadOp = op;
        _dlPaused = false;
        double _dlSpeed = 0; int _dlEta = 0;
        long _dlLastBytes = 0; var _dlLastTime = DateTime.UtcNow;
        string _dlUri = op.Uri ?? "";
        DownloadProgressChanged?.Invoke(this, new DownloadInfo(0.0, chosenPath, false, 0, 0, _dlUri));

        op.BytesReceivedChanged += (s, args) =>
        {
            ulong total = (ulong)(op.TotalBytesToReceive ?? 0);
            double progress = total > 0 ? (double)op.BytesReceived / total : 0.0;
            var now = DateTime.UtcNow;
            double elapsed = (now - _dlLastTime).TotalSeconds;
            if (elapsed >= 0.5)
            {
                long delta = (long)op.BytesReceived - _dlLastBytes;
                _dlSpeed = (delta / elapsed) / (1024.0 * 1024.0);
                _dlEta = _dlSpeed > 0 && total > 0
                    ? (int)((((long)total - (long)op.BytesReceived) / (1024.0 * 1024.0)) / _dlSpeed) : 0;
                _dlLastBytes = (long)op.BytesReceived; _dlLastTime = now;
            }
            Dispatcher.Invoke(() => DownloadProgressChanged?.Invoke(this,
                new DownloadInfo(progress, op.ResultFilePath, false, _dlSpeed, _dlEta, _dlUri)));
        };

        op.StateChanged += (s, args) =>
        {
            if (op.State == CoreWebView2DownloadState.Interrupted &&
                (_dlPaused || op.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused))
                return;
            if (op.State == CoreWebView2DownloadState.Completed ||
                op.State == CoreWebView2DownloadState.Interrupted)
            {
                _activeDownloadOp = null;
                _dlPaused = false;
                FluxJanitorService.NotifyDownloadCompleted();
                Dispatcher.Invoke(() => DownloadProgressChanged?.Invoke(this,
                    new DownloadInfo(op.State == CoreWebView2DownloadState.Completed ? 1.0 : 0.0, op.ResultFilePath, true, 0, 0, _dlUri)));
            }
        };
    }

    private DateTime _lastPopupTabUtc = DateTime.MinValue;
    private bool _initialNavIssued;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _referrerHints = new();

    private void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // ── OAuth / auth popup detection ─────────────────────────────────────
        // Sites like Claude.ai open Google/Apple/Microsoft sign-in via
        // window.open(..., 'width=500,height=600').  These calls always carry
        // explicit window dimensions.  We must NOT convert them to a tab —
        // doing so severs window.opener and the parent page never receives the
        // auth token, producing "There was an error logging you in."
        //
        // Fix: hand WebView2 a real child Window + WebView2 instance that
        // shares the same environment.  WebView2 wires window.opener for us
        // when we assign e.NewWindow before completing the deferral.
        bool isPopup = e.WindowFeatures.HasSize  // window.open() with explicit dimensions
                    || IsAuthUrl(e.Uri);          // well-known auth domains (belt-and-braces)

        if (isPopup)
        {
            var deferral = e.GetDeferral();
            _ = Dispatcher.InvokeAsync(async () =>
            {
                System.Windows.Window? popupWin = null;
                try
                {
                    double w = (e.WindowFeatures.HasSize && e.WindowFeatures.Width  > 50) ? e.WindowFeatures.Width  : 520;
                    double h = (e.WindowFeatures.HasSize && e.WindowFeatures.Height > 50) ? e.WindowFeatures.Height : 640;

                    popupWin = new System.Windows.Window
                    {
                        Title               = "Sign in",
                        Width               = w,
                        Height              = h,
                        WindowStyle         = System.Windows.WindowStyle.ToolWindow,
                        ResizeMode          = System.Windows.ResizeMode.CanResize,
                        WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
                        ShowInTaskbar       = false
                    };

                    var popupWv = new Microsoft.Web.WebView2.Wpf.WebView2();
                    popupWin.Content = popupWv;
                    Services.BottomEdgeGuard.Attach(popupWin);  
                    popupWin.Show();

                    // Share the same environment AND container profile options so window.opener and cookies match
                    if (!string.IsNullOrEmpty(ContainerId) && ContainerId != "default" && HorizonEnvironment.Instance != null)
                    {
                        var options = HorizonEnvironment.Instance.CreateCoreWebView2ControllerOptions();
                        options.ProfileName = "container_" + ContainerId;
                        options.IsInPrivateModeEnabled = false;
                        await popupWv.EnsureCoreWebView2Async(HorizonEnvironment.Instance, options);
                    }
                    else
                    {
                        await popupWv.EnsureCoreWebView2Async(HorizonEnvironment.Instance ?? MainWebView.CoreWebView2.Environment);
                    }

                    if (popupWv.CoreWebView2 != null)
                    {
                        popupWv.CoreWebView2.Settings.UserAgent = Core.HorizonEnvironment.GlobalUserAgent;
                        popupWv.CoreWebView2.WindowCloseRequested += (_, _) =>
                            Dispatcher.Invoke(() => { try { popupWin?.Close(); } catch { } });
                    }

                    // Assigning e.NewWindow before deferral.Complete() is what
                    // makes WebView2 preserve window.opener for the parent page.
                    e.NewWindow = popupWv.CoreWebView2;
                    e.Handled   = true;

                    popupWin.Closed += (_, _) =>
                    {
                        try { popupWv.Dispose(); } catch { }
                    };
                }
                catch (Exception ex)
                {
                    // Fallback: open as a plain tab so the user isn't stuck
                    LogService.Write("POPUP", $"OAuth popup failed, falling back to tab: {ex.Message}");
                    try { popupWin?.Close(); } catch { }
                    e.Handled = true;
                    if (!string.IsNullOrEmpty(e.Uri) && e.Uri != "about:blank")
                        Dispatcher.Invoke(() => OnNewTabRequested(e.Uri));
                }
                finally
                {
                    deferral.Complete();
                }
            });
            return;
        }

        // ── Regular new-tab link ─────────────────────────────────────────────
        e.Handled = true;
        if (string.IsNullOrEmpty(e.Uri) || e.Uri == "about:blank") return;
        if (ExtensionService.IsWithinStartupPopupSuppressionWindow &&
            (!e.IsUserInitiated || ExtensionService.IsLikelyExtensionAutoOpenUrl(e.Uri)))
        {
            LogService.Write("EXT", $"Suppressed startup extension tab: {e.Uri}");
            return;
        }
        if (!e.IsUserInitiated)
        {
            LogService.Write("POPUP", $"Blocked non-user popup: {e.Uri}");
            return;
        }
        var popupNow = DateTime.UtcNow;
        if ((popupNow - _lastPopupTabUtc).TotalMilliseconds < 1500)
        {
            LogService.Write("POPUP", $"Blocked duplicate popup: {e.Uri}");
            return;
        }
        _lastPopupTabUtc = popupNow;
        LogService.Write("POPUP", $"New tab: {e.Uri}");
        try
        {
            string? srcUrl = MainWebView?.Source?.ToString();
            if (!string.IsNullOrEmpty(srcUrl) && srcUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                _referrerHints[e.Uri] = srcUrl;
        }
        catch { }
        OnNewTabRequested(e.Uri);
    }

    /// <summary>
    /// Returns true for well-known OAuth / SSO domains.
    /// Catches cases where a site opens the auth window without explicit dimensions.
    /// </summary>
    internal static bool IsAuthUrl(string uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        ReadOnlySpan<char> u = uri.AsSpan();
        return u.Contains("accounts.google.com".AsSpan(),    StringComparison.OrdinalIgnoreCase)
            || u.Contains("login.microsoftonline.com".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || u.Contains("appleid.apple.com".AsSpan(),      StringComparison.OrdinalIgnoreCase)
            || u.Contains("auth0.com".AsSpan(),              StringComparison.OrdinalIgnoreCase)
            || u.Contains("okta.com".AsSpan(),               StringComparison.OrdinalIgnoreCase)
            || u.Contains("facebook.com/login".AsSpan(),     StringComparison.OrdinalIgnoreCase);
    }

    private void CoreWebView2_NotificationReceived(object? sender, CoreWebView2NotificationReceivedEventArgs e)
    {
        // Left unhandled: Windows still shows its native toast. The widget
        // observes the same event in parallel via NotificationCenterService.
        var title  = e.Notification.Title ?? string.Empty;
        var body   = e.Notification.Body  ?? string.Empty;
        string origin;
        try { origin = new Uri(MainWebView.CoreWebView2?.Source ?? "").Host; }
        catch { origin = string.Empty; }

        Services.NotificationCenterService.Add(origin, title, body);
    }

    private void CoreWebView2_PermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        // Defer so we don't block the WebView2 thread; use GetDeferral to answer asynchronously.
        var deferral = e.GetDeferral();

        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                // Auto-allow all permissions requested by browser extensions (e.g. tabCapture, audio, microphone, storage)
                if (!string.IsNullOrEmpty(e.Uri) && e.Uri.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase))
                {
                    e.State = CoreWebView2PermissionState.Allow;
                    return;
                }

                // Auto-decide, no blocking modal dialog — a modal MessageBox here
                // can end up behind this app's custom-chrome window (no owner set),
                // freezing the whole UI thread invisibly until dismissed, which
                // looks exactly like the page going blank/unresponsive.
                if (e.PermissionKind == CoreWebView2PermissionKind.Notifications)
                {
                    string origin;
                    try { origin = new Uri(MainWebView.CoreWebView2?.Source ?? "").Host; }
                    catch { origin = string.Empty; }

                    Services.SiteNotificationPermissionService.RecordRequest(origin);
                    e.State = Services.SiteNotificationPermissionService.GetAllow(origin)
                        ? CoreWebView2PermissionState.Allow
                        : CoreWebView2PermissionState.Deny;
                }
                else
                {
                    e.State = CoreWebView2PermissionState.Allow;
                }
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    public BrowserView()
    {
        InitializeComponent();
        Horizon.Stealth.Services.HomeGlassService.StyleBannerCard(ScriptWarningBar);
        Horizon.Stealth.Services.HomeGlassService.StyleBannerCard(SavePasswordBar);
        Horizon.Stealth.Services.HomeGlassService.StyleBannerCard(CardBar);
        Horizon.Stealth.Services.HomeGlassService.StyleBannerCard(ExtensionInstallBar);
        MainWebView.DefaultBackgroundColor = System.Drawing.Color.White;
        _ = Task.Run(EnsureWhitelistLoaded);
        DisableScriptBtn.Click   += (_, _) => _ = DisableScriptForCurrentSiteAsync();
        SyncSessionBtn.Click     += (_, _) => _ = AttemptActiveRecovery();
        DismissWarningBtn.Click  += (_, _) => HideScriptWarning();
        CrashReloadBtn.Click     += (_, _) => RestoreFromIsolationAndReload();
        CrashSafeModeBtn.Click   += (_, _) => _ = DisableScriptForCurrentSiteAsync();
        CrashIdentityBridgeBtn.Click += (_, _) => _ = AttemptActiveRecovery();
        SavePassSaveBtn.Click    += (_, _) => CommitSavePassword();
        SavePassDismissBtn.Click   += (_, _) => HideSavePasswordBar();
        InstallExtensionBtn.Click  += async (_, _) =>
        {
            if (_installSucceeded) { RestartApp(); return; }
            await InstallExtensionAsync();
        };
        InstallExtDismissBtn.Click += (_, _) => HideExtensionInstallBar();
        NativeHomePage.NavigateRequested += url => Navigate(url);
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
                _ = ClearBackgroundViewportAsync();
        };
        Loaded += (_, _) =>
        {
            if (MainWebView.CoreWebView2 == null) InitializeAsync();
        };
    }

    
    public Task<bool> EnsureBackgroundViewportAsync(int width = 1280, int height = 800)
    {
        // Viewport device emulation override disabled to prevent Chromium from constraining
        // the active render canvas to 1280x800 and painting a black letterbox on ultrawide monitors.
        return Task.FromResult(false);
    }

    public void ClearBackgroundViewportIfNeeded() => _ = ClearBackgroundViewportAsync();

    public async Task ClearBackgroundViewportAsync()
    {
                var core = MainWebView?.CoreWebView2;
        if (core == null) return;
        try
        {
            await core.CallDevToolsProtocolMethodAsync(
                "Emulation.setDeviceMetricsOverride",
                "{\"width\":0,\"height\":0,\"deviceScaleFactor\":0,\"mobile\":false}");
            await core.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride", "{}");
        }
        catch { }
    }

    private void OnBecameVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!(bool)e.NewValue) return;
        IsVisibleChanged -= OnBecameVisible;
        InitializeAsync();
    }

    private int _initCallCount;

    private async void InitializeAsync()
    {
        await EnsureInitializedAsync(forceInit: false);
    }

    private Task<bool>? _initTask;

    public Task<bool> EnsureInitializedAsync(bool forceInit = false)
    {
        if (MainWebView.CoreWebView2 != null) return Task.FromResult(true);
        if (_initTask != null && !_initTask.IsCompleted) return _initTask;
        _initTask = EnsureInitializedCoreAsync(forceInit);
        return _initTask;
    }

    private async Task<bool> EnsureInitializedCoreAsync(bool forceInit)
    {
        if (MainWebView.CoreWebView2 != null) return true;
        if (!forceInit && !IsVisible)
        {
            LogService.Debug("webview", () => $"InitializeAsync deferred: not visible core={(MainWebView.CoreWebView2 != null)}");
            IsVisibleChanged -= OnBecameVisible;
            IsVisibleChanged += OnBecameVisible;
            return false;
        }
        try
        {
            LogService.Debug("webview", () => $"InitializeAsync proceeding call#{++_initCallCount} core={(MainWebView.CoreWebView2 != null)} visible={IsVisible} processCrashed={_processCrashed}");
            await HorizonEnvironment.InitializeAsync();
 
             if (HorizonEnvironment.Instance != null)
             {
                 if (!string.IsNullOrEmpty(ContainerId) && ContainerId != "default")
                 {
                     try
                     {
                         var options = HorizonEnvironment.Instance.CreateCoreWebView2ControllerOptions();
                         options.ProfileName = "container_" + ContainerId;
                         options.IsInPrivateModeEnabled = false;
                         await MainWebView.EnsureCoreWebView2Async(HorizonEnvironment.Instance, options);
                     }
                     catch (Exception exProfile)
                     {
                         LogService.RecordCrash(exProfile, "BrowserView.Initialize.ContainerProfile");
                         await MainWebView.EnsureCoreWebView2Async(HorizonEnvironment.Instance);
                     }
                 }
                 else
                 {
                     await MainWebView.EnsureCoreWebView2Async(HorizonEnvironment.Instance);
                 }
 
                MainWebView.CoreWebView2!.Settings.UserAgent = Core.HorizonEnvironment.GlobalUserAgent;
                _ = Core.HorizonEnvironment.SyncDevToolsActivePortAsync();

                MainWebView.PreviewTouchDown += (_, _) =>
                {
                    if (!MainWebView.IsKeyboardFocused)
                        MainWebView.MoveFocus(new System.Windows.Input.TraversalRequest(
                            System.Windows.Input.FocusNavigationDirection.First));
                };

                MainWebView.CoreWebView2.ProcessFailed += (s, e) =>
                {
                    // Only BrowserProcessExited and RenderProcessExited mean the main page/browser actually died.
                    // RenderProcessUnresponsive (Exit=259 STILL_ACTIVE), FrameRenderProcessExited (ad/tracker iframe),
                    // GpuProcessExited, and UtilityProcessExited recover automatically in Chromium and MUST NOT
                    // mark the tab as crashed, reload the page, or interrupt the user.
                    if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited &&
                        e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited)
                    {
                        LogService.Write("PERF", $"BrowserView non-fatal ProcessFailed ignored: Kind={e.ProcessFailedKind} Reason={e.Reason}");
                        return;
                    }

                    _processCrashed = true;
                    FullscreenChanged?.Invoke(false);
                    Dispatcher.Invoke(async () =>
                    {
                        try
                        {
                            LogService.Write("CRASH", $"BrowserView ProcessFailed: Kind={e.ProcessFailedKind} Reason={e.Reason}");
                            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                            {
                                _recoveringBrowserProcess = true;
                                await RecoverFromCrashAsync();
                            }
                            else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                            {
                                if (ShouldReloadAfterCrash())
                                {
                                    string crashHost = MainWebView?.Source?.Host ?? string.Empty;
                                    if (!string.IsNullOrEmpty(crashHost))
                                        ShowScriptWarning(crashHost);
                                    try { MainWebView?.Reload(); } catch { }
                                }
                                else
                                {
                                    IsolateCrashedTab();
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            LogService.RecordCrash(ex, "BrowserView.ProcessFailed handler");
                        }
                    });
                };

                MainWebView.CoreWebView2.NewWindowRequested    += CoreWebView2_NewWindowRequested;
                MainWebView.CoreWebView2.DownloadStarting      += CoreWebView2_DownloadStarting;
                MainWebView.CoreWebView2.NavigationCompleted   += CoreWebView2_NavigationCompleted;
                MainWebView.CoreWebView2.PermissionRequested   += CoreWebView2_PermissionRequested;
                MainWebView.CoreWebView2.ContextMenuRequested  += CoreWebView2_ContextMenuRequested;
                MainWebView.CoreWebView2.NavigationStarting    += CoreWebView2_NavigationStarting;
                MainWebView.CoreWebView2.NotificationReceived  += CoreWebView2_NotificationReceived;
                MainWebView.CoreWebView2.HistoryChanged        += CoreWebView2_HistoryChanged;
                MainWebView.CoreWebView2.ContainsFullScreenElementChanged += (_, _) =>
                {
                    try { FullscreenChanged?.Invoke(MainWebView.CoreWebView2.ContainsFullScreenElement); }
                    catch (Exception ex) { LogService.RecordCrash(ex, "BrowserView.FullscreenChanged"); }
                };

                await InitializeAutomationAsync();

                MainWebView.CoreWebView2.IsDocumentPlayingAudioChanged += async (s, e) =>
                {
                    bool reported = MainWebView.CoreWebView2.IsDocumentPlayingAudio;
                    bool isPlaying = reported;

                    // Notifications (Telegram, WhatsApp, etc.) can momentarily flip
                    // IsDocumentPlayingAudio to true even with no actual media.
                    // Confirm by checking for a non-paused video/audio element.
                    if (reported)
                    {
                        try
                        {
                            string check = await MainWebView.CoreWebView2.ExecuteScriptAsync(
                                "(() => { return [...document.querySelectorAll('video,audio')].some(m => !m.paused && !m.ended && m.readyState > 2) ? 'true' : 'false'; })()");
                            if (check.Trim('"') == "false")
                                isPlaying = false;  // notification, not real media
                        }
                        catch { /* fail open: assume real media */ }
                    }

                    bool finalPlaying = isPlaying;
                    Dispatcher.Invoke(() =>
                    {
                        if (_tabViewModel != null)
                            _tabViewModel.IsPlayingAudio = finalPlaying;
                    });
                };

                MainWebView.CoreWebView2.IsMutedChanged += (s, e) =>
                {
                    bool isMuted = MainWebView.CoreWebView2.IsMuted;
                    Dispatcher.Invoke(() =>
                    {
                        if (_tabViewModel != null)
                            _tabViewModel.IsMuted = isMuted;
                    });
                };

                if (_tabViewModel != null)
                    WireViewModelEvents();

                await HorizonEnvironment.ApplyStealthStrategies(MainWebView.CoreWebView2);
                Services.NativeAdBlockService.Attach(MainWebView.CoreWebView2);

                
                try
                {
                    await MainWebView.CoreWebView2.CallDevToolsProtocolMethodAsync(
                        "Browser.grantPermissions",
                        "{\"permissions\":[\"clipboardReadWrite\",\"clipboardSanitizedWrite\"]}");
                }
                catch { /* graceful degradation on older WebView2 SDK versions */ }

                // Apply per-tab language BEFORE the first navigation so the
                // initial HTTP request already carries the correct Accept-Language header.
                if (SettingsService.Current.PerTabLanguageEnabled && _tabViewModel != null)
                    await ApplyLanguageAsync(_tabViewModel.Language);

                // ── Periodic HTTP cache janitor ──────────────────────────────────────
                // Flushes DiskCache every N days to prevent stale-cache bugs on sites
                // like YouTube. Cookies, localStorage, and IndexedDB are never touched.
                bool shouldFlushCache = false;
                lock (_janitorLock)
                {
                    if (!_cacheJanitorRan && CacheJanitorService.IsDue())
                    {
                        _cacheJanitorRan = true;
                        shouldFlushCache = true;
                    }
                }
                InjectRecoveryCookies();
                if (!string.IsNullOrEmpty(WebAppId)) await LoadExtensionsAsync();
                else if (!_extensionsLoaded)
                {
                    var extLoadTask = LoadExtensionsAsync();
                    await Task.WhenAny(extLoadTask, Task.Delay(800));
                }



                if (!string.IsNullOrEmpty(_pendingUrl))
                {
                    Navigate(_pendingUrl);
                    _pendingUrl = null;
                    _initialNavIssued = true;
                }
                else
                {
                    string? liveSource = null;
                    try { liveSource = MainWebView.Source?.ToString(); } catch { }
                    if (!_initialNavIssued && (string.IsNullOrEmpty(liveSource) || liveSource == "about:blank"))
                    {
                        Navigate(SettingsService.Current.HomePage);
                    }
                    else
                    {
                        LogService.Write("POPUP", $"Init home fallback skipped, tab already on: {liveSource}");
                    }
                }

                if (shouldFlushCache)
                {
                    _ = MainWebView.CoreWebView2.Profile
                            .ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache)
                            .ContinueWith(_ => CacheJanitorService.RecordCleared(),
                                          TaskContinuationOptions.OnlyOnRanToCompletion);
                }
            }
        }
        catch (InvalidOperationException)
        {
            
        }
        catch (System.Runtime.InteropServices.COMException comEx) when ((uint)comEx.HResult == 0x80070578)
        {
            await Task.Delay(500);
            InitializeAsync();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.Initialize");
        }
        return MainWebView.CoreWebView2 != null;
    }

    /// <summary>
    /// Loads unpacked Chromium extensions from %LocalAppData%\Horizon_Browser\Extensions\.
    /// Each subfolder is treated as one extension.  Only folders that contain a manifest.json are loaded.
    /// Settings flags (ConsentOMaticEnabled / AdGuardEnabled) gate the relevant extensions.
    /// </summary>
    
    /// <summary>
    /// Returns true if the manifest.json contains Firefox-only markers that
    /// make the extension incompatible with WebView2/Chromium.
    /// </summary>
    private static bool IsFirefoxOnlyExtension(string manifestPath)
    {
        try
        {
            string text = System.IO.File.ReadAllText(manifestPath);
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            var root = doc.RootElement;

            // If it has standard Chromium MV2/MV3 entry points, it is NOT Firefox-only
            bool hasChromiumFeatures = root.TryGetProperty("action", out _) ||
                                       root.TryGetProperty("browser_action", out _) ||
                                       root.TryGetProperty("page_action", out _) ||
                                       root.TryGetProperty("content_scripts", out _) ||
                                       root.TryGetProperty("background", out _);

            if (hasChromiumFeatures) return false;

            // browser_specific_settings.gecko with an id = definitive Firefox-only packaging
            if (root.TryGetProperty("browser_specific_settings", out var bss) &&
                bss.TryGetProperty("gecko", out var gecko) &&
                gecko.TryGetProperty("id", out _))
                return true;

            // Older key used by pre-MV3 Firefox extensions
            if (root.TryGetProperty("applications", out var apps) &&
                apps.TryGetProperty("gecko", out _))
                return true;
        }
        catch { }
        return false;
    }
    
    
    private bool IsIsolatedWebApp =>
        !string.IsNullOrEmpty(WebAppId) &&
        !string.IsNullOrEmpty(ContainerId) &&
        string.Equals(ContainerId, WebAppAccessService.ProfileKey(WebAppId), StringComparison.Ordinal);

    private Task? _isolatedExtensionsTask;

    private Task LoadIsolatedWebAppExtensionsAsync()
    {
        if (_isolatedExtensionsTask != null) return _isolatedExtensionsTask;
        var core = MainWebView?.CoreWebView2;
        if (core == null) return Task.CompletedTask;
        _isolatedExtensionsTask = LoadIsolatedWebAppExtensionsCoreAsync(core);
        return _isolatedExtensionsTask;
    }

    private async Task LoadIsolatedWebAppExtensionsCoreAsync(CoreWebView2 core)
    {
        string webAppId = WebAppId ?? "";
        try
        {
            string expectedProfile = "container_" + ContainerId;
            string actualProfile = "";
            try { actualProfile = core.Profile.ProfileName ?? ""; } catch { }
            if (!string.Equals(actualProfile, expectedProfile, StringComparison.OrdinalIgnoreCase))
            {
                LogService.Write("EXT", $"WebApp {webAppId}: isolated profile not active (expected '{expectedProfile}', got '{actualProfile}'). Extensions not loaded.");
                return;
            }

            var policy = WebAppAccessService.Load(webAppId);
            string extensionsRoot = ExtensionService.InstallRoot;
            var candidates = new List<(string dir, string folderName, string manifestName, string manifestVersion)>();
            var seenManifestNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (policy.ExtensionsEnabled && System.IO.Directory.Exists(extensionsRoot))
            {
                foreach (var extDir in System.IO.Directory.GetDirectories(extensionsRoot))
                {
                    string manifest = System.IO.Path.Combine(extDir, "manifest.json");
                    if (!System.IO.File.Exists(manifest)) continue;

                    string folderName = System.IO.Path.GetFileName(extDir).ToLowerInvariant();
                    if (IsFirefoxOnlyExtension(manifest)) continue;

                    string mName = "", mVer = "", mHome = "";
                    try
                    {
                        using var mDoc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(manifest));
                        mName = mDoc.RootElement.TryGetProperty("name", out var np) ? (np.GetString() ?? "") : "";
                        mVer  = mDoc.RootElement.TryGetProperty("version", out var vp) ? (vp.GetString() ?? "") : "";
                        mHome = mDoc.RootElement.TryGetProperty("homepage_url", out var hp) ? (hp.GetString() ?? "") : "";
                        string dedupKey = !string.IsNullOrWhiteSpace(mName) && !mName.StartsWith("__MSG_", StringComparison.Ordinal)
                            ? mName.Trim()
                            : $"{mName}|{mVer}|{mHome}";
                        if (!string.IsNullOrWhiteSpace(dedupKey) && dedupKey != "||" && !seenManifestNames.Add(dedupKey))
                            continue;
                    }
                    catch { }

                    var rec = ExtensionService.Find(folderName);
                    if (rec != null && !rec.Enabled) continue;
                    if (folderName.Contains("consent") && !SettingsService.Current.ConsentOMaticEnabled) continue;
                    if (folderName.Contains("adguard") && !SettingsService.Current.AdGuardEnabled) continue;
                    if (folderName == "kjchkpkjpiloipaonppkmepcbhcncedo") continue;
                    if (ExtensionService.ModifiesShortcuts(extDir, folderName, rec?.Name, rec?.Description) &&
                        ExtensionService.GetShortcutPermission(folderName) == false) continue;

                    candidates.Add((extDir, folderName, mName, mVer));
                }
            }

            ExtensionService.MarkExtensionsLoadingStarted();

            // Query already-persisted extensions on this isolated profile to avoid triggering onInstalled on every launch
            var existingById = new Dictionary<string, CoreWebView2BrowserExtension>(StringComparer.OrdinalIgnoreCase);
            var existingByName = new Dictionary<string, CoreWebView2BrowserExtension>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var preInstalled = await core.Profile.GetBrowserExtensionsAsync();
                foreach (var inst in preInstalled)
                {
                    existingById[inst.Id] = inst;
                    if (!string.IsNullOrWhiteSpace(inst.Name))
                        existingByName.TryAdd(inst.Name.Trim(), inst);
                }
            }
            catch { }

            var allowedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int newlyAdded = 0;
            var loadTasks = candidates.Select(async item =>
            {
                try
                {
                    string? prepared = await Task.Run(() => WebAppAccessService.PrepareExtension(webAppId, item.dir, item.folderName, policy));
                    if (prepared == null)
                    {
                        LogService.Write("EXT", $"WebApp {webAppId}: blocked '{item.folderName}'");
                        return;
                    }

                    // Reuse already-installed extension if unchanged (prevents onInstalled spam)
                    var rec = ExtensionService.Find(item.folderName);
                    CoreWebView2BrowserExtension? reused = null;
                    if (prepared == item.dir)
                    {
                        if (!string.IsNullOrEmpty(rec?.RuntimeId) && existingById.TryGetValue(rec.RuntimeId, out var byId))
                            reused = byId;
                        else if (!string.IsNullOrWhiteSpace(item.manifestName) && !item.manifestName.StartsWith("__MSG_", StringComparison.Ordinal) &&
                                 existingByName.TryGetValue(item.manifestName.Trim(), out var byName))
                            reused = byName;
                        else if (!string.IsNullOrWhiteSpace(rec?.Name) && existingByName.TryGetValue(rec.Name.Trim(), out var byRecName))
                            reused = byRecName;
                    }

                    bool versionUnchanged = string.IsNullOrEmpty(item.manifestVersion) ||
                                            string.IsNullOrEmpty(rec?.LastLoadedVersion) ||
                                            string.Equals(item.manifestVersion, rec.LastLoadedVersion, StringComparison.Ordinal);

                    if (reused != null && item.folderName.Equals("adguard", StringComparison.OrdinalIgnoreCase) &&
                    reused.Name.Contains("MV2", StringComparison.OrdinalIgnoreCase))
                {
                    LogService.Write("EXT", $"Removing legacy AdGuard MV2 ('{reused.Name}') before MV3 upgrade...");
                    try { await reused.RemoveAsync(); } catch { }
                    reused = null;
                }

                if (reused != null && versionUnchanged)
                    {
                        try { if (!reused.IsEnabled) await reused.EnableAsync(true); } catch { }
                        lock (allowedIds) allowedIds.Add(reused.Id);
                        LogService.Write("EXT", $"WebApp {webAppId}: reused '{item.folderName}' ('{reused.Name}') -> ID={reused.Id}");
                        return;
                    }

                    var ext = await core.Profile.AddBrowserExtensionAsync(prepared);
                    try { if (!ext.IsEnabled) await ext.EnableAsync(true); } catch { }
                    lock (allowedIds) allowedIds.Add(ext.Id);
                    System.Threading.Interlocked.Increment(ref newlyAdded);
                    LogService.Write("EXT", $"WebApp {webAppId}: loaded '{item.folderName}' ('{ext.Name}') -> ID={ext.Id}");
                }
                catch (Exception ex)
                {
                    LogService.Write("EXT", $"WebApp {webAppId}: FAILED '{item.folderName}': {ex.GetType().Name}: {ex.Message}");
                }
            });
            await Task.WhenAll(loadTasks);

            if (newlyAdded > 0)
                await Task.Delay(150);

            try
            {
                var installed = await core.Profile.GetBrowserExtensionsAsync();
                foreach (var inst in installed)
                {
                    bool keep;
                    lock (allowedIds) keep = allowedIds.Contains(inst.Id);
                    if (keep) continue;
                    LogService.Write("EXT", $"WebApp {webAppId}: removing extension not allowed here '{inst.Name}' (ID={inst.Id})");
                    try { await inst.RemoveAsync(); } catch { }
                }
            }
            catch { }

            LogService.Write("EXT", $"WebApp {webAppId}: restricted extension set ready, {allowedIds.Count} loaded.");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.LoadIsolatedWebAppExtensions");
        }
    }

    public static async Task SyncAdGuardExtensionStateAsync(bool enabled)
    {
        try
        {
            var mw = Application.Current?.MainWindow as MainWindow;
            var profile = mw?.CurrentBrowser?.MainWebView?.CoreWebView2?.Profile;
            if (profile == null) return;
            var installed = await profile.GetBrowserExtensionsAsync();
            foreach (var ext in installed)
            {
                if (!string.IsNullOrEmpty(ext.Name) && ext.Name.Contains("AdGuard", StringComparison.OrdinalIgnoreCase))
                {
                    if (ext.IsEnabled != enabled)
                        await ext.EnableAsync(enabled);
                }
            }
        }
        catch { }
    }

    private async Task LoadExtensionsAsync()
    {
        if (IsIsolatedWebApp)
        {
            await LoadIsolatedWebAppExtensionsAsync();
            return;
        }

        await LoadSharedExtensionsAsync();
    }

    private async Task LoadSharedExtensionsAsync()
    {
        lock (_extensionLock)
        {
            if (_extensionsLoaded) return;
            _extensionsLoaded = true;   // guard: prevent parallel loads
        }

        if (MainWebView?.CoreWebView2 == null)
        {
            // CoreWebView2 not ready yet — allow retry on the next tab
            lock (_extensionLock) _extensionsLoaded = false;
            return;
        }

        string extensionsRoot = ExtensionService.InstallRoot;

        if (!System.IO.Directory.Exists(extensionsRoot)) return;

        // ── Build the list of extension dirs to load (filter first, then load in parallel) ──
        var toLoad = new List<(string dir, string folderName, string manifestName, string manifestVersion)>();
        var seenManifestNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var extDir in System.IO.Directory.GetDirectories(extensionsRoot))
        {
            string manifest   = System.IO.Path.Combine(extDir, "manifest.json");
            if (!System.IO.File.Exists(manifest)) continue;

            string folderName = System.IO.Path.GetFileName(extDir).ToLowerInvariant();

            if (IsFirefoxOnlyExtension(manifest))
            {
                LogService.Write("EXT", $"Skipped Firefox-only extension: '{folderName}'");
                continue;
            }

            string extName = "", extVer = "", extHome = "";
            try
            {
                using var mDoc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(manifest));
                extName = mDoc.RootElement.TryGetProperty("name", out var nameProp) ? (nameProp.GetString() ?? "") : "";
                extVer  = mDoc.RootElement.TryGetProperty("version", out var verProp) ? (verProp.GetString() ?? "") : "";
                extHome = mDoc.RootElement.TryGetProperty("homepage_url", out var homeProp) ? (homeProp.GetString() ?? "") : "";
                string dedupKey = !string.IsNullOrWhiteSpace(extName) && !extName.StartsWith("__MSG_", StringComparison.Ordinal)
                    ? extName.Trim()
                    : $"{extName}|{extVer}|{extHome}";
                if (!string.IsNullOrWhiteSpace(dedupKey) && dedupKey != "||" && !seenManifestNames.Add(dedupKey))
                {
                    LogService.Write("EXT", $"Skipped duplicate extension folder '{folderName}' ('{dedupKey}')");
                    continue;
                }
            }
            catch { }

            var rec = ExtensionService.Find(folderName);
            bool modifiesShortcuts = ExtensionService.ModifiesShortcuts(extDir, folderName, rec?.Name, rec?.Description);

            if (modifiesShortcuts)
            {
                bool? perm = ExtensionService.GetShortcutPermission(folderName);
                if (perm == null)
                {
                    string displayName = !string.IsNullOrWhiteSpace(rec?.Name) ? rec.Name : folderName;
                    bool allowed = ExtensionService.PromptShortcutPermission(folderName, displayName);
                    if (!allowed)
                    {
                        LogService.Write("EXT", $"Skipped (user declined shortcut modification): '{folderName}'");
                        continue;
                    }
                    rec = ExtensionService.Find(folderName);
                }
                else if (perm == false)
                {
                    LogService.Write("EXT", $"Skipped (shortcut modification denied): '{folderName}'");
                    continue;
                }
            }

            if (rec != null && !rec.Enabled)
            {
                LogService.Write("EXT", $"Skipped (disabled in catalog): '{folderName}'");
                continue;
            }

            if (folderName.Contains("consent") && !SettingsService.Current.ConsentOMaticEnabled)
            { LogService.Write("EXT", $"Skipped (disabled): {folderName}"); continue; }
            if (folderName.Contains("adguard") && !SettingsService.Current.AdGuardEnabled)
            { LogService.Write("EXT", $"Skipped (disabled): {folderName}"); continue; }
            if (folderName == "kjchkpkjpiloipaonppkmepcbhcncedo")
            { LogService.Write("EXT", $"Skipped (crash suspect): {folderName}"); continue; }

            toLoad.Add((extDir, folderName, extName, extVer));
        }

        ExtensionService.MarkExtensionsLoadingStarted();

        // Check extensions already persisted in the WebView2 profile so we do NOT re-call
        // AddBrowserExtensionAsync on every launch (which would re-fire chrome.runtime.onInstalled
        // and cause extensions to open update/welcome webpages on every startup).
        var existingById = new Dictionary<string, CoreWebView2BrowserExtension>(StringComparer.OrdinalIgnoreCase);
        var existingByName = new Dictionary<string, CoreWebView2BrowserExtension>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var preInstalled = await MainWebView.CoreWebView2.Profile.GetBrowserExtensionsAsync();
            foreach (var inst in preInstalled)
            {
                existingById[inst.Id] = inst;
                if (!string.IsNullOrWhiteSpace(inst.Name))
                    existingByName.TryAdd(inst.Name.Trim(), inst);
            }
        }
        catch { }

        // ── Load all qualifying extensions concurrently ───────────────────────
        // AddBrowserExtensionAsync is safe to call in parallel on the same profile.
        int loaded = 0, reusedCount = 0, failed = 0;
        var tasks = toLoad.Select(async item =>
        {
            try
            {
                var rec = ExtensionService.Find(item.folderName);
                CoreWebView2BrowserExtension? reused = null;
                if (!string.IsNullOrEmpty(rec?.RuntimeId) && existingById.TryGetValue(rec.RuntimeId, out var byId))
                    reused = byId;
                else if (!string.IsNullOrWhiteSpace(item.manifestName) && !item.manifestName.StartsWith("__MSG_", StringComparison.Ordinal) &&
                         existingByName.TryGetValue(item.manifestName.Trim(), out var byName))
                    reused = byName;
                else if (!string.IsNullOrWhiteSpace(rec?.Name) && existingByName.TryGetValue(rec.Name.Trim(), out var byRecName))
                    reused = byRecName;

                bool versionUnchanged = string.IsNullOrEmpty(item.manifestVersion) ||
                                        string.IsNullOrEmpty(rec?.LastLoadedVersion) ||
                                        string.Equals(item.manifestVersion, rec.LastLoadedVersion, StringComparison.Ordinal);

                if (reused != null && item.folderName.Equals("adguard", StringComparison.OrdinalIgnoreCase) &&
                    reused.Name.Contains("MV2", StringComparison.OrdinalIgnoreCase))
                {
                    LogService.Write("EXT", $"Removing legacy AdGuard MV2 ('{reused.Name}') before MV3 upgrade...");
                    try { await reused.RemoveAsync(); } catch { }
                    reused = null;
                }

                if (reused != null && versionUnchanged)
                {
                    try { if (!reused.IsEnabled) await reused.EnableAsync(true); } catch { }
                    lock (_extensionLock)
                    {
                        _loadedExtensionIds[item.folderName] = reused.Id;
                        _loadedExtensionIds[reused.Id] = reused.Id;
                        if (!string.IsNullOrEmpty(reused.Name))
                        {
                            _loadedExtensionIds[reused.Name] = reused.Id;
                            _loadedExtensionIds[reused.Name.ToLowerInvariant()] = reused.Id;
                        }
                    }
                    ExtensionService.RecordLoadedRuntimeId(item.folderName, reused.Id, item.manifestVersion);
                    LogService.Write("EXT", $"Reused persisted: '{item.folderName}' ('{reused.Name}') enabled={reused.IsEnabled} \u2192 ID={reused.Id}");
                    System.Threading.Interlocked.Increment(ref reusedCount);
                    return;
                }

                var ext = await MainWebView.CoreWebView2.Profile.AddBrowserExtensionAsync(item.dir);
                try { if (!ext.IsEnabled) await ext.EnableAsync(true); } catch { }
                lock (_extensionLock)
                {
                    _loadedExtensionIds[item.folderName] = ext.Id;
                    _loadedExtensionIds[ext.Id] = ext.Id;
                    if (!string.IsNullOrEmpty(ext.Name))
                    {
                        _loadedExtensionIds[ext.Name] = ext.Id;
                        _loadedExtensionIds[ext.Name.ToLowerInvariant()] = ext.Id;
                    }
                }
                ExtensionService.RecordLoadedRuntimeId(item.folderName, ext.Id, item.manifestVersion);
                LogService.Write("EXT", $"Loaded: '{item.folderName}' ('{ext.Name}') enabled={ext.IsEnabled} \u2192 ID={ext.Id}");
                System.Threading.Interlocked.Increment(ref loaded);
            }
            catch (Exception ex)
            {
                LogService.Write("EXT", $"FAILED '{item.folderName}': {ex.GetType().Name}: {ex.Message}");
                System.Threading.Interlocked.Increment(ref failed);
            }
        });

        await Task.WhenAll(tasks);

        // Give newly-installed MV3 extensions a brief moment to register content scripts before WebApp first nav
        if (!string.IsNullOrEmpty(WebAppId) && loaded > 0)
            await Task.Delay(150);

        try
        {
            var installed = await MainWebView.CoreWebView2.Profile.GetBrowserExtensionsAsync();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var inst in installed)
            {
                if (string.IsNullOrWhiteSpace(inst.Name)) continue;
                if (!seenNames.Add(inst.Name.Trim()))
                {
                    LogService.Write("EXT", $"Removing duplicate persisted extension '{inst.Name}' (ID={inst.Id})");
                    try { await inst.RemoveAsync(); } catch { }
                }
            }
        }
        catch { }

        LogService.Write("EXT", $"Extension loading done \u2014 {loaded} added, {reusedCount} reused, {failed} failed.");

        if (loaded == 0 && reusedCount == 0 && failed > 0)
            lock (_extensionLock) _extensionsLoaded = false;
    }

    private void WireViewModelEvents()
    {
        if (MainWebView?.CoreWebView2 != null && _tabViewModel != null)
        {
            _tabViewModel.IsPlayingAudio = MainWebView.CoreWebView2.IsDocumentPlayingAudio;
            _tabViewModel.IsMuted        = MainWebView.CoreWebView2.IsMuted;
        }
    }

    private async void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        LogService.Write("NAVTRACE", $"NavDone success={e.IsSuccess} err={e.WebErrorStatus} src={MainWebView?.Source} homeActive={IsHomeActive} webViewVisible={MainWebView?.Visibility} viewVisible={Visibility} tabTitle={_tabViewModel?.Title}");
        if (!_extensionsLoaded) _ = LoadExtensionsAsync();
        _ = MainWebView?.CoreWebView2?.ExecuteScriptAsync(KeyboardNavigationScript.GetScript());
        if (MainWindow.IsStickyKeyboardNavActive)
        {
            _ = Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(200);
                if (MainWindow.IsStickyKeyboardNavActive)
                {
                    ToggleKeyboardNavigation(true);
                }
            });
        }

        string navHost = MainWebView?.Source?.Host ?? string.Empty;
        if (!string.IsNullOrEmpty(navHost))
        {
            if (navHost != _lastNavHost) { _lastNavHost = navHost; _recentNavTimes.Clear(); }
            _recentNavTimes.Enqueue(DateTime.UtcNow);
            while (_recentNavTimes.Count > 0 && (DateTime.UtcNow - _recentNavTimes.Peek()).TotalSeconds > 5)
                _recentNavTimes.Dequeue();
            lock (_whitelistLock)
            {
                if (_recentNavTimes.Count >= 3 && !_scriptWhitelist.Contains(navHost) && _warningHost != navHost)
                    Dispatcher.Invoke(() => ShowScriptWarning(navHost));
            }
        }

        if (e.IsSuccess)
        {
            _processCrashed = false;
            _recoveringBrowserProcess = false;
            IsCrashLoopHalted = false;
            string storeCheckUrl = MainWebView?.Source?.ToString() ?? string.Empty;
            var storeInfo = ExtensionInstaller.Detect(storeCheckUrl);
            Dispatcher.Invoke(() =>
            {
                if (CrashIsolationOverlay.Visibility == Visibility.Visible)
                {
                    CrashIsolationOverlay.Visibility = Visibility.Collapsed;
                    if (!IsHomeActive && MainWebView != null) MainWebView.Visibility = Visibility.Visible;
                }

                if (storeInfo.IsStorePage)
                {
                    if (storeInfo.Kind == StorePageInfo.StoreKind.Chrome)
                    {
                        HideExtensionInstallBar();
                        _ = MainWebView?.CoreWebView2?.ExecuteScriptAsync(ChromeWebStoreBridge.GetScript());
                    }
                    else
                    {
                        ShowExtensionInstallBar(storeInfo);
                    }
                }
                else
                {
                    HideExtensionInstallBar();
                }

                if (storeCheckUrl.Contains("chromewebstore.google.com", StringComparison.OrdinalIgnoreCase) ||
                    storeCheckUrl.Contains("chrome.google.com/webstore", StringComparison.OrdinalIgnoreCase))
                {
                    _ = MainWebView?.CoreWebView2?.ExecuteScriptAsync(ChromeWebStoreBridge.GetScript());
                }
            });
        }

        _ = TryDetectGoogleAccountsAsync();

        if (!e.IsSuccess || _tabViewModel == null) return;

        if (SettingsService.Current.EnableTabDiscardAndStateCapture && _tabViewModel.CapturedState != null)
        {
            var captured = _tabViewModel.CapturedState;
            _tabViewModel.CapturedState = null;
            _tabViewModel.IsDiscarded = false;
            _ = TabStateCaptureService.RestoreStateAsync(this, captured);
        }

        // Fix: hardware-accelerated video (e.g. YouTube Music watch pages) can init
        // with audio playing but a black/uncomposited frame when the WebView2 surface
        // wasn't already "warm" (i.e. direct/deep-link navigation).
        if (navHost.Contains("music.youtube.com", StringComparison.OrdinalIgnoreCase))
            _ = Dispatcher.InvokeAsync(() => ForceWebViewRepaint(), System.Windows.Threading.DispatcherPriority.Background);

        // Apply per-tab language preference
        if (SettingsService.Current.PerTabLanguageEnabled && !string.IsNullOrEmpty(_tabViewModel.Language))
            await ApplyLanguageAsync(_tabViewModel.Language);

        try
        {
            if (MainWebView?.CoreWebView2 != null)
            {
                string url = MainWebView.Source?.ToString() ?? string.Empty;
                // Extract only the meta/og tags — not the full DOM.
                string rawJson = await MainWebView.CoreWebView2.ExecuteScriptAsync(
                    @"(function(){
                        var metas = Array.from(document.querySelectorAll('meta[content]'));
                        return JSON.stringify(metas.slice(0,30).map(m=>m.outerHTML).join(''));
                    })()");
                string html = JsonSerializer.Deserialize<string>(rawJson) ?? string.Empty;
                var colors = await TabColorPaletteExtractor.ExtractAsync(url, html);
                if (colors.Count >= 2)
                    _tabViewModel.PaletteColors = colors;
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.PaletteExtract");
        }

        _ = TryInjectAccountSwitcherAsync();
    }

    private async void ForceWebViewRepaint()
    {
        try
        {
            // Retry over a longer window \u2014 pages that arrive via a redirect
            // chain (e.g. YouTube's consent-screen bounce before landing on
            // music.youtube.com/watch) mount their canvas/video well after
            // NavigationCompleted fires, so a couple of quick resize events
            // right away can land before there's anything to repaint.
            int[] delaysMs = { 250, 500, 1000, 2000, 3500 };
            foreach (var delay in delaysMs)
            {
                await Task.Delay(delay);

                var core = MainWebView?.CoreWebView2;
                if (core == null) return;

                await core.ExecuteScriptAsync("window.dispatchEvent(new Event('resize'));");

                // Native nudge: toggling WPF Visibility forces WPF to fully
                // recompose the WebView2 airspace/hosted HWND, which is a
                // stronger repaint than a JS-level resize event alone.
                Dispatcher.Invoke(() =>
                {
                    if (MainWebView == null) return;
                    MainWebView.Visibility = Visibility.Collapsed;
                    MainWebView.Visibility = Visibility.Visible;
                });
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "ForceWebViewRepaint");
        }
    }

    private void InjectRecoveryCookies()
    {
        try
        {
            string recoveryPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "twitch_cookies.json");

            if (File.Exists(recoveryPath))
            {
                string jsonContent = File.ReadAllText(recoveryPath);
                var cookies = JsonSerializer.Deserialize<List<JsonCookie>>(jsonContent);

                if (cookies != null)
                {
                    var manager = MainWebView.CoreWebView2?.CookieManager;
                    if (manager == null) return;

                    int successCount = 0;

                    foreach (var c in cookies)
                    {
                        if (c.domain.Contains("twitch.tv"))
                        {
                            try
                            {
                                var cookie = manager.CreateCookie(c.name, c.value, c.domain, c.path ?? "/");
                                cookie.IsSecure   = c.secure;
                                cookie.IsHttpOnly = c.httpOnly;
                                manager.AddOrUpdateCookie(cookie);
                                successCount++;
                            }
                            catch { }
                        }
                    }

                    if (successCount > 0)
                        LogService.Write("INJECT", $"Passive recovery injected {successCount} cookies.");
                }
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "InjectRecoveryCookies (Passive)");
        }
    }

    public async Task AttemptActiveRecovery()
    {
        string targetDomain = "twitch.tv";
        try
        {
            if (MainWebView != null && MainWebView.Source != null && !string.IsNullOrEmpty(MainWebView.Source.Host))
                targetDomain = MainWebView.Source.Host.Replace("www.", "");
            else if (_tabViewModel != null && Uri.TryCreate(_tabViewModel.Url, UriKind.Absolute, out var tabUri) && !string.IsNullOrEmpty(tabUri.Host))
                targetDomain = tabUri.Host.Replace("www.", "");
        }
        catch { }

        var dialog = new LoginRecoveryDialog(targetDomain)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() == true)
        {
            if (dialog.BypassProtectionsRequested)
            {
                await DisableScriptForCurrentSiteAsync();
                return;
            }

            if (!string.IsNullOrEmpty(dialog.SelectedJsonFilePath))
            {
                InjectRecoveryCookies(dialog.SelectedJsonFilePath);
                RestoreFromIsolationAndReload();
                return;
            }

            var browserInfo = BrowserDetectionService.DetectDefaultBrowser();
            int injectedCount = 0;

            if (browserInfo.IsChromium)
            {
                try
                {
                    var cookies = await Task.Run(() => ChromiumHarvester.Harvest(browserInfo.UserDataPath, targetDomain));
                    injectedCount = InjectCookieList(cookies);
                }
                catch (Exception ex)
                {
                    LogService.RecordCrash(ex, "ActiveRecovery");
                }
            }

            if (injectedCount > 0)
            {
                RestoreFromIsolationAndReload();
                MessageBox.Show($"Synced {injectedCount} session tokens for {targetDomain}.", "Identity Bridge", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    $"No saved session tokens were found for '{targetDomain}' in {browserInfo.Name}.\n\n" +
                    "Tip: You can click 'Enable Safe Mode' or 'Import JSON...' inside Identity Bridge.",
                    "Identity Bridge",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
    }

    private int InjectCookieList(List<ExtractedCookie> cookies)
    {
        if (cookies == null || cookies.Count == 0) return 0;

        var manager = MainWebView.CoreWebView2?.CookieManager;
        if (manager == null) return 0;

        int count = 0;

        foreach (var c in cookies)
        {
            try
            {
                var cookie = manager.CreateCookie(c.Name, c.Value, c.Host, c.Path);
                cookie.IsSecure   = c.IsSecure;
                cookie.IsHttpOnly = c.IsHttpOnly;
                manager.AddOrUpdateCookie(cookie);
                count++;
            }
            catch { }
        }
        return count;
    }

    private void InjectRecoveryCookies(string filename = "cookies.json")
    {
        try
        {
            string recoveryPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, filename);
            if (!File.Exists(recoveryPath))
                recoveryPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "twitch_cookies.json");

            if (File.Exists(recoveryPath))
            {
                string jsonContent = File.ReadAllText(recoveryPath);
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var cookies = JsonSerializer.Deserialize<List<JsonCookie>>(jsonContent, options);

                if (cookies != null)
                {
                    var manager = MainWebView.CoreWebView2?.CookieManager;
                    if (manager == null) return;

                    int successCount = 0;

                    foreach (var c in cookies)
                    {
                        try
                        {
                            var cookie = manager.CreateCookie(c.name, c.value, c.domain, c.path ?? "/");
                            cookie.IsSecure   = c.secure;
                            cookie.IsHttpOnly = c.httpOnly;
                            manager.AddOrUpdateCookie(cookie);
                            successCount++;
                        }
                        catch { }
                    }

                    if (successCount > 0)
                    {
                        LogService.Write("INJECT", $"Manual recovery injected {successCount} cookies.");
                        MessageBox.Show($"Manual Injection Successful.\nLoaded {successCount} cookies.", "Identity Bridge");
                    }
                    else
                    {
                        MessageBox.Show("File found, but no cookies could be parsed.\nCheck JSON format.", "Injection Failed");
                    }
                }
            }
            else
            {
                MessageBox.Show($"File '{filename}' not found in app folder.", "Error");
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "ManualInjection");
            MessageBox.Show("Error reading file: " + ex.Message, "Error");
        }
    }

    private static string GetWhitelistPath() =>
        System.IO.Path.Combine(ConfigService.DataRoot, "script_disabled_hosts.json");

    private static void EnsureWhitelistLoaded()
    {
        lock (_whitelistLock)
        {
            if (_whitelistLoaded) return;
            _whitelistLoaded = true;
            try
            {
                string path = GetWhitelistPath();
                if (System.IO.File.Exists(path))
                {
                    var arr = System.Text.Json.JsonSerializer.Deserialize<string[]>(
                        System.IO.File.ReadAllText(path));
                    if (arr != null)
                        foreach (var h in arr) _scriptWhitelist.Add(h);
                }
            }
            catch { }
        }
    }

    private static void SaveWhitelist()
    {
        try
        {
            string path = GetWhitelistPath();
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            lock (_whitelistLock)
                System.IO.File.WriteAllText(path,
                    System.Text.Json.JsonSerializer.Serialize(_scriptWhitelist.ToArray()));
        }
        catch { }
    }

    private static string BuildHostCheckScript()
    {
        lock (_whitelistLock)
        {
            var hosts = System.Text.Json.JsonSerializer.Serialize(_scriptWhitelist.ToArray());
            return $"(function(){{var h=window.location.hostname;var d={hosts};" +
                   $"if(d.some(function(x){{return h===x||h.endsWith('.'+x);}}))window.__horizonScriptDisabled=true;}})();";
        }
    }

    private async Task RefreshHostCheckScriptAsync()
    {
        try
        {
            await RefreshHostCheckScriptCoreAsync();
        }
        catch (Exception ex)
        {
            _hostCheckScriptId = null;
            LogService.Write("CRASH", $"HostCheckScript refresh failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private readonly System.Collections.Generic.Queue<DateTime> _crashTimes = new();
    public bool IsCrashLoopHalted { get; private set; }

    private bool ShouldReloadAfterCrash()
    {
        var now = DateTime.UtcNow;
        _crashTimes.Enqueue(now);
        while (_crashTimes.Count > 0 && (now - _crashTimes.Peek()).TotalSeconds > 20) _crashTimes.Dequeue();
        if (_crashTimes.Count > 3)
        {
            IsCrashLoopHalted = true;
            LogService.Write("CRASH", "Renderer crash loop detected, auto-reload stopped");
            return false;
        }
        IsCrashLoopHalted = false;
        return true;
    }

    private async Task RefreshHostCheckScriptCoreAsync()
    {
        if (MainWebView?.CoreWebView2 == null) return;
        if (_hostCheckScriptId != null)
        {
            MainWebView.CoreWebView2.RemoveScriptToExecuteOnDocumentCreated(_hostCheckScriptId);
            _hostCheckScriptId = null;
        }
        _hostCheckScriptId = await MainWebView.CoreWebView2
            .AddScriptToExecuteOnDocumentCreatedAsync(BuildHostCheckScript());
    }

    private void ShowScriptWarning(string host)
    {
        _warningHost = host;
        ScriptWarningBar.Visibility = System.Windows.Visibility.Visible;
    }

    private void HideScriptWarning()
    {
        _warningHost = null;
        ScriptWarningBar.Visibility = System.Windows.Visibility.Collapsed;
    }

    private void ShowSavePasswordBar(string title, string url, string user, string pass)
    {
        _pendingSaveTitle = title;
        _pendingSaveUrl   = url;
        _pendingSaveUser  = user;
        _pendingSavePass  = pass;
        string host;
        try { host = new Uri(url).Host; } catch { host = url; }
        SavePasswordText.Text = $"🔑  Save password for {host}?";
        SavePasswordBar.Visibility = Visibility.Visible;
    }

    private void HideSavePasswordBar()
    {
        SavePasswordBar.Visibility = Visibility.Collapsed;
        _pendingSaveTitle = _pendingSaveUrl = _pendingSaveUser = _pendingSavePass = null;
    }

    private void CommitSavePassword()
    {
        if (_pendingSaveUrl != null && _pendingSavePass != null)
            VaultService.Add(_pendingSaveUrl, _pendingSaveUser ?? "", _pendingSavePass, _pendingSaveTitle ?? "");
        HideSavePasswordBar();
    }

    private void ShowExtensionInstallBar(StorePageInfo info)
    {
        if (_isInstalling) return;
        _installSucceeded = false;
        _currentStoreInfo = info;
        ExtensionInstallText.Text = $"🧩  Install \"{info.Name}\" from {info.Kind} store?";
        InstallExtensionBtn.Content = "Install";
        InstallExtensionBtn.IsEnabled = true;
        InstallExtensionBtn.Visibility = Visibility.Visible;
        InstallExtDismissBtn.IsEnabled = true;
        ExtensionInstallBar.Visibility = Visibility.Visible;
    }

    private void HideExtensionInstallBar()
    {
        if (_isInstalling) return;
        _installSucceeded = false;
        ExtensionInstallBar.Visibility = Visibility.Collapsed;
        _currentStoreInfo = null;
    }

    private void ShowInstallProgress(string step)
    {
        InstallExtensionBtn.Content = "\u23F3";
        InstallExtensionBtn.IsEnabled = false;
        InstallExtDismissBtn.IsEnabled = false;
        ExtensionInstallText.Text = step;
        ExtensionInstallBar.Visibility = Visibility.Visible;
    }

    private async Task InstallExtensionAsync()
    {
        if (_currentStoreInfo == null || _isInstalling) return;
        var info = _currentStoreInfo;
        _currentStoreInfo = null;
        _isInstalling = true;
        var progress = new Progress<string>(msg => Dispatcher.Invoke(() => ShowInstallProgress(msg)));
        var record = await ExtensionInstaller.InstallAsync(info, progress);
        if (record == null)
        {
            _isInstalling = false;
            Dispatcher.Invoke(() =>
            {
                ExtensionInstallText.Text = "\u2717  Installation failed. Check logs.";
                InstallExtensionBtn.Visibility = Visibility.Collapsed;
                InstallExtDismissBtn.IsEnabled = true;
            });
            return;
        }
        _isInstalling = false;
        Dispatcher.Invoke(() =>
        {
            _installSucceeded = true;
            ExtensionInstallText.Text   = "\u2713  Installed! Restart to activate.";
            InstallExtensionBtn.Content    = "\u21BA Restart";
            InstallExtensionBtn.IsEnabled  = true;
            InstallExtensionBtn.Visibility = Visibility.Visible;
            InstallExtDismissBtn.IsEnabled = true;
        });
    }

    /// <summary>
    /// Register a synchronous save-session delegate here from MainWindow so that
    /// RestartApp() can flush tabs to disk before the new process starts.
    /// </summary>
    public static Action? SaveSessionBeforeRestart;
    private static bool _restartPending = false;
    public static bool IsRestartPending => _restartPending;

    public static void RestartApp()
    {
        _restartPending = true;
        App.Restart();
    }

    private void IsolateCrashedTab()
    {
        _processCrashed = true;
        IsCrashLoopHalted = true;
        string host = MainWebView?.Source?.Host ?? _tabViewModel?.Url ?? "current page";
        TxtCrashHost.Text = $"Isolated '{host}' after repeated renderer failures.";
        if (MainWebView != null)
            MainWebView.Visibility = Visibility.Collapsed;
        CrashIsolationOverlay.Visibility = Visibility.Visible;
    }

    public void RestoreFromIsolationAndReload()
    {
        _crashTimes.Clear();
        _processCrashed = false;
        IsCrashLoopHalted = false;
        CrashIsolationOverlay.Visibility = Visibility.Collapsed;
        if (!IsHomeActive && MainWebView != null)
            MainWebView.Visibility = Visibility.Visible;

        string targetUrl = MainWebView?.Source?.ToString() ?? _tabViewModel?.Url ?? "";
        try
        {
            if (MainWebView?.CoreWebView2 != null)
                MainWebView.Reload();
            else if (!string.IsNullOrEmpty(targetUrl))
                Navigate(targetUrl);
        }
        catch
        {
            if (!string.IsNullOrEmpty(targetUrl))
                Navigate(targetUrl);
        }
    }

    private async Task DisableScriptForCurrentSiteAsync()
    {
        string host = MainWebView?.Source?.Host ?? string.Empty;
        if (string.IsNullOrEmpty(host) && _tabViewModel != null && Uri.TryCreate(_tabViewModel.Url, UriKind.Absolute, out var u))
            host = u.Host;
        if (string.IsNullOrEmpty(host)) return;

        lock (_whitelistLock) _scriptWhitelist.Add(host);
        SaveWhitelist();
        HideScriptWarning();

        try
        {
            if (!FingerprintExemptions.IsExempt(host))
                await FingerprintProfile.ToggleAsync(host);
        }
        catch { }

        await RefreshHostCheckScriptAsync();
        var scriptCore = MainWebView?.CoreWebView2;
        if (scriptCore != null && !_processCrashed)
        {
            try { await scriptCore.ExecuteScriptAsync("window.__horizonScriptDisabled = true;"); } catch { }
        }
        RestoreFromIsolationAndReload();
    }

    private void CoreWebView2_HistoryChanged(object? sender, object e)
    {
        // CWS, Edge Add-ons and AMO use SPA routing — NavigationCompleted
        // does not fire for pushState / replaceState changes.
        // Re-run store detection here so the install bar appears immediately.
        string url = MainWebView?.CoreWebView2?.Source ?? string.Empty;
        if (string.IsNullOrEmpty(url)) return;
        var storeInfo = ExtensionInstaller.Detect(url);
        Dispatcher.Invoke(() =>
        {
            if (storeInfo.IsStorePage && !_isInstalling)
            {
                if (storeInfo.Kind == StorePageInfo.StoreKind.Chrome)
                {
                    HideExtensionInstallBar();
                    _ = MainWebView?.CoreWebView2?.ExecuteScriptAsync(ChromeWebStoreBridge.GetScript());
                }
                else
                {
                    ShowExtensionInstallBar(storeInfo);
                }
            }
            else if (!storeInfo.IsStorePage)
            {
                HideExtensionInstallBar();
            }

            if (url.Contains("chromewebstore.google.com", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("chrome.google.com/webstore", StringComparison.OrdinalIgnoreCase))
            {
                _ = MainWebView?.CoreWebView2?.ExecuteScriptAsync(ChromeWebStoreBridge.GetScript());
            }
        });

        if (MainWindow.IsStickyKeyboardNavActive)
        {
            _ = Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(200);
                if (MainWindow.IsStickyKeyboardNavActive)
                {
                    ToggleKeyboardNavigation(true);
                }
            });
        }
    }

    private async void CoreWebView2_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        LogService.Write("NAVTRACE", $"NavStart {e.Uri} homeActive={IsHomeActive} webViewVisible={MainWebView?.Visibility} userInitiated={e.IsUserInitiated} redirected={e.IsRedirected}");
        if (e.IsUserInitiated && !e.IsRedirected && TryRouteLinkToInstalledWebApp(e.Uri))
        {
            e.Cancel = true;
            return;
        }
        Dispatcher.Invoke(HideScriptWarning);
        Dispatcher.Invoke(HideExtensionInstallBar);
        string newHost = Uri.TryCreate(e.Uri, UriKind.Absolute, out var navUri) ? navUri.Host : string.Empty;
        if (newHost == _lastNavHost) return; // same host — no need to refresh
        _lastNavHost = string.Empty;
        _recentNavTimes.Clear();
        await RefreshHostCheckScriptAsync();
    }

    private async Task InitializeAutomationAsync()
    {
        string automationScript = @"
            (function() {
                'use strict';
                if (window.__horizonScriptDisabled) return;
                if (__HZ_MUSIC_HOST__) return;

                // ── Ad skipping ──────────────────────────────────────────────────────
                const isYouTube = window.location.hostname.includes('youtube.com');
                const manageAds = () => {};

                // ── Comprehensive consent / gate dismissal ───────────────────────────
                //
                //  Handles:
                //   • Стандартни GDPR бутони (BG, EN, DE, FR, PL, RU, BG, IT, ES, NL...)
                //   • Google consent gate: ""Преди да продължите към Google"" + similar
                //   • Consent portals inside <iframe> (e.g. consent.google.com)
                //   • Shadow DOM consent widgets (e.g. Didomi, OneTrust, Cookiebot)
                //   • Elements identified by common CSS selectors / data-attributes
                //
                const REJECT_KEYWORDS = [
                    // English
                    'reject all', 'decline all', 'deny all', 'refuse all',
                    'reject cookies', 'decline cookies',
                    'reject', 'decline', 'deny',
                    'i do not accept', 'do not accept', 'do not consent',
                    'continue without accepting', 'continue without agreeing',
                    'use necessary cookies only', 'necessary only',
                    'essential only', 'only essential',
                    'save preferences',
                    // Bulgarian
                    'отхвърляне на всички', 'отхвърли всички',
                    'откажи всички', 'откажи',
                    'не приемам', 'не се съгласявам',
                    'продължете без да приемате',
                    'само необходими',
                    // German
                    'alle ablehnen', 'ablehnen', 'nicht einverstanden',
                    'ohne akzeptieren fortfahren',
                    // French
                    'tout refuser', 'refuser tout', 'refuser',
                    'continuer sans accepter',
                    // Spanish
                    'rechazar todo', 'rechazar todas', 'rechazar',
                    'continuar sin aceptar',
                    // Italian
                    'rifiuta tutto', 'rifiuta',
                    // Polish
                    'odrzuć wszystkie', 'odrzuć',
                    // Dutch
                    'alles weigeren', 'weigeren',
                    // Russian
                    'отклонить всё', 'отклонить',
                    // Finnish
                    'hylkää kaikki', 'hylkää',
                    // Swedish
                    'avvisa alla', 'neka alla',
                    // Czech
                    'odmítnout vše', 'odmítnout',
                ];

                // CSS selectors that typically appear on consent dialogs
                const CONSENT_SELECTORS = [
                    // Google consent gate (the most common broken one)
                    'form[action*=""consent.google""] button[value=""2""]',
                    'form[action*=""consent.youtube""] button[value=""2""]',
                    '#W0wltc',        // Google ""Reject all"" button id
                    '.KxvlWc',        // Google consent reject
                    // OneTrust
                    '#onetrust-reject-all-handler',
                    '.ot-pc-refuse-all-handler',
                    // Cookiebot
                    '#CybotCookiebotDialogBodyButtonDecline',
                    // Didomi
                    '#didomi-notice-disagree-button',
                    '.didomi-components-button--highlight',
                    // TrustArc
                    '.truste_popframe .call',
                    // Quantcast
                    '.qc-cmp2-summary-buttons button:first-child',
                    // Generic data attrs
                    '[data-action=""reject""]',
                    '[data-testid*=""reject""]',
                    '[data-testid*=""decline""]',
                ];

                // Try to click one element from CONSENT_SELECTORS
                const unlockScrollAfterConsent = () => {
                    [document.documentElement, document.body].forEach(el => {
                        if (!el) return;
                        const cs = window.getComputedStyle(el);
                        if (cs.overflowY === 'hidden' || cs.overflowY === 'clip' || cs.overflow === 'hidden' || cs.overflow === 'clip') {
                            el.style.setProperty('overflow-y', 'auto', 'important');
                            el.style.setProperty('overflow', 'auto', 'important');
                        }
                        if (cs.position === 'fixed') {
                            el.style.setProperty('position', 'static', 'important');
                        }
                    });
                    const ot = document.getElementById('onetrust-consent-sdk');
                    if (ot && ot.classList.contains('show-banner')) {
                        ot.classList.remove('show-banner');
                    }
                    document.querySelectorAll('.onetrust-pc-dark-filter, .ot-fade-in').forEach(el => {
                        el.style.setProperty('display', 'none', 'important');
                    });
                };

                const scheduleScrollUnlock = () => {
                    unlockScrollAfterConsent();
                    setTimeout(unlockScrollAfterConsent, 250);
                    setTimeout(unlockScrollAfterConsent, 1000);
                };

                const trySelectorsOnRoot = (root) => {
                    for (const sel of CONSENT_SELECTORS) {
                        try {
                            const el = root.querySelector(sel);
                            if (el && el.offsetParent !== null) {
                                el.click();
                                console.log('[Horizon] Consent dismissed via selector:', sel);
                                window.__horizonConsentDismissed = true;
                                scheduleScrollUnlock();
                                return true;
                            }
                        } catch(e) {}
                    }
                    return false;
                };

                const CONSENT_CONTAINERS = '[id*=""consent"" i], [class*=""consent"" i], [id*=""cookie"" i], [class*=""cookie"" i], [id*=""gdpr"" i], [class*=""gdpr"" i], [aria-modal=""true""], dialog[open]';
                const tryKeywordsOnRoot = (root) => {
                    const containers = root.querySelectorAll ? root.querySelectorAll(CONSENT_CONTAINERS) : [];
                    for (const container of containers) {
                        const candidates = container.querySelectorAll(
                            'button, [role=""button""], input[type=""button""], input[type=""submit""]'
                        );
                        for (const el of candidates) {
                            const text = (el.textContent || el.value || '').trim().toLowerCase();
                            if (!text || text.length > 80) continue;
                            if (REJECT_KEYWORDS.some(kw => text === kw || text.startsWith(kw))) {
                                el.click();
                                console.log('[Horizon] Consent dismissed via keyword:', text);
                                window.__horizonConsentDismissed = true;
                                scheduleScrollUnlock();
                                return true;
                            }
                        }
                    }
                    return false;
                };

                // Check selectors and scoped consent containers without crawling all Shadow DOMs
                const rejectConsent = () => {
                    if (window.__horizonConsentDismissed) return;
                    if (trySelectorsOnRoot(document) || tryKeywordsOnRoot(document)) return;
                };

                // ── YouTube 'Video paused, continue watching?' suppressor ────────────
                const suppressYtPause = () => {
                    if (!isYouTube) return;
                    document.querySelectorAll(
                        '.ytp-pause-overlay, .ytp-pause-overlay-container'
                    ).forEach(el => el.remove());
                };

                // MutationObserver: runs only during initial 5s consent window so pages never suffer ongoing DOM observer overhead
                let _mutationDebounceTimer = null;
                let _consentAttempts = 0;
                const runScheduledChecks = () => {
                    if (isYouTube) {
                        suppressYtPause();
                        manageAds();
                    }
                    if (!window.__horizonConsentDismissed && _consentAttempts < 4) {
                        _consentAttempts++;
                        rejectConsent();
                    } else {
                        window.__horizonConsentDismissed = true;
                        if (!isYouTube) {
                            try { masterObserver.disconnect(); } catch(e) {}
                        }
                    }
                };

                const masterObserver = new MutationObserver(() => {
                    if (_mutationDebounceTimer) return;
                    _mutationDebounceTimer = setTimeout(() => {
                        _mutationDebounceTimer = null;
                        runScheduledChecks();
                    }, 500);
                });

                const startObserver = () => {
                    if (!document.documentElement) return;
                    masterObserver.observe(document.documentElement, { childList: true, subtree: true });
                    runScheduledChecks();
                    setTimeout(() => {
                        window.__horizonConsentDismissed = true;
                        try { masterObserver.disconnect(); } catch(e) {}
                    }, 5000);
                };

                if (document.readyState === 'loading') {
                    document.addEventListener('DOMContentLoaded', startObserver, { once: true });
                } else {
                    startObserver();
                }

                // ── Q key → Picture-in-Picture ───────────────────────────────────────
                document.addEventListener('keydown', (e) => {
                    if (e.key.toLowerCase() !== 'q') return;
                    const active = document.activeElement;
                    const tag = active?.tagName?.toLowerCase?.() ?? '';
                    if (tag === 'input' || tag === 'textarea' || active?.isContentEditable) return;
                    const target = Array.from(document.querySelectorAll('video'))
                        .find(v => !v.paused && v.readyState > 2)
                        || document.querySelector('video');
                    if (!target) return;
                    document.pictureInPictureElement
                        ? document.exitPictureInPicture().catch(()=>{})
                        : target.requestPictureInPicture().catch(()=>{});
                });

                document.addEventListener('wheel', (e) => {
                    if (e.altKey) {
                        e.preventDefault();
                        const boost = 5;
                        let node = e.target;
                        let handled = false;
                        while (node && node !== document.body && node !== document.documentElement) {
                            const style = window.getComputedStyle(node);
                            if ((style.overflowY === 'auto' || style.overflowY === 'scroll') && node.scrollHeight > node.clientHeight) {
                                const start = node.scrollTop;
                                node.scrollTop += e.deltaY * boost;
                                if (node.scrollTop !== start) { handled = true; break; }
                            }
                            node = node.parentElement;
                        }
                        if (!handled) { window.scrollBy(0, e.deltaY * boost); }
                    }
                }, { passive: false });

                document.addEventListener('keydown', (e) => {
                    if (!e.altKey) return;
                    if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return;
                    e.preventDefault();
                    const boost = 5;
                    const step  = 100;
                    const delta = e.key === 'ArrowDown' ? step : -step;
                    let node = document.activeElement || document.body;
                    let handled = false;
                    while (node && node !== document.body && node !== document.documentElement) {
                        const style = window.getComputedStyle(node);
                        if ((style.overflowY === 'auto' || style.overflowY === 'scroll') && node.scrollHeight > node.clientHeight) {
                            const start = node.scrollTop;
                            node.scrollTop += delta * boost;
                            if (node.scrollTop !== start) { handled = true; break; }
                        }
                        node = node.parentElement;
                    }
                    if (!handled) { window.scrollBy(0, delta * boost); }
                });

            })();
        ";

        var _regAutomation = MainWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(automationScript.Replace("__HZ_MUSIC_HOST__", MusicSites.JsHostTest));
        var _regPrint      = MainWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"
(function() {
    var _origPrint = window.print;
    window.print = function() {
        window.chrome?.webview?.postMessage({ type: 'horizonPrint' });
    };
})();
");
        InitializeCardAutofill();
        MainWebView.CoreWebView2.WebMessageReceived += async (s, msg) =>
        {
            try
            {
                var obj = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(msg.WebMessageAsJson);
                if (obj.ValueKind == System.Text.Json.JsonValueKind.String)
                    obj = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(obj.GetString() ?? "{}");
                string? msgType = obj.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (msgType == "vault_save")
                {
                    string svTitle = obj.TryGetProperty("title", out var tv) ? tv.GetString() ?? "" : "";
                    string svUrl   = obj.TryGetProperty("url",   out var uv) ? uv.GetString() ?? "" : "";
                    string svUser  = obj.TryGetProperty("user",  out var un) ? un.GetString() ?? "" : "";
                    string svPass  = obj.TryGetProperty("pass",  out var pw) ? pw.GetString() ?? "" : "";
                    if (!string.IsNullOrEmpty(svPass))
                        Dispatcher.Invoke(() => ShowSavePasswordBar(svTitle, svUrl, svUser, svPass));
                }
                else if (msgType != null && msgType.StartsWith("card_"))
                {
                    HandleCardMessage(null, obj, msg.Source);
                }
                else if (msgType == "horizonPrint")
                {
                    await Dispatcher.InvokeAsync(async () =>
                    {
                        string title = _tabViewModel?.Title ?? "";
                        string url   = MainWebView.Source?.ToString() ?? "";

                        string name = title;
                        if (string.IsNullOrWhiteSpace(name) || name.Equals("index", StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                var seg = new Uri(url).AbsolutePath.TrimEnd('/');
                                name = System.IO.Path.GetFileNameWithoutExtension(seg);
                            }
                            catch { }
                        }
                        foreach (var ch in System.IO.Path.GetInvalidFileNameChars())
                            name = name.Replace(ch, '_');
                        if (string.IsNullOrWhiteSpace(name)) name = "document";

                        string? pickedPdfPath = ResolveDownloadTarget(name + ".pdf");
                        if (pickedPdfPath == null) return;
                        string pdfPath = pickedPdfPath;
                        int n = 1;
                        while (string.IsNullOrEmpty(pdfPath))
                            pdfPath = System.IO.Path.Combine(SettingsService.Current.DownloadsPath, $"{name} ({n++}).pdf");

                        try
                        {
                            await MainWebView.CoreWebView2.PrintToPdfAsync(pdfPath, null);
                            LogService.Write("PDF", $"Printed to PDF: {pdfPath}");
                        }
                        catch (Exception ex)
                        {
                            LogService.Write("PDF", $"PrintToPdf failed: {ex.Message}");
                        }
                    });
                }
                else if (msgType == "google_account_switch")
                {
                    string swEmail = obj.TryGetProperty("email", out var swEm) ? swEm.GetString() ?? "" : "";
                    if (!string.IsNullOrEmpty(swEmail))
                    {
                        SettingsService.Current.DefaultGoogleAccountEmail = swEmail;
                        if (obj.TryGetProperty("order", out var swOrd))
                        {
                            var newOrder = new List<string>();
                            foreach (var item in swOrd.EnumerateArray())
                            { string? e = item.GetString(); if (e != null) newOrder.Add(e); }
                            SettingsService.Current.GoogleAccountOrder = newOrder;
                        }
                        SettingsService.Save();
                        // Navigate to Google's AccountChooser so the browser session actually
                        // switches. WebView2 persists cookies, so after restart the chosen
                        // account stays active \u2014 fixing the "resets to account 1" bug.
                        string switchUrl = "https://accounts.google.com/AccountChooser" +
                            $"?Email={Uri.EscapeDataString(swEmail)}&continue=https://www.google.com/";
                        MainWebView?.CoreWebView2?.Navigate(switchUrl);
                    }
                }
                else if (msgType == "google_account_order")
                {
                    if (obj.TryGetProperty("order", out var ordArr))
                    {
                        var newOrder = new List<string>();
                        foreach (var item in ordArr.EnumerateArray())
                        { string? e = item.GetString(); if (e != null) newOrder.Add(e); }
                        SettingsService.Current.GoogleAccountOrder = newOrder;
                        SettingsService.Save();
                    }
                }
                else if (msgType == "account_switcher_move")
                {
                    if (obj.TryGetProperty("x", out var xv) && obj.TryGetProperty("y", out var yv))
                    {
                        SettingsService.Current.AccountSwitcherButtonX = xv.GetDouble();
                        SettingsService.Current.AccountSwitcherButtonY = yv.GetDouble();
                        SettingsService.Save();
                    }
                }
                else if (msgType == "hzHintToggle")
                {
                    bool sticky = obj.TryGetProperty("sticky", out var sv) && sv.GetBoolean();
                    Dispatcher.Invoke(() => KeyboardNavToggleRequested?.Invoke(this, sticky));
                }
                else if (msgType == "hzHintKey")
                {
                    string? key = obj.TryGetProperty("key", out var kv) ? kv.GetString() : null;
                    if (!string.IsNullOrEmpty(key))
                    {
                        Dispatcher.Invoke(() => KeyboardNavKeyReceived?.Invoke(this, key));
                    }
                }
                else if (msgType == "hzHintExited")
                {
                    Dispatcher.Invoke(() => KeyboardNavExited?.Invoke(this, EventArgs.Empty));
                }
                else if (msgType == "CWS_NATIVE_INSTALL_CLICK")
                {
                    string extId = obj.TryGetProperty("extensionId", out var eid) ? eid.GetString() ?? "" : "";
                    string extTitle = obj.TryGetProperty("title", out var et) ? et.GetString() ?? "" : "";
                    string storeUrl = obj.TryGetProperty("url", out var eu) ? eu.GetString() ?? "" : "";
                    if (string.IsNullOrEmpty(storeUrl)) storeUrl = MainWebView?.Source?.ToString() ?? "";
                    var storeInfo = ExtensionInstaller.Detect(storeUrl);
                    if (!string.IsNullOrEmpty(extId) && string.IsNullOrEmpty(storeInfo.ExtensionId))
                    {
                        storeInfo = new StorePageInfo
                        {
                            Kind = StorePageInfo.StoreKind.Chrome,
                            ExtensionId = extId,
                            Name = !string.IsNullOrWhiteSpace(extTitle) ? extTitle : extId
                        };
                    }
                    else if (!string.IsNullOrWhiteSpace(extTitle) && storeInfo.IsStorePage && (storeInfo.Name == "Chrome Extension" || string.IsNullOrWhiteSpace(storeInfo.Name)))
                    {
                        storeInfo = new StorePageInfo
                        {
                            Kind = storeInfo.Kind,
                            ExtensionId = storeInfo.ExtensionId,
                            Name = extTitle
                        };
                    }

                    if (storeInfo.IsStorePage)
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            var owner = Window.GetWindow(this);
                            var dlg = new ExtensionInstallDialog(
                                storeInfo,
                                MainWebView?.CoreWebView2?.Profile,
                                (installedRecord) =>
                                {
                                    LogService.Write("EXT", $"Installed extension via native overlay: {installedRecord.Name} ({installedRecord.Id})");
                                },
                                owner);
                            dlg.ShowDialog();
                        });
                    }
                }
            }
            catch { }
        };

        // \u2500\u2500 chrome.downloads shim \u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500
        // WebView2 does not implement the chrome.downloads extension API.
        // Extensions like CRX Extractor call chrome.downloads.download({url,filename})
        // to save files; without this shim those calls silently fail and the user
        // sees "Download interrupted".
        // We replace chrome.downloads.download with a function that performs the
        // same fetch + <a download> trick a web page would use, which DOES route
        // through CoreWebView2's DownloadStarting pipeline where our CRX intercept
        // (and normal download tracking) then takes over.
        var _regCards = MainWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(CardDetectionScript.Source);
        var _regVault = MainWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"    
(function() {
    'use strict';
    if (window.__horizonVaultWired) return;
    window.__horizonVaultWired = true;

    function tryCapture(form) {
        var inputs = Array.from(form.querySelectorAll('input'));
        var passInput = inputs.find(function(i) { return i.type === 'password' && i.value; });
        if (!passInput) return;
        var userInput = null;
        var idx = inputs.indexOf(passInput);
        for (var i = idx - 1; i >= 0; i--) {
            var tp = inputs[i].type;
            if (tp === 'text' || tp === 'email' || tp === 'tel') { userInput = inputs[i]; break; }
        }
        try {
            window.chrome.webview.postMessage(JSON.stringify({
                type:  'vault_save',
                title: document.title,
                url:   window.location.href,
                user:  userInput ? userInput.value : '',
                pass:  passInput.value
            }));
        } catch(e) {}
    }

    document.addEventListener('submit', function(e) {
        if (e.target && e.target.tagName === 'FORM') tryCapture(e.target);
    }, true);

    document.addEventListener('click', function(e) {
        var btn = e.target && e.target.closest
            ? e.target.closest('button[type=""submit""], input[type=""submit""]') : null;
        if (!btn) return;
        var form = btn.form || btn.closest('form');
        if (form) tryCapture(form);
    }, true);
})();
");

        await Task.WhenAll(
            _regAutomation,
            _regPrint,
            _regVault,
            _regCards,
            MainWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                Horizon.Stealth.Core.ExtensionPolyfillService.GetUniversalPolyfillScript()),
            MainWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(KeyboardNavigationScript.GetScript()));

        Horizon.Stealth.Core.ExtensionNetworkProxyService.Attach(MainWebView.CoreWebView2);
    }

    /// <summary>
    /// Toggles the keyboard navigation hint overlay on the active webpage.
    /// </summary>
    public void ToggleKeyboardNavigation(bool sticky = false)
    {
        try
        {
            if (MainWebView?.CoreWebView2 != null)
            {
                MainWebView.Focus();
                string code = $"window.__hzToggleHints?.({(sticky ? "true" : "false")});";
                _ = MainWebView.CoreWebView2.ExecuteScriptAsync(code);
            }
        }
        catch (Exception ex)
        {
            LogService.Debug("keyboard_nav", () => $"Toggle failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Forwards a typed character/key to the in-page hint processor.
    /// </summary>
    public void SendKeyboardNavKey(string key)
    {
        try
        {
            if (MainWebView?.CoreWebView2 != null)
            {
                string json = System.Text.Json.JsonSerializer.Serialize(key);
                _ = MainWebView.CoreWebView2.ExecuteScriptAsync($"window.__hzHandleKey?.({json});");
            }
        }
        catch { }
    }

    /// <summary>
    /// Dismisses any active keyboard navigation hints in the page.
    /// </summary>
    public void DismissKeyboardNavigation()
    {
        try
        {
            if (MainWebView?.CoreWebView2 != null)
            {
                _ = MainWebView.CoreWebView2.ExecuteScriptAsync("window.__hzExitHints?.();");
            }
        }
        catch { }
    }

    /// <summary>
    /// Applies the tab's language preference via the CDP Emulation API.
    /// Call this after navigation completes and whenever Language changes.
    /// </summary>
    public async Task ApplyLanguageAsync(string languageTag)
    {
        if (MainWebView?.CoreWebView2 == null || string.IsNullOrEmpty(languageTag)) return;
        try
        {
            string ua = MainWebView.CoreWebView2.Settings.UserAgent;
            await MainWebView.CoreWebView2.CallDevToolsProtocolMethodAsync(
                "Emulation.setUserAgentOverride",
                $"{{\"userAgent\":\"{ua}\",\"acceptLanguage\":\"{languageTag}\"}}");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.ApplyLanguage");
        }
    }

    // ── Media control public API ─────────────────────────────────────────────
    /// <summary>Mute or unmute this tab's audio.</summary>
    public void SetMuted(bool muted)
    {
        if (MainWebView?.CoreWebView2 == null) return;
        try { MainWebView.CoreWebView2.IsMuted = muted; } catch { }
    }

    /// <summary>Toggle mute state.</summary>
    public void ToggleMute()
    {
        if (MainWebView?.CoreWebView2 == null) return;
        try { MainWebView.CoreWebView2.IsMuted = !MainWebView.CoreWebView2.IsMuted; } catch { }
    }

    private void CoreWebView2_ContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var env = MainWebView.CoreWebView2.Environment;

        // ── Selected text → Search & Translate ──────────────────────────────
        if (e.ContextMenuTarget.HasSelection)
        {
            string sel = e.ContextMenuTarget.SelectionText ?? "";
            if (!string.IsNullOrWhiteSpace(sel))
            {
                string displayText = sel.Length > 28 ? sel[..28] + "\u2026" : sel;

                var searchItem = env.CreateContextMenuItem(
                    $"Search for \"{displayText}\"", null, CoreWebView2ContextMenuItemKind.Command);
                searchItem.CustomItemSelected += (s, args) =>
                {
                    string searchUrl = BuildSearchUrl(sel);
                    Dispatcher.Invoke(() => OnNewTabRequested(searchUrl));
                };

                var translateItem = env.CreateContextMenuItem(
                    $"Translate \"{displayText}\"", null, CoreWebView2ContextMenuItemKind.Command);
                translateItem.CustomItemSelected += (s, args) =>
                {
                    string translateUrl =
                        $"https://translate.google.com/?sl=auto&tl=en&text={Uri.EscapeDataString(sel)}&op=translate";
                    Dispatcher.Invoke(() => OnNewTabRequested(translateUrl));
                };

                var selSep = env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator);

                // Insert: [Search, Translate, ----, …rest…]
                e.MenuItems.Insert(0, selSep);
                e.MenuItems.Insert(0, translateItem);
                e.MenuItems.Insert(0, searchItem);
            }
        }

        // ── Image context: modern download / copy / open actions ─────────────
        if (e.ContextMenuTarget.Kind == CoreWebView2ContextMenuTargetKind.Image &&
            !string.IsNullOrWhiteSpace(e.ContextMenuTarget.SourceUri))
        {
            string imgUri = e.ContextMenuTarget.SourceUri;
            string imgPage = MainWebView.CoreWebView2.Source ?? "";
            var core = MainWebView.CoreWebView2;

            // Replace the stock "Copy image" / "Open image in new tab" with our own versions.
            for (int i = e.MenuItems.Count - 1; i >= 0; i--)
            {
                var mi = e.MenuItems[i];
                string label = mi.Label ?? "";
                if (mi.Name == "copyImage" || mi.Name == "openImageInNewTab" ||
                    label.StartsWith("Copy image", StringComparison.OrdinalIgnoreCase) &&
                        !label.Contains("link", StringComparison.OrdinalIgnoreCase) &&
                        !label.Contains("address", StringComparison.OrdinalIgnoreCase) ||
                    label.StartsWith("Open image in", StringComparison.OrdinalIgnoreCase))
                    e.MenuItems.RemoveAt(i);
            }

            var openImgItem = env.CreateContextMenuItem(
                "Open Image in New Tab", null, CoreWebView2ContextMenuItemKind.Command);
            openImgItem.CustomItemSelected += (s, args) =>
                Dispatcher.Invoke(() => OnNewTabRequested(imgUri));

            var copyImgItem = env.CreateContextMenuItem(
                "Copy Image", null, CoreWebView2ContextMenuItemKind.Command);
            copyImgItem.CustomItemSelected += (s, args) =>
                _ = Dispatcher.InvokeAsync(() => ImageActionService.CopyFullResolutionAsync(core, imgUri, imgPage));

            var downloadCopyItem = env.CreateContextMenuItem(
                "Download Image && Copy to Clipboard", null, CoreWebView2ContextMenuItemKind.Command);
            downloadCopyItem.CustomItemSelected += (s, args) =>
                _ = Dispatcher.InvokeAsync(() => ImageActionService.RunWithWaitPopupAsync(
                    "Downloading image\u2026",
                    async () =>
                    {
                        string? saved = await DownloadContextMediaAsync(imgUri, "image");
                        if (string.IsNullOrEmpty(saved) || !System.IO.File.Exists(saved))
                            throw new InvalidOperationException("The download did not complete.");
                        await ImageActionService.CopyFileToClipboardAsync(saved);
                    },
                    "Image downloaded and copied."));

            var downloadItem = env.CreateContextMenuItem(
                "Download Image", null, CoreWebView2ContextMenuItemKind.Command);
            downloadItem.CustomItemSelected += (s, args) =>
                _ = DownloadContextMediaAsync(imgUri, "image");

            e.MenuItems.Insert(0, env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
            if (Uri.TryCreate(imgUri, UriKind.Absolute, out var searchImgUri) && (searchImgUri.Scheme == Uri.UriSchemeHttp || searchImgUri.Scheme == Uri.UriSchemeHttps))
            {
                var searchImgItem = env.CreateContextMenuItem(
                    "Search Image with Google", null, CoreWebView2ContextMenuItemKind.Command);
                searchImgItem.CustomItemSelected += (s, args) =>
                    Dispatcher.Invoke(() => OnNewTabRequested("https://lens.google.com/uploadbyurl?url=" + Uri.EscapeDataString(imgUri)));
                e.MenuItems.Insert(0, searchImgItem);
            }
            e.MenuItems.Insert(0, downloadCopyItem);
            e.MenuItems.Insert(0, downloadItem);
            e.MenuItems.Insert(0, copyImgItem);
            e.MenuItems.Insert(0, openImgItem);
        }

        // ── Video/Audio context: Download Video / Download Audio ────────────
        if (e.ContextMenuTarget.Kind == CoreWebView2ContextMenuTargetKind.Video ||
            e.ContextMenuTarget.Kind == CoreWebView2ContextMenuTargetKind.Audio)
        {
            bool isVideo = e.ContextMenuTarget.Kind == CoreWebView2ContextMenuTargetKind.Video;
            string label = isVideo ? "Download Video" : "Download Audio";
            string kind  = isVideo ? "video" : "audio";
            var loc      = e.Location;
            string srcUri = e.ContextMenuTarget.SourceUri;

            var downloadMediaItem = env.CreateContextMenuItem(
                label, null, CoreWebView2ContextMenuItemKind.Command);

            downloadMediaItem.CustomItemSelected += (s, args) =>
                _ = DownloadMediaElementAsync(srcUri, loc, kind);

            e.MenuItems.Insert(0, downloadMediaItem);
        }

        // ── Link context: Open Link in New Tab ───────────────────────────────
        if (e.ContextMenuTarget.HasLinkUri && !string.IsNullOrEmpty(e.ContextMenuTarget.LinkUri))
        {
            string linkUri = e.ContextMenuTarget.LinkUri;

            var openLinkItem = env.CreateContextMenuItem(
                "Open Link in New Tab", null, CoreWebView2ContextMenuItemKind.Command);
            openLinkItem.CustomItemSelected += (s, args) =>
                Dispatcher.Invoke(() => OnNewTabRequested(linkUri));

            var copyLinkItem = env.CreateContextMenuItem(
                "Copy Link Address", null, CoreWebView2ContextMenuItemKind.Command);
            copyLinkItem.CustomItemSelected += (s, args) =>
                Dispatcher.Invoke(() => Clipboard.SetText(linkUri));

            var linkSep = env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator);

            e.MenuItems.Insert(0, linkSep);
            e.MenuItems.Insert(0, copyLinkItem);
            e.MenuItems.Insert(0, openLinkItem);
        }

        // ── Page context: Copy URL & View Source ─────────────────────────────
        if (e.ContextMenuTarget.Kind == CoreWebView2ContextMenuTargetKind.Page)
        {
            string pageUrl = MainWebView.CoreWebView2.Source ?? "";

            var copyUrlItem = env.CreateContextMenuItem(
                "Copy Page URL", null, CoreWebView2ContextMenuItemKind.Command);
            copyUrlItem.CustomItemSelected += (s, args) =>
            {
                if (!string.IsNullOrEmpty(pageUrl))
                    Dispatcher.Invoke(() => Clipboard.SetText(pageUrl));
            };

            var viewSourceItem = env.CreateContextMenuItem(
                "View Page Source", null, CoreWebView2ContextMenuItemKind.Command);
            viewSourceItem.CustomItemSelected += (s, args) =>
                Dispatcher.Invoke(() => OnNewTabRequested("view-source:" + pageUrl));

            var pageSep = env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator);

            e.MenuItems.Add(pageSep);
            e.MenuItems.Add(copyUrlItem);
            e.MenuItems.Add(viewSourceItem);
        }

        // ── Always: Open Downloads Manager ───────────────────────────────────
        var dlSep = env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator);
        var downloadsItem = env.CreateContextMenuItem(
            "Open Downloads", null, CoreWebView2ContextMenuItemKind.Command);
        downloadsItem.CustomItemSelected += (s, args) =>
            Dispatcher.Invoke(() => OnNewTabRequested("edge://downloads"));

        e.MenuItems.Add(dlSep);
        e.MenuItems.Add(downloadsItem);
    }

    /// <summary>
    /// Downloads a directly-addressable media URL (image, or a video/audio element
    /// with a resolvable src) via MediaDownloadService — a plain server-side HTTP
    /// fetch, so it isn't subject to the browser's same-origin "download" attribute
    /// restriction the old JS anchor-click approach hit on cross-origin images.
    /// </summary>
    public async Task<string?> DownloadContextMediaAsync(string uri, string mediaKind)
    {
        if (string.IsNullOrWhiteSpace(uri) ||
            !(uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
              uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            Dispatcher.Invoke(() => MessageBox.Show(
                "Could not detect a downloadable source for this item.",
                "Horizon \u2014 Download", MessageBoxButton.OK, MessageBoxImage.Warning));
            return null;
        }

        using var service = new MediaDownloadService();
        var sw = Stopwatch.StartNew();
        long lastBytes = 0;
        double lastElapsedSecs = 0;

        void OnProgress(MediaDownloadProgress p)
        {
            double elapsed = sw.Elapsed.TotalSeconds;
            double intervalSecs = Math.Max(elapsed - lastElapsedSecs, 0.05);
            double deltaBytes = Math.Max(p.BytesReceived - lastBytes, 0);
            double speedMBs = deltaBytes / intervalSecs / (1024.0 * 1024.0);
            lastBytes = p.BytesReceived;
            lastElapsedSecs = elapsed;

            double progress = p.TotalBytes > 0 ? (double)p.BytesReceived / p.TotalBytes : 0;
            int etaSecs = (speedMBs > 0.01 && p.TotalBytes > 0)
                ? (int)((p.TotalBytes - p.BytesReceived) / (speedMBs * 1024 * 1024))
                : 0;

            Dispatcher.Invoke(() => DownloadProgressChanged?.Invoke(this,
                new DownloadInfo(progress, p.FilePath, false, speedMBs, etaSecs, uri)));
        }

        string? referer = null;
        string? userAgent = null;
        string? cookieHeader = null;
        try
        {
            var core = MainWebView.CoreWebView2;
            referer = core.Source;
            userAgent = core.Settings.UserAgent;
            var cookies = await core.CookieManager.GetCookiesAsync(uri);
            if (cookies.Count > 0)
                cookieHeader = string.Join("; ", cookies.ConvertAll(c => $"{c.Name}={c.Value}"));
        }
        catch (Exception ex)
        {
            LogService.Write("MEDIA", $"Request context unavailable: {ex.Message}");
        }

        bool ok = await service.DownloadDirectFileAsync(uri, mediaKind, OnProgress,
            referer: referer, userAgent: userAgent, cookieHeader: cookieHeader);
        if (!ok && !service.Cancelled)
            ImageActionService.FlashStatus("Download failed. See the log for details.", 3500);
        if (!ok && string.IsNullOrEmpty(service.LastResolvedPath)) return null;

        string finalPath = service.LastResolvedPath ?? "";
        Dispatcher.Invoke(() => DownloadProgressChanged?.Invoke(this,
            new DownloadInfo(ok ? 1.0 : 0.0, finalPath, true, 0, 0, uri)));

        LogService.Write("MEDIA", $"Context-menu {mediaKind} download {(ok ? "succeeded" : "failed")}: {uri}");
        return ok ? finalPath : null;
    }

    /// <summary>
    /// Video/Audio context-menu targets. If WebView2 didn't supply a SourceUri
    /// (common for players that swap the src dynamically), fall back to reading
    /// the actual playing element at the click point via JS, then hand off to the
    /// same direct-download path used for images.
    /// </summary>
    private async Task DownloadMediaElementAsync(string sourceUri, System.Drawing.Point clickLocation, string mediaKind)
    {
        string uri = sourceUri;

        if (string.IsNullOrWhiteSpace(uri))
        {
            try
            {
                string script =
                    $"(function(){{var el=document.elementFromPoint({clickLocation.X},{clickLocation.Y});" +
                    "if(!el) return ''; var m = el.closest('video, audio'); if(!m) return '';" +
                    "if(m.currentSrc) return m.currentSrc; var s=m.querySelector('source'); return s ? s.src : '';})();";

                string raw = await MainWebView.CoreWebView2.ExecuteScriptAsync(script);
                uri = JsonSerializer.Deserialize<string>(raw) ?? "";
            }
            catch (Exception ex)
            {
                LogService.Write("MEDIA", $"Media source resolution failed: {ex.Message}");
            }
        }

        await DownloadContextMediaAsync(uri, mediaKind);
    }

    private async Task TryDetectGoogleAccountsAsync()
    {
        try
        {
            string url = MainWebView?.Source?.ToString() ?? "";
            LogService.Write("GACCT", $"DetectCalled \u2014 url={url}");
            if (!url.Contains("google.com", StringComparison.OrdinalIgnoreCase)) return;

            var cookieManager = MainWebView?.CoreWebView2?.CookieManager;
            if (cookieManager == null) return;

            var wv2Cookies = await cookieManager.GetCookiesAsync("https://accounts.google.com");
            if (wv2Cookies == null || wv2Cookies.Count == 0)
            {
                LogService.Write("GACCT", "No cookies found for accounts.google.com");
                return;
            }

            string cookieHeader = string.Join("; ", wv2Cookies.Select(c => $"{c.Name}={c.Value}"));

            using var http = new System.Net.Http.HttpClient();
            http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie",      cookieHeader);
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",  "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
            http.DefaultRequestHeaders.TryAddWithoutValidation("Origin",      "https://accounts.google.com");
            http.DefaultRequestHeaders.TryAddWithoutValidation("Referer",     "https://accounts.google.com/");
            http.DefaultRequestHeaders.TryAddWithoutValidation("X-Same-Domain", "1");
            http.DefaultRequestHeaders.TryAddWithoutValidation("Accept",      "*/*");

            string response = await http.GetStringAsync("https://accounts.google.com/ListAccounts?gpsia=1&source=ogb");
            LogService.Write("GACCT", $"Response ({response.Length} chars): {response.Substring(0, Math.Min(response.Length, 300))}");

            // Response is HTML wrapping: window.parent.postMessage('JSON', 'origin')
            // JSON uses \xNN hex escapes — extract and unescape it
            int msgStart = response.IndexOf("postMessage('");
            if (msgStart < 0) { LogService.Write("GACCT", "postMessage not found"); return; }
            msgStart += "postMessage('".Length;
            int msgEnd = response.LastIndexOf("', '");
            if (msgEnd <= msgStart) { LogService.Write("GACCT", "postMessage end not found"); return; }

            string escaped = response.Substring(msgStart, msgEnd - msgStart);
            string json = System.Text.RegularExpressions.Regex.Replace(escaped, @"\\x([0-9a-fA-F]{2})",
                m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            json = json.Replace("\\/", "/");

            LogService.Write("GACCT", $"Parsed JSON: {json.Substring(0, Math.Min(json.Length, 300))}");

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Array || root.GetArrayLength() < 2) return;

            // Format: ["gaia.l.a.r", [["gaia.l.a", idx, "Name", "email", "avatarUrl", ...], ...]]
            var accounts = new List<GoogleBrowserAccount>();
            foreach (var entry in root[1].EnumerateArray())
            {
                if (entry.ValueKind != System.Text.Json.JsonValueKind.Array || entry.GetArrayLength() < 4) continue;

                string name   = entry[2].ValueKind == System.Text.Json.JsonValueKind.String ? entry[2].GetString() ?? "" : "";
                string email  = entry[3].ValueKind == System.Text.Json.JsonValueKind.String ? entry[3].GetString() ?? "" : "";
                string avatar = entry.GetArrayLength() > 4 && entry[4].ValueKind == System.Text.Json.JsonValueKind.String ? entry[4].GetString() ?? "" : "";

                LogService.Write("GACCT", $"Entry — email='{email}' name='{name}'");
                if (!string.IsNullOrEmpty(email))
                    accounts.Add(new GoogleBrowserAccount { Email = email, Name = name, AvatarUrl = avatar });
            }

            if (!accounts.Any()) { LogService.Write("GACCT", "Parsed 0 accounts"); return; }

            SettingsService.Current.GoogleBrowserAccounts = accounts;
            // Preserve any user-defined order. Only initialise from scratch when empty,
            // or do a safe merge when new accounts appear \u2014 never blow away custom ordering.
            var existingOrder = SettingsService.Current.GoogleAccountOrder;
            var allEmails     = accounts.Select(a => a.Email).ToList();
            if (!existingOrder.Any() || !allEmails.All(e => existingOrder.Contains(e)))
            {
                // Keep the positions of already-ordered accounts; append unknowns at the end.
                var merged = existingOrder.Where(e => allEmails.Contains(e)).ToList();
                foreach (var e in allEmails.Where(e => !merged.Contains(e)))
                    merged.Add(e);
                SettingsService.Current.GoogleAccountOrder = merged;
            }
            SettingsService.Save();
            LogService.Write("GACCT", $"Saved {accounts.Count} browser Google account(s).");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.DetectGoogleAccounts");
        }
    }

    private async Task TryInjectAccountSwitcherAsync()
    {
        try
        {
            string currentUrl = MainWebView?.Source?.ToString() ?? "";
            string homepage   = SettingsService.Current.HomePage;

            // Built-in homepage (data: URI) already has the button baked in by HomePageService
            if (currentUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return;

            // Only inject on the page that is set as the homepage
            bool isHomepage = string.Equals(
                currentUrl.TrimEnd('/'), homepage.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase);
            if (!isHomepage) return;

            var browserAccts = SettingsService.Current.GoogleBrowserAccounts;
            if (!browserAccts.Any()) return;

            var order = SettingsService.Current.GoogleAccountOrder;
            if (order.Count > 0)
                browserAccts = browserAccts
                    .OrderBy(a => { var i = order.IndexOf(a.Email); return i < 0 ? 999 : i; })
                    .ToList();

            string defEmail = SettingsService.Current.DefaultGoogleAccountEmail;
            if (string.IsNullOrEmpty(defEmail)) defEmail = browserAccts[0].Email;

            bool isGoogle = currentUrl.Contains("google.com", StringComparison.OrdinalIgnoreCase);

            // Auto-switch: if on a Google page and the active browser account doesn't
            // match the chosen default, navigate to AccountChooser once per tab lifetime.
            if (isGoogle && !string.IsNullOrEmpty(defEmail) && !_googleDefaultAccountSwitchDone &&
                !currentUrl.Contains("AccountChooser", StringComparison.OrdinalIgnoreCase))
            {
                var activeAcct = SettingsService.Current.GoogleBrowserAccounts.FirstOrDefault()?.Email ?? "";
                if (!string.IsNullOrEmpty(activeAcct) &&
                    !string.Equals(activeAcct, defEmail, StringComparison.OrdinalIgnoreCase))
                {
                    _googleDefaultAccountSwitchDone = true;
                    string switchUrl = "https://accounts.google.com/AccountChooser" +
                        $"?Email={Uri.EscapeDataString(defEmail)}&continue=https://www.google.com/";
                    MainWebView?.CoreWebView2?.Navigate(switchUrl);
                    return;
                }
            }

            string acctJson = System.Text.Json.JsonSerializer.Serialize(
                browserAccts.Select(a => new { email = a.Email, name = a.Name, avatar = a.AvatarUrl }));

            double? bx = SettingsService.Current.AccountSwitcherButtonX;
            double? by = SettingsService.Current.AccountSwitcherButtonY;

            string script = HomePageService.BuildSwitcherScript(
                acctJson, defEmail,
                isGoogle ? "true" : "false",
                bx.HasValue ? bx.Value.ToString("F0") : "null",
                by.HasValue ? by.Value.ToString("F0") : "null");

            if (MainWebView?.CoreWebView2 != null)
                await MainWebView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.AccountSwitcherInject");
        }
    }

    /// <summary>
    /// Builds a search URL for the given query using the same engine as Navigate().
    /// Swap out the return value here if a SearchEngine setting is added to SettingsService.
    /// </summary>
    private static string BuildSearchUrl(string query)
    {
        string template = SettingsService.Current.SearchEngineUrl;
        if (string.IsNullOrWhiteSpace(template) || !template.Contains("{query}"))
            template = "https://www.startpage.com/sp/search?query={query}"; 
        return template.Replace("{query}", Uri.EscapeDataString(query));
    }

    public const string HomeSentinel = "horizon://home";
    public string? ContainerId { get; set; }
    public string? WebAppId { get; set; }   

    public event Action? HomeStateChanged;

    public bool IsHomeActive => NativeHomePage.Visibility == Visibility.Visible;

    // Home is a native overlay, never a real WebView2 navigation entry, so
    // WebView2's own CanGoBack knows nothing about it. This tracks whether
    // the current WebView2 page was reached directly from Home, so Back can
    // fall through to Home once WebView2 itself has nowhere left to go.
    private bool _cameFromHome;

    public bool CanGoBackToHome => _cameFromHome && !IsHomeActive;

    private bool _forwardToSite;

    public bool CanGoForwardToSite => _forwardToSite && IsHomeActive;

    public bool GoForwardOrSite()
    {
        if (CanGoForwardToSite)
        {
            _forwardToSite = false;
            _cameFromHome = true;
            NativeHomePage.Visibility = Visibility.Collapsed;
            MainWebView.Visibility = Visibility.Visible;
            HomeStateChanged?.Invoke();
            return true;
        }

        if (!IsHomeActive && MainWebView?.CanGoForward == true)
            MainWebView.GoForward();

        return false;
    }

    public void GoBackOrHome()
    {
        if (MainWebView?.CanGoBack == true)
        {
            MainWebView.GoBack();
        }
        else if (CanGoBackToHome)
        {
            Navigate(HomeSentinel);
            _forwardToSite = true;
        }
    }

    public void Navigate(string url)
    {
        url = Omnibox.NormalizeInternalBrowserUrl(url);
        LogService.Write("NAVTRACE", $"Navigate({url}) homeActive={IsHomeActive} core={(MainWebView?.CoreWebView2 != null)} pending={_pendingUrl} tabUrl={_tabViewModel?.Url}");
        if (url == HomeSentinel)
            LogService.Write("NAVTRACE", "Navigate(HomeSentinel) stack:\n" + Environment.StackTrace);
        if (url == HomeSentinel)
        {
            LogService.Debug("nav", () => "Navigate(HomeSentinel) stack:\n" + Environment.StackTrace);
            _cameFromHome = false;
            _forwardToSite = false;
            MainWebView.Visibility = Visibility.Collapsed;
            NativeHomePage.Visibility = Visibility.Visible;
            HomeStateChanged?.Invoke();
            return;
        }

        if (IsHomeActive) _cameFromHome = true;
        _forwardToSite = false;
        NativeHomePage.Visibility = Visibility.Collapsed;
        MainWebView.Visibility = Visibility.Visible;
        HomeStateChanged?.Invoke();

        if (!Omnibox.IsDirectNavigationScheme(url))
        {
            if (!url.Contains(" ") && (url.Contains(".") || url.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)))
                url = "https://" + url;
            else
                url = BuildSearchUrl(url);
        }

        if (MainWebView == null || _recoveringBrowserProcess)
        {
            _pendingUrl = url;
            return;
        }

        if (_processCrashed || IsCrashLoopHalted)
        {
            _processCrashed = false;
            _recoveringBrowserProcess = false;
            IsCrashLoopHalted = false;
            _crashTimes.Clear();
            CrashIsolationOverlay.Visibility = Visibility.Collapsed;
            if (!IsHomeActive)
                MainWebView.Visibility = Visibility.Visible;
        }

        try
        {
            if (MainWebView.CoreWebView2 == null)
            {
                _pendingUrl = url;
                _ = EnsureInitializedAsync(forceInit: true);
                return;
            }

            if (_referrerHints.TryRemove(url, out var hintedReferrer))
            {
                var refReq = MainWebView.CoreWebView2.Environment.CreateWebResourceRequest(
                    url, "GET", null, "Referer: " + hintedReferrer);
                MainWebView.CoreWebView2.NavigateWithWebResourceRequest(refReq);
                LogService.Write("POPUP", $"Navigated with Referer: {hintedReferrer}");
            }
            else
            {
                MainWebView.CoreWebView2.Navigate(url);
            }
        }
        catch (InvalidOperationException)
        {
            LogService.Write("CRASH", "Navigate() hit a dead WebView2 process, queuing reinit.");
            _processCrashed = true;
            _recoveringBrowserProcess = true;
            _pendingUrl = url;
            _ = RecoverFromCrashAsync();
        }
    }

    private async Task RecoverFromCrashAsync()
    {
        try
        {
            await Task.Delay(300);

            string? urlToRestore = _pendingUrl;
            _initialNavIssued = false;
            if (string.IsNullOrEmpty(urlToRestore))
            {
                try { urlToRestore = MainWebView.Source?.ToString(); } catch { }
            }
            _pendingUrl = null;

            if (MainWebView.Parent is Panel parentPanel)
            {
                int index = parentPanel.Children.IndexOf(MainWebView);

                try { MainWebView.Dispose(); } catch { }

                var freshWebView = new Microsoft.Web.WebView2.Wpf.WebView2();
                freshWebView.DefaultBackgroundColor = System.Drawing.Color.White;
                Grid.SetRow(freshWebView, Grid.GetRow(MainWebView));

                if (index >= 0)
                {
                    parentPanel.Children.RemoveAt(index);
                    parentPanel.Children.Insert(index, freshWebView);
                }
                else
                {
                    parentPanel.Children.Remove(MainWebView);
                    parentPanel.Children.Add(freshWebView);
                }

                MainWebView = freshWebView;
            }
            else
            {
                try { MainWebView.Dispose(); } catch { }
            }

            _processCrashed = false;
            _recoveringBrowserProcess = false;
            IsCrashLoopHalted = false;
            CrashIsolationOverlay.Visibility = Visibility.Collapsed;

            if (!string.IsNullOrEmpty(urlToRestore))
                _pendingUrl = urlToRestore;

            InitializeAsync();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.RecoverFromCrashAsync");
        }
    }

    /// <summary>
    /// Explicit teardown for the tab view: unsubscribes CoreWebView2 events,
    /// stops pending navigations, and disposes the underlying WebView2 control.
    /// </summary>
    public void Teardown()
    {
        try
        {
            if (MainWebView?.CoreWebView2 != null)
            {
                MainWebView.CoreWebView2.NewWindowRequested -= CoreWebView2_NewWindowRequested;
                MainWebView.CoreWebView2.DownloadStarting -= CoreWebView2_DownloadStarting;
                MainWebView.CoreWebView2.NavigationCompleted -= CoreWebView2_NavigationCompleted;
                MainWebView.CoreWebView2.PermissionRequested -= CoreWebView2_PermissionRequested;
                MainWebView.CoreWebView2.ContextMenuRequested -= CoreWebView2_ContextMenuRequested;
                MainWebView.CoreWebView2.NavigationStarting -= CoreWebView2_NavigationStarting;
                MainWebView.CoreWebView2.NotificationReceived -= CoreWebView2_NotificationReceived;
                MainWebView.CoreWebView2.HistoryChanged -= CoreWebView2_HistoryChanged;
            }
            MainWebView?.Stop();
            MainWebView?.Dispose();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.Teardown");
        }
    }
}