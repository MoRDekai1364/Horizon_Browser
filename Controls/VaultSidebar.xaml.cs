using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.ComponentModel;
using Horizon.Stealth.Services;
using System.Linq;
using System;
using Microsoft.Win32;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Horizon.Stealth.Controls;

public partial class VaultSidebar : UserControl
{
    private ICollectionView? _vaultView;
    private VaultItem? _itemBeingEdited;
    private bool _cardsMode;
    private ICollectionView? _cardsView;
    private ICollectionView? _memberView;
    private bool _memberMode;

    public VaultSidebar()
    {
        InitializeComponent();
        RefreshList();
        RefreshMember();
        UpdateOverlayBlur();
        VaultService.OnUpdated += RefreshList;
        MemberCardService.OnUpdated += RefreshMember;
        PreviewKeyDown += OnSidebarPreviewKeyDown;
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => UpdatePillIndentation(this, ActualHeight * 0.5, ActualHeight > 120)));
        SizeChanged += (_, _) => UpdatePillIndentation(this, ActualHeight * 0.5, ActualHeight > 120);
    }

    public void UpdatePillIndentation(UIElement coordHost, double pillMidYInHost, bool active)
    {
        if (ActualHeight <= 0) return;
        bool overlayVisible = OverlayLocked.Visibility == Visibility.Visible || OverlayEdit.Visibility == Visibility.Visible;
        bool apply = active && !overlayVisible;
        ApplyDockIndent(ListVault, coordHost, pillMidYInHost, apply);
        ApplyDockIndent(ListMember, coordHost, pillMidYInHost, apply);
        ApplyDockIndent(ListCards, coordHost, pillMidYInHost, apply);
    }

    internal static double ComputeArcIndent(double itemMidY, double pillMidY, double arcRadius, double peakIndent)
    {
        double dist = Math.Abs(itemMidY - pillMidY);
        if (dist >= arcRadius) return 0.0;
        double norm = dist / arcRadius;
        return Math.Round(peakIndent * Math.Sqrt(1.0 - norm * norm), 1);
    }

    internal static double ComputeSpanIndent(double itemTop, double itemBottom, double spanTop, double spanBottom, double featherRadius, double maxIndent)
    {
        double dist = Math.Max(0.0, Math.Max(spanTop - itemBottom, itemTop - spanBottom));
        if (dist >= featherRadius) return 0.0;
        return Math.Round(maxIndent * 0.5 * (1.0 + Math.Cos(Math.PI * dist / featherRadius)), 1);
    }

    internal static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindDescendantScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found != null) return found;
        }
        return null;
    }

    internal static bool TryGetVerticalThumbSpan(DependencyObject root, UIElement coordHost, out double thumbTop, out double thumbBottom)
    {
        thumbTop = 0;
        thumbBottom = 0;
        var sv = FindDescendantScrollViewer(root);
        if (sv == null) return false;
        if (sv.Template?.FindName("PART_VerticalScrollBar", sv) is not System.Windows.Controls.Primitives.ScrollBar sb) return false;
        if (!sb.IsVisible || sb.ActualHeight <= 0 || sb.Maximum <= sb.Minimum) return false;
        if (sb.Template?.FindName("PART_Track", sb) is not System.Windows.Controls.Primitives.Track track) return false;
        var thumb = track.Thumb;
        if (thumb == null || !thumb.IsVisible || thumb.ActualHeight <= 0) return false;
        try
        {
            thumbTop = thumb.TranslatePoint(new Point(0, 0), coordHost).Y - 4.0;
            thumbBottom = thumbTop + thumb.ActualHeight + 8.0;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static void ApplyDynamicChipShape(
        FrameworkElement container,
        double itemMidY,
        double pillMidY,
        double leftIndent,
        double maxLeftIndent,
        bool hasThumb,
        double thumbMidY,
        double rightIndent,
        double maxRightIndent)
    {
        Border? bd = (container is Control ctrl ? ctrl.Template?.FindName("Bd", ctrl) as Border : null) ?? container as Border;
        if (bd == null) return;

        double lf = maxLeftIndent > 0 ? Math.Clamp(leftIndent / maxLeftIndent, 0.0, 1.0) : 0.0;
        double rf = maxRightIndent > 0 ? Math.Clamp(rightIndent / maxRightIndent, 0.0, 1.0) : 0.0;

        double lBias = Math.Clamp((itemMidY - pillMidY) / 48.0, -1.0, 1.0);
        double tl = Math.Round(8.0 + lf * (6.0 + 4.0 * Math.Max(0.0, lBias)), 1);
        double bl = Math.Round(8.0 + lf * (6.0 + 4.0 * Math.Max(0.0, -lBias)), 1);

        double rBias = hasThumb ? Math.Clamp((itemMidY - thumbMidY) / 48.0, -1.0, 1.0) : 0.0;
        double tr = Math.Round(8.0 + rf * (5.0 + 3.0 * Math.Max(0.0, rBias)), 1);
        double br = Math.Round(8.0 + rf * (5.0 + 3.0 * Math.Max(0.0, -rBias)), 1);

        var cur = bd.CornerRadius;
        if (Math.Abs(cur.TopLeft - tl) > 0.25 ||
            Math.Abs(cur.TopRight - tr) > 0.25 ||
            Math.Abs(cur.BottomRight - br) > 0.25 ||
            Math.Abs(cur.BottomLeft - bl) > 0.25)
        {
            bd.CornerRadius = new CornerRadius(tl, tr, br, bl);
        }
    }

    private static void ApplyDockIndent(ItemsControl? ic, UIElement coordHost, double pillMidYInHost, bool active)
    {
        if (ic == null || !ic.IsVisible) return;
        bool hasThumb = TryGetVerticalThumbSpan(ic, coordHost, out double thumbTop, out double thumbBottom);
        double thumbMidY = hasThumb ? (thumbTop + thumbBottom) * 0.5 : 0.0;
        int count = ic.Items.Count;
        for (int i = 0; i < count; i++)
        {
            if (ic.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container || container.ActualHeight <= 0)
                continue;
            try
            {
                double itemTop = container.TranslatePoint(new Point(0, 0), coordHost).Y;
                double itemBottom = itemTop + container.ActualHeight;
                double itemMidY = itemTop + container.ActualHeight * 0.5;
                double leftIndent = active ? ComputeArcIndent(itemMidY, pillMidYInHost, 88.0, 30.0) : 0.0;
                double rightIndent = hasThumb ? ComputeSpanIndent(itemTop, itemBottom, thumbTop, thumbBottom, 38.0, 12.0) : 0.0;
                if (Math.Abs(container.Margin.Left - leftIndent) > 0.25 || Math.Abs(container.Margin.Right - rightIndent) > 0.25)
                    container.Margin = new Thickness(leftIndent, 2, rightIndent, 2);
                ApplyDynamicChipShape(container, itemMidY, pillMidYInHost, leftIndent, 30.0, hasThumb, thumbMidY, rightIndent, 12.0);
            }
            catch { }
        }
    }

    private void UpdateOverlayBlur()
    {
        bool anyOverlayVisible = OverlayLocked.Visibility == Visibility.Visible || OverlayEdit.Visibility == Visibility.Visible;
        if (anyOverlayVisible)
        {
            MainContent.Effect = new System.Windows.Media.Effects.BlurEffect
            {
                Radius = 14,
                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            };
            MainContent.IsHitTestVisible = false;
        }
        else
        {
            MainContent.Effect = null;
            MainContent.IsHitTestVisible = true;
        }
    }

    private void RefreshMember()
    {
        Dispatcher.Invoke(() =>
        {
            ListMember.ItemsSource = null;
            ListMember.ItemsSource = MemberCardService.Items;
            _memberView = CollectionViewSource.GetDefaultView(ListMember.ItemsSource);
            if (_memberView != null)
            {
                _memberView.Filter = card => MemberCardService.Matches((MemberCard)card, TxtSearch.Text.ToLower());
            }
        });
    }

    private void RefreshList()
    {
        Dispatcher.Invoke(() => 
        {
            ListVault.ItemsSource = VaultService.Items;
            _vaultView = CollectionViewSource.GetDefaultView(ListVault.ItemsSource);
            if (_vaultView != null)
            {
                _vaultView.Filter = item => IsMatch((VaultItem)item, TxtSearch.Text.ToLower());
            }

            OverlayLocked.Visibility = VaultService.IsLocked && !_memberMode ? Visibility.Visible : Visibility.Collapsed;
            UpdateOverlayBlur();
            ListCards.ItemsSource = null;
            ListCards.ItemsSource = VaultService.Cards;
            _cardsView = CollectionViewSource.GetDefaultView(ListCards.ItemsSource);
            if (_cardsView != null)
            {
                _cardsView.Filter = card => IsCardMatch((CardItem)card, TxtSearch.Text.ToLower());
            }
        });
    }

    private void BtnTabLogins_Click(object sender, RoutedEventArgs e) => SetTab(0);

    private void BtnTabCards_Click(object sender, RoutedEventArgs e) => SetTab(1);

    private void BtnTabMember_Click(object sender, RoutedEventArgs e) => SetTab(2);

    private void SetMode(bool cards) => SetTab(cards ? 1 : 0);

    private void SetTab(int tab)
    {
        _cardsMode = tab == 1;
        _memberMode = tab == 2;
        ListVault.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListCards.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
        ListMember.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;

        var activeBg = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        activeBg.Freeze();
        var activeFg = Brushes.White;
        var idleBg = Brushes.Transparent;
        var idleFg = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
        idleFg.Freeze();

        BtnTabLogins.Background = tab == 0 ? activeBg : idleBg;
        BtnTabLogins.Foreground = tab == 0 ? activeFg : idleFg;
        BtnTabCards.Background = tab == 1 ? activeBg : idleBg;
        BtnTabCards.Foreground = tab == 1 ? activeFg : idleFg;
        BtnTabMember.Background = tab == 2 ? activeBg : idleBg;
        BtnTabMember.Foreground = tab == 2 ? activeFg : idleFg;

        OverlayLocked.Visibility = VaultService.IsLocked && tab != 2 ? Visibility.Visible : Visibility.Collapsed;
        UpdateOverlayBlur();
        BtnImportMain.Content = tab == 2 ? "IMPORT IMAGE" : "IMPORT";
        BtnExportMain.IsEnabled = tab != 2;
        BtnWipeMain.IsEnabled = tab != 2;
    }

    private bool IsCardMatch(CardItem card, string query)
    {
        if (string.IsNullOrEmpty(query)) return true;
        return card.DisplayTitle.ToLower().Contains(query) ||
               card.Holder.ToLower().Contains(query) ||
               card.Brand.ToLower().Contains(query) ||
               card.Last4.Contains(query);
    }

    private async System.Threading.Tasks.Task AddCardAsync()
    {
        var owner = Window.GetWindow(this);
        var card = Horizon.Stealth.Views.CardEditDialog.Show(owner, null);
        if (card == null) return;
        await VaultService.AddCardAsync(card, owner);
    }

    private void CopyCardHolder()
    {
        if (ListCards.SelectedItem is CardItem card) VaultService.CopySensitive(card.Holder);
    }

    private void CopyCardNumber()
    {
        if (ListCards.SelectedItem is CardItem card) VaultService.CopySensitive(card.Number);
    }

    private void ListCards_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? d = e.OriginalSource as DependencyObject;
        while (d != null && d is not ListBoxItem)
            d = (d is Visual || d is System.Windows.Media.Media3D.Visual3D) ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

        if (d is ListBoxItem item) item.IsSelected = true;
        else e.Handled = true;
    }

    private void MenuCopyHolder_Click(object sender, RoutedEventArgs e) => CopyCardHolder();

    private void MenuCopyNumber_Click(object sender, RoutedEventArgs e) => CopyCardNumber();

    private void MenuCopyExpiry_Click(object sender, RoutedEventArgs e)
    {
        if (ListCards.SelectedItem is CardItem card) VaultService.CopySensitive(card.ExpiryDisplay);
    }

    private async void MenuCopyCvv_Click(object sender, RoutedEventArgs e)
    {
        if (ListCards.SelectedItem is not CardItem card) return;
        string? cvv = await VaultService.GetCvvAsync(card, Window.GetWindow(this));
        if (!string.IsNullOrEmpty(cvv)) VaultService.CopySensitive(cvv);
    }

    private void EditCard()
    {
        if (ListCards.SelectedItem is not CardItem card) return;
        var edited = Horizon.Stealth.Views.CardEditDialog.Show(Window.GetWindow(this), card);
        if (edited != null) VaultService.UpdateCard(card, edited);
    }

    private void DeleteCard()
    {
        if (ListCards.SelectedItem is not CardItem card) return;
        if (MessageBox.Show("Delete card \"" + card.DisplayTitle + "\"?", "Horizon Vault", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            VaultService.RemoveCard(card);
    }

    private MemberCard? SelectedMember => ListMember.SelectedItem as MemberCard;

    private void AddMember()
    {
        var result = Horizon.Stealth.Views.MemberCardDialog.Show(Window.GetWindow(this), null);
        if (result == null) return;
        MemberCardService.Add(result.Card, result.NewPin);
    }

    private void EditMember()
    {
        if (SelectedMember is not MemberCard card) return;
        var owner = Window.GetWindow(this);
        if (!Horizon.Stealth.Views.PinPromptDialog.Show(owner, card)) return;
        var result = Horizon.Stealth.Views.MemberCardDialog.Show(owner, card);
        if (result != null) MemberCardService.Update(card, result.Card, result.NewPin, result.RemovePin);
    }

    private void DeleteMember()
    {
        if (SelectedMember is not MemberCard card) return;
        var owner = Window.GetWindow(this);
        if (!Horizon.Stealth.Views.PinPromptDialog.Show(owner, card)) return;
        if (MessageBox.Show("Delete member card \"" + card.Name + "\"?", "Horizon Vault", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            MemberCardService.Remove(card);
    }

    private void CopyMemberName()
    {
        if (SelectedMember is not MemberCard card) return;
        try { Clipboard.SetText(card.Name); } catch { }
    }

    private void CopyMemberNumber()
    {
        if (SelectedMember is not MemberCard card) return;
        if (!Horizon.Stealth.Views.PinPromptDialog.Show(Window.GetWindow(this), card)) return;
        VaultService.CopySensitive(card.Number);
    }

    private void ViewMember()
    {
        if (SelectedMember is not MemberCard card) return;
        Horizon.Stealth.Views.MemberCardViewWindow.Show(Window.GetWindow(this), card);
    }

    private void ListMember_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => ViewMember();

    private const string ImageFilter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*";

    private void PickMemberImages()
    {
        var dialog = new OpenFileDialog
        {
            Filter = ImageFilter,
            Title = "Import member cards from images",
            Multiselect = true
        };
        if (dialog.ShowDialog() != true) return;
        _ = ImportMemberImagesAsync(LoadImageFiles(dialog.FileNames));
    }

    private static List<(string Name, BitmapSource Image)> LoadImageFiles(IEnumerable<string> paths)
    {
        var inputs = new List<(string Name, BitmapSource Image)>();
        foreach (string path in paths)
        {
            if (!ImageImportService.IsImagePath(path)) continue;
            var image = ImageImportService.LoadFile(path);
            if (image != null) inputs.Add((System.IO.Path.GetFileName(path), image));
        }
        return inputs;
    }

    private async Task ImportMemberImagesAsync(List<(string Name, BitmapSource Image)> inputs)
    {
        if (inputs.Count == 0)
        {
            MessageBox.Show("No readable images found.", "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var owner = Window.GetWindow(this);
        List<ImportCandidate> candidates;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            candidates = await ImageImportService.ProcessAsync(inputs);
        }
        catch (Exception ex)
        {
            LogService.Write("MEMBER-ERR", "image import failed: " + ex.Message);
            MessageBox.Show("Image import failed: " + ex.Message, "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        var chosen = Horizon.Stealth.Views.ImageImportReviewDialog.Show(owner, candidates);
        if (chosen == null) return;

        foreach (var item in chosen)
        {
            var card = new MemberCard
            {
                Name = item.Name.Trim(),
                Number = item.Number.Trim(),
                Format = item.Format,
                Domain = BrandLogoService.Clean(item.Domain)
            };
            if (item.KeepPhoto && item.PhotoJpeg != null) MemberCardService.SavePhoto(card, item.PhotoJpeg);
            MemberCardService.Add(card, null);
        }
    }

    private static bool HasImageDrop(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files
            && files.Any(ImageImportService.IsImagePath)) return true;
        return data.GetDataPresent(DataFormats.Bitmap);
    }

    private void ListMember_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasImageDrop(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ListMember_Drop(object sender, DragEventArgs e)
    {
        var inputs = new List<(string Name, BitmapSource Image)>();
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            inputs.AddRange(LoadImageFiles(files));
        }

        if (inputs.Count == 0 && e.Data.GetDataPresent(DataFormats.Bitmap) && e.Data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
        {
            var copy = new WriteableBitmap(bitmap);
            copy.Freeze();
            inputs.Add(("dropped image", copy));
        }

        e.Handled = true;
        _ = ImportMemberImagesAsync(inputs);
    }

    private void OnSidebarPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_memberMode || e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if (TxtSearch.IsKeyboardFocused) return;

        var inputs = ImageImportService.FromClipboard();
        if (inputs.Count == 0) return;

        e.Handled = true;
        _ = ImportMemberImagesAsync(inputs);
    }

    private void MemberMenuImport_Click(object sender, RoutedEventArgs e) => PickMemberImages();

    private void MemberMenuPaste_Click(object sender, RoutedEventArgs e)
    {
        var inputs = ImageImportService.FromClipboard();
        if (inputs.Count == 0)
        {
            MessageBox.Show("The clipboard has no image.", "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _ = ImportMemberImagesAsync(inputs);
    }

    private void MemberMenuView_Click(object sender, RoutedEventArgs e) => ViewMember();

    private void MemberMenuCopyNumber_Click(object sender, RoutedEventArgs e) => CopyMemberNumber();

    private void MemberMenuCopyName_Click(object sender, RoutedEventArgs e) => CopyMemberName();

    private void MemberMenuEdit_Click(object sender, RoutedEventArgs e) => EditMember();

    private void MemberMenuDelete_Click(object sender, RoutedEventArgs e) => DeleteMember();

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _vaultView?.Refresh();
        _cardsView?.Refresh();
        _memberView?.Refresh();
    }

    private bool IsMatch(VaultItem item, string query)
    {
        if (string.IsNullOrEmpty(query)) return true;
        return item.Url.ToLower().Contains(query) || 
               item.Username.ToLower().Contains(query);
    }

    private void BtnAddNew_Click(object sender, RoutedEventArgs e)
    {
        if (_memberMode)
        {
            AddMember();
            return;
        }
        if (_cardsMode)
        {
            _ = AddCardAsync();
            return;
        }
        AddNewLogin();
    }

    private void AddNewLogin()
    {
        _itemBeingEdited = null;
        TxtOverlayHeader.Text = "ADD CREDENTIAL";
        TxtEditTitle.Text = "";
        TxtEditUrl.Text   = "";
        TxtEditUser.Text  = "";
        TxtEditPass.Text  = "";
        OverlayEdit.Visibility = Visibility.Visible;
        UpdateOverlayBlur();
    }

    private void BtnCopyUser_Click(object sender, RoutedEventArgs e)
    {
        if (_memberMode)
        {
            CopyMemberName();
            return;
        }
        if (_cardsMode)
        {
            CopyCardHolder();
            return;
        }
        CopyUserLogin();
    }

    private void CopyUserLogin()
    {
        if (ListVault.SelectedItem is VaultItem item)
        {
            try { Clipboard.SetText(item.Username); } catch { }
        }
    }

    private void BtnCopyPass_Click(object sender, RoutedEventArgs e)
    {
        if (_memberMode)
        {
            CopyMemberNumber();
            return;
        }
        if (_cardsMode)
        {
            CopyCardNumber();
            return;
        }
        CopyPassLogin();
    }

    private void CopyPassLogin()
    {
        if (ListVault.SelectedItem is VaultItem item)
        {
            try { Clipboard.SetText(item.Password); } catch { }
        }
    }

    private void BtnEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_memberMode)
        {
            EditMember();
            return;
        }
        if (_cardsMode)
        {
            EditCard();
            return;
        }
        EditLogin();
    }

    private void EditLogin()
    {
        if (ListVault.SelectedItem is VaultItem item)
        {
            _itemBeingEdited = item;
            TxtOverlayHeader.Text = "EDIT CREDENTIAL";
            TxtEditTitle.Text = item.Title;
            TxtEditUrl.Text = item.Url;
            TxtEditUser.Text = item.Username;
            TxtEditPass.Text = item.Password;
            OverlayEdit.Visibility = Visibility.Visible;
            UpdateOverlayBlur();
        }
    }

    private void BtnCancelEdit_Click(object sender, RoutedEventArgs e)
    {
        OverlayEdit.Visibility = Visibility.Collapsed;
        UpdateOverlayBlur();
        _itemBeingEdited = null;
    }

    private void BtnSaveEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_itemBeingEdited != null)
        {
            VaultService.UpdateItem(_itemBeingEdited, TxtEditTitle.Text, TxtEditUrl.Text, TxtEditUser.Text, TxtEditPass.Text);
        }
        else if (!string.IsNullOrEmpty(TxtEditPass.Text))
        {
            VaultService.Add(TxtEditUrl.Text, TxtEditUser.Text, TxtEditPass.Text, TxtEditTitle.Text);
        }
        OverlayEdit.Visibility = Visibility.Collapsed;
        UpdateOverlayBlur();
        _itemBeingEdited = null;
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_memberMode)
        {
            DeleteMember();
            return;
        }
        if (_cardsMode)
        {
            DeleteCard();
            return;
        }
        DeleteLogin();
    }

    private void DeleteLogin()
    {
        if (ListVault.SelectedItem is VaultItem item)
        {
            VaultService.Remove(item);
        }
    }

    private void BtnLockVault_Click(object sender, RoutedEventArgs e)
    {
        VaultService.Lock();
        MemberCardService.LockAll();
        UpdateOverlayBlur();
    }

    private void BtnUnlock_Click(object sender, RoutedEventArgs e)
    {
        VaultService.Unlock();
        UpdateOverlayBlur();
    }

    private void BtnWipeImport_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show("This will delete ALL saved credentials and re-import from CSV.\n\nContinue?", "Horizon Vault", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var dialog = new OpenFileDialog
        {
            Filter = "CSV Files (*.csv)|*.csv",
            Title = "Wipe & Re-import Credentials"
        };

        if (dialog.ShowDialog() == true)
        {
            VaultService.WipeAndImport(dialog.FileName);
        }
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        if (_memberMode)
        {
            PickMemberImages();
            return;
        }
        ImportLoginsCsv();
    }

    private void ImportLoginsCsv()
        {
            var dialog = new OpenFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv",
                Title = "Import Credentials"
            };

            if (dialog.ShowDialog() == true)
            {
                VaultService.ImportCsv(dialog.FileName);
            }
        }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "CSV Files (*.csv)|*.csv",
            FileName = "horizon_vault_export.csv",
            Title = "Export Credentials (UNENCRYPTED)"
        };

        if (dialog.ShowDialog() == true)
        {
            VaultService.ExportCsv(dialog.FileName);
        }
    }

    private void ListVault_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ListVault.SelectedItem is VaultItem item)
        {
            TriggerAutofill(item);
        }
    }

    private async void TriggerAutofill(VaultItem item)
    {
        try
        {
            if (Window.GetWindow(this) is MainWindow mainWin && mainWin.CurrentBrowser != null)
            {
                string safeUser = item.Username.Replace("\\", "\\\\").Replace("'", "\\'");
                string safePass = item.Password.Replace("\\", "\\\\").Replace("'", "\\'");

                string script = $@"
                    (function() {{
                        var user = '{safeUser}';
                        var pass = '{safePass}';
                        var inputs = Array.from(document.querySelectorAll('input'));
                        var passInput = inputs.find(i => i.type === 'password');
                        var userInput = null;

                        if (passInput) {{
                            var idx = inputs.indexOf(passInput);
                            for (var i = idx - 1; i >= 0; i--) {{
                                var t = inputs[i].type;
                                var id = (inputs[i].id || '').toLowerCase();
                                if (t === 'text' || t === 'email' || id.includes('user') || id.includes('login')) {{
                                    userInput = inputs[i];
                                    break;
                                }}
                            }}
                        }}

                        var filled = 0;
                        if (userInput && user) {{ 
                            userInput.value = user; 
                            userInput.dispatchEvent(new Event('input', {{ bubbles: true }}));
                            userInput.dispatchEvent(new Event('change', {{ bubbles: true }}));
                            filled++;
                        }}
                        
                        if (passInput && pass) {{ 
                            passInput.value = pass; 
                            passInput.dispatchEvent(new Event('input', {{ bubbles: true }})); 
                            passInput.dispatchEvent(new Event('change', {{ bubbles: true }}));
                            filled++;
                        }}
                        
                        return filled;
                    }})();";

                string result = await mainWin.CurrentBrowser.MainWebView.CoreWebView2.ExecuteScriptAsync(script);
                
                if (result == "0" || result == "null")
                {
                    try { Clipboard.SetText(item.Password); } catch { }
                    MessageBox.Show("Password copied to clipboard. No fields detected.", "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "Vault Autofill");
        }
    }
}