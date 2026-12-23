namespace Voidstrap.Models;

public enum AiContentKind
{
    None,
    Build,
    Assistant,
}

public sealed record AiContentResult(AiContentKind Kind, int Checked, DateTime CheckedUtc, bool Complete = false)
{
    [JsonIgnore]
    public bool UsesAi => Kind != AiContentKind.None;
}

public sealed class AiContentCache
{
    public Dictionary<long, AiContentResult> Games { get; set; } = new();

    public Dictionary<long, AiContentKind> Assets { get; set; } = new();
}
