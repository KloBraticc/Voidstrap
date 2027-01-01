using System.Collections.Concurrent;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Voidstrap.UI.Elements.Controls;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.Integrations;

internal static partial class RobloxAvatar
{
    public const string BackgroundType = "AvatarBackground";

    internal const int BackgroundTypeId = 92;

    private const string AvatarUrl = "https://avatar.roblox.com/v4/avatar";

    private const string StateSelection = "?selectionTypes=AvatarModel&selectionTypes=Emotes&selectionTypes=Background";

    public const string EmoteType = "EmoteAnimation";

    public const int EmoteSlots = 8;

    public const string PositionKind = "position";

    public const string RotationKind = "rotation";

    public const string ScaleKind = "scale";

    public static readonly string[] AdjustKinds = [PositionKind, RotationKind, ScaleKind];

    public static readonly string[] AdjustAxes = ["X", "Y", "Z"];

    public static string AdjustKey(string typeName, string kind, string axis) => typeName + "." + kind + "." + axis;

    private const int InventoryPages = 3;

    private const long MaxSceneBytes = 48L * 1024 * 1024;

    public static readonly string[] BodyTypes = ["Torso", "RightArm", "LeftArm", "LeftLeg", "RightLeg", "Head", "DynamicHead", "Face"];

    public static readonly string[] ClothingTypes =
    [
        "TShirt",
        "Shirt",
        "Pants",
        "TShirtAccessory",
        "ShirtAccessory",
        "PantsAccessory",
        "JacketAccessory",
        "SweaterAccessory",
        "ShortsAccessory",
        "LeftShoeAccessory",
        "RightShoeAccessory",
        "DressSkirtAccessory",
    ];

    public static readonly string[] AccessoryTypes =
    [
        "Hat",
        "HairAccessory",
        "FaceAccessory",
        "NeckAccessory",
        "ShoulderAccessory",
        "FrontAccessory",
        "BackAccessory",
        "WaistAccessory",
        "EyebrowAccessory",
        "EyelashAccessory",
        "FaceMakeup",
        "LipMakeup",
        "EyeMakeup",
    ];

    public static readonly string[] AnimationTypes =
    [
        "ClimbAnimation",
        "FallAnimation",
        "IdleAnimation",
        "JumpAnimation",
        "RunAnimation",
        "SwimAnimation",
        "WalkAnimation",
        "MoodAnimation",
    ];

    public static readonly string[] BackgroundTypes = [BackgroundType];

    public static readonly string[] EmoteTypes = [EmoteType];

    public static readonly string[] RecentTypes = [.. AccessoryTypes, .. ClothingTypes, .. BodyTypes, .. AnimationTypes, EmoteType, BackgroundType];

    public static readonly string[] BodyColorParts = ["headColor3", "torsoColor3", "rightArmColor3", "leftArmColor3", "rightLegColor3", "leftLegColor3"];

    private static readonly HashSet<int> RigidAccessoryTypeIds = [8, 41, 42, 43, 44, 45, 46, 47];

    private static readonly Dictionary<string, int> LayeredOrder = new(StringComparer.Ordinal)
    {
        ["LeftShoeAccessory"] = 3,
        ["RightShoeAccessory"] = 3,
        ["PantsAccessory"] = 4,
        ["ShortsAccessory"] = 5,
        ["DressSkirtAccessory"] = 6,
        ["TShirtAccessory"] = 7,
        ["ShirtAccessory"] = 8,
        ["SweaterAccessory"] = 9,
        ["JacketAccessory"] = 10,
        ["HairAccessory"] = 11,
    };

    private static readonly int[] RetryDelaysMs = [1200, 2000, 3000, 4500, 6000];

    // Roblox's file servers refuse a file for a moment every now and then, which left avatars without that item
    private static readonly int[] AssetRetryDelaysMs = [150, 400, 1000, 2500];

    private static readonly TimeSpan AssetTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan LongestAssetPause = TimeSpan.FromSeconds(5);

    private const int AssetCacheLimit = 256;

    private static readonly TimeSpan AssetCacheLifetime = TimeSpan.FromDays(7);

    private const long SavedAssetsLimit = 500L * 1024 * 1024;

    private static readonly TimeSpan SavedAssetsKeptAfterUse = TimeSpan.FromDays(1);

    private static readonly TimeSpan SceneLifetime = TimeSpan.FromMinutes(5);

    private static readonly ConcurrentDictionary<long, byte[]> AssetCache = new();

    private static readonly ConcurrentDictionary<(long Id, bool HasLogin), bool> RefusedAssets = new();

    private static readonly Lock SceneGate = new();

    private static readonly System.Threading.Timer SceneExpiry = new(_ => ForgetScene());

    private static (string Signature, AvatarScene Scene)? _lastScene;

    private static (string Signature, Task<AvatarScene?> Build)? _preparing;

