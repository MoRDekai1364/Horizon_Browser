using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Controls;

public sealed class DrawerItem
{
    public string Name { get; init; } = "";
    public string Emoji { get; init; } = "";
    public Func<ImageSource?>? IconProvider { get; init; }

    private ImageSource? _icon;
    private bool _iconResolved;

    public ImageSource? Icon
    {
        get
        {
            if (!_iconResolved && _icon == null && IconProvider != null)
            {
                _iconResolved = true;
                _icon = IconProvider();
            }
            return _icon;
        }
        init
        {
            _icon = value;
            _iconResolved = value != null;
        }
    }

    public object? Source { get; init; }
}

public sealed class DrawerGroup
{
    public string Name { get; init; } = "";
    public List<DrawerItem> Items { get; init; } = new();
}

public sealed class OpenFolderView : UserControl
{
    private const double Tile = 64;
    private const double IconSize = 40;
    private const double MinCell = 84;
    private const double LabelH = 18;
    private const double RowGap = 10;
    private const double RowH = Tile + 6 + LabelH + RowGap;
    private const double DotsH = PagerDots.Cell;
    private const int AnimationMs = 300;

    private readonly DrawerGroup _group;
    private readonly Grid _viewport;
    private readonly StackPanel _strip;
    private readonly TranslateTransform _slide = new();
    private readonly PagerDots _dots;
    private readonly DispatcherTimer _timer;

    private int _page;
    private int _pageCount;
    private double _pageWidth;
    private bool _animating;
    private int _relayouts;
    private int _cols = 1;
    private int _perPage = 1;
    private double _cellWidth = MinCell;
    private double _activeTile = Tile;
    private double _activeIcon = IconSize;
    private double _activeRowGap = RowGap;

    public event Action<DrawerItem>? ItemActivated;
    public event Action? CloseRequested;

    public string DebugInfo()
    {
        return $"page={_page}/{_pageCount} slideX={_slide.X:0} strip={_strip.Children.Count} viewport={_viewport.ActualWidth:0}x{_viewport.ActualHeight:0}";
    }

    public OpenFolderView(DrawerGroup group)
    {
        HomeGlass.SetExclude(this, true);
        _group = group;

        var title = new TextBlock
        {
            Text = group.Name,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(36, 0, 36, 0)
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");

        var closeGlyph = new TextBlock
        {
            Text = "\u2715",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        closeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");
        var close = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "Close",
            Child = closeGlyph
        };
        close.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            CloseRequested?.Invoke();
        };

        var backGlyph = new TextBlock
        {
            Text = "\u2039",
            FontSize = 20,
            Margin = new Thickness(0, -3, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        backGlyph.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");
        var back = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "Back",
            Child = backGlyph
        };
        back.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            CloseRequested?.Invoke();
        };

        title.Margin = new Thickness(8, 0, 8, 0);

        var header = new Grid { Height = 36, Margin = new Thickness(0, 0, 0, 14) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(back, 0);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(close, 2);

        header.Children.Add(back);
        header.Children.Add(title);
        header.Children.Add(close);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseRequested?.Invoke();
                e.Handled = true;
            }
        };

