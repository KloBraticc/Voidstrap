using System.Windows;
using Voidstrap.UI.ViewModels.About;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.About.Pages;

public partial class AboutPage : UiPage
{
    public AboutPage()
    {
        base.DataContext = new AboutViewModel();
        InitializeComponent();
    }
}
