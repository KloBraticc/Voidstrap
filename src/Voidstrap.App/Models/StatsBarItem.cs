namespace Voidstrap.Models;

public sealed record StatsBarItem(string Label, double Value, string ValueText, string? Detail = null, bool Highlight = false);