    private static readonly HttpClient CdnClient = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        DefaultRequestVersion = HttpVersion.Version20,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = MaxSceneBytes,
    };

    public static bool IsRigidAccessory(AvatarAsset asset) => RigidAccessoryTypeIds.Contains(asset.TypeId);

    public static string? DefaultMeta(string typeName) =>
        LayeredOrder.TryGetValue(typeName, out int order) ? "{\"order\":" + order.ToString(CultureInfo.InvariantCulture) + ",\"version\":1}" : null;

    private static string SavedStatePath(long userId) => Path.Combine(Paths.Cache, "AvatarStates", userId.ToString(CultureInfo.InvariantCulture) + ".json");

    public static string SnapshotPath(long userId) => Path.ChangeExtension(SavedStatePath(userId), ".frame");

    public static string Signature(AvatarState state) =>
        state.AvatarType
        + "|"
        + string.Join(",", state.Assets.Select(a => a.Id.ToString(CultureInfo.InvariantCulture) + ":" + a.MetaJson))
        + "|"
        + string.Join(",", state.Scales.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + "=" + s.Value.ToString("0.###", CultureInfo.InvariantCulture)))
        + "|"
        + string.Join(",", state.BodyColors.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key + "=" + c.Value));

    public static async Task<AvatarState?> ReadSavedAsync(long userId, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::ReadSavedAsync";
        try
        {
            string path = SavedStatePath(userId);
            return File.Exists(path) ? ParseState(await File.ReadAllTextAsync(path, token)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The last avatar could not be read: " + ex.Message);
            return null;
        }
    }

    internal static async Task SaveCacheAsync(string path, byte[] bytes)
    {
        const string LOG_IDENT = "RobloxAvatar::SaveCacheAsync";
        string partial = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(partial, bytes);
            File.Move(partial, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, Path.GetFileName(path) + " could not be saved for next time: " + ex.Message);
            try
            {
                File.Delete(partial);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    public static async Task<AvatarState?> GetAsync(long userId, string? cookie, CancellationToken token)
    {
        RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(AvatarUrl + StateSelection, cookie, token);
        if (response.StatusCode != 200 || string.IsNullOrEmpty(response.Body))
            return null;
        AvatarState? state = ParseState(response.Body);
        if (state != null)
            await SaveCacheAsync(SavedStatePath(userId), Encoding.UTF8.GetBytes(response.Body));
        return state;
    }

    public static async Task<AvatarState?> GetForUserAsync(long userId, CancellationToken token)
    {
        RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(
            AvatarUrl + "/users/" + userId.ToString(CultureInfo.InvariantCulture) + StateSelection,
            null,
            token
        );
        return response.Succeeded && !string.IsNullOrEmpty(response.Body) ? ParseState(response.Body) : null;
    }

    private static AvatarState? ParseState(string body)
    {
        const string LOG_IDENT = "RobloxAvatar::ParseState";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            JsonElement config = root;
            if (root.TryGetProperty("avatarModel", out JsonElement model) && model.ValueKind == JsonValueKind.Object)
            {
                config = root.TryGetProperty("avatarConfigurations", out JsonElement configurations) && configurations.ValueKind == JsonValueKind.Object ? configurations : model;
                root = model;
            }
            AvatarState state = new();
            if (root.TryGetProperty("playerAvatarType", out JsonElement type) && type.ValueKind == JsonValueKind.String)
                state.AvatarType = type.GetString() ?? "R15";
            if (root.TryGetProperty("scales", out JsonElement scales) && scales.ValueKind == JsonValueKind.Object)
                foreach (JsonProperty scale in scales.EnumerateObject())
                    if (scale.Value.ValueKind == JsonValueKind.Number)
                        state.Scales[scale.Name] = scale.Value.GetDouble();
            if (root.TryGetProperty("bodyColor3s", out JsonElement colors) && colors.ValueKind == JsonValueKind.Object)
                foreach (JsonProperty color in colors.EnumerateObject())
                    if (color.Value.ValueKind == JsonValueKind.String)
                        state.BodyColors[color.Name] = color.Value.GetString() ?? "";
            if (root.TryGetProperty("bodyColors", out JsonElement hexColors) && hexColors.ValueKind == JsonValueKind.Object)
                foreach (JsonProperty color in hexColors.EnumerateObject())
                    if (color.Value.ValueKind == JsonValueKind.String)
                        state.BodyColors[color.Name + "3"] = color.Value.GetString() ?? "";
            if (config.TryGetProperty("emotes", out JsonElement emotes) && emotes.ValueKind == JsonValueKind.Array)
                state.Emotes.AddRange(ParseEmotes(emotes));
            if (root.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (JsonElement asset in assets.EnumerateArray())
                {
                    if (ParseAsset(asset) is not AvatarAsset worn)
                        continue;
                    if (worn.TypeId == BackgroundTypeId)
                        state.Background = CreateBackground(worn.Id, worn.Name);
                    else
                        state.Assets.Add(worn);
                }
            if (
                config.TryGetProperty("background", out JsonElement background)
                && background.ValueKind == JsonValueKind.Object
                && background.TryGetProperty("backgroundAsset", out JsonElement backgroundAsset)
                && ParseAsset(backgroundAsset) is AvatarAsset shown
            )
                state.Background = CreateBackground(shown.Id, shown.Name);
            return state;
        }
        catch (JsonException ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The avatar response could not be parsed: " + ex.Message);
            return null;
        }
    }

    public static AvatarAsset CreateBackground(long id, string name) => new(id, name, BackgroundTypeId, BackgroundType, null);

    internal static AvatarAsset? ParseAsset(JsonElement asset)
    {
        if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("id", out JsonElement idEl) || !idEl.TryGetInt64(out long id) || id == 0)
            return null;
        string name = asset.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? "" : "";
        int typeId = 0;
        string typeName = "";
        if (asset.TryGetProperty("assetType", out JsonElement assetType) && assetType.ValueKind == JsonValueKind.Object)
        {
            typeId = assetType.TryGetProperty("id", out JsonElement typeIdEl) && typeIdEl.TryGetInt32(out int i) ? i : 0;
            typeName = assetType.TryGetProperty("name", out JsonElement typeNameEl) ? typeNameEl.GetString() ?? "" : "";
        }
        string? meta = asset.TryGetProperty("meta", out JsonElement metaEl) && metaEl.ValueKind == JsonValueKind.Object ? metaEl.GetRawText() : null;
        return new AvatarAsset(id, name, typeId, typeName, meta);
    }

    private static Task<AvatarRules>? _rulesTask;

    private static readonly ConcurrentDictionary<(bool Outfit, long Id), string> ThumbnailCache = new();

    public static Task<AvatarRules> LoadRulesAsync(CancellationToken token)
    {
        Task<AvatarRules>? cached = _rulesTask;
        if (cached != null && (!cached.IsCompleted || cached.IsCompletedSuccessfully && cached.Result.Types.Count > 0))
            return cached.WaitAsync(token);
        Task<AvatarRules> task = FetchRulesAsync();
        _rulesTask = task;
        return task.WaitAsync(token);
    }

    private static async Task<AvatarRules> FetchRulesAsync()
    {
        CancellationToken token = CancellationToken.None;
        const string LOG_IDENT = "RobloxAvatar::FetchRulesAsync";
        Dictionary<string, (int Id, int Max)> types = new(StringComparer.Ordinal);
        List<string> palette = new();
        Dictionary<string, (double Min, double Max)> bounds = new(StringComparer.Ordinal);
        AvatarRules rules = new(types, palette, bounds);
        RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync("https://avatar.roblox.com/v1/avatar-rules", null, token);
        if (response.StatusCode != 200 || string.IsNullOrEmpty(response.Body))
            return rules;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(response.Body);
            if (doc.RootElement.TryGetProperty("bodyColorsPalette", out JsonElement colors) && colors.ValueKind == JsonValueKind.Array)
                foreach (JsonElement color in colors.EnumerateArray())
                    if (
                        color.TryGetProperty("hexColor", out JsonElement hex)
                        && hex.ValueKind == JsonValueKind.String
                        && hex.GetString()?.TrimStart('#') is { Length: 6 } value
                        && value.All(Uri.IsHexDigit)
                    )
                        palette.Add(value.ToUpperInvariant());
            if (
                doc.RootElement.TryGetProperty("accessoryRefinementLowerBounds", out JsonElement lower)
                && doc.RootElement.TryGetProperty("accessoryRefinementUpperBounds", out JsonElement upper)
                && lower.ValueKind == JsonValueKind.Object
                && upper.ValueKind == JsonValueKind.Object
            )
                foreach (JsonProperty type in lower.EnumerateObject())
                foreach (string kind in AdjustKinds)
                foreach (string axis in AdjustAxes)
                {
                    string field = axis.ToLowerInvariant() + char.ToUpperInvariant(kind[0]) + kind[1..];
                    if (
                        type.Value.ValueKind == JsonValueKind.Object
                        && type.Value.TryGetProperty(kind, out JsonElement low)
                        && low.ValueKind == JsonValueKind.Object
                        && low.TryGetProperty(field, out JsonElement min)
                        && min.ValueKind == JsonValueKind.Number
                        && upper.TryGetProperty(type.Name, out JsonElement upperType)
                        && upperType.ValueKind == JsonValueKind.Object
                        && upperType.TryGetProperty(kind, out JsonElement high)
                        && high.ValueKind == JsonValueKind.Object
                        && high.TryGetProperty(field, out JsonElement max)
                        && max.ValueKind == JsonValueKind.Number
                        && max.GetDouble() > min.GetDouble()
                    )
                        bounds[AdjustKey(type.Name, kind, axis)] = (min.GetDouble(), max.GetDouble());
                }
            if (!doc.RootElement.TryGetProperty("wearableAssetTypes", out JsonElement wearable) || wearable.ValueKind != JsonValueKind.Array)
                return rules;
            foreach (JsonElement type in wearable.EnumerateArray())
            {
                string name = type.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? "" : "";
                int id = type.TryGetProperty("id", out JsonElement idEl) && idEl.TryGetInt32(out int i) ? i : 0;
                int max = type.TryGetProperty("maxNumber", out JsonElement maxEl) && maxEl.TryGetInt32(out int m) ? m : 1;
                if (name.Length > 0 && id > 0)
                    types[name.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal)] = (id, max);
            }
            types.TryAdd(BackgroundType, (BackgroundTypeId, 1));
        }
        catch (JsonException ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The avatar rules could not be parsed: " + ex.Message);
        }
        return rules;
    }

    public static Task<bool> SetWearingAsync(IReadOnlyList<AvatarAsset> assets, string? cookie, CancellationToken token)
    {
        JsonArray worn = new();
        foreach (AvatarAsset asset in assets)
            worn.Add((JsonNode)CreateWear(asset));
        return ChangeAsync("UpdateAssets", new JsonObject { ["assets"] = worn }, null, cookie, token);
    }

    public static Task<bool> SetBackgroundAsync(long assetId, string? cookie, CancellationToken token) =>
        ChangeAsync("UpdateBackground", null, new JsonObject { ["backgroundRequestModel"] = new JsonObject { ["id"] = assetId } }, cookie, token);

    internal static JsonObject CreateWear(AvatarAsset asset)
    {
        JsonObject wear = new() { ["id"] = asset.Id };
        if (asset.MetaJson != null)
            wear["meta"] = JsonNode.Parse(asset.MetaJson);
        return wear;
    }

    internal static string ToHexColor(string hex) => "#" + hex.TrimStart('#');

    internal static Task<RobloxApiResponse> UpdateAsync(IEnumerable<string> updateTypes, JsonObject? model, JsonObject? config, string? cookie, CancellationToken token)
    {
        JsonObject definition = new();
        if (model != null)
            definition["updateAvatarModel"] = model;
        if (config != null)
            definition["updateAvatarConfig"] = config;
        JsonObject body = new() { ["updateTypes"] = ToJsonArray(updateTypes), ["avatarDefinition"] = definition };
        return RobloxCookie.SendPatchWithCookieAsync(AvatarUrl, body.ToJsonString(), cookie, token);
    }

    internal static JsonArray ToJsonArray(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

    private static async Task<bool> ChangeAsync(string updateType, JsonObject? model, JsonObject? config, string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::ChangeAsync";
        RobloxApiResponse response = await UpdateAsync([updateType], model, config, cookie, token);
        if (response.StatusCode == 200 && !ReportsFailure(response.Body))
            return true;
        App.Logger?.WriteWarning(LOG_IDENT, "Roblox refused " + updateType + " with status " + response.StatusCode + ": " + response.Body);
        return false;
    }

    internal static bool ReportsFailure(string? body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body ?? "{}");
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("success", out JsonElement success) && success.ValueKind == JsonValueKind.False;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static Task<bool> SetAvatarTypeAsync(bool r15, string? cookie, CancellationToken token) =>
        ChangeAsync("UpdateAvatarType", new JsonObject { ["playerAvatarType"] = r15 ? "R15" : "R6" }, null, cookie, token);

    public static Task<bool> SetBodyColorsAsync(string hex, string? cookie, CancellationToken token)
    {
        JsonObject colors = new();
        foreach (string part in BodyColorParts)
            colors[part.TrimEnd('3')] = ToHexColor(hex);
        return ChangeAsync("UpdateBodyColors", new JsonObject { ["bodyColors"] = colors }, null, cookie, token);
    }

    public static Task<bool> EquipEmoteAsync(long assetId, int position, string? cookie, CancellationToken token) =>
        ChangeEmoteAsync(position, assetId, cookie, token);

    public static Task<bool> UnequipEmoteAsync(int position, string? cookie, CancellationToken token) => ChangeEmoteAsync(position, null, cookie, token);

    private static async Task<bool> ChangeEmoteAsync(int position, long? assetId, string? cookie, CancellationToken token)
    {
        List<AvatarEmote>? emotes = await ReadEmotesAsync(cookie, token);
        if (emotes == null)
            return false;
        emotes.RemoveAll(emote => emote.Position == position);
        if (assetId is long added)
            emotes.Add(new AvatarEmote(added, position));
        JsonArray equipped = new();
        foreach (AvatarEmote emote in emotes)
            equipped.Add((JsonNode)new JsonObject { ["assetId"] = emote.Id, ["position"] = emote.Position });
        return await ChangeAsync("UpdateEmotes", null, new JsonObject { ["emoteRequestModels"] = equipped }, cookie, token);
    }

    private static async Task<List<AvatarEmote>?> ReadEmotesAsync(string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::ReadEmotesAsync";
        RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(AvatarUrl + "?selectionTypes=Emotes", cookie, token);
        if (response.StatusCode == 200 && !string.IsNullOrEmpty(response.Body))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(response.Body);
                if (
                    doc.RootElement.TryGetProperty("avatarConfigurations", out JsonElement configurations)
                    && configurations.ValueKind == JsonValueKind.Object
                    && configurations.TryGetProperty("emotes", out JsonElement emotes)
                    && emotes.ValueKind == JsonValueKind.Array
                )
                    return ParseEmotes(emotes);
            }
            catch (JsonException ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The emotes could not be parsed: " + ex.Message);
                return null;
            }
        }
        App.Logger?.WriteWarning(LOG_IDENT, "The equipped emotes could not be read, status " + response.StatusCode);
        return null;
    }

    private static List<AvatarEmote> ParseEmotes(JsonElement emotes)
    {
        List<AvatarEmote> parsed = new();
        foreach (JsonElement emote in emotes.EnumerateArray())
        {
            long id = emote.TryGetProperty("assetId", out JsonElement idEl) && idEl.TryGetInt64(out long e) ? e : 0;
            int position = emote.TryGetProperty("position", out JsonElement positionEl) && positionEl.TryGetInt32(out int p) ? p : 0;
            if (id != 0 && position > 0)
                parsed.Add(new AvatarEmote(id, position));
        }
        return parsed;
    }

    public static Task<bool> SetScalesAsync(IReadOnlyDictionary<string, double> scales, string? cookie, CancellationToken token)
    {
        JsonObject values = new();
        foreach ((string name, double value) in scales)
            values[name] = Math.Round(value, 3);
        return ChangeAsync("UpdateScales", new JsonObject { ["scales"] = values }, null, cookie, token);
    }

    public static async Task<List<AvatarItemRow>> ListInventoryAsync(
        long userId,
        string[] types,
        string? cookie,
        CancellationToken token,
        int pages = InventoryPages
    )
    {
        const string LOG_IDENT = "RobloxAvatar::ListInventoryAsync";
        List<AvatarItemRow> rows = new();
        HashSet<long> seen = new();
        string? cursor = null;
        for (int page = 0; page < pages; page++)
        {
            string url =
                "https://inventory.roblox.com/v2/users/"
                + userId.ToString(CultureInfo.InvariantCulture)
                + "/inventory?assetTypes="
                + string.Join(",", types)
                + "&limit=100&sortOrder=Desc"
                + (cursor == null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token);
            if (response.StatusCode != 200 || string.IsNullOrEmpty(response.Body))
                break;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(response.Body);
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement el in data.EnumerateArray())
                    {
                        long id = el.TryGetProperty("assetId", out JsonElement idEl) && idEl.TryGetInt64(out long l) ? l : 0;
                        string name = el.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? "" : "";
                        string type = el.TryGetProperty("assetType", out JsonElement typeEl) && typeEl.ValueKind == JsonValueKind.String ? typeEl.GetString() ?? "" : "";
                        if (id != 0 && seen.Add(id))
                            rows.Add(new AvatarItemRow(id, name, type, false));
                    }
                cursor = root.TryGetProperty("nextPageCursor", out JsonElement next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            }
            catch (JsonException ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The inventory response could not be parsed: " + ex.Message);
                break;
            }
            if (string.IsNullOrEmpty(cursor))
                break;
        }
        return rows;
    }

    public static async Task FillThumbnailsAsync(IReadOnlyList<AvatarItemRow> rows, CancellationToken token)
    {
        foreach (bool outfits in new[] { false, true })
        {
            List<AvatarItemRow> group = rows.Where(r => r.IsOutfit == outfits && r.ImageUrl == null).ToList();
            foreach (AvatarItemRow row in group)
                if (ThumbnailCache.TryGetValue((outfits, row.Id), out string? known))
                    row.ImageUrl = known;
            group.RemoveAll(r => r.ImageUrl != null);
            List<long> remaining = group.Select(r => r.Id).Distinct().ToList();
            for (int attempt = 0; attempt <= RetryDelaysMs.Length && remaining.Count > 0; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(RetryDelaysMs[attempt - 1], token);
                List<Task<(List<long> Pending, Dictionary<long, string> Found)>> batches = new();
                for (int i = 0; i < remaining.Count; i += 50)
                    batches.Add(RequestThumbnailsAsync(remaining.GetRange(i, Math.Min(50, remaining.Count - i)), outfits, token));
                List<long> next = new();
                foreach (var batch in await Task.WhenAll(batches))
                {
                    next.AddRange(batch.Pending);
                    foreach ((long id, string url) in batch.Found)
                        ThumbnailCache[(outfits, id)] = url;
                    foreach (AvatarItemRow row in group)
                        if (batch.Found.TryGetValue(row.Id, out string? url))
                            row.ImageUrl = url;
                }
                if (token.IsCancellationRequested)
                    return;
                remaining = next;
            }
        }
    }

    private static async Task<(List<long> Pending, Dictionary<long, string> Found)> RequestThumbnailsAsync(List<long> ids, bool outfits, CancellationToken token)
    {
        Dictionary<long, string> found = new();
        List<long> pending = await RobloxOutfits.RequestThumbnailBatchAsync(ids, found, token, outfits ? "Outfit" : "Asset");
        return (pending, found);
    }

    public static async Task<string?> ThumbnailAsync(string type, long id, CancellationToken token)
    {
        List<long> ids = [id];
        for (int attempt = 0; attempt <= RetryDelaysMs.Length; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(RetryDelaysMs[attempt - 1], token);
            Dictionary<long, string> found = new();
            List<long> pending = await RobloxOutfits.RequestThumbnailBatchAsync(ids, found, token, type, "420x420");
            if (found.TryGetValue(id, out string? url))
                return url;
            if (pending.Count == 0)
                return null;
        }
        return null;
    }

    private static string AssetPath(string name) => Path.Combine(Paths.Cache, "AvatarAssets", name + ".bin");

    public static void TrimSavedAssets()
    {
        const string LOG_IDENT = "RobloxAvatar::TrimSavedAssets";
        DirectoryInfo folder = new(Path.Combine(Paths.Cache, "AvatarAssets"));
        if (!folder.Exists)
            return;
        DateTime keptSince = DateTime.UtcNow - SavedAssetsKeptAfterUse;
        long total = 0;
        long freed = 0;
        int removed = 0;
        foreach ((FileInfo file, DateTime used) in folder.EnumerateFiles("*.bin").Select(static file => (file, LastUse(file))).OrderByDescending(static entry => entry.Item2))
        {
            long size = RobloxInstallCompression.SizeOnDisk(file);
            total += size;
            if (total <= SavedAssetsLimit || used > keptSince)
                continue;
            try
            {
                file.Delete();
                removed++;
                freed += size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger?.WriteWarning(LOG_IDENT, file.Name + " could not be removed: " + ex.Message);
            }
        }
        if (removed > 0)
            App.Logger?.WriteLine(LOG_IDENT, $"Removed {removed} avatar files that were not used for the longest time, {freed / 1048576.0:0.0} MB");
    }

    private static DateTime LastUse(FileInfo file) =>
        file.LastAccessTimeUtc > file.LastWriteTimeUtc ? file.LastAccessTimeUtc : file.LastWriteTimeUtc;

    public static async Task<byte[]?> DownloadAssetAsync(long id, string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::DownloadAssetAsync";
        if (AssetCache.TryGetValue(id, out byte[]? cached))
            return cached;
        if (RefusedAssets.ContainsKey((id, !string.IsNullOrEmpty(cookie))))
            return null;
        string number = id.ToString(CultureInfo.InvariantCulture);
        string cachePath = AssetPath(number);
        try
        {
            FileInfo file = new(cachePath);
            if (file.Exists && file.Length > 0)
            {
                byte[] stored = await File.ReadAllBytesAsync(cachePath, token);
                AssetCache[id] = stored;
                if (DateTime.UtcNow - file.LastWriteTimeUtc >= AssetCacheLifetime)
                    _ = Task.Run(() => FetchAssetAsync(id, cookie, CancellationToken.None), CancellationToken.None);
                return stored;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The saved copy of asset " + number + " could not be read: " + ex.Message);
        }
        return await FetchAssetAsync(id, cookie, token);
    }

    private static async Task<byte[]?> FetchAssetAsync(long id, string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::FetchAssetAsync";
        for (int attempt = 0; ; attempt++)
        {
            (byte[]? bytes, string? problem) = await TryFetchAssetAsync(id, cookie, token);
            if (bytes != null)
                return bytes;
            if (RefusedAssets.ContainsKey((id, !string.IsNullOrEmpty(cookie))) || attempt == AssetRetryDelaysMs.Length)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Asset " + id.ToString(CultureInfo.InvariantCulture) + " could not be downloaded: " + problem);
                return null;
            }
            await Task.Delay(AssetRetryDelaysMs[attempt], token);
        }
    }

    private static async Task<(byte[]? Bytes, string? Problem)> TryFetchAssetAsync(long id, string? cookie, CancellationToken token)
    {
        string number = id.ToString(CultureInfo.InvariantCulture);
        List<(string Version, string? Login)> attempts = [("v2", cookie), ("v1", cookie)];
        if (!string.IsNullOrEmpty(cookie))
            attempts.Add(("v2", null));
        string? location = null;
        bool refused = true;
        foreach ((string version, string? login) in attempts)
        {
            (location, bool answered) = await FindAssetLocationAsync("https://assetdelivery.roblox.com/" + version + "/assetId/" + number, login, token);
            refused &= answered;
            if (location != null)
                break;
        }
        if (location == null)
        {
            if (refused)
                RefusedAssets[(id, !string.IsNullOrEmpty(cookie))] = true;
            return (null, "it has no download location");
        }
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(AssetTimeout);
        try
        {
            byte[] bytes = await CdnClient.GetByteArrayAsync(location, limit.Token);
            if (AssetCache.Count >= AssetCacheLimit)
                AssetCache.Clear();
            AssetCache[id] = bytes;
            await SaveCacheAsync(AssetPath(number), bytes);
            return (bytes, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException && !token.IsCancellationRequested)
        {
            return (null, ex.Message);
        }
    }

    public static void ReleaseAssets()
    {
        AssetCache.Clear();
        RefusedAssets.Clear();
    }

    private static async Task<(string? Location, bool Answered)> FindAssetLocationAsync(string url, string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::FindAssetLocationAsync";
        RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token);
        if (response.StatusCode == 429)
            await Task.Delay(response.RetryAfter is { } pause && pause > TimeSpan.Zero && pause < LongestAssetPause ? pause : LongestAssetPause, token);
        if (response.StatusCode != 200 || string.IsNullOrEmpty(response.Body))
            return (null, response.StatusCode is 400 or 403 or 404);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(response.Body);
            JsonElement root = doc.RootElement;
            List<string?> found = new();
            if (root.TryGetProperty("locations", out JsonElement locations) && locations.ValueKind == JsonValueKind.Array)
                foreach (JsonElement entry in locations.EnumerateArray())
                    if (entry.TryGetProperty("location", out JsonElement value) && value.ValueKind == JsonValueKind.String)
                        found.Add(value.GetString());
            if (root.TryGetProperty("location", out JsonElement single) && single.ValueKind == JsonValueKind.String)
                found.Add(single.GetString());
            string? location = found.FirstOrDefault(candidate => candidate != null && IsAssetHost(candidate));
            if (location == null)
            {
                string hosts = string.Join(", ", found.Select(candidate => Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) ? uri.Host : "unreadable"));
                string detail = found.Count > 0 ? "hosts " + hosts : response.Body.Length > 200 ? response.Body[..200] : response.Body;
                App.Logger?.WriteWarning(LOG_IDENT, "No usable location from " + new Uri(url).AbsolutePath + (cookie == null ? " without sign in: " : ": ") + detail);
            }
            return (location, true);
        }
        catch (JsonException ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The asset location could not be read: " + ex.Message);
            return (null, false);
        }
    }

    private static bool IsAssetHost(string url) =>
        IsCdnUrl(url) || RobloxCookie.IsRobloxUrl(Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ? uri : null);

    public static async Task PrepareAsync(SavedAccount account)
    {
        AvatarState? saved = await ReadSavedAsync(account.UserId, CancellationToken.None);
        if (saved == null || SavedAccounts.ReadCurrentCookie(account) is not { Length: > 0 } cookie)
            return;
        string signature = Signature(saved);
        lock (SceneGate)
        {
            if (_lastScene?.Signature == signature || _preparing?.Signature == signature && !_preparing.Value.Build.IsCompleted)
                return;
            _preparing = (signature, BuildLiveSceneAsync(saved, cookie, CancellationToken.None, false));
        }
        SceneExpiry.Change(SceneLifetime, Timeout.InfiniteTimeSpan);
    }

    private static void ForgetScene()
    {
        lock (SceneGate)
        {
            _lastScene = null;
            _preparing = null;
        }
        ReleaseAssets();
    }

    private static void KeepScene(string signature, AvatarScene scene)
    {
        lock (SceneGate)
            _lastScene = (signature, scene);
        SceneExpiry.Change(SceneLifetime, Timeout.InfiniteTimeSpan);
    }

    private static async Task<AvatarScene?> FindSceneAsync(string signature, CancellationToken token)
    {
        Task<AvatarScene?>? preparing;
        lock (SceneGate)
        {
            if (_lastScene is { } last && last.Signature == signature)
                return last.Scene;
            preparing = _preparing is { } next && next.Signature == signature ? next.Build : null;
            _preparing = null;
        }
        return preparing == null ? null : await preparing.WaitAsync(token);
    }

    public static async Task<AvatarScene?> BuildLiveSceneAsync(AvatarState state, string? cookie, CancellationToken token, bool reuse = true, bool requireEveryItem = false)
    {
        const string LOG_IDENT = "RobloxAvatar::BuildLiveSceneAsync";
        string signature = Signature(state);
        try
        {
            if (reuse && await FindSceneAsync(signature, token) is AvatarScene ready)
                return ready;
            bool complete = true;
            bool itemMissing = false;
            HashSet<long> animations = state.Assets.Where(static asset => AnimationTypes.Contains(asset.TypeName)).Select(static asset => asset.Id).ToHashSet();
            async Task<byte[]?> Fetch(long id, CancellationToken inner)
            {
                byte[]? bytes = await DownloadAssetAsync(id, cookie, inner);
                if (bytes != null)
                    return bytes;
                if (!RefusedAssets.ContainsKey((id, !string.IsNullOrEmpty(cookie))))
                    complete = false;
                if (!animations.Contains(id))
                    itemMissing = true;
                return null;
            }
            string? root = await ClassicTopBar.ClassicTopBarMod.FindRobloxInstallAsync(token);
            if (root == null)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The Roblox install was not found, so the live preview is unavailable");
                return null;
            }
            Task<AvatarScene?> Build() =>
                AvatarAssembler.BuildAsync(state, root, Fetch, message => App.Logger?.WriteLine(LOG_IDENT, message), token);
            AvatarScene? scene = await Task.Run(Build, token);
            if (requireEveryItem && itemMissing)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Some items could not be downloaded, so the Roblox render is shown");
                return null;
            }
            if (scene == null)
                App.Logger?.WriteWarning(LOG_IDENT, "The live preview could not be built, so the Roblox render is shown");
            else if (complete)
                KeepScene(signature, scene);
            else
                scene = scene with { Complete = false };
            return scene;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The live preview failed: " + ex.Message);
            return null;
        }
    }

    public static async Task<AvatarScene?> LoadSceneAsync(long userId, string? cookie, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::LoadSceneAsync";
        try
        {
            string? manifest = null;
            for (int attempt = 0; attempt <= RetryDelaysMs.Length && manifest == null; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(RetryDelaysMs[attempt - 1], token);
                RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(
                    "https://thumbnails.roblox.com/v1/users/avatar-3d?userId=" + userId.ToString(CultureInfo.InvariantCulture),
                    cookie,
                    token
                );
                if (response.StatusCode != 200 || string.IsNullOrEmpty(response.Body))
                    return null;
                using JsonDocument doc = JsonDocument.Parse(response.Body);
                string state = doc.RootElement.TryGetProperty("state", out JsonElement stateEl) ? stateEl.GetString() ?? "" : "";
                string url = doc.RootElement.TryGetProperty("imageUrl", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String ? urlEl.GetString() ?? "" : "";
                if (state == "Completed" && url.Length > 0)
                    manifest = url;
                else if (state != "Pending")
                    return null;
            }
            if (manifest == null || !IsCdnUrl(manifest))
                return null;
            return await Task.Run(() => BuildSceneAsync(manifest, token), token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The 3D avatar could not be loaded: " + ex.Message);
            return null;
        }
    }

    private static bool IsCdnUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.EndsWith(".rbxcdn.com", StringComparison.OrdinalIgnoreCase);

    private static string? CdnUrl(string? hash)
    {
        if (string.IsNullOrEmpty(hash) || !HashPattern().IsMatch(hash))
            return null;
        int bucket = 31;
        foreach (char c in hash)
            bucket ^= c;
        return "https://t" + (bucket % 8).ToString(CultureInfo.InvariantCulture) + ".rbxcdn.com/" + hash;
    }

    [GeneratedRegex("^[A-Za-z0-9]{16,128}$")]
    private static partial Regex HashPattern();

    private static async Task<AvatarScene?> BuildSceneAsync(string manifestUrl, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::BuildSceneAsync";
        using JsonDocument doc = JsonDocument.Parse(await CdnClient.GetStringAsync(manifestUrl, token));
        JsonElement root = doc.RootElement;
        string? objUrl = CdnUrl(root.TryGetProperty("obj", out JsonElement objEl) ? objEl.GetString() : null);
        string? mtlUrl = CdnUrl(root.TryGetProperty("mtl", out JsonElement mtlEl) ? mtlEl.GetString() : null);
        if (objUrl == null)
            return null;
        List<string> textures = new();
        if (root.TryGetProperty("textures", out JsonElement texEl) && texEl.ValueKind == JsonValueKind.Array)
            foreach (JsonElement tex in texEl.EnumerateArray())
                if (tex.ValueKind == JsonValueKind.String)
                    textures.Add(tex.GetString() ?? "");
        Task<string> objTask = CdnClient.GetStringAsync(objUrl, token);
        string mtl = mtlUrl == null ? "" : await CdnClient.GetStringAsync(mtlUrl, token);
        string obj = await objTask;
        Dictionary<string, (Color Color, string? Map)> materials = ParseMaterials(mtl);
        Dictionary<string, AvatarTexture?> images = new(StringComparer.Ordinal);
        int fallbackIndex = 0;
        foreach ((_, (_, string? map)) in materials)
        {
            if (map == null || images.ContainsKey(map))
                continue;
            string? url = textures.Contains(map) || HashPattern().IsMatch(map) ? CdnUrl(map) : null;
            if (url == null && fallbackIndex < textures.Count)
                url = CdnUrl(textures[fallbackIndex]);
            fallbackIndex++;
            images[map] = url != null && AvatarTexture.Decode(await CdnClient.GetByteArrayAsync(url, token)) is (byte[] pixels, int width, int height) ? AvatarTexture.Create(pixels, width, height) : null;
        }
        token.ThrowIfCancellationRequested();
        List<AvatarPiece> pieces = new();
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach ((string name, TexturedMesh mesh) in ParseMeshes(obj))
        {
            if (mesh.Indices.Count == 0)
                continue;
            foreach (Point3D p in mesh.Positions)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                minZ = Math.Min(minZ, p.Z);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
                maxZ = Math.Max(maxZ, p.Z);
            }
            AvatarTexture? texture = materials.TryGetValue(name, out (Color Color, string? Map) material) && material.Map != null ? images.GetValueOrDefault(material.Map) : null;
            AvatarMesh shape = new(
                mesh.Positions.Select(p => new Vector3((float)p.X, (float)p.Y, (float)p.Z)).ToArray(),
                mesh.Normals.Select(n => new Vector3((float)n.X, (float)n.Y, (float)n.Z)).ToArray(),
                mesh.Coords.Select(c => new Vector2((float)c.X, (float)c.Y)).ToArray(),
                mesh.Indices.ToArray()
            );
            Vector3 tint = texture != null ? Vector3.One : AvatarRenderer.ToLinear(materials.ContainsKey(name) ? material.Color : Colors.LightGray);
            pieces.Add(new AvatarPiece(shape, texture, tint, "", Matrix3D.Identity) { DoubleSided = true });
        }
        if (pieces.Count == 0)
            return null;
        Rect3D bounds = new(minX, minY, minZ, maxX - minX, maxY - minY, maxZ - minZ);
        if (
            root.TryGetProperty("aabb", out JsonElement aabb)
            && aabb.TryGetProperty("min", out JsonElement low)
            && aabb.TryGetProperty("max", out JsonElement high)
            && ReadPoint(low) is Point3D lowPoint
            && ReadPoint(high) is Point3D highPoint
            && highPoint.X > lowPoint.X
            && highPoint.Y > lowPoint.Y
            && highPoint.Z > lowPoint.Z
        )
            bounds = new Rect3D(lowPoint.X, lowPoint.Y, lowPoint.Z, highPoint.X - lowPoint.X, highPoint.Y - lowPoint.Y, highPoint.Z - lowPoint.Z);
        App.Logger?.WriteLine(
            LOG_IDENT,
            "Roblox render loaded with " + pieces.Count + " meshes, size " + bounds.SizeX.ToString("0.##", CultureInfo.InvariantCulture) + " by " + bounds.SizeY.ToString("0.##", CultureInfo.InvariantCulture) + " by " + bounds.SizeZ.ToString("0.##", CultureInfo.InvariantCulture) + ", mesh extent " + (maxX - minX).ToString("0.##", CultureInfo.InvariantCulture) + " by " + (maxY - minY).ToString("0.##", CultureInfo.InvariantCulture) + " by " + (maxZ - minZ).ToString("0.##", CultureInfo.InvariantCulture)
        );
        double yaw = 180.0;
        if (
            root.TryGetProperty("camera", out JsonElement camera)
            && camera.TryGetProperty("position", out JsonElement position)
            && position.TryGetProperty("x", out JsonElement px)
            && position.TryGetProperty("z", out JsonElement pz)
            && px.ValueKind == JsonValueKind.Number
            && pz.ValueKind == JsonValueKind.Number
        )
            yaw = Math.Atan2(px.GetDouble() - (minX + maxX) / 2, pz.GetDouble() - (minZ + maxZ) / 2) * 180.0 / Math.PI;
        return new AvatarScene(pieces, bounds, yaw);
    }

    public static async Task<ImageSource?> LoadBackgroundAsync(long id, string? url, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxAvatar::LoadBackgroundAsync";
        string path = AssetPath("background" + id.ToString(CultureInfo.InvariantCulture));
        try
        {
            if (File.Exists(path) && DecodeImage(await File.ReadAllBytesAsync(path, token)) is ImageSource kept)
                return kept;
            if (url == null || !IsCdnUrl(url))
                return null;
            byte[] bytes = await CdnClient.GetByteArrayAsync(url, token);
            if (DecodeImage(bytes) is not ImageSource image)
                return null;
            await SaveCacheAsync(path, bytes);
            return image;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The background could not be loaded: " + ex.Message);
            return null;
        }
    }

    private static Point3D? ReadPoint(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty("x", out JsonElement x)
        && element.TryGetProperty("y", out JsonElement y)
        && element.TryGetProperty("z", out JsonElement z)
        && x.ValueKind == JsonValueKind.Number
        && y.ValueKind == JsonValueKind.Number
        && z.ValueKind == JsonValueKind.Number
            ? new Point3D(x.GetDouble(), y.GetDouble(), z.GetDouble())
            : null;

    private static ImageSource? DecodeImage(byte[] bytes)
    {
        try
        {
            using MemoryStream stream = new(bytes);
            BitmapImage image = new();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Dictionary<string, (Color Color, string? Map)> ParseMaterials(string mtl)
    {
        Dictionary<string, (Color Color, string? Map)> materials = new(StringComparer.Ordinal);
        string? current = null;
        foreach (string raw in mtl.Split('\n'))
        {
            string[] parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;
            if (parts[0] == "newmtl")
            {
                current = parts[1];
                materials[current] = (Colors.LightGray, null);
            }
            else if (current != null && parts[0] == "Kd" && parts.Length >= 4)
                materials[current] = (Color.FromRgb(Channel(parts[1]), Channel(parts[2]), Channel(parts[3])), materials[current].Map);
            else if (current != null && parts[0] == "map_Kd")
                materials[current] = (materials[current].Color, parts[^1]);
        }
        return materials;
    }

    private static byte Channel(string text) => (byte)Math.Clamp(Number(text) * 255.0, 0, 255);

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : 0;

    private static Dictionary<string, TexturedMesh> ParseMeshes(string obj)
    {
        List<Point3D> positions = new();
        List<Point> coords = new();
        List<Vector3D> normals = new();
        Dictionary<string, TexturedMesh> meshes = new(StringComparer.Ordinal);
        Dictionary<string, Dictionary<(int, int, int), int>> lookups = new(StringComparer.Ordinal);
        string material = "";
        List<int> corners = new();
        foreach (string raw in obj.Split('\n'))
        {
            string[] parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;
            switch (parts[0])
            {
                case "v" when parts.Length >= 4:
                    positions.Add(new Point3D(Number(parts[1]), Number(parts[2]), Number(parts[3])));
                    break;
                case "vt" when parts.Length >= 3:
                    coords.Add(new Point(Number(parts[1]), 1.0 - Number(parts[2])));
                    break;
                case "vn" when parts.Length >= 4:
                    normals.Add(new Vector3D(Number(parts[1]), Number(parts[2]), Number(parts[3])));
                    break;
                case "usemtl":
                    material = parts[1];
                    break;
                case "f" when parts.Length >= 4:
                    if (!meshes.TryGetValue(material, out TexturedMesh? mesh))
                    {
                        mesh = new TexturedMesh();
                        meshes[material] = mesh;
                        lookups[material] = new Dictionary<(int, int, int), int>();
                    }
                    Dictionary<(int, int, int), int> lookup = lookups[material];
                    corners.Clear();
                    for (int i = 1; i < parts.Length; i++)
                    {
                        string[] refs = parts[i].Split('/');
                        int v = Resolve(refs[0], positions.Count);
                        int t = refs.Length > 1 ? Resolve(refs[1], coords.Count) : -1;
                        int n = refs.Length > 2 ? Resolve(refs[2], normals.Count) : -1;
                        if (v < 0)
                        {
                            corners.Clear();
                            break;
                        }
                        if (!lookup.TryGetValue((v, t, n), out int index))
                        {
                            index = mesh.Positions.Count;
                            lookup[(v, t, n)] = index;
                            mesh.Positions.Add(positions[v]);
                            mesh.Coords.Add(t >= 0 ? coords[t] : new Point(0, 0));
                            mesh.Normals.Add(n >= 0 ? normals[n] : new Vector3D(0, 1, 0));
                        }
                        corners.Add(index);
                    }
                    for (int i = 1; i + 1 < corners.Count; i++)
                    {
                        mesh.Indices.Add(corners[0]);
                        mesh.Indices.Add(corners[i]);
                        mesh.Indices.Add(corners[i + 1]);
                    }
                    break;
            }
        }
        return meshes;
    }

    private static int Resolve(string text, int count)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index == 0)
            return -1;
        index = index > 0 ? index - 1 : count + index;
        return index >= 0 && index < count ? index : -1;
    }
}
