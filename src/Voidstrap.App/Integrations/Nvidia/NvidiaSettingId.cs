namespace Voidstrap.Integrations.Nvidia;

internal static class NvidiaSettingId
{
    public const uint LowLatencyState = 0x0005F543;
    public const uint UltraLowLatency = 0x10835000;
    public const uint PreRenderedFrames = 0x007BA09E;
    public const uint FrameRateLimit = 0x10835002;
    public const uint BackgroundFrameRateLimit = 0x10835005;
    public const uint BenchmarkOverlay = 0x002CF156;
    public const uint Silk = 0x00987251;
    public const uint ResizableBar = 0x000BFA21;
    public const uint Mfaa = 0x0098C1AC;
    public const uint Fxaa = 0x1074C972;
    public const uint AntialiasingMode = 0x107EFC5B;
    public const uint GammaCorrection = 0x107D639D;
    public const uint LineGamma = 0x2089BF6C;
    public const uint LodBias = 0x00738E8F;
    public const uint TextureQuality = 0x00CE2691;
    public const uint AnisotropicMode = 0x10D2BB16;
    public const uint TransparencySupersampling = 0x10D48A85;
    public const uint VulkanRayTracing = 0x20BC1A2B;
}
