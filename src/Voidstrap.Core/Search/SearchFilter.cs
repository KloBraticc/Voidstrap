namespace Voidstrap.Core.Search;

public static class SearchFilter
{
	public static IReadOnlyList<T> Apply<T>(IEnumerable<T> items, string? query, Func<T, IEnumerable<string?>> texts)
	{
		IReadOnlyList<T> all = items as IReadOnlyList<T> ?? items.ToArray();
		SearchQuery wanted = new(query);
		if (wanted.IsEmpty)
			return all;
		FoldedText[][] folded = all.Select(item => texts(item).Where(static text => !string.IsNullOrEmpty(text)).Select(static text => new FoldedText(text)).ToArray()).ToArray();
		List<T> found = Keep(all, folded, wanted, false);
		if (found.Count == 0)
			found = Keep(all, folded, wanted, true);
		foreach (string retyped in found.Count == 0 ? SearchDictionary.Shared.RetypeOnOtherKeyboards(wanted.Text) : [])
		{
			found = Keep(all, folded, new SearchQuery(retyped), false);
			if (found.Count > 0)
				break;
		}
		return found;
	}

	private static List<T> Keep<T>(IReadOnlyList<T> items, FoldedText[][] texts, SearchQuery query, bool allowTypos)
	{
		List<T> kept = [];
		for (int index = 0; index < items.Count; index++)
		{
			FoldedText[] item = texts[index];
			if (query.Terms.All(term => item.Any(text => Contains(text, term.Letters, allowTypos)))
				&& query.Phrases.All(phrase => item.Any(text => text.Letters.Contains(phrase, StringComparison.Ordinal)))
				&& !query.Excluded.Any(excluded => item.Any(text => Contains(text, excluded, false))))
				kept.Add(items[index]);
		}
		return kept;
	}

	private static bool Contains(FoldedText text, string wanted, bool allowTypos)
	{
		ulong letters = WordMatcher.LettersOf(wanted);
		bool loosely = allowTypos && WordMatcher.AllowsTypos(wanted);
		foreach (FoldedWord word in text.Words)
		{
			if (text.Letters.AsSpan(word.Start).StartsWith(wanted)
				|| text[word].Contains(wanted, StringComparison.Ordinal)
				|| loosely && WordMatcher.MatchLoosely(wanted, letters, text[word], WordMatcher.LettersOf(text[word])).IsMatch)
				return true;
		}
		return false;
	}
}
