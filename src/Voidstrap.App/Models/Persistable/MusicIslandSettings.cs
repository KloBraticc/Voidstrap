using Voidstrap.Enums;

namespace Voidstrap.Models.Persistable;

public sealed class MusicIslandSettings
{
    public const int MinWidth = 280;

    public const int MaxWidth = 560;

    public static readonly int[] SeekSteps = [5, 10, 15, 30];

    public static readonly int[] VolumeSteps = [2, 5, 10];

    public bool Border { get; set; } = true;

    public int Scale { get; set; } = 100;

    public int Width { get; set; } = 372;

    public int Opacity { get; set; } = 100;

    public MusicIslandStyle Style { get; set; } = MusicIslandStyle.Capsule;

    public int Horizontal { get; set; } = 50;

    public int Vertical { get; set; }

    public int EdgeSpacing { get; set; } = 8;

    public bool ShowArtwork { get; set; } = true;

    public bool ShowArtist { get; set; } = true;

    public bool ShowMeter { get; set; } = true;

    public MusicIslandTimeDisplay TimeDisplay { get; set; } = MusicIslandTimeDisplay.Both;

    public bool ShowProgress { get; set; } = true;

    public bool ShowVolume { get; set; } = true;

    public bool ShowMusicButton { get; set; } = true;

    public MusicIslandButtonSide ButtonSide { get; set; } = MusicIslandButtonSide.Right;

    public bool ShowWhenPaused { get; set; } = true;

    public bool HoverExpand { get; set; } = true;

    public bool Animations { get; set; } = true;

    public int CollapseDelay { get; set; } = 250;

    public bool ReturnOnTrackChange { get; set; } = true;

    public int SeekStep { get; set; } = 10;

    public int VolumeStep { get; set; } = 5;

    public bool ShowFeedback { get; set; } = true;

    public int FeedbackSeconds { get; set; } = 3;

    public bool FeedbackVolume { get; set; } = true;

    public bool FeedbackTransport { get; set; } = true;

    public bool FeedbackSeek { get; set; } = true;

    public MusicIslandSettings Copy() => (MusicIslandSettings)MemberwiseClone();

    public void Normalize()
    {
        Scale = Math.Clamp(Scale, 80, 150);
        Width = Math.Clamp(Width, MinWidth, MaxWidth);
        Opacity = Math.Clamp(Opacity, 70, 100);
        Horizontal = Math.Clamp(Horizontal, 0, 100);
        Vertical = Math.Clamp(Vertical, 0, 100);
        EdgeSpacing = Math.Clamp(EdgeSpacing, 0, 64);
        CollapseDelay = Math.Clamp(CollapseDelay, 0, 1000);
        FeedbackSeconds = Math.Clamp(FeedbackSeconds, 1, 10);
        if (!Enum.IsDefined(Style))
            Style = MusicIslandStyle.Capsule;
        if (!Enum.IsDefined(TimeDisplay))
            TimeDisplay = MusicIslandTimeDisplay.Both;
        if (!Enum.IsDefined(ButtonSide))
            ButtonSide = MusicIslandButtonSide.Right;
        if (Array.IndexOf(SeekSteps, SeekStep) < 0)
            SeekStep = 10;
        if (Array.IndexOf(VolumeSteps, VolumeStep) < 0)
            VolumeStep = 5;
    }
}
