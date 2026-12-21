using System.Windows;
using System.Windows.Controls;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

public partial class AiContentTag : UserControl
{
    public static readonly DependencyProperty UniverseIdProperty = DependencyProperty.Register(
        nameof(UniverseId),
        typeof(long),
        typeof(AiContentTag),
        new PropertyMetadata(0L, OnUniverseIdChanged)
    );

    public AiContentTag()
    {
        InitializeComponent();
    }

    public long UniverseId
    {
        get => (long)GetValue(UniverseIdProperty);
        set => SetValue(UniverseIdProperty, value);
    }

    private static void OnUniverseIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => _ = ((AiContentTag)d).RefreshAsync();

    private async Task RefreshAsync()
    {
        long universeId = UniverseId;
        Show(AiContentDetector.GetCached(universeId));
        if (universeId <= 0)
            return;
        AiContentResult? result = await AiContentDetector.CheckAsync(universeId);
        if (universeId == UniverseId)
            Show(result);
    }

    private void Show(AiContentResult? result) => Visibility = result is { UsesAi: true } ? Visibility.Visible : Visibility.Collapsed;
}
