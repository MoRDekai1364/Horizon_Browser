using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using Microsoft.Win32;
using Horizon.Stealth.Services;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System;
using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;


namespace Horizon.Stealth.Views;

public static class SearchHighlight
{
    public static readonly DependencyProperty SourceTextProperty =
        DependencyProperty.RegisterAttached("SourceText", typeof(string), typeof(SearchHighlight), new PropertyMetadata(null, OnChanged));
    public static readonly DependencyProperty QueryProperty =
        DependencyProperty.RegisterAttached("Query", typeof(string), typeof(SearchHighlight), new PropertyMetadata(null, OnChanged));

    public static string GetSourceText(DependencyObject obj) => (string)obj.GetValue(SourceTextProperty);
    public static void SetSourceText(DependencyObject obj, string value) => obj.SetValue(SourceTextProperty, value);
    public static string GetQuery(DependencyObject obj) => (string)obj.GetValue(QueryProperty);
    public static void SetQuery(DependencyObject obj, string value) => obj.SetValue(QueryProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb) return;

        string text = GetSourceText(tb) ?? "";
        string query = GetQuery(tb) ?? "";

        tb.Inlines.Clear();

        if (string.IsNullOrEmpty(query))
        {
            tb.Inlines.Add(new Run(text));
            return;
        }

        Brush accent = tb.TryFindResource("Brush_Accent") as Brush ?? Brushes.Orange;
        
        string normText = text.Replace("-", "").Replace(" ", "").ToLowerInvariant();
        string normQuery = query.Replace("-", "").Replace(" ", "").ToLowerInvariant();

        if (string.IsNullOrEmpty(normQuery) || !normText.Contains(normQuery))
        {
            tb.Inlines.Add(new Run(text));
            return;
        }

        bool[] highlightMap = new bool[text.Length];
        
        int matchNormIndex = normText.IndexOf(normQuery);
        while (matchNormIndex >= 0)
        {
            int currentNorm = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '-' && c != ' ')
                {
                    if (currentNorm >= matchNormIndex && currentNorm < matchNormIndex + normQuery.Length)
                        highlightMap[i] = true;
                    currentNorm++;
                }
                else if (currentNorm > matchNormIndex && currentNorm < matchNormIndex + normQuery.Length)
                {
                    highlightMap[i] = true;
                }
            }
            matchNormIndex = normText.IndexOf(normQuery, matchNormIndex + normQuery.Length);
        }

        int start = 0;
        bool isHighlighting = false;

        for (int i = 0; i < text.Length; i++)
        {
            if (highlightMap[i] != isHighlighting)
            {
                if (i > start)
                {
                    var run = new Run(text.Substring(start, i - start));
                    if (isHighlighting)
                    {
                        run.FontWeight = FontWeights.Bold;
                        run.Foreground = accent;
                    }
                    tb.Inlines.Add(run);
                }
                start = i;
                isHighlighting = highlightMap[i];
            }
        }

        if (start < text.Length)
        {
            var run = new Run(text.Substring(start));
            if (isHighlighting)
            {
                run.FontWeight = FontWeights.Bold;
                run.Foreground = accent;
            }
            tb.Inlines.Add(run);
        }
    }
}

public static class SearchIndex
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.RegisterAttached("Label", typeof(string), typeof(SearchIndex), new PropertyMetadata(null));
    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.RegisterAttached("Description", typeof(string), typeof(SearchIndex), new PropertyMetadata(null));

    public static string GetLabel(DependencyObject obj) => (string)obj.GetValue(LabelProperty);
    public static void SetLabel(DependencyObject obj, string value) => obj.SetValue(LabelProperty, value);
    public static string GetDescription(DependencyObject obj) => (string)obj.GetValue(DescriptionProperty);
    public static void SetDescription(DependencyObject obj, string value) => obj.SetValue(DescriptionProperty, value);
}

