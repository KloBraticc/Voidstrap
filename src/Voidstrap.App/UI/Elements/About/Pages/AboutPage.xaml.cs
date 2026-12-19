using System.Windows;
using Voidstrap.UI.ViewModels.About;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.About.Pages;

public partial class AboutPage : UiPage
{
    public AboutPage()
    {
        DataContext = new AboutViewModel();
        InitializeComponent();
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url })
            Utilities.OpenWebLink(url);
    }

    private void Hyperlink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkContentElement { Tag: string url })
            Utilities.OpenWebLink(url);
    }
}
