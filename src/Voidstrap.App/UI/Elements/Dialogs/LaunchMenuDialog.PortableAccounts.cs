using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.UI.ViewModels.Installer;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class LaunchMenuDialog
{
    private const double AccountMenuWidth = 248;
    private const double AccountMenuMaxHeight = 248;
    private PortableMenuWindow? _portableAccountMenu;

    private bool IsPortableAccountMenuOpen => _portableAccountMenu != null;

    private void TogglePortableAccountMenu()
    {
        if (IsPortableAccountMenuOpen)
        {
            ClosePortableAccountMenu(restoreFocus: true);
            return;
        }
        ClosePortableLaunchTargetMenu();
        if (!_viewModel.CanOpenAccounts)
            return;

        if (_launchTargetMenu is { } launchMenu)
            launchMenu.IsOpen = false;
        SetPortableAccountStatus(_viewModel.AccountStatus);
        PopulatePortableAccountRows();
        PortableAccountContent.Child = null;
        PortableMenuWindow menu = new(this, AccountSelectorButton, PortableAccountCard, AccountMenuWidth, AccountMenuMaxHeight);
        _portableAccountMenu = menu;
        menu.Closed += OnPortableAccountMenuClosed;
        menu.ShowMenu();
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

    private void ClosePortableAccountMenu(bool restoreFocus = false)
    {
        if (_portableAccountMenu is not { } menu)
            return;
        DetachPortableAccountMenu(menu);
        menu.Dismiss(restoreFocus);
    }

    private void DetachPortableAccountMenu(PortableMenuWindow menu)
    {
        menu.Closed -= OnPortableAccountMenuClosed;
        if (ReferenceEquals(_portableAccountMenu, menu))
            _portableAccountMenu = null;
        PortableAccountCard.BeginAnimation(OpacityProperty, null);
        if (PortableAccountCard.RenderTransform is TranslateTransform slide)
            slide.BeginAnimation(TranslateTransform.YProperty, null);
        menu.Content = null;
        PortableAccountContent.Child = PortableAccountCard;
        PortableAccountRows.Children.Clear();
        PortableAccountScroll.ScrollToTop();
    }

    private void OnPortableAccountMenuClosed(object? sender, EventArgs e)
    {
        if (sender is not PortableMenuWindow menu)
            return;
        menu.Closed -= OnPortableAccountMenuClosed;
        if (ReferenceEquals(_portableAccountMenu, menu))
            DetachPortableAccountMenu(menu);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (IsPortableAccountMenuOpen && e.Key == Key.Escape)
        {
            ClosePortableAccountMenu(restoreFocus: true);
            e.Handled = true;
        }
        else if (_portableLaunchTargetMenu is not null && e.Key == Key.Escape)
        {
            ClosePortableLaunchTargetMenu(restoreFocus: true);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }
}
