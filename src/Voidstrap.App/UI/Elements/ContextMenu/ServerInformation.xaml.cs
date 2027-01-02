using System.Windows;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.ViewModels.ContextMenu;

namespace Voidstrap.UI.Elements.ContextMenu;

public partial class ServerInformation : WpfUiWindow
{
    private readonly ServerInformationViewModel _viewModel;
    private readonly FrameworkElement _body;

    public ServerInformation(ActivityWatcher activity)
    {
        InitializeComponent();
        _body = (FrameworkElement)Content;
        _viewModel = new ServerInformationViewModel(activity);
        DataContext = _viewModel;
        _body.IsVisibleChanged += OnBodyVisibleChanged;
    }

    private void OnBodyVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => _viewModel.SetActive(e.NewValue is true);

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsVisible)
            Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _body.IsVisibleChanged -= OnBodyVisibleChanged;
        _viewModel.Dispose();
        DataContext = null;
        base.OnClosed(e);
    }
}
