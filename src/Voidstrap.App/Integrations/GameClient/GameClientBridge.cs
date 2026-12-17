using System.Collections;
using System.Reflection;
using System.Resources;
using System.Text.Json.Nodes;
using Voidstrap.Integrations.VoidRender;
using Voidstrap.UI.Converters;
using Voidstrap.UI.ViewModels.Pages;

namespace Voidstrap.Integrations.GameClient;

internal static class GameClientBridge
{
    public const string FileName = "GameClientBridge.json";

    private const string StringPrefix = "GameClient.";

    private const int MaxRecentGames = 60;

    private static readonly TimeSpan AccountTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan AvatarTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan HistoryTimeout = TimeSpan.FromSeconds(8);

    private static readonly string[] SecretMarkers = ["Token", "Cookie", "Password", "Secret", "ApiKey"];

    public static string FilePath => Path.Combine(Paths.Cache, FileName);

    public static async Task<string?> WriteAsync(CancellationToken token)
    {
        const string LOG_IDENT = "GameClientBridge::WriteAsync";
        try
        {
            CultureInfo culture = Locale.CurrentCulture;
            JsonObject root = new()
            {
                ["version"] = 1,
                ["language"] = App.Settings.Prop.Locale,
                ["groupSeparator"] = culture.NumberFormat.NumberGroupSeparator,
                ["rightToLeft"] = Locale.RightToLeft,
                ["strings"] = BuildStrings(culture),
                ["languages"] = BuildLanguages(),
                ["locales"] = BuildLocales(),
                ["settingsPath"] = App.Settings.FileLocation,
                ["voidstrapPath"] = Paths.Process,
                ["settings"] = BuildSettings(culture),
            };
            string? place = await GameClientMaps.ExtractAsync(GameClientMaps.Default, token).ConfigureAwait(false);
            root["placePath"] = place ?? "";
            CurrentAccountInfo? account = await ResolveAccountAsync(token).ConfigureAwait(false);
            if (account != null)
            {
                root["user"] = new JsonObject
                {
                    ["id"] = account.UserId,
                    ["name"] = account.Username,
                    ["displayName"] = account.DisplayName,
                    ["headshotUrl"] = account.AvatarUrl ?? "",
                    ["premium"] = await FetchPremiumAsync(account.UserId, token).ConfigureAwait(false),
                };
                VoidRenderAvatarFiles? avatar = await FetchAvatarAsync(account.UserId, token).ConfigureAwait(false);
                if (avatar != null)
                {
                    string? idle = await FetchIdleAnimationAsync(account.UserId, avatar, token).ConfigureAwait(false);
                    root["avatar"] = new JsonObject { ["objPath"] = avatar.ObjPath, ["mtlPath"] = avatar.MtlPath, ["idleAnimationPath"] = idle ?? "" };
                }
            }
            root["accounts"] = await BuildAccountsAsync(account?.UserId ?? 0, token).ConfigureAwait(false);
            root["recentGames"] = await BuildRecentGamesAsync(token).ConfigureAwait(false);
            Directory.CreateDirectory(Paths.Cache);
            string path = FilePath;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(temp, root.ToJsonString(), new UTF8Encoding(false), token).ConfigureAwait(false);
            File.Move(temp, path, true);
            App.Logger.WriteLine(LOG_IDENT, "Wrote the Game Client bridge file");
            return path;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return null;
        }
    }

    private static JsonObject BuildStrings(CultureInfo culture)
    {
        JsonObject strings = new();
        foreach (string key in ResourceKeys().Where(key => key.StartsWith(StringPrefix, StringComparison.Ordinal) || ExtraStringKeys.Contains(key)).Order(StringComparer.Ordinal))
            strings[key] = Strings.ResourceManager.GetStringSafe(key, culture);
        return strings;
    }

    private static readonly string[] ExtraStringKeys = ["Ui.TitleBar.Minimize", "Ui.TitleBar.Maximize", "Ui.TitleBar.Restore"];

