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
        Visibility = Visibility.Collapsed;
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
        Show(null);
        if (universeId <= 0)
            return;
        AiContentResult? cached = await Task.Run(() => AiContentDetector.GetCached(universeId));
        if (universeId != UniverseId)
            return;
        Show(cached);
        AiContentResult? result = await Task.Run(() => AiContentDetector.CheckAsync(universeId));
        if (universeId == UniverseId)
            Show(result);
    }

    private void Show(AiContentResult? result)
    {
        AiContentKind kind = result?.Kind ?? AiContentKind.None;
        if (kind == AiContentKind.None)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        InitializeComponent();
        AssistantText.Visibility = kind == AiContentKind.Assistant ? Visibility.Visible : Visibility.Collapsed;
        BuildText.Visibility = kind == AiContentKind.Build ? Visibility.Visible : Visibility.Collapsed;
        Pill.ToolTip = kind == AiContentKind.Assistant ? Strings.AiContent_Tooltip : Strings.AiContent_BuildTooltip;
        Visibility = Visibility.Visible;
    }
}
