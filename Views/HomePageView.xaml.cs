using System;

using System.Collections.Generic;

using System.IO;

using System.Linq;

using System.Threading;

using System.Threading.Tasks;

using System.Windows;

using System.Windows.Controls;

using System.Windows.Input;

using System.Windows.Media.Imaging;

using System.Windows.Media;

using System.Windows.Media.Effects;

using System.Windows.Media.Animation;

using System.Windows.Threading;

using System.Windows.Data;

using System.ComponentModel;

using Horizon.Stealth.Controls;

using Horizon.Stealth.Services;



namespace Horizon.Stealth.Views;



public partial class HomePageView : UserControl

{

    private DispatcherTimer? _clockTimer;

    private static readonly Random _rng = new Random();

    private static readonly Dictionary<string, Color> _wallpaperColorCache = new();

    private static readonly Dictionary<string, BitmapImage> _wallpaperBitmapCache = new();

    private int _wallpaperLoadToken = 0;

    private static readonly SemaphoreSlim _wallpaperPreloadGate = new SemaphoreSlim(1, 1);

    private bool _isContentVisible = false;

    private bool _wallpaperInitialized = false;

    private bool _favoritesExpanded = false;

    private bool _bookmarksExpanded = false;

    private bool _favoritesAnimating = false;

    private bool _bookmarksAnimating = false;

    private string _favoritesSig = "";

    private string _bookmarksSig = "";

    private readonly HashSet<string> _collapsedFavoriteGroups = new();

    private readonly HashSet<string> _collapsedBookmarkGroups = new();

    private readonly HashSet<string> _openFavoriteGroups = new();

    private readonly HashSet<string> _openBookmarkGroups = new();

    private readonly HashSet<GroupItem> _animatingGroups = new();

    private DispatcherTimer? _inactivityTimer;

    private Color _lastPillBg = Color.FromArgb(0x80, 0x00, 0x00, 0x00);

    private Color? _lastAdaptiveAvgColor = null;

    private Color _lastSearchTextColor = Colors.White;



    public Color SearchBarTextColor => _lastSearchTextColor;

    private double _homeVizFade = 0.0;

    private RadialGradientBrush? _vizBrushTL, _vizBrushTR, _vizBrushBL, _vizBrushBR;

    private bool _vizPulseRunning;



    private readonly HomeGlassInlineLayer _homeGlass;

    private Brush? _batteryPillOriginalMask;

    private Brush? _changeWallpaperOriginalMask;
    private Brush? _homeSettingsOriginalMask;



    private void ApplyNoBlurHomePage()

    {

        bool disabled = SettingsService.Current.DisableBlurEffects;

        if (SearchBlurPill != null)

        {

            SearchBlurPill.Visibility = disabled ? Visibility.Collapsed : Visibility.Visible;

        }

        if (PnlBatteryPill != null)

        {

            PnlBatteryPill.OpacityMask = disabled ? null : _batteryPillOriginalMask;

        }

        if (BtnChangeWallpaperBg != null)

        {

            BtnChangeWallpaperBg.OpacityMask = disabled ? null : _changeWallpaperOriginalMask;

        }

        if (BtnHomeSettingsBg != null)

        {

            BtnHomeSettingsBg.OpacityMask = disabled ? null : _homeSettingsOriginalMask;

        }

        _homeGlass?.Invalidate();

    }



    public event Action<string>? NavigateRequested;



    public HomePageView()

    {

        InitializeComponent();

        RenderOptions.SetBitmapScalingMode(RootHomeGrid, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(BgImageBrush, BitmapScalingMode.HighQuality);
        _homeGlass = new HomeGlassInlineLayer(RootHomeGrid, BgImageBrush, BgVideoElement);

        _homeGlass.Register(SearchBoxBorder);

        _homeGlass.Register(PnlSearchMode);

        _homeGlass.Register(SearchBlurPill);

        _homeGlass.Register(FavoritesIslandBorder);

        _homeGlass.Register(BookmarksIslandBorder);

        _homeGlass.Register(CalendarIslandBorder);
        _homeGlass.Register(WidgetBoardIslandBorder);

        _homeGlass.Register(HomeStack.Backdrop);

        _homeGlass.Register(PnlBatteryPill);

        _homeGlass.Register(BtnChangeWallpaperBg);

        _homeGlass.Register(BtnHomeSettingsBg);
        _homeGlass.Register(BtnBottomWidgetsBg);
        _homeGlass.Register(BtnBottomUtilitiesBg);
        FolderCardView.ItemDroppedIntoFolder += (folder, obj) => { RefreshFavorites(); RefreshBookmarks(); };

        _homeGlass.Register(PnlVpnAdBlock);

        _homeGlass.FlatColorProvider = () => _lastAdaptiveAvgColor.HasValue

            ? (Color?)HomeGlassService.ToGrayscale(_lastAdaptiveAvgColor.Value)

            : null;



        _batteryPillOriginalMask = PnlBatteryPill.OpacityMask;

        _changeWallpaperOriginalMask = BtnChangeWallpaperBg.OpacityMask;

        _homeSettingsOriginalMask = BtnHomeSettingsBg.OpacityMask;



        ApplyNoBlurHomePage();

        Action blurSettingHandler = () => Dispatcher.BeginInvoke(new Action(ApplyNoBlurHomePage));

        Controls.HomeGlassMotion.BlurSettingChanged += blurSettingHandler;
        Controls.FluxSidebar.PinnedExtensionsChanged += () => Dispatcher.Invoke(RefreshPinnedExtensions);
        RefreshPinnedExtensions();



        Loaded += (_, __) => WeatherBridge.SetWallpaperSurface(RootHomeGrid);

        Unloaded += (_, __) =>

        {

            Controls.HomeGlassMotion.BlurSettingChanged -= blurSettingHandler;

            if (WeatherBridge.WallpaperSurface == RootHomeGrid)

                WeatherBridge.SetWallpaperSurface(null);

        };

        PnlClockWeather.SizeChanged += (_, __) => UpdateClockWeatherIslandBounds();

        WidgetSyncGuard.BindIsland(ClockWeatherIslandBorder, PnlClockWeather, new Thickness(ClockWeatherIslandPaddingH, ClockWeatherIslandPaddingV, ClockWeatherIslandPaddingH, ClockWeatherIslandPaddingV), new CornerRadius(24), syncPosition: true, snapWidthStep: 20.0, minWidth: 220.0, companionElements: new FrameworkElement[] { SearchBlurPill, ClockWeatherHitOverlay }, onReconciled: () => _homeGlass?.Invalidate());

        WidgetSyncGuard.RegisterTextBoxFit(TxtHomeSearch, SearchBoxBorder, minFontSize: 13, maxFontSize: 18);

        WidgetSyncGuard.RegisterTextFit(TxtHomeSearchPlaceholder, SearchBoxBorder, minFontSize: 13, maxFontSize: 18);

        ScvFavorites.SizeChanged += (_, __) => ApplyScrollerClip(ScvFavorites);

        ScvBookmarks.SizeChanged += (_, __) => ApplyScrollerClip(ScvBookmarks);

        BuildHomeStack();
        RefreshPinnedExtensions();

        SizeChanged += (_, __) =>

        {

            if (MainWindow.IsSidebarAnimating) return;

        if (_activeTheme != "Default") return;

            ApplyScrollCap();

            ScheduleFallbackCheck();

        };

        PnlClockWeather.SizeChanged += (_, __) => ReanchorInactivityMedia();

        PnlClockWeather.SizeChanged += (_, __) => ApplyScrollCap();

        BuildModeThumb();

        BuildCenterSheet();

        Horizon.Stealth.Services.LocalizationService.Instance.LanguageChanged += () =>

        {

            Dispatcher.InvokeAsync(ApplyLocalization);

        };

        IsVisibleChanged += (_, e) =>

        {

            if (!IsVisible) return;

            string targetMode = (SettingsService.Current.HomeSearchMode is "Favorites" or "Bookmarks") ? SettingsService.Current.HomeSearchMode : "Search";

            if (_searchMode != targetMode)

            {

                _searchMode = targetMode;

                _animateModeThumb = false;

                ApplySearchModeVisual();

            }

            RefreshSearchEngineList();

            RefreshFavorites();

            RefreshBookmarks();

            WeatherBridge.SetWallpaperSurface(RootHomeGrid);

            if (BgImageBrush.ImageSource is BitmapSource ownBitmap) WeatherBridge.SetWallpaper(ownBitmap);

            if (_lastAdaptiveAvgColor.HasValue) PublishWeatherTheme(_lastAdaptiveAvgColor.Value);

        };

        MouseMove += (_, _) => RegisterUserActivity();

        MouseEnter += (_, _) => RegisterUserActivity();

        PreviewKeyDown += (_, e) =>

        {

            RegisterUserActivity();

            if (e.Key == Key.D && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))

            {

                DumpHomeLayout();

                e.Handled = true;

                return;

            }

            if (e.Key == Key.Escape && _startMenuHost.IsOpen)

            {

                _startMenuHost.Close();

                e.Handled = true;

            }

            else if (e.Key == Key.Escape && _centerSheet.IsOpen)

            {

                _centerSheet.Close();

                e.Handled = true;

            }

            else if (e.Key == Key.Escape && HomeStack.IsExpanded && !HomeStack.IsOverlayOpen)

            {

                CollapseStack();

                e.Handled = true;

            }

            else if (e.Key == Key.Escape && _inFocusMode)

            {

                ExitWidgetFocusMode();

                e.Handled = true;

            }

        };

        PreviewMouseDown += (_, _) => RegisterUserActivity();

    }



    private bool _inFocusMode = false;

    private string _focusWidgetName = "";



    private void AnimateElementOpacity(UIElement target, double to, TimeSpan duration)

    {

        var anim = new DoubleAnimation

        {

            To = to,

            Duration = new Duration(duration),

            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }

        };

        anim.Completed += (_, _) => _homeGlass.Invalidate();

