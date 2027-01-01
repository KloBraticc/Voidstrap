using System;
using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Voidstrap.Resources;
using Voidstrap.UI.ViewModels.Settings.Clients;

namespace Voidstrap.UI.Elements.Controls;

public partial class RobloxVersionList : UserControl
{
    private bool _updatingSelection;

    public RobloxVersionList()
    {
        InitializeComponent();
    }

    public event EventHandler<ManagedClient>? ItemChosen;

    public event EventHandler<ManagedClient>? ItemScrolled;

    public event EventHandler<ManagedClient>? ItemPlayed;

    public event EventHandler<ManagedClient>? ItemManagementCompleted;

    public event EventHandler<ManagedClient>? InstallRequested;

    public IEnumerable? ItemsSource
    {
        get => VersionsListBox.ItemsSource;
        set => VersionsListBox.ItemsSource = value;
    }

    public object? SelectedItem
    {
        get => VersionsListBox.SelectedItem;
        set
        {
            _updatingSelection = true;
            VersionsListBox.SelectedItem = value;
            _updatingSelection = false;
            if (value != null)
                VersionsListBox.ScrollIntoView(value);
        }
    }

    public void FocusList()
    {
        object? selected = VersionsListBox.SelectedItem;
        if (selected != null && VersionsListBox.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem container)
            container.Focus();
        else
            VersionsListBox.Focus();
    }

    private void VersionItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: ManagedClient { CanLaunch: false } } container && !IsInsideButton(e.OriginalSource as DependencyObject, container))
            e.Handled = true;
    }

    private void VersionItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: ManagedClient { CanLaunch: true } client } container && !IsInsideButton(e.OriginalSource as DependencyObject, container))
            ItemChosen?.Invoke(this, client);
    }

    private void VersionItem_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (!Voidstrap.Utility.Platform.IsWindows
            || sender is not ListBoxItem { DataContext: ManagedClient { CanManage: true } client, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }

        MenuItem entry = new()
        {
            Header = client.IsInstalled ? Strings.Uninstaller_Uninstall : Strings.Common_Navigation_Install,
            IsEnabled = client.IsIdle,
            Tag = (client, client.IsInstalled),
        };
        if (client.IsInstalled)
            entry.SetResourceReference(ForegroundProperty, "SystemFillColorCriticalBrush");
        entry.Click += ManageVersion_Click;
        menu.Items.Clear();
        menu.Items.Add(entry);
    }

    private async void ManageVersion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: (ManagedClient { IsIdle: true } client, bool uninstall) } || client.IsInstalled != uninstall)
            return;

        if (!uninstall && client is RobloxInstall && InstallRequested is { } install)
        {
            install(this, client);
            return;
        }

        await (uninstall ? client.UninstallCommand : client.PrimaryCommand).ExecuteAsync(null);
        ItemManagementCompleted?.Invoke(this, client);
    }

    private static readonly IEasingFunction HoverEaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };

    private static readonly IEasingFunction HoverEaseIn = new CubicEase { EasingMode = EasingMode.EaseIn };

    private void VersionItem_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: ManagedClient { CanLaunch: true } } container)
            AnimateHover(container, true);
    }

    private void VersionItem_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is ListBoxItem container)
            AnimateHover(container, false);
    }

    private void VersionList_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            return;
        foreach (object item in VersionsListBox.Items)
            if (VersionsListBox.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container)
                AnimateHover(container, false);
    }

    private static void AnimateHover(ListBoxItem container, bool hovered)
    {
        if (container.Template?.FindName("PlayButton", container) is not UIElement play
            || container.Template.FindName("PlayShift", container) is not TranslateTransform shift)
            return;
        Duration duration = new(TimeSpan.FromMilliseconds(hovered ? 220 : 160));
        IEasingFunction ease = hovered ? HoverEaseOut : HoverEaseIn;
        play.IsHitTestVisible = hovered;
        if (play.Opacity == (hovered ? 1 : 0) && play.IsHitTestVisible == hovered)
            return;
        play.BeginAnimation(OpacityProperty, new DoubleAnimation(hovered ? 1 : 0, duration) { EasingFunction = ease }, HandoffBehavior.SnapshotAndReplace);
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(hovered ? 0 : 10, duration) { EasingFunction = ease }, HandoffBehavior.SnapshotAndReplace);
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ManagedClient { CanLaunch: true } client })
            ItemPlayed?.Invoke(this, client);
    }

    private void VersionsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelection || e.AddedItems.Count == 0 || e.AddedItems[0] is ManagedClient { CanLaunch: true })
            return;
        _updatingSelection = true;
        VersionsListBox.SelectedItem = e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
        _updatingSelection = false;
    }

    private void VersionsListBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Space)
            return;
        if (e.OriginalSource is ButtonBase)
            return;
        if (VersionsListBox.SelectedItem is not ManagedClient { CanLaunch: true } client)
            return;
        ItemChosen?.Invoke(this, client);
        e.Handled = true;
    }

    private void VersionsListBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0 || FindScrollViewer(VersionsListBox)?.ScrollableHeight > 0)
            return;
        int direction = e.Delta < 0 ? 1 : -1;
        int index = VersionsListBox.SelectedIndex;
        if (index < 0)
            index = direction > 0 ? -1 : VersionsListBox.Items.Count;
        for (int i = index + direction; i >= 0 && i < VersionsListBox.Items.Count; i += direction)
        {
            if (VersionsListBox.Items[i] is not ManagedClient { CanLaunch: true, NeedsConsent: false } client)
                continue;
            VersionsListBox.SelectedItem = client;
            VersionsListBox.ScrollIntoView(client);
            FocusList();
            ItemScrolled?.Invoke(this, client);
            break;
        }
        e.Handled = true;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer)
                return viewer;
            if (FindScrollViewer(child) is ScrollViewer nested)
                return nested;
        }
        return null;
    }

    private static bool IsInsideButton(DependencyObject? source, DependencyObject stop)
    {
        while (source != null && !ReferenceEquals(source, stop))
        {
            if (source is ButtonBase)
                return true;
            source = source is Visual || source is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }
}
