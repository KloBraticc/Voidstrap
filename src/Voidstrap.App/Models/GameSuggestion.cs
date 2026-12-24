namespace Voidstrap.Models;

public sealed record GameSuggestion(long PlaceId, long UniverseId, string Name, string Creator, string? Icon);