    private static CultureInfo CultureFor(string identifier)
    {
        if (identifier == Locale.DefaultLocale)
            return CultureInfo.InstalledUICulture;
        try
        {
            return new CultureInfo(identifier);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private static JsonObject BuildLocales()
    {
        JsonObject locales = new();
        Dictionary<string, string> titles = SettingTitleKeys();
        EnumNameConverter enumNames = new();
        foreach (string identifier in Locale.SupportedLocales.Keys)
        {
            CultureInfo culture = CultureFor(identifier);
            JsonObject settings = new();
            foreach (PropertyInfo property in SettingProperties())
            {
                Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                JsonObject text = new();
                if (titles.TryGetValue(property.Name, out string? titleKey))
                    AddSettingText(text, titleKey, culture);
                if (type.IsEnum)
                {
                    JsonArray labels = new();
                    foreach (object option in Enum.GetValues(type))
                        labels.Add(enumNames.Convert(option, typeof(string), null!, culture) as string ?? option.ToString());
                    text["options"] = labels;
                }
                if (text.Count > 0)
                    settings[property.Name] = text;
            }
            locales[identifier] = new JsonObject
            {
                ["groupSeparator"] = culture.NumberFormat.NumberGroupSeparator,
                ["rightToLeft"] = Locale.IsRightToLeftLanguage(culture.Name),
                ["strings"] = BuildStrings(culture),
                ["settings"] = settings,
            };
        }
        return locales;
    }

    private static IEnumerable<PropertyInfo> SettingProperties() =>
        typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0 && !IsHidden(property.Name) && DescribeType(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) != null)
            .OrderBy(property => property.Name, StringComparer.Ordinal);

    private static void AddSettingText(JsonObject entry, string titleKey, CultureInfo culture)
    {
        entry["title"] = Strings.ResourceManager.GetStringSafe(titleKey, culture);
        string? description = Strings.ResourceManager.GetString(titleKey[..^".Title".Length] + ".Description", culture);
        if (!string.IsNullOrWhiteSpace(description))
            entry["description"] = description;
        string[] segments = titleKey.Split('.');
        if (segments.Length >= 3)
        {
            string group = segments[1];
            entry["group"] = group;
            entry["groupTitle"] = Strings.ResourceManager.GetString($"Menu.{group}.Title", culture) ?? "";
            entry["groupDescription"] = Strings.ResourceManager.GetString($"Menu.{group}.Description", culture) ?? "";
        }
    }

    private static List<string> ResourceKeys()
    {
        List<string> keys = new();
        ResourceSet? set = Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, true);
        if (set == null)
            return keys;
        foreach (DictionaryEntry entry in set)
        {
            if (entry.Key is string key)
                keys.Add(key);
        }
        return keys;
    }

    private static JsonArray BuildLanguages()
    {
        JsonArray languages = new();
        foreach (KeyValuePair<string, string> locale in Locale.SupportedLocales)
        {
            languages.Add(new JsonObject
            {
                ["code"] = locale.Key,
                ["name"] = locale.Key == Locale.DefaultLocale ? Strings.Common_SystemDefault : locale.Value,
            });
        }
        return languages;
    }

