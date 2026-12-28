using Voidstrap.Utility;
using Wpf.Ui.Common;

namespace Voidstrap.Integrations.TextureSwaps;

internal sealed class StudSwap()
    : TextureSwap(
        "Ui_FastFlags_Studs",
        "Ui_FastFlags_TheStudPatternOnParts",
        SymbolRegular.Grid24,
        "Ui_FastFlags_Texture_RobloxDefault",
        "Ui_FastFlags_Texture_Flat"
    )
{
    private const string StudsPath = "PlatformContent/pc/textures/studs.dds";

    private static readonly SwapSlider Shade = new("Ui_FastFlags_FlatShade", "Ui_FastFlags_HowBrightFlatSurfacesLook50")
    {
        Get = static settings => settings.TextureStudShade,
        Set = static (settings, value) => settings.TextureStudShade = (int)value,
        Maximum = 100,
        Step = 5,
        IsShown = static settings => settings.TextureStudStyle == StudTextureStyle.Flat,
    };

    public override IReadOnlyList<SwapOption> Options { get; } = [Shade];

    protected override int GetStyle(AppSettings settings) => (int)settings.TextureStudStyle;

    public override void SetStyle(AppSettings settings, int style) => settings.TextureStudStyle = (StudTextureStyle)style;

    public override IEnumerable<string> FindFiles(RobloxFiles roblox) =>
        roblox.List("PlatformContent/pc/textures").Where(static path => path.Equals(StudsPath, StringComparison.OrdinalIgnoreCase));

    public override Dictionary<string, byte[]> Build(IReadOnlyDictionary<string, byte[]> originals, AppSettings settings, CancellationToken token)
    {
        byte shade = (byte)Math.Round(Shade.Read(settings) * 2.55);
        Dictionary<string, byte[]> files = [];
        foreach ((string path, byte[] original) in originals)
            if (TextureFile.Open(original)?.Fill(shade, 255) is { } made)
                files[path] = made;
        return files;
    }

    // Roblox multiplies the color of a part with this texture, where medium gray changes nothing
    public override IReadOnlyList<Raster> Preview(IReadOnlyDictionary<string, byte[]> files)
    {
        if (!DdsDecoder.TryDecode(files.Values.First(), int.MaxValue, out int width, out int height, out byte[] pixels))
            return [];
        (int blue, int green, int red) = (77, 151, 75);
        Raster part = Raster.Blank(PreviewWidth, PreviewHeight);
        for (int row = 0; row < PreviewHeight; row++)
        {
            for (int column = 0; column < PreviewWidth; column++)
            {
                int shade = pixels[(row % height * width + column % width) * 4] * 2;
                Span<byte> pixel = part.Pixels.AsSpan((row * PreviewWidth + column) * 4, 4);
                pixel[0] = (byte)Math.Min(255, blue * shade / 255);
                pixel[1] = (byte)Math.Min(255, green * shade / 255);
                pixel[2] = (byte)Math.Min(255, red * shade / 255);
                pixel[3] = 255;
            }
        }
        return [part];
    }
}
