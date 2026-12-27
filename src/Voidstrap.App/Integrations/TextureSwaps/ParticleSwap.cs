using Voidstrap.Utility;
using Wpf.Ui.Common;

namespace Voidstrap.Integrations.TextureSwaps;

internal sealed class ParticleSwap()
    : TextureSwap(
        "Ui_FastFlags_Particles",
        "Ui_FastFlags_FireSmokeExplosionsSparklesAndForce",
        SymbolRegular.Fire24,
        "Ui_FastFlags_Texture_RobloxDefault",
        "Ui_FastFlags_Texture_Hidden",
        "Ui_FastFlags_Texture_Squares"
    )
{
    private const int PreviewTile = 80;

    private static readonly SwapSlider Opacity = new("Ui_FastFlags_SquareOpacity", "Ui_FastFlags_HowSolidTheSquaresLook")
    {
        Get = static settings => settings.TextureParticleOpacity,
        Set = static (settings, value) => settings.TextureParticleOpacity = (int)value,
        Minimum = 10,
        Maximum = 100,
        Step = 5,
        IsShown = static settings => settings.TextureParticleStyle == ParticleTextureStyle.Squares,
    };

    public override IReadOnlyList<SwapOption> Options { get; } = [Opacity];

    protected override int GetStyle(AppSettings settings) => (int)settings.TextureParticleStyle;

    public override void SetStyle(AppSettings settings, int style) => settings.TextureParticleStyle = (ParticleTextureStyle)style;

    // The other pictures in that folder are leftovers, Roblox has its colors in code now
    public override IEnumerable<string> FindFiles(RobloxFiles roblox) =>
        roblox.List("content/textures/particles").Where(static path => path.EndsWith("_main.dds", StringComparison.OrdinalIgnoreCase));

    public override Dictionary<string, byte[]> Build(IReadOnlyDictionary<string, byte[]> originals, AppSettings settings, CancellationToken token)
    {
        bool squares = settings.TextureParticleStyle == ParticleTextureStyle.Squares;
        byte alpha = squares ? (byte)Math.Round(Opacity.Read(settings) * 2.55) : (byte)0;
        Dictionary<string, byte[]> files = [];
        foreach ((string path, byte[] original) in originals)
            if (TextureFile.Open(original)?.Fill(squares ? (byte)255 : (byte)0, alpha) is { } made)
                files[path] = made;
        return files;
    }

    public override IReadOnlyList<Raster> Preview(IReadOnlyDictionary<string, byte[]> files)
    {
        Raster sheet = Raster.Blank(PreviewWidth, PreviewHeight);
        int place = 0;
        foreach (string name in (string[])["fire", "smoke", "explosion01_core", "sparkles", "forcefield_vortex", "explosion01_shockwave"])
        {
            (int left, int top) = (place % 3 * PreviewTile, place / 3 * PreviewTile);
            place++;
            string? path = files.Keys.FirstOrDefault(path => Path.GetFileName(path) == name + "_main.dds");
            if (path == null || !DdsDecoder.TryDecode(files[path], PreviewTile, out int width, out int height, out byte[] pixels))
                continue;
            sheet.DrawOver(new Raster(width, height, pixels).Resize(PreviewTile - 12, PreviewTile - 12), left + 6, top + 6);
        }
        return [sheet];
    }
}
