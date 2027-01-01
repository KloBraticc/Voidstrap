using Voidstrap.Integrations.AntiAliasing;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Utility;

internal static partial class WindowAudit
{
    private static void AuditOverlayParts()
    {
        AuditModStep("overlay game search", CheckOverlayGameSearch);
        AuditModStep("anti aliasing passes", CheckAntiAliasingPasses);
    }

    private static string? CheckOverlayGameSearch()
    {
        foreach (string name in new[] { "RobloxPlayerBeta.exe", "robloxplayerbeta.exe", App.RobloxRenamedExecutable })
            Expect(RobloxWindowFinder.IsPlayerExecutable(@"C:\Roblox\" + name), name + " was not recognized as the game");
        foreach (string name in new[] { "RobloxStudioBeta.exe", "chrome.exe", "RobloxCrashHandler.exe" })
            Expect(!RobloxWindowFinder.IsPlayerExecutable(@"C:\Roblox\" + name), name + " was taken for the game");
        return "the game is found under both of its names";
    }

    private static string? CheckAntiAliasingPasses()
    {
        Expect(AntiAliasingPreparation.Passes.Length == AntiAliasingSettings.MethodNames.Length, "a method has no pass list");
        foreach (string pass in AntiAliasingPreparation.Passes.SelectMany(static passes => passes).Distinct())
            Expect(AntiAliasingShaders.Source.Contains(" " + pass + "(", StringComparison.Ordinal), pass + " is missing from the shaders");
        return AntiAliasingPreparation.Passes.Length + " methods have all of their shaders";
    }
}
