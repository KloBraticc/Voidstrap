using System.Text.Json.Nodes;
using Wpf.Ui.Common;

namespace Voidstrap.Integrations.TextureSwaps;

// The ground pictures themselves come from the internet. Roblox only ships the list that says how large they are drawn.
internal sealed class TerrainSwap()
    : TextureSwap(
        "Ui_FastFlags_Terrain",
        "Ui_FastFlags_StretchTheGroundTexturesAndChange",
        SymbolRegular.Earth24,
        "Ui_FastFlags_Texture_RobloxDefault",
        "Common_Custom"
    )
{
    private const string MaterialsPath = "PlatformContent/pc/terrain/materials.json";

    private static readonly SwapSlider Size = new("Ui_FastFlags_TerrainTextureSize", "Ui_FastFlags_1xIsTheNormalRobloxSize")
    {
        Get = static settings => settings.TextureTerrainSize,
        Set = static (settings, value) => settings.TextureTerrainSize = value,
        Minimum = 0.05,
        Maximum = 1,
        Step = 0.05,
        Format = "{0:0.00}x",
    };

    private static readonly SwapSlider Repeat = new("Ui_FastFlags_TerrainRepeatHiding", "Ui_FastFlags_HigherLetsRepeatingPatternsShowMore")
    {
        Get = static settings => settings.TextureTerrainRepeat,
        Set = static (settings, value) => settings.TextureTerrainRepeat = value,
        Minimum = 1,
        Maximum = 10,
        Step = 1,
        Format = "{0:0}",
    };

    public override IReadOnlyList<SwapOption> Options { get; } = [Size, Repeat];

    public override bool HasPreview => false;

    protected override int GetStyle(AppSettings settings) => settings.TextureTerrainEnabled ? 1 : 0;

    public override void SetStyle(AppSettings settings, int style) => settings.TextureTerrainEnabled = style > 0;

    public override IEnumerable<string> FindFiles(RobloxFiles roblox) =>
        roblox.List("PlatformContent/pc/terrain").Where(static path => path.Equals(MaterialsPath, StringComparison.OrdinalIgnoreCase));

    public override Dictionary<string, byte[]> Build(IReadOnlyDictionary<string, byte[]> originals, AppSettings settings, CancellationToken token)
    {
        double size = Size.Read(settings);
        double repeat = Repeat.Read(settings);
        Dictionary<string, byte[]> files = [];
        foreach ((string path, byte[] original) in originals)
        {
            ReadOnlySpan<byte> json = original;
            if (json.StartsWith(Encoding.UTF8.Preamble))
                json = json[Encoding.UTF8.Preamble.Length..];
            if (JsonNode.Parse(json) is not JsonObject root || root["materials"] is not JsonArray materials)
                continue;
            foreach (JsonObject texture in materials.OfType<JsonObject>().SelectMany(static material => material.Select(static entry => entry.Value)).OfType<JsonObject>())
            {
                if (texture["tiling"] is not JsonValue tiling || !tiling.TryGetValue(out double normal))
                    continue;
                texture["tiling"] = Math.Max(0.001, Math.Round(normal * size, 4));
                if (texture.ContainsKey("detiling"))
                    texture["detiling"] = repeat;
                // Older versions of Roblox read the same thing the other way around
                if (texture.ContainsKey("detiling_legacy"))
                    texture["detiling_legacy"] = Math.Round(1 / repeat, 4);
            }
            files[path] = Encoding.UTF8.GetBytes(root.ToJsonString());
        }
        return files;
    }
}
