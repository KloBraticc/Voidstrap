using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using Voidstrap.UI.ViewModels.About;
using Wpf.Ui.Common;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.About.Pages;

public partial class AboutPage : UiPage
{
    private readonly AboutViewModel _viewModel = new AboutViewModel();

    private readonly DispatcherTimer _copiedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

    public AboutPage()
    {
        DataContext = _viewModel;
        InitializeComponent();
        RuntimeValue.Text = Environment.Version.ToString();
        Loaded += AboutPage_Loaded;
        Unloaded += AboutPage_Unloaded;
    }

    private void AboutPage_Loaded(object sender, RoutedEventArgs e)
    {
        _copiedTimer.Tick -= CopiedTimer_Tick;
        _copiedTimer.Tick += CopiedTimer_Tick;
    }

    private void AboutPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _copiedTimer.Stop();
        _copiedTimer.Tick -= CopiedTimer_Tick;
        ResetCopyButton();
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

    private void CopyBuild_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "AboutPage::CopyBuild_Click";
        StringBuilder text = new StringBuilder();
        text.Append("Voidstrap ").AppendLine(App.Version);
        text.Append(Strings.Ui_Pages_Updated).Append(": ").AppendLine(_viewModel.BuildTimestamp);
        if (App.IsActionBuild)
            text.Append(Strings.Ui_Misc2_CommitHash).Append(": ").AppendLine(_viewModel.CommitHash);
        text.Append(Strings.Menu_DotNetRuntime_Title).Append(": ").AppendLine(Environment.Version.ToString());
        text.Append(RuntimeInformation.OSDescription);

        bool copied;
        try
        {
            copied = ClipboardService.SetText(text.ToString());
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            copied = false;
        }

        if (!copied)
        {
            Frontend.ShowMessageBox(Strings.Ui_ClipboardUnavailable, MessageBoxImage.Warning);
            return;
        }

        CopyBuildButton.Content = Strings.Accounts_Copied;
        CopyBuildButton.Icon = SymbolRegular.Checkmark24;
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    private void CopiedTimer_Tick(object? sender, EventArgs e)
    {
        _copiedTimer.Stop();
        ResetCopyButton();
    }

    private void ResetCopyButton()
    {
        CopyBuildButton.SetBinding(System.Windows.Controls.ContentControl.ContentProperty, new Binding("[Common_CopyText]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay });
        CopyBuildButton.Icon = SymbolRegular.Copy24;
    }
}