        _strip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = _slide
        };
        _viewport = new Grid { ClipToBounds = true };
        _viewport.Children.Add(_strip);

        _dots = new PagerDots(Orientation.Horizontal)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Hidden
        };
        _dots.PageRequested += GoTo;

        var layout = new Grid { Margin = new Thickness(16) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DotsH) });
        Grid.SetRow(header, 0);
        Grid.SetRow(_viewport, 1);
        Grid.SetRow(_dots, 2);
        layout.Children.Add(header);
        layout.Children.Add(_viewport);
        layout.Children.Add(_dots);
        Content = layout;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Relayout();
        };
        _viewport.SizeChanged += (_, _) =>
        {
            if (_pageCount == 0)
            {
                Relayout();
            }
            else
            {
                _timer.Stop();
                _timer.Start();
            }
        };
        PreviewMouseWheel += Folder_PreviewMouseWheel;
    }

    private void Relayout()
    {
        double width = _viewport.ActualWidth;
        double height = _viewport.ActualHeight;
        if (width <= 0 || height <= 0) return;

        int count = _group.Items.Count;
        if (count == 0)
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _animating = false;
            _strip.Children.Clear();
            _pageWidth = width;
            _pageCount = 0;
            _page = 0;
            _slide.X = 0;
            UpdateDots();
            return;
        }

        bool dense = count > 24 || width < 360 || height < 260;
        _activeTile = dense ? 56 : Tile;
        _activeIcon = dense ? 34 : IconSize;
        _activeRowGap = dense ? 8 : RowGap;
        double minCell = dense ? 74 : MinCell;
        double rowH = _activeTile + 6 + LabelH + _activeRowGap;

        _cols = Math.Max(1, (int)Math.Floor(width / minCell));
        _cellWidth = width / _cols;
        int rows = Math.Max(1, (int)Math.Floor(height / rowH));
        _perPage = Math.Max(1, _cols * rows);

        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        _animating = false;
        _strip.Children.Clear();
        _pageWidth = width;
        int targetPages = Math.Max(1, (int)Math.Ceiling(count / (double)_perPage));
        _relayouts++;

        for (int p = 0; p < targetPages; p++)
        {
            int start = p * _perPage;
            if (start >= count) break;
            int end = Math.Min(start + _perPage, count);
            if (start >= end) break;

            var rowsHost = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            for (int rowStart = start; rowStart < end; rowStart += _cols)
            {
                var rowPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                int rowEnd = Math.Min(rowStart + _cols, end);
                for (int i = rowStart; i < rowEnd; i++)
                    rowPanel.Children.Add(BuildTile(_group.Items[i], _cellWidth));

                if (rowPanel.Children.Count > 0)
                    rowsHost.Children.Add(rowPanel);
            }

            var scroll = new ScrollViewer
            {
                Width = width,
                Height = height,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Content = rowsHost
            };
            _strip.Children.Add(scroll);
        }

        _pageCount = _strip.Children.Count;
        _page = Math.Clamp(_page, 0, Math.Max(0, _pageCount - 1));
        _slide.X = -_page * width;
        UpdateDots();
    }

    private FrameworkElement BuildTile(DrawerItem item, double cell)
    {
        var tile = new Border
        {
            Width = _activeTile,
            Height = _activeTile,
            CornerRadius = new CornerRadius(_activeTile < 60 ? 14 : 16),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipToBounds = true,
            Child = TileFallback.Glyph(item, _activeIcon)
        };
        TileFallback.Paint(tile, item);

        var label = new TextBlock
        {
            Text = item.Name,
            FontSize = 12,
            Height = LabelH,
            Opacity = 0.9,
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Math.Max(1, cell - 8)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");

        var holder = new StackPanel
        {
            Width = cell,
            Margin = new Thickness(0, _activeRowGap / 2, 0, _activeRowGap / 2),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = item.Name
        };
        holder.Children.Add(tile);
        holder.Children.Add(label);
        Point dragStartPt = new();
        holder.PreviewMouseLeftButtonDown += (_, e) => { dragStartPt = e.GetPosition(null); };
        holder.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                var diff = dragStartPt - e.GetPosition(null);
                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    var data = new DataObject("HorizonDragItem", item.Source ?? item);
                    DragDrop.DoDragDrop(holder, data, DragDropEffects.Move);
                }
            }
        };
        holder.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ItemActivated?.Invoke(item);
        };
        return holder;
    }

    private void UpdateDots()
    {
        if (_pageCount <= 1)
        {
            _dots.Visibility = Visibility.Hidden;
            return;
        }

        _dots.Visibility = Visibility.Visible;
        _dots.SetState(_pageCount, _page);
    }

    private void GoTo(int target)
    {
        target = Math.Clamp(target, 0, Math.Max(_pageCount - 1, 0));
        if (target == _page || _animating) return;

        _page = target;
        UpdateDots();
        _animating = true;
        var animation = new DoubleAnimation(-_page * _pageWidth, TimeSpan.FromMilliseconds(AnimationMs))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Completed += (_, _) =>
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _slide.X = -_page * _pageWidth;
            _animating = false;
        };
        _slide.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void Folder_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        bool isCtrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        if (isCtrl)
        {
            // Ctrl + scroll: Horizontal paging ONLY across pages
            if (_pageCount <= 1) return;
            e.Handled = true;
            if (e.Delta < 0) GoTo(_page + 1);
            else GoTo(_page - 1);
            return;
        }

        e.Handled = true;
        // Normal scroll (wheel alone): scrolls ONLY vertically within current page
        ScrollViewer? currentScroll = (_page >= 0 && _page < _strip.Children.Count)
            ? _strip.Children[_page] as ScrollViewer
            : null;

        if (currentScroll != null && currentScroll.ScrollableHeight > 0)
        {
            double step = 48.0;
            double target = currentScroll.VerticalOffset - (e.Delta > 0 ? step : -step);
            currentScroll.ScrollToVerticalOffset(Math.Clamp(target, 0, currentScroll.ScrollableHeight));
        }
    }
}

public sealed class FolderDrawerView : UserControl
{
    private const int MinN = 3;
    private const int MaxN = 6;
    private const int OneRowMax = FolderCardView.OneRowMax;
    private int _sizeEvents;
    private int _relayoutDone;
    private const double DotsH = PagerDots.Cell;
    private const int AnimationMs = 300;

