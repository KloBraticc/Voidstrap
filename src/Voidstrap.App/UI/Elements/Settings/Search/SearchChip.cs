namespace Voidstrap.UI.Elements.Settings.Search;

internal sealed record SearchChip(SearchGroup? Group, string Title, int Count, bool IsActive)
{
    public string CountText => Count > 0 ? Count.ToString(CultureInfo.CurrentCulture) : "";

    public bool HasCount => Count > 0;

    public override string ToString() => HasCount ? Title + " " + CountText : Title;
}
