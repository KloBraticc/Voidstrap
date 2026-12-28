namespace Voidstrap.Core.Search;

public enum SearchField
{
	Title,
	Translation,
	Keyword,
	Place,
	Description,
	Code,
}

public readonly record struct SearchPart(SearchField Field, string? Text);

public readonly record struct SearchHit<T>(T Item, double Score);

public sealed record SearchResults<T>(SearchQuery Query, IReadOnlyList<SearchHit<T>> Hits, string? Suggestion);

public sealed class SearchIndex<T>
{
	private const float GoodMatch = 0.7f;
	private const float WeakMatch = 0.45f;
	private const float JoinedWords = 0.96f;
	private const float Initials = 0.5f;
	private const float LongerWord = 0.9f;
	private const float ExcludingWeight = 0.5f;
	private const float GuessedTitle = 0.8f;
	private const double RelevantShare = 0.3;
	private const double RetypedScore = 0.75;
	private const double FillerWeight = 0.15;
	private const double CommonestWeight = 0.2;

	private readonly T[] _items;
	private readonly Func<T, IEnumerable<SearchPart>> _describe;
	private readonly string[][] _titles;
	private readonly IndexedWord[] _words;

	public SearchIndex(IEnumerable<T> items, Func<T, IEnumerable<SearchPart>> describe)
	{
		_items = items.ToArray();
		_describe = describe;
		_titles = new string[_items.Length][];
		Dictionary<string, IndexedWord> words = new(StringComparer.Ordinal);
		for (int item = 0; item < _items.Length; item++)
			_titles[item] = AddItem(words, item);
		_words = words.Values.OrderBy(static word => word.Letters, StringComparer.Ordinal).ToArray();
	}

	public int Count => _items.Length;

	public SearchResults<T> Search(string? text, Func<T, double>? boost = null, CancellationToken token = default)
	{
		SearchQuery query = new(text);
		if (query.Terms.Count == 0)
			return new SearchResults<T>(query, [], null);
		Attempt best = Try(query, boost, true, token);
		if (best.TopScore >= RetypedScore)
			return best.Results;
		foreach (string retyped in SearchDictionary.Shared.RetypeOnOtherKeyboards(query.Text))
		{
			Attempt attempt = Try(new SearchQuery(retyped), boost, false, token);
			if (attempt.TopScore >= RetypedScore && attempt.TopScore > best.TopScore)
				best = attempt with { Results = attempt.Results with { Suggestion = attempt.Results.Suggestion ?? retyped } };
		}
		return best.Results;
	}

	private static float WeightOf(SearchField field) => field switch
	{
		SearchField.Title => 1f,
		SearchField.Translation => 0.94f,
		SearchField.Keyword => 0.8f,
		SearchField.Place => 0.55f,
		SearchField.Description => 0.42f,
		_ => 0.38f,
	};

	private string[] AddItem(Dictionary<string, IndexedWord> words, int item)
	{
		List<string> titles = [];
		foreach (SearchPart part in _describe(_items[item]))
		{
			if (string.IsNullOrWhiteSpace(part.Text))
				continue;
			FoldedText text = new(part.Text);
			float weight = WeightOf(part.Field);
			foreach (FoldedWord word in text.Words)
				AddWord(words, text, word.Start, word.Length, item, word.IsPart ? weight * JoinedWords : weight, part.Field != SearchField.Code);
			if (part.Field > SearchField.Keyword)
				continue;
			FoldedWord[] whole = text.Words.Where(static word => !word.IsPart).ToArray();
			for (int index = 1; index < whole.Length; index++)
			{
				if (whole[index - 1].End == whole[index].Start)
					AddWord(words, text, whole[index - 1].Start, whole[index].End - whole[index - 1].Start, item, weight * JoinedWords, true);
			}
			if (part.Field == SearchField.Keyword)
				continue;
			titles.Add(text.Letters);
			titles.Add(string.Concat(whole.Select(word => text[word].ToString()).Where(static word => !SearchDictionary.Shared.IsFiller(word))));
			if (whole.Length >= 3)
				AddWord(words, new FoldedText(string.Concat(whole.Select(word => text.Letters[word.Start]))), item);
		}
		return titles.ToArray();
	}

	private static void AddWord(Dictionary<string, IndexedWord> words, FoldedText initials, int item)
	{
		if (initials.Letters.Length > 0)
			AddWord(words, initials, 0, initials.Letters.Length, item, Initials, false);
	}

	private static void AddWord(Dictionary<string, IndexedWord> words, FoldedText text, int start, int length, int item, float weight, bool isSpelled)
	{
		ReadOnlySpan<char> letters = text.Letters.AsSpan(start, length);
		Dictionary<string, IndexedWord>.AlternateLookup<ReadOnlySpan<char>> lookup = words.GetAlternateLookup<ReadOnlySpan<char>>();
		if (!lookup.TryGetValue(letters, out IndexedWord? word))
			lookup[letters] = word = new IndexedWord(letters.ToString());
		if (isSpelled && word.Spelling == null)
		{
			TextRange range = text.SourceRange(start, length);
			word.Spelling = text.Source.Substring(range.Start, range.Length).ToLowerInvariant();
		}
		word.Add(item, weight);
	}