    private static JsonArray BuildSettings(CultureInfo culture)
    {
        Dictionary<string, string> titles = SettingTitleKeys();
        JsonArray settings = new();
        AppSettings instance = App.Settings.Prop;
        EnumNameConverter enumNames = new();
        foreach (PropertyInfo property in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0 || IsHidden(property.Name))
                continue;
            Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            string? kind = DescribeType(type);
            if (kind == null)
                continue;
            object? value;
            try
            {
                value = property.GetValue(instance);
            }
            catch (TargetInvocationException)
            {
                continue;
            }
            JsonObject entry = new()
            {
                ["name"] = property.Name,
                ["type"] = kind,
                ["value"] = JsonSerializer.SerializeToNode(value, property.PropertyType, JsonOptions.Compact),
            };
            if (type.IsEnum)
            {
                JsonArray options = new();
                foreach (object option in Enum.GetValues(type))
                {
                    options.Add(new JsonObject
                    {
                        ["value"] = JsonSerializer.SerializeToNode(option, type, JsonOptions.Compact),
                        ["label"] = enumNames.Convert(option, typeof(string), null!, culture) as string ?? option.ToString(),
                    });
                }
                entry["options"] = options;
            }
            if (titles.TryGetValue(property.Name, out string? titleKey))
            {
                AddSettingText(entry, titleKey, culture);
                entry["localized"] = true;
            }
            else
            {
                entry["title"] = property.Name;
                entry["localized"] = false;
            }
            settings.Add(entry);
        }
        return settings;
    }

    private static Dictionary<string, string> SettingTitleKeys()
    {
        Dictionary<string, string> titles = new(StringComparer.OrdinalIgnoreCase);
        foreach (string key in ResourceKeys().Where(key => key.EndsWith(".Title", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            string[] parts = key.Split('.');
            if (parts.Length < 3)
                continue;
            for (int skip = 1; skip <= Math.Min(2, parts.Length - 2); skip++)
                titles.TryAdd(string.Concat(parts[skip..^1]), key);
            titles.TryAdd(parts[^2], key);
        }
        return titles;
    }

    private static string? DescribeType(Type type)
    {
        if (type == typeof(bool))
            return "bool";
        if (type.IsEnum)
            return "enum";
        if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(uint))
            return "int";
        if (type == typeof(double) || type == typeof(float) || type == typeof(decimal))
            return "double";
        if (type == typeof(string))
            return "string";
        return null;
    }

    private static bool IsHidden(string name) =>
        name.Contains("MultiInstance", StringComparison.OrdinalIgnoreCase)
        || name.Contains("MultiAccount", StringComparison.OrdinalIgnoreCase)
        || SecretMarkers.Any(marker => name.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static async Task<CurrentAccountInfo?> ResolveAccountAsync(CancellationToken token)
    {
        const string LOG_IDENT = "GameClientBridge::ResolveAccountAsync";
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(AccountTimeout);
        try
        {
            await SavedAccounts.RefreshCurrentAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteLine(LOG_IDENT, "The signed in account took too long to refresh");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The signed in account could not be refreshed: " + ex.Message);
        }
        return SavedAccounts.Current;
    }

    private static async Task<bool> FetchPremiumAsync(long userId, CancellationToken token)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(AccountTimeout);
        try
        {
            string url = "https://premiumfeatures.roblox.com/v1/users/" + userId.ToString(CultureInfo.InvariantCulture) + "/validate-membership";
            string? body = await RobloxCookie.GetAuthenticatedStringAsync(url, timeout.Token).ConfigureAwait(false);
            return bool.TryParse(body?.Trim(), out bool premium) && premium;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task<JsonArray> BuildAccountsAsync(long currentUserId, CancellationToken token)
    {
        const string LOG_IDENT = "GameClientBridge::BuildAccountsAsync";
        JsonArray accounts = new();
        List<SavedAccount> saved;
        try
        {
            saved = await SavedAccounts.LoadAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The saved accounts could not be read: " + ex.Message);
            return accounts;
        }
        List<SavedAccount> usable = saved
            .Where(account => account.UserId > 0 && !account.Expired)
            .DistinctBy(account => account.UserId)
            .OrderByDescending(account => account.UserId == currentUserId)
            .ThenBy(account => account.Order)
            .ToList();
        Dictionary<long, string> headshots = new();
        using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(AccountTimeout);
            try
            {
                headshots = await SavedAccounts.GetAvatarsAsync(usable.Select(account => account.UserId), timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                App.Logger.WriteLine(LOG_IDENT, "The account pictures took too long to load");
            }
        }
        foreach (SavedAccount account in usable)
        {
            accounts.Add(new JsonObject
            {
                ["id"] = account.UserId,
                ["name"] = account.Username,
                ["displayName"] = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName,
                ["headshotUrl"] = headshots.TryGetValue(account.UserId, out string? headshot) ? headshot : "",
                ["current"] = account.UserId == currentUserId,
            });
        }
        return accounts;
    }

    private static async Task<string?> FetchIdleAnimationAsync(long userId, VoidRenderAvatarFiles avatar, CancellationToken token)
    {
        const string LOG_IDENT = "GameClientBridge::FetchIdleAnimationAsync";
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(AvatarTimeout);
        try
        {
            return await VoidRenderIdleAnimation.FetchAsync(userId, Path.GetDirectoryName(avatar.ObjPath) ?? "", timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteLine(LOG_IDENT, "The idle animation took too long to download");
            return null;
        }
    }

    private static async Task<VoidRenderAvatarFiles?> FetchAvatarAsync(long userId, CancellationToken token)
    {
        const string LOG_IDENT = "GameClientBridge::FetchAvatarAsync";
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(AvatarTimeout);
        try
        {
            return await VoidRenderAvatar.FetchAsync(userId, timeout.Token).ConfigureAwait(false) ?? VoidRenderAvatar.FindCached(userId);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteLine(LOG_IDENT, "The 3D avatar took too long to download");
            return VoidRenderAvatar.FindCached(userId);
        }
    }

    private static async Task<JsonArray> BuildRecentGamesAsync(CancellationToken token)
    {
        const string LOG_IDENT = "GameClientBridge::BuildRecentGamesAsync";
        JsonArray games = new();
        List<ActivityData> history;
        try
        {
            history = await Task.Run(HomePageViewModel.ReadFromFile, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The play history could not be read: " + ex.Message);
            return games;
        }
        List<ActivityData> entries = history
            .Where(entry => entry.PlaceId > 0)
            .OrderByDescending(entry => entry.TimeJoined)
            .DistinctBy(entry => entry.PlaceId)
            .Take(MaxRecentGames)
            .ToList();
        string ids = string.Join(',', entries.Select(entry => entry.UniverseId).Where(id => id > 0).Distinct());
        if (ids.Length > 0)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(HistoryTimeout);
            try
            {
                await UniverseDetails.FetchBulk(ids, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                App.Logger.WriteLine(LOG_IDENT, "The game details took too long to load");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                App.Logger.WriteLine(LOG_IDENT, "The game details could not be loaded: " + ex.Message);
            }
        }
        foreach (ActivityData entry in entries)
        {
            string jobId = Guid.TryParse(entry.JobId, out _) ? entry.JobId : "";
            UniverseDetails? details = entry.UniverseDetails ?? UniverseDetails.LoadFromCache(entry.UniverseId);
            JsonObject game = new()
            {
                ["placeId"] = entry.PlaceId,
                ["universeId"] = entry.UniverseId,
                ["jobId"] = jobId,
                ["name"] = details?.Data?.Name is { Length: > 0 } name ? name : entry.PlaceId.ToString(CultureInfo.InvariantCulture),
                ["iconUrl"] = details?.Thumbnail?.ImageUrl ?? "",
            };
            if (details?.Data != null)
                game["playing"] = details.Data.Playing;
            games.Add(game);
        }
        return games;
    }
}
