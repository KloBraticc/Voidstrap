using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Voidstrap.Core;
using Voidstrap.Integrations.TextureSwaps;
using Voidstrap.Resources;
using Voidstrap.UI.Elements.Settings.Pages;

namespace Voidstrap.UI.Elements.Settings;

internal sealed class SearchCatalogOption
{
    public string Id { get; }

    public Type PageType { get; }

    public string TitleToken { get; }

    public string DescriptionToken { get; }

    public IReadOnlyList<string> Aliases { get; }

    public string TargetName { get; }

    public IReadOnlyList<string> Containers { get; }

    public bool HiddenByDefault { get; }

    public SearchCatalogOption(
        string id,
        Type pageType,
        string titleToken,
        string descriptionToken,
        IReadOnlyList<string> aliases,
        string targetName,
        IReadOnlyList<string> containers,
        bool hiddenByDefault
    )
    {
        HiddenByDefault = hiddenByDefault;
        Id = id;
        PageType = pageType;
        TitleToken = titleToken;
        DescriptionToken = descriptionToken;
        Aliases = aliases;
        TargetName = targetName;
        Containers = containers;
    }
}

internal static partial class SearchCatalog
{
    private static readonly object OptionsGate = new();

    private static IReadOnlyList<SearchCatalogOption>? _options;

    private static Task? _loadTask;

    public static IReadOnlyList<SearchCatalogOption> Options
    {
        get
        {
            lock (OptionsGate)
            {
                return _options ?? Array.Empty<SearchCatalogOption>();
            }
        }
    }

    public static Task LoadOptionsAsync()
    {
        lock (OptionsGate)
        {
            if (_options is { Count: > 0 })
            {
                return Task.CompletedTask;
            }
            return _loadTask ??= LoadOptionsCoreAsync();
        }
    }

    private static async Task LoadOptionsCoreAsync()
    {
        SearchCatalogOption[] loaded = Array.Empty<SearchCatalogOption>();
        try
        {
            IReadOnlyList<SettingsCatalogEntry> entries = await Task.Run(SettingsCatalog.Load).ConfigureAwait(false);
            loaded = entries
                .Where(static entry =>
                    entry.Kind == SettingsCatalogKind.Setting
                    && IsPageAvailableOnThisPlatform(entry.Source)
                    && entry.Platforms.All(IsVisibleOnThisPlatform)
                )
                .Select(static entry => new { Entry = entry, PageType = ResolvePageType(entry.Page) })
                .Where(static item => item.PageType is not null)
                .Select(static item => new SearchCatalogOption(
                    item.Entry.Id,
                    item.PageType!,
                    Token(item.Entry.Title),
                    Token(item.Entry.Description),
                    item.Entry.Bindings,
                    item.Entry.Name,
                    item.Entry.Containers.Select(static container => Token(container)).ToArray(),
                    false
                ))
                .ToArray();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("SearchCatalog", "Settings catalog load failed: " + ex.Message);
        }

        lock (OptionsGate)
        {
            if (loaded.Length > 0)
            {
                _options = [.. loaded, .. TextureSwapOptions()];
            }
            _loadTask = null;
        }
    }

    // The cards on this page are made from code, so the catalog can't read them from the page. An option leads to its card.
    private static IEnumerable<SearchCatalogOption> TextureSwapOptions()
    {
        foreach (TextureSwap swap in TextureSwaps.All)
        {
            yield return Option(swap.Title, swap.Description, []);
            foreach (SwapOption option in swap.Options)
                yield return Option(option.Title, option.Description, [Token(swap.Title)]);

            SearchCatalogOption Option(string title, string description, string[] containers) =>
                new("TextureSwaps.Card." + title, typeof(AdvancedFastFlagsPage), Token(title), Token(description), [], swap.Title, containers, false);
        }
    }

    private const string NvidiaTabPage = "NvidiaFastFlagsPage";

    private static readonly HashSet<string> WindowsOnlyPages = new(StringComparer.Ordinal)
    {
        "ShortcutsPage",
        "NvidiaFFlagEditorPage",
        "DownloadsPage",
        "DeploymentControllerPage",
    };

    private static bool IsPageAvailableOnThisPlatform(string sourcePage)
    {
        if (sourcePage == NvidiaTabPage)
            return (Voidstrap.Utility.Platform.IsWindows || Voidstrap.Utility.Platform.IsLinux) && Voidstrap.Utility.GpuInventory.HasNvidia;
        return Voidstrap.Utility.Platform.IsWindows || !WindowsOnlyPages.Contains(sourcePage);
    }

    private static bool IsVisibleOnThisPlatform(string member) =>
        typeof(PlatformFeatureVisibility)
            .GetProperty(member, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            ?.GetValue(null) is not System.Windows.Visibility visibility
        || visibility == System.Windows.Visibility.Visible;

    public static string Resolve(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }
        Match match = LocResourcePattern.Match(value);
        if (!match.Success)
            match = StringsResourcePattern.Match(value);
        return match.Success ? LocalizedStrings.Find(match.Groups[1].Value) ?? string.Empty : value;
    }

    private static Type? ResolvePageType(string page) =>
        typeof(SearchCatalog).Assembly.GetType("Voidstrap.UI.Elements.Settings.Pages." + page);

    private static string Token(string name) => "{resources:Loc " + name + "}";

    private static string Token(CatalogText text) => text.Key.Length > 0 ? Token(text.Key) : text.Plain;

    [GeneratedRegex(@"\{\s*resources:Loc\s+(?:Key\s*=\s*)?([A-Za-z0-9_]+)\s*\}")]
    private static partial Regex LocResourcePattern { get; }

    [GeneratedRegex("Strings\\.([A-Za-z0-9_]+)")]
    private static partial Regex StringsResourcePattern { get; }
}
