using Voidstrap.Integrations.AntiAliasing;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace Voidstrap.Utility;

internal static partial class WindowAudit
{
    private const int EffectSize = 64;

    private static void AuditOverlayParts()
    {
        AuditModStep("overlay game search", CheckOverlayGameSearch);
        AuditModStep("anti aliasing and motion blur", CheckGameEffects);
    }

    private static string? CheckOverlayGameSearch()
    {
        foreach (string name in new[] { "RobloxPlayerBeta.exe", "robloxplayerbeta.exe", App.RobloxRenamedExecutable })
            Expect(RobloxWindowFinder.IsPlayerExecutable(@"C:\Roblox\" + name), name + " was not recognized as the game");
        foreach (string name in new[] { "RobloxStudioBeta.exe", "chrome.exe", "RobloxCrashHandler.exe" })
            Expect(!RobloxWindowFinder.IsPlayerExecutable(@"C:\Roblox\" + name), name + " was taken for the game");
        return "the game is found under both of its names";
    }

    private static string? CheckGameEffects()
    {
        if (!Platform.IsWindows)
            return "only used on Windows";
        D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_10_0], out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
        using (device)
        using (context)
        using (var effects = new GameEffects(device, context))
        using (var source = new RenderImage(device, EffectSize, EffectSize))
        using (var target = new RenderImage(device, EffectSize, EffectSize))
        {
            for (int method = 0; method < AntiAliasingSettings.MethodNames.Length; method++)
            {
                (effects.Smoothing, effects.Blur) = (method, method % 2 * 100);
                effects.Draw(source.Texture, target.Target, 0, 0, EffectSize, EffectSize, method * 16);
            }
        }
        return AntiAliasingSettings.MethodNames.Length + " methods draw on the oldest supported feature level";
    }
}
