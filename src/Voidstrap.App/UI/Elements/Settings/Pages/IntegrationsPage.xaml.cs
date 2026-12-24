using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using Voidstrap.Integrations;
using Voidstrap.Models;
using Voidstrap.UI.Elements.Controls;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class IntegrationsPage : UiPage
{
    private const double NarrowChecksWidth = 560;

    private readonly IntegrationsViewModel _viewModel;
    private Window? _ownerWindow;
    private bool _runtimeEventsSubscribed;

    internal static bool? PendingRuntimeTabRosemary;
    internal static string? PendingRuntimeTabKey;

    public IntegrationsPage()
    {
        ActivityWatcher? activeWatcher = Watcher.Current?.ActivityWatcher;
        _viewModel = new IntegrationsViewModel(activeWatcher ?? new ActivityWatcher(), activeWatcher == null);
        base.DataContext = _viewModel;
        InitializeComponent();
        UpdateRuntimeTabs();
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void RpcChecks_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RpcChecks.Columns = e.NewSize.Width < NarrowChecksWidth ? 2 : 4;
    }

    internal void SelectRuntimeTab(bool? useRosemary = null)
    {
        PendingRuntimeTabRosemary = null;
        PendingRuntimeTabKey = null;
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return;

        SelectRuntimeTabByRuntime(useRosemary.HasValue
            ? useRosemary.Value ? Voidstrap.Utility.LinuxRuntimeChoice.Rosemary : Voidstrap.Utility.LinuxRuntimeChoice.Sober
            : Voidstrap.Utility.LinuxRuntimeChoice.PageRuntime);
    }

    internal void SelectRuntimeTabByRuntime(string? runtime = null)
    {
        PendingRuntimeTabKey = null;
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return;
        UpdateRuntimeTabs();
        string selectedRuntime = runtime ?? Voidstrap.Utility.LinuxRuntimeChoice.PageRuntime;
        TabItem target = string.Equals(selectedRuntime, Voidstrap.Utility.LinuxRuntimeChoice.Mocktail, StringComparison.OrdinalIgnoreCase)
            ? MocktailTabItem
            : string.Equals(selectedRuntime, Voidstrap.Utility.LinuxRuntimeChoice.Rosemary, StringComparison.OrdinalIgnoreCase)
                ? RosemaryTabItem
                : SoberTabItem;
        if (target.Visibility == Visibility.Visible)
            IntegrationsTabs.SelectedItem = target;
        else if (SoberTabItem.Visibility == Visibility.Visible)
            IntegrationsTabs.SelectedItem = SoberTabItem;
        else if (RosemaryTabItem.Visibility == Visibility.Visible)
            IntegrationsTabs.SelectedItem = RosemaryTabItem;
        else if (MocktailTabItem.Visibility == Visibility.Visible)
            IntegrationsTabs.SelectedItem = MocktailTabItem;
    }

    private void UpdateRuntimeTabs()
    {
        bool linux = Voidstrap.Utility.Platform.UsesLinuxHost;
        string runtime = Voidstrap.Utility.LinuxRuntimeChoice.PageRuntime;
        bool rosemary = linux && string.Equals(runtime, Voidstrap.Utility.LinuxRuntimeChoice.Rosemary, StringComparison.OrdinalIgnoreCase);
        bool mocktail = linux && string.Equals(runtime, Voidstrap.Utility.LinuxRuntimeChoice.Mocktail, StringComparison.OrdinalIgnoreCase);
        SoberTabItem.Visibility = linux && !rosemary && !mocktail ? Visibility.Visible : Visibility.Collapsed;
        RosemaryTabItem.Visibility = rosemary ? Visibility.Visible : Visibility.Collapsed;
        MocktailTabItem.Visibility = mocktail ? Visibility.Visible : Visibility.Collapsed;
        if (!linux && (ReferenceEquals(IntegrationsTabs.SelectedItem, SoberTabItem)
            || ReferenceEquals(IntegrationsTabs.SelectedItem, RosemaryTabItem)
            || ReferenceEquals(IntegrationsTabs.SelectedItem, MocktailTabItem)))
        {
            IntegrationsTabs.SelectedIndex = 0;
        }
    }

    private void OnLinuxRuntimeChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnLinuxRuntimeChanged(sender, e)));
            return;
        }
        UpdateRuntimeTabs();
        _viewModel.OnPropertyChanged(nameof(IntegrationsViewModel.LinuxPlayerRuntime));
        SelectRuntimeTabByRuntime();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (!ReferenceEquals(_ownerWindow, owner))
        {
            if (_ownerWindow != null)
            {
                _ownerWindow.Closed -= OnOwnerWindowClosed;
            }
            _ownerWindow = owner;
            if (_ownerWindow != null)
            {
                _ownerWindow.Closed += OnOwnerWindowClosed;
            }
        }
        if (!_runtimeEventsSubscribed)
        {
            Voidstrap.Utility.LinuxRuntimeChoice.Changed += OnLinuxRuntimeChanged;
            _runtimeEventsSubscribed = true;
        }
        UpdateRuntimeTabs();
        if (PendingRuntimeTabRosemary.HasValue)
        {
            SelectRuntimeTab(PendingRuntimeTabRosemary.Value);
        }
        else if (PendingRuntimeTabKey is not null)
        {
            SelectRuntimeTabByRuntime(PendingRuntimeTabKey);
        }
        else
        {
            SelectRuntimeTabByRuntime();
        }
        _viewModel.OnPropertyChanged(nameof(IntegrationsViewModel.LinuxPlayerRuntime));
        _viewModel.OnPropertyChanged("UncapFpsToggleEnabled");
        _viewModel.OnPropertyChanged("UncapFPS");
        StartRpcPreview();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (_runtimeEventsSubscribed)
        {
            Voidstrap.Utility.LinuxRuntimeChoice.Changed -= OnLinuxRuntimeChanged;
            _runtimeEventsSubscribed = false;
        }
        StopRpcPreview();
        if (_ownerWindow != null)
        {
            _ownerWindow.Closed -= OnOwnerWindowClosed;
            _ownerWindow = null;
        }
    }

    private void OnOwnerWindowClosed(object? sender, EventArgs e)
    {
        if (_ownerWindow != null)
        {
            _ownerWindow.Closed -= OnOwnerWindowClosed;
            _ownerWindow = null;
        }
        if (_runtimeEventsSubscribed)
        {
            Voidstrap.Utility.LinuxRuntimeChoice.Changed -= OnLinuxRuntimeChanged;
            _runtimeEventsSubscribed = false;
        }
        Loaded -= OnPageLoaded;
        Unloaded -= OnPageUnloaded;
        StopRpcPreview();
        _viewModel.Dispose();
        DataContext = null;
    }

    private void ValidateUInt32(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !uint.TryParse(e.Text, out var _);
    }
}
