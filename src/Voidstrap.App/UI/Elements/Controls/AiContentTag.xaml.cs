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

    private void Show(AiContentResult? result)
    {
        AiContentKind kind = result?.Kind ?? AiContentKind.None;
        AssistantText.Visibility = kind == AiContentKind.Assistant ? Visibility.Visible : Visibility.Collapsed;
        BuildText.Visibility = kind == AiContentKind.Build ? Visibility.Visible : Visibility.Collapsed;
        Pill.ToolTip = kind switch
        {
            AiContentKind.Assistant => Strings.AiContent_Tooltip,
            AiContentKind.Build => Strings.AiContent_BuildTooltip,
            _ => null,
        };
        Visibility = kind == AiContentKind.None ? Visibility.Collapsed : Visibility.Visible;
    }
}