public partial class SettingsWindow : Window
    {
        private static readonly string StartVideosFolder =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "start_videos");

        public class VideoEntry : INotifyPropertyChanged
        {
            public string Name { get; set; } = "";
            private bool _isSelected;
            public bool IsSelected
            {
                get => _isSelected;
                set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
            }
            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private ObservableCollection<VideoEntry> _customVideos = new();
        private bool _suppressVideoOptionEvents = false;

        private IEnumerable<string> GetAvailableVideoFiles()
        {
            try
            {
                if (!Directory.Exists(StartVideosFolder)) return Enumerable.Empty<string>();
                return Directory.GetFiles(StartVideosFolder, "*.*")
                    .Where(f => f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".wmv", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".mov", StringComparison.OrdinalIgnoreCase))
                    .Select(Path.GetFileName)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)!;
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "GetAvailableVideoFiles");
                return Enumerable.Empty<string>();
            }
        }

        private void LoadStartupVideoOptions()
        {
            _suppressVideoOptionEvents = true;
            var s = SettingsService.Current;

            var files = GetAvailableVideoFiles().ToList();

            CboStartupVideoFile.Items.Clear();
            foreach (var f in files) CboStartupVideoFile.Items.Add(f);
            if (!string.IsNullOrEmpty(s.StartupVideoFileName) && CboStartupVideoFile.Items.Contains(s.StartupVideoFileName))
                CboStartupVideoFile.SelectedItem = s.StartupVideoFileName;
            else if (CboStartupVideoFile.Items.Count > 0)
                CboStartupVideoFile.SelectedIndex = 0;

            _customVideos = new ObservableCollection<VideoEntry>(
                files.Select(f => new VideoEntry { Name = f, IsSelected = s.StartupVideoCustomList.Contains(f) }));
            LstCustomVideos.ItemsSource = _customVideos;

            SelectComboBoxByTag(CboVideoPlayOrder, string.IsNullOrEmpty(s.StartupVideoOrder) ? "Sequential" : s.StartupVideoOrder);

            switch (s.StartupVideoMode)
            {
                case "Random": RbVideoModeRandom.IsChecked = true; break;
                case "Custom": RbVideoModeCustom.IsChecked = true; break;
                default: RbVideoModeFixed.IsChecked = true; break;
            }

            UpdateStartupVideoOptionsVisibility();
            _suppressVideoOptionEvents = false;
        }

        private void UpdateStartupVideoOptionsVisibility()
        {
            bool enabled = ChkStartupVideo.IsChecked == true;
            PnlStartupVideoOptions.IsEnabled = enabled;

            CboStartupVideoFile.Visibility = RbVideoModeFixed.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            LstCustomVideos.Visibility = RbVideoModeCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            CboVideoPlayOrder.Visibility = RbVideoModeCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SaveStartupVideoOptions()
        {
            var s = SettingsService.Current;

            s.StartupVideoMode = RbVideoModeRandom.IsChecked == true ? "Random"
                                : RbVideoModeCustom.IsChecked == true ? "Custom"
                                : "Fixed";

            if (CboStartupVideoFile.SelectedItem is string selectedFile)
                s.StartupVideoFileName = selectedFile;

            s.StartupVideoCustomList = _customVideos.Where(v => v.IsSelected).Select(v => v.Name).ToList();

            if (CboVideoPlayOrder.SelectedItem is ComboBoxItem oi)
                s.StartupVideoOrder = oi.Tag?.ToString() ?? "Sequential";
        }

        private void BtnManageMedia_Click(object sender, RoutedEventArgs e)
        {
            var mgr = new MediaManagerWindow { Owner = this, InitialKind = MediaKind.StartupVideo };
            mgr.ShowDialog();
        }

        private void ChkStartupVideo_Toggled(object sender, RoutedEventArgs e) => UpdateStartupVideoOptionsVisibility();

        private void VideoMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressVideoOptionEvents) return;
            UpdateStartupVideoOptionsVisibility();
        }

        private void CboStartupVideoFile_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

        private void CboVideoPlayOrder_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

        private void CustomVideoCheck_Changed(object sender, RoutedEventArgs e) { }

        private void BtnOpenVideosFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!Directory.Exists(StartVideosFolder)) Directory.CreateDirectory(StartVideosFolder);
                Process.Start(new ProcessStartInfo { FileName = StartVideosFolder, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "BtnOpenVideosFolder_Click");
            }
        }

        private void BtnChangeStartupVideo_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dlg = new OpenFileDialog
                {
                    Filter = "Video files (*.mp4;*.wmv;*.mov)|*.mp4;*.wmv;*.mov|All files (*.*)|*.*",
                    Title = "Select a startup video"
                };
                if (dlg.ShowDialog() != true) return;

                if (!Directory.Exists(StartVideosFolder)) Directory.CreateDirectory(StartVideosFolder);

                string destFileName = Path.GetFileName(dlg.FileName);
                string destPath = Path.Combine(StartVideosFolder, destFileName);

                if (!string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                    File.Copy(dlg.FileName, destPath, overwrite: true);

                LoadStartupVideoOptions();
                CboStartupVideoFile.SelectedItem = destFileName;
                RbVideoModeFixed.IsChecked = true;
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "BtnChangeStartupVideo_Click");
                MessageBox.Show("Could not add the video.\n" + ex.Message);
            }
        }
    public event Action? SettingsApplied;

    public SettingsWindow()
    {
        InitializeComponent();
        Loaded += (_, __) =>
        {
            BuildGlassBackdrop();
            ApplyLocalization();
        };
        Closed += (_, __) => _detachGlassBackdrop?.Invoke();
        LoadState();
        LoadVersionDisplay();
        LoadDataFolderInfo();
        CboAppLanguage.SelectionChanged += CboAppLanguage_SelectionChanged;
    }

    private void LoadDataFolderInfo()
    {
        TxtDataFolder.Text = ConfigService.UserDataRoot;
        ChkShareData.IsChecked = ConfigService.DataFolderName == ConfigService.SharedFolderName;
        ChkShareData.IsEnabled = !ConfigService.IsDevMode && !ConfigService.IsPrimaryInstall;
        TxtDataFolderStatus.Text = ConfigService.IsDevMode
            ? "Dev profile."
            : ConfigService.IsPrimaryInstall ? "This is the daily driver." : "";
    }

    private void ChkShareData_Click(object sender, RoutedEventArgs e)
    {
        bool shared = ChkShareData.IsChecked == true;
        if (ConfigService.SetSharedData(shared, out string error))
        {
            LogService.Write("DATA", $"Share data set to {shared}");
            TxtDataFolderStatus.Text = "Quit Horizon and its Web Apps, then start it again to apply.";
        }
        else
        {
            ChkShareData.IsChecked = !shared;
            LogService.Write("DATA", "Share data change failed: " + error);
            TxtDataFolderStatus.Text = "Could not save: " + error;
        }
    }

    private Action? _detachGlassBackdrop;

    private void BuildGlassBackdrop()
    {
        // Identical glass backdrop pipeline to MainWindow.BuildWidgetBackdrop (Weather widget)
        var baseLayer = new Border();
        var wallBrush = new ImageBrush();
        bool isFlat = SettingsService.Current.DisableBlurEffects;
        var wallLayer = new Border
        {
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1.08, 1.08),
            Background = wallBrush,
            Effect = isFlat ? null : new BlurEffect
            {
                Radius = 32,
                KernelType = KernelType.Gaussian,
                RenderingBias = RenderingBias.Performance
            }
        };
        var tintLayer = new Border();
        var shadeLayer = new Border
        {
            Background = new LinearGradientBrush(
                Color.FromArgb(0x0F, 0, 0, 0),
                Color.FromArgb(0x1A, 0, 0, 0),
                90)
        };
        var glassHost = new Grid { Visibility = Visibility.Collapsed };
        glassHost.Children.Add(wallLayer);
        glassHost.Children.Add(tintLayer);
        glassHost.Children.Add(shadeLayer);
        GlassBackdropHost.Children.Add(baseLayer);
        GlassBackdropHost.Children.Add(glassHost);

        Rect? lastOverlap = null;
        void UpdateGlass(Rect? overlap)
        {
            lastOverlap = overlap;
            bool flat = SettingsService.Current.DisableBlurEffects;
            wallLayer.Effect = flat ? null : new BlurEffect
            {
                Radius = 32,
                KernelType = KernelType.Gaussian,
                RenderingBias = RenderingBias.Performance
            };
            glassHost.Clip = null;
            glassHost.Visibility = (flat || overlap == null || !Services.CommandBarGlass.IsHomeActive())
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        var unbind = WidgetBackdropService.Bind(this, wallBrush, overlap =>
        {
            UpdateGlass(overlap);
        });

        void Apply()
        {
            UpdateGlass(lastOverlap);
            bool flat = SettingsService.Current.DisableBlurEffects;
            var fallbackPanelColor = WeatherBridge.ThemeDarkWallpaper
                ? Color.FromArgb(0xF5, 0x16, 0x18, 0x20)
                : Color.FromArgb(0xF5, 0xF2, 0xF4, 0xF8);
            baseLayer.Background = Services.CommandBarGlass.ShouldUse()
                ? Brushes.Transparent
                : new SolidColorBrush(fallbackPanelColor);

            byte bgAlpha = TintService.Apply(0xD9);
            Color searchBg = WeatherBridge.ThemeDarkWallpaper
                ? Color.FromArgb(bgAlpha, 0x1A, 0x1A, 0x1A)
                : Color.FromArgb(bgAlpha, 0xFF, 0xFF, 0xFF);
            tintLayer.Background = HomePageView.CreateSearchBarBackgroundBrush(searchBg);
            wallLayer.Opacity = (!flat && WeatherBridge.ThemeWallpaper != null)
                ? Math.Clamp(0.55 * SettingsService.Current.BackgroundOpacity, 0.0, 1.0)
                : 0.0;
        }

        Apply();
        var detachCmdGlass = Services.CommandBarGlass.Attach(this, GlassBackdropHost, _ =>
        {
            glassHost.Visibility = Visibility.Collapsed;
            Apply();
        });
        Action handler = () => Dispatcher.BeginInvoke(new Action(Apply));
        WeatherBridge.ThemeUpdated += handler;
        Controls.HomeGlassMotion.BlurSettingChanged += handler;
        _detachGlassBackdrop = () =>
        {
            detachCmdGlass();
            WeatherBridge.ThemeUpdated -= handler;
            Controls.HomeGlassMotion.BlurSettingChanged -= handler;
            unbind();
        };
    }

    private void TitleBarRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void TxtSettingsSearch_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void TxtSettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        FilterSettingsRows(TxtSettingsSearch.Text?.Trim() ?? "");
    }

    private static IEnumerable<DependencyObject> GetChildrenAggressive(DependencyObject parent)
    {
        if (parent == null) yield break;

        if (parent is ContentControl cc && cc.Content is DependencyObject cDo) yield return cDo;
        else if (parent is Decorator dec && dec.Child is DependencyObject dChild) yield return dChild;
        else if (parent is Panel p) { foreach (UIElement child in p.Children) yield return child; }
        else if (parent is ItemsControl ic) { foreach (var item in ic.Items) if (item is DependencyObject iDo) yield return iDo; }

        foreach (var child in LogicalTreeHelper.GetChildren(parent))
            if (child is DependencyObject d) yield return d;
    }

    private static IEnumerable<T> FindDescendantsAggressive<T>(DependencyObject root, HashSet<DependencyObject>? visited = null) where T : DependencyObject
    {
        visited ??= new HashSet<DependencyObject>();
        if (root == null || !visited.Add(root)) yield break;

        if (root is T match) yield return match;

        foreach (var child in GetChildrenAggressive(root))
        {
            foreach (var descendant in FindDescendantsAggressive<T>(child, visited))
                yield return descendant;
        }
    }

    private sealed class SettingsSearchResult
    {
        public string Label { get; set; } = "";
        public string SectionName { get; set; } = "";
        public string TabName { get; set; } = "";
        public string Breadcrumb { get; set; } = "";
        public string Description { get; set; } = "";
        public string Query { get; set; } = "";
        public int TabIndex { get; set; }
        public int Relevance { get; set; }
        public TabItem Tab { get; set; } = null!;
        public FrameworkElement AnchorElement { get; set; } = null!;
        public FrameworkElement? Control { get; set; }
    }

    private sealed class SettingsSearchGroup
    {
        public string SectionHeader { get; set; } = "";
        public List<SettingsSearchResult> Rows { get; set; } = new();
    }

    private static string FindSectionHeader(FrameworkElement element)
    {
        FrameworkElement? current = element;
        while (current != null)
        {
            Panel? p = current.Parent as Panel ?? LogicalTreeHelper.GetParent(current) as Panel;
            if (p != null)
            {
                int index = p.Children.IndexOf(current);
                if (index >= 0)
                {
                    for (int i = index - 1; i >= 0; i--)
                    {
                        if (p.Children[i] is TextBlock tb && (tb.FontWeight == FontWeights.Bold || tb.FontWeight == FontWeights.SemiBold || tb.FontSize >= 14))
                            return tb.Text;
                    }
                }
            }
            current = (current.Parent as FrameworkElement) ?? (LogicalTreeHelper.GetParent(current) as FrameworkElement);
        }
        return "";
    }

    private static bool IsAncestorOf(DependencyObject ancestor, DependencyObject node)
    {
        var current = node;
        while (current != null)
        {
            if (current == ancestor) return true;
            current = LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private static bool IsCoveredByTag(DependencyObject candidate, List<DependencyObject> taggedElements)
    {
        foreach (var tagged in taggedElements)
        {
            if (IsAncestorOf(tagged, candidate) || IsAncestorOf(candidate, tagged))
                return true;
        }
        return false;
    }

    private static string? GetToolTipText(FrameworkElement el)
    {
        if (el.ToolTip is string s) return s;
        if (el.ToolTip is ToolTip t && t.Content is string ts) return ts;
        return null;
    }

    private List<SettingsSearchResult>? _searchIndexCache;

    private void BuildSearchIndex()
    {
        if (_searchIndexCache != null) return;
        _searchIndexCache = new List<SettingsSearchResult>();

        for (int tabIndex = 0; tabIndex < TabsMain.Items.Count; tabIndex++)
        {
            var tab = (TabItem)TabsMain.Items[tabIndex]!;
            var tabName = tab.Header?.ToString() ?? "";
            
            DependencyObject rootToSearch = (tab.Content as DependencyObject) ?? tab;
            var allElements = FindDescendantsAggressive<FrameworkElement>(rootToSearch).ToList();
            var explicitlyTagged = new HashSet<DependencyObject>();

            foreach (var el in allElements)
            {
                string explicitLabel = SearchIndex.GetLabel(el);
                if (!string.IsNullOrWhiteSpace(explicitLabel))
                {
                    explicitlyTagged.Add(el);
                    _searchIndexCache.Add(new SettingsSearchResult {
                        Label = explicitLabel, Description = SearchIndex.GetDescription(el) ?? "",
                        SectionName = FindSectionHeader(el), TabName = tabName, TabIndex = tabIndex,
                        Tab = tab, AnchorElement = el, Control = el
                    });
                }
            }

            foreach (var control in allElements.OfType<ContentControl>())
            {
                if ((control is CheckBox || control is RadioButton || control is Button) && !IsCoveredByTag(control, explicitlyTagged.ToList()))
                {
                    if (control.Content is string contentStr && !string.IsNullOrWhiteSpace(contentStr))
                    {
                        _searchIndexCache.Add(new SettingsSearchResult {
                            Label = contentStr, Description = GetToolTipText(control) ?? "",
                            SectionName = FindSectionHeader(control), TabName = tabName, TabIndex = tabIndex,
                            Tab = tab, AnchorElement = control, Control = control
                        });
                    }
                }
            }

            foreach (var panel in allElements.OfType<Panel>())
            {
                var children = panel.Children.OfType<FrameworkElement>().ToList();
                for (int i = 0; i < children.Count; i++)
                {
                    if (children[i] is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text) && tb.FontWeight != FontWeights.Bold)
                    {
                        if (IsCoveredByTag(tb, explicitlyTagged.ToList())) continue;

                        Control? targetControl = null;
                        for (int j = i + 1; j < Math.Min(i + 3, children.Count); j++)
                        {
                            if (children[j] is ComboBox || children[j] is TextBox || children[j] is Slider)
                            {
                                targetControl = (Control)children[j];
                                break;
                            }
                            if (children[j] is TextBlock nextTb && (nextTb.FontWeight == FontWeights.Bold || nextTb.FontWeight == FontWeights.SemiBold)) break; 
                        }

                        if (targetControl != null && !IsCoveredByTag(targetControl, explicitlyTagged.ToList()))
                        {
                            _searchIndexCache.Add(new SettingsSearchResult
                            {
                                Label = tb.Text.TrimEnd(':'),
                                Description = GetToolTipText(targetControl) ?? "",
                                SectionName = FindSectionHeader(tb),
                                TabName = tabName, TabIndex = tabIndex,
                                Tab = tab, AnchorElement = tb, Control = targetControl
                            });
                        }
                    }
                }
            }
        }
    }

    private void FilterSettingsRows(string query)
    {
        bool hasQuery = !string.IsNullOrEmpty(query);

        if (!hasQuery)
        {
            TabsMain.Visibility = Visibility.Visible;
            GridSearchResults.Visibility = Visibility.Collapsed;
            ItemsSearchResults.ItemsSource = null;
            return;
        }

        BuildSearchIndex();

        var results = new List<SettingsSearchResult>();
        string normQuery = query.Replace("-", "").Replace(" ", "").ToLowerInvariant();

        foreach (var item in _searchIndexCache!)
        {
            string normLabel = item.Label.Replace("-", "").Replace(" ", "").ToLowerInvariant();
            string normDesc = item.Description.Replace("-", "").Replace(" ", "").ToLowerInvariant();

            int relevance = 0;
            if (item.Label.Equals(query, StringComparison.OrdinalIgnoreCase)) relevance = 110;
            else if (normLabel == normQuery) relevance = 100;
            else if (normLabel.StartsWith(normQuery)) relevance = 75;
            else if (normLabel.Contains(normQuery)) relevance = 50;
            else if (normDesc.Contains(normQuery)) relevance = 25;

            if (relevance > 0)
            {
                var clone = new SettingsSearchResult
                {
                    Label = item.Label,
                    Description = item.Description,
                    SectionName = item.SectionName,
                    TabName = item.TabName,
                    Breadcrumb = string.IsNullOrEmpty(item.SectionName) ? $"found in {item.TabName}" : $"found in {item.TabName} > {item.SectionName}",
                    Query = query,
                    TabIndex = item.TabIndex,
                    Relevance = relevance,
                    Tab = item.Tab,
                    AnchorElement = item.AnchorElement,
                    Control = item.Control
                };
                results.Add(clone);
            }
        }

        if (results.Count == 0)
        {
            LogService.RecordCrash(new Exception($"ZERO RESULTS for \"{query}\" (Index Size: {_searchIndexCache.Count})"), "SearchZeroResultsDiag");
        }

        var groups = results
            .GroupBy(r => r.TabIndex)
            .OrderBy(g => g.Key)
            .Select(g => new SettingsSearchGroup
            {
                SectionHeader = $"{g.First().TabName} // ({g.Count()} results)",
                Rows = g.OrderByDescending(r => r.Relevance).ToList()
            })
            .ToList();

        ItemsSearchResults.ItemsSource = groups;

        bool hasResults = results.Count > 0;
        TxtResultsSummary.Text = hasResults
            ? $"Showing 1-{results.Count} of {results.Count} results for \"{query}\""
            : "";

        ScrollSearchResults.Visibility = hasResults ? Visibility.Visible : Visibility.Collapsed;
        PnlEmptyState.Visibility = hasResults ? Visibility.Collapsed : Visibility.Visible;
        if (!hasResults)
            TxtEmptyStateDetail.Text = $"Nothing found for \"{query}\". Check the spelling or try a different term.";

        BtnFilterAll.Content = $"ALL ({results.Count})";
        BtnFilterSettings.Content = $"SETTINGS ({results.Count})";

        TabsMain.Visibility = Visibility.Collapsed;
        GridSearchResults.Visibility = Visibility.Visible;
    }

    private void SetSearchFilterActive(bool allActive)
    {
        BtnFilterAll.Background = allActive ? (Brush)FindResource("Brush_Accent") : Brushes.Transparent;
        BtnFilterAll.Foreground = allActive ? Brushes.Black : (Brush)FindResource("Brush_SoftText");
        BtnFilterSettings.Background = !allActive ? (Brush)FindResource("Brush_Accent") : Brushes.Transparent;
        BtnFilterSettings.Foreground = !allActive ? Brushes.Black : (Brush)FindResource("Brush_SoftText");
    }

    private void BtnFilterAll_Click(object sender, RoutedEventArgs e)
    {
        SetSearchFilterActive(allActive: true);
    }

    private void BtnFilterSettings_Click(object sender, RoutedEventArgs e)
    {
        SetSearchFilterActive(allActive: false);
    }

    private void BtnGoToSetting_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not SettingsSearchResult result)
            return;

        TxtSettingsSearch.Text = "";
        TabsMain.SelectedItem = result.Tab;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            result.AnchorElement.BringIntoView();
            FlashElement(result.AnchorElement);
            result.Control?.Focus();
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void FlashElement(FrameworkElement el)
    {
        Color accentColor = ((SolidColorBrush)FindResource("Brush_Accent")).Color;

        if (el is Panel panel)
        {
            Color highlight = Color.FromArgb(90, accentColor.R, accentColor.G, accentColor.B);
            var brush = new SolidColorBrush(Colors.Transparent);
            panel.Background = brush;

            var anim = new ColorAnimation
            {
                From = highlight,
                To = Colors.Transparent,
                Duration = TimeSpan.FromMilliseconds(900),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
            return;
        }

        if (el is TextBlock tb)
        {
            Color original = (tb.Foreground as SolidColorBrush)?.Color ?? Colors.White;
            var flashBrush = new SolidColorBrush(accentColor);
            tb.Foreground = flashBrush;

            var anim = new ColorAnimation
            {
                From = accentColor,
                To = original,
                Duration = TimeSpan.FromMilliseconds(900),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            flashBrush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
        }
    }

    private void TxtSettingsSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            TxtSettingsSearch.Text = "";
            e.Handled = true;
        }
    }

    private void BtnSettingsMinimize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void BtnSettingsMaximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
            SizeToContent = SizeToContent.WidthAndHeight;
        }
        else
        {
            SizeToContent = SizeToContent.Manual;
            WindowState = WindowState.Maximized;
        }
    }

    private void BtnSettingsClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private bool _isRestoringTab = true;
    private bool _isLoadingVersion = false;

    private void BtnOpenHomepageSettings_Click(object sender, RoutedEventArgs e)
{
    var win = new HomePageSettingsWindow { Owner = this };
    win.ShowDialog();
}

private void BtnFeedback_Click(object sender, RoutedEventArgs e)
{
    FeedbackWindow.ShowSingleton(this);
}

private void BtnChooseDownloadFolder_Click(object sender, RoutedEventArgs e)
{
    string current = TxtDefaultDownloadFolder.Text;
    string fallback = Directory.Exists(SettingsService.Current.DownloadsPath)
        ? SettingsService.Current.DownloadsPath
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    var dlg = new OpenFolderDialog
    {
        Title = "Select default download folder",
        InitialDirectory = Directory.Exists(current) ? current : fallback
    };
    if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        TxtDefaultDownloadFolder.Text = dlg.FolderName;
}

