using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public enum SessionRestoreChoice
{
    Later,
    Restore,
    Discard
}

public sealed class SessionRestoreItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private readonly Action _onSelectionChanged;

    public SessionRestoreItem(SessionTabEntry entry, Action onSelectionChanged)
    {
        Entry = entry;
        _onSelectionChanged = onSelectionChanged;

        string url = (entry.Url ?? "").Trim();
        string host = "";
        bool isHome = string.Equals(url.TrimEnd('/'), Controls.BrowserView.HomeSentinel, StringComparison.OrdinalIgnoreCase);

        if (!isHome && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            host = uri.Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        }

        string title = (entry.Title ?? "").Trim();
        if (isHome) title = string.IsNullOrEmpty(title) ? "Home" : title;
        else if (string.IsNullOrEmpty(title)) title = string.IsNullOrEmpty(host) ? url : host;

        Title = title;
        Subtitle = isHome ? "Homepage" : url;

        string seed = !string.IsNullOrEmpty(host) ? host : title;
        Initial = string.IsNullOrEmpty(seed) ? "?" : seed.Substring(0, 1).ToUpperInvariant();
    }

    public SessionTabEntry Entry { get; }
    public string Url => Entry.Url;
    public string Title { get; }
    public string Subtitle { get; }
    public string Initial { get; }
    public ImageSource? Icon => null;
    public bool HasIcon => false;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            _onSelectionChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class SessionRestoreWindow : Window
{
    private readonly ObservableCollection<SessionRestoreItem> _items = new();
    private readonly DateTime _savedUtc;
    private Action? _detachGlass;
    private bool _bulkUpdate;

    public SessionRestoreChoice Choice { get; private set; } = SessionRestoreChoice.Later;

    public IReadOnlyList<SessionTabEntry> SelectedTabs =>
        _items.Where(i => i.IsSelected).Select(i => i.Entry).ToList();

    public SessionRestoreWindow(SessionSnapshot snapshot)
    {
        InitializeComponent();

        _savedUtc = snapshot.SavedUtc;

        try
        {
            _detachGlass = CommandBarGlass.Attach(
                this,
                GlassBackdropHost,
                use => CardBaseBg.Visibility = use ? Visibility.Collapsed : Visibility.Visible,
                cornerRadius: 8,
                forceActive: true);
        }
        catch (Exception ex)
        {
            LogService.Write("SESSION", $"Restore window glass attach failed: {ex.Message}");
        }

        foreach (var tab in snapshot.Tabs.Where(t => !string.IsNullOrWhiteSpace(t.Url)))
            _items.Add(new SessionRestoreItem(tab, OnItemSelectionChanged));

        TabList.ItemsSource = _items;
        Closed += (_, _) =>
        {
            try { _detachGlass?.Invoke(); }
            catch (Exception ex) { LogService.Write("SESSION", $"Restore window glass detach failed: {ex.Message}"); }
            _detachGlass = null;
        };

        UpdateState();
    }

    private void OnItemSelectionChanged()
    {
        if (_bulkUpdate) return;
        UpdateState();
    }

    private void UpdateState()
    {
        int total = _items.Count;
        int selected = _items.Count(i => i.IsSelected);

        string tabWord = total == 1 ? "tab" : "tabs";
        string when = "";
        try { when = " \u00B7 saved " + _savedUtc.ToLocalTime().ToString("g"); }
        catch { }
        TxtSummary.Text = $"{total} {tabWord}{when}";
        TxtSelected.Text = $"{selected} of {total} selected";

        _bulkUpdate = true;
        try
        {
            ChkAll.IsChecked = selected == 0 ? false : selected == total ? true : (bool?)null;
        }
        finally
        {
            _bulkUpdate = false;
        }

        BtnRestoreSelected.IsEnabled = selected > 0;
        BtnRestoreAll.IsEnabled = total > 0;
    }

    private void SetAll(bool value)
    {
        _bulkUpdate = true;
        try
        {
            foreach (var item in _items) item.IsSelected = value;
        }
        finally
        {
            _bulkUpdate = false;
        }
        UpdateState();
    }

    private void Finish(SessionRestoreChoice choice)
    {
        Choice = choice;
        LogService.Write("SESSION", $"Restore window result: {choice} ({SelectedTabs.Count} of {_items.Count} selected).");
        Close();
    }

    private static bool IsInsideCheckBox(DependencyObject? d, DependencyObject stop)
    {
        while (d != null && d != stop)
        {
            if (d is CheckBox) return true;
            d = d is Visual || d is Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Finish(SessionRestoreChoice.Later);
        }
        else if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            SetAll(true);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
        catch (Exception ex) { LogService.Write("SESSION", $"Restore window drag failed: {ex.Message}"); }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Finish(SessionRestoreChoice.Later);

    private void ChkAll_Click(object sender, RoutedEventArgs e)
    {
        if (_bulkUpdate) return;
        SetAll(ChkAll.IsChecked == true);
    }

    private void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement row || row.DataContext is not SessionRestoreItem item) return;
        if (IsInsideCheckBox(e.OriginalSource as DependencyObject, row)) return;
        item.IsSelected = !item.IsSelected;
        e.Handled = true;
    }

    private void BtnDiscard_Click(object sender, RoutedEventArgs e) => Finish(SessionRestoreChoice.Discard);

    private void BtnRestoreAll_Click(object sender, RoutedEventArgs e)
    {
        SetAll(true);
        Finish(SessionRestoreChoice.Restore);
    }

    private void BtnRestoreSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_items.All(i => !i.IsSelected)) return;
        Finish(SessionRestoreChoice.Restore);
    }
}