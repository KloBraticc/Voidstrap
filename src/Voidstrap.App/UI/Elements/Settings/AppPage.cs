using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings;

internal sealed record AppPage(Type Type, string TitleKey, SymbolRegular Icon, params string[] Names)
{
    public string Name => Names[0];

    public string? SidebarKey { get; init; }

    public string Section { get; init; } = "";

    public Type? Host { get; init; }

    public Action<MainWindow>? Open { get; init; }

    public bool IsAvailable { get; init; } = true;
}
