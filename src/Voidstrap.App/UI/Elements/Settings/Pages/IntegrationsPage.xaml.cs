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
    private readonly IntegrationsViewModel _viewModel;
    private Window? _ownerWindow;
    private bool _runtimeEventsSubscribed;

    internal static bool? PendingRuntimeTabRosemary;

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

    internal void SelectRuntimeTab(bool? useRosemary = null)
    {
        PendingRuntimeTabRosemary = null;
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            return;
        }
        UpdateRuntimeTabs();
        bool rosemary = useRosemary ?? Voidstrap.Utility.LinuxRuntimeChoice.PageUsesRosemary;
        TabItem target = rosemary ? RosemaryTabItem : SoberTabItem;
        if (target.Visibility == Visibility.Visible)
        {
            IntegrationsTabs.SelectedItem = target;
        }
        else if (SoberTabItem.Visibility == Visibility.Visible)
        {
            IntegrationsTabs.SelectedItem = SoberTabItem;
        }
        else if (RosemaryTabItem.Visibility == Visibility.Visible)
        {
            IntegrationsTabs.SelectedItem = RosemaryTabItem;
        }
    }

    private void UpdateRuntimeTabs()
    {
        bool linux = Voidstrap.Utility.Platform.UsesLinuxHost;
        bool rosemary = linux && Voidstrap.Utility.LinuxRuntimeChoice.PageUsesRosemary;
        SoberTabItem.Visibility = linux && !rosemary ? Visibility.Visible : Visibility.Collapsed;
        RosemaryTabItem.Visibility = rosemary ? Visibility.Visible : Visibility.Collapsed;
        if (rosemary && ReferenceEquals(IntegrationsTabs.SelectedItem, SoberTabItem))
        {
            IntegrationsTabs.SelectedItem = RosemaryTabItem;
        }
        else if (linux && !rosemary && ReferenceEquals(IntegrationsTabs.SelectedItem, RosemaryTabItem))
        {
            IntegrationsTabs.SelectedItem = SoberTabItem;
        }
        else if (!linux && (ReferenceEquals(IntegrationsTabs.SelectedItem, SoberTabItem) || ReferenceEquals(IntegrationsTabs.SelectedItem, RosemaryTabItem)))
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