        target.BeginAnimation(UIElement.OpacityProperty, anim);

    }



    private void ApplyScrollerClip(ScrollViewer scroller)
    {
        scroller.Clip = null;
    }



    private void CollapseContainer(UIElement target, TimeSpan duration)

    {

        target.IsHitTestVisible = false;

        var anim = new DoubleAnimation

        {

            To = 0.0,

            Duration = new Duration(duration),

            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }

        };

        anim.Completed += (_, _) =>

        {

            if (target is FrameworkElement fe) fe.Visibility = Visibility.Collapsed;

        };

        target.BeginAnimation(UIElement.OpacityProperty, anim);

    }



    private void RevealContainer(FrameworkElement target, double to, TimeSpan duration)

    {

        target.Visibility = Visibility.Visible;

        AnimateElementOpacity(target, to, duration);

    }



    private double ComputeExpandedScrollMaxHeight()

    {

        double topMargin = PnlSearchArea.Margin.Top;

        double searchBarHeight = SearchBoxBorder.ActualHeight > 0 ? SearchBoxBorder.ActualHeight : 48;

        double containerTopGap = 10;

        double toggleButtonReserve = 12 + 40;

        double bottomBreathingRoom = 24;



        double reserved = topMargin + searchBarHeight + containerTopGap + toggleButtonReserve + bottomBreathingRoom;

        double available = RootHomeGrid.ActualHeight - reserved;

        return Math.Max(160, available);

    }



    private void FadeMoveSearchArea(Action applyNewLayout, TimeSpan duration)

    {

        PnlSearchArea.RenderTransform = null;



        var fadeOut = new DoubleAnimation

        {

            To = 0.0,

            Duration = new Duration(TimeSpan.FromMilliseconds(120)),

            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }

        };



        fadeOut.Completed += (_, _) =>

        {

            applyNewLayout();

            PnlSearchArea.UpdateLayout();



            var fadeIn = new DoubleAnimation

            {

                To = 1.0,

                Duration = new Duration(duration),

                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }

            };

            PnlSearchArea.BeginAnimation(UIElement.OpacityProperty, fadeIn);

        };



        PnlSearchArea.BeginAnimation(UIElement.OpacityProperty, fadeOut);

    }



    private void EnterWidgetFocusMode(string widgetName)

    {

        if (_inFocusMode && _focusWidgetName == widgetName) return;

        if (!_inFocusMode && ToggleStackFor(widgetName)) return;

        _inFocusMode = true;

        _focusWidgetName = widgetName;

        _inactivityTimer?.Stop();

        UpdateSearchAreaMaxHeight();



        var transformDuration = TimeSpan.FromMilliseconds(220);

        var moveDuration = TimeSpan.FromMilliseconds(260);



        AnimateElementOpacity(PnlClockWeather, 0.0, transformDuration);

        PnlClockWeather.IsHitTestVisible = false;

        if (ClockWeatherHitOverlay != null) ClockWeatherHitOverlay.IsHitTestVisible = false;

        AnimateElementOpacity(ClockWeatherIslandBorder, 0.0, transformDuration);

        AnimateElementOpacity(BtnHomeSettings, 0.0, transformDuration);

        BtnHomeSettings.IsHitTestVisible = false;

        AnimateElementOpacity(BtnChangeWallpaper, 0.0, transformDuration);

        BtnChangeWallpaper.IsHitTestVisible = false;



        if (widgetName == "Favorites")

        {

            CollapseContainer(PnlBookmarksContainer, transformDuration);

            _favoritesExpanded = true;

            PnlFavoritesContainer.Margin = new Thickness(0, 10, 0, 0);

            if (ScvFavorites != null)

            {

                PuzzlePanel.SetViewportBudget(ScvFavorites, 0);

                ScvFavorites.MaxHeight = ComputeExpandedScrollMaxHeight();

            }

            TxtToggleFavorites.Text = GetShowLessLabel();

            RefreshFavorites();

        }

        else

        {

            CollapseContainer(PnlFavoritesContainer, transformDuration);

            _bookmarksExpanded = true;

            PnlBookmarksContainer.Margin = new Thickness(0, 10, 0, 0);

            if (ScvBookmarks != null)

            {

                PuzzlePanel.SetViewportBudget(ScvBookmarks, 0);

                ScvBookmarks.MaxHeight = ComputeExpandedScrollMaxHeight();

            }

            TxtToggleBookmarks.Text = GetShowLessLabel();

            RefreshBookmarks();

        }



        CmbSearchEngine.Visibility = Visibility.Collapsed;

        PnlSearchMode.Visibility = Visibility.Collapsed;

        CmbCategoryFilter.Visibility = Visibility.Visible;

        UpdateFavBookmarksIslandVisibility();

        var searchLoc = Horizon.Stealth.Services.LocalizationService.Instance;

        string widgetLabel = widgetName == "Favorites" ? searchLoc.GetString("Homepage.Favorites", "Favorites") : searchLoc.GetString("Homepage.Bookmarks", "Bookmarks");

        TxtHomeSearchPlaceholder.Text = $"{searchLoc.GetString("Common.Search", "Search")} {widgetLabel.ToLowerInvariant()}...";

        TxtHomeSearch.Text = "";



        var categories = new List<string> { "All Categories" };

        if (widgetName == "Favorites")

        {

            var distinct = SettingsService.Current.PinnedUrls

                .Select(p => string.IsNullOrWhiteSpace(p.Category) ? "General" : p.Category)

                .Distinct()

                .OrderBy(c => c);

            categories.AddRange(distinct);

        }

        else

        {

            categories.Add("Recent");

            categories.Add("Older");

        }



        CmbCategoryFilter.SelectionChanged -= CmbCategoryFilter_SelectionChanged;

        CmbCategoryFilter.ItemsSource = categories;

        CmbCategoryFilter.SelectedIndex = 0;

        CmbCategoryFilter.SelectionChanged += CmbCategoryFilter_SelectionChanged;



        // Phase 2: reposition only after the transform (fade/collapse) has settled.

        var repositionTimer = new DispatcherTimer { Interval = transformDuration };

        repositionTimer.Tick += (_, _) =>

        {

            repositionTimer.Stop();

            FadeMoveSearchArea(() =>

            {

                Grid.SetColumnSpan(PnlSearchArea, 3);

                Grid.SetColumn(PnlSearchArea, 0);

                double fullWidth = RootHomeGrid.ActualWidth > 0 ? RootHomeGrid.ActualWidth : ActualWidth;

                PnlSearchArea.MaxWidth = Math.Max(fullWidth - 40, 900);

                SearchBoxBorder.MaxWidth = Math.Min(fullWidth - 100, 1100);

                PnlFavoritesContainer.Margin = new Thickness(0, 28, 0, 0);

                PnlBookmarksContainer.Margin = new Thickness(0, 28, 0, 0);

            }, moveDuration);

        };

        repositionTimer.Start();

    }



    private static bool IsDescendantOf(DependencyObject? node, DependencyObject? target)

    {

        while (node != null)

        {

            if (node == target) return true;

            if (node is Visual || node is System.Windows.Media.Media3D.Visual3D)

                node = VisualTreeHelper.GetParent(node);

            else

                node = LogicalTreeHelper.GetParent(node);

        }

        return false;

    }



    private void RootHomeGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (HomeStack.IsExpanded)

        {

            var clicked = e.OriginalSource as DependencyObject;

            if (!IsDescendantOf(clicked, HomeStack) && !IsDescendantOf(clicked, BtnToggleFavorites) && !IsDescendantOf(clicked, BtnToggleBookmarks))

                CollapseStack();

        }



        if (!_inFocusMode) return;



        var source = e.OriginalSource as DependencyObject;

        if (IsDescendantOf(source, PnlSearchArea)) return;

        if (IsDescendantOf(source, RootHomeGrid.ContextMenu)) return;



        var parentPopup = VisualTreeHelper.GetParent(source) as System.Windows.Controls.Primitives.Popup;

        if (parentPopup != null || source is MenuItem) return;



        if (_focusWidgetName == "Favorites")

        {

            if (IsDescendantOf(source, PnlFavoritesContainer) || IsDescendantOf(source, BtnToggleFavorites)) return;

        }

        else if (_focusWidgetName == "Bookmarks")

        {

            if (IsDescendantOf(source, PnlBookmarksContainer) || IsDescendantOf(source, BtnToggleBookmarks)) return;

        }



        ExitWidgetFocusMode();

        e.Handled = true;

    }



    private void ExitWidgetFocusMode()

    {

        if (!_inFocusMode) return;

        _inFocusMode = false;

        _focusWidgetName = "";

        _inactivityTimer?.Start();



        var moveDuration = TimeSpan.FromMilliseconds(220);

        var transformDuration = TimeSpan.FromMilliseconds(250);



        FadeMoveSearchArea(UpdateSearchAreaLayout, moveDuration);



        PnlFavoritesContainer.Margin = new Thickness(0, 30, 0, 0);

        PnlBookmarksContainer.Margin = new Thickness(0, 40, 0, 0);



        AnimateElementOpacity(PnlClockWeather, 1.0, transformDuration);

        PnlClockWeather.IsHitTestVisible = true;

        if (ClockWeatherHitOverlay != null) ClockWeatherHitOverlay.IsHitTestVisible = true;

        AnimateElementOpacity(ClockWeatherIslandBorder, _isContentVisible ? 0.85 : 0.0, transformDuration);

        AnimateElementOpacity(BtnHomeSettings, 1.0, transformDuration);

        BtnHomeSettings.IsHitTestVisible = true;

        AnimateElementOpacity(BtnChangeWallpaper, 1.0, transformDuration);

        BtnChangeWallpaper.IsHitTestVisible = true;



        RevealContainer(PnlFavoritesContainer, 1.0, transformDuration);

        PnlFavoritesContainer.IsHitTestVisible = true;

        RevealContainer(PnlBookmarksContainer, 1.0, transformDuration);

        PnlBookmarksContainer.IsHitTestVisible = true;

        UpdateFavBookmarksIslandVisibility();



        _favoritesExpanded = false;

        _bookmarksExpanded = false;

        ApplyScrollCap();

        if (TxtToggleFavorites != null) TxtToggleFavorites.Text = GetShowMoreLabel();

        if (TxtToggleBookmarks != null) TxtToggleBookmarks.Text = GetShowMoreLabel();



        CmbSearchEngine.Visibility = Visibility.Visible;

        CmbCategoryFilter.Visibility = Visibility.Collapsed;

        ApplySearchModeVisual();

        TxtHomeSearch.Text = "";



        RefreshFavorites();

        RefreshBookmarks();

    }



    private void BtnToggleFavorites_Click(object sender, RoutedEventArgs e)

    {

        if (_favoritesAnimating) return;

        if (_inFocusMode)

        {

            ExitWidgetFocusMode();

        }

        else

        {

            OpenStartMenu(true, sender as FrameworkElement);

        }

    }



    private void BtnToggleBookmarks_Click(object sender, RoutedEventArgs e)

    {

        if (_bookmarksAnimating) return;

        if (_inFocusMode)

        {

            ExitWidgetFocusMode();

        }

        else

        {

            OpenStartMenu(false, sender as FrameworkElement);

        }

    }



    private void WidgetContainer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)

    {

        if (_inFocusMode || _inEditMode) return;

        if (e.Delta > 0)

        {

            if (HomeStack.IsExpanded)

            {

                CollapseStack();

                e.Handled = true;

            }

            return;

        }

        if (e.Delta == 0) return;

        if (sender == PnlFavoritesContainer && _favoritesFallback)

        {

            if (!ExpandStackFor("Favorites")) return;

            e.Handled = true;

        }

        else if (sender == PnlBookmarksContainer && _bookmarksFallback)

        {

            if (!ExpandStackFor("Bookmarks")) return;

            e.Handled = true;

        }

    }



    private void CmbCategoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)

    {

        if (!_inFocusMode) return;

        if (_focusWidgetName == "Favorites") RefreshFavorites();

        else if (_focusWidgetName == "Bookmarks") RefreshBookmarks();

    }



    private void HomeScrollBar_Scroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e)

    {

        if (sender is System.Windows.Controls.Primitives.ScrollBar bar && bar.TemplatedParent is ScrollViewer sv)

        {

            sv.ScrollToVerticalOffset(e.NewValue);

        }

    }



    private bool _winStateHooked = false;



    private static readonly System.Collections.Generic.List<WeakReference<HomePageView>> DumpHosts = new();

    public static bool OwnsDumpHotkey(KeyEventArgs e)
    {
        if (e.Key != Key.D || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return false;
        foreach (var r in DumpHosts)
        {
            if (r.TryGetTarget(out var v) && v.IsVisible) return true;
        }
        return false;
    }

    private void Window_DumpHotkey(object sender, KeyEventArgs e)

    {

        if (!IsVisible) return;

        if (e.Key == Key.D && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))

        {

            DumpHomeLayout();

            e.Handled = true;

        }

    }



    private void UpdateSearchAreaLayout()

    {

        if (MainWindow.IsSidebarAnimating) return;

        double totalWidth = RootHomeGrid.ActualWidth > 0 ? RootHomeGrid.ActualWidth : ActualWidth;

        double totalHeight = RootHomeGrid.ActualHeight > 0 ? RootHomeGrid.ActualHeight : ActualHeight;

        if (totalWidth <= 0) return;



        double vScale = totalHeight > 0 && totalHeight < 800

            ? Math.Clamp((totalHeight - 40.0) / 760.0, 0.48, 1.0)

            : 1.0;



        int nwMode = SettingsService.Current.NarrowWindowMode;

        int nwThreshold = Math.Max(400, SettingsService.Current.NarrowWindowThresholdPx);

        bool isNarrow = nwMode == 2 || (nwMode == 1 && totalWidth < nwThreshold) || totalWidth < 760;



        if (isNarrow)

        {

            ClockWeatherScale.ScaleX = 1.0;

            ClockWeatherScale.ScaleY = 1.0;

            Grid.SetRow(PnlSearchArea, 1);

            Grid.SetRowSpan(PnlSearchArea, 1);

            Grid.SetColumn(PnlSearchArea, 0);

            Grid.SetColumnSpan(PnlSearchArea, 3);

            ColClockWeather.Width = new GridLength(1, GridUnitType.Star);

            ColSearchArea.Width = new GridLength(0);

            ColRightBalance.Width = new GridLength(0);

            double narrowIslandWidth = Math.Min(580.0, Math.Max(260.0, totalWidth - 48.0));

            PnlClockWeather.MaxWidth = Math.Max(120.0, totalWidth - 32.0);

            PnlClockWeather.Margin = new Thickness(16, 8, 16, 0);

            UpdateClockWeatherAdaptation(1.0, totalHeight, totalWidth);

            UpdateClockWeatherIslandBounds();

            PnlSearchArea.VerticalAlignment = VerticalAlignment.Top;

            PnlSearchArea.Margin = new Thickness(10, 4, 10, 0);

            PnlSearchArea.MaxWidth = narrowIslandWidth;

            SearchBoxBorder.MaxWidth = narrowIslandWidth;

            GridFavBookmarksIsland.MaxWidth = narrowIslandWidth;

            PnlFavoritesContainer.MaxWidth = narrowIslandWidth;

            PnlBookmarksContainer.MaxWidth = narrowIslandWidth;

            FavoritesIslandBorder.Margin = new Thickness(0, 12, 0, 16);
        BookmarksIslandBorder.Margin = new Thickness(0, 12, 0, 16);
        PnlFavoritesContainer.Margin = new Thickness(0);
        PnlBookmarksContainer.Margin = new Thickness(0);

            if (SegModeCalendar != null) SegModeCalendar.Visibility = Visibility.Collapsed;

            SearchBoxBorder.MinHeight = 42;

            SearchBoxBorder.Height = 42;

            SearchBoxBorder.CornerRadius = new CornerRadius(21);

            TxtHomeSearch.FontSize = 15;

            TxtHomeSearchPlaceholder.FontSize = 15;

            ApplySearchRowLayout(true);

            ApplySearchBoxMetrics(true);
            SetSwitchIconMode(totalWidth < 460);

            CmbSearchEngine.Width = Math.Clamp(narrowIslandWidth * 0.3, 84.0, 120.0);

            SyncSearchBarMinWidth();

            UpdateSearchAreaMaxHeight();

            UpdateHomeStackVisibility();

            return;

        }



        PnlSearchArea.VerticalAlignment = VerticalAlignment.Top;

        FavoritesIslandBorder.Margin = new Thickness(0, 12, 0, 16);

        BookmarksIslandBorder.Margin = new Thickness(0, 12, 0, 16);

        PnlFavoritesContainer.Margin = new Thickness(0);

        PnlBookmarksContainer.Margin = new Thickness(0);

        PnlFavoritesContainer.MaxWidth = double.PositiveInfinity;

        PnlBookmarksContainer.MaxWidth = double.PositiveInfinity;



        if (SegModeCalendar != null) SegModeCalendar.Visibility = Visibility.Collapsed;

        SearchBoxBorder.MinHeight = 48;

        SearchBoxBorder.Height = double.NaN;

        SearchBoxBorder.CornerRadius = new CornerRadius(24);

        TxtHomeSearch.FontSize = 18;

        TxtHomeSearchPlaceholder.FontSize = 18;
        ApplySearchBoxMetrics(false);



        double hScale = totalWidth < 1380 ? Math.Clamp(totalWidth / 1380.0, 0.50, 1.0) : 1.0;

        double cwScale = (totalWidth < 800 || totalHeight < 550)

            ? Math.Clamp(Math.Min(hScale, vScale), 0.88, 1.0)

            : 1.0;

        ClockWeatherScale.ScaleX = cwScale;

        ClockWeatherScale.ScaleY = cwScale;



        Grid.SetRow(PnlSearchArea, 0);

        Grid.SetRowSpan(PnlSearchArea, 2);

        Grid.SetColumn(PnlSearchArea, 0);
        Grid.SetColumnSpan(PnlSearchArea, 3);

        ColSearchArea.Width = new GridLength(1, GridUnitType.Star);

        PnlClockWeather.MaxWidth = double.PositiveInfinity;

        double sideM = Math.Round(Math.Clamp((totalWidth - 700.0) * 0.04, 16.0, 40.0));

        PnlClockWeather.Margin = new Thickness(sideM, Math.Round(50.0 * vScale), Math.Round(sideM * 0.75), 0);

        UpdateClockWeatherAdaptation(cwScale, totalHeight, totalWidth);

        UpdateClockWeatherIslandBounds();



        double leftColWidth = 0;

        if (PnlClockWeather.Visibility == Visibility.Visible)

        {

            double cwWidth = PnlClockWeather.ActualWidth > 40 ? PnlClockWeather.ActualWidth : 340.0 * cwScale;

            double islandLeft = Math.Max(0, PnlClockWeather.Margin.Left - ClockWeatherIslandPaddingH);

            double islandW = SnapClockIslandWidth(cwWidth + ClockWeatherIslandPaddingH * 2);

            const double clockRightGap = 24.0;

            leftColWidth = islandLeft + islandW + clockRightGap;

        }

        ColClockWeather.Width = new GridLength(leftColWidth);



        const double minMiddleWidth = 480.0;

        const double fallbackBuffer = 16.0;



        double availableMiddleWidth = totalWidth - leftColWidth - leftColWidth;



        if (SettingsService.Current.HomeShowRightColumn)

        {

            if (availableMiddleWidth >= minMiddleWidth)

            {

                ColRightBalance.Width = new GridLength(leftColWidth);

            }

            else if (totalWidth - leftColWidth >= 510.0)

            {

                double rightW = Math.Clamp((totalWidth - leftColWidth) * 0.42, 240.0, Math.Max(260.0, leftColWidth));

                ColRightBalance.Width = new GridLength(rightW);

                availableMiddleWidth = totalWidth - leftColWidth - rightW;

            }

            else

            {

                double remaining = totalWidth - leftColWidth - fallbackBuffer;

                if (remaining >= 340.0)

                {

                    ColRightBalance.Width = new GridLength(fallbackBuffer);

                    availableMiddleWidth = remaining;

                }

                else

                {

                    ColRightBalance.Width = new GridLength(0);

                    availableMiddleWidth = Math.Max(220.0, totalWidth - leftColWidth);

                }

            }

        }

        else

        {

            if (availableMiddleWidth >= minMiddleWidth)

            {

                ColRightBalance.Width = new GridLength(leftColWidth);

            }

            else

            {

                double rightSpacer = Math.Max(0.0, totalWidth - leftColWidth - minMiddleWidth);

                ColRightBalance.Width = new GridLength(Math.Min(leftColWidth, rightSpacer));

                availableMiddleWidth = totalWidth - leftColWidth - ColRightBalance.Width.Value;

            }

        }



        double maxAllowedWidth = Math.Max(320.0, totalWidth - 80.0);



        double maxCenterContentWidth = Math.Min(1480.0, maxAllowedWidth);

        PnlSearchArea.MaxWidth = maxCenterContentWidth;

        GridFavBookmarksIsland.MaxWidth = maxCenterContentWidth;



        bool compactSearchRow = maxCenterContentWidth < 340.0;

        if (compactSearchRow)

        {

            SetSwitchIconMode(maxCenterContentWidth < 300.0);

            CmbSearchEngine.Width = Math.Clamp(maxCenterContentWidth * 0.30, 70.0, 100.0);

            SearchBoxBorder.MaxWidth = Math.Min(900.0, maxCenterContentWidth);

            ApplySearchRowLayout(true);

        }

        else

        {

            bool iconSwitch = maxCenterContentWidth < 360.0;

            SetSwitchIconMode(iconSwitch);

            CmbSearchEngine.Width = 120.0;

            double switchSlot = iconSwitch ? SwitchIconSlotWidth : _switchTextSlotWidth;

            double searchMax = Math.Max(200.0, Math.Min(900.0, maxCenterContentWidth - 2.0 * switchSlot));

            SearchBoxBorder.MaxWidth = searchMax;

            ApplySearchRowLayout(false);

        }



        SyncSearchBarMinWidth();

        PnlSearchArea.VerticalAlignment = VerticalAlignment.Top;
        PnlSearchArea.HorizontalAlignment = HorizontalAlignment.Center;
        double layoutHeight = GridHomeLayout.ActualHeight > 0 ? GridHomeLayout.ActualHeight : (RootHomeGrid.ActualHeight > 0 ? RootHomeGrid.ActualHeight : ActualHeight);
        if (layoutHeight <= 0) layoutHeight = 900.0;

        double searchRowH = GridSearchRow.ActualHeight > 0 ? GridSearchRow.ActualHeight : 108.0;
        double bottomBoundary = HomeBottomBoundary();
        if (bottomBoundary <= 0 || bottomBoundary > layoutHeight) bottomBoundary = layoutHeight - 60.0;

        // Persistent optical vertical center for the search bar across all modes (Search, Favorites, Bookmarks, Widgets)
        double idealCenterTop = Math.Max(30.0, Math.Round((layoutHeight - searchRowH) / 2.0) - 20.0);

        // Keep sufficient headroom below for favorites/bookmarks island without colliding with bottom island (560px for 2 complete rows)
        bool hasIsland = _searchMode is "Favorites" or "Bookmarks";
        double requiredHeadroom = hasIsland ? 560.0 : 120.0;
        double maxSafeTop = Math.Max(20.0, bottomBoundary - searchRowH - requiredHeadroom);
        double persistentSearchTop = idealCenterTop;

        PnlSearchArea.Margin = new Thickness(0, persistentSearchTop, 0, 0);

        UpdateSearchAreaMaxHeight();

        UpdateHomeStackVisibility();

    }



    private void HomePageView_Loaded(object sender, RoutedEventArgs e)

    {

        UpdateSearchAreaLayout();

        ApplyHomePageTheme();

        _searchMode = (SettingsService.Current.HomeSearchMode is "Favorites" or "Bookmarks") ? SettingsService.Current.HomeSearchMode : "Search";

        ApplySearchModeVisual();

        ApplyLocalization();

        if (!_winStateHooked)

        {

            var win = Window.GetWindow(this);

            if (win != null)

            {

                win.StateChanged += (_, _) => UpdateSearchAreaLayout();

                win.PreviewKeyDown += Window_DumpHotkey;
                DumpHosts.Add(new WeakReference<HomePageView>(this));

                _winStateHooked = true;

            }

            SizeChanged += (_, _) => UpdateSearchAreaLayout();

        }



        UpdateClock();

        RefreshCalendar();

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        _clockTimer.Tick += (_, _) => { UpdateClock(); RefreshCalendar(); };

        _clockTimer.Start();



        WeatherBridge.Updated += RefreshWeather;

        RefreshWeather();



        MediaBridge.Updated += RefreshMedia;

        RefreshMedia();



        InitVizBrushes();

        MediaBridge.GradientUpdated += DrawHomeVisualizer;

        DrawHomeVisualizer();



        CalendarBridge.Updated += RefreshCalendar;



        BatteryBridge.Start();

        BatteryBridge.Updated += RefreshBattery;

        RefreshBattery();



        DownloadsBridge.Updated += RefreshDownloads;

        RefreshDownloads();



        InitVpnAdBlockWidget();



        BookmarkService.OnUpdated += RefreshBookmarks;

        RefreshBookmarks();



        RefreshFavorites();



        RefreshSearchEngineList();

        if (!_wallpaperInitialized)

        {

            _wallpaperInitialized = true;

            ApplyWallpaper();

        }

        InitDefaultLayoutSets();

        ApplySectionAndWidgetVisibility();

        UpdateClockWeatherIslandBounds();

        ApplyActiveLayoutMatrix(false);

        ApplyFont();

        TxtHomeSearchPlaceholder.Visibility = Visibility.Visible;



        foreach (var elem in new UIElement[] { BtnHomeSettings, PnlSearchArea, SearchBlurPill })

        {

            elem.Opacity = 0.0;

            elem.IsHitTestVisible = false;

        }

        _isContentVisible = false;



        _inactivityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(SettingsService.Current.HomeInactivityTimeoutSeconds) };

        _inactivityTimer.Tick += (_, _) =>

        {

            _inactivityTimer?.Stop();

            SetSearchMode("Search", false);

            if (_isContentVisible)

            {

                AnimateInteractiveContent(false);

            }

        };



        if (IsMouseOver)

        {

            RegisterUserActivity();

        }

    }



    private void RegisterUserActivity()

    {

        _inactivityTimer?.Stop();

        _inactivityTimer?.Start();



        if (!_isContentVisible)

        {

            AnimateInteractiveContent(true);

        }

    }



    private void AnimateWidgetContent(UIElement target, Action updateAction, Action onComplete)

    {

        var fadeOut = new System.Windows.Media.Animation.DoubleAnimation

        {

            To = 0.0,

            Duration = new Duration(TimeSpan.FromMilliseconds(130)),

            EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn }

        };



        fadeOut.Completed += (s, e) =>

        {

            updateAction();



            var fadeIn = new System.Windows.Media.Animation.DoubleAnimation

            {

                To = 1.0,

                Duration = new Duration(TimeSpan.FromMilliseconds(180)),

                EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }

            };



            fadeIn.Completed += (_, _) => { onComplete(); };

            target.BeginAnimation(UIElement.OpacityProperty, fadeIn);

        };



        target.BeginAnimation(UIElement.OpacityProperty, fadeOut);

    }



    private void AnimateDouble(Animatable target, DependencyProperty prop, double to, TimeSpan duration, IEasingFunction easing)

    {

        var anim = new DoubleAnimation

        {

            To = to,

            Duration = new Duration(duration),

            EasingFunction = easing

        };

        anim.Completed += (_, _) => _homeGlass.Invalidate();

        target.BeginAnimation(prop, anim);

    }



    private void AnimateInteractiveContent(bool show)

    {

        _isContentVisible = show;

        if (_inEditMode) return;



        var duration = TimeSpan.FromMilliseconds(show ? 350 : 750);

        var opacityEase = new QuadraticEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };

        var transformEase = new CubicEase { EasingMode = EasingMode.EaseOut };



        var opacityAnim = new DoubleAnimation

        {

            To = show ? 1.0 : 0.0,

            Duration = new Duration(duration),

            EasingFunction = opacityEase

        };



        foreach (var elem in new UIElement[] { BtnHomeSettings, PnlSearchArea, SearchBlurPill })

        {

            elem.IsHitTestVisible = show;

            elem.BeginAnimation(UIElement.OpacityProperty, opacityAnim);

        }



        ApplyActiveLayoutMatrix(!show, duration, transformEase);

    }



    private void ApplyFont()

    {

        var fontName = SettingsService.Current.HomeFontFamily;

        if (string.IsNullOrWhiteSpace(fontName)) fontName = "Calibri";



        var font = new FontFamily(fontName);



        foreach (var tb in new TextBlock[]

        {

            TblClock, TblWeather, TblWeatherCity, TblCalendarDate,

            TblCalendarPrev, TblCalendarNext, TblMediaTitle, TblMediaArtist

        })

        {

            tb.FontFamily = font;

            tb.FontWeight = FontWeights.Bold;

        }



        TxtHomeSearch.FontFamily = font;

        TxtHomeSearch.FontWeight = FontWeights.Bold;

    }



    private static System.Windows.Media.Effects.DropShadowEffect? MakeOutline(Color textColor)

    {

        RgbToHsl(textColor, out _, out _, out double lum);

        if (lum <= 0.55) return null;
        Color outlineColor = Colors.Black;



        return new System.Windows.Media.Effects.DropShadowEffect

        {

            Color = outlineColor,

            Direction = 0,

            ShadowDepth = 0,

            BlurRadius = lum > 0.55 ? 4 : 3,

            Opacity = lum > 0.55 ? 0.85 : 0.45,

            RenderingBias = RenderingBias.Quality

        };

    }



    public void ApplySectionAndWidgetVisibility()

    {

        var s = SettingsService.Current;



        PnlClockWeather.Visibility = s.HomeShowClockWeatherSection ? Visibility.Visible : Visibility.Collapsed;

        PnlSearchArea.Visibility   = s.HomeShowSearchSection ? Visibility.Visible : Visibility.Collapsed;



        TblClock.Visibility = s.HomeShowClock ? Visibility.Visible : Visibility.Collapsed;



        var weatherVis = s.HomeShowWeather ? Visibility.Visible : Visibility.Collapsed;

        TblWeather.Visibility = weatherVis;

        TblWeatherCity.Visibility = weatherVis;



        PnlCalendar.Visibility = s.HomeShowCalendarWidget ? Visibility.Visible : Visibility.Collapsed;

        bool hasFavItems = SettingsService.Current.PinnedUrls != null && SettingsService.Current.PinnedUrls.Count > 0;

        bool hasBkmItems = BookmarkService.Items != null && BookmarkService.Items.Count > 0;

        bool favShow = _searchMode == "Favorites" || (_inFocusMode && _focusWidgetName == "Favorites");

        bool bkmShow = _searchMode == "Bookmarks" || (_inFocusMode && _focusWidgetName == "Bookmarks");

        PnlFavoritesContainer.Visibility = favShow ? Visibility.Visible : Visibility.Collapsed;

        PnlBookmarksContainer.Visibility = bkmShow ? Visibility.Visible : Visibility.Collapsed;

        UpdateFavBookmarksIslandVisibility();

        PnlBatteryPill.Visibility = (s.HomeShowBatteryWidget && BatteryBridge.HasBattery) ? Visibility.Visible : Visibility.Collapsed;



        RefreshMedia();

        RefreshDownloads();

        RefreshPinnedExtensions();

        UpdateSearchAreaLayout();

    }

    private void RefreshPinnedExtensions()
    {
        if (PnlHomePinnedExtensions == null) return;
        PnlHomePinnedExtensions.Children.Clear();
        var pinned = SettingsService.Current.PinnedHomepageExtensionIds ?? new List<string>();
        foreach (var id in pinned)
        {
            var ext = ExtensionService.Find(id);
            if (ext == null || !ext.Enabled) continue;
            var border = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(0x60, 0x1A, 0x1D, 0x24)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand,
                ToolTip = $"{ext.Name} (Pinned Extension)"
            };
            FrameworkElement iconChild;
            if (!string.IsNullOrEmpty(ext.IconPath) && System.IO.File.Exists(ext.IconPath))
            {
                try
                {
                    var bi = new System.Windows.Media.Imaging.BitmapImage();
                    bi.BeginInit();
                    bi.UriSource = new Uri(ext.IconPath, UriKind.Absolute);
                    bi.DecodePixelWidth = 48;
                    bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bi.EndInit();
                    bi.Freeze();

                    var img = new Image
                    {
                        Source = bi,
                        Width = 24,
                        Height = 24,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    iconChild = img;
                }
                catch
                {
                    iconChild = new TextBlock
                    {
                        Text = !string.IsNullOrEmpty(ext.Icon) ? ext.Icon : "🧩",
                        FontSize = 20,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
            }
            else
            {
                iconChild = new TextBlock
                {
                    Text = !string.IsNullOrEmpty(ext.Icon) ? ext.Icon : "🧩",
                    FontSize = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            border.Child = iconChild;
            var captExt = ext;
            border.MouseLeftButtonUp += (_, _) => MainWindow.RequestExtensionPopupGlobal?.Invoke(captExt);
            PnlHomePinnedExtensions.Children.Add(border);
        }
    }



    private bool _lastFavFilteredEmpty;
    private bool _lastBkmFilteredEmpty;

    private void SyncEmptyStatePills(bool favVisible, bool bkmVisible)
    {
        string query = (TxtHomeSearch?.Text ?? "").Trim();

        bool favTotalEmpty = SettingsService.Current.PinnedUrls == null || SettingsService.Current.PinnedUrls.Count == 0;
        bool isFavEmpty = favTotalEmpty || (query.Length > 0 && _lastFavFilteredEmpty);
        bool showFavEmpty = favVisible && isFavEmpty;

        if (TxtFavoritesEmpty != null)
        {
            TxtFavoritesEmpty.Text = (showFavEmpty && query.Length > 0 && !favTotalEmpty)
                ? $"\"{query}\" favorite not found."
                : "No favorites yet. Press Ctrl+D on any page to add one.";
            TxtFavoritesEmpty.Visibility = showFavEmpty ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ScvFavorites != null)
            ScvFavorites.Visibility = (favVisible && !isFavEmpty) ? Visibility.Visible : Visibility.Collapsed;
        if (BtnToggleFavorites != null && showFavEmpty)
            BtnToggleFavorites.Visibility = Visibility.Collapsed;
        if (FavoritesIslandBorder != null)
        {
            FavoritesIslandBorder.MinWidth = showFavEmpty ? 0 : 420;
            FavoritesIslandBorder.CornerRadius = showFavEmpty ? new CornerRadius(18) : new CornerRadius(28);
            FavoritesIslandBorder.Padding = showFavEmpty ? new Thickness(22, 12, 22, 12) : new Thickness(28, 18, 28, 24);
        }

        bool bkmTotalEmpty = BookmarkService.Items == null || BookmarkService.Items.Count == 0;
        bool isBkmEmpty = bkmTotalEmpty || (query.Length > 0 && _lastBkmFilteredEmpty);
        bool showBkmEmpty = bkmVisible && isBkmEmpty;

        if (TxtBookmarksEmpty != null)
        {
            TxtBookmarksEmpty.Text = (showBkmEmpty && query.Length > 0 && !bkmTotalEmpty)
                ? $"\"{query}\" bookmark not found."
                : "No bookmarks yet. Press Ctrl+D on any page to add one.";
            TxtBookmarksEmpty.Visibility = showBkmEmpty ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ScvBookmarks != null)
            ScvBookmarks.Visibility = (bkmVisible && !isBkmEmpty) ? Visibility.Visible : Visibility.Collapsed;
        if (BtnToggleBookmarks != null && showBkmEmpty)
            BtnToggleBookmarks.Visibility = Visibility.Collapsed;
        if (BookmarksIslandBorder != null)
        {
            BookmarksIslandBorder.MinWidth = showBkmEmpty ? 0 : 420;
            BookmarksIslandBorder.CornerRadius = showBkmEmpty ? new CornerRadius(18) : new CornerRadius(28);
            BookmarksIslandBorder.Padding = showBkmEmpty ? new Thickness(22, 12, 22, 12) : new Thickness(28, 18, 28, 24);
        }

        // Re-sync glass backdrop after WPF finishes measuring the updated compact/expanded pill bounds
        _homeGlass?.Invalidate();
        Dispatcher.BeginInvoke(new Action(() => _homeGlass?.Invalidate()), DispatcherPriority.Loaded);
    }

    private void UpdateFavBookmarksIslandVisibility()

    {

        var s = SettingsService.Current;

        bool hasFavItems = SettingsService.Current.PinnedUrls != null && SettingsService.Current.PinnedUrls.Count > 0;

        bool hasBkmItems = BookmarkService.Items != null && BookmarkService.Items.Count > 0;



        double totalWidth = RootHomeGrid.ActualWidth > 0 ? RootHomeGrid.ActualWidth : ActualWidth;

        int nwMode = SettingsService.Current.NarrowWindowMode;

        int nwThreshold = Math.Max(400, SettingsService.Current.NarrowWindowThresholdPx);

        bool isNarrow = nwMode == 2 || (nwMode == 1 && totalWidth < nwThreshold) || totalWidth < 760;



        bool favVisible; bool widVisible = false;

        bool bkmVisible;



        if (_searchMode == "Favorites" || (_inFocusMode && _focusWidgetName == "Favorites"))

        {

            favVisible = true;

            bkmVisible = false;

        }

        else if (_searchMode == "Bookmarks" || (_inFocusMode && _focusWidgetName == "Bookmarks"))

        {

            favVisible = false;

            bkmVisible = true;

        }

        else

        {

            favVisible = false;

            bkmVisible = false;

            widVisible = false;

        }



        if (CalendarIslandBorder != null) CalendarIslandBorder.Visibility = Visibility.Collapsed;

        if (PnlCalendarContainer != null) PnlCalendarContainer.Visibility = Visibility.Collapsed;



        if (FavoritesIslandBorder != null) FavoritesIslandBorder.Visibility = favVisible ? Visibility.Visible : Visibility.Collapsed;

        if (BookmarksIslandBorder != null)

        {

            BookmarksIslandBorder.Visibility = bkmVisible ? Visibility.Visible : Visibility.Collapsed;

            double bkmTopGap = favVisible ? 20.0 : 12.0;
            BookmarksIslandBorder.Margin = new Thickness(0, bkmTopGap, 0, 16);
            if (PnlBookmarksContainer != null)
                PnlBookmarksContainer.Margin = new Thickness(0);

        }

        if (PnlFavoritesContainer != null) PnlFavoritesContainer.Visibility = favVisible ? Visibility.Visible : Visibility.Collapsed;

        if (PnlBookmarksContainer != null) PnlBookmarksContainer.Visibility = bkmVisible ? Visibility.Visible : Visibility.Collapsed;
        if (WidgetBoardIslandBorder != null) WidgetBoardIslandBorder.Visibility = widVisible ? Visibility.Visible : Visibility.Collapsed;
        if (PnlWidgetBoardContainer != null) { PnlWidgetBoardContainer.Visibility = widVisible ? Visibility.Visible : Visibility.Collapsed; if (widVisible) EnsureWidgetBoardPopulated(); }
        SyncEmptyStatePills(favVisible, bkmVisible);
        AnimateFavBookmarksIsland(favVisible || bkmVisible || widVisible);

        if (GridFavBookmarksIsland != null)

        {

            // Animated via AnimateFavBookmarksIsland

        }

        _homeGlass?.Invalidate();

    }



    private static readonly string[] WallpaperImageExts = { ".png", ".jpg", ".jpeg", ".bmp" };

    private static readonly string[] WallpaperVideoExts = { ".mp4" };



    public static string WallpaperFolder =>

        !string.IsNullOrWhiteSpace(SettingsService.Current.WallpaperFolderPath)

            ? SettingsService.Current.WallpaperFolderPath

            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wallpapers");



    private static bool IsWallpaperFile(string path)

    {

        string ext = Path.GetExtension(path).ToLowerInvariant();

        return WallpaperImageExts.Contains(ext) || WallpaperVideoExts.Contains(ext);

    }



    private static string GetFirstWallpaperInFolder(string folder)

    {

        try

        {

            if (!Directory.Exists(folder)) return "";

            var files = Directory.GetFiles(folder).Where(IsWallpaperFile).ToArray();

            if (files.Length == 0) return "";

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            return files[0];

        }

        catch

        {

            return "";

        }

    }



    private static string GetNextShuffledWallpaper(string folder)

    {

        try

        {

            if (!Directory.Exists(folder)) return "";

            var all = Directory.GetFiles(folder).Where(IsWallpaperFile).ToArray();

            if (all.Length == 0) return "";



            string queueFile = Path.Combine(folder, ".wallpaper_queue.txt");

            var queue = new List<string>();



            if (File.Exists(queueFile))

            {

                queue = File.ReadAllLines(queueFile)

                            .Where(f => File.Exists(f) && IsWallpaperFile(f))

                            .ToList();

            }



            if (queue.Count == 0)

            {

                queue = all.OrderBy(_ => Guid.NewGuid()).ToList();

            }



            string selected = queue[0];

            queue.RemoveAt(0);



            if (queue.Count == 0)

            {

                queue = all.OrderBy(_ => Guid.NewGuid()).ToList();

                if (queue.Count > 1 && queue[0] == selected)

                {

                    var temp = queue[0];

                    queue[0] = queue[1];

                    queue[1] = temp;

                }

            }



            File.WriteAllLines(queueFile, queue);



            return selected;

        }

        catch

        {

            var fallback = Directory.Exists(folder) ? Directory.GetFiles(folder).Where(IsWallpaperFile).ToArray() : Array.Empty<string>();

            return fallback.Length > 0 ? fallback[_rng.Next(fallback.Length)] : "";

        }

    }



    private static string ResolveWallpaperPath()
    {
        if (WallpaperResolver.UseLibrary)
        {
            string next = WallpaperResolver.ResolveNext();
            if (!string.IsNullOrEmpty(next)) return next;
        }
        return ResolveWallpaperPathLegacy();
    }

    private static string ResolveWallpaperPathLegacy()

    {

        string folder = WallpaperFolder;

        var s = SettingsService.Current;



        try

        {

            switch (s.WallpaperMode)

            {

                case "Random":

                {

                    return GetNextShuffledWallpaper(folder);

                }

                case "Custom":

                {

                    var list = s.WallpaperCustomList;

                    if (list == null || list.Count == 0) return "";



                    int nextIndex = s.WallpaperOrder == "Random"

                        ? _rng.Next(list.Count)

                        : (s.WallpaperCustomIndex + 1) % list.Count;

                    s.WallpaperCustomIndex = nextIndex;

                    SettingsService.Save();



                    return Path.Combine(folder, list[nextIndex]);

                }

                default: // Fixed

                {

                    if (!string.IsNullOrEmpty(s.WallpaperFileName))

                        return Path.Combine(folder, s.WallpaperFileName);



                    return GetFirstWallpaperInFolder(folder);

                }

            }

        }

        catch

        {

            return GetFirstWallpaperInFolder(folder);

        }

    }



    private bool _wallpaperApplyBusy = false;



    private void BtnChangeWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (_wallpaperApplyBusy)
        {
            LogService.Debug("WallpaperPerf", () => "click ignored: previous apply still running");
            return;
        }
        BtnChangeWallpaperClickCore();
    }

    public void ReloadWallpaper() => ApplyWallpaper();

    private void BtnChangeWallpaperClickCore()

    {

        if (_wallpaperApplyBusy) return;

        ApplyWallpaper();

    }



    private static bool TryGetCachedWallpaper(string path, out BitmapImage bmp, out Color avg)

    {

        bmp = null!;

        avg = default;



        if (!File.Exists(path)) return false;



        string cacheKey = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;



        lock (_wallpaperBitmapCache)

        {

            if (!_wallpaperBitmapCache.TryGetValue(cacheKey, out var cachedBmp)) return false;

            bmp = cachedBmp;

        }



        lock (_wallpaperColorCache)

        {

            _wallpaperColorCache.TryGetValue(path, out avg);

        }



        return true;

    }



    private void CrossfadeWallpaper(ImageSource? previous, ImageSource? next)

    {

        if (previous == null || next == null || ReferenceEquals(previous, next)) return;

        var crossfadeBrush = new ImageBrush(previous) { Stretch = Stretch.UniformToFill, Opacity = BgImageBrush.Opacity };
        RenderOptions.SetBitmapScalingMode(crossfadeBrush, BitmapScalingMode.HighQuality);
        var ghost = new System.Windows.Shapes.Rectangle
        {
            IsHitTestVisible = false,
            Fill = crossfadeBrush
        };
        RenderOptions.SetBitmapScalingMode(ghost, BitmapScalingMode.HighQuality);

        RootHomeGrid.Children.Insert(0, ghost);

        var anim = new DoubleAnimation(1.0, 0.0, new Duration(TimeSpan.FromMilliseconds(300)))

        {

            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }

        };

        anim.Completed += (_, _) => RootHomeGrid.Children.Remove(ghost);

        ghost.BeginAnimation(UIElement.OpacityProperty, anim);

    }



    public bool IsWallpaperReady =>
        IsLoaded && (BgImageBrush.ImageSource != null ||
                     (BgVideoElement.Visibility == Visibility.Visible && BgVideoElement.Source != null));

    private async void ApplyWallpaper()

    {

        if (_wallpaperApplyBusy) return;

        _wallpaperApplyBusy = true;



        try

        {

            string path = (SettingsService.Current.HomeLiveWallpaperEnabled &&
                           !string.IsNullOrWhiteSpace(SettingsService.Current.HomeLiveWallpaperPath) &&
                           File.Exists(SettingsService.Current.HomeLiveWallpaperPath))
                ? SettingsService.Current.HomeLiveWallpaperPath
                : ResolveWallpaperPath();

            int myToken = ++_wallpaperLoadToken;
            var perfClick = System.Diagnostics.Stopwatch.StartNew();
            double perfPauseStart = GC.GetTotalPauseDuration().TotalMilliseconds;
            int perfGen2Start = GC.CollectionCount(2);
            bool perfCached = false;



            if (string.IsNullOrEmpty(path) || !File.Exists(path))

            {

                BgVideoElement.Stop();

                BgVideoElement.Visibility = Visibility.Collapsed;

                BgVideoElement.Source = null;

                WeatherBridge.ClearTheme();

                BgImageBrush.ImageSource = null;

                ResetHomeColorsToDefault();

                return;

            }



            BgImageBrush.BeginAnimation(Brush.OpacityProperty, null);

            BgVideoElement.BeginAnimation(UIElement.OpacityProperty, null);



            string ext = Path.GetExtension(path).ToLowerInvariant();

            if (WallpaperVideoExts.Contains(ext))

            {

                BgImageBrush.ImageSource = null;

                BgVideoElement.Opacity = 1.0;

                BgVideoElement.Source = new Uri(path, UriKind.Absolute);

                BgVideoElement.Visibility = Visibility.Visible;

                BgVideoElement.Volume = 0;

                BgVideoElement.MediaEnded -= BgVideoElement_MediaEnded;
                BgVideoElement.MediaEnded += BgVideoElement_MediaEnded;

                BgVideoElement.MediaOpened -= BgVideoElement_MediaOpened_SampleColor;
                BgVideoElement.MediaOpened += BgVideoElement_MediaOpened_SampleColor;

                BgVideoElement.Position = TimeSpan.Zero;
                BgVideoElement.Play();

            }

            else

            {

                BgVideoElement.Stop();

                BgVideoElement.Visibility = Visibility.Collapsed;



                if (TryGetCachedWallpaper(path, out var cachedBmp, out var cachedAvg))

                {

                    perfCached = true;
                    

                    BgImageBrush.ImageSource = cachedBmp;

                    WeatherBridge.SetWallpaperSurface(RootHomeGrid);

                    WeatherBridge.SetWallpaper(cachedBmp);

                    ApplyAdaptiveColors(cachedAvg);

                }

                else

                {

                    var (bmp, avgColor) = await Task.Run(() => LoadWallpaperAndSample(path));



                    if (myToken != _wallpaperLoadToken)
                    {
                        long perfStaleMs = perfClick.ElapsedMilliseconds;
                        LogService.Debug("WallpaperPerf", () => "stale result dropped after " + perfStaleMs + " ms");
                        return;
                    }



                        

                    BgImageBrush.ImageSource = bmp;

                    WeatherBridge.SetWallpaperSurface(RootHomeGrid);

                    WeatherBridge.SetWallpaper(bmp);

                    ApplyAdaptiveColors(avgColor);

                }

            }



            BgImageBrush.Opacity = SettingsService.Current.BackgroundOpacity;
            long perfApplyMs = perfClick.ElapsedMilliseconds;
            bool perfWasCached = perfCached;
            double perfPauseDelta = GC.GetTotalPauseDuration().TotalMilliseconds - perfPauseStart;
            int perfGen2Delta = GC.CollectionCount(2) - perfGen2Start;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                long perfIdleMs = perfClick.ElapsedMilliseconds;
                long perfHeapMb = GC.GetTotalMemory(false) / (1024 * 1024);
                LogService.Debug("WallpaperPerf", () => "cached=" + perfWasCached + " applied=" + perfApplyMs + " ms, idle=" + perfIdleMs + " ms, gcPause=" + Math.Round(perfPauseDelta) + " ms, gen2=" + perfGen2Delta + ", managedHeap=" + perfHeapMb + " MB");
            }));

            PreloadUpcomingWallpapers();

        }

        finally

        {

            _wallpaperApplyBusy = false;

        }

    }



    private static void PreloadUpcomingWallpapers()

    {

        if (!_wallpaperPreloadGate.Wait(0)) return;



        Task.Run(() =>

        {

            try

            {

                string folder = WallpaperFolder;

                var s = SettingsService.Current;

                var upcoming = new List<string>();
                if (WallpaperResolver.UseLibrary)
                {
                    upcoming.AddRange(WallpaperResolver.PeekUpcoming(2));
                }
                else



                switch (s.WallpaperMode)

                {

                    case "Random":

                    {

                        string queueFile = Path.Combine(folder, ".wallpaper_queue.txt");

                        if (File.Exists(queueFile))

                        {

                            var lines = File.ReadAllLines(queueFile)

                                            .Where(f => File.Exists(f) && IsWallpaperFile(f))

                                            .Take(2);

                            upcoming.AddRange(lines);

                        }

                        break;

                    }

                    case "Custom":

                    {

                        var list = s.WallpaperCustomList;

                        if (list != null && list.Count > 0)

                        {

                            if (s.WallpaperOrder == "Random")

                            {

                                var randomItems = list.Where(f => File.Exists(Path.Combine(folder, f)))

                                                      .OrderBy(_ => Guid.NewGuid())

                                                      .Take(2)

                                                      .Select(f => Path.Combine(folder, f));

                                upcoming.AddRange(randomItems);

                            }

                            else

                            {

                                int idx1 = (s.WallpaperCustomIndex + 1) % list.Count;

                                int idx2 = (s.WallpaperCustomIndex + 2) % list.Count;

                                upcoming.Add(Path.Combine(folder, list[idx1]));

                                upcoming.Add(Path.Combine(folder, list[idx2]));

                            }

                        }

                        break;

                    }

                }



                foreach (var path in upcoming)

                {

                    if (!string.IsNullOrEmpty(path) && File.Exists(path))

                    {

                        string ext = Path.GetExtension(path).ToLowerInvariant();

                        if (!WallpaperVideoExts.Contains(ext))

                        {

                            LoadWallpaperAndSample(path);

                        }

                    }

                }

            }

            catch { }

            finally

            {

                _wallpaperPreloadGate.Release();

            }

        });

    }



    private static (BitmapImage bmp, Color avg) LoadWallpaperAndSample(string path)

    {

        string cacheKey = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;



        lock (_wallpaperBitmapCache)

        {

            if (_wallpaperBitmapCache.TryGetValue(cacheKey, out var cachedBmp))

            {

                Color cachedAvg;

                lock (_wallpaperColorCache)

                {

                    _wallpaperColorCache.TryGetValue(path, out cachedAvg);

                }

                return (cachedBmp, cachedAvg);

            }

        }



        var perfDecode = System.Diagnostics.Stopwatch.StartNew();
        var display = new BitmapImage();

        display.BeginInit();

        display.UriSource = new Uri(path, UriKind.Absolute);

        display.CreateOptions = BitmapCreateOptions.PreservePixelFormat;

        display.CacheOption = BitmapCacheOption.OnLoad;

        display.EndInit();

        display.Freeze();
        long perfDecodeMs = perfDecode.ElapsedMilliseconds;



        lock (_wallpaperBitmapCache)

        {

            while (_wallpaperBitmapCache.Count > 0 && (_wallpaperBitmapCache.Count >= 8 || WallpaperResolver.CacheExceeds(_wallpaperBitmapCache.Values, display)))

            {

                var oldestKey = _wallpaperBitmapCache.Keys.First();

                _wallpaperBitmapCache.Remove(oldestKey);

            }

            _wallpaperBitmapCache[cacheKey] = display;

        }



        Color avg;

        lock (_wallpaperColorCache)

        {

            if (_wallpaperColorCache.TryGetValue(path, out var cached))

            {

                avg = cached;

                return (display, avg);

            }

        }



        var sample = new BitmapImage();

        sample.BeginInit();

        sample.UriSource = new Uri(path, UriKind.Absolute);

        sample.DecodePixelWidth = 32;

        sample.CacheOption = BitmapCacheOption.OnLoad;

        sample.EndInit();

        sample.Freeze();



        avg = SampleAverageColor(sample);
        long perfColorMs = perfDecode.ElapsedMilliseconds - perfDecodeMs;
        int perfW = display.PixelWidth;
        int perfH = display.PixelHeight;
        string perfName = Path.GetFileName(path);
        LogService.Debug("WallpaperPerf", () => "decode=" + perfDecodeMs + " ms, colorSample=" + perfColorMs + " ms, " + perfW + "x" + perfH + ", " + perfName);



        lock (_wallpaperColorCache)

        {

            if (_wallpaperColorCache.Count >= 8)

            {

                var oldestColorKey = _wallpaperColorCache.Keys.First();

                _wallpaperColorCache.Remove(oldestColorKey);

            }

            _wallpaperColorCache[path] = avg;

        }



        return (display, avg);

    }



    private void BgVideoElement_MediaEnded(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (SettingsService.Current.HomeLiveWallpaperEnabled)
            {
                // Play once when the homepage tab opens, then stop cleanly on the final frame
                BgVideoElement.Pause();
                return;
            }
            BgVideoElement.Position = TimeSpan.Zero;
            BgVideoElement.Play();
        }
        catch { }
    }

    private void BgVideoElement_MediaOpened_SampleColor(object? sender, RoutedEventArgs e)

    {

        BgVideoElement.MediaOpened -= BgVideoElement_MediaOpened_SampleColor;



        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };

        timer.Tick += (s, args) =>

        {

            timer.Stop();

            try

            {

                int w = (int)BgVideoElement.NaturalVideoWidth;

                int h = (int)BgVideoElement.NaturalVideoHeight;

                if (w <= 0 || h <= 0) return;



                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);

                rtb.Render(BgVideoElement);

                rtb.Freeze();



                WeatherBridge.SetWallpaper(rtb);

                var avg = SampleAverageColor(rtb);

                ApplyAdaptiveColors(avg);

            }

            catch { }

        };

        timer.Start();

    }



    private static Color SampleAverageColor(BitmapSource bmp)

    {

        try

        {

            var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);

            int w = converted.PixelWidth;

            int h = converted.PixelHeight;

            if (w <= 0 || h <= 0) return Color.FromRgb(40, 40, 40);



            int stride = w * 4;

            var pixels = new byte[stride * h];

            converted.CopyPixels(pixels, stride, 0);



            long r = 0, g = 0, b = 0;

            int count = w * h;

            for (int i = 0; i < pixels.Length; i += 4)

            {

                b += pixels[i];

                g += pixels[i + 1];

                r += pixels[i + 2];

            }



            return Color.FromRgb((byte)(r / count), (byte)(g / count), (byte)(b / count));

        }

        catch

        {

            return Color.FromRgb(40, 40, 40);

        }

    }



    private static void RgbToHsl(Color c, out double h, out double s, out double l)

    {

        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));

        double min = Math.Min(r, Math.Min(g, b));

        l = (max + min) / 2.0;



        if (max == min)

        {

            h = 0; s = 0;

            return;

        }



        double d = max - min;

        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);



        if (max == r) h = (g - b) / d + (g < b ? 6 : 0);

        else if (max == g) h = (b - r) / d + 2;

        else h = (r - g) / d + 4;

        h *= 60;

    }



    private static Color HslToRgb(double h, double s, double l)

    {

        h = h % 360; if (h < 0) h += 360;

        double c = (1 - Math.Abs(2 * l - 1)) * s;

        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));

        double m = l - c / 2.0;

        double r, g, b;



        if (h < 60) { r = c; g = x; b = 0; }

        else if (h < 120) { r = x; g = c; b = 0; }

        else if (h < 180) { r = 0; g = c; b = x; }

        else if (h < 240) { r = 0; g = x; b = c; }

        else if (h < 300) { r = x; g = 0; b = c; }

        else { r = c; g = 0; b = x; }



        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));

    }



    private static void PublishWeatherTheme(Color avg)

    {

        RgbToHsl(avg, out double hue, out double sat, out double lum);

        bool dark = lum < 0.5;

        bool adaptive = SettingsService.Current.HomeAdaptiveColorsEnabled;



        double pillSat = Math.Min(Math.Max(sat, 0.4225), 0.6175);

        double pillLum = dark ? 0.46 : 0.68;

        Color pillHue = HslToRgb(hue, pillSat, pillLum);

        Color pill = Color.FromArgb(TintService.Apply(dark ? (byte)0x8C : (byte)0x99), pillHue.R, pillHue.G, pillHue.B);



        Color accent = adaptive

            ? HslToRgb(hue, Math.Min(Math.Max(sat, 0.35), 0.7), 0.78)

            : Color.FromRgb(0xCC, 0xCC, 0xCC);

        Color secondary = adaptive

            ? HslToRgb(hue, Math.Min(Math.Max(sat, 0.25), 0.55), 0.60)

            : Color.FromRgb(0x95, 0x95, 0x95);

        Color subtle = adaptive

            ? HslToRgb(hue, Math.Min(Math.Max(sat, 0.30), 0.55), 0.72)

            : Color.FromRgb(0xA0, 0xA0, 0xA0);



        WeatherBridge.PublishTheme(avg, pill, Colors.White, accent, secondary, subtle, dark, adaptive);

    }



    public static async Task EnsureWeatherThemeAsync()

    {

        if (WeatherBridge.HasTheme) return;

        try

        {

            string folder = WallpaperFolder;

            string path = "";

            if (WallpaperResolver.UseLibrary)
                path = WallpaperResolver.ResolveStatic();
            else if (!string.IsNullOrEmpty(SettingsService.Current.WallpaperFileName))

                path = Path.Combine(folder, SettingsService.Current.WallpaperFileName);

            if (string.IsNullOrEmpty(path) || !File.Exists(path))

                path = GetFirstWallpaperInFolder(folder);



            if (string.IsNullOrEmpty(path) || !File.Exists(path)

                || WallpaperVideoExts.Contains(Path.GetExtension(path).ToLowerInvariant()))

            {

                if (!WeatherBridge.HasTheme) WeatherBridge.ClearTheme();

                return;

            }



            var (bmp, avg) = await Task.Run(() => LoadWallpaperAndSample(path));

            if (WeatherBridge.HasTheme) return;

            WeatherBridge.SetWallpaper(bmp);

            PublishWeatherTheme(avg);

        }

        catch

        {

            if (!WeatherBridge.HasTheme) WeatherBridge.ClearTheme();

        }

    }



    private void ResetHomeColorsToDefault()

    {

        TblClock.Foreground = Brushes.White;

        TblClock.Effect = MakeOutline(Colors.White);



        var weatherColor = Color.FromRgb(0xCC, 0xCC, 0xCC);

        TblWeather.Foreground = new SolidColorBrush(weatherColor);

        TblWeather.Effect = MakeOutline(weatherColor);



        var citySubColor = Color.FromRgb(0xA0, 0xA0, 0xA0);

        TblWeatherCity.Foreground = new SolidColorBrush(citySubColor);

        TblWeatherCity.Effect = MakeOutline(citySubColor);



        var dateColor = Color.FromRgb(0xC5, 0xC5, 0xC5);

        TblCalendarDate.Foreground = new SolidColorBrush(dateColor);

        TblCalendarDate.Effect = MakeOutline(dateColor);



        var prevColor = Color.FromRgb(0x95, 0x95, 0x95);

        TblCalendarPrev.Foreground = new SolidColorBrush(prevColor);

        TblCalendarPrev.Effect = MakeOutline(prevColor);



        var nextColor = Color.FromRgb(0x8f, 0xd6, 0xa0);

        TblCalendarNext.Foreground = new SolidColorBrush(nextColor);

        TblCalendarNext.Effect = MakeOutline(nextColor);



        var mediaColor = Color.FromRgb(0xEE, 0xEE, 0xEE);

        TblMediaTitle.Foreground = new SolidColorBrush(mediaColor);

        TblMediaTitle.Effect = MakeOutline(mediaColor);



        SetHomeTextColor(Colors.White);

        TxtHomeSearch.CaretBrush = Brushes.White;

        TxtHomeSearch.Effect = MakeOutline(Colors.White);



        var searchBgBrush = CreateSearchBarBackgroundBrush(Color.FromArgb(0xD9, 0x1A, 0x1A, 0x1A));

        var searchBorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

        

        SearchBoxBorder.Background = searchBgBrush;

        SearchBoxBorder.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        PnlBatteryPill.Background = searchBgBrush;

        PnlBatteryPill.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        

        Resources["SharedSearchBgBrush"] = searchBgBrush;

        Resources["SharedSearchBorderBrush"] = searchBorderBrush;



        Color defaultPillBg = Color.FromArgb(0x40, 0x00, 0x00, 0x00);

        Brush defaultPillTextBrush = GetContrastingTextBrush(defaultPillBg);

        CmbSearchEngine.Background = new SolidColorBrush(defaultPillBg);

        CmbSearchEngine.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        CmbSearchEngine.Foreground = defaultPillTextBrush;

        ApplySearchModeVisual();



        ApplyThemedButton(BtnToggleFavorites, defaultPillBg);

        ApplyThemedButton(BtnToggleBookmarks, defaultPillBg);

        ApplyThemedButton(BtnMediaPrev, defaultPillBg);

        ApplyThemedButton(BtnMediaPlayPause, defaultPillBg);

        ApplyThemedButton(BtnMediaNext, defaultPillBg);

        ApplyThemedButton(BtnMediaMute, defaultPillBg);

        ApplyThemedButton(BtnMediaAudioOnly, defaultPillBg);

        Resources["HomeAccentBrush"] = new SolidColorBrush(defaultPillBg);

        Resources["HomeTileFadeBrush"] = CreateTileFadeBrush(defaultPillBg);

        _lastPillBg = defaultPillBg;



        ApplySettingsButtonColor(defaultPillBg);

    }



    private void SetHomeTextColor(Color color)

    {

        TxtHomeSearch.Foreground = new SolidColorBrush(color);

        Resources["HomeTextBrush"] = new SolidColorBrush(color);

    }



    private void ApplySettingsButtonColor(Color bg)

    {

        Brush text = GetContrastingTextBrush(bg);

        BtnHomeSettingsBg.Background = new SolidColorBrush(bg);

        BtnHomeSettingsBg.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        BtnHomeSettingsBg.BorderThickness = new Thickness(1);

        BtnHomeSettingsIcon.Foreground = text;

    }



    // Picks pure white or pure black against a given background color, based on that

    // color's own luminance — independent of wallpaper brightness, so the pill's text

    // always contrasts with the pill itself rather than with the wallpaper.

    private static Brush GetContrastingTextBrush(Color bg)

    {

        RgbToHsl(bg, out _, out _, out double lum);

        return lum > 0.55 ? Brushes.Black : Brushes.White;

    }



    public static Brush CreateSearchBarBackgroundBrush(Color mainColor)

    {

        double luminance = (0.299 * mainColor.R + 0.587 * mainColor.G + 0.114 * mainColor.B) / 255.0;

        int shift = luminance > 0.5 ? -34 : 34;

        Color secondary = Color.FromArgb(

            mainColor.A,

            (byte)Math.Clamp(mainColor.R + shift, 0, 255),

            (byte)Math.Clamp(mainColor.G + shift, 0, 255),

            (byte)Math.Clamp(mainColor.B + shift, 0, 255));



        return new LinearGradientBrush

        {

            StartPoint = new Point(0, 0),

            EndPoint = new Point(1, 1),

            GradientStops = new GradientStopCollection

            {

                new GradientStop(mainColor, 0.0),

                new GradientStop(mainColor, 0.68),

                new GradientStop(secondary, 1.0),

            }

        };

    }



    private static Brush CreateFadingBorderBrush(Color c)

    {

        return new SolidColorBrush(Color.FromArgb(0x26, c.R, c.G, c.B));

    }



    private static Brush CreateTileFadeBrush(Color accent)

    {

        return new RadialGradientBrush

        {

            Center = new Point(0.5, 0.5),

            GradientOrigin = new Point(0.5, 0.5),

            RadiusX = 0.75,

            RadiusY = 0.75,

            GradientStops = new GradientStopCollection

            {

                new GradientStop(Color.FromArgb(0x99, 0x00, 0x00, 0x00), 0.0),

                new GradientStop(Color.FromArgb(0x40, accent.R, accent.G, accent.B), 0.55),

                new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 1.0),

            }

        };

    }



    // Shared themed-pill application: same accent color, contrast text, fading border —

    // used for every button on the homepage so they all re-tint together.

    private static void ApplyThemedButton(Button b, Color bg)

    {

        Brush text = GetContrastingTextBrush(bg);

        b.Background = new SolidColorBrush(bg);

        b.Foreground = text;

        b.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        b.BorderThickness = new Thickness(2);

    }



    public void RefreshAdaptiveTint()

    {

        if (_lastAdaptiveAvgColor.HasValue)

            ApplyAdaptiveColors(_lastAdaptiveAvgColor.Value);

    }



    private void ApplyAdaptiveColors(Color avg)

    {

        _lastAdaptiveAvgColor = avg;

        _homeGlass.Invalidate();

        PublishWeatherTheme(avg);

        RgbToHsl(avg, out double hue, out double sat, out double lum);

        if (IsVisible) PublishWeatherTheme(avg);

        bool darkWallpaperForContrast = lum < 0.5;

        Color searchTextColor = darkWallpaperForContrast ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A);

        Color searchPlaceholderColor = darkWallpaperForContrast ? Color.FromRgb(0xBB, 0xBB, 0xBB) : Color.FromRgb(0x55, 0x55, 0x55);

        _lastSearchTextColor = searchTextColor;



        SetHomeTextColor(searchTextColor);

        TxtHomeSearch.CaretBrush = new SolidColorBrush(searchTextColor);

        TxtHomeSearch.Effect = MakeOutline(searchTextColor);

        TxtHomeSearchPlaceholder.Foreground = new SolidColorBrush(searchPlaceholderColor);



        // Colorful pill: hue/saturation taken from the wallpaper's dominant color, lightness

        // tuned for a dark or light wallpaper so the pill still sits legibly on the search bar.

        double pillSat = Math.Min(Math.Max(sat, 0.4225), 0.6175);

        double pillLum = darkWallpaperForContrast ? 0.46 : 0.68;

        Color pillHueColor = HslToRgb(hue, Math.Min(pillSat * 1.495, 1.0), pillLum);

        byte pillAlpha = TintService.Apply(darkWallpaperForContrast ? (byte)0x8C : (byte)0x99);

        Color pillBg = Color.FromArgb(pillAlpha, pillHueColor.R, pillHueColor.G, pillHueColor.B);

        Brush pillTextBrush = GetContrastingTextBrush(pillBg);

        CmbSearchEngine.Background = new SolidColorBrush(pillBg);

        CmbSearchEngine.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        CmbSearchEngine.Foreground = pillTextBrush;

        ApplySearchModeVisual();



        ApplyThemedButton(BtnToggleFavorites, pillBg);

        ApplyThemedButton(BtnToggleBookmarks, pillBg);

        ApplyThemedButton(BtnMediaPrev, pillBg);

        ApplyThemedButton(BtnMediaPlayPause, pillBg);

        ApplyThemedButton(BtnMediaNext, pillBg);

        ApplyThemedButton(BtnMediaMute, pillBg);

        ApplyThemedButton(BtnMediaAudioOnly, pillBg);

        Resources["HomeAccentBrush"] = new SolidColorBrush(pillBg);

        Resources["HomeTileFadeBrush"] = CreateTileFadeBrush(pillBg);

        _lastPillBg = pillBg;



        if (!SettingsService.Current.HomeAdaptiveColorsEnabled)

        {

            ResetHomeColorsToDefault();

            return;

        }



        bool darkWallpaper = darkWallpaperForContrast;



        Color baseColor = darkWallpaper ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A);

        Color accentPrimary = HslToRgb(hue, Math.Min(Math.Max(sat, 0.35), 0.7), darkWallpaper ? 0.78 : 0.30);

        Color accentSecondary = HslToRgb(hue, Math.Min(Math.Max(sat, 0.25), 0.55), darkWallpaper ? 0.60 : 0.42);

        Color accentSubtle = HslToRgb(hue, Math.Min(Math.Max(sat, 0.30), 0.55), darkWallpaper ? 0.72 : 0.35);



        TblClock.Foreground = new SolidColorBrush(baseColor);

        TblClock.Effect = MakeOutline(baseColor);



        TblWeather.Foreground = new SolidColorBrush(accentPrimary);

        TblWeather.Effect = MakeOutline(accentPrimary);



        TblWeatherCity.Foreground = new SolidColorBrush(accentSubtle);

        TblWeatherCity.Effect = MakeOutline(accentSubtle);



        TblCalendarDate.Foreground = new SolidColorBrush(accentSubtle);

        TblCalendarDate.Effect = MakeOutline(accentSubtle);



        TblCalendarPrev.Foreground = new SolidColorBrush(accentSubtle);

        TblCalendarPrev.Effect = MakeOutline(accentSubtle);



        TblCalendarNext.Foreground = new SolidColorBrush(accentSecondary);

        TblCalendarNext.Effect = MakeOutline(accentSecondary);



        TblMediaTitle.Foreground = new SolidColorBrush(baseColor);

        TblMediaTitle.Effect = MakeOutline(baseColor);



        LogService.Write("HOME", $"adaptive dark={darkWallpaper} avg={avg} base={baseColor} primary={accentPrimary} secondary={accentSecondary} subtle={accentSubtle}");
        byte bgAlpha = TintService.Apply(0xD9);

        Color searchBg = darkWallpaper ? Color.FromArgb(bgAlpha, 0x1A, 0x1A, 0x1A) : Color.FromArgb(bgAlpha, 0xFF, 0xFF, 0xFF);

        

        var searchBgBrush = CreateSearchBarBackgroundBrush(searchBg);

        var searchBorderBrush = new SolidColorBrush(Color.FromArgb(0x55, accentPrimary.R, accentPrimary.G, accentPrimary.B));

        

        SearchBoxBorder.Background = searchBgBrush;

        SearchBoxBorder.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        PnlBatteryPill.Background = searchBgBrush;

        PnlBatteryPill.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        

        Resources["SharedSearchBgBrush"] = searchBgBrush;

        Resources["SharedSearchBorderBrush"] = searchBorderBrush;



        ApplySettingsButtonColor(pillBg);

    }



    private void RefreshSearchEngineList()

    {

        var engines = new List<SearchEngineEntry>(SettingsService.BuiltInSearchEngines);

        var currentUrl = SettingsService.Current.SearchEngineUrl;

        var match = engines.FirstOrDefault(x => x.Url == currentUrl);



        if (match == null && !string.IsNullOrWhiteSpace(currentUrl))

        {

            // User set a custom URL in SettingsWindow — surface it here too instead of

            // silently snapping back to a built-in engine.

            match = new SearchEngineEntry { Name = "Custom\u2026", Url = currentUrl, BuiltIn = false };

            engines.Add(match);

        }



        CmbSearchEngine.SelectionChanged -= CmbSearchEngine_SelectionChanged;

        CmbSearchEngine.ItemsSource = engines;

        CmbSearchEngine.SelectedItem = match ?? engines.FirstOrDefault();

        CmbSearchEngine.SelectionChanged += CmbSearchEngine_SelectionChanged;

    }



    private void CmbSearchEngine_SelectionChanged(object sender, SelectionChangedEventArgs e)

    {

        if (CmbSearchEngine.SelectedItem is SearchEngineEntry engine)

        {

            SettingsService.Current.SearchEngine = engine.Name;

            SettingsService.Current.SearchEngineUrl = engine.Url;

            SettingsService.Save();

        }

    }



    private void HomePageView_Loaded_RefreshOnReturn(object sender, RoutedEventArgs e) => RefreshSearchEngineList();



    private void HomePageView_Unloaded(object sender, RoutedEventArgs e)

    {

        _clockTimer?.Stop();

        _clockTimer = null;

        _inactivityTimer?.Stop();

        _inactivityTimer = null;

        MediaBridge.GradientUpdated -= DrawHomeVisualizer;

        WeatherBridge.Updated -= RefreshWeather;

        MediaBridge.Updated -= RefreshMedia;

        CalendarBridge.Updated -= RefreshCalendar;

        DownloadsBridge.Updated -= RefreshDownloads;

        BookmarkService.OnUpdated -= RefreshBookmarks;

    }



    private DispatcherTimer? _battPillFlashTimer;

    private bool             _battPillFlashOn = false;

    private const int        BattPillRedThreshold = 20;



    private static Color BattPillColorFor(int percent)

    {

        Color Lerp(Color a, Color b, double t)

        {

            t = Math.Clamp(t, 0, 1);

            return Color.FromRgb(

                (byte)(a.R + (b.R - a.R) * t),

                (byte)(a.G + (b.G - a.G) * t),

                (byte)(a.B + (b.B - a.B) * t));

        }

        var green  = Color.FromRgb(0x34, 0xd3, 0x99);

        var yellow = Color.FromRgb(0xf5, 0xc9, 0x4c);

        var red    = Color.FromRgb(0xf0, 0x5a, 0x5a);

        if (percent >= 50) return Lerp(yellow, green, (percent - 50) / 50.0);

        return Lerp(red, yellow, percent / 50.0);

    }



    private void RefreshBattery()

    {

        Dispatcher.Invoke(() =>

        {

            bool show = SettingsService.Current.HomeShowBatteryWidget && BatteryBridge.HasBattery;

            PnlBatteryPill.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

            if (!show)

            {

                _battPillFlashTimer?.Stop();

                _battPillFlashTimer = null;

                return;

            }



            int percent = Math.Clamp(BatteryBridge.Percent, 0, 100);

            string icon = BatteryBridge.IsCharging ? "\u26A1" : "\U0001F50B";

            TxtBatteryPill.Text = $"{icon} {percent}%";



            double trackW = Math.Max(20, (PnlBatteryPill.ActualWidth > 0 ? PnlBatteryPill.ActualWidth : 84) - 16);

            var color = BattPillColorFor(percent);

            BatteryPillFill.Width      = trackW * (percent / 100.0);

            BatteryPillFill.Background = new SolidColorBrush(color);

            if (BatteryPillDot != null)
            {
                BatteryPillDot.Background = new SolidColorBrush(color);
                BatteryPillDot.Visibility = Visibility.Visible;
            }



            if (percent <= BattPillRedThreshold && !BatteryBridge.IsCharging)

            {

                if (_battPillFlashTimer == null)

                {

                    _battPillFlashOn = false;

                    _battPillFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };

                    _battPillFlashTimer.Tick += (s, e) =>

                    {

                        _battPillFlashOn = !_battPillFlashOn;

                        BatteryPillFill.Opacity = _battPillFlashOn ? 0.35 : 1.0;

                    };

                    _battPillFlashTimer.Start();

                }

            }

            else

            {

                _battPillFlashTimer?.Stop();

                _battPillFlashTimer = null;

                BatteryPillFill.Opacity = 1.0;

            }

        });

    }



    private void PnlBatteryPill_Click(object sender, MouseButtonEventArgs e)

    {

        BatteryBridge.Refresh();



        var mainWin = Window.GetWindow(this) as MainWindow;

        if (mainWin == null) return;



        try

        {

            var method = typeof(MainWindow).GetMethod("OpenBatteryMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

            method?.Invoke(mainWin, null);

        }

        catch { }

    }



    private static string FormatBattTime(TimeSpan t) =>

        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{t.Minutes}m";



    private void RefreshDownloads()

    {

        Dispatcher.Invoke(() =>

        {

            var active = DownloadsBridge.ActiveDownloads;

            PnlDownloads.Visibility = (SettingsService.Current.HomeShowDownloadsWidget && active.Count > 0) ? Visibility.Visible : Visibility.Collapsed;

            IcnDownloads.ItemsSource = null;

            IcnDownloads.ItemsSource = active;

        });

    }



    private DispatcherTimer? _vpnAdBlockTimer;

    private long _vpnAdBlockLastBytes;

    private DateTime _vpnAdBlockLastSampleUtc;



    private void InitVpnAdBlockWidget()

    {

        VpnRelayService.StateChanged += (state, msg) => Dispatcher.BeginInvoke(RefreshVpnAdBlockWidget);



        _vpnAdBlockLastBytes = VpnRelayService.TotalBytes;

        _vpnAdBlockLastSampleUtc = DateTime.UtcNow;



        _vpnAdBlockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        _vpnAdBlockTimer.Tick += (s, e) => RefreshVpnAdBlockWidget();

        _vpnAdBlockTimer.Start();



        RefreshVpnAdBlockWidget();

    }



    private void RefreshVpnAdBlockWidget()

    {

        var show = SettingsService.Current.HomeShowVpnAdBlockWidget;

        PnlVpnAdBlock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        if (!show) return;



        var state = VpnRelayService.State;

        var connected = state == VpnRelayState.Connected;



        TblVpnAdBlockStatus.Text = state switch

        {

            VpnRelayState.Connected  => "VPN connected",

            VpnRelayState.Connecting => "VPN connecting...",

            VpnRelayState.Fallback   => "VPN fallback (direct)",

            VpnRelayState.Blocked    => "VPN blocked",

            _                        => "VPN off"

        };



        var country = VpnRelayService.ActiveProfile?.Country;

        TblVpnAdBlockCountry.Text = string.IsNullOrEmpty(country) ? "" : $"Server country: {country}";

        TblVpnAdBlockCountry.Visibility = (connected && !string.IsNullOrEmpty(country)) ? Visibility.Visible : Visibility.Collapsed;



        var now = DateTime.UtcNow;

        var nowBytes = VpnRelayService.TotalBytes;

        var elapsed = (now - _vpnAdBlockLastSampleUtc).TotalSeconds;



        if (connected && elapsed > 0.5)

        {

            var deltaBytes = nowBytes - _vpnAdBlockLastBytes;

            var bps = deltaBytes / elapsed;

            TblVpnAdBlockSpeed.Text = $"{FormatSpeed(bps)}";

            TblVpnAdBlockSpeed.Visibility = Visibility.Visible;

        }

        else

        {

            TblVpnAdBlockSpeed.Visibility = Visibility.Collapsed;

        }



        _vpnAdBlockLastBytes = nowBytes;

        _vpnAdBlockLastSampleUtc = now;

    }



    private static string FormatSpeed(double bytesPerSecond)

    {

        var bits = bytesPerSecond * 8.0;

        if (bits >= 1_000_000) return $"{bits / 1_000_000:0.0} Mbps";

        if (bits >= 1_000) return $"{bits / 1_000:0} Kbps";

        return $"{bits:0} bps";

    }



    public void RefreshBookmarks()

    {

        Dispatcher.Invoke(() =>

        {

            var all = BookmarkService.Items.AsEnumerable();

            if (_inFocusMode && _focusWidgetName == "Bookmarks")

            {

                string filterText = (TxtHomeSearch.Text ?? "").Trim();

                if (!string.IsNullOrEmpty(filterText))

                {

                    all = all.Where(b => b.Title.Contains(filterText, StringComparison.OrdinalIgnoreCase) ||

                                         b.Url.Contains(filterText, StringComparison.OrdinalIgnoreCase));

                }

                string selectedCat = CmbCategoryFilter.SelectedItem as string ?? "All Categories";

                if (selectedCat == "Recent")

                {

                    all = all.OrderByDescending(b => b.DateAdded);

                }

                else if (selectedCat == "Older")

                {

                    all = all.OrderBy(b => b.DateAdded);

                }

            }



            if (!_inFocusMode && _searchMode == "Bookmarks")

            {

                string modeFilter = (TxtHomeSearch.Text ?? "").Trim();

                if (modeFilter.Length > 0)

                {

                    all = all.Where(b => b.Title.Contains(modeFilter, StringComparison.OrdinalIgnoreCase) ||

                                         b.Url.Contains(modeFilter, StringComparison.OrdinalIgnoreCase));

                }

            }



            var list = all.ToList();

            bool focusBookmarks = _inFocusMode && _focusWidgetName == "Bookmarks";

            ApplyScrollCap();

            if (focusBookmarks)

            {

                BtnToggleBookmarks.Visibility = Visibility.Visible;

                TxtToggleBookmarks.Text = _bookmarksExpanded ? GetShowLessLabel() : GetShowMoreLabel();

            }

            else

            {

                BtnToggleBookmarks.Visibility = Visibility.Collapsed;

            }



            var displayList = list;

            string groupingMode = SettingsService.Current.HomeBookmarkGrouping;

            bool oldestFirst = _inFocusMode && _focusWidgetName == "Bookmarks" && (CmbCategoryFilter.SelectedItem as string) == "Older";

            List<BookmarkItem> ordered;

            if (groupingMode == "Single")

            {

                foreach (var b in displayList) b.GroupKey = "All bookmarks";

                ordered = (oldestFirst

                    ? displayList.OrderBy(b => b.DateAdded)

                    : displayList.OrderByDescending(b => b.DateAdded)).ToList();

            }

            else if (groupingMode == "RecentOlder")

            {

                ordered = BuildRecentOlder(displayList, oldestFirst);

            }

            else

            {

                var domainCounts = BookmarkService.Items

                    .GroupBy(b => DomainOf(b.Url))

                    .ToDictionary(g => g.Key, g => g.Count());

                foreach (var b in displayList)

                {

                    string domain = DomainOf(b.Url);

                    b.GroupKey = domainCounts.TryGetValue(domain, out int domainCount) && domainCount > 1 ? domain : "Other";

                }



                ordered = displayList

                    .GroupBy(b => b.GroupKey)

                    .OrderBy(g => g.Key == "Other" ? 1 : 0)

                    .ThenByDescending(g => g.Count())

                    .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)

                    .SelectMany(g => g)

                    .ToList();

            }



            _bookmarksFallback = !_inFocusMode && ComputeBookmarksFallback(ordered, groupingMode);

            ApplyScrollCap();

            if (_bookmarksFallback)

            {

                BtnToggleBookmarks.Visibility = Visibility.Visible;

                TxtToggleBookmarks.Text = _bookmarksExpanded ? GetShowLessLabel() : GetShowMoreLabel();

            }



            string bookmarksSig = groupingMode + "\u0003" + SettingsService.Current.HomeGroupStyle + "\u0003" + string.Join("\u0001", ordered.Select(b => b.GroupKey + "\u0002" + b.Name + "\u0002" + b.Url + "\u0002" + b.IconPath));

            bool rowsMode = !_inFocusMode && !_bookmarksFallback;

            bookmarksSig = (rowsMode ? "R" : "G") + "\u0003" + string.Join(",", ordered.Select(b => b.OpenCount)) + "\u0003" + bookmarksSig;

            if (bookmarksSig == _bookmarksSig && IcnBookmarks.ItemsSource != null)

            {

                UpdateBookmarksDrawer();

                return;

            }

            _bookmarksSig = bookmarksSig;



            var bookmarksView = new CollectionViewSource { Source = ordered }.View;

            bookmarksView.GroupDescriptions.Clear();

            bookmarksView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(BookmarkItem.GroupKey)));

            _bookmarksFullView = bookmarksView;

            if (rowsMode)

            {

                SetRowsPanel(IcnBookmarks, true);

                GroupState.SetIsFolder(IcnBookmarks, false);

                IcnBookmarks.ItemsSource = new CollectionViewSource

                {

                    Source = ordered

                        .OrderByDescending(b => b.OpenCount)

                        .ThenByDescending(b => b.LastOpened)

                        .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)

                        .Take(RowsPanel.MaxColumns * HomeRowLimits.MaxTotalRows)

                        .ToList()

                }.View;

            }

            else if (!_inFocusMode && FolderFor(IcnBookmarks))

            {

                IcnBookmarks.ItemsSource = null;

            }

            else

            {

                SetRowsPanel(IcnBookmarks, false);

                GroupState.SetIsFolder(IcnBookmarks, FolderFor(IcnBookmarks));

                IcnBookmarks.ItemsSource = bookmarksView;

            }

            UpdateBookmarksDrawer();

            bool hasBkm = (_inFocusMode && _focusWidgetName == "Bookmarks") || _searchMode == "Bookmarks";

            PnlBookmarksContainer.Visibility = hasBkm ? Visibility.Visible : Visibility.Collapsed;

            _lastBkmFilteredEmpty = ordered.Count == 0;

            UpdateFavBookmarksIslandVisibility();
            RefreshActiveNonDefaultTheme();

        });

    }



    private static List<BookmarkItem> BuildRecentOlder(List<BookmarkItem> items, bool oldestFirst)

    {

        var allDates = BookmarkService.Items.Select(b => b.DateAdded).ToList();

        if (allDates.Count == 0) return items;

        DateTime newest = allDates.Max();

        DateTime oldest = allDates.Min();

        DateTime cutoff = oldest + TimeSpan.FromTicks((newest - oldest).Ticks / 2);

        string newerTitle = NewerGroupTitle(newest - cutoff);

        foreach (var b in items) b.GroupKey = b.DateAdded >= cutoff ? newerTitle : "Older";

        var newer = items.Where(b => b.DateAdded >= cutoff);

        var older = items.Where(b => b.DateAdded < cutoff);

        var result = oldestFirst

            ? newer.OrderBy(b => b.DateAdded).Concat(older.OrderBy(b => b.DateAdded))

            : newer.OrderByDescending(b => b.DateAdded).Concat(older.OrderByDescending(b => b.DateAdded));

        return result.ToList();

    }



    private static string NewerGroupTitle(TimeSpan span)

    {

        double days = Math.Max(span.TotalDays, 0);

        double value;

        string unit;

        if (days < 14) { value = days; unit = "day"; }

        else if (days <= 56) { value = days / 7; unit = "week"; }

        else if (days <= 24 * 30.4375) { value = days / 30.4375; unit = "month"; }

        else if (days <= 20 * 365.25) { value = days / 365.25; unit = "year"; }

        else if (days <= 100 * 365.25) { value = days / 3652.5; unit = "decade"; }

        else { value = days / 36525; unit = "millennium"; }

        int n = Math.Max(1, (int)Math.Round(value, MidpointRounding.AwayFromZero));

        if (n == 1) return "Newer (last " + unit + ")";

        string plural = unit == "millennium" ? "millennia" : unit + "s";

        return "Newer (last " + n + " " + plural + ")";

    }



    private static string GroupKeyOf(GroupItem group)

    {

        return (group.Content as CollectionViewGroup)?.Name?.ToString() ?? "";

    }



    private ItemsControl? OwnerItemsControl(DependencyObject? node)

    {

        while (node != null)

        {

            if (node is ItemsControl ic && (ic == IcnColumns || ic == IcnBookmarks)) return ic;

            node = VisualTreeHelper.GetParent(node);

        }

        return null;

    }



    private void GroupItem_Loaded(object sender, RoutedEventArgs e)

    {

        if (sender is not GroupItem group) return;

        var owner = OwnerItemsControl(group);

        if (owner == null) return;

        GroupState.SetIsFolder(group, FolderFor(owner));

        if (!FullFor(owner) && IsGroupCollapsed(owner, GroupKeyOf(group)))

            ApplyGroupVisual(group, true);

    }



    private bool IsGroupCollapsed(ItemsControl owner, string key)

    {

        if (FolderFor(owner)) return !(owner == IcnColumns ? _openFavoriteGroups : _openBookmarkGroups).Contains(key);

        return (owner == IcnColumns ? _collapsedFavoriteGroups : _collapsedBookmarkGroups).Contains(key);

    }



    private void SetGroupCollapsed(ItemsControl owner, string key, bool collapse)

    {

        if (FolderFor(owner))

        {

            var open = owner == IcnColumns ? _openFavoriteGroups : _openBookmarkGroups;

            if (collapse) open.Remove(key); else open.Add(key);

            return;

        }

        var collapsedSet = owner == IcnColumns ? _collapsedFavoriteGroups : _collapsedBookmarkGroups;

        if (collapse) collapsedSet.Add(key); else collapsedSet.Remove(key);

    }



    private static DoubleAnimation GroupHeightAnimation(double to)

    {

        return new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(300)))

        {

            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }

        };

    }



    private static bool FullStyle => SettingsService.Current.HomeGroupStyle == "Full";



    private static bool FolderStyle => SettingsService.Current.HomeGroupStyle == "Folder";



    private bool FallbackActive(ItemsControl? owner)

    {

        if (_inFocusMode || owner == null) return false;

        return owner == IcnColumns ? _favoritesFallback : _bookmarksFallback;

    }



    private bool FolderFor(ItemsControl? owner) => FallbackActive(owner) || FolderStyle;



    private bool FullFor(ItemsControl? owner) => !FallbackActive(owner) && FullStyle;



    private ICollectionView? _favoritesFullView;

    private ICollectionView? _bookmarksFullView;

    private bool _favoritesFallback;

    private bool _bookmarksFallback;

    private readonly FolderCardHost _favoriteCards = new();

    private readonly FolderSheetHost _centerSheet = new() { HasWallpaperBlur = false };

    private readonly FolderCardHost _bookmarkCards = new();

    private DispatcherTimer? _fallbackTimer;



    private double HomeButtonGap()

    {

        if (PnlVpnAdBlock.Visibility == Visibility.Visible && PnlVpnAdBlock.ActualWidth > 0 && BtnChangeWallpaper.ActualWidth > 0)

        {

            double vpnRight = PnlVpnAdBlock.TranslatePoint(new Point(PnlVpnAdBlock.ActualWidth, 0), GridHomeLayout).X;

            double wallpaperLeft = BtnChangeWallpaper.TranslatePoint(new Point(0, 0), GridHomeLayout).X;

            double measured = wallpaperLeft - vpnRight;

            if (measured > 0) return measured;

        }

        return PnlVpnAdBlock.Margin.Right;

    }



    private double HomeBottomBoundary()

    {

        double layoutHeight = GridHomeLayout.ActualHeight;

        if (layoutHeight <= 0 || !GridHomeLayout.IsLoaded) return layoutHeight;

        if (BtnChangeWallpaper.Parent is not FrameworkElement bottomRow || !bottomRow.IsLoaded || bottomRow.ActualHeight <= 0) return layoutHeight;

        double rowTop = bottomRow.TranslatePoint(new Point(0, 0), GridHomeLayout).Y;

        return Math.Clamp(rowTop - 2 * HomeButtonGap(), 0, layoutHeight);

    }



    private void UpdateSearchAreaMaxHeight()

    {

        double layoutHeight = GridHomeLayout.ActualHeight;

        if (layoutHeight <= 0)

        {

            PnlSearchArea.MaxHeight = double.PositiveInfinity;

            return;

        }

        double totalWidth = RootHomeGrid.ActualWidth > 0 ? RootHomeGrid.ActualWidth : ActualWidth;

        int nwMode = SettingsService.Current.NarrowWindowMode;

        int nwThreshold = Math.Max(400, SettingsService.Current.NarrowWindowThresholdPx);

        bool isNarrow = nwMode == 2 || (nwMode == 1 && totalWidth < nwThreshold) || totalWidth < 760;



        var margin = PnlSearchArea.Margin;

        double targetTop = isNarrow ? 4 : margin.Top;

        if (Math.Abs(margin.Bottom) > 0.5 || (isNarrow && Math.Abs(margin.Top - targetTop) > 0.5))

        {

            PnlSearchArea.Margin = new Thickness(margin.Left, targetTop, margin.Right, 0);

            ScheduleStackRestSize();

        }

        PnlSearchArea.MaxHeight = double.PositiveInfinity;

        double searchRowH = GridSearchRow.ActualHeight > 0 ? GridSearchRow.ActualHeight : 108.0;
        double bottomBoundary = HomeBottomBoundary();
        if (bottomBoundary <= 0 || bottomBoundary > layoutHeight) bottomBoundary = layoutHeight - 60.0;

        double spaceBelow = Math.Max(200.0, bottomBoundary - (PnlSearchArea.Margin.Top + searchRowH) - 16.0);
        double islandOverhead = 70.0;
        double favBtnOverhead = (BtnToggleFavorites?.Visibility == Visibility.Visible) ? 48.0 : 0.0;
        double bmBtnOverhead = (BtnToggleBookmarks?.Visibility == Visibility.Visible) ? 48.0 : 0.0;
        double availFavH = Math.Max(200.0, spaceBelow - islandOverhead - favBtnOverhead);
        double availBmH = Math.Max(200.0, spaceBelow - islandOverhead - bmBtnOverhead);

        if (ScvFavorites != null) ScvFavorites.MaxHeight = Math.Min(750.0, availFavH);
        if (ScvBookmarks != null) ScvBookmarks.MaxHeight = Math.Min(750.0, availBmH);
        if (ScvWidgetBoard != null) ScvWidgetBoard.MaxHeight = Math.Min(560.0, spaceBelow - 40.0);

    }



    private void DumpHomeLayout()

    {

        var sb = new System.Text.StringBuilder();

        void Add(string name, FrameworkElement? e)

        {

            if (e == null)

            {

                sb.AppendLine(name + ": null");

                return;

            }

            sb.AppendLine(name + ": " + e.ActualWidth.ToString("0") + "x" + e.ActualHeight.ToString("0") + " vis=" + e.Visibility + " opacity=" + e.Opacity.ToString("0.00") + " margin=" + e.Margin + " maxH=" + e.MaxHeight + " align=" + e.HorizontalAlignment + "/" + e.VerticalAlignment);

        }



        var rows = ResolvedRows();

        sb.AppendLine("page=" + ActualWidth.ToString("0") + "x" + ActualHeight.ToString("0") + " focus=" + _inFocusMode + " mode=" + _searchMode + " favFallback=" + _favoritesFallback + " bmFallback=" + _bookmarksFallback);

        sb.AppendLine("rows=" + rows.Favorites + "+" + rows.Bookmarks + " columns=" + RowsPanel.ColumnsFor(CenterPanelWidth()) + " centerWidth=" + CenterPanelWidth().ToString("0") + " ceiling=" + HomeRowLimits.Ceiling(ActualHeight));

        sb.AppendLine("favorites=" + SettingsService.Current.PinnedUrls.Count + " bookmarks=" + BookmarkService.Items.Count);

        double stackBottom = HomeStack.Visibility == Visibility.Visible ? HomeStack.TranslatePoint(new Point(0, HomeStack.ActualHeight), GridHomeLayout).Y : 0;

        sb.AppendLine("boundary=" + HomeBottomBoundary().ToString("0") + " gap=" + HomeButtonGap().ToString("0") + " layoutHeight=" + GridHomeLayout.ActualHeight.ToString("0") + " searchAreaBottom=" + PnlSearchArea.TranslatePoint(new Point(0, PnlSearchArea.ActualHeight), GridHomeLayout).Y.ToString("0") + " islandBottom=" + GridFavBookmarksIsland.TranslatePoint(new Point(0, GridFavBookmarksIsland.ActualHeight), GridHomeLayout).Y.ToString("0") + " stackBottom=" + stackBottom.ToString("0"));

        Add("GridHomeLayout", GridHomeLayout);

        Add("PnlClockWeather", PnlClockWeather);

        Add("ClockWeatherIslandBorder", ClockWeatherIslandBorder);

        sb.AppendLine($"columns: Col0={ColClockWeather.ActualWidth:0} (def={ColClockWeather.Width}) Col1={ColSearchArea.ActualWidth:0} Col2={ColRightBalance.ActualWidth:0} (def={ColRightBalance.Width})");

        Add("PnlSearchArea", PnlSearchArea);

        Add("SearchBoxBorder", SearchBoxBorder);

        Add("GridFavBookmarksIsland", GridFavBookmarksIsland);

        Add("FavoritesIslandBorder", FavoritesIslandBorder);

        Add("BookmarksIslandBorder", BookmarksIslandBorder);

        Add("PnlFavoritesContainer", PnlFavoritesContainer);

        Add("ScvFavorites", ScvFavorites);

        Add("IcnColumns", IcnColumns);

        Add("PnlBookmarksContainer", PnlBookmarksContainer);

        Add("ScvBookmarks", ScvBookmarks);

        Add("IcnBookmarks", IcnBookmarks);

        Add("HomeStack", HomeStack);

        sb.AppendLine("stackExpanded=" + HomeStack.IsExpanded + " overlayOpen=" + HomeStack.IsOverlayOpen);

        sb.AppendLine("favoritesDrawer " + (_favoritesDrawer?.DebugInfo() ?? "null"));

        sb.AppendLine("bookmarksDrawer " + (_bookmarksDrawer?.DebugInfo() ?? "null"));

        sb.AppendLine("glass " + _homeGlass.DebugInfo());

        void FindFolders(DependencyObject folderNode)

        {

            if (folderNode is OpenFolderView openFolder) sb.AppendLine("openFolder " + openFolder.DebugInfo());

            int folderChildCount = VisualTreeHelper.GetChildrenCount(folderNode);

            for (int folderChildIndex = 0; folderChildIndex < folderChildCount; folderChildIndex++) FindFolders(VisualTreeHelper.GetChild(folderNode, folderChildIndex));

        }

        FindFolders(HomeStack);

        sb.AppendLine("centerSheet open=" + _centerSheet.IsOpen + " " + ((_centerSheet.Content as OpenFolderView)?.DebugInfo() ?? "none"));  

        if (HomeStack.IsOverlayOpen)    

        {

            Add("overlayHost", HomeStack.OverlayContent);

            Add("overlayContent", HomeStack.OverlayContent.Content as FrameworkElement);

        }

        DescribePanel(sb, "IcnColumns panel", IcnColumns);

        DescribePanel(sb, "IcnBookmarks panel", IcnBookmarks);

        int treeBudget = 60;

        DescribeTree(sb, "tree ", ScvBookmarks, 0, ref treeBudget);

        string dump = sb.ToString();

        try

        {

            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "horizon_layout_dump.txt"), dump);

        }

        catch (Exception)

        {

        }

        for (int attempt = 0; attempt < 8; attempt++)

        {

            try

            {

                Clipboard.SetDataObject(dump, true);

                return;

            }

            catch (System.Runtime.InteropServices.COMException)

            {

                Thread.Sleep(40);

            }

        }

    }



    private static void DescribePanel(System.Text.StringBuilder sb, string name, DependencyObject root)

    {

        var panel = FindFirstPanel(root);

        if (panel == null)

        {

            sb.AppendLine(name + ": none");

            return;

        }

        int visible = 0;

        foreach (UIElement child in panel.Children)

        {

            if (child.Visibility == Visibility.Visible) visible++;

        }

        sb.AppendLine(name + ": " + panel.GetType().Name + " " + panel.ActualWidth.ToString("0") + "x" + panel.ActualHeight.ToString("0") + " children=" + panel.Children.Count + " visibleChildren=" + visible);

    }



    private static void DescribeTree(System.Text.StringBuilder sb, string name, DependencyObject node, int depth, ref int budget)

    {

        if (budget <= 0 || depth > 14) return;

        if (node is FrameworkElement fe && (fe is PuzzlePanel || fe is RowsPanel || fe is AutoGridPanel || fe is ScrollViewer || fe is GroupItem || fe is ItemsPresenter))

        {

            budget--;

            string extra = "";

            if (fe is Panel panel)

            {

                extra = " itemsHost=" + panel.IsItemsHost + " children=" + panel.Children.Count;

                if (panel.Children.Count > 0) extra += " firstChildDesired=" + panel.Children[0].DesiredSize.Width.ToString("0") + "x" + panel.Children[0].DesiredSize.Height.ToString("0");

            }

            if (fe is AutoGridPanel grid) extra += " mode=" + grid.Mode;

            if (fe is PuzzlePanel puzzle) extra += puzzle.DebugUniform();

            sb.AppendLine(name + new string('.', depth) + fe.GetType().Name + " actual=" + fe.ActualWidth.ToString("0") + "x" + fe.ActualHeight.ToString("0") + " desired=" + fe.DesiredSize.Width.ToString("0") + "x" + fe.DesiredSize.Height.ToString("0") + " maxH=" + fe.MaxHeight + extra);

        }

        int count = VisualTreeHelper.GetChildrenCount(node);

        for (int i = 0; i < count; i++) DescribeTree(sb, name, VisualTreeHelper.GetChild(node, i), depth + 1, ref budget);

    }



    private static Panel? FindFirstPanel(DependencyObject node)

    {

        int count = VisualTreeHelper.GetChildrenCount(node);

        for (int i = 0; i < count; i++)

        {

            var child = VisualTreeHelper.GetChild(node, i);

            if (child is Panel panel && panel.IsItemsHost) return panel;

            var found = FindFirstPanel(child);

            if (found != null) return found;

        }

        return null;

    }



    private (int Favorites, int Bookmarks) ResolvedRows()

    {

        double height = ActualHeight > 0 ? ActualHeight : SystemParameters.WorkArea.Height;

        bool onlyBm = _searchMode == "Bookmarks" || (PnlBookmarksContainer?.Visibility == Visibility.Visible && PnlFavoritesContainer?.Visibility != Visibility.Visible);

        bool onlyFav = _searchMode == "Favorites" || (PnlFavoritesContainer?.Visibility == Visibility.Visible && PnlBookmarksContainer?.Visibility != Visibility.Visible);



        int ceiling = HomeRowLimits.Ceiling(height);

        int favSetting = Math.Max(2, SettingsService.Current.HomeFavoriteRows);

        int bmSetting = Math.Max(2, SettingsService.Current.HomeBookmarkRows);



        if (onlyBm)

            return (1, Math.Clamp(bmSetting, 1, Math.Max(2, ceiling)));

        if (onlyFav)

            return (Math.Clamp(favSetting, 1, Math.Max(2, ceiling)), 1);



        return HomeRowLimits.Resolve(favSetting, bmSetting, height);

    }



    private double CenterPanelWidth()

    {

        double width = Grid.GetColumnSpan(PnlSearchArea) > 1 ? GridHomeLayout.ActualWidth : ColSearchArea.ActualWidth;

        width -= PnlSearchArea.Margin.Left + PnlSearchArea.Margin.Right;

        if (!double.IsInfinity(PnlSearchArea.MaxWidth)) width = Math.Min(width, PnlSearchArea.MaxWidth);

        return width > 0 ? width : RowsPanel.MaxColumns * RowsPanel.CellWidth;

    }



    private int RowCapacity(int rows)

    {

        return RowsPanel.ColumnsFor(CenterPanelWidth()) * rows;

    }



    private bool ComputeFavoritesFallback(List<PinItem> items)

    {

        var folders = items

            .GroupBy(p => p.Category ?? "")

            .Select(g => (g.Count(), g.Sum(p => (long)p.OpenCount), true))

            .ToList();

        int capacity = RowCapacity(ResolvedRows().Favorites);

        return FolderFallback.ShouldUse(items.Count, capacity, SettingsService.Current.HomeFolderThreshold, folders);

    }



    private bool ComputeBookmarksFallback(List<BookmarkItem> items, string groupingMode)

    {

        int capacity = RowCapacity(ResolvedRows().Bookmarks);

        if (groupingMode != "Domain")

            return FolderFallback.ShouldUse(items.Count, capacity, 0, Array.Empty<(int Items, long Opens, bool Eligible)>());

        var folders = items

            .GroupBy(b => b.GroupKey)

            .Select(g => (g.Count(), g.Sum(b => (long)b.OpenCount), g.Key != "Other"))

            .ToList();

        return FolderFallback.ShouldUse(items.Count, capacity, SettingsService.Current.HomeFolderThreshold, folders);

    }



    private void ScheduleFallbackCheck()

    {

        if (_inFocusMode) return;

        _fallbackTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

        _fallbackTimer.Tick -= FallbackTimer_Tick;

        _fallbackTimer.Tick += FallbackTimer_Tick;

        _fallbackTimer.Stop();

        _fallbackTimer.Start();

    }



    private void FallbackTimer_Tick(object? sender, EventArgs e)

    {

        _fallbackTimer?.Stop();

        RefreshFavorites();

        RefreshBookmarks();

    }



    private static void ApplyFallbackBudget(ScrollViewer host, bool fallback, double budget)

    {

        if (!fallback)

        {

            PuzzlePanel.SetViewportBudget(host, 0);

            host.MaxHeight = double.PositiveInfinity;

            return;

        }

        PuzzlePanel.SetViewportBudget(host, budget);    

        PuzzlePanel.Resnap(host);

    }



    private double BookmarksBudget(int rows) => rows * HomeRowLimits.RowHeight;



    private void SetRowsPanel(ItemsControl control, bool rows)

    {

        var template = (ItemsPanelTemplate)FindResource(rows ? "RowsItemsPanel" : "BlockItemsPanel");

        if (!ReferenceEquals(control.ItemsPanel, template)) control.ItemsPanel = template;

    }



    private void ApplyRowLimits()

    {

        var (favoriteRows, bookmarkRows) = ResolvedRows();

        RowsPanel.SetMaxRows(IcnColumns, favoriteRows);

        RowsPanel.SetMaxRows(IcnBookmarks, bookmarkRows);

    }



    private void ApplyScrollCap()

    {

        if (_inFocusMode || ScvFavorites == null || ScvBookmarks == null) return;

        ApplyRowLimits();

        var (favoriteRows, bookmarkRows) = ResolvedRows();



        double searchBoxH = SearchBoxBorder.ActualHeight > 0 ? SearchBoxBorder.ActualHeight : 58.0;

        double modeSwitchH = _searchRowCompact == true ? 42.0 : 0.0;

        double areaMaxH = double.IsInfinity(PnlSearchArea.MaxHeight) ? 950.0 : PnlSearchArea.MaxHeight;

        double layoutH = GridHomeLayout.ActualHeight > 0 ? GridHomeLayout.ActualHeight : (RootHomeGrid.ActualHeight > 0 ? RootHomeGrid.ActualHeight : ActualHeight);

        double boundary = HomeBottomBoundary();

        if (boundary <= 0 || boundary > layoutH) boundary = layoutH - 60.0;

        double islandTopInLayout = PnlSearchArea.Margin.Top + searchBoxH + modeSwitchH + 16.0;

        double safeBottomBudget = Math.Max(480.0, boundary - islandTopInLayout - 16.0);



        bool favVisible = PnlFavoritesContainer.Visibility == Visibility.Visible;

        bool bmVisible = PnlBookmarksContainer.Visibility == Visibility.Visible;

        bool hasToggleBtn = (favVisible && BtnToggleFavorites?.Visibility == Visibility.Visible) ||

                            (bmVisible && BtnToggleBookmarks?.Visibility == Visibility.Visible) ||

                            _favoritesExpanded || _bookmarksExpanded;

        double toggleBtnReserve = hasToggleBtn ? 48.0 : 0.0;

        double availableForCards = Math.Max(450.0, Math.Min(areaMaxH - searchBoxH - modeSwitchH - 24.0, safeBottomBudget) - toggleBtnReserve);









        double favDesired = Math.Max(HomeRowLimits.RowHeight, favoriteRows * HomeRowLimits.RowHeight);

        double bmDesired  = Math.Max(HomeRowLimits.RowHeight, bookmarkRows * HomeRowLimits.RowHeight);



        double favBudget;

        double bmBudget;



        if (favVisible && bmVisible)

        {

            double totalDesired = favDesired + bmDesired;

            if (totalDesired > availableForCards && !double.IsInfinity(availableForCards))

            {

                double minFloor = Math.Min(65.0, availableForCards * 0.35);

                double ratio = favDesired / totalDesired;

                favBudget = Math.Clamp(availableForCards * ratio, minFloor, availableForCards - minFloor);

                bmBudget = Math.Max(minFloor, availableForCards - favBudget);

            }

            else

            {

                favBudget = favDesired;

                bmBudget = bmDesired;

            }

        }

        else if (favVisible)

        {

            favBudget = availableForCards;

            bmBudget = 0;

        }

        else if (bmVisible)

        {

            favBudget = 0;

            bmBudget = availableForCards;

        }

        else

        {

            favBudget = 0;

            bmBudget = 0;

        }



        ApplyFallbackBudget(ScvFavorites, _favoritesFallback, favBudget);

        ApplyFallbackBudget(ScvBookmarks, _bookmarksFallback, bmBudget);

        if (_favoritesFallback && ReferenceEquals(ScvFavorites.Content, _favoriteCards))

        {

            ScvFavorites.MaxHeight = Math.Min(availableForCards, _favoriteCards.SnapHeight(Math.Max(1, favBudget), true));

        }

        if (_bookmarksFallback && ReferenceEquals(ScvBookmarks.Content, _bookmarkCards))

        {

            ScvBookmarks.MaxHeight = Math.Min(availableForCards, _bookmarkCards.SnapHeight(Math.Max(1, bmBudget), true)); if (ScvWidgetBoard != null) ScvWidgetBoard.MaxHeight = availableForCards;

        }

        UpdateSearchAreaMaxHeight();

    }



    private GroupCollapseMode? CollapseModeFromSetting(ItemsControl? owner)

    {

        if (FallbackActive(owner)) return GroupCollapseMode.Folder;

        return SettingsService.Current.HomeGroupStyle switch

        {

            "FirstRow" => GroupCollapseMode.FirstRow,

            "Stack" => GroupCollapseMode.Stack,

            "Mini" => GroupCollapseMode.Mini,

            "Folder" => GroupCollapseMode.Folder,

            _ => null

        };

    }



    private static AutoGridPanel? FindAutoGrid(DependencyObject node)

    {

        if (node is AutoGridPanel panel) return panel;

        int count = VisualTreeHelper.GetChildrenCount(node);

        for (int i = 0; i < count; i++)

        {

            var found = FindAutoGrid(VisualTreeHelper.GetChild(node, i));

            if (found != null) return found;

        }

        return null;

    }



    private void ApplyGroupVisual(GroupItem group, bool collapsed)

    {

        GroupState.SetIsCollapsed(group, collapsed);

        if (group.Template?.FindName("GroupItemsClip", group) is not Border clip) return;

        var mode = collapsed ? CollapseModeFromSetting(OwnerItemsControl(group)) : null;

        var panel = FindAutoGrid(clip);

        if (panel != null) panel.Mode = mode ?? GroupCollapseMode.Full;

        clip.Visibility = collapsed && mode == null ? Visibility.Collapsed : Visibility.Visible;

    }



    private void AnimateGroup(GroupItem group, bool collapse)

    {

        if (group.Template?.FindName("GroupItemsClip", group) is not Border clip || clip.Child is not FrameworkElement content)

        {

            ApplyGroupVisual(group, collapse);

            return;

        }



        void Finish()

        {

            clip.BeginAnimation(FrameworkElement.HeightProperty, null);

            clip.ClearValue(FrameworkElement.HeightProperty);

            _animatingGroups.Remove(group);

        }



        var panel = FindAutoGrid(content);



        if (collapse)

        {

            var mode = CollapseModeFromSetting(OwnerItemsControl(group));

            double from = clip.ActualHeight;

            double to = mode != null && panel != null ? panel.HeightFor(mode.Value) : 0;

            if (from < 1 || to >= from - 1)

            {

                ApplyGroupVisual(group, true);

                return;

            }

            _animatingGroups.Add(group);

            clip.Height = from;

            var anim = GroupHeightAnimation(to);

            anim.Completed += (_, _) =>

            {

                ApplyGroupVisual(group, true);

                Finish();

            };

            clip.BeginAnimation(FrameworkElement.HeightProperty, anim);

        }

        else

        {

            _animatingGroups.Add(group);

            double from = clip.Visibility == Visibility.Visible ? clip.ActualHeight : 0;

            clip.Height = from;

            ApplyGroupVisual(group, false);

            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            double target = content.DesiredSize.Height;

            if (target <= from + 1)

            {

                Finish();

                return;

            }

            var anim = GroupHeightAnimation(target);

            anim.Completed += (_, _) => Finish();

            clip.BeginAnimation(FrameworkElement.HeightProperty, anim);

        }

    }



    private void GroupHeader_Click(object sender, MouseButtonEventArgs e)

    {

        if (_inEditMode || sender is not DependencyObject header || FullFor(OwnerItemsControl(header))) return;

        e.Handled = ToggleGroupFrom(header);

    }



    private void FolderCard_Click(object sender, MouseButtonEventArgs e)

    {

        if (_inEditMode || sender is not DependencyObject card) return;

        var cardOwner = OwnerItemsControl(card);

        if (!FolderFor(cardOwner)) return;

        var folderPanel = FindFirstOf<AutoGridPanel>(card);

        if (folderPanel == null || folderPanel.Mode != GroupCollapseMode.Folder) return;

        bool isClusterHit = !folderPanel.ClusterRect.IsEmpty && folderPanel.ClusterRect.Contains(e.GetPosition(folderPanel));

        bool isCardBodyHit = folderPanel.ClusterRect.IsEmpty && e.OriginalSource is DependencyObject orig && (ReferenceEquals(orig, card) || ReferenceEquals(orig, folderPanel) || orig is Border || orig is TextBlock);

        if (!isClusterHit && !isCardBodyHit) return;

        DependencyObject? node = card;

        GroupItem? groupItem = null;

        while (node != null && groupItem == null)

        {

            groupItem = node as GroupItem;

            node = VisualTreeHelper.GetParent(node);

        }

        if (groupItem?.Content is not CollectionViewGroup source) return;

        bool favorites = cardOwner == IcnColumns;

        var drawerItems = new List<DrawerItem>();

        foreach (var entry in source.Items)

        {

            if (entry is PinItem pin)

                drawerItems.Add(new DrawerItem { Name = pin.Name, Emoji = pin.IconEmoji, IconProvider = string.IsNullOrEmpty(pin.IconEmoji) ? () => DrawerIconOf(pin) : null, Source = pin });

            else if (entry is BookmarkItem bookmark)

                drawerItems.Add(new DrawerItem { Name = bookmark.Name, IconProvider = () => DrawerIconOf(bookmark.AsPin), Source = bookmark });

        }

        if (drawerItems.Count == 0) return;

        string groupName = source.Name as string ?? "";

        var drawerGroup = new DrawerGroup { Name = string.IsNullOrWhiteSpace(groupName) ? (favorites ? "General" : "Bookmarks") : groupName, Items = drawerItems };

        e.Handled = true;

        if (StackAvailable)

        {

            DrawerFolder_Requested(drawerGroup, new Rect(0, 0, HomeStack.ActualWidth, HomeStack.ActualHeight));

        }

        else

        {

            Point host = _centerSheet.TranslatePoint(new Point(0, 0), GridFavBookmarksIsland);

            Rect bounds = new Rect(0, 0, 120, 120);

            if (card is FrameworkElement fe)

            {

                try { bounds = fe.TransformToAncestor(GridFavBookmarksIsland).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight)); }

                catch { }

            }

            var view = new OpenFolderView(drawerGroup);

            view.CloseRequested += () => _centerSheet.Close();

            view.ItemActivated += item =>

            {

                _centerSheet.Close();

                DrawerItem_Activated(item);

            };

            _centerSheet.Open(view, new Rect(bounds.X - host.X, bounds.Y - host.Y, bounds.Width, bounds.Height));

        }

        

    }



    private bool ToggleGroupFrom(DependencyObject origin)

    {

        DependencyObject? node = origin;

        GroupItem? group = null;

        while (node != null && group == null)

        {

            group = node as GroupItem;

            node = VisualTreeHelper.GetParent(node);

        }

        if (group == null) return false;

        var owner = OwnerItemsControl(group);

        if (owner == null) return false;

        if (_animatingGroups.Contains(group)) return true;

        string key = GroupKeyOf(group);

        bool collapse = !IsGroupCollapsed(owner, key);

        SetGroupCollapsed(owner, key, collapse);

        AnimateGroup(group, collapse);

        return true;

    }



    private static string DomainOf(string url)

    {

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return "Other";

        string host = uri.Host.ToLowerInvariant();

        return host.StartsWith("www.") ? host.Substring(4) : host;

    }



    public void RefreshFavorites()

    {

        Dispatcher.Invoke(() =>

        {

            var all = SettingsService.Current.PinnedUrls.AsEnumerable();

            if (_inFocusMode && _focusWidgetName == "Favorites")

            {

                string filterText = (TxtHomeSearch.Text ?? "").Trim();

                if (!string.IsNullOrEmpty(filterText))

                {

                    all = all.Where(p => p.Name.Contains(filterText, StringComparison.OrdinalIgnoreCase) ||

                                         p.Url.Contains(filterText, StringComparison.OrdinalIgnoreCase));

                }

                string selectedCat = CmbCategoryFilter.SelectedItem as string ?? "All Categories";

                if (selectedCat != "All Categories")

                {

                    all = all.Where(p => (string.IsNullOrWhiteSpace(p.Category) ? "General" : p.Category) == selectedCat);

                }

            }



            if (!_inFocusMode && _searchMode == "Favorites")

            {

                string modeFilter = (TxtHomeSearch.Text ?? "").Trim();

                if (modeFilter.Length > 0)

                {

                    all = all.Where(p => p.Name.Contains(modeFilter, StringComparison.OrdinalIgnoreCase) ||

                                         p.Url.Contains(modeFilter, StringComparison.OrdinalIgnoreCase));

                }

            }



            var list = all.ToList();

            _favoritesFallback = !_inFocusMode && ComputeFavoritesFallback(list);

            ApplyScrollCap();

            if (_favoritesFallback || (_inFocusMode && _focusWidgetName == "Favorites"))

            {

                BtnToggleFavorites.Visibility = Visibility.Visible;

                TxtToggleFavorites.Text = _favoritesExpanded ? GetShowLessLabel() : GetShowMoreLabel();

            }

            else

            {

                BtnToggleFavorites.Visibility = Visibility.Collapsed;

            }



            var displayList = list;

            string favoritesSig = SettingsService.Current.HomeGroupStyle + "\u0003" + string.Join("\u0001", displayList.Select(p => p.Name + "\u0002" + p.Url + "\u0002" + p.Category + "\u0002" + p.IconPath + "\u0002" + p.IconEmoji));

            bool rowsMode = !_inFocusMode && !_favoritesFallback;

            favoritesSig = (rowsMode ? "R" : "G") + "\u0003" + string.Join(",", displayList.Select(p => p.OpenCount)) + "\u0003" + favoritesSig;

            if (favoritesSig == _favoritesSig && IcnColumns.ItemsSource != null) return;

            _favoritesSig = favoritesSig;

            var view = new CollectionViewSource { Source = displayList }.View;

            view.SortDescriptions.Clear();

            view.SortDescriptions.Add(new SortDescription(nameof(PinItem.Category), ListSortDirection.Ascending));

            view.SortDescriptions.Add(new SortDescription(nameof(PinItem.Name), ListSortDirection.Ascending));

            view.GroupDescriptions.Clear();

            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PinItem.Category)));

            _favoritesFullView = view;

            if (rowsMode)

            {

                SetRowsPanel(IcnColumns, true);

                GroupState.SetIsFolder(IcnColumns, false);

                IcnColumns.ItemsSource = new CollectionViewSource

                {

                    Source = displayList

                        .OrderByDescending(p => p.OpenCount)

                        .ThenByDescending(p => p.LastOpened)

                        .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)

                        .Take(RowsPanel.MaxColumns * HomeRowLimits.MaxTotalRows)

                        .ToList()

                }.View;

            }

            else if (!_inFocusMode && FolderFor(IcnColumns))

            {

                IcnColumns.ItemsSource = null;

            }

            else

            {

                SetRowsPanel(IcnColumns, false);

                GroupState.SetIsFolder(IcnColumns, FolderFor(IcnColumns));

                IcnColumns.ItemsSource = view;

            }

            UpdateFavoritesDrawer();

            bool hasFav = (_inFocusMode && _focusWidgetName == "Favorites") || _searchMode == "Favorites";

            PnlFavoritesContainer.Visibility = hasFav ? Visibility.Visible : Visibility.Collapsed;

            _lastFavFilteredEmpty = displayList.Count == 0;

            UpdateFavBookmarksIslandVisibility();
            RefreshActiveNonDefaultTheme();

        });

    }



    private void RefreshMedia()

    {

        Dispatcher.Invoke(() =>

        {

            PnlMedia.Visibility = (SettingsService.Current.HomeShowMediaWidget && MediaBridge.HasMedia) ? Visibility.Visible : Visibility.Collapsed;

            TblMediaTitle.Text = string.IsNullOrEmpty(MediaBridge.Title) ? "Nothing playing" : MediaBridge.Title;

            TblMediaArtist.Text = MediaBridge.Artist;

            TblMediaArtist.Visibility = string.IsNullOrWhiteSpace(MediaBridge.Artist) ? Visibility.Collapsed : Visibility.Visible;

            BtnMediaPlayPause.Content = MediaBridge.IsPlaying ? "\u23F8" : "\u25B6";

            BtnMediaMute.Content = MediaBridge.IsMuted ? "\U0001F507" : "\U0001F50A";

            BtnMediaAudioOnly.Visibility = MediaBridge.HasVideo ? Visibility.Visible : Visibility.Collapsed;

            BtnMediaAudioOnly.Content = MediaBridge.IsAudioOnly ? "\U0001F5BC" : "\U0001F3A7";

            BtnMediaAudioOnly.ToolTip = MediaBridge.IsAudioOnly ? "Show video" : "Audio only";



            HomeVizCanvas.Visibility = HomeVisualizerAllowed() ? Visibility.Visible : Visibility.Collapsed;
            if (!string.IsNullOrEmpty(_activeTheme) && _activeTheme != "Default")
                UpdateThemeParityLiveState(_activeTheme);

        });

    }



    private static bool HomeVisualizerAllowed()

    {

        if (!SettingsService.Current.HomeVisualizerEnabled) return false;

        if (!MediaBridge.IsPlaying) return false;



        switch (SettingsService.Current.HomeVisualizerScope)

        {

            case "MediaTabOnly":

                return MediaBridge.IsAudioOnly;

            case "SelectedWebsites":

                return SettingsService.Current.HomeVisualizerWebsites.Any(host =>

                    !string.IsNullOrWhiteSpace(host) &&

                    MediaBridge.SourceHost.IndexOf(host, StringComparison.OrdinalIgnoreCase) >= 0);

            default:

                return true; // "Everywhere"

        }

    }



    private RadialGradientBrush MakeVizBrush(Point corner)

    {

        var b = new RadialGradientBrush { Center = corner, GradientOrigin = corner, RadiusX = 1.0, RadiusY = 1.0 };

        b.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));

        b.GradientStops.Add(new GradientStop(Colors.Transparent, 0.5));

        b.GradientStops.Add(new GradientStop(Colors.Transparent, 0.75));

        b.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));

        return b;

    }



    private void InitVizBrushes()

    {

        if (_vizBrushTL != null) return;

        _vizBrushTL = MakeVizBrush(new Point(0, 0));

        _vizBrushBL = MakeVizBrush(new Point(0, 1));

        _vizBrushTR = MakeVizBrush(new Point(1, 0));

        _vizBrushBR = MakeVizBrush(new Point(1, 1));

        VizCornerTL.Fill = _vizBrushTL;

        VizCornerBL.Fill = _vizBrushBL;

        VizCornerTR.Fill = _vizBrushTR;

        VizCornerBR.Fill = _vizBrushBR;

        VizCornerTL.RenderTransform = new ScaleTransform(1.0, 1.0);

        VizCornerTR.RenderTransform = new ScaleTransform(1.0, 1.0);

        VizCornerBL.RenderTransform = new ScaleTransform(1.0, 1.0);

        VizCornerBR.RenderTransform = new ScaleTransform(1.0, 1.0);

        HomeVizCanvas.SizeChanged += (_, _) => SizeVizArcs();

        HomeVizCanvas.IsVisibleChanged += (_, e) => SetVizPulse((bool)e.NewValue);

        SizeVizArcs();

    }



    private void SizeVizArcs()

    {

        double w = HomeVizCanvas.ActualWidth;

        double h = HomeVizCanvas.ActualHeight;

        if (w <= 0 || h <= 0) return;



        double s = Math.Min(420.0, Math.Min(w, h) * 0.35);

        foreach (var r in new[] { VizCornerTL, VizCornerTR, VizCornerBL, VizCornerBR })

        {

            r.Width = s;

            r.Height = s;

        }

        LogService.Debug("viz", () => $"Arcs sized size={s:F0} canvas={w:F0}x{h:F0}");

    }



    private void SetVizPulse(bool on)

    {

        if (on == _vizPulseRunning) return;

        _vizPulseRunning = on;



        var corners = new (FrameworkElement El, double Seconds, double Phase)[]

        {

            (VizCornerTL, 2.4, 0.0),

            (VizCornerTR, 3.0, 0.8),

            (VizCornerBL, 3.6, 1.6),

            (VizCornerBR, 2.8, 2.2)

        };



        foreach (var c in corners)

        {

            if (c.El.RenderTransform is not ScaleTransform st) continue;



            if (!on)

            {

                st.BeginAnimation(ScaleTransform.ScaleXProperty, null);

                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);

                c.El.BeginAnimation(UIElement.OpacityProperty, null);

                continue;

            }



            var duration = new Duration(TimeSpan.FromSeconds(c.Seconds));

            var begin = TimeSpan.FromSeconds(-c.Phase);

            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };



            DoubleAnimation Breathe(double from, double to) => new DoubleAnimation(from, to, duration)

            {

                AutoReverse = true,

                RepeatBehavior = RepeatBehavior.Forever,

                EasingFunction = ease,

                BeginTime = begin

            };



            st.BeginAnimation(ScaleTransform.ScaleXProperty, Breathe(0.92, 1.06));

            st.BeginAnimation(ScaleTransform.ScaleYProperty, Breathe(0.92, 1.06));

            c.El.BeginAnimation(UIElement.OpacityProperty, Breathe(0.75, 1.0));

        }



        LogService.Debug("viz", () => $"Pulse {(on ? "started" : "stopped")}");

    }



    private void DrawHomeVisualizer()

    {

        if (!HomeVisualizerAllowed())

        {

            HomeVizCanvas.Visibility = Visibility.Collapsed;

            _homeVizFade = 0.0;

            return;

        }



        HomeVizCanvas.Visibility = Visibility.Visible;

        _homeVizFade = Math.Min(1.0, _homeVizFade + 0.04);



        Color c0 = MediaBridge.GradientC0;

        Color c1 = MediaBridge.GradientC1;

        Color c2 = MediaBridge.GradientC2;

        double mid = Math.Max(0.15, Math.Min(0.85, MediaBridge.GradientMidOffset));

        byte a0 = (byte)(255 * _homeVizFade);

        byte a1 = (byte)(150 * _homeVizFade);



        UpdateVizBrush(_vizBrushTL, c0, c1, c2, mid, a0, a1);

        UpdateVizBrush(_vizBrushBL, c0, c1, c2, mid, a0, a1);

        UpdateVizBrush(_vizBrushTR, c0, c1, c2, mid, a0, a1);

        UpdateVizBrush(_vizBrushBR, c0, c1, c2, mid, a0, a1);

    }



    private static void UpdateVizBrush(RadialGradientBrush? brush, Color c0, Color c1, Color c2, double mid, byte a0, byte a1)

    {

        if (brush == null) return;

        brush.GradientStops[0].Color  = Color.FromArgb(a0, c0.R, c0.G, c0.B);

        brush.GradientStops[1].Color  = Color.FromArgb(a1, c1.R, c1.G, c1.B);

        brush.GradientStops[1].Offset = mid;

        brush.GradientStops[2].Offset = mid + (1.0 - mid) * 0.5;

        brush.GradientStops[2].Color  = Color.FromArgb((byte)(a1 * 0.35), (byte)((c1.R + c2.R) / 2), (byte)((c1.G + c2.G) / 2), (byte)((c1.B + c2.B) / 2));

        brush.GradientStops[3].Color  = Color.FromArgb(0, c2.R, c2.G, c2.B);

    }



    private void BtnMediaPlayPause_Click(object sender, RoutedEventArgs e) => MediaBridge.SendCommand("PLAYPAUSE");

    private void BtnMediaPrev_Click(object sender, RoutedEventArgs e) => MediaBridge.SendCommand("PREV");

    private void BtnMediaNext_Click(object sender, RoutedEventArgs e) => MediaBridge.SendCommand("NEXT");

    private void BtnMediaMute_Click(object sender, RoutedEventArgs e) => MediaBridge.SendCommand("MUTE");

    private void BtnMediaAudioOnly_Click(object sender, RoutedEventArgs e) => MediaBridge.SendCommand("AUDIOONLY");

    private void TblMediaTitle_Click(object sender, MouseButtonEventArgs e) => MediaBridge.SendCommand("RETURNTAB");



    private double _mediaMarqueeTextWidth = -1;

    private double _mediaMarqueeContainerWidth = -1;



    private void TblMediaTitle_SizeChanged(object sender, SizeChangedEventArgs e)

    {

        UpdateMediaTitleMarquee();

    }



    private void UpdateMediaTitleMarquee()

    {

        double textWidth = Horizon.Stealth.Controls.MarqueeText.Measure(TblMediaTitle);

        double containerWidth = MediaTitleClip.MaxWidth;



        if (!Horizon.Stealth.Controls.MarqueeText.IsNeeded(textWidth, containerWidth))

        {

            _mediaMarqueeTextWidth = -1;

            _mediaMarqueeContainerWidth = -1;

            Horizon.Stealth.Controls.MarqueeText.Reset(MediaTitleTT);

            return;

        }



        if (textWidth == _mediaMarqueeTextWidth && containerWidth == _mediaMarqueeContainerWidth) return;



        _mediaMarqueeTextWidth = textWidth;

        _mediaMarqueeContainerWidth = containerWidth;

        Horizon.Stealth.Controls.MarqueeText.Start(MediaTitleTT, textWidth, containerWidth);

    }



    private void WidgetClockWeather_Click(object sender, MouseButtonEventArgs e)

    {

        var mainWin = Window.GetWindow(this) as MainWindow;

        if (mainWin == null) return;



        // If the user clicked directly on the weather text or city text, open the weather detail popup

        if ((e.OriginalSource is TextBlock tb && (tb == TblWeather || tb == TblWeatherCity)) || 

            (e.OriginalSource is FrameworkElement fe && fe.Tag?.ToString() == "WeatherOverlay"))

        {

            try

            {

                var method = typeof(MainWindow).GetMethod("OpenWeatherDetailPopup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                method?.Invoke(mainWin, null);

            }

            catch { }

        }

        else

        {

            // Otherwise, open the clock mode menu

            try

            {

                var method = typeof(MainWindow).GetMethod("OpenClockModeMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                method?.Invoke(mainWin, null);

            }

            catch { }

        }

        e.Handled = true;

    }



    private void WidgetVpnAdBlock_Click(object sender, MouseButtonEventArgs e)

    {

        var win = new Horizon.Stealth.Views.VpnControlCenterWindow { Owner = Window.GetWindow(this) };

        win.Show();

        e.Handled = true;

    }



    private void WidgetCalendar_Click(object sender, MouseButtonEventArgs e)

    {

        var mainWin = Window.GetWindow(this) as MainWindow;

        if (mainWin != null)

        {

            try

            {

                var method = typeof(MainWindow).GetMethod("OpenCalendarWindow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                method?.Invoke(mainWin, null);

            }

            catch { }

        }

        e.Handled = true;

    }



    private void WidgetMedia_Click(object sender, MouseButtonEventArgs e)

    {

        MediaBridge.SendCommand("RETURNTAB");

        e.Handled = true;

    }



    private void UpdateClock()

    {

        TblClock.Text = DateTime.Now.ToString("HH:mm");

        UpdateThemeClocks();

    }



    private void RefreshCalendar()

    {

        Dispatcher.Invoke(() =>

        {

            TblCalendarDate.Text = DateTime.Now.ToString("dddd, d MMMM yyyy");



            var prev = CalendarBridge.GetPreviousEvent();

            TblCalendarPrev.Visibility = prev != null ? Visibility.Visible : Visibility.Collapsed;

            if (prev != null) TblCalendarPrev.Text = $"Last: {prev.Title} ({prev.Start:HH:mm})";



            var next = CalendarBridge.GetNextEvent();

            TblCalendarNext.Visibility = next != null ? Visibility.Visible : Visibility.Collapsed;

            if (next != null) TblCalendarNext.Text = $"Next: {next.Title} ({next.Start:HH:mm})";

        });

    }



    private void RefreshWeather()

    {

        Dispatcher.Invoke(() =>

        {

            TblWeather.Text = WeatherBridge.WeatherText;

            TblWeatherCity.Text = WeatherBridge.City;

        });

    }



    private const double MobileModeMinGap = 24;



    private void TxtHomeSearch_TextChanged(object sender, TextChangedEventArgs e)

    {

        string text = TxtHomeSearch.Text ?? "";

        TxtHomeSearchPlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!_inFocusMode && _searchMode == "Favorites") RefreshFavorites();

        else if (!_inFocusMode && _searchMode == "Bookmarks") RefreshBookmarks();

        if (_inFocusMode)

        {

            if (_focusWidgetName == "Favorites") RefreshFavorites();

            else if (_focusWidgetName == "Bookmarks") RefreshBookmarks();

        }

    }



    private void TxtHomeSearch_KeyDown(object sender, KeyEventArgs e)

    {

        if (e.Key == Key.Escape && _inFocusMode)

        {

            ExitWidgetFocusMode();

            e.Handled = true;

            return;

        }



        if (e.Key != Key.Enter) return;



        if (_inFocusMode)

        {

            if (_focusWidgetName == "Favorites")

            {

                var first = IcnColumns.Items.Cast<object>().FirstOrDefault() as PinItem;

                if (first != null && !string.IsNullOrWhiteSpace(first.Url))

                    NavigateRequested?.Invoke(first.Url);

            }

            else if (_focusWidgetName == "Bookmarks")

            {

                var first = IcnBookmarks.Items.Cast<object>().FirstOrDefault() as BookmarkItem;

                if (first != null && !string.IsNullOrWhiteSpace(first.Url))

                    NavigateRequested?.Invoke(first.Url);

            }

            e.Handled = true;

            return;

        }



        if (_searchMode != "Search")

        {

            if (!string.IsNullOrWhiteSpace(TxtHomeSearch.Text)) OpenFirstModeMatch();

            e.Handled = true;

            return;

        }



        var query = TxtHomeSearch.Text?.Trim();

        if (string.IsNullOrEmpty(query)) return;



        string url = Horizon.Stealth.Controls.Omnibox.BuildNavigationUrl(query);



        NavigateRequested?.Invoke(url);

    }



    private string _searchMode = "Search";

    private readonly Border _modeThumbBorder = new() { CornerRadius = new CornerRadius(15) };

    private SegmentThumb? _modeThumb;

    private bool _animateModeThumb;

    private double _searchBarWidth;



    private void SearchModeSegment_Click(object sender, MouseButtonEventArgs e)

    {

        if (sender is FrameworkElement segment && segment.Tag is string mode) { SetSearchMode(mode, true); e.Handled = true; return; }

        {

            mode = ""; segment = (FrameworkElement)sender; if (mode == "Widgets")

            {

                if (HomeStack.Visibility == Visibility.Visible)

                {

                    if (HomeStack.IsExpanded) CollapseStack();

                    else

                    {

                        var (w, h) = StackExpandedSize();

                        HomeStack.ExpandTo(w, h);

                    }

                }

                else

                {

                    OpenStartMenu(false, segment);

                }

            }

            else

            {

                SetSearchMode(mode, true);

            }

        }

        e.Handled = true;

    }



    private void SetSearchMode(string mode, bool focus)

    {

        if (mode != "Favorites" && mode != "Bookmarks" && mode != "Widgets" && mode != "Utilities") mode = "Search";

        if (mode == _searchMode)

        {

            if (focus) TxtHomeSearch.Focus();

            return;

        }



        if (mode == "Widgets")
        {
            _searchMode = "Widgets";
            SettingsService.Current.HomeSearchMode = "Widgets";
            SettingsService.Save();
            if (!string.IsNullOrEmpty(TxtHomeSearch.Text)) TxtHomeSearch.Text = "";
            _animateModeThumb = true;
            ApplySearchModeVisual();
            UpdateFavBookmarksIslandVisibility();
            OpenWidgetBoardMenu(BtnBottomWidgets);
            return;
        }

        if (mode == "Utilities")
        {
            _searchMode = "Utilities";
            if (!string.IsNullOrEmpty(TxtHomeSearch.Text)) TxtHomeSearch.Text = "";
            _animateModeThumb = true;
            ApplySearchModeVisual();
            UpdateFavBookmarksIslandVisibility();
            OpenUtilitiesBigMenu(BtnBottomUtilities);
            return;
        }

        _searchMode = mode;

        SettingsService.Current.HomeSearchMode = mode;

        SettingsService.Save();

        if (!string.IsNullOrEmpty(TxtHomeSearch.Text)) TxtHomeSearch.Text = "";

        _animateModeThumb = true;

        ApplySearchModeVisual();

        RefreshFavorites();

        RefreshBookmarks();

        UpdateFavBookmarksIslandVisibility();

        ApplyScrollCap();

        if (focus) TxtHomeSearch.Focus();

    }



    private void BuildModeThumb()

    {

        if (PnlSearchMode.Child is not StackPanel segments) return;

        PnlSearchMode.Child = null;

        var host = new Grid();

        host.Children.Add(_modeThumbBorder);

        host.Children.Add(segments);

        PnlSearchMode.Child = host;

        _modeThumb = new SegmentThumb(_modeThumbBorder, host);

        TxtHomeSearch.HorizontalAlignment = HorizontalAlignment.Stretch;

        ApplySearchModeVisual();

        Loaded += (_, _) => FixSearchBarWidth();

        IsVisibleChanged += (_, _) =>

        {

            if (IsVisible && _searchBarWidth <= 0) FixSearchBarWidth();

        };

    }



    private void UpdateModeThumb(Brush activeBrush)

    {

        if (_modeThumb == null) return;

        _modeThumbBorder.Background = activeBrush;

        FrameworkElement target = _searchMode switch

        {

            "Favorites" => SegModeFavorites,

            "Bookmarks" => SegModeBookmarks,

            _           => SegModeSearch

        };

        bool animate = _animateModeThumb;

        _animateModeThumb = false;

        _modeThumb.Select(target, animate);

    }



    private void FixSearchBarWidth()

    {

        if (_inFocusMode) return;

        string savedMode = _searchMode;

        double widest = 0;

        SearchBoxBorder.MinWidth = 0;

        foreach (string mode in new[] { "Favorites", "Search", "Bookmarks", "Widgets" })

        {

            _searchMode = mode;

            ApplySearchModeVisual();

            SearchBoxBorder.UpdateLayout();

            widest = Math.Max(widest, SearchBoxBorder.ActualWidth);

        }

        _searchMode = savedMode;

        ApplySearchModeVisual();

        _searchBarWidth = widest;

        SyncSearchBarMinWidth();

    }



    private void SyncSearchBarMinWidth()

    {

        SearchBoxBorder.MinWidth = Math.Min(Math.Max(_searchBarWidth, SearchBarMinFloor), SearchBoxBorder.MaxWidth);

    }



    private const double SearchBarMinFloor = 160;

    private const double SwitchIconSlotWidth = 52;

    private double _switchTextSlotWidth = 108;

    private bool? _switchIconMode;



    private void SetSwitchIconMode(bool icons, bool force = false)

    {

        if (_switchIconMode == icons && !force) return;

        if (_switchIconMode != true && _searchRowCompact == false && SwitchSlot.ActualWidth > 40)

            _switchTextSlotWidth = SwitchSlot.ActualWidth;

        _switchIconMode = icons;



        var loc = Horizon.Stealth.Services.LocalizationService.Instance;

        var parts = new (TextBlock Label, Border Segment, string Icon, string Text)[]

        {

            (TxtModeFavorites, SegModeFavorites, "\u2605", loc.GetString("Homepage.Favorites", "Favorites")),

            (TxtModeSearch, SegModeSearch, "\U0001F50D", loc.GetString("Common.Search", "Search")),

            (TxtModeBookmarks, SegModeBookmarks, "\U0001F516", loc.GetString("Homepage.Bookmarks", "Bookmarks")),

            (TxtModeCalendar, SegModeCalendar, "\U0001F4C5", loc.GetString("Homepage.Calendar", "Calendar")),

            
        };

        foreach (var part in parts)

        {

            part.Label.Text = icons ? part.Icon : part.Text;

            part.Label.FontSize = icons ? 16 : 13;

            if (icons) part.Label.FontFamily = new FontFamily("Segoe UI Symbol");

            else part.Label.ClearValue(TextBlock.FontFamilyProperty);

            part.Segment.Padding = icons ? new Thickness(11, 0, 11, 0) : new Thickness(14, 0, 14, 0);

        }

        ApplySearchModeVisual();

    }



    private bool? _searchRowCompact;



    private void ApplySearchBoxMetrics(bool compact)
    {
        if (CmbSearchEngine.Parent is FrameworkElement host)
        {
            host.Margin = compact ? new Thickness(5, 0, 0, 0) : new Thickness(8, 8, 0, 8);
            host.VerticalAlignment = compact ? VerticalAlignment.Center : VerticalAlignment.Top;
        }
        double comboHeight = compact ? 30.0 : 40.0;
        Thickness comboPadding = compact ? new Thickness(10, 0, 22, 0) : new Thickness(14, 0, 28, 0);
        CmbSearchEngine.Height = comboHeight;
        CmbSearchEngine.Padding = comboPadding;
        if (CmbCategoryFilter != null)
        {
            CmbCategoryFilter.Height = comboHeight;
            CmbCategoryFilter.Padding = comboPadding;
        }
        Thickness textMargin = compact ? new Thickness(8, 0, 10, 0) : new Thickness(12, 12, 20, 12);
        TxtHomeSearch.Margin = textMargin;
        TxtHomeSearchPlaceholder.Margin = textMargin;
    }

    private void ApplySearchRowLayout(bool compact)

    {

        if (_searchRowCompact == compact) return;

        _searchRowCompact = compact;

        Grid.SetRow(SwitchSlot, 0);

        Grid.SetColumn(SwitchSlot, 0);

        Grid.SetColumnSpan(SwitchSlot, compact ? 3 : 1);

        SwitchSlot.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

        PnlSearchMode.Margin = compact ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 10, 0);

        if (PnlSearchModeStack != null)

        {

            PnlSearchModeStack.Orientation = compact ? Orientation.Horizontal : Orientation.Vertical;

        }

        SearchMirror.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

        Grid.SetRow(SearchBoxBorder, compact ? 1 : 0);

        Grid.SetColumn(SearchBoxBorder, compact ? 0 : 1);

        Grid.SetColumnSpan(SearchBoxBorder, compact ? 3 : 1);

    }



    private double _engineFullWidth;

    private bool _engineShown = true;



    private void SetEnginePickerShown(bool show, bool animate)

    {

        if (_engineFullWidth <= 0 && !double.IsNaN(CmbSearchEngine.Width) && CmbSearchEngine.Width > 0)

            _engineFullWidth = CmbSearchEngine.Width;



        if (_engineFullWidth <= 0)

        {

            CmbSearchEngine.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

            return;

        }



        _engineShown = show;

        CmbSearchEngine.ClipToBounds = true;

        CmbSearchEngine.IsHitTestVisible = show;

        double toWidth = show ? _engineFullWidth : 0;

        double toOpacity = show ? 1 : 0;



        if (!animate || !IsLoaded)

        {

            CmbSearchEngine.BeginAnimation(FrameworkElement.WidthProperty, null);

            CmbSearchEngine.BeginAnimation(UIElement.OpacityProperty, null);

            CmbSearchEngine.Width = toWidth;

            CmbSearchEngine.Opacity = toOpacity;

            CmbSearchEngine.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

            return;

        }



        CmbSearchEngine.Visibility = Visibility.Visible;

        var duration = TimeSpan.FromSeconds(SnapMotion.Seconds);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var widthAnimation = new DoubleAnimation { To = toWidth, Duration = duration, EasingFunction = ease };

        widthAnimation.Completed += (_, _) =>

        {

            if (!_engineShown) CmbSearchEngine.Visibility = Visibility.Collapsed;

        };

        var opacityAnimation = new DoubleAnimation { To = toOpacity, Duration = duration, EasingFunction = ease };

        CmbSearchEngine.BeginAnimation(FrameworkElement.WidthProperty, widthAnimation);

        CmbSearchEngine.BeginAnimation(UIElement.OpacityProperty, opacityAnimation);

    }



    private void ApplySearchModeVisual()

    {

        PnlSearchMode.Visibility = _inFocusMode ? Visibility.Collapsed : Visibility.Visible;

        if (!_inFocusMode)

        {

            SetEnginePickerShown(_searchMode == "Search", _animateModeThumb);

            TxtHomeSearchPlaceholder.Text = _searchMode switch

            {

                "Favorites" => "Favorites here...",

                "Bookmarks" => "Bookmarks here...", "Widgets" => "Search widgets or web...",

                _ => "Search here ..."

            };

        }



        PnlSearchMode.Background = CmbSearchEngine.Background;

        PnlSearchMode.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);

        Brush text = CmbSearchEngine.Foreground;

        Color accent = text is SolidColorBrush solid ? solid.Color : Colors.White;

        Brush activeBrush = new SolidColorBrush(Color.FromArgb(0x48, accent.R, accent.G, accent.B));

        StyleModeSegment(SegModeFavorites, TxtModeFavorites, _searchMode == "Favorites", text, activeBrush);

        StyleModeSegment(SegModeSearch, TxtModeSearch, _searchMode == "Search", text, activeBrush);

        StyleModeSegment(SegModeBookmarks, TxtModeBookmarks, _searchMode == "Bookmarks", text, activeBrush); 

        if (SegModeCalendar != null) SegModeCalendar.Visibility = Visibility.Collapsed;

        UpdateModeThumb(activeBrush);

    }



    private Controls.StackCalendarWidget? _centralCalendarWidget;

    private void EnsureCentralCalendarWidget()

    {

        if (PnlCalendarContainer == null) return;

        if (_centralCalendarWidget == null)

        {

            var data = new StackElementData

            {

                Id = "central_calendar",

                Title = "Calendar",

                Kind = StackElementKind.Widget,

                SourceId = "calendar"

            };

            _centralCalendarWidget = new Controls.StackCalendarWidget(data)

            {

                HorizontalAlignment = HorizontalAlignment.Center,

                VerticalAlignment = VerticalAlignment.Top

            };

            PnlCalendarContainer.Children.Add(_centralCalendarWidget);

        }

    }



    private static void StyleModeSegment(Border segment, TextBlock label, bool active, Brush text, Brush activeBrush)

    {

        segment.Background = Brushes.Transparent;

        label.Foreground = text;

        label.Opacity = active ? 1.0 : 0.65;

    }



    private void OpenFirstModeMatch()

    {

        if (_searchMode == "Favorites")

        {

            if (IcnColumns.Items.Cast<object>().FirstOrDefault() is PinItem pin && !string.IsNullOrWhiteSpace(pin.Url))

            {

                pin.OpenCount++;

                pin.LastOpened = DateTime.Now;

                SettingsService.Save();

                NavigateRequested?.Invoke(pin.Url);

            }

        }

        else if (IcnBookmarks.Items.Cast<object>().FirstOrDefault() is BookmarkItem bookmark && !string.IsNullOrWhiteSpace(bookmark.Url))

        {

            BookmarkService.RecordOpen(bookmark);

            NavigateRequested?.Invoke(bookmark.Url);

        }

    }



    private void Pin_Click(object sender, MouseButtonEventArgs e)

    {

        if (sender is FrameworkElement fe && fe.DataContext is PinItem pin && !string.IsNullOrWhiteSpace(pin.Url))

        {

            pin.OpenCount++;

            pin.LastOpened = DateTime.Now;

            SettingsService.Save();

            NavigateRequested?.Invoke(pin.Url);

        }

    }



    private void Bookmark_Click(object sender, MouseButtonEventArgs e)

    {

        if (sender is FrameworkElement fe && fe.DataContext is BookmarkItem bookmark && !string.IsNullOrWhiteSpace(bookmark.Url))

        {

            BookmarkService.RecordOpen(bookmark);

            NavigateRequested?.Invoke(bookmark.Url);

        }

    }



    private static void StylePillButton(Button b, Color bg)

    {

        Brush text = GetContrastingTextBrush(bg);

        Brush fadingBorder = CreateFadingBorderBrush(((SolidColorBrush)text).Color);



        var template = new ControlTemplate(typeof(Button));

        var border = new FrameworkElementFactory(typeof(Border));

        border.SetValue(Border.BackgroundProperty, new SolidColorBrush(bg));

        border.SetValue(Border.BorderBrushProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent));

        border.SetValue(Border.BorderThicknessProperty, new Thickness(2));

        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(13));



        var content = new FrameworkElementFactory(typeof(ContentPresenter));

        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);

        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);



        var root = new FrameworkElementFactory(typeof(Grid));

        root.AppendChild(border);

        root.AppendChild(content);



        template.VisualTree = root;

        b.Template = template;

        b.Foreground = text;

        b.BorderThickness = new Thickness(0);

    }



    private static void StyleRoundedTextBox(TextBox tb)
    {
        tb.Foreground = Brushes.White;
        tb.CaretBrush = Brushes.White;
        tb.VerticalContentAlignment = VerticalAlignment.Center;
        tb.FontSize = 13;
        tb.Background = Brushes.Transparent;
        tb.BorderThickness = new Thickness(0);

        var template = new ControlTemplate(typeof(TextBox));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)));
        border.SetValue(Border.BorderBrushProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));

        var host = new FrameworkElementFactory(typeof(ScrollViewer));
        host.SetValue(FrameworkElement.NameProperty, "PART_ContentHost");
        host.SetValue(UIElement.FocusableProperty, false);
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 8, 0));

        border.AppendChild(host);
        template.VisualTree = border;
        tb.Template = template;

        tb.PreviewMouseLeftButtonDown += (s, e) =>
        {
            if (s is TextBox box)
            {
                box.Focus();
                Keyboard.Focus(box);
            }
        };
    }



    private static Window BuildHomeDialogShell(Window owner, string title, out StackPanel content)
    {
        var dlg = new Window
        {
            Title                 = title,
            Width                 = 360,
            Height                = 210,
            WindowStyle           = WindowStyle.None,
            AllowsTransparency    = true,
            Background            = Brushes.Transparent,
            ResizeMode            = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner                 = owner,
            ShowInTaskbar         = false,
        };

        var sp = new StackPanel { Margin = new Thickness(16) };
        var shell = new Border
        {
            CornerRadius    = new CornerRadius(16),
            Background      = new SolidColorBrush(Color.FromArgb(0xEB, 0x16, 0x18, 0x1F)),
            BorderBrush     = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),
            BorderThickness = new Thickness(1),
            Child           = sp,
        };

        shell.MouseLeftButtonDown += (s, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !(e.OriginalSource is TextBox) && !(e.OriginalSource is Button))
            {
                try { dlg.DragMove(); } catch { }
            }
        };

        dlg.Content = shell;
        content = sp;
        return dlg;
    }




    private string? _activeOpenFolder;
    private Point _homeDragStart;

    private void Pin_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _homeDragStart = e.GetPosition(null);
    }

    private void Pin_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && sender is FrameworkElement fe && fe.DataContext is PinItem pin)
        {
            Point current = e.GetPosition(null);
            if (Math.Abs(current.X - _homeDragStart.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(current.Y - _homeDragStart.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                DragDrop.DoDragDrop(fe, new DataObject("HorizonDragItem", pin), DragDropEffects.Move);
            }
        }
    }

    private void Bm_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _homeDragStart = e.GetPosition(null);
    }

    private void Bm_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && sender is FrameworkElement fe && fe.DataContext is BookmarkItem bm)
        {
            Point current = e.GetPosition(null);
            if (Math.Abs(current.X - _homeDragStart.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(current.Y - _homeDragStart.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                DragDrop.DoDragDrop(fe, new DataObject("HorizonDragItem", bm), DragDropEffects.Move);
            }
        }
    }

    private void PromptCreateFolder(bool isFavorites)
    {
        var dlg = BuildHomeDialogShell(Window.GetWindow(this), isFavorites ? "Add Folder to Favorites" : "Add Folder to Bookmarks", out var sp);

        var lblName = new TextBlock { Text = "Folder Name", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };
        var txName = new TextBox { Height = 28, FontSize = 13 };
        StyleRoundedTextBox(txName);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var btnCancel = new Button { Content = "CANCEL", Width = 68, Height = 26, Margin = new Thickness(0, 0, 6, 0), FontWeight = FontWeights.Bold };
        var btnSave = new Button { Content = "CREATE", Width = 68, Height = 26, FontWeight = FontWeights.Bold };
        StylePillButton(btnCancel, Color.FromRgb(0x22, 0x22, 0x22));
        StylePillButton(btnSave, _lastPillBg);

        btnCancel.Click += (_, _) => dlg.Close();
        btnSave.Click += (_, _) =>
        {
            string name = txName.Text.Trim();
            if (!string.IsNullOrEmpty(name))
            {
                if (isFavorites)
                {
                    if (!SettingsService.Current.FavoriteFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        SettingsService.Current.FavoriteFolders.Add(name);
                        SettingsService.Save();
                        RefreshFavorites();
                    }
                }
                else
                {
                    if (!SettingsService.Current.BookmarkFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        SettingsService.Current.BookmarkFolders.Add(name);
                        SettingsService.Save();
                        RefreshBookmarks();
                    }
                }
            }
            dlg.Close();
        };

        btnRow.Children.Add(btnCancel);
        btnRow.Children.Add(btnSave);

        sp.Children.Add(lblName);
        sp.Children.Add(txName);
        sp.Children.Add(btnRow);

        dlg.ShowDialog();
    }

    private (string Url, string Title)? GetLastOpenedWebsite()
    {
        var historyItem = HistoryService.Items?.FirstOrDefault(h => 
            !string.IsNullOrWhiteSpace(h.Url) && 
            !h.Url.StartsWith("horizon://", StringComparison.OrdinalIgnoreCase) && 
            !h.Url.StartsWith("about:", StringComparison.OrdinalIgnoreCase));
        if (historyItem != null)
        {
            return (historyItem.Url, string.IsNullOrWhiteSpace(historyItem.Title) ? historyItem.Url : historyItem.Title);
        }
        return null;
    }

    private void AddLastOpenedToFavorites(string? targetFolder = null)
    {
        var last = GetLastOpenedWebsite();
        if (last == null)
        {
            MessageBox.Show("No recently opened websites found in history.", "Horizon", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string folder = targetFolder ?? _activeOpenFolder ?? "";
        if (!SettingsService.Current.PinnedUrls.Any(p => p.Url.Equals(last.Value.Url, StringComparison.OrdinalIgnoreCase)))
        {
            SettingsService.Current.PinnedUrls.Add(new PinItem { Name = last.Value.Title, Url = last.Value.Url, Category = folder });
            SettingsService.Save();
            RefreshFavorites();
        }
    }

    private void AddLastOpenedToBookmarks(string? targetFolder = null)
    {
        var last = GetLastOpenedWebsite();
        if (last == null)
        {
            MessageBox.Show("No recently opened websites found in history.", "Horizon", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string folder = targetFolder ?? _activeOpenFolder ?? "";
        var bm = new BookmarkItem { Name = last.Value.Title, Url = last.Value.Url, Category = folder };
        BookmarkService.Add(bm);
        BookmarkService.SaveBookmarks();
        RefreshBookmarks();
    }

    private void MenuAddFavFolder_Click(object sender, RoutedEventArgs e) => PromptCreateFolder(true);
    private void MenuAddBmFolder_Click(object sender, RoutedEventArgs e) => PromptCreateFolder(false);
    private void MenuAddLastToFav_Click(object sender, RoutedEventArgs e) => AddLastOpenedToFavorites();
    private void MenuAddLastToBm_Click(object sender, RoutedEventArgs e) => AddLastOpenedToBookmarks();


    
    private void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer scv && scv.ScrollableHeight > 0)
        {
            scv.ScrollToVerticalOffset(scv.VerticalOffset - e.Delta * 0.5);
            e.Handled = true;
        }
    }

    private void Pin_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement fe && fe.DataContext is PinItem pin)
        {
            ShowFavoriteContextMenu(pin, fe);
        }
    }

    private void Bookmark_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement fe && fe.DataContext is BookmarkItem bm)
        {
            ShowBookmarkContextMenu(bm, fe);
        }
    }

    private void FolderCard_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement fe && fe.DataContext is CollectionViewGroup cvg)
        {
            var menu = new ContextMenu();
            var miOpenAll = new MenuItem { Header = "Open All in Tabs" };
            miOpenAll.Click += (_, _) =>
            {
                var mw = Window.GetWindow(this) as MainWindow;
                foreach (var item in cvg.Items)
                {
                    string? url = (item as BookmarkItem)?.Url ?? (item as PinItem)?.Url;
                    if (!string.IsNullOrWhiteSpace(url)) mw?.CreateNewTab(url, false);
                }
            };
            menu.Items.Add(miOpenAll);
            menu.PlacementTarget = fe;
            menu.IsOpen = true;
        }
    }

    private void ShowFavoriteContextMenu(PinItem pin, FrameworkElement anchor)
    {
        var menu = new ContextMenu();

        var miOpen = new MenuItem { Header = "Open" };
        miOpen.Click += (_, _) => NavigateRequested?.Invoke(pin.Url);

        var miNewTab = new MenuItem { Header = "Open in New Tab" };
        miNewTab.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.CreateNewTab(pin.Url);

        var miNewTabBg = new MenuItem { Header = "Open in Background Tab" };
        miNewTabBg.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.CreateNewTab(pin.Url, false);

        var miCopy = new MenuItem { Header = "Copy URL" };
        miCopy.Click += (_, _) => Clipboard.SetText(pin.Url);

        var miEdit = new MenuItem { Header = "Edit Favorite" };
        miEdit.Click += (_, _) => PromptEditFavorite(pin);

        var miBookmark = new MenuItem { Header = "Add to Bookmarks" };
        miBookmark.Click += (_, _) =>
        {
            if (!BookmarkService.Items.Any(b => b.Url.Equals(pin.Url, StringComparison.OrdinalIgnoreCase)))
            {
                BookmarkService.Add(new BookmarkItem { Title = pin.Name, Url = pin.Url, DateAdded = DateTime.Now });
                BookmarkService.SaveBookmarks();
                RefreshBookmarks();
            }
        };

        var miDelete = new MenuItem { Header = "Delete Favorite" };
        miDelete.Click += (_, _) =>
        {
            SettingsService.Current.PinnedUrls.Remove(pin);
            SettingsService.Save();
            RefreshFavorites();
        };

        menu.Items.Add(miOpen);
        menu.Items.Add(miNewTab);
        menu.Items.Add(miNewTabBg);
        menu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 4, 0, 4) });
        menu.Items.Add(miCopy);
        menu.Items.Add(miEdit);
        menu.Items.Add(miBookmark);
        menu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 4, 0, 4) });
        menu.Items.Add(miDelete);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void ShowBookmarkContextMenu(BookmarkItem bm, FrameworkElement anchor)
    {
        var menu = new ContextMenu();

        var miOpen = new MenuItem { Header = "Open" };
        miOpen.Click += (_, _) => NavigateRequested?.Invoke(bm.Url);

        var miNewTab = new MenuItem { Header = "Open in New Tab" };
        miNewTab.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.CreateNewTab(bm.Url);

        var miNewTabBg = new MenuItem { Header = "Open in Background Tab" };
        miNewTabBg.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.CreateNewTab(bm.Url, false);

        var miCopy = new MenuItem { Header = "Copy URL" };
        miCopy.Click += (_, _) => Clipboard.SetText(bm.Url);

        var miEdit = new MenuItem { Header = "Edit Bookmark" };
        miEdit.Click += (_, _) => PromptEditBookmark(bm);

        var miFav = new MenuItem { Header = "Pin to Favorites" };
        miFav.Click += (_, _) =>
        {
            if (!SettingsService.Current.PinnedUrls.Any(p => p.Url.Equals(bm.Url, StringComparison.OrdinalIgnoreCase)))
            {
                SettingsService.Current.PinnedUrls.Add(new PinItem { Name = bm.Name, Url = bm.Url });
                SettingsService.Save();
                RefreshFavorites();
            }
        };

        var miDelete = new MenuItem { Header = "Delete Bookmark" };
        miDelete.Click += (_, _) =>
        {
            BookmarkService.Remove(bm);
            BookmarkService.SaveBookmarks();
            RefreshBookmarks();
        };

        menu.Items.Add(miOpen);
        menu.Items.Add(miNewTab);
        menu.Items.Add(miNewTabBg);
        menu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 4, 0, 4) });
        menu.Items.Add(miCopy);
        menu.Items.Add(miEdit);
        menu.Items.Add(miFav);
        menu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 4, 0, 4) });
        menu.Items.Add(miDelete);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void PromptEditFavorite(PinItem pin)
    {
        var dlg = BuildHomeDialogShell(Window.GetWindow(this), "Edit Favorite", out var sp);

        var lblName = new TextBlock { Text = "Name", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };
        var txName  = new TextBox  { Height = 28, FontSize = 13, Text = pin.Name };
        StyleRoundedTextBox(txName);

        var lblUrl  = new TextBlock { Text = "URL", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 8, 0, 3) };
        var txUrl   = new TextBox  { Height = 28, FontSize = 13, Text = pin.Url };
        StyleRoundedTextBox(txUrl);

        var btnRow    = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var btnCancel = new Button { Content = "CANCEL", Width = 68, Height = 26, Margin = new Thickness(0, 0, 6, 0), FontWeight = FontWeights.Bold };
        var btnSave   = new Button { Content = "SAVE", Width = 68, Height = 26, FontWeight = FontWeights.Bold };
        StylePillButton(btnCancel, Color.FromRgb(0x22, 0x22, 0x22));
        StylePillButton(btnSave, _lastPillBg);

        btnCancel.Click += (_, _) => dlg.Close();
        btnSave.Click += (_, _) =>
        {
            string url = txUrl.Text.Trim();
            string name = txName.Text.Trim();
            if (string.IsNullOrEmpty(url)) return;
            if (string.IsNullOrEmpty(name)) name = url;
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;

            pin.Name = name;
            pin.Url = url;
            SettingsService.Save();
            RefreshFavorites();
            dlg.Close();
        };

        btnRow.Children.Add(btnCancel);
        btnRow.Children.Add(btnSave);
        sp.Children.Add(lblName);
        sp.Children.Add(txName);
        sp.Children.Add(lblUrl);
        sp.Children.Add(txUrl);
        sp.Children.Add(btnRow);

        dlg.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter) { btnSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); e.Handled = true; }
            else if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; }
        };

        dlg.Loaded += (_, _) =>
        {
            txName.Focus();
            Keyboard.Focus(txName);
            txName.SelectAll();
        };
        dlg.ShowDialog();
    }

    private void PromptEditBookmark(BookmarkItem bm)
    {
        var dlg = BuildHomeDialogShell(Window.GetWindow(this), "Edit Bookmark", out var sp);

        var lblName = new TextBlock { Text = "Title", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };
        var txName  = new TextBox  { Height = 28, FontSize = 13, Text = bm.Title };
        StyleRoundedTextBox(txName);

        var lblUrl  = new TextBlock { Text = "URL", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 8, 0, 3) };
        var txUrl   = new TextBox  { Height = 28, FontSize = 13, Text = bm.Url };
        StyleRoundedTextBox(txUrl);

        var btnRow    = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var btnCancel = new Button { Content = "CANCEL", Width = 68, Height = 26, Margin = new Thickness(0, 0, 6, 0), FontWeight = FontWeights.Bold };
        var btnSave   = new Button { Content = "SAVE", Width = 68, Height = 26, FontWeight = FontWeights.Bold };
        StylePillButton(btnCancel, Color.FromRgb(0x22, 0x22, 0x22));
        StylePillButton(btnSave, _lastPillBg);

        btnCancel.Click += (_, _) => dlg.Close();
        btnSave.Click += (_, _) =>
        {
            string url = txUrl.Text.Trim();
            string name = txName.Text.Trim();
            if (string.IsNullOrEmpty(url)) return;
            if (string.IsNullOrEmpty(name)) name = url;
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;

            bm.Title = name;
            bm.Name = name;
            bm.Url = url;
            BookmarkService.SaveBookmarks();
            RefreshBookmarks();
            dlg.Close();
        };

        btnRow.Children.Add(btnCancel);
        btnRow.Children.Add(btnSave);
        sp.Children.Add(lblName);
        sp.Children.Add(txName);
        sp.Children.Add(lblUrl);
        sp.Children.Add(txUrl);
        sp.Children.Add(btnRow);

        dlg.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter) { btnSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); e.Handled = true; }
            else if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; }
        };

        dlg.Loaded += (_, _) =>
        {
            txName.Focus();
            Keyboard.Focus(txName);
            txName.SelectAll();
        };
        dlg.ShowDialog();
    }


    private void MenuAddFavorite_Click(object sender, RoutedEventArgs e)

    {

        var dlg = BuildHomeDialogShell(Window.GetWindow(this), "Add Favorite", out var sp);



        var lblName = new TextBlock { Text = "Name", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };

        var txName  = new TextBox  { Height = 28, FontSize = 13 };

        StyleRoundedTextBox(txName);



        var lblUrl  = new TextBlock { Text = "URL",  Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 8, 0, 3) };

        var txUrl   = new TextBox  { Height = 28, FontSize = 13 };

        StyleRoundedTextBox(txUrl);



        var btnRow    = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };

        var btnCancel = new Button { Content = "CANCEL", Width = 68, Height = 26, Margin = new Thickness(0, 0, 6, 0), FontWeight = FontWeights.Bold };

        var btnSave   = new Button { Content = "SAVE",   Width = 68, Height = 26, FontWeight = FontWeights.Bold };

        StylePillButton(btnCancel, Color.FromRgb(0x22, 0x22, 0x22));

        StylePillButton(btnSave, _lastPillBg);



        btnCancel.Click += (_, _) => dlg.Close();

        btnSave.Click += (_, _) =>

        {

            string url  = txUrl.Text.Trim();

            string name = txName.Text.Trim();

            if (string.IsNullOrEmpty(url)) return;

            if (string.IsNullOrEmpty(name)) name = url;

            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;



            if (!SettingsService.Current.PinnedUrls.Any(p => p.Url == url))

            {

                SettingsService.Current.PinnedUrls.Add(new PinItem { Name = name, Url = url });

                SettingsService.Save();

                RefreshFavorites();

            }



            dlg.Close();

        };



        btnRow.Children.Add(btnCancel);

        btnRow.Children.Add(btnSave);

        sp.Children.Add(lblName);

        sp.Children.Add(txName);

        sp.Children.Add(lblUrl);

        sp.Children.Add(txUrl);

        sp.Children.Add(btnRow);

        dlg.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter) { btnSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); e.Handled = true; }
            else if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; }
        };

        dlg.Loaded += (_, _) =>
        {
            txName.Focus();
            Keyboard.Focus(txName);
        };

        dlg.ShowDialog();

    }



    private void MenuAddBookmark_Click(object sender, RoutedEventArgs e)

    {

        var dlg = BuildHomeDialogShell(Window.GetWindow(this), "Add Bookmark", out var sp);



        var lblName = new TextBlock { Text = "Title", Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };

        var txName  = new TextBox  { Height = 28, FontSize = 13 };

        StyleRoundedTextBox(txName);



        var lblUrl  = new TextBlock { Text = "URL",   Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 8, 0, 3) };

        var txUrl   = new TextBox  { Height = 28, FontSize = 13 };

        StyleRoundedTextBox(txUrl);



        var btnRow    = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };

        var btnCancel = new Button { Content = "CANCEL", Width = 68, Height = 26, Margin = new Thickness(0, 0, 6, 0), FontWeight = FontWeights.Bold };

        var btnSave   = new Button { Content = "SAVE",   Width = 68, Height = 26, FontWeight = FontWeights.Bold };

        StylePillButton(btnCancel, Color.FromRgb(0x22, 0x22, 0x22));

        StylePillButton(btnSave, _lastPillBg);



        btnCancel.Click += (_, _) => dlg.Close();

        btnSave.Click += (_, _) =>

        {

            string url  = txUrl.Text.Trim();

            string name = txName.Text.Trim();

            if (string.IsNullOrEmpty(url)) return;

            if (string.IsNullOrEmpty(name)) name = url;

            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;



            BookmarkService.Add(new BookmarkItem { Title = name, Url = url, DateAdded = DateTime.Now });

            RefreshBookmarks();

            dlg.Close();

        };



        btnRow.Children.Add(btnCancel);

        btnRow.Children.Add(btnSave);

        sp.Children.Add(lblName);

        sp.Children.Add(txName);

        sp.Children.Add(lblUrl);

        sp.Children.Add(txUrl);

        sp.Children.Add(btnRow);

        dlg.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter) { btnSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); e.Handled = true; }
            else if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; }
        };

        dlg.Loaded += (_, _) =>
        {
            txName.Focus();
            Keyboard.Focus(txName);
        };

        dlg.ShowDialog();

    }



    private void MenuEnterEditMode_Click(object sender, RoutedEventArgs e)

    {

        EnterEditMode();

    }



    private void BtnHomeSettings_Click(object sender, RoutedEventArgs e)

    {

        var win = new HomePageSettingsWindow();

        win.Owner = Window.GetWindow(this);

        win.TintStrengthChanged += RefreshAdaptiveTint;

        win.ShowDialog();

        win.TintStrengthChanged -= RefreshAdaptiveTint;

        SyncRightColumn();

        if (_inactivityTimer != null)

            _inactivityTimer.Interval = TimeSpan.FromSeconds(SettingsService.Current.HomeInactivityTimeoutSeconds);

        ApplySectionAndWidgetVisibility();

        if (win.WallpaperChanged)

        {

            ApplyWallpaper();

        }

        ApplyFont();

        RefreshFavorites();

        RefreshBookmarks();

    }



    private bool _inEditMode = false;

    private Point _dragStartPoint;

    private UIElement? _draggedWidget;

    private bool _editingInactivityLayout = false;



    private void InitDefaultLayoutSets()

    {

        foreach (var existingSet in SettingsService.Current.SavedLayoutSets)

        {

            if (existingSet.NormalLayout != null && !existingSet.NormalLayout.Widgets.Any(w => w.WidgetId == "VpnAdBlock"))

                existingSet.NormalLayout.Widgets.Add(new WidgetPosition { WidgetId = "VpnAdBlock", Row = 99, Column = 0 });



            if (existingSet.InactivityLayout != null && !existingSet.InactivityLayout.Widgets.Any(w => w.WidgetId == "VpnAdBlock"))

                existingSet.InactivityLayout.Widgets.Add(new WidgetPosition { WidgetId = "VpnAdBlock", Row = 99, Column = 0 });

        }



        if (SettingsService.Current.SavedLayoutSets.Count == 0)

        {

            var def = new LayoutSet { Name = "Default Layout" };

            def.NormalLayout.Widgets = new List<WidgetPosition>

            {

                new WidgetPosition { WidgetId = "ClockWeather", Row = 0, Column = 0 },

                new WidgetPosition { WidgetId = "Calendar", Row = 1, Column = 0 },

                new WidgetPosition { WidgetId = "Events", Row = 1, Column = 0 },

                new WidgetPosition { WidgetId = "Downloads", Row = 2, Column = 0 },

                new WidgetPosition { WidgetId = "VpnAdBlock", Row = 3, Column = 0 },

                new WidgetPosition { WidgetId = "Media", Row = 4, Column = 0 },

                new WidgetPosition { WidgetId = "Favorites", Row = 1, Column = 1 },

                new WidgetPosition { WidgetId = "Bookmarks", Row = 2, Column = 1 }

            };

            def.InactivityLayout.Widgets = new List<WidgetPosition>

            {

                new WidgetPosition { WidgetId = "ClockWeather", Row = 0, Column = 1 },

                new WidgetPosition { WidgetId = "Calendar", Row = 0, Column = 1 },

                new WidgetPosition { WidgetId = "Events", Row = 0, Column = 0 },

                new WidgetPosition { WidgetId = "Downloads", Row = 1, Column = 0 },

                new WidgetPosition { WidgetId = "VpnAdBlock", Row = 2, Column = 0 },

                new WidgetPosition { WidgetId = "Media", Row = 3, Column = 0 },

                new WidgetPosition { WidgetId = "Favorites", Row = 1, Column = 1 },

                new WidgetPosition { WidgetId = "Bookmarks", Row = 2, Column = 1 }

            };

            SettingsService.Current.SavedLayoutSets.Add(def);

            SettingsService.Current.ActiveLayoutSetId = def.Id;

            SettingsService.Save();

        }

    }



    public void EnterEditMode()

    {

        if (_inEditMode) return;

        if (_inFocusMode) ExitWidgetFocusMode();

        _inEditMode = true;

        _inactivityTimer?.Stop();



        EditModeOverlay.Visibility = Visibility.Visible;

        CmbLayoutSet.ItemsSource = null;

        CmbLayoutSet.ItemsSource = SettingsService.Current.SavedLayoutSets;

        var active = SettingsService.Current.SavedLayoutSets.FirstOrDefault(l => l.Id == SettingsService.Current.ActiveLayoutSetId);

        CmbLayoutSet.SelectedItem = active ?? SettingsService.Current.SavedLayoutSets.FirstOrDefault();



        AnimateInteractiveContent(true);

        ApplyActiveLayoutMatrix(_editingInactivityLayout);

    }



    private void BtnExitEditMode_Click(object sender, RoutedEventArgs e)

    {

        _inEditMode = false;

        EditModeOverlay.Visibility = Visibility.Collapsed;

        DropIndicatorBorder.Visibility = Visibility.Collapsed;

        SettingsService.Save();

        _editingInactivityLayout = false;

        ApplyActiveLayoutMatrix(false);

        _inactivityTimer?.Start();

    }



    private void EditState_Checked(object sender, RoutedEventArgs e)

    {

        if (EditModeOverlay == null || !_inEditMode) return;

        _editingInactivityLayout = RbEditInactivity.IsChecked == true;

        ApplyActiveLayoutMatrix(_editingInactivityLayout);

    }



    private void CmbLayoutSet_SelectionChanged(object sender, SelectionChangedEventArgs e)

    {

        if (CmbLayoutSet.SelectedItem is LayoutSet set)

        {

            SettingsService.Current.ActiveLayoutSetId = set.Id;

            SettingsService.Save();

            ApplyActiveLayoutMatrix(_editingInactivityLayout);

        }

    }



    private void BtnNewLayoutSet_Click(object sender, RoutedEventArgs e)

    {

        var active = SettingsService.Current.SavedLayoutSets.FirstOrDefault(l => l.Id == SettingsService.Current.ActiveLayoutSetId);

        var newSet = new LayoutSet { Name = "Custom Layout " + (SettingsService.Current.SavedLayoutSets.Count + 1) };

        if (active != null)

        {

            newSet.NormalLayout.Widgets = active.NormalLayout.Widgets.Select(w => new WidgetPosition { WidgetId = w.WidgetId, Row = w.Row, Column = w.Column }).ToList();

            newSet.InactivityLayout.Widgets = active.InactivityLayout.Widgets.Select(w => new WidgetPosition { WidgetId = w.WidgetId, Row = w.Row, Column = w.Column }).ToList();

        }

        SettingsService.Current.SavedLayoutSets.Add(newSet);

        SettingsService.Current.ActiveLayoutSetId = newSet.Id;

        SettingsService.Save();

        CmbLayoutSet.ItemsSource = null;

        CmbLayoutSet.ItemsSource = SettingsService.Current.SavedLayoutSets;

        CmbLayoutSet.SelectedItem = newSet;

    }



    private void BtnDeleteLayoutSet_Click(object sender, RoutedEventArgs e)

    {

        if (SettingsService.Current.SavedLayoutSets.Count <= 1) return;

        if (CmbLayoutSet.SelectedItem is LayoutSet set)

        {

            SettingsService.Current.SavedLayoutSets.Remove(set);

            var next = SettingsService.Current.SavedLayoutSets.FirstOrDefault();

            if (next != null) SettingsService.Current.ActiveLayoutSetId = next.Id;

            SettingsService.Save();

            CmbLayoutSet.ItemsSource = null;

            CmbLayoutSet.ItemsSource = SettingsService.Current.SavedLayoutSets;

            CmbLayoutSet.SelectedItem = next;

        }

    }



    private const double ClockWeatherIslandPaddingH = 14.0;
    private const double ClockWeatherIslandPaddingV = 12.0;
    private const double ClockWeatherIslandPadding = 14.0;

    private static double SnapClockIslandWidth(double neededWidth)
    {
        const double minSnap = 220.0;
        const double step = 20.0;
        if (neededWidth <= minSnap) return minSnap;
        return minSnap + Math.Ceiling((neededWidth - minSnap) / step) * step;
    }



    private void BuildHomeStack()

    {

        BuildStartMenu();

        StackElementBuilders.RegisterBuiltInWidgets();

        StackElementBuilders.RegisterLaunchWidgets();

        StackElementBuilders.RegisterWebElements();

        _favoritesDrawer = new FolderDrawerView { Title = Horizon.Stealth.Services.LocalizationService.Instance.GetString("Homepage.Favorites", "Favorites") };

        _bookmarksDrawer = new FolderDrawerView { Title = Horizon.Stealth.Services.LocalizationService.Instance.GetString("Homepage.Bookmarks", "Bookmarks") };

        Horizon.Stealth.Services.LocalizationService.Instance.LanguageChanged += () =>

        {

            if (_favoritesDrawer != null) _favoritesDrawer.Title = Horizon.Stealth.Services.LocalizationService.Instance.GetString("Homepage.Favorites", "Favorites");

            if (_bookmarksDrawer != null) _bookmarksDrawer.Title = Horizon.Stealth.Services.LocalizationService.Instance.GetString("Homepage.Bookmarks", "Bookmarks");

        };

        _favoritesDrawer.ItemActivated += DrawerItem_Activated;

        _bookmarksDrawer.ItemActivated += DrawerItem_Activated;

        _favoritesDrawer.FolderOpenRequested += DrawerFolder_Requested;

        _bookmarksDrawer.FolderOpenRequested += DrawerFolder_Requested;

        _favoriteCards.ItemActivated += DrawerItem_Activated;

        _bookmarkCards.ItemActivated += DrawerItem_Activated;

        _favoriteCards.FolderOpenRequested += CardSheet_Requested;

        _bookmarkCards.FolderOpenRequested += CardSheet_Requested;

        _favoriteCards.RowsChanged += ApplyScrollCap;

        _bookmarkCards.RowsChanged += ApplyScrollCap;

        UpdateFavoritesDrawer();

        UpdateBookmarksDrawer();

        Horizon.Stealth.Controls.FaviconConverter.IconDownloaded += _ =>

        {

            Dispatcher.InvokeAsync(() =>

            {

                UpdateFavoritesDrawer();

                UpdateBookmarksDrawer();

            }, DispatcherPriority.Background);

        };

        foreach (var stored in StackElementStore.Elements)

            AddStackEntry(stored.Id, stored.Title, StackElementBuilders.Build(stored));

        BuildStackMenu();

        HomeStack.AddRequested += () => OpenStackWizard(null);

        System.ComponentModel.DependencyPropertyDescriptor

            .FromProperty(ColumnDefinition.WidthProperty, typeof(ColumnDefinition))

            ?.AddValueChanged(ColRightBalance, (_, __) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateHomeStackVisibility)));

        GridHomeLayout.SizeChanged += (_, __) =>

        {

            if (MainWindow.IsSidebarAnimating) return;

            UpdateHomeStackVisibility();

            ScheduleStackRestSize();

            UpdateSearchAreaMaxHeight();

        };

        Loaded += (_, __) => UpdateHomeStackVisibility();

        if (BtnChangeWallpaper.Parent is FrameworkElement bottomRow)

            bottomRow.SizeChanged += (_, __) => UpdateSearchAreaMaxHeight();

    }



    private readonly List<(string Id, FrameworkElement View)> _stackEntries = new();



    private void AddStackEntry(string id, string title, FrameworkElement view)

    {

        _stackEntries.Add((id, view));

        HomeStack.AddElement(title, view);

    }



    private bool IsStackSelectionUserElement()

    {

        int index = HomeStack.SelectedIndex;

        return index >= 0 && index < _stackEntries.Count && !_stackEntries[index].Id.StartsWith("builtin:");

    }



    private void BuildStackMenu()

    {

        var menu = new ContextMenu();

        var add = new MenuItem { Header = "Add element..." };

        var edit = new MenuItem { Header = "Edit element..." };

        var remove = new MenuItem { Header = "Remove element" };

        add.Click += (_, __) => OpenStackWizard(null);

        edit.Click += (_, __) => EditSelectedStackElement();

        remove.Click += (_, __) => RemoveSelectedStackElement();

        menu.Items.Add(add);

        menu.Items.Add(edit);

        menu.Items.Add(remove);

        menu.Opened += (_, __) =>

        {

            bool userElement = IsStackSelectionUserElement();

            edit.IsEnabled = userElement;

            remove.IsEnabled = userElement;

        };

        HomeStack.ContextMenu = menu;

    }



    private void EditSelectedStackElement()

    {

        if (!IsStackSelectionUserElement()) return;

        var data = StackElementStore.GetById(_stackEntries[HomeStack.SelectedIndex].Id);

        if (data == null) return;

        OpenStackWizard(data);

    }



    private void RemoveSelectedStackElement()

    {

        if (!IsStackSelectionUserElement()) return;

        int index = HomeStack.SelectedIndex;

        var entry = _stackEntries[index];

        string title = StackElementStore.GetById(entry.Id)?.Title ?? "this element";

        var answer = MessageBox.Show(Window.GetWindow(this), $"Remove \"{title}\" from the stack?", "Remove element", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        if (!StackElementStore.Remove(entry.Id)) return;

        _stackEntries.RemoveAt(index);

        HomeStack.RemoveElement(entry.View);

        if (entry.View is IDisposable removed) removed.Dispose();

    }



    private void OpenStackWizard(StackElementData? editing)

    {

        var win = new StackElementWizardWindow(editing) { Owner = Window.GetWindow(this) };

        if (win.ShowDialog() != true || win.Result == null) return;



        var data = win.Result;

        if (!StackElementStore.TryAddOrUpdate(data, out string error))

        {

            MessageBox.Show(Window.GetWindow(this), error, "Stack", MessageBoxButton.OK, MessageBoxImage.Warning);

            return;

        }



        var view = StackElementBuilders.Build(data);

        int existing = _stackEntries.FindIndex(en => en.Id == data.Id);

        if (existing >= 0)

        {

            var old = _stackEntries[existing].View;

            _stackEntries[existing] = (data.Id, view);

            HomeStack.ReplaceElement(old, data.Title, view);

            if (old is IDisposable replaced) replaced.Dispose();

            return;

        }



        AddStackEntry(data.Id, data.Title, view);

        HomeStack.Select(view);

    }



    private void SyncRightColumn()

    {

        var s = SettingsService.Current;

        SyncBuiltinStackPages();

        var storedIds = StackElementStore.Elements.Select(e => e.Id).ToHashSet();

        for (int i = _stackEntries.Count - 1; i >= 0; i--)

        {

            var entry = _stackEntries[i];

            if (entry.Id.StartsWith("builtin:") || storedIds.Contains(entry.Id)) continue;

            _stackEntries.RemoveAt(i);

            HomeStack.RemoveElement(entry.View);

            if (entry.View is IDisposable removed) removed.Dispose();

        }

        UpdateHomeStackVisibility();

    }



    private void SyncBuiltinStackPages()

    {

        var s = SettingsService.Current;

        SyncBuiltinEntry("builtin:favorites", "Favorites", _favoritesDrawer, s.HomeRightColumnFavorites);

        SyncBuiltinEntry("builtin:bookmarks", "Bookmarks", _bookmarksDrawer, s.HomeRightColumnBookmarks);

    }



    private void SyncBuiltinEntry(string id, string title, FolderDrawerView? drawer, bool wanted)

    {

        if (drawer == null) return;

        int index = _stackEntries.FindIndex(e => e.Id == id);

        if (wanted && index < 0)

        {

            int at = id == "builtin:bookmarks" && _stackEntries.Any(e => e.Id == "builtin:favorites") ? 1 : 0;

            _stackEntries.Insert(at, (id, drawer));

            HomeStack.InsertElement(at, title, drawer);

        }

        else if (!wanted && index >= 0)

        {

            if (HomeStack.IsExpanded && HomeStack.SelectedIndex == index) CollapseStack();

            _stackEntries.RemoveAt(index);

            HomeStack.RemoveElement(drawer);

        }

    }



    private void UpdateHomeStackVisibility()

    {

        bool visible = SettingsService.Current.HomeShowRightColumn && ColRightBalance.ActualWidth >= 230;

        HomeStack.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        if (!visible) CollapseStack();

        

        ScheduleStackRestSize();

    }



    private const double StackRestMaxWidth = 390;

    private const double StackSideMargin = 40;

    private const double StackMinRestHeight = 360;

    private bool _stackRestPending;

    private bool _stackAutoExpandedForFolder;



    private bool StackAvailable => HomeStack.Visibility == Visibility.Visible && _favoritesDrawer != null && _bookmarksDrawer != null;



    private void ScheduleStackRestSize()

    {

        if (_stackRestPending) return;

        _stackRestPending = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>

        {

            _stackRestPending = false;

            UpdateStackRestSize();

        }));

    }



    private void UpdateStackRestSize()

    {

        if (HomeStack.Visibility != Visibility.Visible || !PnlSearchArea.IsVisible || !GridHomeLayout.IsLoaded) return;

        double sideMargin = ColRightBalance.ActualWidth < 310 ? 16 : StackSideMargin;

        double width = Math.Min(StackRestMaxWidth, Math.Max(230, ColRightBalance.ActualWidth - sideMargin));

        double top = SearchBoxBorder.ActualHeight > 0

            ? SearchBoxBorder.TranslatePoint(new Point(0, 0), GridHomeLayout).Y

            : 50.0;

        double marginTop = Math.Max(14, top);

        double availH = Math.Max(260, HomeBottomBoundary() - marginTop - 16);

        double height = Math.Min(availH, Math.Max(StackMinRestHeight, 420.0));



        var currentMargin = HomeStack.Margin;

        if (Math.Abs(currentMargin.Top - marginTop) > 1 || Math.Abs(currentMargin.Right - sideMargin) > 1)

        {

            HomeStack.Margin = new Thickness(0, marginTop, sideMargin, 0);

            Controls.HomeGlassMotion.Pulse(100);

        }

        if (Math.Abs(HomeStack.Width - width) > 1 || Math.Abs(HomeStack.Height - height) > 1)

        {

            HomeStack.SetRestSize(width, height);

            Controls.HomeGlassMotion.Pulse(100);

        }

    }



    private (double Width, double Height) StackExpandedSize()

    {

        double sideMargin = ColRightBalance.ActualWidth < 310 ? 16 : StackSideMargin;

        double width = Math.Max(HomeStack.ActualWidth, ColRightBalance.ActualWidth - sideMargin);

        double height = Math.Max(220, HomeBottomBoundary() - HomeStack.Margin.Top);

        return (width, height);

    }



    private bool ExpandStackFor(string widgetName)

    {

        if (!StackAvailable) return false;

        if (HomeStack.IsOverlayOpen) return true;

        bool favorites = widgetName == "Favorites";

        HomeStack.Select(favorites ? _favoritesDrawer! : _bookmarksDrawer!);

        var (width, height) = StackExpandedSize();

        HomeStack.ExpandTo(width, height);

        _favoritesExpanded = favorites;

        _bookmarksExpanded = !favorites;

        TxtToggleFavorites.Text = favorites ? GetShowLessLabel() : GetShowMoreLabel();

        TxtToggleBookmarks.Text = favorites ? GetShowMoreLabel() : GetShowLessLabel();

        return true;

    }



    private bool ToggleStackFor(string widgetName)

    {

        if (!StackAvailable) return false;

        var drawer = widgetName == "Favorites" ? _favoritesDrawer : _bookmarksDrawer;

        int index = HomeStack.SelectedIndex;

        bool showing = HomeStack.IsExpanded && index >= 0 && index < _stackEntries.Count && ReferenceEquals(_stackEntries[index].View, drawer);

        if (showing) CollapseStack();

        else ExpandStackFor(widgetName);

        return true;

    }



    private void CollapseStack()

    {

        if (!HomeStack.IsExpanded) return;

        _stackAutoExpandedForFolder = false;

        HomeStack.Collapse();

        _favoritesExpanded = false;

        _bookmarksExpanded = false;

        TxtToggleFavorites.Text = GetShowMoreLabel();

        TxtToggleBookmarks.Text = GetShowMoreLabel();

    }



    private readonly FolderSheetHost _startMenuHost = new() { HasWallpaperBlur = true };

    private List<DrawerGroup> _favoriteGroups = new();

    private List<DrawerGroup> _bookmarkGroups = new();



    private void BuildStartMenu()

    {

        _startMenuHost.CornerRadius = new CornerRadius(0);

        _startMenuHost.Underlays.Add(GridHomeLayout);

        _startMenuHost.Underlays.Add(PnlBatteryPill);

        _startMenuHost.Underlays.Add(BtnHomeSettings);

        _startMenuHost.Underlays.Add(PnlBottomRightButtons);

        Panel.SetZIndex(_startMenuHost, 100);

        _startMenuHost.Closed += () =>
        {
            if (_searchMode == "Widgets")
            {
                SetSearchMode("Search", false);
            }
        };
        RootHomeGrid.Children.Add(_startMenuHost);
        BuildUtilitiesMenu();

    }

    private readonly FolderSheetHost _utilitiesMenuHost = new() { HasWallpaperBlur = true };
    private UtilitiesBigMenuView? _utilitiesBigMenuView;

    private void BuildUtilitiesMenu()
    {
        _utilitiesMenuHost.CornerRadius = new CornerRadius(0);
        _utilitiesMenuHost.Underlays.Add(GridHomeLayout);
        _utilitiesMenuHost.Underlays.Add(PnlBatteryPill);
        _utilitiesMenuHost.Underlays.Add(BtnHomeSettings);
        if (BtnBottomUtilities != null) _utilitiesMenuHost.Underlays.Add(BtnBottomUtilities);
        _utilitiesMenuHost.Underlays.Add(PnlBottomRightButtons);
        Panel.SetZIndex(_utilitiesMenuHost, 102);

        _utilitiesMenuHost.Closed += () =>
        {
            if (_searchMode == "Utilities")
            {
                SetSearchMode("Search", false);
            }
        };
        RootHomeGrid.Children.Add(_utilitiesMenuHost);
    }

    public void OpenUtilitiesBigMenu(FrameworkElement? origin = null)
    {
        if (_utilitiesBigMenuView == null)
        {
            _utilitiesBigMenuView = new UtilitiesBigMenuView(this);
            _utilitiesBigMenuView.CloseRequested += () => _utilitiesMenuHost.Close();
        }

        Rect bounds = new Rect(0, 0, 1, 1);
        var anchor = origin ?? BtnBottomUtilities ?? (FrameworkElement)this;
        if (anchor != null && anchor.IsLoaded)
        {
            try
            {
                bounds = anchor.TransformToAncestor(RootHomeGrid).TransformBounds(new Rect(0, 0, anchor.ActualWidth, anchor.ActualHeight));
            }
            catch { }
        }

        _utilitiesBigMenuView.RefreshCatalog();
        _utilitiesMenuHost.Open(_utilitiesBigMenuView, bounds);
    }

    private void BtnBottomWidgets_Click(object sender, RoutedEventArgs e)
    {
        OpenWidgetBoardMenu(BtnBottomWidgets);
    }

    private void BtnBottomUtilities_Click(object sender, RoutedEventArgs e)
    {
        OpenUtilitiesBigMenu(BtnBottomUtilities);
    }

    private void BtnHomeUtilities_Click(object sender, RoutedEventArgs e)
    {
        OpenUtilitiesBigMenu(BtnBottomUtilities);
    }

    public void UpdateSidebarMargin(double sidebarWidth)
    {
        if (_startMenuHost != null)
        {
            _startMenuHost.Margin = new Thickness(0, 0, Math.Max(0, sidebarWidth), 0);
        }
    }

    private void OpenStartMenu(bool favorites, FrameworkElement? origin)

    {

        var view = new StartMenuView(favorites ? "Favorites" : "Bookmarks");

        view.SetGroups(favorites ? _favoriteGroups : _bookmarkGroups);

        view.CloseRequested += () => _startMenuHost.Close();

        view.ItemActivated += item =>

        {

            _startMenuHost.Close();

            DrawerItem_Activated(item);

        };

        Rect bounds = new Rect(0, 0, 1, 1);

        if (origin != null && origin.IsLoaded)

            bounds = origin.TransformToAncestor(RootHomeGrid).TransformBounds(new Rect(0, 0, origin.ActualWidth, origin.ActualHeight));

        if (Window.GetWindow(this) is MainWindow mw)
        {
            UpdateSidebarMargin(mw.GetVisibleSidebarWidth());
        }

        _startMenuHost.Open(view, bounds);

    }



    private FolderDrawerView? _favoritesDrawer;

    private FolderDrawerView? _bookmarksDrawer;



    private static System.Windows.Media.ImageSource? DrawerIconOf(PinItem pin)

    {

        try

        {

            var res = new PinIconConverter().Convert(pin, typeof(System.Windows.Media.ImageSource), null!, System.Globalization.CultureInfo.InvariantCulture);

            if (res is System.Windows.Media.ImageSource img) return img;

            if (res is string uriStr && Uri.TryCreate(uriStr, UriKind.Absolute, out var uri))

            {

                var bmp = new System.Windows.Media.Imaging.BitmapImage();

                bmp.BeginInit();

                bmp.UriSource = uri;

                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;

                bmp.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;

                bmp.EndInit();

                return bmp;

            }

        }

        catch { }

        return null;

    }



    private void UpdateFavoritesDrawer()

    {

        if (_favoritesDrawer == null) return;

        var groupsMap = new Dictionary<string, List<DrawerItem>>(StringComparer.OrdinalIgnoreCase);



        var pins = SettingsService.Current.PinnedUrls ?? new List<PinItem>();

        if (_favoritesFullView is ICollectionView view && view.Cast<object>().Any())

        {

            pins = view.Cast<PinItem>().ToList();

        }



        foreach (var pin in pins)

        {

            string cat = string.IsNullOrWhiteSpace(pin.Category) ? "General" : pin.Category.Trim();

            if (!groupsMap.TryGetValue(cat, out var list))

            {

                list = new List<DrawerItem>();

                groupsMap[cat] = list;

            }

            list.Add(new DrawerItem

            {

                Name = pin.Name,

                Emoji = pin.IconEmoji,

                IconProvider = string.IsNullOrEmpty(pin.IconEmoji) ? () => DrawerIconOf(pin) : null,

                Source = pin

            });

        }



        var groups = groupsMap

            .Where(kvp => kvp.Value.Count > 0)

            .OrderBy(kvp => kvp.Key.Equals("General", StringComparison.OrdinalIgnoreCase) ? 0 : 1)

            .ThenBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)

            .Select(kvp => new DrawerGroup { Name = kvp.Key, Items = kvp.Value })

            .ToList();



        _favoriteGroups = groups;

        _favoritesDrawer.SetGroups(groups);

        ApplyCenterCards(true, groups);

        SyncBuiltinStackPages();

    }



    private void UpdateBookmarksDrawer()

    {

        if (_bookmarksDrawer == null) return;

        var groupsMap = new Dictionary<string, List<DrawerItem>>(StringComparer.OrdinalIgnoreCase);



        var bookmarks = BookmarkService.Items ?? new List<BookmarkItem>();

        if (_bookmarksFullView is ICollectionView view && view.Cast<object>().Any())

        {

            bookmarks = view.Cast<BookmarkItem>().ToList();

        }



        string groupingMode = SettingsService.Current.HomeBookmarkGrouping;

        if (groupingMode == "Single")

        {

            var items = bookmarks.Select(bookmark => new DrawerItem

            {

                Name = bookmark.Name,

                IconProvider = () => DrawerIconOf(bookmark.AsPin),

                Source = bookmark

            }).ToList();

            if (items.Count > 0)

                groupsMap["Bookmarks"] = items;

        }

        else

        {

            var domainCounts = bookmarks

                .GroupBy(b => DomainOf(b.Url))

                .ToDictionary(g => g.Key, g => g.Count());



            foreach (var bookmark in bookmarks)

            {

                string groupKey = !string.IsNullOrWhiteSpace(bookmark.GroupKey)

                    ? bookmark.GroupKey.Trim()

                    : (domainCounts.TryGetValue(DomainOf(bookmark.Url), out int count) && count > 1 ? DomainOf(bookmark.Url) : "Bookmarks");

                if (string.IsNullOrWhiteSpace(groupKey)) groupKey = "Bookmarks";



                if (!groupsMap.TryGetValue(groupKey, out var list))

                {

                    list = new List<DrawerItem>();

                    groupsMap[groupKey] = list;

                }

                list.Add(new DrawerItem

                {

                    Name = bookmark.Name,

                    IconProvider = () => DrawerIconOf(bookmark.AsPin),

                    Source = bookmark

                });

            }

        }



        var groups = groupsMap

            .Where(kvp => kvp.Value.Count > 0)

            .OrderBy(kvp => kvp.Key.Equals("Bookmarks", StringComparison.OrdinalIgnoreCase) || kvp.Key.Equals("Other", StringComparison.OrdinalIgnoreCase) ? 1 : 0)

            .ThenByDescending(kvp => kvp.Value.Count)

            .ThenBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)

            .Select(kvp => new DrawerGroup { Name = kvp.Key, Items = kvp.Value })

            .ToList();



        _bookmarkGroups = groups;

        _bookmarksDrawer.SetGroups(groups);

        ApplyCenterCards(false, groups);

        SyncBuiltinStackPages();

    }



    private void BuildCenterSheet()

    {

        _centerSheet.Margin = new Thickness(-15, 16, -15, -15);

        _centerSheet.CornerRadius = SearchBoxBorder.CornerRadius;

        Grid.SetRowSpan(_centerSheet, 2);

        Panel.SetZIndex(_centerSheet, 50);

        GridFavBookmarksIsland.Children.Add(_centerSheet);

        _centerSheet.Underlays.Add(PnlFavoritesContainer);

        _centerSheet.Underlays.Add(PnlBookmarksContainer);

    }



    private void CardSheet_Requested(DrawerGroup group, FolderCardView source)
    {
        _activeOpenFolder = group.Name;

        var view = new OpenFolderView(group);

        view.CloseRequested += () => _centerSheet.Close();

        view.ItemActivated += item =>

        {

            _centerSheet.Close();

            DrawerItem_Activated(item);

        };

        Point host = _centerSheet.TranslatePoint(new Point(0, 0), GridFavBookmarksIsland);

        Rect bounds = source.ClusterBounds(GridFavBookmarksIsland);

        _centerSheet.Open(view, new Rect(bounds.X - host.X, bounds.Y - host.Y, bounds.Width, bounds.Height));

    }



    private void CardFolder_Requested(DrawerGroup group, FolderCardView source)

    {

        if (!StackAvailable) return;

        DrawerFolder_Requested(group, new Rect(0, 0, HomeStack.ActualWidth, HomeStack.ActualHeight));

    }



    private void ApplyCenterCards(bool favorites, List<DrawerGroup> groups)

    {

        var scroller = favorites ? ScvFavorites : ScvBookmarks;

        var items = favorites ? IcnColumns : IcnBookmarks;

        var host = favorites ? _favoriteCards : _bookmarkCards;

        if (scroller == null || items == null) return;

        bool cards = !_inFocusMode && groups.Count > 0 && FolderFor(items);

        FrameworkElement target = cards ? host : items;

        bool changed = !ReferenceEquals(scroller.Content, target);

        if (cards) host.SetGroups(groups);

        if (changed) scroller.Content = target;

        if (changed || cards) ApplyScrollCap();

    }



    private void DrawerFolder_Requested(DrawerGroup group, Rect origin)
    {
        _activeOpenFolder = group.Name;

        if (!HomeStack.IsExpanded && (group.Items.Count > 6 || HomeStack.ActualWidth < 340))

        {

            var (w, h) = StackExpandedSize();

            HomeStack.ExpandTo(w, h);

            _stackAutoExpandedForFolder = true;

        }

        var view = new OpenFolderView(group);

        view.CloseRequested += () =>

        {

            HomeStack.CloseOverlay();

            if (_stackAutoExpandedForFolder) CollapseStack();

        };

        view.ItemActivated += item =>

        {

            HomeStack.CloseOverlay();

            if (_stackAutoExpandedForFolder) CollapseStack();

            DrawerItem_Activated(item);

        };

        if (SettingsService.Current.HomeFolderOpenMode == "InPlace") HomeStack.ShowInPlace(view, origin);

        else HomeStack.ShowOverlay(view);

    }



    private void DrawerItem_Activated(DrawerItem item)

    {

        if (item.Source is PinItem pin && !string.IsNullOrWhiteSpace(pin.Url))

        {

            pin.OpenCount++;

            pin.LastOpened = DateTime.Now;

            SettingsService.Save();

            NavigateRequested?.Invoke(pin.Url);

        }

        else if (item.Source is BookmarkItem bookmark && !string.IsNullOrWhiteSpace(bookmark.Url))

        {

            BookmarkService.RecordOpen(bookmark);

            NavigateRequested?.Invoke(bookmark.Url);

        }

    }



    private void UpdateClockWeatherAdaptation(double cwScale, double totalHeight, double totalWidth)

    {

        var s = SettingsService.Current;

        bool isLowHeight = totalHeight > 0 && totalHeight < 640;

        bool isUltraLowHeight = totalHeight > 0 && totalHeight < 520;

        bool isNarrowWidth = totalWidth > 0 && totalWidth < 680;



        // Dynamic spacing adaptation based on scale & height

        double calMarginTop = Math.Round(Math.Clamp(6.0 * cwScale, 2.0, 14.0));

        PnlCalendar.Margin = new Thickness(0, calMarginTop, 0, 0);



        double weatherMarginTop = Math.Round(Math.Clamp(3.0 * cwScale, 0.0, 6.0));

        TblWeather.Margin = new Thickness(2, weatherMarginTop, 0, 0);



        // Date is always preserved under weather widget as it takes minimal vertical space

        if (PnlCalendar != null)

        {

            PnlCalendar.Visibility = s.HomeShowCalendarWidget ? Visibility.Visible : Visibility.Collapsed;

        }

        if (PnlCalendarDate != null)

        {

            PnlCalendarDate.Visibility = Visibility.Visible;

            if (isUltraLowHeight)

                TblCalendarDate.FontSize = 16;

            else if (isNarrowWidth || isLowHeight)

                TblCalendarDate.FontSize = 18;

            else

                TblCalendarDate.FontSize = 20;

        }



        // Calendar events take lots of space; hide events in narrow or low height

        if (PnlCalendarEvents != null)

        {

            bool showEvents = s.HomeShowCalendarWidget && !isUltraLowHeight && !isNarrowWidth && !isLowHeight && cwScale >= 0.75;

            PnlCalendarEvents.Visibility = showEvents ? Visibility.Visible : Visibility.Collapsed;

        }



        // Adaptive typography

        if (isUltraLowHeight)

        {

            TblClock.FontSize = 48;

            TblWeather.FontSize = 22;

            if (TblWeatherCity != null) TblWeatherCity.Visibility = Visibility.Collapsed;

        }

        else if (isNarrowWidth)

        {

            TblClock.FontSize = 54;

            TblWeather.FontSize = 24;

            if (TblWeatherCity != null && s.HomeShowWeather)

                TblWeatherCity.Visibility = Visibility.Visible;

        }

        else

        {

            TblClock.FontSize = 62;

            TblWeather.FontSize = 28;

            if (TblWeatherCity != null && s.HomeShowWeather)

                TblWeatherCity.Visibility = isLowHeight ? Visibility.Collapsed : Visibility.Visible;

        }

    }



    private void UpdateClockWeatherIslandBounds()

    {

        if (ClockWeatherIslandBorder == null || PnlClockWeather == null) return;

        if (PnlClockWeather.ActualWidth <= 0 || PnlClockWeather.ActualHeight <= 0)
        {
            PnlClockWeather.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (PnlClockWeather.DesiredSize.Width <= 0) return;
        }



        double totalWidth = RootHomeGrid.ActualWidth > 0 ? RootHomeGrid.ActualWidth : ActualWidth;

        int nwMode = SettingsService.Current.NarrowWindowMode;

        int nwThreshold = Math.Max(400, SettingsService.Current.NarrowWindowThresholdPx);

        bool isNarrow = nwMode == 2 || (nwMode == 1 && totalWidth < nwThreshold) || totalWidth < 760;



        if (isNarrow)

        {

            ClockWeatherIslandBorder.Opacity = 0;

            ClockWeatherIslandBorder.Visibility = Visibility.Collapsed;

            if (SearchBlurPill != null)

            {

                SearchBlurPill.Opacity = 0;

                SearchBlurPill.Visibility = Visibility.Collapsed;

            }

            return;

        }



        ClockWeatherIslandBorder.Visibility = Visibility.Visible;

        if (SearchBlurPill != null) SearchBlurPill.Visibility = Visibility.Visible;



        double maxChildW = 0.0;
        if (PnlClockWeather is Panel cwPanel)
        {
            foreach (UIElement child in cwPanel.Children)
            {
                if (child.Visibility == Visibility.Visible && child is FrameworkElement fe)
                {
                    double cw = fe.ActualWidth > 0 ? fe.ActualWidth : fe.DesiredSize.Width;
                    maxChildW = Math.Max(maxChildW, cw);
                }
            }
        }
        double rawContentW = Math.Max(PnlClockWeather.ActualWidth, Math.Max(PnlClockWeather.DesiredSize.Width, maxChildW));
        double neededW = rawContentW + ClockWeatherIslandPaddingH * 2;
        double islandWidth = SnapClockIslandWidth(neededW);
        double islandHeight = PnlClockWeather.ActualHeight + ClockWeatherIslandPaddingV * 2;

        ClockWeatherIslandBorder.Width = islandWidth;
        ClockWeatherIslandBorder.Height = islandHeight;

        double left = Math.Max(0, PnlClockWeather.Margin.Left - ClockWeatherIslandPaddingH);
        double top = Math.Max(0, PnlClockWeather.Margin.Top - ClockWeatherIslandPaddingV);

        var islandMargin = new Thickness(left, top, 0, 0);

        ClockWeatherIslandBorder.Margin = islandMargin;

        if (SearchBlurPill != null)

        {

            SearchBlurPill.Margin = islandMargin;

            SearchBlurPill.Width = islandWidth;

            SearchBlurPill.Height = islandHeight;

        }

        if (ClockWeatherHitOverlay != null)

        {

            ClockWeatherHitOverlay.Margin = islandMargin;

            ClockWeatherHitOverlay.Width = islandWidth;

        }



        if (ZoneClockMode != null)

        {

            ZoneClockMode.Width = TblClock.ActualWidth;

            ZoneClockMode.Height = TblClock.ActualHeight;

            Canvas.SetLeft(ZoneClockMode, ClockWeatherIslandPadding);

            Canvas.SetTop(ZoneClockMode, ClockWeatherIslandPadding);

        }

        if (ZoneWeatherPopup != null)

        {

            ZoneWeatherPopup.Width = Math.Max(TblWeather.ActualWidth, TblWeatherCity.ActualWidth) + 20;

            ZoneWeatherPopup.Height = TblWeather.ActualHeight + TblWeatherCity.ActualHeight + 10;

            Canvas.SetLeft(ZoneWeatherPopup, ClockWeatherIslandPadding);

            Canvas.SetTop(ZoneWeatherPopup, ClockWeatherIslandPadding + TblClock.ActualHeight);

        }

        if (ZoneCalendar != null && PnlCalendar.Visibility == Visibility.Visible)

        {

            ZoneCalendar.Width = PnlCalendar.ActualWidth;

            ZoneCalendar.Height = PnlCalendar.ActualHeight;

            Canvas.SetLeft(ZoneCalendar, ClockWeatherIslandPadding);

            try

            {

                var t = PnlCalendar.TransformToVisual(PnlClockWeather);

                Canvas.SetTop(ZoneCalendar, t.Transform(new Point(0, 0)).Y + ClockWeatherIslandPadding);

            }

            catch { }

        }



        if (ZoneMedia != null && PnlMedia.Visibility == Visibility.Visible)

        {

            ZoneMedia.Width = Math.Max(MediaTitleClip.ActualWidth, TblMediaArtist.ActualWidth);

            ZoneMedia.Height = TblMediaTitle.ActualHeight + (TblMediaArtist.Visibility == Visibility.Visible ? TblMediaArtist.ActualHeight : 0);

            Canvas.SetLeft(ZoneMedia, ClockWeatherIslandPadding);

            try

            {

                var t = PnlMedia.TransformToVisual(PnlClockWeather);

                Canvas.SetTop(ZoneMedia, t.Transform(new Point(0, 0)).Y + ClockWeatherIslandPadding);

            }

            catch { }

        }



        if (ClockWeatherHitOverlay != null)

        {

            double overlayHeight = PnlClockWeather.ActualHeight;

            if (PnlMedia.Visibility == Visibility.Visible && PnlMediaButtons != null)

            {

                try

                {

                    var t = PnlMediaButtons.TransformToVisual(PnlClockWeather);

                    overlayHeight = t.Transform(new Point(0, 0)).Y;

                }

                catch { }

            }

            ClockWeatherHitOverlay.Height = overlayHeight + ClockWeatherIslandPadding * 2;

        }

        _homeGlass?.Invalidate();

    }



    private void SetClockWeatherIslandVisible(bool visible)

    {

        if (ClockWeatherIslandBorder == null) return;

        double totalWidth = RootHomeGrid.ActualWidth > 0 ? RootHomeGrid.ActualWidth : ActualWidth;

        int nwMode = SettingsService.Current.NarrowWindowMode;

        int nwThreshold = Math.Max(400, SettingsService.Current.NarrowWindowThresholdPx);

        bool isNarrow = nwMode == 2 || (nwMode == 1 && totalWidth < nwThreshold) || totalWidth < 760;



        if (isNarrow) visible = false;



        double target = visible ? 0.85 : 0.0;



        if (visible) UpdateClockWeatherIslandBounds();

        else

        {

            ClockWeatherIslandBorder.Opacity = 0;

            ClockWeatherIslandBorder.Visibility = Visibility.Collapsed;

            if (SearchBlurPill != null)

            {

                SearchBlurPill.Opacity = 0;

                SearchBlurPill.Visibility = Visibility.Collapsed;

            }

            return;

        }



        var duration = TimeSpan.FromMilliseconds(visible ? 260 : 130);

        var ease = new QuadraticEase { EasingMode = visible ? EasingMode.EaseOut : EasingMode.EaseIn };



        if (Math.Abs(ClockWeatherIslandBorder.Opacity - target) >= 0.01)

        {

            var anim = new DoubleAnimation

            {

                To = target,

                Duration = new Duration(duration),

                EasingFunction = ease

            };

            anim.Completed += (_, _) => _homeGlass.Invalidate();

            ClockWeatherIslandBorder.BeginAnimation(UIElement.OpacityProperty, anim);

        }

        if (SearchBlurPill != null) SearchBlurPill.Opacity = target;

    }



    private bool _layoutInactive;



    private double GetMediaTopLeftOffsetY(bool forceLayout)

    {

        if (PnlMedia.Visibility != Visibility.Visible) return 0.0;

        if (forceLayout && IsLoaded) PnlClockWeather.UpdateLayout();

        return -VisualTreeHelper.GetOffset(PnlMedia).Y;

    }



    private void ReanchorInactivityMedia()

    {

        if (!_layoutInactive || PnlMedia.Visibility != Visibility.Visible) return;

        double y = GetMediaTopLeftOffsetY(false);

        if (Math.Abs(MediaTrans.Y - y) < 0.5) return;

        AnimateDouble(MediaTrans, TranslateTransform.YProperty, y, TimeSpan.FromMilliseconds(250), new CubicEase { EasingMode = EasingMode.EaseOut });

    }



    private void ApplyActiveLayoutMatrix(bool useInactivity, TimeSpan? animDuration = null, IEasingFunction? easing = null)

    {

        var activeSet = SettingsService.Current.SavedLayoutSets.FirstOrDefault(l => l.Id == SettingsService.Current.ActiveLayoutSetId);

        if (activeSet == null) return;



        var profile = useInactivity ? activeSet.InactivityLayout : activeSet.NormalLayout;

        if (profile == null || profile.Widgets.Count == 0) return;



        SetClockWeatherIslandVisible(!useInactivity && !_inEditMode && _isContentVisible);

        _layoutInactive = useInactivity;



        var map = new Dictionary<string, (UIElement Elem, TranslateTransform? Trans, ScaleTransform? Scale)>

        {

            { "ClockWeather", (PnlClockWeatherSub, ClockTrans, ClockScale) },

            { "Calendar", (PnlCalendar, CalendarTrans, CalendarScale) },

            { "Events", (PnlCalendarEvents, EventsTrans, EventsScale) },

            { "Downloads", (PnlDownloads, DownloadsTrans, DownloadsScale) },

            { "VpnAdBlock", (PnlVpnAdBlock, VpnAdBlockTrans, VpnAdBlockScale) },

            { "Media", (PnlMedia, MediaTrans, MediaScale) },

            { "Favorites", (PnlFavoritesContainer, null, null) },

            { "Bookmarks", (PnlBookmarksContainer, null, null) }

        };



        double col0Center = RootHomeGrid.ActualWidth * 0.22;

        double col1Center = RootHomeGrid.ActualWidth * 0.50;

        double col2Center = RootHomeGrid.ActualWidth * 0.78;



        foreach (var wp in profile.Widgets)

        {

            if (!map.TryGetValue(wp.WidgetId, out var tuple)) continue;



            double targetX = 0, targetY = 0;

            double targetScale = useInactivity ? 1.15 : 1.0;



            if (useInactivity && tuple.Trans != null && tuple.Scale != null)

            {

                double centerBase = wp.Column == 0 ? col0Center : (wp.Column == 2 ? col2Center : col1Center);

                targetX = centerBase - col0Center;

                targetY = wp.Row * 110.0;

                if (wp.WidgetId == "Media")

                {

                    targetX = 0;

                    targetY = GetMediaTopLeftOffsetY(true);

                }



                if (animDuration.HasValue && easing != null)

                {

                    AnimateDouble(tuple.Trans, TranslateTransform.XProperty, targetX, animDuration.Value, easing);

                    AnimateDouble(tuple.Trans, TranslateTransform.YProperty, targetY, animDuration.Value, easing);

                    AnimateDouble(tuple.Scale, ScaleTransform.ScaleXProperty, targetScale, animDuration.Value, easing);

                    AnimateDouble(tuple.Scale, ScaleTransform.ScaleYProperty, targetScale, animDuration.Value, easing);

                }

                else

                {

                    tuple.Trans.X = targetX;

                    tuple.Trans.Y = targetY;

                    tuple.Scale.ScaleX = targetScale;

                    tuple.Scale.ScaleY = targetScale;

                }

            }

            else

            {

                if (tuple.Trans != null && tuple.Scale != null)

                {

                    if (animDuration.HasValue && easing != null)

                    {

                        AnimateDouble(tuple.Trans, TranslateTransform.XProperty, 0.0, animDuration.Value, easing);

                        AnimateDouble(tuple.Trans, TranslateTransform.YProperty, 0.0, animDuration.Value, easing);

                        AnimateDouble(tuple.Scale, ScaleTransform.ScaleXProperty, 1.0, animDuration.Value, easing);

                        AnimateDouble(tuple.Scale, ScaleTransform.ScaleYProperty, 1.0, animDuration.Value, easing);

                    }

                    else

                    {

                        tuple.Trans.X = 0;

                        tuple.Trans.Y = 0;

                        tuple.Scale.ScaleX = 1.0;

                        tuple.Scale.ScaleY = 1.0;

                    }

                }

            }

        }



        _homeGlass.Invalidate();

    }







    private void Widget_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (!_inEditMode) return;

        _dragStartPoint = e.GetPosition(this);

        _draggedWidget = sender as UIElement;

    }



    private void Widget_MouseMove(object sender, MouseEventArgs e)

    {

        if (!_inEditMode || e.LeftButton != MouseButtonState.Pressed || _draggedWidget == null) return;

        Point current = e.GetPosition(this);

        if (Math.Abs(current.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||

            Math.Abs(current.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)

        {

            string? tag = (_draggedWidget as FrameworkElement)?.Tag as string;

            if (tag == "WeatherOverlay") tag = "ClockWeather";

            

            if (!string.IsNullOrEmpty(tag))

            {

                DragDrop.DoDragDrop(_draggedWidget, new DataObject("WidgetId", tag), DragDropEffects.Move);

            }

        }

    }



    private void EditModeOverlay_DragOver(object sender, DragEventArgs e)

    {

        if (!e.Data.GetDataPresent("WidgetId"))

        {

            e.Effects = DragDropEffects.None;

            return;

        }

        e.Effects = DragDropEffects.Move;



        Point p = e.GetPosition(RootHomeGrid);

        double w = RootHomeGrid.ActualWidth;

        double h = RootHomeGrid.ActualHeight;



        int col = p.X < w * 0.33 ? 0 : (p.X > w * 0.66 ? 2 : 1);

        int row = p.Y < h * 0.33 ? 0 : (p.Y > h * 0.66 ? 2 : 1);



        double cellW = w / 3.0;

        double cellH = h / 3.0;



        DropIndicatorBorder.Width = cellW - 20;

        DropIndicatorBorder.Height = cellH - 20;

        DropIndicatorBorder.Margin = new Thickness(col * cellW + 10, row * cellH + 10, 0, 0);

        DropIndicatorBorder.Visibility = Visibility.Visible;

    }



    private void EditModeOverlay_Drop(object sender, DragEventArgs e)

    {

        DropIndicatorBorder.Visibility = Visibility.Collapsed;

        if (!e.Data.GetDataPresent("WidgetId")) return;

        string? widgetId = e.Data.GetData("WidgetId") as string;

        if (string.IsNullOrEmpty(widgetId)) return;



        Point p = e.GetPosition(RootHomeGrid);

        int col = p.X < RootHomeGrid.ActualWidth * 0.33 ? 0 : (p.X > RootHomeGrid.ActualWidth * 0.66 ? 2 : 1);

        int row = p.Y < RootHomeGrid.ActualHeight * 0.33 ? 0 : (p.Y > RootHomeGrid.ActualHeight * 0.66 ? 2 : 1);



        var activeSet = SettingsService.Current.SavedLayoutSets.FirstOrDefault(l => l.Id == SettingsService.Current.ActiveLayoutSetId);

        if (activeSet != null)

        {

            var profile = _editingInactivityLayout ? activeSet.InactivityLayout : activeSet.NormalLayout;

            var target = profile.Widgets.FirstOrDefault(w => w.WidgetId == widgetId);

            if (target != null)

            {

                target.Column = col;

                target.Row = row;

            }

            else

            {

                profile.Widgets.Add(new WidgetPosition { WidgetId = widgetId, Column = col, Row = row });

            }

            SettingsService.Save();

            ApplyActiveLayoutMatrix(_editingInactivityLayout);

        }

    }



    private void GridHomeLayout_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("HorizonUtilityItem"))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void GridHomeLayout_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("HorizonUtilityItem"))
        {
            if (e.Data.GetData("HorizonUtilityItem") is UtilityItem item)
            {
                if (_searchMode == "Bookmarks")
                {
                    UtilitiesService.Instance.SendToBookmarks(item);
                    RefreshBookmarks();
                }
                else
                {
                    UtilitiesService.Instance.SendToFavorites(item);
                    RefreshFavorites();
                }
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }
    }

    private static T? FindFirstOf<T>(DependencyObject parent) where T : DependencyObject

    {

        int count = VisualTreeHelper.GetChildrenCount(parent);

        for (int i = 0; i < count; i++)

        {

            var child = VisualTreeHelper.GetChild(parent, i);

            if (child is T match) return match;

            var nested = FindFirstOf<T>(child);

            if (nested != null) return nested;

        }

        return null;

    }



    private static T? FindVisualChild<T>(DependencyObject parent, string name) where T : FrameworkElement

    {

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)

        {

            var child = VisualTreeHelper.GetChild(parent, i);

            if (child is T t && t.Name == name) return t;

            var result = FindVisualChild<T>(child, name);

            if (result != null) return result;

        }

        return null;

    }



    private void ContextMenu_Opened(object sender, RoutedEventArgs e)

    {

        if (sender is ContextMenu menu)

        {

            var wallLayer = menu.Template.FindName("WallLayer", menu) as Border;

            var glassHost = menu.Template.FindName("GlassHost", menu) as Grid;

            SetupGlassMenu(menu, wallLayer, glassHost);

        }

    }



    private void Submenu_Opened(object sender, EventArgs e)

    {

        if (sender is System.Windows.Controls.Primitives.Popup popup && popup.Child is FrameworkElement child)

        {

            var wallLayer = FindVisualChild<Border>(child, "WallLayer");

            var glassHost = FindVisualChild<Grid>(child, "GlassHost");

            SetupGlassMenu(popup, wallLayer, glassHost);

        }

    }



    private void SetupGlassMenu(FrameworkElement root, Border? wallLayer, Grid? glassHost)

    {

        if (wallLayer == null || glassHost == null) return;

        

        // Popups operate inside a separate invisible overlay window managed by WPF.

        var win = Window.GetWindow(root) ?? PresentationSource.FromVisual(root)?.RootVisual as Window;

        if (win == null) return;



        var wallBrush = new ImageBrush();

        wallLayer.Background = wallBrush;



        void UpdateBlur()

        {

            bool flat = SettingsService.Current.DisableBlurEffects;

            wallLayer.Effect = flat ? null : new BlurEffect

            {

                Radius = 32,

                KernelType = KernelType.Gaussian,

                RenderingBias = RenderingBias.Performance

            };

        }

        UpdateBlur();



        var unbind = WidgetBackdropService.Bind(win, wallBrush, overlap =>

        {

            if (overlap == null || SettingsService.Current.DisableBlurEffects)

            {

                glassHost.Visibility = Visibility.Collapsed;

                return;

            }

            glassHost.Clip = new RectangleGeometry(overlap.Value);

            glassHost.Visibility = Visibility.Visible;

        });



        Action apply = () => {

            UpdateBlur();

            bool flat = SettingsService.Current.DisableBlurEffects;

            if (flat)

            {

                glassHost.Visibility = Visibility.Collapsed;

            }

            wallLayer.Opacity = (!flat && WeatherBridge.ThemeWallpaper != null)

                ? Math.Clamp(0.55 * SettingsService.Current.BackgroundOpacity, 0.0, 1.0)

                : 0.0;

        };

        

        apply();

        Action handler = () => root.Dispatcher.BeginInvoke(apply);

        WeatherBridge.ThemeUpdated += handler;

        Controls.HomeGlassMotion.BlurSettingChanged += handler;



        if (root is ContextMenu cm)

        {

            RoutedEventHandler? closedHandler = null;

            closedHandler = (s, args) =>

            {

                cm.Closed -= closedHandler;

                WeatherBridge.ThemeUpdated -= handler;

                Controls.HomeGlassMotion.BlurSettingChanged -= handler;

                unbind();

            };

            cm.Closed += closedHandler;

        }

        else if (root is System.Windows.Controls.Primitives.Popup pp)

        {

            EventHandler? closedHandler = null;

            closedHandler = (s, args) =>

            {

                pp.Closed -= closedHandler;

                WeatherBridge.ThemeUpdated -= handler;

                Controls.HomeGlassMotion.BlurSettingChanged -= handler;

                unbind();

            };

            pp.Closed += closedHandler;

        }

    }



    private string GetShowMoreLabel() => "\u25BC " + Horizon.Stealth.Services.LocalizationService.Instance.GetString("Homepage.ShowMore", "Show more").TrimStart('▼', '▲', ' ');

    private string GetShowLessLabel() => "\u25B2 " + Horizon.Stealth.Services.LocalizationService.Instance.GetString("Homepage.ShowLess", "Show less").TrimStart('▼', '▲', ' ');



    private void ApplyLocalization()

    {

        var loc = Horizon.Stealth.Services.LocalizationService.Instance;



        if (TxtHomeSearchPlaceholder != null)

            TxtHomeSearchPlaceholder.Text = loc.GetString("Homepage.SearchPlaceholder", "Search here ...");



        bool isIcon = _switchIconMode == true;

        if (TxtModeFavorites != null)

            TxtModeFavorites.Text = isIcon ? "\u2605" : loc.GetString("Homepage.Favorites", "Favorites");

        if (TxtModeSearch != null)

            TxtModeSearch.Text = isIcon ? "\U0001F50D" : loc.GetString("Common.Search", "Search");

        if (TxtModeBookmarks != null)

            TxtModeBookmarks.Text = isIcon ? "\U0001F516" : loc.GetString("Homepage.Bookmarks", "Bookmarks");

        if (TxtModeCalendar != null)

            TxtModeCalendar.Text = isIcon ? "\U0001F4C5" : loc.GetString("Homepage.Calendar", "Calendar");



        if (SegModeFavorites != null)

            SegModeFavorites.ToolTip = loc.GetString("Homepage.Favorites", "Favorites");

        if (SegModeSearch != null)

            SegModeSearch.ToolTip = loc.GetString("Common.Search", "Search");

        if (SegModeBookmarks != null)

            SegModeBookmarks.ToolTip = loc.GetString("Homepage.Bookmarks", "Bookmarks");

        if (SegModeCalendar != null)

            SegModeCalendar.ToolTip = loc.GetString("Homepage.Calendar", "Calendar");



        if (TxtChangeWallpaper != null)

            TxtChangeWallpaper.Text = loc.GetString("Homepage.ChangeWallpaper", "Change Wallpaper");

        if (BtnChangeWallpaper != null)

            BtnChangeWallpaper.ToolTip = loc.GetString("Homepage.ChangeWallpaper", "Change wallpaper");



        if (TxtToggleFavorites != null)

            TxtToggleFavorites.Text = _favoritesExpanded ? GetShowLessLabel() : GetShowMoreLabel();



        if (TxtToggleBookmarks != null)

            TxtToggleBookmarks.Text = _bookmarksExpanded ? GetShowLessLabel() : GetShowMoreLabel();



        if (_favoritesDrawer != null)

            _favoritesDrawer.Title = loc.GetString("Homepage.Favorites", "Favorites");

        if (_bookmarksDrawer != null)

            _bookmarksDrawer.Title = loc.GetString("Homepage.Bookmarks", "Bookmarks");



        if (RbEditNormal != null)

            RbEditNormal.Content = loc.GetString("Homepage.NormalLayout", "Normal Layout");

        if (RbEditInactivity != null)

            RbEditInactivity.Content = loc.GetString("Homepage.InactivityLayout", "Inactivity Layout");

        if (BtnExitEditMode != null)

            BtnExitEditMode.Content = loc.GetString("Homepage.SaveAndExit", "SAVE & EXIT");

    }



    public void OnSidebarAnimationCompleted()

    {

        ApplyScrollCap();

        ScheduleFallbackCheck();

        UpdateHomeStackVisibility();

        ScheduleStackRestSize();

        UpdateSearchAreaMaxHeight();

        UpdateClockWeatherIslandBounds();

        UpdateSearchAreaLayout();

    }

}

