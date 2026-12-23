using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Horizon.Stealth.Services;

namespace Horizon.Stealth;

public partial class MainWindow
{
    private enum PillMode
    {
        Download,
        Done,
        Notice,
        Prompt
    }

    private sealed class PillDownload
    {
        public string Path = "";
        public double Progress;
        public double SpeedMBs;
        public int EtaSecs;
        public bool Canceled;
    }

    private sealed class PillView
    {
        public Border Root = null!;
        public Border Icon = null!;
        public TextBlock IconGlyph = null!;
        public TextBlock Title = null!;
        public TextBlock Sub = null!;
        public Grid BarTrack = null!;
        public ScaleTransform BarScale = null!;
        public Border OpenButton = null!;
        public TextBlock OpenLabel = null!;
        public Border PauseButton = null!;
        public TextBlock PauseGlyph = null!;
        public Border CancelButton = null!;
        public Border FolderButton = null!;
        public Border SearchButton = null!;
    }

    private readonly Dictionary<Controls.BrowserView, PillDownload> _pillDownloads = new();
    private Controls.BrowserView? _pillBrowser;
    private PillView? _pill;
    private Window? _pillWindow;
    private PillMode _pillMode;
    private string _pillCurrentPath = "";
    private TaskCompletionSource<bool>? _pillPrompt;
    private string _pillPromptName = "";
    private Action? _pillSaveRestore;
    private Action? _pillSaveCancel;
    private string _pillSaveName = "";
    private Action? _pillRestore;
    private bool _pillMinimized;
    private DateTime _pillHoldUntil = DateTime.MinValue;
    private Window? _pillHandleWindow;
    private TextBlock? _pillHandleGlyph;
    private TextBlock? _pillHandleLabel;
    private Action? _pillHandleDetach;
    private System.Windows.Threading.DispatcherTimer? _pillHandleTimer;
    private Horizon.Stealth.Views.DownloadsFolderWindow? _downloadsFolderWindow;

    private static readonly Color PillBlue = Color.FromRgb(0x60, 0xA5, 0xFA);
    private static readonly Color PillBlueBg = Color.FromArgb(0x26, 0x3B, 0x82, 0xF6);
    private static readonly Color PillGreen = Color.FromRgb(0x34, 0xD3, 0x99);
    private static readonly Color PillGreenBg = Color.FromArgb(0x26, 0x34, 0xD3, 0x99);
    private static readonly Color PillRed = Color.FromRgb(0xF8, 0x71, 0x71);
    private static readonly Color PillRedBg = Color.FromArgb(0x26, 0xF8, 0x71, 0x71);

    private bool PillCanShow() => IsVisible && !_isFullscreen && WindowState != WindowState.Minimized;

