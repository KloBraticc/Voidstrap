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

    private static void OnUniverseIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        _ = RefreshAsync(new WeakReference<AiContentTag>((AiContentTag)d), (long)e.NewValue);

    private static async Task RefreshAsync(WeakReference<AiContentTag> tag, long universeId)
    {
        bool ready = AiContentDetector.IsCacheReady;
        Show(tag, universeId, ready ? AiContentDetector.GetCached(universeId) : null);
        if (universeId <= 0)
            return;
        if (!ready)
            Show(tag, universeId, await Task.Run(() => AiContentDetector.GetCached(universeId)));
        Show(tag, universeId, await Task.Run(() => AiContentDetector.CheckAsync(universeId)));
    }

    private static void Show(WeakReference<AiContentTag> tag, long universeId, AiContentResult? result)
    {
        if (tag.TryGetTarget(out AiContentTag? target) && target.UniverseId == universeId)
            target.Show(result);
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
