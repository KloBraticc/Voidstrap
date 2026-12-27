using Voidstrap.Utility;
using Wpf.Ui.Common;

namespace Voidstrap.Integrations.TextureSwaps;

// Terrain water is an animation of 25 pictures that say which way the surface leans
internal sealed class WaterSwap()
    : TextureSwap(
        "Ui_FastFlags_Water",
        "Ui_FastFlags_TheRipplesOnTerrainWater",
        SymbolRegular.Drop24,
        "Ui_FastFlags_Texture_RobloxDefault",
        "Ui_FastFlags_Texture_AdjustedRipples",
        "Ui_FastFlags_Texture_Smooth",
        "Ui_FastFlags_Texture_Frozen",
        "Ui_FastFlags_Texture_Glitchy",
        "Ui_FastFlags_Texture_CustomAnimation"
    )
{
    private static readonly ParallelOptions Workers = new() { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 8) };

    // Roblox plays this many pictures
    private const int PictureCount = 25;

    public static readonly SwapPictures Pictures = new("Ui_FastFlags_WaterAnimationImages", "Ui_FastFlags_PickAGifOrImages", "WaterPictures", PictureCount)
    {
        IsShown = static settings => settings.TextureWaterStyle == WaterTextureStyle.Custom,
    };

    private static readonly SwapSlider Strength = new("Ui_FastFlags_RippleStrength", "Ui_FastFlags_0IsFlat100IsNormal")
    {
        Get = static settings => settings.TextureWaterStrength,
        Set = static (settings, value) => settings.TextureWaterStrength = (int)value,
        Maximum = 300,
        Step = 10,
        IsShown = static settings => settings.TextureWaterStyle != WaterTextureStyle.Smooth,
    };

    private static readonly SwapSlider Speed = new("Ui_FastFlags_RippleSpeed", "Ui_FastFlags_HowFastTheRipplesMove")
    {
        Get = static settings => settings.TextureWaterSpeed,
        Set = static (settings, value) => settings.TextureWaterSpeed = (int)value,
        Minimum = 1,
        Maximum = 4,
        Step = 1,
        Format = "{0}x",
        IsShown = static settings =>
            settings.TextureWaterStyle is WaterTextureStyle.Adjusted or WaterTextureStyle.Glitchy or WaterTextureStyle.Custom,
    };

    private static readonly SwapSlider FrozenPicture = new("Ui_FastFlags_FrozenFrame", "Ui_FastFlags_WhichRippleFrameToHoldStill")
    {
        Get = static settings => settings.TextureWaterFrame,
        Set = static (settings, value) => settings.TextureWaterFrame = (int)value,
        Minimum = 1,
        Maximum = PictureCount,
        Step = 1,
        Format = "{0}",
        IsShown = static settings => settings.TextureWaterStyle == WaterTextureStyle.Frozen,
    };

    private static readonly SwapSlider GlitchAmount = new("Ui_FastFlags_GlitchAmount", "Ui_FastFlags_HowBrokenTheWaterLooks")
    {
        Get = static settings => settings.TextureWaterGlitch,
        Set = static (settings, value) => settings.TextureWaterGlitch = (int)value,
        Minimum = 5,
        Maximum = 100,
        Step = 5,
        IsShown = static settings => settings.TextureWaterStyle == WaterTextureStyle.Glitchy,
    };

    public override IReadOnlyList<SwapOption> Options { get; } = [Pictures, Strength, Speed, FrozenPicture, GlitchAmount];

    protected override int GetStyle(AppSettings settings) => (int)settings.TextureWaterStyle;

    public override void SetStyle(AppSettings settings, int style) => settings.TextureWaterStyle = (WaterTextureStyle)style;

    public override IEnumerable<string> FindFiles(RobloxFiles roblox) =>
        roblox
            .List("PlatformContent/pc/textures/water")
            .Where(static path => Path.GetFileName(path).StartsWith("normal_", StringComparison.OrdinalIgnoreCase));

    public override Dictionary<string, byte[]> Build(IReadOnlyDictionary<string, byte[]> originals, AppSettings settings, CancellationToken token)
    {
        string[] paths = [.. originals.Keys.Order(StringComparer.Ordinal)];
        TextureFile[] waves = OpenAll(originals);
        if (waves.Length == 0 || waves.Length != paths.Length)
            return [];

        float strength = (float)Strength.Read(settings) / 100f;
        int speed = (int)Speed.Read(settings);
        int source(int slot) => slot * speed % waves.Length;

        Func<int, byte[]> draw;
        switch (settings.TextureWaterStyle)
        {
            case WaterTextureStyle.Adjusted:
                draw = slot => waves[source(slot)].ScaleNormals(strength);
                break;
            case WaterTextureStyle.Smooth:
                draw = Always(() => waves[0].WriteNormals(NormalMap.Flat(waves[0].Width, waves[0].Height)));
                break;
            case WaterTextureStyle.Frozen:
                int held = Math.Min((int)FrozenPicture.Read(settings), waves.Length) - 1;
                draw = Always(() => waves[held].ScaleNormals(strength));
                break;
            case WaterTextureStyle.Glitchy:
                NormalMap[] maps = new NormalMap[waves.Length];
                Parallel.For(0, maps.Length, Workers, index => maps[index] = waves[index].ReadNormals());
                float amount = (float)GlitchAmount.Read(settings) / 100f;
                draw = slot => waves[slot].WriteNormals(WaterGlitch.Apply(maps, source(slot), slot, amount).Scale(strength));
                break;
            case WaterTextureStyle.Custom:
                IReadOnlyList<NormalMap> pictures = Pictures.Load(waves[0].Width, waves[0].Height);
                if (pictures.Count == 0)
                    return [];
                // Fewer pictures than Roblox plays are spread evenly over the animation
                Func<int, byte[]>[] encoded = [.. pictures.Select(picture => Always(() => waves[0].WriteNormals(picture.Scale(strength))))];
                draw = slot => encoded[slot * speed * pictures.Count / waves.Length % pictures.Count](slot);
                break;
            default:
                return [];
        }

        byte[][] made = new byte[paths.Length][];
        Parallel.For(0, made.Length, Workers, (slot, loop) =>
        {
            if (token.IsCancellationRequested)
                loop.Stop();
            else
                made[slot] = draw(slot);
        });
        token.ThrowIfCancellationRequested();
        return paths.Zip(made).ToDictionary(static pair => pair.First, static pair => pair.Second);
    }

    // Lights the water from the upper left, so the ripples look the way they do in a game
    public override IReadOnlyList<Raster> Preview(IReadOnlyDictionary<string, byte[]> files)
    {
        TextureFile[] waves = OpenAll(files);
        if (waves.Length == 0 || waves[0].Width < PreviewWidth || waves[0].Height < PreviewHeight)
            return [];
        // Still water uses the same file for every picture
        if (files.Values.Distinct(ReferenceEqualityComparer.Instance).Count() == 1)
            waves = [waves[0]];
        uint[] colors = MixColors();
        Raster[] pictures = new Raster[waves.Length];
        Parallel.For(0, waves.Length, Workers, index =>
        {
            NormalMap map = waves[index].ReadNormals();
            Raster picture = Raster.Blank(PreviewWidth, PreviewHeight);
            Span<uint> pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(picture.Pixels.AsSpan());
            for (int row = 0; row < PreviewHeight; row++)
                for (int column = 0; column < PreviewWidth; column++)
                    pixels[row * PreviewWidth + column] = colors[map.Y[row * map.Width + column] << 8 | map.X[row * map.Width + column]];
            pictures[index] = picture;
        });
        return pictures;
    }

    private static TextureFile[] OpenAll(IReadOnlyDictionary<string, byte[]> files) =>
        [
            .. files
                .OrderBy(static file => file.Key, StringComparer.Ordinal)
                .Select(static file => TextureFile.Open(file.Value))
                .OfType<TextureFile>()
                .Where(static file => file.HoldsNormals),
        ];

    private static Func<int, byte[]> Always(Func<byte[]> make)
    {
        Lazy<byte[]> made = new(make);
        return _ => made.Value;
    }

    private static uint[] MixColors()
    {
        System.Numerics.Vector3 light = System.Numerics.Vector3.Normalize(new(-0.45f, -0.55f, 0.7f));
        System.Numerics.Vector3 shine = System.Numerics.Vector3.Normalize(light + System.Numerics.Vector3.UnitZ);
        System.Numerics.Vector3 deep = new(10f, 48f, 74f);
        System.Numerics.Vector3 bright = new(58f, 158f, 176f);
        uint[] colors = new uint[256 * 256];
        for (int index = 0; index < colors.Length; index++)
        {
            float x = NormalMap.ToSlope((byte)index);
            float y = NormalMap.ToSlope((byte)(index >> 8));
            System.Numerics.Vector3 normal = new(x, y, MathF.Sqrt(MathF.Max(0f, 1f - x * x - y * y)));
            float lit = Math.Clamp(System.Numerics.Vector3.Dot(normal, light), 0f, 1f);
            float glint = MathF.Pow(Math.Clamp(System.Numerics.Vector3.Dot(normal, shine), 0f, 1f), 60f) * 150f;
            System.Numerics.Vector3 color = System.Numerics.Vector3.Min(
                System.Numerics.Vector3.Lerp(deep, bright, lit * lit) + new System.Numerics.Vector3(glint),
                new System.Numerics.Vector3(255f)
            );
            colors[index] = 0xFF000000 | (uint)color.X << 16 | (uint)color.Y << 8 | (uint)color.Z;
        }
        return colors;
    }
}