    private void RegisterPillCrxHandlers()
    {
        StartPillOutsideWatcher();
        RegisterPillCrxHandlersCore();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")]
    private static extern short PillAsyncKey(int vKey);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetCursorPos")]
    private static extern bool PillCursor(out PillCursorPoint point);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PillCursorPoint
    {
        public int X;
        public int Y;
    }

    private System.Windows.Threading.DispatcherTimer? _pillOutsideTimer;
    private bool _pillMouseWasDown;

    private void StartPillOutsideWatcher()
    {
        if (_pillOutsideTimer != null) return;
        _pillOutsideTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _pillOutsideTimer.Tick += (_, _) => PillOutsideTick();
        _pillOutsideTimer.Start();
    }

    private readonly List<Window> _pillFsHidden = new();

    private void SyncPillFullscreen()
    {
        if (_isFullscreen)
        {
            foreach (Window? w in new[] { _pillWindow, _pillHandleWindow })
            {
                if (w == null || !w.IsVisible || _pillFsHidden.Contains(w)) continue;
                w.Hide();
                _pillFsHidden.Add(w);
            }
            return;
        }
        if (_pillFsHidden.Count == 0) return;
        foreach (Window w in _pillFsHidden.ToArray())
        {
            try { w.Show(); }
            catch (InvalidOperationException) { }
        }
        _pillFsHidden.Clear();
    }

    private void PillOutsideTick()
    {
        try
        {
            SyncPillFullscreen();
            if (_isFullscreen || _fsBusy)
            {
                _pillMouseWasDown = (PillAsyncKey(0x01) & 0x8000) != 0;
                return;
            }
            FlushQueuedDonePill();
            PillOutsideTickCore();
        }
        catch (Exception ex)
        {
            LogService.Write("PILL", $"Watcher failed: {ex.Message}");
        }
    }

    private void PillOutsideTickCore()
    {
        bool down = (PillAsyncKey(0x01) & 0x8000) != 0;
        bool pressed = down && !_pillMouseWasDown;
        _pillMouseWasDown = down;
        if (!pressed || _pillMinimized) return;
        if (_pillMode != PillMode.Download && _pillMode != PillMode.Prompt) return;
        Window? win = _downloadToast;
        if (win == null || !win.IsVisible) return;
        if (!PillCursor(out PillCursorPoint p)) return;
        double scaleX = 1.0, scaleY = 1.0;
        PresentationSource? source = PresentationSource.FromVisual(win);
        if (source?.CompositionTarget != null)
        {
            scaleX = source.CompositionTarget.TransformFromDevice.M11;
            scaleY = source.CompositionTarget.TransformFromDevice.M22;
        }
        double x = p.X * scaleX;
        double y = p.Y * scaleY;
        if (x >= win.Left && x <= win.Left + win.ActualWidth && y >= win.Top && y <= win.Top + win.ActualHeight) return;
        MinimizePill();
    }

    private void RegisterPillCrxHandlersCore()
    {
        Controls.BrowserView.CrxPromptHandler = name => Dispatcher.Invoke(() => ShowPillInstallPrompt(name));
        Controls.BrowserView.CrxNoticeHandler = (headline, ok, detail) => Dispatcher.Invoke(() => ShowPillNotice(headline, ok, detail));
        Horizon.Stealth.Views.SaveAsWindow.PillMinimizer = (name, restore, cancel) => Dispatcher.Invoke(() => ShowPillSaveAs(name, restore, cancel));
    }

    private void OnDownloadPillUpdate(Controls.BrowserView browser, Controls.BrowserView.DownloadInfo info)
    {
        try { OnDownloadPillUpdateCore(browser, info); }
        catch (Exception ex) { LogService.Write("PILL", $"Update failed: {ex.Message}"); }
    }

    private void OnDownloadPillUpdateCore(Controls.BrowserView browser, Controls.BrowserView.DownloadInfo info)
    {
        if (SettingsService.Current.ShowNativeDownloadPopup) return;
        bool isNew = false;
        if (!_pillDownloads.TryGetValue(browser, out PillDownload? state))
        {
            state = new PillDownload();
            _pillDownloads[browser] = state;
            isNew = true;
        }
        if (!string.IsNullOrEmpty(info.FilePath)) state.Path = info.FilePath;
        if (!info.IsComplete)
        {
            state.Progress = info.Progress;
            state.SpeedMBs = info.SpeedMBs;
            state.EtaSecs = info.EtaSecs;
            _pillBrowser = browser;
            if (_pillPrompt != null || DateTime.UtcNow < _pillHoldUntil) return;
            if (isNew) PillMinimizeReset();
            RenderActivePill(browser, state);
            if (isNew) PillNudge();
            return;
        }
        _pillDownloads.Remove(browser);
        if (ReferenceEquals(_pillBrowser, browser)) _pillBrowser = null;
        if (state.Path.EndsWith(".crx", StringComparison.OrdinalIgnoreCase))
        {
            if (_pillPrompt == null && DateTime.UtcNow >= _pillHoldUntil) DismissPillForAttention();
            return;
        }
        if (state.Canceled)
        {
            DismissPillForAttention();
            return;
        }
        _pillQueuedDone = (state.Path, info.Progress >= 1.0);
        FlushQueuedDonePill();
    }

    private (string Path, bool Ok)? _pillQueuedDone;

    private void FlushQueuedDonePill()
    {
        if (_pillQueuedDone is not { } done || _pillPrompt != null || !PillCanShow()) return;
        _pillQueuedDone = null;
        PillMinimizeReset();
        if (_pillDownloads.Count > 0) _pillHoldUntil = DateTime.UtcNow.AddSeconds(3);
        RenderDonePill(done.Path, done.Ok);
        PillNudge();
    }

    private void PillNudge()
    {
        if (_downloadToast?.Content is not FrameworkElement root) return;
        var scale = new ScaleTransform(1, 1);
        root.RenderTransformOrigin = new Point(0.5, 0.5);
        root.RenderTransform = scale;
        var pulse = new DoubleAnimation(1.0, 0.92, TimeSpan.FromMilliseconds(170))
        {
            BeginTime = TimeSpan.FromMilliseconds(380),
            AutoReverse = true,
            RepeatBehavior = new RepeatBehavior(2),
            FillBehavior = FillBehavior.Stop
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    private void DismissPillForAttention()
    {
        _pillMinimized = false;
        _pillRestore = null;
        ClosePillHandle(false);
        CloseDownloadToast(false);
    }

    private void RenderActivePill(Controls.BrowserView browser, PillDownload state)
    {
        _pillMode = PillMode.Download;
        _pillRestore = () => RenderActivePill(browser, state);
        int percent = (int)Math.Round(Math.Clamp(state.Progress, 0.0, 1.0) * 100);
        if (_pillMinimized)
        {
            UpdatePillHandle("\uE896", PillBlue, percent.ToString(CultureInfo.InvariantCulture) + "%");
            return;
        }
        if (!PillCanShow()) return;
        PillView view = EnsurePill();
        _pillCurrentPath = state.Path;
        _downloadToastTimer?.Stop();
        bool paused = browser.IsDownloadPaused;
        bool isCrx = state.Path.EndsWith(".crx", StringComparison.OrdinalIgnoreCase);
        string fileName = string.IsNullOrEmpty(state.Path) ? "" : System.IO.Path.GetFileName(state.Path);
        ApplyPillStyle(view, "\uE896", PillBlue, PillBlueBg);
        view.Title.Text = string.IsNullOrEmpty(fileName) ? "Downloading" : fileName;
        view.Title.ToolTip = state.Path;

        var parts = new List<string>();
        if (paused)
        {
            parts.Add("Paused");
            parts.Add(percent.ToString(CultureInfo.InvariantCulture) + "%");
        }
        else
        {
            parts.Add(percent.ToString(CultureInfo.InvariantCulture) + "%");
            if (state.SpeedMBs > 0) parts.Add(FormatPillSpeed(state.SpeedMBs));
            string eta = FormatPillEta(state.EtaSecs);
            if (eta.Length > 0) parts.Add(eta);
        }
        if (_pillDownloads.Count > 1) parts.Add("+" + (_pillDownloads.Count - 1) + " more");
        view.Sub.Text = string.Join("  \u2022  ", parts);

        view.BarScale.ScaleX = Math.Clamp(state.Progress, 0.0, 1.0);
        view.BarTrack.Visibility = Visibility.Visible;
        SetPillButtons(view, false, !isCrx, !isCrx, true, true);
        view.PauseGlyph.Text = paused ? "\uE768" : "\uE769";
        view.PauseButton.ToolTip = paused ? "Resume" : "Pause";
        view.CancelButton.ToolTip = "Cancel download";
    }

    private void RenderDonePill(string path, bool ok)
    {
        _pillMode = PillMode.Done;
        _pillRestore = () => RenderDonePill(path, ok);
        if (!PillCanShow()) return;
        if (ok && (string.IsNullOrEmpty(path) || !File.Exists(path)))
        {
            DismissPillForAttention();
            return;
        }
        _pillCurrentPath = path;
        if (_pillMinimized)
        {
            if (ok) UpdatePillHandle("\uE73E", PillGreen, "");
            else UpdatePillHandle("\uE7BA", PillRed, "");
            StartPillHandleHide(6);
            return;
        }
        PillView view = EnsurePill();
        string fileName = string.IsNullOrEmpty(path) ? "" : System.IO.Path.GetFileName(path);
        if (ok)
        {
            ApplyPillStyle(view, "\uE73E", PillGreen, PillGreenBg);
            view.Title.Text = "Download complete";
        }
        else
        {
            ApplyPillStyle(view, "\uE7BA", PillRed, PillRedBg);
            view.Title.Text = "Download failed";
        }
        view.Title.ToolTip = null;
        view.Sub.Text = fileName;
        view.BarTrack.Visibility = Visibility.Hidden;
        view.OpenLabel.Text = "Open";
        SetPillButtons(view, ok, false, false, true, true);
        view.FolderButton.Visibility = Visibility.Visible;
        StartPillAutoHide(8);
    }

    private void ShowPillNotice(string headline, bool ok, string detail)
    {
        if (!PillCanShow())
        {
            System.Windows.MessageBox.Show(
                detail,
                headline,
                System.Windows.MessageBoxButton.OK,
                ok ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Warning);
            return;
        }
        PillMinimizeReset();
        _pillHoldUntil = DateTime.UtcNow.AddSeconds(7);
        _pillMode = PillMode.Notice;
        _pillRestore = null;
        _pillCurrentPath = "";
        PillView view = EnsurePill();
        if (ok) ApplyPillStyle(view, "\uE73E", PillGreen, PillGreenBg);
        else ApplyPillStyle(view, "\uE7BA", PillRed, PillRedBg);
        view.Title.Text = headline;
        view.Title.ToolTip = null;
        view.Sub.Text = detail;
        view.Sub.ToolTip = detail;
        view.BarTrack.Visibility = Visibility.Hidden;
        SetPillButtons(view, false, false, false, false, false);
        StartPillAutoHide(ok ? 8 : 12);
    }

    private void RenderBusyPill(string name)
    {
        PillMinimizeReset();
        _pillHoldUntil = DateTime.UtcNow.AddSeconds(45);
        _pillMode = PillMode.Notice;
        _pillRestore = null;
        PillView view = EnsurePill();
        ApplyPillStyle(view, "\uE7B8", PillBlue, PillBlueBg);
        view.Title.Text = "Installing extension";
        view.Title.ToolTip = null;
        view.Sub.Text = name;
        view.BarTrack.Visibility = Visibility.Hidden;
        SetPillButtons(view, false, false, false, false, false);
        StartPillAutoHide(45);
    }

    private Task<bool> ShowPillInstallPrompt(string name)
    {
        if (!PillCanShow())
        {
            bool accepted = System.Windows.MessageBox.Show(
                $"Extension downloaded:\n{name}\n\nWould you like to install and activate it into Horizon Browser now?",
                "Install Extension",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.Yes;
            return Task.FromResult(accepted);
        }
        _pillSaveRestore?.Invoke();
        _pillPrompt?.TrySetResult(false);
        PillMinimizeReset();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pillPrompt = completion;
        _pillPromptName = name;
        RenderPromptPill(name);
        return completion.Task;
    }

    private void RenderPromptPill(string name)
    {
        _pillMode = PillMode.Prompt;
        _pillRestore = () => RenderPromptPill(name);
        _pillCurrentPath = "";
        if (_pillMinimized)
        {
            UpdatePillHandle("\uE7B8", PillBlue, "");
            return;
        }
        if (!PillCanShow()) return;
        PillView view = EnsurePill();
        _downloadToastTimer?.Stop();
        ApplyPillStyle(view, "\uE7B8", PillBlue, PillBlueBg);
        view.Title.Text = "Install extension?";
        view.Title.ToolTip = null;
        view.Sub.Text = name;
        view.Sub.ToolTip = name;
        view.BarTrack.Visibility = Visibility.Hidden;
        view.OpenLabel.Text = "Install";
        SetPillButtons(view, true, false, true, false, false);
        view.CancelButton.ToolTip = "Not now";
    }

    private Action? ShowPillSaveAs(string name, Action restore, Action cancel)
    {
        if (!PillCanShow()) return null;
        _pillPrompt?.TrySetResult(false);
        PillMinimizeReset();
        _pillPrompt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pillSaveRestore = restore;
        _pillSaveCancel = cancel;
        _pillSaveName = name;
        RenderSavePill();
        return () => Dispatcher.Invoke(DismissPillSave);
    }

    private void RenderSavePill()
    {
        _pillMode = PillMode.Prompt;
        _pillRestore = RenderSavePill;
        _pillCurrentPath = "";
        if (_pillMinimized)
        {
            UpdatePillHandle("\uE74E", PillBlue, "");
            return;
        }
        if (!PillCanShow()) return;
        PillView view = EnsurePill();
        _downloadToastTimer?.Stop();
        ApplyPillStyle(view, "\uE74E", PillBlue, PillBlueBg);
        view.Title.Text = "Choose where to save";
        view.Title.ToolTip = null;
        view.Sub.Text = _pillSaveName;
        view.Sub.ToolTip = _pillSaveName;
        view.BarTrack.Visibility = Visibility.Hidden;
        view.OpenLabel.Text = "Choose";
        SetPillButtons(view, true, false, true, false, false);
        view.CancelButton.ToolTip = "Cancel download";
    }

    private void DismissPillSave()
    {
        _pillSaveRestore = null;
        _pillSaveCancel = null;
        _pillPrompt = null;
        _pillMinimized = false;
        _pillRestore = null;
        ClosePillHandle(false);
        CloseDownloadToast(true);
    }

    private void ResolvePillPrompt(bool install)
    {
        if (_pillSaveRestore != null)
        {
            Action? act = install ? _pillSaveRestore : _pillSaveCancel;
            act?.Invoke();
            return;
        }
        ResolvePillPromptCore(install);
    }

    private void ResolvePillPromptCore(bool install)
    {
        TaskCompletionSource<bool>? completion = _pillPrompt;
        _pillPrompt = null;
        completion?.TrySetResult(install);
        if (install) RenderBusyPill(_pillPromptName);
        else CloseDownloadToast(true);
    }

    private static void SetPillButtons(PillView view, bool open, bool pause, bool cancel, bool folder, bool search)
    {
        view.OpenButton.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        view.PauseButton.Visibility = pause ? Visibility.Visible : Visibility.Collapsed;
        view.CancelButton.Visibility = cancel ? Visibility.Visible : Visibility.Collapsed;
        view.FolderButton.Visibility = folder ? Visibility.Visible : Visibility.Collapsed;
        view.SearchButton.Visibility = search ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ApplyPillStyle(PillView view, string glyph, Color foreground, Color background)
    {
        view.IconGlyph.Text = glyph;
        view.IconGlyph.Foreground = new SolidColorBrush(foreground);
        view.Icon.Background = new SolidColorBrush(background);
    }

    private void StartPillAutoHide(int seconds)
    {
        _downloadToastTimer?.Stop();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => CloseDownloadToast(true);
        _downloadToastTimer = timer;
        timer.Start();
    }

    private void PillMinimizeReset()
    {
        _pillMinimized = false;
        ClosePillHandle(false);
    }

    private void MinimizePill()
    {
        _pillMinimized = true;
        CloseDownloadToast(true);
        if (_pillRestore != null) _pillRestore();
        else if (_pillMode == PillMode.Notice)
        {
            _pillMinimized = false;
        }
    }

    private void ExpandPill()
    {
        _pillMinimized = false;
        ClosePillHandle(false);
        _pillRestore?.Invoke();
    }

    private Point ComputePillHandleOrigin(Size size)
    {
        Point origin = ComputeBannerOrigin(size, true);
        double top = origin.Y;
        if (_bannerWindow is { } card) top = card.Top + card.Height + 8;
        else if (_bannerHandleWindow is { } handle) top = handle.Top + handle.Height + 4;
        return new Point(origin.X, top);
    }

    private void UpdatePillHandle(string glyph, Color foreground, string label)
    {
        if (_pillHandleWindow == null)
        {
            if (!PillCanShow()) return;
            var glyphBlock = new TextBlock
            {
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            var labelBlock = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF)),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(glyphBlock);
            row.Children.Add(labelBlock);
            var root = new Border
            {
                Width = 66,
                Height = BannerHandleHeight,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Show download",
                Child = row
            };
            root.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                ExpandPill();
            };
            Window win = CreateBannerShell(root);
            win.SizeToContent = SizeToContent.Manual;
            win.Width = 66;
            win.Height = BannerHandleHeight;
            Point p = ComputePillHandleOrigin(new Size(66, BannerHandleHeight));
            win.Left = p.X;
            win.Top = p.Y;
            void Reposition()
            {
                if (_pillHandleWindow != win) return;
                Point q = ComputePillHandleOrigin(new Size(66, BannerHandleHeight));
                win.Left = q.X;
                win.Top = q.Y;
            }
            EventHandler onLocation = (_, _) => Reposition();
            SizeChangedEventHandler onSize = (_, _) => Reposition();
            LocationChanged += onLocation;
            SizeChanged += onSize;
            _pillHandleDetach = () =>
            {
                LocationChanged -= onLocation;
                SizeChanged -= onSize;
            };
            _pillHandleWindow = win;
            _pillHandleGlyph = glyphBlock;
            _pillHandleLabel = labelBlock;
            win.Show();
        }
        if (_pillHandleGlyph != null)
        {
            _pillHandleGlyph.Text = glyph;
            _pillHandleGlyph.Foreground = new SolidColorBrush(foreground);
        }
        if (_pillHandleLabel != null)
        {
            _pillHandleLabel.Text = label;
            _pillHandleLabel.Visibility = label.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void StartPillHandleHide(int seconds)
    {
        _pillHandleTimer?.Stop();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _pillMinimized = false;
            _pillRestore = null;
            ClosePillHandle(true);
        };
        _pillHandleTimer = timer;
        timer.Start();
    }

    private void ClosePillHandle(bool animate)
    {
        _pillHandleTimer?.Stop();
        _pillHandleTimer = null;
        Window? win = _pillHandleWindow;
        Action? detach = _pillHandleDetach;
        _pillHandleWindow = null;
        _pillHandleGlyph = null;
        _pillHandleLabel = null;
        _pillHandleDetach = null;
        if (win == null) return;
        DisposeBannerWindow(win, detach, animate);
    }

    private static string FormatPillSpeed(double mbs)
    {
        if (mbs >= 1.0) return mbs.ToString("0.0", CultureInfo.CurrentCulture) + " MB/s";
        return (mbs * 1024.0).ToString("0", CultureInfo.CurrentCulture) + " KB/s";
    }

    private static string FormatPillEta(int secs)
    {
        if (secs <= 0) return "";
        if (secs < 60) return secs + " s left";
        if (secs < 3600) return ((secs + 30) / 60) + " min left";
        return (secs / 3600) + " h " + ((secs % 3600) / 60) + " min left";
    }

    private static Border PillIconButton(string glyph, string tip, out TextBlock glyphBlock, Action action)
    {
        var text = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 11,
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        glyphBlock = text;
        var button = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(2, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = tip,
            Child = text
        };
        button.Background = new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x00, 0x00));
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x99, 0x00, 0x00, 0x00));
        button.MouseLeave += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x00, 0x00));
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        return button;
    }

    private static Border PillTextButton(string label, out TextBlock labelBlock, Action action)
    {
        Color rest = Color.FromRgb(0x3B, 0x82, 0xF6);
        Color hover = Color.FromRgb(0x25, 0x63, 0xEB);
        var text = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        labelBlock = text;
        var button = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(rest),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = text
        };
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(hover);
        button.MouseLeave += (_, _) => button.Background = new SolidColorBrush(rest);
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        return button;
    }

    private PillView BuildPillView()
    {
        var view = new PillView();

        var glyph = new TextBlock
        {
            Text = "\uE896",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 11,
            Foreground = new SolidColorBrush(PillBlue),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        view.IconGlyph = glyph;
        view.Icon = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(PillBlueBg),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = glyph
        };

        view.Title = new TextBlock
        {
            Text = "Downloading",
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF)),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        view.Sub = new TextBlock
        {
            Text = "0%",
            Foreground = Brushes.Black,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        view.Title.FontWeight = FontWeights.Bold;
        view.Title.Foreground = Brushes.White;
        view.Sub.FontWeight = FontWeights.SemiBold;
        view.Sub.Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        textStack.Children.Add(view.Title);
        textStack.Children.Add(view.Sub);

        view.OpenButton = PillTextButton("Open", out TextBlock openLabel, OnPillPrimary);
        view.OpenLabel = openLabel;
        view.PauseButton = PillIconButton("\uE769", "Pause", out TextBlock pauseGlyph, OnPillPause);
        view.PauseGlyph = pauseGlyph;
        view.CancelButton = PillIconButton("\uE711", "Cancel download", out _, OnPillCancel);
        view.FolderButton = PillIconButton("\uE838", "Open in folder", out _, OnPillFolder);
        view.SearchButton = PillIconButton("\uE721", "Search files", out _, OnPillSearch);
        Border minimizeButton = BuildBannerMinimizeButton(MinimizePill);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(view.OpenButton);
        buttons.Children.Add(view.PauseButton);
        buttons.Children.Add(view.CancelButton);
        buttons.Children.Add(view.FolderButton);
        buttons.Children.Add(view.SearchButton);
        buttons.Children.Add(minimizeButton);
        minimizeButton.Margin = new Thickness(2, 0, 0, 0);

        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(view.Icon, 0);
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(buttons, 2);
        main.Children.Add(view.Icon);
        main.Children.Add(textStack);
        main.Children.Add(buttons);

        var track = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(1.5)
        };
        view.BarScale = new ScaleTransform(0, 1);
        var fill = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)),
            CornerRadius = new CornerRadius(1.5),
            RenderTransformOrigin = new Point(0, 0.5),
            RenderTransform = view.BarScale
        };
        view.BarTrack = new Grid { Height = 3, Margin = new Thickness(0, 7, 6, 0) };
        view.BarTrack.Children.Add(track);
        view.BarTrack.Children.Add(fill);

        var column = new StackPanel();
        column.Children.Add(main);
        column.Children.Add(view.BarTrack);

        view.Root = new Border
        {
            Width = 500,
            Padding = new Thickness(14, 7, 8, 7),
            Child = column
        };
        return view;
    }

    private PillView EnsurePill()
    {
        if (_pill != null && _pillWindow != null && ReferenceEquals(_downloadToast, _pillWindow)) return _pill;
        CloseDownloadToast(false);
        PillView view = BuildPillView();
        Border root = view.Root;
        Window win = CreateBannerShell(root);
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = root.DesiredSize;
        Point target = ComputeBannerOrigin(size, false);
        if (_bannerWindow is { } bannerCard) target = new Point(target.X, bannerCard.Top + bannerCard.Height + 8);
        win.SizeToContent = SizeToContent.Manual;
        win.Width = size.Width;
        win.Height = 1;
        win.Left = target.X;
        win.Top = target.Y;
        root.Opacity = 0;
        _downloadToast = win;
        _pillWindow = win;
        _pill = view;

        void Reposition()
        {
            if (_downloadToast != win) return;
            Point origin = ComputeBannerOrigin(new Size(win.Width, win.Height), false);
            double top = _bannerWindow is { } card ? card.Top + card.Height + 8 : origin.Y;
            win.Left = origin.X;
            win.Top = top;
        }

        EventHandler onLocation = (_, _) => Reposition();
        SizeChangedEventHandler onSize = (_, _) => Reposition();
        LocationChanged += onLocation;
        SizeChanged += onSize;
        _downloadToastDetach = () =>
        {
            LocationChanged -= onLocation;
            SizeChanged -= onSize;
        };

        root.MouseEnter += (_, _) => _downloadToastTimer?.Stop();
        root.MouseLeave += (_, _) =>
        {
            if (_downloadToast != win) return;
            if (_pillMode == PillMode.Download || _pillMode == PillMode.Prompt) return;
            _downloadToastTimer?.Stop();
            _downloadToastTimer?.Start();
        };

        win.Show();
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        var grow = new DoubleAnimation(1, size.Height, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease };
        grow.Completed += (_, _) =>
        {
            if (_downloadToast != win) return;
            win.BeginAnimation(FrameworkElement.HeightProperty, null);
            win.Height = size.Height;
            Reposition();
        };
        win.BeginAnimation(FrameworkElement.HeightProperty, grow);
        root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            BeginTime = TimeSpan.FromMilliseconds(60)
        });
        return view;
    }

    private void OnPillPause()
    {
        if (_pillBrowser == null) return;
        _pillBrowser.ToggleDownloadPause();
        if (_pillDownloads.TryGetValue(_pillBrowser, out PillDownload? state)) RenderActivePill(_pillBrowser, state);
    }

    private void OnPillCancel()
    {
        if (_pillMode == PillMode.Prompt)
        {
            ResolvePillPrompt(false);
            return;
        }
        if (_pillBrowser == null) return;
        if (_pillDownloads.TryGetValue(_pillBrowser, out PillDownload? state)) state.Canceled = true;
        _pillBrowser.CancelCurrentDownload();
        CloseDownloadToast(true);
    }

    private void OnPillPrimary()
    {
        if (_pillMode == PillMode.Prompt)
        {
            ResolvePillPrompt(true);
            return;
        }
        string path = _pillCurrentPath;
        CloseDownloadToast(true);
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Write("DL", $"Open downloaded file failed: {ex.Message}");
        }
    }

    private void OnPillFolder()
    {
        string path = _pillCurrentPath;
        if (_pillMode == PillMode.Done) CloseDownloadToast(true);
        OpenDownloadsFolderWindow(path, false);
    }

    private void OnPillSearch()
    {
        string path = _pillCurrentPath;
        if (_pillMode == PillMode.Done) CloseDownloadToast(true);
        OpenDownloadsFolderWindow(path, true);
    }

    private static string ResolveDownloadsRoot()
    {
        string defaultFolder = SettingsService.Current.DefaultDownloadFolder;
        if (!string.IsNullOrWhiteSpace(defaultFolder) && Directory.Exists(defaultFolder)) return defaultFolder;
        string downloads = SettingsService.Current.DownloadsPath;
        if (!string.IsNullOrWhiteSpace(downloads) && Directory.Exists(downloads)) return downloads;
        return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private void OpenDownloadsFolderWindow(string? filePath, bool focusSearch)
    {
        string folder = ResolveDownloadsRoot();
        string? select = null;
        if (!string.IsNullOrEmpty(filePath))
        {
            string? parent = System.IO.Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
            {
                folder = parent;
                if (File.Exists(filePath)) select = filePath;
            }
        }
        try
        {
            if (_downloadsFolderWindow == null)
            {
                var window = new Horizon.Stealth.Views.DownloadsFolderWindow(folder, select, focusSearch) { Owner = this };
                window.Closed += (_, _) => _downloadsFolderWindow = null;
                _downloadsFolderWindow = window;
                window.Show();
            }
            else
            {
                _downloadsFolderWindow.Navigate(folder, select, focusSearch);
            }
            _downloadsFolderWindow.Activate();
        }
        catch (Exception ex)
        {
            LogService.Write("DL", $"Open downloads window failed: {ex.Message}");
        }
    }

    private void OpenDownloadsManager()
    {
        if (SettingsService.Current.ShowNativeDownloadPopup)
        {
            try
            {
                CurrentBrowser?.MainWebView?.CoreWebView2?.OpenDefaultDownloadDialog();
            }
            catch
            {
            }
            return;
        }
        OpenDownloadsFolderWindow(null, false);
    }
}
