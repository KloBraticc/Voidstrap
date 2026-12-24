namespace Voidstrap.Models;

public abstract record LicenseRow
{
    public bool First { get; init; }

    public bool Last { get; init; }
}

public sealed record LicenseProject(string Name, string License, string Url) : LicenseRow;

public sealed record LicenseNotice(string Title, string Detail, string[] Lines, bool Inventory = false) : LicenseRow;

public enum LicenseCaption
{
    Title,
    Notices,
    Loading,
    Failed,
}