private void BtnClearDownloadFolder_Click(object sender, RoutedEventArgs e)
{
    TxtDefaultDownloadFolder.Text = "";
}

private void BtnResetHome_Click(object sender, RoutedEventArgs e)
{
    TxtHome.Text = "horizon://home";
}

private void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // Clamp growth to the visible work area (excludes the taskbar), minus a
        // roughly "one finger width" margin (~60px) on each dimension so the
        // window never grows edge-to-edge or gets its bottom buttons hidden
        // behind the taskbar.
        const double edgeMargin = 60.0;

        double workAreaWidth  = SystemParameters.WorkArea.Width;
        double workAreaHeight = SystemParameters.WorkArea.Height;

        MaxWidth  = Math.Max(MinWidth, workAreaWidth  - edgeMargin);
        MaxHeight = workAreaHeight - edgeMargin;

        for (int i = 0; i < TabsMain.Items.Count; i++)
        {
            TabsMain.SelectedIndex = i;
            TabsMain.UpdateLayout();
        }
        TabsMain.SelectedIndex = 0;
        TabsMain.UpdateLayout();

        int savedIndex = SettingsService.Current.LastSettingsTabIndex;
        if (savedIndex >= 0 && savedIndex < TabsMain.Items.Count)
            TabsMain.SelectedIndex = savedIndex;

        _isRestoringTab = false;

        _ = Task.Run(() =>
        {
            var detected = InstallationDiscoveryService.DiscoverInstallations();
            if (detected.Count > 0)
            {
                Dispatcher.Invoke(() =>
                {
                    BtnDetectedInstallations.Visibility = Visibility.Visible;
                    BtnDetectedInstallations.Content = $"EXISTING INSTALLS ({detected.Count})";
                    BtnDetectedInstallations.Tag = detected;
                });
            }
        });
    }

    private void TabsMain_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRestoringTab) return;
        if (sender != TabsMain) return; // ignore bubbled events from nested controls, if any

        SettingsService.Current.LastSettingsTabIndex = TabsMain.SelectedIndex;
        SettingsService.Save();
    }

    private void LoadVersionDisplay()
    {
        _isLoadingVersion = true;

        string? versionPath = ResolvePath("version.txt");
        if (versionPath == null)
        {
            TblVersionDisplay.Text = "VERSION UNKNOWN";
            SetComboByTag(CboUpdateChannel, "release");
            _isLoadingVersion = false;
            return;
        }

        string raw;
        try { raw = File.ReadAllText(versionPath).Trim(); }
        catch
        {
            TblVersionDisplay.Text = "VERSION UNREADABLE";
            SetComboByTag(CboUpdateChannel, "release");
            _isLoadingVersion = false;
            return;
        }

        string normalized = ParseVersion(raw);
        string channel = ParseChannel(raw);
        string buildId = BuildIdentityService.GetReleaseBuildId();

        TblVersionDisplay.Text = string.IsNullOrEmpty(channel)
            ? $"VERSION {normalized}  \u2022  BUILD {buildId}"
            : $"VERSION {normalized} {channel.ToUpperInvariant()}  \u2022  BUILD {buildId}";

        SetComboByTag(CboUpdateChannel, channel);
        _isLoadingVersion = false;

        UpdateDebugModeUi();
        LoadChangelogDisplay();
    }

    private void UpdateDebugModeUi()
    {
        if (TxtDebugModeStatus == null || BtnToggleDebugMode == null || BadgeDebugModeState == null) return;
        bool active = DebugModeService.IsDebugMode;
        TxtDebugModeStatus.Text = active ? "ACTIVE" : "OFF";
        TxtDebugModeStatus.Foreground = new SolidColorBrush(active ? Color.FromRgb(0x34, 0xD3, 0x99) : Color.FromRgb(0x9C, 0xA3, 0xAF));
        BadgeDebugModeState.Background = new SolidColorBrush(active ? Color.FromArgb(0x28, 0x10, 0xB9, 0x81) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        BtnToggleDebugMode.Content = active ? "EXIT DEBUG MODE" : "LAUNCH IN DEBUG MODE";
    }

    private void BtnToggleDebugMode_Click(object sender, RoutedEventArgs e)
    {
        bool enter = !DebugModeService.IsDebugMode;
        string msg = enter
            ? "Horizon Browser will restart in Dedicated Debug Mode with ultra-detailed logging, first-chance exception tracing, and telemetry enabled.\n\nContinue?"
            : "Exit Debug Mode and restart Horizon Browser in normal mode?";
        if (MessageBox.Show(this, msg, "Horizon Debug Mode", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        DebugModeService.RestartWithDebugMode(enter);
    }

    private void LoadChangelogDisplay()
    {
        string? changelogPath = ResolvePath("changelog.txt");
        if (changelogPath == null)
        {
            TblChangelog.Text = "";
            return;
        }

        try { TblChangelog.Text = File.ReadAllText(changelogPath).Trim(); }
        catch { TblChangelog.Text = ""; }
    }

    private void CboUpdateChannel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingVersion) return;

        string channel = GetComboTag(CboUpdateChannel);
        if (string.IsNullOrEmpty(channel)) return;

        string? versionPath = ResolvePath("version.txt");
        string version = "0.0.0";

        if (versionPath != null)
        {
            try
            {
                string raw = File.ReadAllText(versionPath).Trim();
                string parsed = ParseVersion(raw);
                if (parsed != "UNKNOWN") version = parsed;
            }
            catch { }
        }
        else
        {
            versionPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "version.txt");
        }

        try
        {
            File.WriteAllText(versionPath, $"version {version}\n{channel}");
            LoadVersionDisplay();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "Writing version.txt channel");
        }
    }

    private static string ParseVersion(string raw)
    {
        string[] lines = raw.Split('\n');
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            string candidate = trimmed;

            if (trimmed.StartsWith("version", StringComparison.OrdinalIgnoreCase))
                candidate = trimmed.Substring(7).Trim();

            if (string.IsNullOrEmpty(candidate)) continue;

            string[] parts = candidate.Split('.');
            bool allNumeric = true;
            foreach (string p in parts)
                if (!int.TryParse(p.Trim(), out _)) { allNumeric = false; break; }

            if (!allNumeric) continue;

            if (parts.Length == 1)
                return parts[0].Trim() + ".0";

            return string.Join(".", Array.ConvertAll(parts, p => p.Trim()));
        }

        return "UNKNOWN";
    }

    private static readonly string[] _knownChannels = { "alpha", "beta", "rc", "release", "stable" };

    private static string ParseChannel(string raw)
    {
        string[] lines = raw.Split('\n');
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;

            string[] words = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string word in words)
            {
                string wordClean = word.Trim().ToLowerInvariant();
                foreach (string known in _knownChannels)
                {
                    if (wordClean == known)
                        return known;
                }
            }
        }

        return "release";
    }

    private static readonly string[] _knownChannelsSyncNote = _knownChannels;

    // ── Path helpers (unchanged from original) ────────────────────────────────

    private List<string> GetSearchPaths()
    {
        var paths = new List<string>();
        string currentDir = AppDomain.CurrentDomain.BaseDirectory;
        paths.Add(currentDir);

        string? traversalDir = currentDir;
        while (traversalDir != null)
        {
            if (File.Exists(Path.Combine(traversalDir, "start_mapper.bat")))
            {
                if (!paths.Contains(traversalDir)) paths.Add(traversalDir);
                break;
            }
            traversalDir = Directory.GetParent(traversalDir)?.FullName;
        }
        return paths;
    }

    private string? ResolvePath(string filename)
    {
        foreach (var dir in GetSearchPaths())
        {
            string full = Path.Combine(dir, filename);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    // ── SponsorBlock visuals (unchanged) ─────────────────────────────────────

    private void CboSearch_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (PanelCustomSearch == null) return;
        bool isCustom = (CboSearch.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() == "custom";
        PanelCustomSearch.Visibility = isCustom ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    private void UpdateSponsorBlockVisuals()
    {
        if (PanelSponsorBlockOpts == null) return;
        bool on = ChkSponsorBlock.IsChecked == true;
        PanelSponsorBlockOpts.IsEnabled = on;
        PanelSponsorBlockOpts.Opacity   = on ? 1.0 : 0.4;
    }

    private void ChkSponsorBlock_CheckedChanged(object sender, RoutedEventArgs e)
        => UpdateSponsorBlockVisuals();

    // ── Load / Save ───────────────────────────────────────────────────────────

    private void LoadState()
    {
        var s = SettingsService.Current;

        TxtHome.Text = s.HomePage;
        // Match saved URL against the built-in tag values; fall back to Custom
        bool foundEngine = false;
        foreach (ComboBoxItem item in CboSearch.Items)
        {
            if (item.Tag?.ToString() == s.SearchEngineUrl)
            {
                CboSearch.SelectedItem = item;
                foundEngine = true;
                break;
            }
        }
        if (!foundEngine)
        {
            // Select "Custom\u2026" and populate the URL box
            foreach (ComboBoxItem item in CboSearch.Items)
                if (item.Tag?.ToString() == "custom") { CboSearch.SelectedItem = item; break; }
            TxtCustomSearchUrl.Text = s.SearchEngineUrl;
            PanelCustomSearch.Visibility = System.Windows.Visibility.Visible;
        }
        SetComboByTag(CboTheme, string.IsNullOrEmpty(s.Theme) ? "Horizon" : s.Theme);

        SelectComboBoxByTag(CboTabTitleMode, string.IsNullOrEmpty(s.TabTitleMode) ? "Full" : s.TabTitleMode);
        SelectComboBoxByTag(CboVisualizerScheme, string.IsNullOrEmpty(s.VisualizerColorScheme) ? "Favicon" : s.VisualizerColorScheme);
        SliderPaletteSampleRate.Value    = s.PaletteSampleRateSec > 0 ? s.PaletteSampleRateSec : 1.5;
        TblPaletteSampleRateValue.Text   = $"{SliderPaletteSampleRate.Value:F1} s";

        SliderWidgetTint.Value          = s.HomeTintStrength;
        TblWidgetTintValue.Text         = $"{SliderWidgetTint.Value:0}%";

        ChkDisableBlur.IsChecked = s.DisableBlurEffects;
        ChkTabSwitcherGrid.IsChecked = s.TabSwitcherGridMode;
        ChkCompactTabs.IsChecked = s.CompactTabsEnabled;
        ChkRouteTabLinksToWebApps.IsChecked = s.RouteTabLinksToWebApps;
        SelectComboBoxByTag(CboPinnedTabMode, string.IsNullOrEmpty(s.PinnedTabMode) ? "Hybrid" : s.PinnedTabMode);
        int pinnedLimit = s.PinnedTabStackThreshold is >= 1 and <= 20 ? s.PinnedTabStackThreshold : 3;
        TxtPinnedTabLimit.Text = pinnedLimit.ToString();
        SelectComboBoxByTag(CboTabPreviewMode, string.IsNullOrEmpty(s.TabPreviewMode) ? "Snapshot" : s.TabPreviewMode);
        TxtPinnedTabLimit.IsEnabled = (CboPinnedTabMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Hybrid";
        ChkFullscreenOverlay.IsChecked = s.ShowFullscreenOverlay;
        ChkSplitViewOverlay.IsChecked = s.ShowSplitViewOverlay;
        CboSplitPickMode.SelectedIndex = s.SplitViewPickMode == 2 ? 1 : 0;

        ChkStartupVideo.IsChecked = s.ShowStartupVideo;
        LoadStartupVideoOptions();
        
        ChkHideHeader.IsChecked     = s.AutoHideHeader;
        ChkHideSidebar.IsChecked    = s.AutoHideSidebar;
        ChkSidebarMiniMode.IsChecked = s.SidebarMiniMode;
        ChkHomeSidebarFloatingOverlay.IsChecked = s.HomeSidebarFloatingOverlay;
        ChkHomeSidebarFloatingOverlay.Checked   += (_, _) => { SettingsService.Current.HomeSidebarFloatingOverlay = true; SettingsService.Save(); ApplySidebarDockModeToMain(); };
        ChkHomeSidebarFloatingOverlay.Unchecked += (_, _) => { SettingsService.Current.HomeSidebarFloatingOverlay = false; SettingsService.Save(); ApplySidebarDockModeToMain(); };
        ChkSidebarMiniMode.Checked   += (_, _) => { SettingsService.Current.SidebarMiniMode = true; SettingsService.Save(); ApplySidebarModeToMain(); };
        ChkSidebarMiniMode.Unchecked += (_, _) => { SettingsService.Current.SidebarMiniMode = false; SettingsService.Save(); ApplySidebarModeToMain(); };
        ChkWebAppDesktop.IsChecked  = s.WebAppShortcutDesktop;
        ChkWebAppStartMenu.IsChecked = s.WebAppShortcutStartMenu;
        ChkWebAppOffer.IsChecked = s.WebAppOfferOnLeave;
        ChkCardSaveOffers.IsChecked = s.CardSaveOffersEnabled;
        foreach (ComboBoxItem webAppDefaultOption in CboWebAppDefault.Items)
        {
            if (webAppDefaultOption.Tag?.ToString() == s.WebAppOfferDefaultAction.ToString())
            {
                CboWebAppDefault.SelectedItem = webAppDefaultOption;
                break;
            }
        }
        ChkDebugLogging.IsChecked = s.DebugLogging;
        RefreshWebApps();
        ChkSessionRestore.IsChecked      = s.ShowSessionRestore;
        ChkAutoRestoreSession.IsChecked  = s.AutoRestoreSession;
        ChkBackgroundKeepAlive.IsChecked = s.BackgroundKeepAliveEnabled;
        ChkStartOnSystemStartup.IsChecked = s.StartOnSystemStartup;
        ChkMediaWidgetAutoShowOnMinimize.IsChecked = s.MediaWidgetAutoShowOnMinimize;
        ChkMediaWidgetAutoShowMinimized.IsChecked  = s.MediaWidgetAutoShowMinimized;
        ChkMediaWidgetAutoShowMinimized.IsEnabled   = s.MediaWidgetAutoShowOnMinimize;
        ChkMediaWidgetAutoShowOnMinimize.Checked   += ChkMediaWidgetAutoShowOnMinimize_Changed;
        ChkMediaWidgetAutoShowOnMinimize.Unchecked += ChkMediaWidgetAutoShowOnMinimize_Changed;
        ChkSilentUpdateCheck.IsChecked     = s.SilentUpdateCheckEnabled;
        ChkAutoDownloadUpdates.IsChecked   = s.AutoDownloadUpdatesEnabled;
        TxtDefaultDownloadFolder.Text      = s.DefaultDownloadFolder ?? "";
        ChkNativeDownloadPopup.IsChecked   = s.ShowNativeDownloadPopup;

        string currentFreq = s.UpdateCheckFrequency ?? "Weekly";
        foreach (ComboBoxItem item in CboUpdateFrequency.Items)
        {
            if (string.Equals(item.Tag?.ToString(), currentFreq, StringComparison.OrdinalIgnoreCase))
            {
                CboUpdateFrequency.SelectedItem = item;
                break;
            }
        }
        if (CboUpdateFrequency.SelectedItem == null && CboUpdateFrequency.Items.Count > 1)
        {
            CboUpdateFrequency.SelectedIndex = 1;
        }

        RefreshAutoInstallDirDisplay();
        ChkStealth.IsChecked              = s.IsStealthMode;
        ChkSleepingTabsEnabled.IsChecked  = s.SleepingTabsEnabled;
        ChkBackgroundTimerThrottling.IsChecked = s.EnableBackgroundTimerThrottling;
        ChkCosmeticTimerThrottling.IsChecked = s.EnableCosmeticTimerThrottling;
        ChkDynamicRamTiering.IsChecked = s.EnableDynamicRamTiering;
        ChkExemptionBasedSuspension.IsChecked = s.EnableExemptionBasedSuspension;
        ChkTabDiscardAndStateCapture.IsChecked = s.EnableTabDiscardAndStateCapture;

        ChkSponsorBlock.IsChecked  = s.EnableSponsorBlock;
        ChkSbSponsors.IsChecked    = s.SB_Sponsors;
        ChkSbSelfPromo.IsChecked   = s.SB_SelfPromo;
        ChkSbIntro.IsChecked       = s.SB_Intro;
        ChkSbOutro.IsChecked       = s.SB_Outro;
        ChkSbInteraction.IsChecked = s.SB_Interaction;
        ChkSbMusic.IsChecked       = s.SB_MusicOfftopic;
        UpdateSponsorBlockVisuals();

        ChkHideSponsoredResults.IsChecked = s.HideSponsoredResults;
        ChkTikTokAutoplay.IsChecked = s.TikTokAutoplayOnLoad;

        TxtDns.Text = s.NextDnsId;

        TxtJanitorSmall.Text = s.JanitorSmallFileMb.ToString();
        TxtJanitorLarge.Text = s.JanitorLargeFileGb.ToString();
        TxtJanitorTime.Text  = s.JanitorRetentionMin.ToString();

        ChkPerTabLang.IsChecked = s.PerTabLanguageEnabled;
        SelectComboBoxByTag(CboDefaultLanguage, s.DefaultLanguage);

        _isPopulatingLanguages = true;
        CboAppLanguage.Items.Clear();
        foreach (var lang in LocalizationService.Instance.AvailableLanguages)
        {
            CboAppLanguage.Items.Add(new ComboBoxItem
            {
                Content = $"{lang.DisplayName} ({lang.EnglishName})",
                Tag = lang.Code
            });
        }
        SelectComboBoxByTag(CboAppLanguage, s.AppLanguage);
        _isPopulatingLanguages = false;

        TxtMicrosoftClientId.Text  = s.MicrosoftClientId;
        LoadVpnSettings();

        SliderScrollSpeed.Value = s.ScrollSpeedMultiplier;
        TblScrollSpeedValue.Text = $"{s.ScrollSpeedMultiplier:F2}\u00D7";
        SelectComboBoxByTag(CboTabSwitcherOrder, s.TabSwitcherOrder.ToString());

        TxtTabDefaultWidth.Text      = ((int)s.TabDefaultWidth).ToString();
        TxtTabMediaWidth.Text        = ((int)s.TabMediaPlaybackWidth).ToString();
        TxtTabDownloadWidth.Text     = ((int)s.TabDownloadModeWidth).ToString();
        TxtTabMediaHoverWidth.Text   = ((int)s.MediaTabHoverWidth).ToString();
        TxtTabDownloadHoverWidth.Text = ((int)s.DownloadTabHoverWidth).ToString();

        CmbNarrowWindowMode.SelectedIndex = s.NarrowWindowMode;
        TxtNarrowThreshold.Text = s.NarrowWindowThresholdPx.ToString();

        LoadDefaultGoogleAccountCombo();

        // Build dynamic extension cards (replaces the old ChkConsentOMatic / ChkAdGuard)
        BuildInstalledExtensionsList();
    }

    private bool _isPopulatingLanguages;

    private void CboAppLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isPopulatingLanguages) return;
        if (CboAppLanguage.SelectedItem is ComboBoxItem item && item.Tag is string code && !string.IsNullOrWhiteSpace(code))
        {
            LocalizationService.Instance.SetLanguage(code, persistSetting: true);
            ApplyLocalization();
        }
    }

    public void ApplyLocalization()
    {
        var loc = LocalizationService.Instance;
        Title = loc.GetString("Settings.Title", "Settings");

        if (TxtSettingsTitle != null)
            TxtSettingsTitle.Text = loc.GetString("Settings.Title", "CONFIGURATION").ToUpperInvariant() + " //";

        if (TxtSettingsSearch != null)
            TxtSettingsSearch.Tag = loc.GetString("Common.Search", "Search here...") + "...";

        if (TabsMain != null && TabsMain.Items.Count >= 9)
        {
            if (TabsMain.Items[0] is TabItem t0) t0.Header = loc.GetString("Settings.General", "GENERAL").ToUpperInvariant();
            if (TabsMain.Items[1] is TabItem t1) t1.Header = loc.GetString("Settings.Visuals", "VISUALS").ToUpperInvariant();
            if (TabsMain.Items[2] is TabItem t2) t2.Header = loc.GetString("Settings.HomepageTab", "HOMEPAGE").ToUpperInvariant();
            if (TabsMain.Items[3] is TabItem t3) t3.Header = loc.GetString("Settings.Input", "INPUT").ToUpperInvariant();
            if (TabsMain.Items[4] is TabItem t4) t4.Header = loc.GetString("Settings.ContentExtensions", "CONTENT & EXTENSIONS").ToUpperInvariant();
            if (TabsMain.Items[5] is TabItem t5) t5.Header = loc.GetString("Settings.ImportSync", "IMPORT & SYNC").ToUpperInvariant();
            if (TabsMain.Items[6] is TabItem t6) t6.Header = loc.GetString("Settings.Performance", "PERFORMANCE").ToUpperInvariant();
            if (TabsMain.Items[7] is TabItem t7) t7.Header = loc.GetString("Settings.Developer", "DEVELOPER").ToUpperInvariant();
            if (TabsMain.Items[8] is TabItem t8) t8.Header = loc.GetString("Settings.HelpShortcuts", "HELP & SHORTCUTS").ToUpperInvariant();
        }

        if (BtnResetSettings != null) BtnResetSettings.Content = loc.GetString("Settings.ResetSettings", "RESET SETTINGS");
        if (BtnResetData != null) BtnResetData.Content = loc.GetString("Settings.ResetData", "RESET BROWSER DATA");
        if (BtnCancel != null) BtnCancel.Content = loc.GetString("Common.Cancel", "CANCEL").ToUpperInvariant();
        if (BtnSave != null) BtnSave.Content = loc.GetString("Settings.SaveApply", "SAVE & APPLY");

        LocalizeElementTree();
    }

    private readonly Dictionary<object, string> _originalTexts = new();
    private readonly Dictionary<FrameworkElement, string> _originalToolTips = new();
    private readonly Dictionary<FrameworkElement, string> _originalLabels = new();
    private readonly Dictionary<FrameworkElement, string> _originalDescriptions = new();

    private void LocalizeElementTree()
    {
        var loc = LocalizationService.Instance;
        var elementsToLocalize = new HashSet<FrameworkElement>();

        // Gather window descendants
        foreach (var el in FindDescendantsAggressive<FrameworkElement>(this))
            elementsToLocalize.Add(el);

        // Explicitly gather from each tab item's content in case not yet rendered in visual tree
        if (TabsMain != null)
        {
            foreach (var item in TabsMain.Items)
            {
                if (item is TabItem tab)
                {
                    elementsToLocalize.Add(tab);
                    if (tab.Content is DependencyObject contentDo)
                    {
                        foreach (var el in FindDescendantsAggressive<FrameworkElement>(contentDo))
                            elementsToLocalize.Add(el);
                    }
                }
            }
        }

        foreach (var el in elementsToLocalize)
        {
            // SearchIndex.Label
            string lbl = SearchIndex.GetLabel(el);
            if (!string.IsNullOrWhiteSpace(lbl))
            {
                if (!_originalLabels.TryGetValue(el, out var origLbl))
                {
                    origLbl = lbl;
                    _originalLabels[el] = origLbl;
                }
                string trans = loc.GetString(origLbl, origLbl);
                if (trans != lbl) SearchIndex.SetLabel(el, trans);
            }

            // SearchIndex.Description
            string desc = SearchIndex.GetDescription(el);
            if (!string.IsNullOrWhiteSpace(desc))
            {
                if (!_originalDescriptions.TryGetValue(el, out var origDesc))
                {
                    origDesc = desc;
                    _originalDescriptions[el] = origDesc;
                }
                string trans = loc.GetString(origDesc, origDesc);
                if (trans != desc) SearchIndex.SetDescription(el, trans);
            }

            // ToolTip
            if (el.ToolTip is string tt && !string.IsNullOrWhiteSpace(tt))
            {
                if (!_originalToolTips.TryGetValue(el, out var origTt))
                {
                    origTt = tt;
                    _originalToolTips[el] = origTt;
                }
                string trans = loc.GetString(origTt, origTt);
                if (trans != tt) el.ToolTip = trans;
            }

            // TextBlock
            if (el is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text))
            {
                if (tb.GetBindingExpression(TextBlock.TextProperty) == null)
                {
                    if (!_originalTexts.TryGetValue(tb, out var origText))
                    {
                        origText = tb.Text;
                        _originalTexts[tb] = origText;
                    }
                    string trans = loc.GetString(origText, origText);
                    if (trans != tb.Text) tb.Text = trans;
                }
            }

            // ContentControl (CheckBox, RadioButton, Button, etc.)
            if (el is ContentControl cc && cc.Content is string contentStr && !string.IsNullOrWhiteSpace(contentStr))
            {
                if (cc.GetBindingExpression(ContentControl.ContentProperty) == null)
                {
                    if (!_originalTexts.TryGetValue(cc, out var origContent))
                    {
                        origContent = contentStr;
                        _originalTexts[cc] = origContent;
                    }
                    string trans = loc.GetString(origContent, origContent);
                    if (trans != contentStr) cc.Content = trans;
                }
            }
        }

        // Invalidate search index so searching immediately uses active language!
        _searchIndexCache = null;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var s = SettingsService.Current;

        s.HomePage = TxtHome.Text;
        if (!string.IsNullOrWhiteSpace(s.HomePage) && !s.SavedHomepages.Contains(s.HomePage))
        {
            s.SavedHomepages.Add(s.HomePage);
        }
        if (CboSearch.SelectedItem is ComboBoxItem si)
        {
            string tag = si.Tag?.ToString() ?? "";
            if (tag == "custom")
            {
                s.SearchEngineUrl = TxtCustomSearchUrl.Text.Trim();
                s.SearchEngine    = "Custom";
            }
            else
            {
                s.SearchEngineUrl = tag;
                s.SearchEngine    = si.Content.ToString() ?? "Startpage";
            }
        }
        s.Theme = GetComboTag(CboTheme);
        ThemeService.ApplyTheme(s.Theme);

        if (CboTabTitleMode.SelectedItem is ComboBoxItem tmi)
            s.TabTitleMode = tmi.Tag?.ToString() ?? "Full";

        if (CboVisualizerScheme.SelectedItem is ComboBoxItem vci)
            s.VisualizerColorScheme = vci.Tag?.ToString() ?? "Favicon";
        s.PaletteSampleRateSec = SliderPaletteSampleRate.Value;
        s.HomeTintStrength     = SliderWidgetTint.Value;
        s.DisableBlurEffects   = ChkDisableBlur.IsChecked == true;
        s.TabSwitcherGridMode  = ChkTabSwitcherGrid.IsChecked == true;
        s.CompactTabsEnabled   = ChkCompactTabs.IsChecked == true;
        s.RouteTabLinksToWebApps = ChkRouteTabLinksToWebApps.IsChecked == true;
        if (CboPinnedTabMode.SelectedItem is ComboBoxItem ptm)
            s.PinnedTabMode = ptm.Tag?.ToString() ?? "Hybrid";
         if (int.TryParse(TxtPinnedTabLimit.Text.Trim(), out int pinnedLimitValue))
            s.PinnedTabStackThreshold = Math.Clamp(pinnedLimitValue, 1, 20);
        if (CboTabPreviewMode.SelectedItem is ComboBoxItem tpm)
            s.TabPreviewMode = tpm.Tag?.ToString() ?? "Snapshot";
        (Application.Current.MainWindow as MainWindow)?.ScheduleReflow();
        s.ShowFullscreenOverlay = ChkFullscreenOverlay.IsChecked == true;
        s.ShowSplitViewOverlay  = ChkSplitViewOverlay.IsChecked == true;
        s.SplitViewPickMode    = CboSplitPickMode.SelectedIndex == 1 ? 2 : 1;

        Horizon.Stealth.Controls.HomeGlassMotion.RaiseBlurSettingChanged();

        s.ShowStartupVideo = ChkStartupVideo.IsChecked == true;
        SaveStartupVideoOptions();

        s.AutoHideHeader     = ChkHideHeader.IsChecked     == true;
        s.AutoHideSidebar    = ChkHideSidebar.IsChecked    == true;
        s.SidebarMiniMode    = ChkSidebarMiniMode.IsChecked == true;
        s.HomeSidebarFloatingOverlay = ChkHomeSidebarFloatingOverlay.IsChecked == true;
        s.WebAppShortcutDesktop   = ChkWebAppDesktop.IsChecked   == true;
        s.WebAppShortcutStartMenu = ChkWebAppStartMenu.IsChecked == true;
        s.WebAppOfferOnLeave = ChkWebAppOffer.IsChecked == true;
        s.CardSaveOffersEnabled = ChkCardSaveOffers.IsChecked == true;
        if (CboWebAppDefault.SelectedItem is ComboBoxItem webAppDefaultItem && int.TryParse(webAppDefaultItem.Tag?.ToString(), out var webAppDefaultValue))
            s.WebAppOfferDefaultAction = webAppDefaultValue;
        s.DebugLogging = ChkDebugLogging.IsChecked == true;
        s.ShowSessionRestore  = ChkSessionRestore.IsChecked     == true;
        s.AutoRestoreSession        = ChkAutoRestoreSession.IsChecked  == true;
        s.BackgroundKeepAliveEnabled = ChkBackgroundKeepAlive.IsChecked == true;
        BackgroundKeepAliveService.OnSettingChanged();
        s.StartOnSystemStartup = ChkStartOnSystemStartup.IsChecked == true;
        StartupService.Apply(s.StartOnSystemStartup);
        s.MediaWidgetAutoShowOnMinimize = ChkMediaWidgetAutoShowOnMinimize.IsChecked == true;
        s.MediaWidgetAutoShowMinimized  = ChkMediaWidgetAutoShowMinimized.IsChecked  == true;
        s.SilentUpdateCheckEnabled    = ChkSilentUpdateCheck.IsChecked   == true;
        s.AutoDownloadUpdatesEnabled  = ChkAutoDownloadUpdates.IsChecked == true;
        s.DefaultDownloadFolder       = TxtDefaultDownloadFolder.Text.Trim();
        s.ShowNativeDownloadPopup     = ChkNativeDownloadPopup.IsChecked == true;
        if (CboUpdateFrequency.SelectedItem is ComboBoxItem freqItem && freqItem.Tag != null)
        {
            s.UpdateCheckFrequency = freqItem.Tag.ToString() ?? "Weekly";
        }
        s.IsStealthMode       = ChkStealth.IsChecked             == true;
        s.SleepingTabsEnabled = ChkSleepingTabsEnabled.IsChecked == true;
        s.EnableBackgroundTimerThrottling = ChkBackgroundTimerThrottling.IsChecked == true;
        s.EnableCosmeticTimerThrottling = ChkCosmeticTimerThrottling.IsChecked == true;
        s.EnableDynamicRamTiering = ChkDynamicRamTiering.IsChecked == true;
        s.EnableExemptionBasedSuspension = ChkExemptionBasedSuspension.IsChecked == true;
        s.EnableTabDiscardAndStateCapture = ChkTabDiscardAndStateCapture.IsChecked == true;

        s.EnableSponsorBlock  = ChkSponsorBlock.IsChecked  == true;
        s.SB_Sponsors         = ChkSbSponsors.IsChecked    == true;
        s.SB_SelfPromo        = ChkSbSelfPromo.IsChecked   == true;
        s.SB_Intro            = ChkSbIntro.IsChecked       == true;
        s.SB_Outro            = ChkSbOutro.IsChecked       == true;
        s.SB_Interaction      = ChkSbInteraction.IsChecked == true;
        s.SB_MusicOfftopic    = ChkSbMusic.IsChecked       == true;
        s.HideSponsoredResults = ChkHideSponsoredResults.IsChecked == true;
        s.TikTokAutoplayOnLoad = ChkTikTokAutoplay.IsChecked == true;

        s.NextDnsId = TxtDns.Text;

        int.TryParse(TxtJanitorSmall.Text, out int jS);
        int.TryParse(TxtJanitorLarge.Text, out int jL);
        int.TryParse(TxtJanitorTime.Text,  out int jT);
        s.JanitorSmallFileMb  = jS;
        s.JanitorLargeFileGb  = jL;
        s.JanitorRetentionMin = jT;

        s.PerTabLanguageEnabled = ChkPerTabLang.IsChecked == true;
        if (CboDefaultLanguage.SelectedItem is ComboBoxItem li)
            s.DefaultLanguage = li.Tag?.ToString() ?? "en";

        if (CboAppLanguage.SelectedItem is ComboBoxItem ali)
        {
            string chosenLang = ali.Tag?.ToString() ?? "en";
            s.AppLanguage = chosenLang;
            LocalizationService.Instance.SetLanguage(chosenLang, persistSetting: false);
        }

        s.ScrollSpeedMultiplier = SliderScrollSpeed.Value;
        if (CboTabSwitcherOrder.SelectedItem is ComboBoxItem tsoItem && int.TryParse(tsoItem.Tag?.ToString(), out int tsoVal))
            s.TabSwitcherOrder = tsoVal;

        if (double.TryParse(TxtTabDefaultWidth.Text,      out double twD) && twD >= 90  && twD <= 400) s.TabDefaultWidth       = twD;
        if (double.TryParse(TxtTabMediaWidth.Text,        out double twM) && twM >= 90  && twM <= 400) s.TabMediaPlaybackWidth = twM;
        if (double.TryParse(TxtTabDownloadWidth.Text,     out double twDl) && twDl >= 90 && twDl <= 400) s.TabDownloadModeWidth = twDl;
        if (double.TryParse(TxtTabMediaHoverWidth.Text,   out double twMH) && twMH >= 120 && twMH <= 500) s.MediaTabHoverWidth   = twMH;
        if (double.TryParse(TxtTabDownloadHoverWidth.Text,out double twDH) && twDH >= 120 && twDH <= 500) s.DownloadTabHoverWidth = twDH;

        s.NarrowWindowMode = CmbNarrowWindowMode.SelectedIndex;
        if (int.TryParse(TxtNarrowThreshold.Text, out int nwt) && nwt >= 400)
            s.NarrowWindowThresholdPx = nwt;

        if (CboDefaultGoogleAccount.SelectedItem is ComboBoxItem dgai)
            s.DefaultGoogleAccountEmail = dgai.Tag?.ToString() ?? "";

        s.MicrosoftClientId  = TxtMicrosoftClientId.Text.Trim();
        SaveVpnSettings();

        SettingsService.Save();
        FluxJanitorService.Initialize();

        SettingsApplied?.Invoke();
        Close();
    }

    
    private void ApplySidebarDockModeToMain()
    {
        foreach (Window win in Application.Current.Windows)
        {
            if (win is MainWindow mw)
            {
                mw.UpdateSidebarDockMode();
            }
        }
    }
    private void ApplySidebarModeToMain()
    {
        foreach (Window win in Application.Current.Windows)
        {
            if (win is MainWindow mw)
            {
                mw.ApplySidebarMode();
            }
        }
    }

    private void ChkMediaWidgetAutoShowOnMinimize_Changed(object sender, RoutedEventArgs e)
    {
        ChkMediaWidgetAutoShowMinimized.IsEnabled = ChkMediaWidgetAutoShowOnMinimize.IsChecked == true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) { Close(); }

    private void RefreshWebApps()
    {
        try
        {
            var items = WebAppService.LoadAll();
            LstWebApps.ItemsSource = items;
            TxtWebAppName.Text = "";
            TxtWebAppStatus.Text = items.Count == 0 ? "No Web Apps installed." : items.Count + " Web App(s) installed.";
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "SettingsWindow.RefreshWebApps");
        }
    }

    private WebAppManifest? SelectedWebApp() => LstWebApps.SelectedItem as WebAppManifest;

    private void LstWebApps_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        TxtWebAppName.Text = SelectedWebApp()?.Name ?? "";
    }

    private void BtnWebAppOpen_Click(object sender, RoutedEventArgs e)
    {
        var m = SelectedWebApp();
        if (m == null)
        {
            TxtWebAppStatus.Text = "Select a Web App first.";
            return;
        }
        WebAppHostService.OpenOrActivate(m);
    }

    private void BtnWebAppManage_Click(object sender, RoutedEventArgs e)
    {
        var m = SelectedWebApp();
        if (m == null)
        {
            TxtWebAppStatus.Text = "Select a Web App first.";
            return;
        }

        new WebAppManagerWindow(m.Id) { Owner = this }.Show();
    }

    private void BtnWebAppRename_Click(object sender, RoutedEventArgs e)
    {
        var m = SelectedWebApp();
        if (m == null)
        {
            TxtWebAppStatus.Text = "Select a Web App first.";
            return;
        }

        var errors = new System.Collections.Generic.List<string>();
        bool ok = WebAppService.Rename(m.Id, TxtWebAppName.Text, errors);
        RefreshWebApps();
        TxtWebAppStatus.Text = ok
            ? "Renamed. Shortcuts updated." + (errors.Count > 0 ? " Warnings: " + string.Join("; ", errors) : "")
            : "Rename failed: " + string.Join("; ", errors);
    }

    private void BtnWebAppShortcuts_Click(object sender, RoutedEventArgs e)
    {
        var m = SelectedWebApp();
        if (m == null)
        {
            TxtWebAppStatus.Text = "Select a Web App first.";
            return;
        }

        var errors = new System.Collections.Generic.List<string>();
        bool desktop = ChkWebAppDesktop.IsChecked == true;
        bool startMenu = ChkWebAppStartMenu.IsChecked == true;
        bool ok = WebAppService.RecreateShortcuts(m.Id, desktop, startMenu, errors);
        RefreshWebApps();
        TxtWebAppStatus.Text = ok
            ? "Shortcuts recreated."
            : "Shortcuts: " + string.Join("; ", errors);
    }

    private void BtnWebAppUninstall_Click(object sender, RoutedEventArgs e)
    {
        var m = SelectedWebApp();
        if (m == null)
        {
            TxtWebAppStatus.Text = "Select a Web App first.";
            return;
        }

        if (MessageBox.Show("Uninstall '" + m.Name + "'?\n\nIts shortcuts and saved files will be deleted.",
                "Horizon", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var errors = new System.Collections.Generic.List<string>();
        bool ok = WebAppService.Uninstall(m.Id, errors);
        RefreshWebApps();
        TxtWebAppStatus.Text = ok
            ? "Uninstalled."
            : "Uninstall incomplete: " + string.Join("; ", errors);
    }

    private void SettingsWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void BtnResetSettings_Click(object sender, RoutedEventArgs e)
    {
        string prompt = "Reset ALL browser settings to defaults (theme, preferences, shortcuts, layouts)?\n\nYour saved data (accounts, keys, pins, session history, notes, favorites) will be kept.";
        if (MessageBox.Show(prompt, "Horizon - Reset Settings", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            int count = SettingsService.ResetSettingsOnly();
            var s = SettingsService.Current;
            ThemeService.ApplyTheme(s.Theme);
            BackgroundKeepAliveService.OnSettingChanged();
            StartupService.Apply(s.StartOnSystemStartup);
            FluxJanitorService.Initialize();
            LogService.Write("SETTINGS", $"Reset SETTINGS from SettingsWindow. Properties reset={count}");

            MessageBox.Show("Settings reset to defaults.", "Horizon", MessageBoxButton.OK, MessageBoxImage.Information);
            SettingsApplied?.Invoke();
            Close();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "ResetSettingsOnly");
            MessageBox.Show($"Reset failed:\n{ex.Message}", "Horizon", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnResetData_Click(object sender, RoutedEventArgs e)
    {
        string prompt = "Reset ALL browser data (accounts, API keys, tokens, pins, session history, saved homepages, widget notes, favorites and bookmarks)?\n\nYour browser configuration and theme settings will be kept.\n\nThis cannot be undone. Are you sure?";
        if (MessageBox.Show(prompt, "Horizon - Reset Browser Data", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            int count = SettingsService.ResetBrowserDataOnly();
            LogService.Write("SETTINGS", $"Reset DATA from SettingsWindow. Properties reset={count}");

            MessageBox.Show("Browser data reset complete. Restart Horizon to finish applying changes.", "Horizon", MessageBoxButton.OK, MessageBoxImage.Information);
            SettingsApplied?.Invoke();
            Close();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "ResetBrowserDataOnly");
            MessageBox.Show($"Reset data failed:\n{ex.Message}", "Horizon", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string _vpnEditingId = "";
    private string _vpnActiveId = "";
    private bool _vpnListLoading;

    private void LoadVpnSettings()
    {
        var s = SettingsService.Current;
        ChkVpnEnabled.IsChecked     = s.VpnEnabled;
        ChkVpnAutoConnect.IsChecked = s.VpnAutoConnect;
        ChkVpnKillSwitch.IsChecked  = s.VpnKillSwitchEnabled;
        ChkVpnNotify.IsChecked      = s.VpnNotifyOnFallback;
        ChkVpnBlockWebRtc.IsChecked = s.VpnBlockWebRtcLeak;
        TxtVpnBypass.Text           = s.VpnBypassList ?? "";
        _vpnActiveId                = s.VpnActiveProfileId ?? "";
        ClearVpnEditor();
        RefreshVpnList(null);
    }

    private void SaveVpnSettings()
    {
        var s = SettingsService.Current;
        s.VpnEnabled            = ChkVpnEnabled.IsChecked == true;
        s.VpnAutoConnect        = ChkVpnAutoConnect.IsChecked == true;
        s.VpnKillSwitchEnabled  = ChkVpnKillSwitch.IsChecked == true;
        s.VpnNotifyOnFallback   = ChkVpnNotify.IsChecked == true;
        s.VpnBlockWebRtcLeak    = ChkVpnBlockWebRtc.IsChecked == true;
        s.VpnBypassList         = TxtVpnBypass.Text.Trim();
        s.VpnActiveProfileId    = _vpnActiveId;
        s.GeoLookupMode         = (CboGeoLookupMode.SelectedItem as ComboBoxItem)?.Tag as string ?? "Local";
        LogService.Write("VPN", $"Settings saved: enabled={s.VpnEnabled}, autoConnect={s.VpnAutoConnect}, killSwitch={s.VpnKillSwitchEnabled}, active={(string.IsNullOrEmpty(s.VpnActiveProfileId) ? "none" : s.VpnActiveProfileId)}");
    }

    private void RefreshVpnList(string? selectId)
    {
        _vpnListLoading = true;
        try
        {
            LstVpnProfiles.Items.Clear();
            ListBoxItem? toSelect = null;
            foreach (var p in VpnProfileStore.Profiles)
            {
                var label = $"{p.Name}  ({p.Type}, {p.Host}:{p.Port}{(string.IsNullOrEmpty(p.Country) ? "" : ", " + p.Country)})" + (p.Id == _vpnActiveId ? "  [ACTIVE]" : "");
                var item = new ListBoxItem { Content = label, Tag = p.Id, Foreground = Brushes.White };
                LstVpnProfiles.Items.Add(item);
                if (p.Id == selectId) toSelect = item;
            }
            if (toSelect != null) LstVpnProfiles.SelectedItem = toSelect;
        }
        finally
        {
            _vpnListLoading = false;
        }

        RefreshVpnCountryPicker();
    }

    private void ClearVpnEditor()
    {
        _vpnEditingId = "";
        TxtVpnName.Text = "New Server";
        CboVpnType.SelectedIndex = 0;
        TxtVpnHost.Text = "";
        TxtVpnPort.Text = "1080";
        TxtVpnUser.Text = "";
        PwdVpn.Password = "";
        TxtVpnCountry.Text = "";

        foreach (ComboBoxItem item in CboGeoLookupMode.Items)
        {
            if ((string)item.Tag == SettingsService.Current.GeoLookupMode)
            {
                CboGeoLookupMode.SelectedItem = item;
                break;
            }
        }
        if (CboGeoLookupMode.SelectedItem == null) CboGeoLookupMode.SelectedIndex = 0;
    }

    private void FillVpnEditor(VpnProfile p)
    {
        _vpnEditingId = p.Id;
        TxtVpnName.Text = p.Name;
        TxtVpnHost.Text = p.Host;
        TxtVpnPort.Text = p.Port.ToString();
        TxtVpnUser.Text = p.Username;
        PwdVpn.Password = p.Password;
        TxtVpnCountry.Text = p.Country ?? "";
        foreach (ComboBoxItem item in CboVpnType.Items)
        {
            if (item.Tag?.ToString() == p.Type.ToString()) { CboVpnType.SelectedItem = item; break; }
        }
    }

    private bool TryReadVpnEditor(out VpnProfile profile, out string error)
    {
        var existing = string.IsNullOrEmpty(_vpnEditingId) ? null : VpnProfileStore.GetById(_vpnEditingId);
        profile = new VpnProfile
        {
            Id       = string.IsNullOrEmpty(_vpnEditingId) ? Guid.NewGuid().ToString("N") : _vpnEditingId,
            Name     = TxtVpnName.Text,
            Host     = TxtVpnHost.Text,
            Username = TxtVpnUser.Text,
            Password = PwdVpn.Password,
            Source   = existing?.Source ?? "Custom",
            Country  = TxtVpnCountry.Text.Trim(),
            Type     = CboVpnType.SelectedItem is ComboBoxItem ti && ti.Tag?.ToString() == "Http"
                           ? VpnUpstreamType.Http
                           : VpnUpstreamType.Socks5
        };

        if (!int.TryParse(TxtVpnPort.Text.Trim(), out int port))
        {
            error = "Port must be a number.";
            return false;
        }
        profile.Port = port;
        return VpnProfileStore.Validate(profile, out error);
    }

    private void SetVpnStatus(string text, bool? ok)
    {
        TxtVpnStatus.Text = text;
        TxtVpnStatus.Foreground = ok == true
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xFF, 0x88))
            : ok == false
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x55, 0x55))
                : new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA));
    }

    private void LstVpnProfiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vpnListLoading) return;
        if (LstVpnProfiles.SelectedItem is not ListBoxItem item) return;
        var profile = VpnProfileStore.GetById(item.Tag?.ToString());
        if (profile == null) return;
        FillVpnEditor(profile);
        SetVpnStatus("", null);
    }

    private void BtnVpnNew_Click(object sender, RoutedEventArgs e)
    {
        _vpnListLoading = true;
        LstVpnProfiles.SelectedItem = null;
        _vpnListLoading = false;
        ClearVpnEditor();
        SetVpnStatus("", null);
    }

    private void BtnVpnSaveServer_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadVpnEditor(out var profile, out var error))
        {
            SetVpnStatus(error, false);
            return;
        }

        if (!VpnProfileStore.TryAddOrUpdate(profile, out error))
        {
            SetVpnStatus(error, false);
            return;
        }

        _vpnEditingId = profile.Id;
        RefreshVpnList(profile.Id);
        SetVpnStatus($"Saved '{profile.Name}'. Use TEST to verify it.", true);
    }

    private void BtnVpnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_vpnEditingId) || VpnProfileStore.GetById(_vpnEditingId) == null)
        {
            SetVpnStatus("Select a saved server to delete.", false);
            return;
        }

        var result = MessageBox.Show("Delete this VPN server?", "Horizon", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes) return;

        string id = _vpnEditingId;
        if (!VpnProfileStore.Remove(id))
        {
            SetVpnStatus("Could not delete the server. See log.", false);
            return;
        }

        if (_vpnActiveId == id) _vpnActiveId = "";
        ClearVpnEditor();
        RefreshVpnList(null);
        SetVpnStatus("Server deleted.", true);
    }

    private void BtnOpenVpnControlCenter_Click(object sender, RoutedEventArgs e)
    {
        var win = new VpnControlCenterWindow { Owner = this };
        win.Show();
    }

    private void RefreshVpnCountryPicker()
    {
        var selected = (CboVpnCountryPicker.SelectedItem as string) ?? "";

        var countries = VpnProfileStore.Profiles
            .Select(p => (p.Country ?? "").Trim().ToUpperInvariant())
            .Where(c => c.Length == 2)
            .Distinct()
            .OrderBy(c => c)
            .ToList();

        CboVpnCountryPicker.ItemsSource = countries;

        if (countries.Contains(selected))
            CboVpnCountryPicker.SelectedItem = selected;
        else if (countries.Count > 0)
            CboVpnCountryPicker.SelectedIndex = 0;

        BtnVpnQuickConnect.IsEnabled = countries.Count > 0;
    }

    private async void BtnVpnQuickConnect_Click(object sender, RoutedEventArgs e)
    {
        var country = CboVpnCountryPicker.SelectedItem as string;
        if (string.IsNullOrEmpty(country))
        {
            SetVpnStatus("No countries available. Set a country on a saved server first.", false);
            return;
        }

        var candidates = VpnProfileStore.Profiles
            .Where(p => string.Equals((p.Country ?? "").Trim(), country, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (candidates.Count == 0)
        {
            SetVpnStatus($"No saved server found for {country}.", false);
            return;
        }

        var profile = candidates[Random.Shared.Next(candidates.Count)];

        BtnVpnQuickConnect.IsEnabled = false;
        SetVpnStatus($"Connecting to {profile.Name} ({country})...", null);
        try
        {
            var (ok, info) = await VpnRelayService.ConnectAsync(profile);
            if (ok)
            {
                _vpnActiveId = profile.Id;
                var s = SettingsService.Current;
                s.VpnEnabled = true;
                s.VpnActiveProfileId = profile.Id;
                SettingsService.Save();
                RefreshVpnList(_vpnActiveId);
                ChkVpnEnabled.IsChecked = true;
                SetVpnStatus($"Connected via {profile.Name}, exit IP {info}", true);
            }
            else
            {
                SetVpnStatus($"Failed: {info}", false);
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "SettingsWindow.VpnQuickConnect");
            SetVpnStatus($"Error: {ex.Message}", false);
        }
        finally
        {
            BtnVpnQuickConnect.IsEnabled = true;
        }
    }

    private void BtnVpnUse_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_vpnEditingId) || VpnProfileStore.GetById(_vpnEditingId) == null)
        {
            SetVpnStatus("Save the server first, then select it.", false);
            return;
        }

        _vpnActiveId = _vpnEditingId;
        RefreshVpnList(_vpnActiveId);
        SetVpnStatus("Active server set. Press SAVE to apply (restart needed if VPN was off).", true);
    }

    private async void BtnVpnTest_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadVpnEditor(out var profile, out var error))
        {
            SetVpnStatus(error, false);
            return;
        }

        BtnVpnTest.IsEnabled = false;
        SetVpnStatus("Testing connection...", null);
        try
        {
            var (ok, info) = await VpnRelayService.TestProfileAsync(profile);
            SetVpnStatus(ok ? $"OK. Exit IP: {info}" : $"Failed: {info}", ok);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "SettingsWindow.VpnTest");
            SetVpnStatus($"Error: {ex.Message}", false);
        }
        finally
        {
            BtnVpnTest.IsEnabled = true;
        }
    }

    private static void SetComboByTag(ComboBox combo, string tag)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && (item.Tag?.ToString() ?? "") == tag)
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private static string GetComboTag(ComboBox combo)
        => (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Dark";

    

    // ── Default Browser ───────────────────────────────────────────────────────

    private void BtnSetDefaultBrowser_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool isDefault = DefaultBrowserService.TrySetAsDefaultBrowser();
            if (isDefault)
            {
                MessageBox.Show("Horizon Browser is now set as your default browser.",
                    "Horizon", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "SetDefaultBrowser");
            MessageBox.Show($"Could not register as default browser:\n{ex.Message}",
                "Horizon", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // \u2500\u2500 Extensions tab: dynamic card list \u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500

    /// <summary>
    /// Builds one card per installed extension. Each card shows:
    ///   icon | name | version/source | ON/OFF toggle | Uninstall button
    ///   \u2514\u2500\u2500 expandable settings panel with extension-specific options
    /// Called from LoadState() and after any uninstall action.
    /// </summary>
    private static bool IsAdBlockerExtension(ExtensionRecord ext)
    {
        string combined = $"{ext.Id} {ext.Name} {ext.Description}".ToLowerInvariant();
        return combined.Contains("adguard") ||
               combined.Contains("ublock") ||
               combined.Contains("adblock") ||
               combined.Contains("ad blocker") ||
               combined.Contains("ghostery") ||
               combined.Contains("privacy badger");
    }

    private Border BuildNativeShieldsCard()
    {
        var s = SettingsService.Current;
        var card = new Border
        {
            Background      = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)),
            BorderBrush     = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(1),
            CornerRadius    = new CornerRadius(6),
            Margin          = new Thickness(0, 0, 0, 8),
            Padding         = new Thickness(0),
        };

        var outer = new StackPanel();
        var header = new Grid { Margin = new Thickness(12, 9, 12, 9) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition());
        header.RowDefinitions.Add(new RowDefinition());

        var iconTb = new TextBlock { Text = "\U0001F6E1", FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        Grid.SetColumn(iconTb, 0); Grid.SetRowSpan(iconTb, 2);

        var nameTb = new TextBlock
        {
            Text = "Horizon Shields (Native Ad Blocker)",
            FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.WhiteSmoke,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(nameTb, 1); Grid.SetRow(nameTb, 0);

        string engineStatus = Horizon.Stealth.Core.HorizonCore.IsAdBlockEngineReady
            ? $"Native Rust Engine  ·  {NativeAdBlockService.TotalBlockedCount:N0} blocked this session"
            : "Native Rust Engine  ·  Syncing filter lists...";
        var verTb = new TextBlock
        {
            Text = engineStatus,
            FontSize = 9, Margin = new Thickness(0, 2, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x55, 0x33)),
        };
        Grid.SetColumn(verTb, 1); Grid.SetRow(verTb, 1);

        var toggleBtn = new Button
        {
            Content = s.AdGuardEnabled ? "ON" : "OFF",
            Width = 48, Height = 24, FontSize = 9, FontWeight = FontWeights.Bold,
            Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ApplyToggleStyle(toggleBtn, s.AdGuardEnabled);
        Grid.SetColumn(toggleBtn, 2); Grid.SetRowSpan(toggleBtn, 2);

        toggleBtn.Click += (_, _) =>
        {
            bool ns = !SettingsService.Current.AdGuardEnabled;
            if (ns)
            {
                var activeBlockers = ExtensionService.All.Where(e => e.Enabled && IsAdBlockerExtension(e)).ToList();
                if (activeBlockers.Count > 0)
                {
                    string names = string.Join(", ", activeBlockers.Select(e => e.Name));
                    var res = MessageBox.Show(
                        this,
                        $"External ad blocker extension detected ({names}). Running two ad blockers at once can cause conflicts.\n\nDisable {names} and use Horizon Shields instead?",
                        "Ad Blocker Conflict Detected",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);
                    if (res == MessageBoxResult.Cancel) return;
                    if (res == MessageBoxResult.Yes)
                    {
                        foreach (var b in activeBlockers) ExtensionService.SetEnabled(b.Id, false);
                        BannerSettingsRestart.Visibility = Visibility.Visible;
                    }
                }
            }

            SettingsService.Current.AdGuardEnabled = ns;
            SettingsService.Save();
            if (ns) NativeAdBlockService.ReloadEngine();
            BuildInstalledExtensionsList();
        };

        header.Children.Add(iconTb);
        header.Children.Add(nameTb);
        header.Children.Add(verTb);
        header.Children.Add(toggleBtn);
        outer.Children.Add(header);

        outer.Children.Add(new TextBlock
        {
            Text = "Built-in Brave adblock-rust engine with EasyList, EasyPrivacy, uBlock Origin, and Brave scriptlet/redirect rules.",
            Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
            FontSize = 10, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 12, 8),
        });

        outer.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Height = 1,
            Fill   = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)),
        });

        var panelBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x0E)),
            Padding    = new Thickness(12, 8, 12, 10),
        };
        var panel = new StackPanel();
        panelBorder.Child = panel;

        panel.Children.Add(new TextBlock
        {
            Text = "Filter Lists",
            Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x55, 0x33)),
            FontSize = 9, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6),
        });

        panel.Children.Add(SettingsRow("Block Ads",        "Removes banner, video, YouTube, and pop-up ads.",       "AdGuard_BlockAds",        s.AdGuard_BlockAds,        v => { SettingsService.Current.AdGuard_BlockAds        = v; NativeAdBlockService.ReloadEngine(); }));
        panel.Children.Add(SettingsRow("Block Trackers",   "Prevents cross-site tracking scripts and analytics.",   "AdGuard_BlockTrackers",   s.AdGuard_BlockTrackers,   v => { SettingsService.Current.AdGuard_BlockTrackers   = v; NativeAdBlockService.ReloadEngine(); }));
        panel.Children.Add(SettingsRow("Block Annoyances", "Hides cookie banners and newsletter pop-ups.",          "AdGuard_BlockAnnoyances", s.AdGuard_BlockAnnoyances, v => { SettingsService.Current.AdGuard_BlockAnnoyances = v; NativeAdBlockService.ReloadEngine(); }));
        panel.Children.Add(SettingsRow("Social Widgets",   "Removes embedded social share/like buttons.",           "AdGuard_SocialWidgets",   s.AdGuard_SocialWidgets,   v => { SettingsService.Current.AdGuard_SocialWidgets   = v; NativeAdBlockService.ReloadEngine(); }));
        panel.Children.Add(SettingsRow("Strict Mode (Max Blocking)", "Adds AdGuard Tracking & HaGeZi telemetry lists and hard-blocks tracker redirects. Turn off if a site breaks.", "AdGuard_StrictMode", s.AdGuard_StrictMode, v => { SettingsService.Current.AdGuard_StrictMode = v; NativeAdBlockService.ReloadEngine(); }));
        panel.Children.Add(SettingsNote("Changes rebuild the native filter engine automatically in the background. No restart required."));

        outer.Children.Add(panelBorder);
        card.Child = outer;
        return card;
    }

    private void BuildInstalledExtensionsList()
    {
        if (PanelInstalledExtensions == null) return;
        PanelInstalledExtensions.Children.Clear();
        PanelInstalledExtensions.Children.Add(BuildNativeShieldsCard());

        var extensions = ExtensionService.All;

        if (!extensions.Any())
        {
            PanelInstalledExtensions.Children.Add(new TextBlock
            {
                Text       = "No extensions installed yet.\n\nUse the sidebar → 🧩 tab while browsing a Chrome, Edge, or Firefox extension store page to install one.",
                Foreground = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44)),
                FontSize   = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin     = new Thickness(0, 4, 0, 0),
            });
            return;
        }

        foreach (var ext in extensions)
        {
            bool isBundled = ext.Source == ExtensionSource.Bundled;

            // \u2500\u2500 Outer card \u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500
            var card = new Border
            {
                Background      = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)),
                BorderBrush     = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),
                BorderThickness = new Thickness(1),
                CornerRadius    = new CornerRadius(6),
                Margin          = new Thickness(0, 0, 0, 8),
                Padding         = new Thickness(0),
            };

            var outer = new StackPanel();

            // \u2500\u2500 Header row: icon | name+badge | [ON/OFF] [\U0001F5D1] \u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500
            var header = new Grid { Margin = new Thickness(12, 9, 12, 9) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.RowDefinitions.Add(new RowDefinition());
            header.RowDefinitions.Add(new RowDefinition());

            var iconTb = new TextBlock { Text = ext.Icon, FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            Grid.SetColumn(iconTb, 0); Grid.SetRowSpan(iconTb, 2);

            var nameTb = new TextBlock
            {
                Text = ext.Name, FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.WhiteSmoke, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(nameTb, 1); Grid.SetRow(nameTb, 0);

            string srcLabel = ext.Source switch
            {
                ExtensionSource.Bundled      => "bundled",
                ExtensionSource.ChromeStore  => "Chrome Web Store",
                ExtensionSource.EdgeStore    => "Edge Add-ons",
                ExtensionSource.FirefoxStore => "Firefox AMO",
                _                            => "manual",
            };
            string vLabel = string.IsNullOrEmpty(ext.Version) ? srcLabel : $"v{ext.Version}  ·  {srcLabel}";
            var verTb = new TextBlock
            {
                Text = vLabel, FontSize = 9, Margin = new Thickness(0, 2, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x55, 0x33)),
            };
            Grid.SetColumn(verTb, 1); Grid.SetRow(verTb, 1);

            // Buttons
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(btnRow, 2); Grid.SetRowSpan(btnRow, 2);

            var toggleBtn = new Button
            {
                Content = ext.Enabled ? "ON" : "OFF",
                Width = 48, Height = 24, FontSize = 9, FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
            };
            ApplyToggleStyle(toggleBtn, ext.Enabled);

            var captExt  = ext;
            var captCard = card;
            toggleBtn.Click += (_, _) =>
            {
                bool ns = !captExt.Enabled;
                if (ns && ExtensionService.ModifiesShortcuts(ExtensionService.GetInstallFolder(captExt.Id), captExt.Id, captExt.Name, captExt.Description))
                {
                    bool? perm = ExtensionService.GetShortcutPermission(captExt.Id);
                    if (perm != true)
                    {
                        bool allowed = ExtensionService.PromptShortcutPermission(captExt.Id, captExt.Name, this);
                        if (!allowed) return;
                    }
                }
                ExtensionService.SetEnabled(captExt.Id, ns);
                if (ns && IsAdBlockerExtension(captExt) && SettingsService.Current.AdGuardEnabled)
                {
                    var res = MessageBox.Show(
                        this,
                        $"You enabled \"{captExt.Name}\". Running an ad blocker extension alongside Horizon's built-in Native Ad Blocker can cause conflicts.\n\nDisable Horizon Shields (Native Ad Blocker) now?",
                        "Ad Blocker Detected",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (res == MessageBoxResult.Yes)
                    {
                        SettingsService.Current.AdGuardEnabled = false;
                        SettingsService.Save();
                    }
                }
                BannerSettingsRestart.Visibility = Visibility.Visible;
                BuildInstalledExtensionsList();
            };

            var uninstBtn = new Button
            {
                Content = isBundled ? "✕ Disable" : "🗑 Remove",
                Height = 24, FontSize = 9, Padding = new Thickness(8, 0, 8, 0),
                Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x00, 0x00)),
                Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x22, 0x22)),
                BorderThickness = new Thickness(1),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),
                ToolTip = isBundled ? "Bundled extensions cannot be fully removed — they will be disabled instead." : "Permanently uninstall this extension.",
            };
            uninstBtn.Click += (_, _) =>
            {
                string verb = isBundled ? "disable" : "uninstall";
                if (MessageBox.Show($"Are you sure you want to {verb} \"{captExt.Name}\"?",
                    "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                ExtensionService.Uninstall(captExt.Id);
                BannerSettingsRestart.Visibility = Visibility.Visible;
                BuildInstalledExtensionsList();
            };

            btnRow.Children.Add(toggleBtn);
            btnRow.Children.Add(uninstBtn);

            header.Children.Add(iconTb);
            header.Children.Add(nameTb);
            header.Children.Add(verTb);
            header.Children.Add(btnRow);
            outer.Children.Add(header);

            // ── Description ───────────────────────────────────────────────────
            if (!string.IsNullOrEmpty(ext.Description))
            {
                outer.Children.Add(new TextBlock
                {
                    Text = ext.Description,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
                    FontSize = 10, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12, 0, 12, 8),
                });
            }

            // ── Per-extension settings panel ──────────────────────────────────
            var settingsPanel = BuildExtensionSettingsPanel(ext);
            if (settingsPanel != null)
            {
                outer.Children.Add(new System.Windows.Shapes.Rectangle
                {
                    Height = 1,
                    Fill   = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)),
                    Margin = new Thickness(0),
                });
                outer.Children.Add(settingsPanel);
            }

            card.Child = outer;
            PanelInstalledExtensions.Children.Add(card);
        }
    }

    /// <summary>
    /// Returns an extension-specific settings StackPanel, or null if the extension
    /// has no configurable options we surface here.
    /// </summary>
    private UIElement? BuildExtensionSettingsPanel(ExtensionRecord ext)
    {
        string id = ext.Id.ToLowerInvariant();

        // StackPanel has no Padding — wrap in a Border instead.
        var panelBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x0E)),
            Padding    = new Thickness(12, 8, 12, 10),
        };
        var panel = new StackPanel { Margin = new Thickness(0) };
        panelBorder.Child = panel;

        var header = new TextBlock
        {
            Text = "Settings",
            Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x55, 0x33)),
            FontSize = 9, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6),
        };
        panel.Children.Add(header);

        if (id == "adguard")
        {
            panel.Children.Add(SettingsNote("AdGuard runs as a standard browser extension when enabled. Configure its rules inside the AdGuard popup. Enabling AdGuard will offer to disable Horizon's built-in Native Ad Blocker."));
            return panelBorder;
        }

        if (id == "consent-o-matic")
        {
            panel.Children.Add(SettingsNote("Consent-O-Matic automatically answers GDPR/cookie dialogs. The options below control the default answer for each consent category."));
            panel.Children.Add(SettingsRow("Reject Marketing",    "Deny marketing/advertising consent.",       "CoM_RejectMarketing",    SettingsService.Current.CoM_RejectMarketing,    v => SettingsService.Current.CoM_RejectMarketing    = v));
            panel.Children.Add(SettingsRow("Reject Analytics",    "Deny analytics/statistics consent.",        "CoM_RejectAnalytics",    SettingsService.Current.CoM_RejectAnalytics,    v => SettingsService.Current.CoM_RejectAnalytics    = v));
            panel.Children.Add(SettingsRow("Reject Preferences",  "Deny personalisation/preference consent.",  "CoM_RejectPreferences",  SettingsService.Current.CoM_RejectPreferences,  v => SettingsService.Current.CoM_RejectPreferences  = v));
            panel.Children.Add(SettingsRow("Reject All Others",   "Deny any unrecognised consent category.",   "CoM_RejectOthers",       SettingsService.Current.CoM_RejectOthers,       v => SettingsService.Current.CoM_RejectOthers       = v));
            panel.Children.Add(SettingsNote("These preferences are passed to the extension at startup. Changes take effect after restart."));
            return panelBorder;
        }

        // Generic installed extension — show install date + folder button
        panel.Children.Add(SettingsNote($"Installed: {ext.InstalledAt:yyyy-MM-dd}"));
        var folderBtn = new Button
        {
            Content = "\U0001F4C2 Open Extension Folder",
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 4, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        string captFolder = ExtensionService.GetInstallFolder(ext.Id);
        folderBtn.Click += (_, _) =>
        {
            try { if (Directory.Exists(captFolder)) Process.Start("explorer.exe", captFolder); }
            catch { }
        };
        panel.Children.Add(folderBtn);

        return panelBorder;
    }

    // ── Settings panel helpers ────────────────────────────────────────────────

    private static TextBlock SettingsNote(string text) => new()
    {
        Text = text,
        Foreground   = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
        FontSize     = 10,
        TextWrapping = TextWrapping.Wrap,
        Margin       = new Thickness(0, 0, 0, 6),
    };

    /// <summary>Creates a label + checkbox row wired to a bool setting via an Action setter.</summary>
    private static Grid SettingsRow(string label, string tooltip, string settingKey, bool currentValue, Action<bool> setter)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var lbl = new TextBlock
        {
            Text = label, FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tooltip,
        };
        Grid.SetColumn(lbl, 0);

        var chk = new CheckBox
        {
            IsChecked = currentValue,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tooltip,
        };
        Grid.SetColumn(chk, 1);

        chk.Checked   += (_, _) => { setter(true);  SettingsService.Save(); };
        chk.Unchecked += (_, _) => { setter(false); SettingsService.Save(); };

        g.Children.Add(lbl);
        g.Children.Add(chk);
        return g;
    }

    private void SliderWidgetTint_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TblWidgetTintValue != null)
            TblWidgetTintValue.Text = $"{e.NewValue:0}%";
    }



    private void SliderPaletteSampleRate_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TblPaletteSampleRateValue != null)
            TblPaletteSampleRateValue.Text = $"{e.NewValue:F1} s";
    }

    private void SliderScrollSpeed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TblScrollSpeedValue != null)
            TblScrollSpeedValue.Text = $"{e.NewValue:F2}\u00D7";
    }

    private static SolidColorBrush ExtBorderBrush(bool enabled)
        => new(enabled ? Color.FromRgb(0x00, 0x55, 0x00) : Color.FromRgb(0x2A, 0x2A, 0x2A));

    private static void ApplyToggleStyle(Button btn, bool on)
    {
        btn.Background  = new SolidColorBrush(on ? Color.FromRgb(0x00, 0x33, 0x00) : Color.FromRgb(0x22, 0x22, 0x22));
        btn.Foreground  = new SolidColorBrush(on ? Color.FromRgb(0x00, 0xFF, 0x00) : Color.FromRgb(0x55, 0x55, 0x55));
        btn.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);
    }

    // ── All other handlers unchanged from original ────────────────────────────

    private async void BtnSyncCookies_Click(object sender, RoutedEventArgs e)
    {
        if (Owner is not MainWindow mw) return;

        BtnSyncCookies.IsEnabled = false;
        TblCookieSyncStatus.Text = "Syncing...";

        bool useChrome = RboCookieChrome.IsChecked == true || RboCookieBoth.IsChecked == true;
        bool useEdge   = RboCookieEdge.IsChecked   == true || RboCookieBoth.IsChecked == true;
        string? domainFilter = null;

        if (RboCookieScopeCurrent.IsChecked == true)
        {
            string? currentUrl = mw.CurrentBrowser?.MainWebView?.Source?.Host;
            if (!string.IsNullOrEmpty(currentUrl))
                domainFilter = currentUrl;
        }

        try
        {
            int count = await mw.SyncCookiesFromBrowserAsync(useChrome, useEdge, domainFilter);
            TblCookieSyncStatus.Text = count > 0
                ? $"\u2713 {count} cookies synced. Reload open pages to apply."
                : "No cookies found for the selected source/scope.";
            LogService.Write("COOKIES", $"Sync completed: {count} cookies (chrome={useChrome}, edge={useEdge}, domain={domainFilter ?? "all"})");
        }
        catch (Exception ex)
        {
            TblCookieSyncStatus.Text = $"Sync failed: {ex.Message}";
            LogService.RecordCrash(ex, "CookieSyncWizard");
        }
        finally
        {
            BtnSyncCookies.IsEnabled = true;
        }
    }

    private void BtnMapProject_Click(object sender, RoutedEventArgs e)
    {
        string? target = ResolvePath("start_mapper.bat");
        if (target != null) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(target) });
        else MessageBox.Show("start_mapper.bat not found.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*", Title = "Import Credentials to Vault" };
        if (dlg.ShowDialog() == true) VaultService.ImportCsv(dlg.FileName);
    }

    private void BtnImportBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "HTML Files (*.html)|*.html|All files (*.*)|*.*", Title = "Select Bookmark HTML File" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            int count = BookmarkService.ImportHtml(dlg.FileName);
            MessageBox.Show(count > 0 ? $"{count} bookmarks imported." : "No bookmarks found.",
                "Import", MessageBoxButton.OK, count > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex) { LogService.RecordCrash(ex, "Settings Bookmark Import"); MessageBox.Show("Import failed.\n" + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    

    private void BtnNuclear_Click(object sender, RoutedEventArgs e)
    { HealthService.NuclearPurge(); MessageBox.Show("Memory Purge Executed.", "System Health", MessageBoxButton.OK, MessageBoxImage.Exclamation); }

    private void ChkDebugLogging_Click(object sender, RoutedEventArgs e)
    {
        bool on = ChkDebugLogging.IsChecked == true;
        SettingsService.Current.DebugLogging = on;
        LogService.DebugEnabled = on;
        LogService.Write("SYSTEM", "Debug logging " + (on ? "enabled" : "disabled"));
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = LogService.CurrentLogPath;
            if (!File.Exists(path))
            {
                MessageBox.Show("Log file not found:\n" + path, "Info", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Process.Start("notepad.exe", "\"" + path + "\"");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "OpenLog");
            MessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenMap_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            FileInfo? newest = null;
            foreach (var dir in GetSearchPaths())
            {
                if (!Directory.Exists(dir)) continue;
                var f = new DirectoryInfo(dir).GetFiles("project_map_*.txt").OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
                if (f != null && (newest == null || f.LastWriteTime > newest.LastWriteTime)) newest = f;
            }
            if (newest != null) Process.Start("notepad.exe", newest.FullName);
            else MessageBox.Show("No project map files found.", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void BtnResetPdfPref_Click(object sender, RoutedEventArgs e)
    {
        Controls.BrowserView.ResetPdfPreference();
        MessageBox.Show("PDF open preference cleared.", "Horizon", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnBackupUpdate_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BackupRestoreDialog { Owner = this };
        dialog.ShowDialog();
    }

    private void BtnDetectedInstallations_Click(object sender, RoutedEventArgs e)
    {
        var detected = BtnDetectedInstallations.Tag as List<HorizonInstallationInfo> ?? InstallationDiscoveryService.DiscoverInstallations();
        var dlg = new ExistingInstallationDialog(detected) { Owner = this };
        dlg.ShowDialog();
    }

    private async void BtnCheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        string? updateTxtPath = ResolvePath("update.txt");
        string? versionTxtPath = ResolvePath("version.txt");



        BtnCheckForUpdates.IsEnabled = false;
        BtnCheckForUpdates.Content = "CHECKING...";

        var result = await Services.GithubUpdateService.CheckForUpdateAsync(updateTxtPath, versionTxtPath);

        BtnCheckForUpdates.IsEnabled = true;
        BtnCheckForUpdates.Content = "CHECK FOR UPDATES";

        if (!string.IsNullOrEmpty(result.ErrorMessage))
        {
            MessageBox.Show(result.ErrorMessage, "Update Check Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!result.UpdateAvailable)
        {
            MessageBox.Show($"You are running the latest {result.CurrentChannel} version ({result.CurrentVersion}).",
                "No Updates", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string appropriateTarget = Services.GithubUpdateService.ResolveAppropriateInstallLocation(result.CurrentChannel);
        var promptDlg = new UpdatePromptDialog(result, appropriateTarget)
        {
            Owner = this
        };
        promptDlg.ShowDialog();

        if (promptDlg.Decision == UpdateUserDecision.UpdateNow)
        {
            if (string.IsNullOrEmpty(result.AssetUrl) || string.IsNullOrEmpty(result.AssetName)) return;
            string? installerPath = await DownloadUpdateAsync(result.AssetUrl, result.AssetName);
            if (!string.IsNullOrEmpty(installerPath) && File.Exists(installerPath))
            {
                Services.GithubUpdateService.RecordInstalledSignature(result.ReleaseSignature);
                LaunchAutoInstallFromSettings(installerPath, appropriateTarget);
            }
        }
        else if (promptDlg.Decision == UpdateUserDecision.UpdateLaterDownloadNow)
        {
            if (!string.IsNullOrEmpty(result.AssetUrl) && !string.IsNullOrEmpty(result.AssetName))
            {
                _ = DownloadUpdateAsync(result.AssetUrl, result.AssetName);
            }
        }
    }

    private void CboUpdateFrequency_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CboUpdateFrequency.SelectedItem is ComboBoxItem item && item.Tag != null)
        {
            SettingsService.Current.UpdateCheckFrequency = item.Tag.ToString() ?? "Weekly";
            SettingsService.Save();
        }
    }

    private void RefreshAutoInstallDirDisplay()
    {
        string loc = Services.GithubUpdateService.ResolveAppropriateInstallLocation("release");
        TxtAutoInstallDir.Text = loc;
        TxtAutoInstallDir.ToolTip = loc;
    }

    private void BtnChangeInstallDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select Target Install Directory for Horizon Updates",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            SettingsService.Current.AutoInstallLocation = dlg.SelectedPath;
            SettingsService.Save();
            RefreshAutoInstallDirDisplay();
        }
    }

    private void BtnResetInstallDir_Click(object sender, RoutedEventArgs e)
    {
        SettingsService.Current.AutoInstallLocation = "";
        SettingsService.Save();
        RefreshAutoInstallDirDisplay();
    }

    private void LaunchAutoInstallFromSettings(string installerPath, string targetDir)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        int currentPid = Environment.ProcessId;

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
                    Arguments = $"--installer \"{installerPath}\" --target \"{targetDir}\" --pid {currentPid} --data \"{ConfigService.DataRoot}\" --webapps \"{WebAppService.RootDir}\"",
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
                LogService.RecordCrash(ex, "SettingsWindow.LaunchAutoInstallFromSettings");
            }
        }

        string? orchestratorPath = ResolvePath("update_orchestrator.bat");
        if (orchestratorPath != null)
        {
            try
            {
                string targetFile = ResolvePath("path.txt") ?? Path.Combine(baseDir, "path.txt");
                File.WriteAllText(targetFile, targetDir);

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
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "SettingsWindow.LaunchOrchestrator");
            }
        }
    }

    private async Task<string?> DownloadUpdateAsync(string assetUrl, string assetName)
    {
        BtnCheckForUpdates.IsEnabled = false;
        BtnCheckForUpdates.Content = "CONNECTING...";

        var progress = new Progress<(long downloadedBytes, long totalBytes, double percent)>(p =>
        {
            if (p.totalBytes > 0)
            {
                double mbDownloaded = p.downloadedBytes / (1024.0 * 1024.0);
                double mbTotal = p.totalBytes / (1024.0 * 1024.0);
                BtnCheckForUpdates.Content = $"DOWNLOADING {p.percent:0}% ({mbDownloaded:0.0} / {mbTotal:0.0} MB)";
            }
            else
            {
                double mbDownloaded = p.downloadedBytes / (1024.0 * 1024.0);
                BtnCheckForUpdates.Content = $"DOWNLOADING ({mbDownloaded:0.0} MB)...";
            }
        });

        try
        {
            string path = await Services.GithubUpdateService.DownloadAssetAsync(assetUrl, assetName, progress);
            if (!Services.GithubUpdateService.VerifyInstallerIntegrity(path))
            {
                throw new InvalidDataException("Downloaded installer is incomplete or corrupted.");
            }

            SettingsService.Current.PendingUpdateInstallerPath = path;
            SettingsService.Save();
            Services.GithubUpdateService.NotifyUpdateReady(path);
            MessageBox.Show($"Downloaded to:\n{path}\n\nAn \"INSTALL UPDATE\" button is now available in the browser header.",
                "Download Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            return path;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Download failed: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            BtnCheckForUpdates.IsEnabled = true;
            BtnCheckForUpdates.Content = "CHECK FOR UPDATES";
        }
    }

    private void BtnOpenExtensionsFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(ExtensionService.InstallRoot); Process.Start("explorer.exe", ExtensionService.InstallRoot); }
        catch (Exception ex) { MessageBox.Show($"Could not open folder: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void LoadDefaultGoogleAccountCombo()
    {
        CboDefaultGoogleAccount.Items.Clear();

        var accounts = SettingsService.Current.GoogleBrowserAccounts;

        if (accounts == null || !accounts.Any())
        {
            TblDefaultGoogleAccountHint.Visibility = Visibility.Visible;
            CboDefaultGoogleAccount.Visibility = Visibility.Collapsed;
            return;
        }

        TblDefaultGoogleAccountHint.Visibility = Visibility.Collapsed;
        CboDefaultGoogleAccount.Visibility = Visibility.Visible;

        var noneItem = new ComboBoxItem { Content = "(None)", Tag = "" };
        CboDefaultGoogleAccount.Items.Add(noneItem);

        string saved = SettingsService.Current.DefaultGoogleAccountEmail;
        ComboBoxItem? toSelect = noneItem;

        foreach (var acc in accounts)
        {
            string label = string.IsNullOrEmpty(acc.Name) ? acc.Email : $"{acc.Name} ({acc.Email})";
            var item = new ComboBoxItem { Content = label, Tag = acc.Email };
            CboDefaultGoogleAccount.Items.Add(item);
            if (acc.Email == saved) toSelect = item;
        }

        CboDefaultGoogleAccount.SelectedItem = toSelect;
    }

    private void CboPinnedTabMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TxtPinnedTabLimit == null) return;
        TxtPinnedTabLimit.IsEnabled = (CboPinnedTabMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Hybrid";
    }

    private void SelectComboBoxByTag(ComboBox combo, string tag)
    {
        foreach (var obj in combo.Items)
            if (obj is ComboBoxItem ci && ci.Tag?.ToString() == tag) { combo.SelectedItem = ci; return; }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void CmbNarrowWindowMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        SettingsService.Current.NarrowWindowMode = CmbNarrowWindowMode.SelectedIndex;
        SettingsService.Save();
        (Application.Current?.MainWindow as MainWindow)?.ApplyNarrowWindowMode();
    }

    private void TxtNarrowThreshold_LostFocus(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(TxtNarrowThreshold.Text, out int val) && val >= 400)
        {
            SettingsService.Current.NarrowWindowThresholdPx = val;
            SettingsService.Save();
            (Application.Current?.MainWindow as MainWindow)?.ApplyNarrowWindowMode();
        }
        else
        {
            TxtNarrowThreshold.Text = SettingsService.Current.NarrowWindowThresholdPx.ToString();
        }
    }

    private void NumericOnly_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        e.Handled = !e.Text.All(char.IsDigit);
    }
}