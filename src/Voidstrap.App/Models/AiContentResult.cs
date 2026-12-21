namespace Voidstrap.Models;

public sealed record AiContentResult(bool UsesAi, int Checked, DateTime CheckedUtc);

public sealed class AiContentCache
{
    public Dictionary<long, AiContentResult> Games { get; set; } = new();

    public Dictionary<long, bool> Assets { get; set; } = new();
}