	private Attempt Try(SearchQuery query, Func<T, double>? boost, bool allowTypos, CancellationToken token)
	{
		int count = query.Terms.Count;
		float[][] matches = new float[count][];
		string?[] spellings = new string?[count];
		for (int index = 0; index < count; index++)
		{
			token.ThrowIfCancellationRequested();
			matches[index] = new float[_items.Length];
			spellings[index] = Collect(query.Terms[index].Letters, matches[index], false);
		}
		foreach (SearchAlternative alternative in query.Alternatives.Where(static option => !option.IsGuess))
			AddAlternative(alternative, matches);
		string?[] corrections = new string?[count];
		for (int index = 0; index < count && allowTypos; index++)
		{
			token.ThrowIfCancellationRequested();
			SearchTerm term = query.Terms[index];
			float strongest = Strongest(matches[index]);
			if (strongest >= GoodMatch || term.IsFiller || !WordMatcher.AllowsTypos(term.Letters))
				continue;
			string? spelling = Collect(term.Letters, matches[index], true);
			if (strongest < WeakMatch)
				corrections[index] = spelling;
		}
		foreach (SearchAlternative alternative in query.Alternatives.Where(static option => option.IsGuess))
			AddAlternative(alternative, matches);
		string? corrected = Respell(query, corrections);
		List<SearchHit<T>> hits = Rank(query, matches, FindTitles(query, corrected), boost, token);
		string? suggestion = allowTypos ? corrected : Respell(query, spellings);
		return new Attempt(new SearchResults<T>(query, hits, suggestion), hits.Count > 0 ? hits[0].Score : 0);
	}

	private string? Collect(string term, float[] matches, bool loosely)
	{
		ulong letters = WordMatcher.LettersOf(term);
		string? spelling = null;
		float closest = 0f;
		foreach (IndexedWord word in _words)
		{
			WordMatch match = loosely
				? WordMatcher.MatchLoosely(term, letters, word.Letters, word.Mask)
				: WordMatcher.Match(term, word.Letters);
			if (!match.IsMatch)
				continue;
			word.AddTo(matches, match.Quality);
			float closeness = match.Quality * word.Strongest;
			if (word.Spelling == null || closeness <= closest)
				continue;
			closest = closeness;
			spelling = word.Spelling;
		}
		return spelling;
	}

	private void AddAlternative(SearchAlternative alternative, float[][] matches)
	{
		float[]? together = null;
		foreach (string word in alternative.Words)
		{
			float[] single = new float[_items.Length];
			CollectSame(word, single);
			if (together == null)
			{
				together = single;
				continue;
			}
			for (int item = 0; item < single.Length; item++)
				together[item] = Math.Min(together[item], single[item]);
		}
		if (together == null)
			return;
		for (int index = alternative.FirstTerm; index < alternative.FirstTerm + alternative.TermCount; index++)
		{
			float[] match = matches[index];
			for (int item = 0; item < match.Length; item++)
				match[item] = Math.Max(match[item], together[item] * alternative.Closeness);
		}
	}

	private void CollectSame(string wanted, float[] matches)
	{
		int longestEnding = wanted.Length > 4 ? 2 : 0;
		int low = 0;
		int high = _words.Length;
		while (low < high)
		{
			int middle = (low + high) / 2;
			if (string.CompareOrdinal(_words[middle].Letters, wanted) < 0)
				low = middle + 1;
			else
				high = middle;
		}
		for (int index = low; index < _words.Length && _words[index].Letters.StartsWith(wanted, StringComparison.Ordinal); index++)
		{
			int ending = _words[index].Letters.Length - wanted.Length;
			if (ending <= longestEnding)
				_words[index].AddTo(matches, ending == 0 ? 1f : LongerWord);
		}
	}

	private static List<WantedTitle> FindTitles(SearchQuery query, string? corrected)
	{
		List<WantedTitle> titles = [new(query.Letters, 1f), new(query.MeaningfulLetters, 1f)];
		if (corrected != null)
			titles.Add(new WantedTitle(new FoldedText(corrected).Letters, GuessedTitle));
		foreach (SearchAlternative alternative in query.Alternatives.Where(query.IsWholeQuery))
			titles.Add(new WantedTitle(string.Concat(alternative.Words), alternative.Closeness));
		return titles.Where(static title => title.Letters.Length > 0).Distinct().ToList();
	}

