using System.Windows;
using Voidstrap.UI.ViewModels.About;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.About.Pages;

public partial class SupportersPage : UiPage
{
    private readonly SupportersViewModel _viewModel = new SupportersViewModel();

    private Window? _owner;

    public SupportersPage()
    {
        DataContext = _viewModel;
        InitializeComponent();
        Loaded += UiPage_Loaded;
    }

    private void UiPage_Loaded(object sender, RoutedEventArgs e)
    {
        _viewModel.UpdateColumns(ActualWidth);
        Window? window = Window.GetWindow(this);
        if (window == null || ReferenceEquals(window, _owner))
            return;

        if (_owner != null)
            _owner.Closed -= Owner_Closed;
        _owner = window;
        _owner.Closed += Owner_Closed;
    }

    private void Owner_Closed(object? sender, EventArgs e)
    {
        if (_owner != null)
        {
            _owner.Closed -= Owner_Closed;
            _owner = null;
        }
        Loaded -= UiPage_Loaded;
        _viewModel.Dispose();
    }

    private void UiPage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            _viewModel.UpdateColumns(e.NewSize.Width);
    }
}
