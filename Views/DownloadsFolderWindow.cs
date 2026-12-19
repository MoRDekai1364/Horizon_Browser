using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public sealed class DownloadsFolderWindow : Window
{
    private sealed record Entry(string Path, string Name, bool IsDirectory, long Size, DateTime Modified, string Parent);

    private readonly TextBlock _pathText = new();
    private readonly TextBox _search = new();
    private readonly TextBlock _searchHint = new();
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new();
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private CancellationTokenSource? _cts;
    private string _folder = "";
    private string? _pendingSelect;
    private bool _suppressSearch;

    public DownloadsFolderWindow(string folder, string? select, bool focusSearch)
    {
        Title = "Downloads";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        Width = 780;
        Height = 540;
        MinWidth = 520;
        MinHeight = 340;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16));
        Foreground = Brushes.White;

        var titleBar = BuildTitleBar();
        var toolbar = BuildToolbar();

        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.Foreground = Brushes.White;
        _list.Margin = new Thickness(0, 4, 0, 0);
        _list.ItemContainerStyle = BuildItemStyle();
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.MouseDoubleClick += (_, _) => OpenSelected();

        _status.Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
        _status.FontSize = 11;
        _status.Margin = new Thickness(14, 6, 14, 8);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(titleBar, 0);
        Grid.SetRow(toolbar, 1);
        Grid.SetRow(_list, 2);
        Grid.SetRow(_status, 3);
        grid.Children.Add(titleBar);
        grid.Children.Add(toolbar);
        grid.Children.Add(_list);
        grid.Children.Add(_status);

        Content = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = grid
        };

        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            Refresh();
        };

        KeyDown += OnWindowKeyDown;
        Closed += (_, _) =>
        {
            _searchTimer.Stop();
            _cts?.Cancel();
        };

        Navigate(folder, select, focusSearch);
    }

    public void Navigate(string folder, string? select, bool focusSearch)
    {
        _folder = folder;
        _pendingSelect = select;
        _pathText.Text = folder;
        _pathText.ToolTip = folder;
        _suppressSearch = true;
        _search.Text = "";
        _suppressSearch = false;
        _searchHint.Visibility = Visibility.Visible;
        Refresh();
        if (focusSearch)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _search.Focus();
                Keyboard.Focus(_search);
            }), DispatcherPriority.Input);
        }
    }

    private Border BuildTitleBar()
    {
        var title = new TextBlock
        {
            Text = "Downloads",
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF)),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0)
        };
        var close = IconButton("\uE711", "Close", Close);
        close.Margin = new Thickness(0, 0, 8, 0);
        var row = new DockPanel { Height = 38, LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(title);
        var bar = new Border { Background = Brushes.Transparent, Child = row };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 1)
            {
                try { DragMove(); } catch { }
            }
        };
        return bar;
    }

    private Grid BuildToolbar()
    {
        var up = IconButton("\uE74A", "Up one folder", GoUp);
        up.Margin = new Thickness(10, 0, 6, 0);

        _pathText.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB));
        _pathText.FontSize = 12;
        _pathText.VerticalAlignment = VerticalAlignment.Center;
        _pathText.TextTrimming = TextTrimming.CharacterEllipsis;
        _pathText.Margin = new Thickness(0, 0, 10, 0);

        _search.Width = 220;
        _search.Height = 28;
        _search.Padding = new Thickness(8, 4, 8, 4);
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x1F, 0x23));
        _search.Foreground = Brushes.White;
        _search.CaretBrush = Brushes.White;
        _search.BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        _search.BorderThickness = new Thickness(1);
        _search.FontSize = 12;
        _search.TextChanged += (_, _) =>
        {
            _searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_suppressSearch) return;
            _searchTimer.Stop();
            _searchTimer.Start();
        };

        _searchHint.Text = "Search files";
        _searchHint.Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
        _searchHint.FontSize = 12;
        _searchHint.IsHitTestVisible = false;
        _searchHint.VerticalAlignment = VerticalAlignment.Center;
        _searchHint.Margin = new Thickness(10, 0, 0, 0);

        var searchHost = new Grid { Margin = new Thickness(0, 0, 8, 0) };
        searchHost.Children.Add(_search);
        searchHost.Children.Add(_searchHint);

        var explorer = TextButton("Open in File Explorer", OpenInExplorer);
        explorer.Margin = new Thickness(0, 0, 10, 0);

        var grid = new Grid { Height = 44 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(up, 0);
        Grid.SetColumn(_pathText, 1);
        Grid.SetColumn(searchHost, 2);
        Grid.SetColumn(explorer, 3);
        grid.Children.Add(up);
        grid.Children.Add(_pathText);
        grid.Children.Add(searchHost);
        grid.Children.Add(explorer);
        return grid;
    }

    private static Border IconButton(string glyph, string tip, Action action)
    {
        var text = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var button = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tip,
            Child = text
        };
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        return button;
    }

    private static Border TextButton(string label, Action action)
    {
        var rest = Color.FromRgb(0x3B, 0x82, 0xF6);
        var hover = Color.FromRgb(0x25, 0x63, 0xEB);
        var text = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var button = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 5, 12, 5),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(rest),
            Cursor = Cursors.Hand,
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

    private static Style BuildItemStyle()
    {
        const string xaml =
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>" +
            "<Setter Property='Padding' Value='10,6'/>" +
            "<Setter Property='Margin' Value='6,1'/>" +
            "<Setter Property='HorizontalContentAlignment' Value='Stretch'/>" +
            "<Setter Property='FocusVisualStyle' Value='{x:Null}'/>" +
            "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
            "<Border x:Name='Bd' CornerRadius='7' Background='Transparent' Padding='{TemplateBinding Padding}'>" +
            "<ContentPresenter HorizontalAlignment='Stretch'/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#14FFFFFF'/></Trigger>" +
            "<Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='#333B82F6'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>";
        return (Style)XamlReader.Parse(xaml);
    }

    private async void Refresh()
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        string folder = _folder;
        string query = _search.Text.Trim();
        _list.Items.Clear();
        _status.Text = query.Length > 0 ? "Searching..." : "Loading...";
        List<Entry> entries;
        try
        {
            entries = await Task.Run(() => Load(folder, query, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) _status.Text = ex.Message;
            return;
        }
        if (cts.IsCancellationRequested) return;

        object? toSelect = null;
        foreach (Entry entry in entries)
        {
            Grid row = BuildRow(entry, query.Length > 0);
            _list.Items.Add(row);
            if (_pendingSelect != null && string.Equals(entry.Path, _pendingSelect, StringComparison.OrdinalIgnoreCase))
                toSelect = row;
        }
        _status.Text = entries.Count == 0
            ? (query.Length > 0 ? "No matching files" : "This folder is empty")
            : (entries.Count >= 1500 ? "Showing the first 1500 items" : entries.Count + (entries.Count == 1 ? " item" : " items"));
        if (toSelect != null)
        {
            _list.SelectedItem = toSelect;
            _list.ScrollIntoView(toSelect);
        }
        _pendingSelect = null;
    }

    private static List<Entry> Load(string folder, string query, CancellationToken token)
    {
        var result = new List<Entry>();
        var dir = new DirectoryInfo(folder);
        if (!dir.Exists) return result;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = query.Length > 0,
            ReturnSpecialDirectories = false
        };
        foreach (FileSystemInfo info in dir.EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (query.Length > 0 && info.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
            bool isDir = info is DirectoryInfo;
            long size = 0;
            if (info is FileInfo file)
            {
                try { size = file.Length; } catch { }
            }
            string parent = Path.GetDirectoryName(info.FullName) ?? folder;
            result.Add(new Entry(info.FullName, info.Name, isDir, size, info.LastWriteTime, parent));
            if (result.Count >= 1500) break;
        }
        IEnumerable<Entry> ordered = query.Length > 0
            ? result.OrderByDescending(e => e.Modified)
            : result.OrderByDescending(e => e.IsDirectory).ThenByDescending(e => e.Modified);
        return ordered.ToList();
    }

    private Grid BuildRow(Entry entry, bool showParent)
    {
        var icon = new TextBlock
        {
            Text = entry.IsDirectory ? "\uE8B7" : "\uE8A5",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 15,
            Foreground = entry.IsDirectory
                ? new SolidColorBrush(Color.FromRgb(0xF5, 0xC4, 0x51))
                : new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
            VerticalAlignment = VerticalAlignment.Center
        };
        var name = new TextBlock
        {
            Text = entry.Name,
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF)),
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = entry.Path
        };
        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        nameStack.Children.Add(name);
        if (showParent && !string.Equals(entry.Parent, _folder, StringComparison.OrdinalIgnoreCase))
        {
            nameStack.Children.Add(new TextBlock
            {
                Text = entry.Parent,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        var size = new TextBlock
        {
            Text = entry.IsDirectory ? "" : FormatSize(entry.Size),
            Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var date = new TextBlock
        {
            Text = entry.Modified.ToString("g", CultureInfo.CurrentCulture),
            Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new Grid { Tag = entry, Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(nameStack, 1);
        Grid.SetColumn(size, 2);
        Grid.SetColumn(date, 3);
        row.Children.Add(icon);
        row.Children.Add(nameStack);
        row.Children.Add(size);
        row.Children.Add(date);
        return row;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        string[] units = { "KB", "MB", "GB", "TB" };
        double value = bytes / 1024.0;
        int index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return value.ToString(value >= 100 ? "0" : "0.#", CultureInfo.CurrentCulture) + " " + units[index];
    }

    private Entry? SelectedEntry() => _list.SelectedItem is Grid grid && grid.Tag is Entry entry ? entry : null;

    private void OpenSelected()
    {
        Entry? entry = SelectedEntry();
        if (entry == null) return;
        if (entry.IsDirectory)
        {
            _folder = entry.Path;
            _pathText.Text = entry.Path;
            _pathText.ToolTip = entry.Path;
            _suppressSearch = true;
            _search.Text = "";
            _suppressSearch = false;
            Refresh();
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(entry.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Write("DL", $"Open file from downloads window failed: {ex.Message}");
        }
    }

    private void GoUp()
    {
        DirectoryInfo? parent = Directory.GetParent(_folder);
        if (parent == null) return;
        string previous = _folder;
        Navigate(parent.FullName, previous, false);
    }

    private void OpenInExplorer()
    {
        try
        {
            Entry? entry = SelectedEntry();
            if (entry != null && !entry.IsDirectory)
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + entry.Path + "\"") { UseShellExecute = true });
            else if (entry != null)
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + entry.Path + "\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _folder + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Write("DL", $"Open in File Explorer failed: {ex.Message}");
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_search.IsKeyboardFocused && _search.Text.Length > 0)
            {
                _search.Text = "";
                e.Handled = true;
                return;
            }
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            _search.Focus();
            _search.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && !_search.IsKeyboardFocused)
        {
            OpenSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Back && !_search.IsKeyboardFocused)
        {
            GoUp();
            e.Handled = true;
        }
    }
}
