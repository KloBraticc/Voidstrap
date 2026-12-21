using System.Windows;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionReviewPanel : Window
{
    public SessionReviewPanel(ActivityWatcher? activity)
    {
        InitializeComponent();
        if (activity?.Data is { } game)
            Reviews.SetGame(game.UniverseId, game.PlaceId);
    }
}
