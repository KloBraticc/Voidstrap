namespace Voidstrap.Core.Search;

public static class SearchHighlighter
{
	private const float ShortestShare = 0.5f;

	public static IReadOnlyList<TextRange> Find(string? text, SearchQuery query)
	{
		if (string.IsNullOrEmpty(text) || query.IsEmpty)
			return [];
		FoldedText folded = new(text);
		List<TextRange> ranges = [];
		for (int index = 0; index < query.Terms.Count; index++)
		{
			SearchTerm term = query.Terms[index];
			if (Add(ranges, folded, term.Letters) || term.IsFiller)
				continue;
			if (!AddAlternatives(ranges, folded, query, index, false) && (!WordMatcher.AllowsTypos(term.Letters) || !AddClosest(ranges, folded, term.Letters)))
				AddAlternatives(ranges, folded, query, index, true);
		}
		return Merge(ranges);
	}

	public static string? Complete(string typed, string? title)
	{
		if (string.IsNullOrWhiteSpace(typed) || string.IsNullOrEmpty(title))
			return null;
		string letters = new FoldedText(typed).Letters;
		FoldedText folded = new(title);
		if (letters.Length == 0 || letters.Length >= folded.Letters.Length || !folded.Letters.StartsWith(letters, StringComparison.Ordinal))
			return null;
		string rest = title[folded.SourceRange(0, letters.Length).End..];
		return char.IsWhiteSpace(typed[^1]) ? rest.TrimStart() : rest;
	}

	private static bool Add(List<TextRange> ranges, FoldedText text, string wanted)
	{
		float best = 0f;
		List<TextRange> found = [];
		foreach (FoldedWord word in text.Words)
		{
			WordMatch match = text.Letters.AsSpan(word.Start).StartsWith(wanted)
				? new WordMatch(1f, 0, wanted.Length)
				: WordMatcher.Match(wanted, text[word]);
			if (match.Quality < Math.Max(best, ShortestShare))
				continue;
			if (match.Quality > best)
				found.Clear();
			best = match.Quality;
			found.Add(text.SourceRange(word.Start + match.Start, match.Length));
		}
		ranges.AddRange(found);
		return found.Count > 0;
	}

	private static bool AddAlternatives(List<TextRange> ranges, FoldedText text, SearchQuery query, int term, bool guesses)
	{
		bool found = false;
		foreach (SearchAlternative alternative in query.Alternatives)
		{
			if (alternative.IsGuess == guesses && term >= alternative.FirstTerm && term < alternative.FirstTerm + alternative.TermCount)
				found |= alternative.Words.All(word => Add(ranges, text, word));
		}
		return found;
	}

	private static bool AddClosest(List<TextRange> ranges, FoldedText text, string wanted)
	{
		ulong letters = WordMatcher.LettersOf(wanted);
		FoldedWord closest = default;
		float best = 0f;
		foreach (FoldedWord word in text.Words)
		{
			WordMatch match = WordMatcher.MatchLoosely(wanted, letters, text[word], WordMatcher.LettersOf(text[word]));
			if (match.Quality <= best)
				continue;
			best = match.Quality;
			closest = word;
		}
		if (best == 0f)
			return false;
		ranges.Add(text.SourceRange(closest.Start, closest.Length));
		return true;
	}

	private static List<TextRange> Merge(List<TextRange> ranges)
	{
		List<TextRange> merged = [];
		foreach (TextRange range in ranges.OrderBy(static range => range.Start))
		{
			if (merged.Count > 0 && range.Start <= merged[^1].End)
				merged[^1] = merged[^1] with { Length = Math.Max(merged[^1].End, range.End) - merged[^1].Start };
			else
				merged.Add(range);
		}
		return merged;
	}
}
