using System.Security.Cryptography;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

internal static class LinuxHomepageShader
{
    private const int MaximumMediaEdge = 8192;
    private const long MaximumMediaBytes = 64L * 1024 * 1024;
    private const long MaximumDecodedBytes = 128L * 1024 * 1024;
    private static readonly Lock MediaGate = new();
    private static (string Path, long Length, DateTime Written) _checkedMedia;
    private static bool _canShade;

    internal sealed record HomepageMedia(string Path, int Width, int Height);

    public static HomepageMedia? ResolveMedia()
    {
        if (
            !Platform.UsesLinuxHost
            || VirtualMachineProfile.ShouldForceSafeGraphics
            || !App.Settings.Prop.HomepageBackgroundOverlayEnabled
            || OverlaySettings.HomepageBackgroundMode != "Media"
        )
            return null;
        string path = App.Settings.Prop.HomepageBackgroundOverlayMediaPath ?? string.Empty;
        if (!CanShade(path))
            return null;
        try
        {
            FileInfo sourceFile = new(path);
            (double displayWidth, double displayHeight) = ScreenMetrics.GetPrimary();
            int targetWidth = Math.Clamp((int)Math.Round(displayWidth), 320, 7680);
            int targetHeight = Math.Clamp((int)Math.Round(displayHeight), 240, 4320);
            string identity =
                Path.GetFullPath(path)
                + "|"
                + sourceFile.Length.ToString(CultureInfo.InvariantCulture)
                + "|"
                + sourceFile.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)
                + "|"
                + targetWidth.ToString(CultureInfo.InvariantCulture)
                + "x"
                + targetHeight.ToString(CultureInfo.InvariantCulture);
            string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
            Directory.CreateDirectory(LinuxEffectLayers.ConfigDirectory);
            string preparedPath = Path.Combine(LinuxEffectLayers.ConfigDirectory, "VoidstrapHomepagePrepared" + fingerprint + ".png");
            if (!File.Exists(preparedPath))
            {
                Raster image = Raster.Decode(File.ReadAllBytes(path), MaximumDecodedBytes);
                double targetAspect = targetWidth / (double)targetHeight;
                int cropWidth = Math.Clamp((int)Math.Round(image.Height * targetAspect), 1, image.Width);
                int cropHeight = Math.Clamp((int)Math.Round(image.Width / targetAspect), 1, image.Height);
                image = image.Crop((image.Width - cropWidth) / 2, (image.Height - cropHeight) / 2, cropWidth, cropHeight);
                image.Resize(targetWidth, targetHeight, RasterFilter.Lanczos3).SavePng(preparedPath);
                foreach (string previous in Directory.EnumerateFiles(LinuxEffectLayers.ConfigDirectory, "VoidstrapHomepagePrepared*.png"))
                {
                    if (!string.Equals(previous, preparedPath, StringComparison.Ordinal))
                        File.Delete(previous);
                }
            }
            return new HomepageMedia(preparedPath, targetWidth, targetHeight);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string? Build(HomepageMedia? media)
    {
        if (!Platform.UsesLinuxHost || !App.Settings.Prop.HomepageBackgroundOverlayEnabled || VirtualMachineProfile.ShouldForceSafeGraphics)
            return null;
        HomepageBackgroundSettings settings = HomepageBackgroundSettings.Read();
        if (settings.Mode == "Media" && media is null)
            return null;
        double angle = settings.Angle * Math.PI / 180;
        string background = settings.Mode switch
        {
            "Gradient" => $"homeGradient(position, uv, {Color(settings.First)}, {Color(settings.Second)}, float2({Number(Math.Cos(angle))}, {Number(Math.Sin(angle))}))",
            "Media" => "VoidstrapHomepageImage(uv)",
            _ => Color(settings.First),
        };
        return Header + HomepageShader.Core + (media is null ? "" : DescribeImage(media, settings.First)) + Passes.Replace("BACKGROUND", background, StringComparison.Ordinal);
    }

    private static string DescribeImage(HomepageMedia media, uint under) =>
        $$"""
        texture VoidstrapHomepageMediaTex < source = "{{Path.GetFileName(LinuxEffectLayers.HomepageMediaFile(media.Path))}}"; >
        {
            Width = {{media.Width}};
            Height = {{media.Height}};
            Format = RGBA8;
        };
        sampler VoidstrapHomepageMedia { Texture = VoidstrapHomepageMediaTex; AddressU = CLAMP; AddressV = CLAMP; };

        float3 VoidstrapHomepageImage(float2 uv)
        {
            float2 cover = float2(BUFFER_WIDTH, BUFFER_HEIGHT) / float2({{media.Width}}.0, {{media.Height}}.0);
            float4 color = tex2Dlod(VoidstrapHomepageMedia, float4((uv - 0.5) * cover / max(cover.x, cover.y) + 0.5, 0.0, 0.0));
            return lerp({{Color(under)}}, color.rgb, color.a);
        }

        """;

    private static string Color(uint color) =>
        $"float3({Number((color >> 16 & 255) / 255d)}, {Number((color >> 8 & 255) / 255d)}, {Number((color & 255) / 255d)})";

    private static string Number(double value) => value.ToString("0.0#####", CultureInfo.InvariantCulture);

    private const string Header = """
        #if BUFFER_HEIGHT < 1620
        #define VOIDSTRAP_HOMEPAGE_TILE 8
        #elif BUFFER_HEIGHT < 2700
        #define VOIDSTRAP_HOMEPAGE_TILE 16
        #else
        #define VOIDSTRAP_HOMEPAGE_TILE 24
        #endif
        #define VOIDSTRAP_HOMEPAGE_COLUMNS ((BUFFER_WIDTH + VOIDSTRAP_HOMEPAGE_TILE - 1) / VOIDSTRAP_HOMEPAGE_TILE)
        #define VOIDSTRAP_HOMEPAGE_ROWS ((BUFFER_HEIGHT + VOIDSTRAP_HOMEPAGE_TILE - 1) / VOIDSTRAP_HOMEPAGE_TILE)

        texture VoidstrapHomepageSourceTex : COLOR;
        texture VoidstrapHomepageTileTex { Width = VOIDSTRAP_HOMEPAGE_COLUMNS; Height = VOIDSTRAP_HOMEPAGE_ROWS; Format = RGBA8; };
        texture VoidstrapHomepageVoteTex { Width = 16; Height = 9; Format = RGBA8; };
        texture VoidstrapHomepagePageTex { Width = 2; Height = 1; Format = RGBA8; };
        texture VoidstrapHomepageFadeTex { Width = 1; Height = VOIDSTRAP_HOMEPAGE_ROWS; Format = RGBA16F; };
        texture VoidstrapHomepagePatchTex { Width = VOIDSTRAP_HOMEPAGE_COLUMNS; Height = VOIDSTRAP_HOMEPAGE_ROWS; Format = RGBA8; };

        sampler VoidstrapHomepageSource { Texture = VoidstrapHomepageSourceTex; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
        sampler VoidstrapHomepageTile { Texture = VoidstrapHomepageTileTex; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
        sampler VoidstrapHomepageVote { Texture = VoidstrapHomepageVoteTex; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
        sampler VoidstrapHomepagePage { Texture = VoidstrapHomepagePageTex; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
        sampler VoidstrapHomepageFade { Texture = VoidstrapHomepageFadeTex; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
        sampler VoidstrapHomepagePatch { Texture = VoidstrapHomepagePatchTex; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
        sampler VoidstrapHomepageShade { Texture = VoidstrapHomepagePatchTex; };

        #define HOME_TILE float(VOIDSTRAP_HOMEPAGE_TILE)
        #define HOME_CELLS float2(VOIDSTRAP_HOMEPAGE_COLUMNS, VOIDSTRAP_HOMEPAGE_ROWS)
        #define HOME_READ(image, p, size) tex2Dlod(image, float4(((p) + 0.5) / (size), 0.0, 0.0))
        #define HOME_SOURCE(p) HOME_READ(VoidstrapHomepageSource, p, float2(BUFFER_WIDTH, BUFFER_HEIGHT)).rgb
        #define HOME_TILES(p) HOME_READ(VoidstrapHomepageTile, p, HOME_CELLS)
        #define HOME_VOTES(p) HOME_READ(VoidstrapHomepageVote, p, float2(16.0, 9.0))
        #define HOME_PAGES(i) HOME_READ(VoidstrapHomepagePage, float2(i, 0.0), float2(2.0, 1.0))
        #define HOME_FADES(i) HOME_READ(VoidstrapHomepageFade, float2(0.0, i), float2(1.0, HOME_CELLS.y))
        #define HOME_PATCHES(p) HOME_READ(VoidstrapHomepagePatch, p, HOME_CELLS)
        #define HOME_SHADE(uv) tex2Dlod(VoidstrapHomepageShade, float4(uv, 0.0, 0.0)).a

        """;

    private const string Passes = """
        void VoidstrapHomepageVS(in uint id : SV_VertexID, out float4 position : SV_Position)
        {
            position = float4(id == 2 ? 3.0 : -1.0, id == 1 ? -3.0 : 1.0, 0.0, 1.0);
        }

        float4 VoidstrapHomepageTiles(float4 position : SV_Position) : SV_Target { return homeTile(floor(position.xy)); }
        float4 VoidstrapHomepageVotes(float4 position : SV_Position) : SV_Target { return homeVote(floor(position.xy)); }
        float4 VoidstrapHomepagePages(float4 position : SV_Position) : SV_Target { return homePage(floor(position.x)); }
        float4 VoidstrapHomepageFades(float4 position : SV_Position) : SV_Target { return homeFade(floor(position.y)); }
        float4 VoidstrapHomepagePatches(float4 position : SV_Position) : SV_Target { return homePatch(floor(position.xy)); }

        float4 VoidstrapHomepageCompose(float4 screen : SV_Position) : SV_Target
        {
            float2 position = floor(screen.xy);
            float2 uv = (position + 0.5) / float2(BUFFER_WIDTH, BUFFER_HEIGHT);
            return float4(homeCompose(position, BACKGROUND), 1.0);
        }

        technique voidstrapHomepage
        {
            pass { VertexShader = VoidstrapHomepageVS; PixelShader = VoidstrapHomepageTiles; RenderTarget = VoidstrapHomepageTileTex; }
            pass { VertexShader = VoidstrapHomepageVS; PixelShader = VoidstrapHomepageVotes; RenderTarget = VoidstrapHomepageVoteTex; }
            pass { VertexShader = VoidstrapHomepageVS; PixelShader = VoidstrapHomepagePages; RenderTarget = VoidstrapHomepagePageTex; }
            pass { VertexShader = VoidstrapHomepageVS; PixelShader = VoidstrapHomepageFades; RenderTarget = VoidstrapHomepageFadeTex; }
            pass { VertexShader = VoidstrapHomepageVS; PixelShader = VoidstrapHomepagePatches; RenderTarget = VoidstrapHomepagePatchTex; }
            pass { VertexShader = VoidstrapHomepageVS; PixelShader = VoidstrapHomepageCompose; }
        }

        """;

    public static bool CanShade(string? path)
    {
        if (Path.GetExtension(path)?.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga" or ".webp"))
            return false;
        try
        {
            FileInfo file = new(path!);
            if (!file.Exists || file.Length is 0 or > MaximumMediaBytes)
                return false;
            (string, long, DateTime) identity = (file.FullName, file.Length, file.LastWriteTimeUtc);
            lock (MediaGate)
            {
                if (_checkedMedia != identity)
                {
                    byte[] encoded = File.ReadAllBytes(file.FullName);
                    _canShade =
                        !HomepageBackgroundMedia.IsAnimation(encoded)
                        && Raster.TryIdentify(encoded, out int width, out int height)
                        && width <= MaximumMediaEdge
                        && height <= MaximumMediaEdge
                        && (long)width * height * 4 <= MaximumDecodedBytes;
                    _checkedMedia = identity;
                }
                return _canShade;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }
}
