using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Voidstrap.UI.ViewModels.Installer;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class LaunchMenuDialog
{
    private const double AccountMenuWidth = 248;
    private const double AccountMenuInset = 8;
    private const double AccountMenuGap = 4;

    private bool IsPortableAccountMenuOpen => PortableAccountLayer?.Visibility == Visibility.Visible;

    private void TogglePortableAccountMenu()
    {
        if (IsPortableAccountMenuOpen)
        {
            ClosePortableAccountMenu(restoreFocus: true);
            return;
        }
        if (!_viewModel.CanOpenAccounts)
            return;

        if (_launchTargetMenu is { } launchMenu)
            launchMenu.IsOpen = false;
        PortableAccountLayer.Visibility = Visibility.Visible;
        SetPortableAccountStatus(_viewModel.AccountStatus);
        PopulatePortableAccountRows();
        PortableAccountCard.Focus();
    }

    private void PopulatePortableAccountRows()
    {
        bool restoreRowFocus = PortableAccountRows.IsKeyboardFocusWithin;
        PortableAccountRows.Children.Clear();
        Style style = (Style)FindResource("PortableLaunchAccountRow");
        foreach (AccountChoice choice in _viewModel.OtherAccounts)
        {
            Button button = new()
            {
                Style = style,
                Tag = choice,
                Content = CreateAccountRow(choice, new Thickness(0)),
                IsEnabled = !choice.Account.Expired,
            };
            if (!choice.Account.Expired)
                button.SetBinding(IsEnabledProperty, new Binding(nameof(LaunchMenuViewModel.CanSwitchAccounts)) { Source = _viewModel });
            AutomationProperties.SetName(button, choice.Username);
            button.Click += PortableAccountRow_Click;
            PortableAccountRows.Children.Add(button);
        }

        bool hasRows = PortableAccountRows.Children.Count > 0;
        PortableAccountEmpty.Visibility = hasRows ? Visibility.Collapsed : Visibility.Visible;
        PortableAccountScroll.Visibility = hasRows ? Visibility.Visible : Visibility.Collapsed;
        if (restoreRowFocus)
            PortableAccountCard.Focus();
        PositionPortableAccountMenu();
    }

    private void SetPortableAccountStatus(string status)
    {
        PortableAccountStatus.Text = status;
        PortableAccountStatus.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void PortableVerifyAccounts_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanVerifyAccounts)
            return;
        SetPortableAccountStatus(Strings.Accounts_SignIn_Verifying);
        await _viewModel.VerifyAllAccountsAsync();
        if (IsPortableAccountMenuOpen)
        {
            SetPortableAccountStatus(_viewModel.AccountStatus);
            PortableVerifyAccounts.Focus();
        }
    }

    private async void PortableAccountRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountChoice choice })
            return;
        ClosePortableAccountMenu(restoreFocus: true);
        await _viewModel.SwitchAccountAsync(choice.Account);
    }

    private void PortableAccountLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsPortableAccountMenuOpen)
            PositionPortableAccountMenu();
    }

    private void PositionPortableAccountMenu()
    {
        double width = Math.Min(AccountMenuWidth, LaunchMenuLayout.ActualWidth - 2 * AccountMenuInset);
        double heightLimit = LaunchMenuLayout.ActualHeight - 2 * AccountMenuInset;
        if (width <= 0 || heightLimit <= 0)
            return;
        PortableAccountCard.Width = width;
        PortableAccountCard.MaxHeight = heightLimit;
        PortableAccountCard.Measure(new Size(width, heightLimit));
        double height = PortableAccountCard.DesiredSize.Height;
        Point anchor = AccountSelectorButton.TranslatePoint(new Point(), LaunchMenuLayout);
        double bottom = anchor.Y + AccountSelectorButton.ActualHeight + AccountMenuGap;
        bool fitsBelow = bottom + height <= LaunchMenuLayout.ActualHeight - AccountMenuInset;
        double left = fitsBelow ? anchor.X + AccountSelectorButton.ActualWidth - width : anchor.X - width - AccountMenuGap;
        double top = fitsBelow ? bottom : anchor.Y;
        Canvas.SetLeft(PortableAccountCard, Math.Clamp(left, AccountMenuInset, LaunchMenuLayout.ActualWidth - AccountMenuInset - width));
        Canvas.SetTop(PortableAccountCard, Math.Clamp(top, AccountMenuInset, Math.Max(AccountMenuInset, LaunchMenuLayout.ActualHeight - AccountMenuInset - height)));
    }

    private void ClosePortableAccountMenu(bool restoreFocus = false)
    {
        if (!IsPortableAccountMenuOpen)
            return;
        PortableAccountLayer.Visibility = Visibility.Collapsed;
        PortableAccountRows.Children.Clear();
        PortableAccountScroll.ScrollToTop();
        if (restoreFocus)
            AccountSelectorButton.Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (IsPortableAccountMenuOpen && e.Key == Key.Escape)
        {
            ClosePortableAccountMenu(restoreFocus: true);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }
}
