using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public partial class ImageImportReviewDialog : Window
{
    private readonly ObservableCollection<ImportCandidate> _items;

    private ImageImportReviewDialog(List<ImportCandidate> candidates)
    {
        InitializeComponent();
        _items = new ObservableCollection<ImportCandidate>(candidates);
        ListItems.ItemsSource = _items;
        _items.CollectionChanged += (_, _) => UpdateHeader();
        UpdateHeader();
    }

    public static List<ImportCandidate>? Show(Window? owner, List<ImportCandidate> candidates)
    {
        var dialog = new ImageImportReviewDialog(candidates);
        if (owner != null && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return dialog.ShowDialog() == true ? dialog._items.ToList() : null;
    }

    private void UpdateHeader()
    {
        TxtTitle.Text = "Review imported cards (" + _items.Count + ")";
        BtnSave.Content = _items.Count == 1 ? "Save card" : "Save all";
        if (_items.Count == 0 && IsLoaded)
        {
            DialogResult = false;
            Close();
        }
    }

    private void BtnRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is ImportCandidate candidate)
        {
            _items.Remove(candidate);
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var problems = new StringBuilder();
        int index = 0;
        foreach (var item in _items)
        {
            index++;
            string label = "Card " + index + " (" + item.SourceName + "): ";
            string name = (item.Name ?? "").Trim();
            string number = (item.Number ?? "").Trim();
            string domain = BrandLogoService.Clean(item.Domain);

            if (name.Length == 0)
            {
                problems.AppendLine(label + "name is empty.");
                continue;
            }

            if (number.Length == 0)
            {
                problems.AppendLine(label + "number is empty.");
                continue;
            }

            if (domain.Length > 0 && !BrandLogoService.IsValidDomain(domain))
            {
                problems.AppendLine(label + "the website domain is not valid.");
                continue;
            }

            if (!BarcodeRenderer.TryRender(number, item.Format, 200, 100, out _, out string error))
            {
                problems.AppendLine(label + "cannot be encoded as " + item.Format + ": " + error);
            }
        }

        if (problems.Length > 0)
        {
            MessageBox.Show(problems.ToString(), "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        DialogResult = true;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}