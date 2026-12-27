using System.Windows;
using Voidstrap.Integrations.TextureSwaps;
using Voidstrap.UI.Elements.Controls;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

// One card for every entry of TextureSwaps.All
public partial class AdvancedFastFlagsPage : UiPage
{
    public AdvancedFastFlagsPage()
    {
        InitializeComponent();
        PausedNotice.Visibility = TextureSwaps.ApplyToPlayer(App.Settings.Prop) ? Visibility.Collapsed : Visibility.Visible;
        ShowCards();
    }

    private void ShowCards()
    {
        Cards.Children.Clear();
        foreach (TextureSwap swap in TextureSwaps.All)
            Cards.Children.Add(new TextureSwapCard(swap));
    }

    private void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        TextureSwaps.Reset(App.Settings.Prop);
        App.Settings.SaveDeferred();
        ShowCards();
    }
}
