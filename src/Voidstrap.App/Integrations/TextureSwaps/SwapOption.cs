namespace Voidstrap.Integrations.TextureSwaps;

// A setting that belongs to a texture swap. The page makes a row for it, the texts are names from Strings.resx.
internal abstract class SwapOption(string title, string description)
{
    public string Title { get; } = title;

    public string Description { get; } = description;

    // Options that make no difference for the picked style stay hidden
    public Func<AppSettings, bool> IsShown { get; init; } = static _ => true;

    // Part of the key that tells whether the files have to be made again
    public abstract string Describe(AppSettings settings);

    public virtual void Reset(AppSettings settings, AppSettings defaults)
    {
    }
}

internal sealed class SwapSlider(string title, string description) : SwapOption(title, description)
{
    public required Func<AppSettings, double> Get { get; init; }

    public required Action<AppSettings, double> Set { get; init; }

    public double Minimum { get; init; }

    public required double Maximum { get; init; }

    public required double Step { get; init; }

    // How the number is written next to the slider
    public string Format { get; init; } = "{0}%";

    public double Read(AppSettings settings) => Math.Clamp(Get(settings), Minimum, Maximum);

    public string Write(double value) => string.Format(CultureInfo.CurrentCulture, Format, value);

    public override string Describe(AppSettings settings) => Read(settings).ToString(CultureInfo.InvariantCulture);

    public override void Reset(AppSettings settings, AppSettings defaults) => Set(settings, Get(defaults));
}
