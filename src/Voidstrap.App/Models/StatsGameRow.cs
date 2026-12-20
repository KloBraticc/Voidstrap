using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Voidstrap.Models;

public sealed partial class StatsGameRow : ObservableObject
{
    public long UniverseId { get; init; }

    public string Rank { get; init; } = "";

    public bool IsTop { get; init; }

    public string Name { get; init; } = "";

    public string TimeText { get; init; } = "";

    public string ShareText { get; init; } = "";

    public string MetaText { get; init; } = "";

    public string Details { get; init; } = "";

    public GridLength FillWidth { get; init; }

    public GridLength RestWidth { get; init; }

    [ObservableProperty]
    private string? _iconUrl;
}
