using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public sealed class SaveAsResult
{
    public string? Path { get; init; }
    public bool UseNative { get; init; }
}

public sealed class SaveAsWindow : Window
{
    public static Func<string, Action, Action, Action?>? PillMinimizer;

    private static readonly Brush TextMain = Frozen(Color.FromRgb(0xF3, 0xF4, 0xF6));
    private static readonly Brush TextSoft = Frozen(Color.FromRgb(0xD1, 0xD5, 0xDB));
    private static readonly Brush Muted = Frozen(Color.FromRgb(0x9C, 0xA3, 0xAF));
    private static readonly Brush Panel = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Hover = Frozen(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Soft = Frozen(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    private static readonly Brush CloseRed = Frozen(Color.FromRgb(0xE8, 0x11, 0x23));
    private static readonly Brush PrimaryBrush = Gradient(Color.FromRgb(0x2F, 0x6F, 0xEB), Color.FromRgb(0x7C, 0x4D, 0xFF));
    private static readonly Brush HeaderIcon = Gradient(Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x8B, 0x5C, 0xF6));
    private static readonly Brush HeaderLine = Gradient(Color.FromArgb(0x80, 0x3B, 0x82, 0xF6), Color.FromArgb(0x00, 0x8B, 0x5C, 0xF6));
    private static readonly Brush TealTint = Frozen(Color.FromArgb(0x2E, 0x2D, 0xD4, 0xBF));
    private static readonly Brush TealText = Frozen(Color.FromRgb(0x5E, 0xEA, 0xD4));
    private static readonly Color FolderColor = Color.FromRgb(0xFB, 0xBF, 0x24);
    private static readonly FontFamily Glyphs = new("Segoe MDL2 Assets");

    private readonly TextBox _path = new();
    private readonly TextBox _name = new();
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _subtitle = new();
    private readonly TextBlock _saveLabel = new();
    private readonly Border _cardBase = new();
    private readonly Grid _glassHost = new();
    private readonly string _ext;
    private readonly bool _modal;
    private readonly bool _allowMinimize;
    private TaskCompletionSource<SaveAsResult>? _tcs;
    private SaveAsResult? _result;
    private Action? _detachGlass;
    private Action? _pillDismiss;
    private string _folder = "";
    private bool _confirmReplace;
    private bool _finished;

    public static SaveAsResult PickModal(Window? owner, string initialDir, string fileName)
    {
        var win = new SaveAsWindow(initialDir, fileName, true);
        PlaceOwner(win, owner);
        win.ShowDialog();
        return win._result ?? new SaveAsResult();
    }

    public static Task<SaveAsResult> PickAsync(Window? owner, string initialDir, string fileName)
    {
        var win = new SaveAsWindow(initialDir, fileName, false);
        win._tcs = new TaskCompletionSource<SaveAsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        PlaceOwner(win, owner);
        win.Show();
        return win._tcs.Task;
    }

    private static void PlaceOwner(SaveAsWindow win, Window? owner)
    {
        if (owner != null && owner.IsVisible)
        {
            win.Owner = owner;
            win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Brush Gradient(Color a, Color b)
    {
        var g = new LinearGradientBrush(a, b, 0);
        g.Freeze();
        return g;
    }

    private SaveAsWindow(string initialDir, string fileName, bool modal)
    {
        _modal = modal;
        _allowMinimize = !modal && PillMinimizer != null;
        Title = "Save download";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Width = 720;
        Height = 520;
        ShowInTaskbar = false;
        Foreground = TextMain;
        _ext = Path.GetExtension(fileName) ?? "";

        var header = BuildHeader(fileName);
        var pathRow = BuildPathRow();
        var body = BuildBody();
        var footer = BuildFooter(fileName);

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(pathRow, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(header);
        dock.Children.Add(pathRow);
        dock.Children.Add(footer);
        dock.Children.Add(body);

        _cardBase.CornerRadius = new CornerRadius(8);
        _cardBase.Background = Frozen(Color.FromArgb(0x8C, 0x0E, 0x0E, 0x0E));
        _cardBase.IsHitTestVisible = false;
        _glassHost.IsHitTestVisible = false;
        _glassHost.ClipToBounds = true;

        var card = new Grid();
        card.Children.Add(_cardBase);
        card.Children.Add(_glassHost);
        card.Children.Add(dock);
        Content = card;

        try
        {
            _detachGlass = CommandBarGlass.Attach(
                this,
                _glassHost,
                use => _cardBase.Visibility = use ? Visibility.Collapsed : Visibility.Visible,
                cornerRadius: 8,
                forceActive: true);
        }
        catch (Exception ex)
        {
            LogService.Write("SAVEAS", $"Glass attach failed: {ex.Message}");
        }

        Closed += (_, _) =>
        {
            try { _detachGlass?.Invoke(); }
            catch (Exception ex) { LogService.Write("SAVEAS", $"Glass detach failed: {ex.Message}"); }
            _detachGlass = null;
            if (!_finished)
            {
                _finished = true;
                var d = _pillDismiss;
                _pillDismiss = null;
                d?.Invoke();
                _result = new SaveAsResult();
                _tcs?.TrySetResult(_result);
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Finish(new SaveAsResult());
        };
        Loaded += (_, _) =>
        {
            _name.Focus();
            int stem = _name.Text.Length - _ext.Length;
            _name.Select(0, stem > 0 ? stem : _name.Text.Length);
        };

        Navigate(initialDir);
    }

    private Border BuildHeader(string fileName)
    {
        var icon = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(11),
            Background = HeaderIcon,
            Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock
            {
                Text = "\uE74E",
                FontFamily = Glyphs,
                FontSize = 17,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        var title = new TextBlock { Text = "Save download", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = TextMain };
        _subtitle.Text = fileName;
        _subtitle.FontSize = 11.5;
        _subtitle.Foreground = Muted;
        _subtitle.Margin = new Thickness(0, 2, 0, 0);
        _subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(title);
        texts.Children.Add(_subtitle);

        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 16, 8, 14) };
        left.Children.Add(icon);
        left.Children.Add(texts);

        var minimize = EdgeButton("\uE921", "Minimize to pill", false, MinimizeToPill);
        minimize.Visibility = _allowMinimize ? Visibility.Visible : Visibility.Collapsed;
        var close = EdgeButton("\uE8BB", "Cancel (Esc)", true, () => Finish(new SaveAsResult()));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(minimize, 1);
        Grid.SetColumn(close, 2);
        grid.Children.Add(left);
        grid.Children.Add(minimize);
        grid.Children.Add(close);

        var bar = new Border
        {
            Background = Panel,
            BorderBrush = HeaderLine,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid
        };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 1) { try { DragMove(); } catch { } }
        };
        return bar;
    }

    private static Border EdgeButton(string glyph, string tip, bool isClose, Action onClick)
    {
        var g = new TextBlock
        {
            Text = glyph,
            FontFamily = Glyphs,
            FontSize = 11,
            Foreground = Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var b = new Border
        {
            Width = 52,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = isClose ? new CornerRadius(0, 8, 0, 0) : new CornerRadius(0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tip,
            Child = g
        };
        b.MouseEnter += (_, _) =>
        {
            b.Background = isClose ? CloseRed : Hover;
            g.Foreground = Brushes.White;
        };
        b.MouseLeave += (_, _) =>
        {
            b.Background = Brushes.Transparent;
            g.Foreground = Muted;
        };
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return b;
    }

    private Grid BuildPathRow()
    {
        var up = Button("\uE74A", Kind.Soft, GoUp, null);
        up.Width = 34;
        up.MinWidth = 34;
        up.Padding = new Thickness(0);
        up.ToolTip = "Up one folder";
        ((TextBlock)up.Child).FontFamily = Glyphs;
        ((TextBlock)up.Child).FontSize = 12;
        up.Margin = new Thickness(0, 0, 8, 0);

        StyleField(_path);
        _path.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Navigate(_path.Text.Trim());
        };
        var host = FieldHost(_path);

        var row = new Grid { Margin = new Thickness(22, 12, 22, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(up, 0);
        Grid.SetColumn(host, 1);
        row.Children.Add(up);
        row.Children.Add(host);
        return row;
    }

    private Grid BuildBody()
    {
        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.Foreground = TextMain;
        _list.Margin = new Thickness(8, 0, 6, 8);
        _list.ItemContainerStyle = BuildItemStyle();
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) => OnSelection();
        _list.MouseDoubleClick += (_, _) => OpenSelected();

        var places = BuildPlaces();
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(places, 0);
        Grid.SetColumn(_list, 1);
        body.Children.Add(places);
        body.Children.Add(_list);
        return body;
    }

    private Border BuildFooter(string fileName)
    {
        StyleField(_name);
        _name.TextChanged += (_, _) => ResetConfirm();
        _name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Save();
        };
        _name.Text = fileName;
        var nameHost = FieldHost(_name);
        nameHost.Margin = new Thickness(0, 0, 10, 0);

        _status.Foreground = Muted;
        _status.FontSize = 11.5;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(4, 0, 8, 0);

        var native = Button("Use Windows picker", Kind.Teal, () => Finish(new SaveAsResult { UseNative = true }), null);
        native.Height = 28;
        native.MinWidth = 0;
        native.Padding = new Thickness(12, 0, 12, 0);
        native.ToolTip = "Choose the location with the Windows Save As dialog";

        var statusRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        DockPanel.SetDock(native, Dock.Right);
        statusRow.Children.Add(native);
        statusRow.Children.Add(_status);

        var cancel = Button("Cancel", Kind.Soft, () => Finish(new SaveAsResult()), null);
        cancel.Margin = new Thickness(0, 0, 8, 0);
        var save = Button("Save", Kind.Primary, Save, _saveLabel);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(nameHost);

        var stack = new StackPanel();
        stack.Children.Add(statusRow);
        stack.Children.Add(row);
        return new Border { Background = Panel, Padding = new Thickness(16, 12, 16, 12), Child = stack };
    }

    private void MinimizeToPill()
    {
        if (!_allowMinimize || _pillDismiss != null || _finished) return;
        string name = _name.Text.Trim();
        if (name.Length == 0) name = _subtitle.Text;
        Action? dismiss = PillMinimizer?.Invoke(name, RestoreFromPill, () => Finish(new SaveAsResult()));
        if (dismiss == null)
        {
            _status.Text = "The pill is not available right now.";
            return;
        }
        _pillDismiss = dismiss;
        Hide();
    }

    private void RestoreFromPill()
    {
        if (_finished) return;
        var d = _pillDismiss;
        _pillDismiss = null;
        d?.Invoke();
        Show();
        Activate();
        _name.Focus();
    }

    private void Finish(SaveAsResult result)
    {
        if (_finished) return;
        _finished = true;
        _result = result;
        var d = _pillDismiss;
        _pillDismiss = null;
        try { d?.Invoke(); }
        catch (Exception ex) { LogService.Write("SAVEAS", $"Pill dismiss failed: {ex.Message}"); }
        _tcs?.TrySetResult(result);
        if (_modal) DialogResult = result.Path != null;
        else Close();
    }

    private void Navigate(string folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) { _status.Text = "Folder not found."; return; }
            string full = Path.GetFullPath(folder);
            var items = new List<(string Path, string Name, bool Dir, DateTime Modified)>();
            foreach (string d in Directory.EnumerateDirectories(full))
            {
                try
                {
                    var a = File.GetAttributes(d);
                    if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    items.Add((d, Path.GetFileName(d), true, Directory.GetLastWriteTime(d)));
                }
                catch { }
            }
            foreach (string f in Directory.EnumerateFiles(full))
            {
                try
                {
                    var a = File.GetAttributes(f);
                    if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    items.Add((f, Path.GetFileName(f), false, File.GetLastWriteTime(f)));
                }
                catch { }
            }
            _folder = full;
            _path.Text = full;
            _list.Items.Clear();
            foreach (var it in items.OrderByDescending(i => i.Dir).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
                _list.Items.Add(BuildRow(it.Path, it.Name, it.Dir, it.Modified));
            ResetConfirm();
            _status.Text = items.Count == 0 ? "Empty folder." : "";
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
    }

    private static Color FileTint(string name)
    {
        string e = Path.GetExtension(name).ToLowerInvariant();
        return e switch
        {
            ".exe" or ".msi" or ".bat" or ".cmd" or ".ps1" => Color.FromRgb(0x34, 0xD3, 0x99),
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".iso" => Color.FromRgb(0xFB, 0xBF, 0x24),
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" or ".ico" => Color.FromRgb(0xF4, 0x72, 0xB6),
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" => Color.FromRgb(0xA7, 0x8B, 0xFA),
            ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" => Color.FromRgb(0xFB, 0x92, 0x3C),
            ".pdf" or ".doc" or ".docx" or ".txt" or ".xls" or ".xlsx" or ".ppt" or ".pptx" => Color.FromRgb(0x60, 0xA5, 0xFA),
            _ => Color.FromRgb(0x94, 0xA3, 0xB8)
        };
    }

    private static Border Tile(string glyph, Color tint)
    {
        return new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(8),
            Background = Frozen(Color.FromArgb(0x2E, tint.R, tint.G, tint.B)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = Glyphs,
                FontSize = 12,
                Foreground = Frozen(tint),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private static ListBoxItem BuildRow(string path, string name, bool dir, DateTime modified)
    {
        var tile = Tile(dir ? "\uE8B7" : "\uE8A5", dir ? FolderColor : FileTint(name));
        tile.Margin = new Thickness(0, 0, 12, 0);
        var title = new TextBlock
        {
            Text = name,
            FontSize = 12.5,
            FontWeight = dir ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = dir ? TextMain : TextSoft,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var sub = new TextBlock
        {
            Text = (dir ? "Folder" : "File") + " \u00B7 " + modified.ToString("g"),
            FontSize = 10.5,
            Foreground = Muted,
            Margin = new Thickness(0, 1, 0, 0)
        };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(title);
        texts.Children.Add(sub);
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(tile, 0);
        Grid.SetColumn(texts, 1);
        row.Children.Add(tile);
        row.Children.Add(texts);
        return new ListBoxItem { Content = row, Tag = (path, dir), ToolTip = path };
    }

    private void OnSelection()
    {
        if (_list.SelectedItem is not ListBoxItem { Tag: ValueTuple<string, bool> t }) return;
        if (!t.Item2) _name.Text = Path.GetFileName(t.Item1);
    }

    private void OpenSelected()
    {
        if (_list.SelectedItem is not ListBoxItem { Tag: ValueTuple<string, bool> t }) return;
        if (t.Item2) Navigate(t.Item1);
        else Save();
    }

    private void GoUp()
    {
        string? parent = Directory.GetParent(_folder)?.FullName;
        if (!string.IsNullOrEmpty(parent)) Navigate(parent);
    }

    private void ResetConfirm()
    {
        _confirmReplace = false;
        _saveLabel.Text = "Save";
    }

    private void Save()
    {
        string name = _name.Text.Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (name.Length == 0) { _status.Text = "Enter a file name."; return; }
        if (_ext.Length > 0 && Path.GetExtension(name).Length == 0) name += _ext;
        string full = Path.Combine(_folder, name);
        if (Directory.Exists(full)) { Navigate(full); return; }
        if (File.Exists(full) && !_confirmReplace)
        {
            _confirmReplace = true;
            _saveLabel.Text = "Replace";
            _status.Text = "A file with this name exists. Click Replace to overwrite it.";
            return;
        }
        Finish(new SaveAsResult { Path = full });
    }

    private Border BuildPlaces()
    {
        var stack = new StackPanel { Margin = new Thickness(14, 2, 8, 8) };
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var entries = new List<(string Glyph, string Label, string Path, Color Tint)>
        {
            ("\uE896", "Downloads", Path.Combine(profile, "Downloads"), Color.FromRgb(0x34, 0xD3, 0x99)),
            ("\uE7F4", "Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Color.FromRgb(0x60, 0xA5, 0xFA)),
            ("\uE8A5", "Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Color.FromRgb(0xFB, 0xBF, 0x24)),
            ("\uEB9F", "Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Color.FromRgb(0xF4, 0x72, 0xB6)),
            ("\uE714", "Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Color.FromRgb(0xA7, 0x8B, 0xFA)),
            ("\uE8D6", "Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), Color.FromRgb(0xFB, 0x92, 0x3C))
        };
        foreach (var e in entries)
            if (!string.IsNullOrEmpty(e.Path) && Directory.Exists(e.Path))
                stack.Children.Add(PlaceButton(e.Glyph, e.Label, e.Path, e.Tint));
        try
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
                stack.Children.Add(PlaceButton("\uEDA2", d.Name.TrimEnd('\\'), d.RootDirectory.FullName, Color.FromRgb(0x94, 0xA3, 0xB8)));
        }
        catch { }
        return new Border
        {
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = stack }
        };
    }

    private Border PlaceButton(string glyph, string label, string path, Color tint)
    {
        var tile = Tile(glyph, tint);
        tile.Margin = new Thickness(0, 0, 10, 0);
        var t = new TextBlock { Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = TextMain, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(tile);
        row.Children.Add(t);
        var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = path, Child = row };
        b.MouseEnter += (_, _) => b.Background = Hover;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Navigate(path); };
        return b;
    }

    private static void StyleField(TextBox box)
    {
        box.Height = 34;
        box.Padding = new Thickness(10, 0, 10, 0);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.Background = Brushes.Transparent;
        box.Foreground = TextMain;
        box.CaretBrush = TextMain;
        box.BorderThickness = new Thickness(0);
        box.FontSize = 12;
    }

    private static Border FieldHost(TextBox box)
    {
        return new Border { CornerRadius = new CornerRadius(8), Background = Panel, Child = box };
    }

    private enum Kind { Primary, Soft, Teal }

    private static Border Button(string text, Kind kind, Action onClick, TextBlock? labelHolder)
    {
        var t = labelHolder ?? new TextBlock();
        t.Text = text;
        t.FontSize = 12;
        t.FontWeight = FontWeights.SemiBold;
        t.Foreground = kind == Kind.Primary ? Brushes.White : kind == Kind.Teal ? TealText : TextMain;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        var b = new Border
        {
            Height = 34,
            MinWidth = 76,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(8),
            Background = kind == Kind.Primary ? PrimaryBrush : kind == Kind.Teal ? TealTint : Soft,
            Cursor = Cursors.Hand,
            Child = t
        };
        b.MouseEnter += (_, _) => b.Opacity = 0.86;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        b.MouseLeftButtonDown += (_, _) => b.Opacity = 0.7;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; b.Opacity = 0.86; onClick(); };
        return b;
    }

    private static Style BuildItemStyle()
    {
        const string xaml =
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>" +
            "<Setter Property='Padding' Value='10,8'/>" +
            "<Setter Property='Margin' Value='0,0,0,2'/>" +
            "<Setter Property='Cursor' Value='Hand'/>" +
            "<Setter Property='HorizontalContentAlignment' Value='Stretch'/>" +
            "<Setter Property='FocusVisualStyle' Value='{x:Null}'/>" +
            "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
            "<Border x:Name='Bd' CornerRadius='8' Background='Transparent' Padding='{TemplateBinding Padding}'>" +
            "<ContentPresenter HorizontalAlignment='Stretch'/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#16FFFFFF'/></Trigger>" +
            "<Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='#333B82F6'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>";
        return (Style)XamlReader.Parse(xaml);
    }
}