    private readonly TextBlock _title;
    private readonly Grid _viewport;
    private readonly StackPanel _strip;
    private readonly TranslateTransform _slide = new();
    private readonly PagerDots _dots;
    private readonly DispatcherTimer _timer;

    private List<DrawerGroup> _groups = new();
    private (int[] Sizes, List<List<List<int>>> Pages, bool Paged) _currentPlan;
    private int _page;
    private int _pageCount;
    private double _pageWidth;
    private bool _animating;

    public event Action<DrawerGroup, Rect>? FolderOpenRequested;
    public event Action<DrawerItem>? ItemActivated;

    public string Title
    {
        get => _title.Text;
        set => _title.Text = value;
    }

    public FolderDrawerView()
    {
        HomeGlass.SetExclude(this, true);
        MinHeight = 220;
        MinWidth = 200;
        _title = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");

        _strip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = _slide
        };

        _dots = new PagerDots(Orientation.Horizontal)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Height = DotsH,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed
        };
        _dots.PageRequested += GoTo;

        _viewport = new Grid { ClipToBounds = true };
        _viewport.Children.Add(_strip);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_title, 0);
        Grid.SetRow(_viewport, 1);
        Grid.SetRow(_dots, 2);
        layout.Children.Add(_title);
        layout.Children.Add(_viewport);
        layout.Children.Add(_dots);

        Content = new Border
        {
            CornerRadius = new CornerRadius(22),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16),
            Child = layout
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Relayout();
        };
        _viewport.SizeChanged += (_, _) =>
        {
            _sizeEvents++;
            if (_pageCount == 0)
            {
                Relayout();
            }
            else
            {
                _timer.Stop();
                _timer.Start();
            }
        };
        PreviewMouseWheel += Drawer_PreviewMouseWheel;
    }

    public string DebugInfo()
    {
        return $"groups={_groups.Count} items={_groups.Sum(g => g.Items.Count)} viewport={_viewport.ActualWidth:0}x{_viewport.ActualHeight:0} pages={_pageCount} stripChildren={_strip.Children.Count} visible={IsVisible}";
    }

    public void SetGroups(IReadOnlyList<DrawerGroup> groups)
    {
        _groups = groups.Where(g => g.Items.Count > 0).ToList();
        Relayout();
    }

    private static (double W, double H) CellSize(int count, int n) => FolderCardView.CellSize(count, n);

    private static List<List<int>> PackRows((double W, double H)[] cells, double width)
    {
        var rows = new List<List<int>>();
        var current = new List<int>();
        double x = 0;
        for (int i = 0; i < cells.Length; i++)
        {
            if (current.Count > 0 && x + cells[i].W > width)
            {
                rows.Add(current);
                current = new List<int>();
                x = 0;
            }
            current.Add(i);
            x += cells[i].W;
        }
        if (current.Count > 0) rows.Add(current);
        return rows;
    }

    private static double TotalHeight(List<List<int>> rows, (double W, double H)[] cells)
    {
        double total = 0;
        foreach (var row in rows) total += row.Max(i => cells[i].H);
        return total;
    }

    private void Grow(int[] ns, (double W, double H)[] cells, double width, double height)
    {
        var stuck = new bool[ns.Length];
        while (true)
        {
            int pick = -1;
            int most = 0;
            for (int i = 0; i < ns.Length; i++)
            {
                int count = _groups[i].Items.Count;
                if (stuck[i] || count <= OneRowMax || ns[i] >= MaxN) continue;
                int hidden = count - FolderCardView.FullLimit(count, ns[i]);
                if (hidden > most)
                {
                    most = hidden;
                    pick = i;
                }
            }
            if (pick < 0) return;

            var previous = cells[pick];
            ns[pick]++;
            cells[pick] = CellSize(_groups[pick].Items.Count, ns[pick]);
            if (cells[pick].W > width || TotalHeight(PackRows(cells, width), cells) > height)
            {
                ns[pick]--;
                cells[pick] = previous;
                stuck[pick] = true;
            }
        }
    }

    private (int[] Sizes, List<List<List<int>>> Pages, bool Paged) Plan(double width, double height)
    {
        int count = _groups.Count;
        if (count == 0) return (Array.Empty<int>(), new List<List<List<int>>>(), false);

        int baseN = (count > 4 || width < 420 || height < 340) ? 2 : MinN;
        var ns = Enumerable.Repeat(baseN, count).ToArray();
        var cells = new (double W, double H)[count];
        for (int i = 0; i < count; i++) cells[i] = CellSize(_groups[i].Items.Count, ns[i]);

        var rows = PackRows(cells, width);
        if (TotalHeight(rows, cells) <= height)
        {
            Grow(ns, cells, width, height);
            rows = PackRows(cells, width);
            return (ns, new List<List<List<int>>> { rows }, false);
        }

        double pageHeight = Math.Max(height, 120);
        var pages = new List<List<List<int>>>();
        var page = new List<List<int>>();
        double used = 0;
        foreach (var row in rows)
        {
            if (row.Count == 0) continue;
            double rowHeight = row.Max(i => cells[i].H);
            if (page.Count > 0 && used + rowHeight > pageHeight)
            {
                pages.Add(page);
                page = new List<List<int>>();
                used = 0;
            }
            page.Add(row);
            used += rowHeight;
        }
        if (page.Count > 0) pages.Add(page);
        pages = pages.Where(p => p.Count > 0 && p.Any(r => r.Count > 0)).ToList();
        return (ns, pages, pages.Count > 1);
    }

    private void Relayout()
    {
        double width = _viewport.ActualWidth;
        double height = _viewport.ActualHeight;
        if (width <= 0 || height <= 0) return;

        if (_groups.Count == 0)
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _animating = false;
            _strip.Children.Clear();
            _pageWidth = width;
            _pageCount = 0;
            _page = 0;
            _slide.X = 0;
            UpdateDots();

            var emptyPanel = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.55
            };
            var emptyText = new TextBlock
            {
                Text = LocalizationService.Instance.GetString("Homepage.NothingToShow", "Nothing to show"),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            emptyText.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");
            emptyPanel.Children.Add(emptyText);

            var page = new Grid { Width = width, Height = height };
            page.Children.Add(emptyPanel);
            _strip.Children.Add(page);
            return;
        }

        _currentPlan = Plan(width, height);
        double pageHeight = height;

        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        _animating = false;
        _strip.Children.Clear();
        _pageWidth = width;
        _relayoutDone++;

        for (int p = 0; p < _currentPlan.Pages.Count; p++)
        {
            var pageRows = _currentPlan.Pages[p];
            var rowsHost = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (var row in pageRows)
            {
                if (row.Count == 0) continue;
                var rowPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                foreach (int index in row)
                {
                    if (index >= 0 && index < _groups.Count && index < _currentPlan.Sizes.Length)
                        rowPanel.Children.Add(CreateCard(_groups[index], _currentPlan.Sizes[index]));
                }
                if (rowPanel.Children.Count > 0)
                    rowsHost.Children.Add(rowPanel);
            }

            var scroll = new ScrollViewer
            {
                Width = width,
                Height = pageHeight,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Content = rowsHost
            };
            _strip.Children.Add(scroll);
        }

        _pageCount = _strip.Children.Count;
        _page = Math.Clamp(_page, 0, Math.Max(0, _pageCount - 1));
        _slide.X = -_page * width;
        UpdateDots();
    }

    private void UpdateDots()
    {
        if (_pageCount <= 1)
        {
            _dots.Visibility = Visibility.Collapsed;
            return;
        }

        _dots.Visibility = Visibility.Visible;
        _dots.SetState(_pageCount, _page);
    }

    private void GoTo(int target)
    {
        target = Math.Clamp(target, 0, Math.Max(_pageCount - 1, 0));
        if (target == _page || _animating) return;

        _page = target;
        UpdateDots();
        _animating = true;
        var animation = new DoubleAnimation(-_page * _pageWidth, TimeSpan.FromMilliseconds(AnimationMs))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Completed += (_, _) =>
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _slide.X = -_page * _pageWidth;
            _animating = false;
        };
        _slide.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void Drawer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Intercept mouse wheel on the drawer.
        // Normal scroll: Vertical scrolling ONLY within current page. Never page horizontally or switch cards.
        // Ctrl + scroll: Horizontal paging across drawer pages.
        bool isCtrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        if (isCtrl)
        {
            if (_pageCount <= 1) return;
            e.Handled = true;
            if (e.Delta < 0) GoTo(_page + 1);
            else GoTo(_page - 1);
            return;
        }

        e.Handled = true;
        ScrollViewer? currentScroll = (_page >= 0 && _page < _strip.Children.Count)
            ? _strip.Children[_page] as ScrollViewer
            : null;

        if (currentScroll != null && currentScroll.ScrollableHeight > 0)
        {
            double step = 48.0;
            double target = currentScroll.VerticalOffset - (e.Delta > 0 ? step : -step);
            currentScroll.ScrollToVerticalOffset(Math.Clamp(target, 0, currentScroll.ScrollableHeight));
        }
    }

    private FolderCardView CreateCard(DrawerGroup group, int n)
    {
        var card = new FolderCardView(group, n);
        card.ItemActivated += item => ItemActivated?.Invoke(item);
        card.OpenRequested += source =>
        {
            Rect bounds = IsAncestorOf(source)
                ? new Rect(source.TranslatePoint(new Point(0, 0), this), new Size(source.ActualWidth, source.ActualHeight))
                : new Rect(0, 0, ActualWidth, ActualHeight);
            FolderOpenRequested?.Invoke(group, bounds);
        };
        return card;
    }
}