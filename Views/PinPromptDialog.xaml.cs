using System.Windows;
using System.Windows.Input;
using Horizon.Stealth.Services;

namespace Horizon.Stealth.Views;

public partial class PinPromptDialog : Window
{
    private readonly MemberCard _card;

    private PinPromptDialog(MemberCard card)
    {
        InitializeComponent();
        _card = card;
        TxtTitle.Text = string.IsNullOrWhiteSpace(card.Name) ? "Locked card" : card.Name;
        Loaded += (_, _) =>
        {
            PbPin.Focus();
            int left = MemberCardService.LockoutRemainingSeconds(_card);
            if (left > 0) ShowError("Too many attempts. Try again in " + left + " s.");
        };
    }

    public static bool Show(Window? owner, MemberCard card)
    {
        if (!card.HasPin || card.IsUnlocked) return true;

        var dialog = new PinPromptDialog(card);
        if (owner != null && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return dialog.ShowDialog() == true;
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        int left = MemberCardService.LockoutRemainingSeconds(_card);
        if (left > 0)
        {
            ShowError("Too many attempts. Try again in " + left + " s.");
            return;
        }

        if (MemberCardService.TryUnlock(_card, PbPin.Password))
        {
            DialogResult = true;
            return;
        }

        PbPin.Clear();
        PbPin.Focus();
        left = MemberCardService.LockoutRemainingSeconds(_card);
        ShowError(left > 0 ? "Too many attempts. Try again in " + left + " s." : "Wrong PIN.");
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