	private List<SearchHit<T>> Rank(SearchQuery query, float[][] matches, List<WantedTitle> titles, Func<T, double>? boost, CancellationToken token)
	{
		double[] weights = query.Terms.Select((term, index) => WeighTerm(matches[index], term.IsFiller)).ToArray();
		double total = weights.Sum();
		bool[] excluded = FindExcluded(query);
		List<(int Item, double Score)> ranked = [];
		for (int item = 0; item < _items.Length; item++)
		{
			if (excluded[item])
				continue;
			double score = 0;
			double covered = 0;
			bool isMeaningful = false;
			for (int index = 0; index < weights.Length; index++)
			{
				float match = matches[index][item];
				if (match <= 0f)
					continue;
				score += weights[index] * match;
				covered += weights[index];
				isMeaningful |= !query.Terms[index].IsFiller;
			}
			if (!isMeaningful)
				continue;
			score = score / total * (0.35 + 0.65 * covered / total) + BestTitleBonus(_titles[item], titles);
			ranked.Add((item, score * (1 + (boost?.Invoke(_items[item]) ?? 0))));
		}
		token.ThrowIfCancellationRequested();
		if (query.Phrases.Count > 0)
			ranked.RemoveAll(hit => !ContainsPhrases(_items[hit.Item], query.Phrases));
		if (ranked.Count == 0)
			return [];
		double lowest = ranked.Max(static hit => hit.Score) * RelevantShare;
		return ranked
			.Where(hit => hit.Score >= lowest)
			.OrderByDescending(static hit => hit.Score)
			.ThenBy(hit => _titles[hit.Item].Length == 0 ? int.MaxValue : _titles[hit.Item][0].Length)
			.Select(hit => new SearchHit<T>(_items[hit.Item], hit.Score))
			.ToList();
	}

	private double WeighTerm(float[] matches, bool isFiller)
	{
		int found = matches.Count(static match => match > 0f);
		double rarity = Math.Log(1 + _items.Length / (found + 1.0)) / Math.Log(1 + _items.Length);
		return Math.Clamp(rarity, CommonestWeight, 1) * (isFiller ? FillerWeight : 1);
	}

	private static double BestTitleBonus(string[] titles, List<WantedTitle> wanted)
	{
		double best = 0;
		foreach (string title in titles)
		{
			foreach (WantedTitle option in wanted)
				best = Math.Max(best, TitleBonus(title, option.Letters) * option.Closeness);
		}
		return best;
	}

	private static double TitleBonus(string title, string letters)
	{
		if (title.Length < letters.Length)
			return 0;
		int position = title.IndexOf(letters, StringComparison.Ordinal);
		double share = (double)letters.Length / title.Length;
		return position switch
		{
			0 when share >= 1 => 0.35,
			0 => 0.06 + 0.22 * share,
			> 0 when letters.Length > 1 => 0.02 + 0.22 * share,
			_ => 0,
		};
	}

	private bool[] FindExcluded(SearchQuery query)
	{
		bool[] excluded = new bool[_items.Length];
		foreach (string unwanted in query.Excluded)
		{
			foreach (IndexedWord word in _words)
			{
				if (word.Letters.StartsWith(unwanted, StringComparison.Ordinal))
					word.Mark(excluded, ExcludingWeight);
			}
		}
		return excluded;
	}

	private bool ContainsPhrases(T item, IReadOnlyList<string> phrases)
	{
		string[] texts = _describe(item).Select(static part => new FoldedText(part.Text).Letters).ToArray();
		return phrases.All(phrase => texts.Any(text => text.Contains(phrase, StringComparison.Ordinal)));
	}

	private static float Strongest(float[] matches) => matches.Length == 0 ? 0f : matches.Max();

	private static string? Respell(SearchQuery query, string?[] spellings)
	{
		string text = query.Text;
		for (int index = spellings.Length - 1; index >= 0; index--)
		{
			TextRange range = query.Terms[index].Source;
			if (spellings[index] is string spelling && (index == spellings.Length - 1 || range.End <= query.Terms[index + 1].Source.Start))
				text = text[..range.Start] + spelling + text[range.End..];
		}
		return text == query.Text ? null : text;
	}

	private readonly record struct Attempt(SearchResults<T> Results, double TopScore);

	private readonly record struct WantedTitle(string Letters, float Closeness);

	private sealed class IndexedWord(string letters)
	{
		private readonly List<(int Item, float Weight)> _uses = [];

		public string Letters { get; } = letters;

		public ulong Mask { get; } = WordMatcher.LettersOf(letters);

		public float Strongest { get; private set; }

		public string? Spelling { get; set; }

		public void Add(int item, float weight)
		{
			Strongest = Math.Max(Strongest, weight);
			if (_uses.Count == 0 || _uses[^1].Item != item)
				_uses.Add((item, weight));
			else if (_uses[^1].Weight < weight)
				_uses[^1] = (item, weight);
		}

		public void AddTo(float[] matches, float quality)
		{
			foreach ((int item, float weight) in _uses)
				matches[item] = Math.Max(matches[item], quality * weight);
		}

		public void Mark(bool[] items, float lowestWeight)
		{
			foreach ((int item, float weight) in _uses)
				items[item] |= weight >= lowestWeight;
		}
	}
}
