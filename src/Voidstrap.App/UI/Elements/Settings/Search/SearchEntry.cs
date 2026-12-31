using Voidstrap.Core.Search;
using Voidstrap.UI.Elements.Overlay;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal enum SearchGroup
{
    Dock,
    Pages,
    Settings,
    Actions,
    FastFlags,
    Mods,
    Accounts,
    Games,
    Users,
}

internal sealed record SearchEntry(string Id, SearchGroup Group, string Title, SymbolRegular Icon, Action<MainWindow>? Open = null)
{
    public Action<SessionDock>? OpenInDock { get; init; }

    public string Place { get; init; } = "";

    public string Detail { get; init; } = "";

    public string Shortcut { get; init; } = "";

    public string? ImageUrl { get; init; }

    public string StartSection { get; init; } = "";

    public double Boost { get; init; }

    public IReadOnlyList<SearchPart> Parts { get; init; } = [];
}
