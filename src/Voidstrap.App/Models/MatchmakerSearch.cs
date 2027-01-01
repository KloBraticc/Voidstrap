using Voidstrap.Integrations;

namespace Voidstrap.Models;

internal sealed record MatchmakerSearch(string WantedCity, MatchmakerCandidate? Found = null);
