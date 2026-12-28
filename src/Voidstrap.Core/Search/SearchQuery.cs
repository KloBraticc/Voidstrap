using System.Text.RegularExpressions;

namespace Voidstrap.Core.Search;

internal sealed record SearchTerm(string Letters, TextRange Source, bool IsFiller);

internal sealed record SearchAlternative(IReadOnlyList<string> Words, int FirstTerm, int TermCount, float Closeness, bool IsGuess = false);

public sealed partial class SearchQuery
{
	private const int MaximumLength = 200;
	private const int MaximumTerms = 16;
	private const int LongestPhrase = 10;
	private const int LongestGuess = 2;
	private const float JoinedWords = 0.96f;

	private readonly List<SearchTerm> _terms = [];
	private readonly List<string> _excluded = [];
	private readonly List<string> _phrases = [];
	private readonly Lazy<List<SearchAlternative>> _alternatives;

	public SearchQuery(string? text)
	{
		Text = (text ?? string.Empty).Trim();
		if (Text.Length > MaximumLength)
			Text = Text[..MaximumLength];
		string plain = SpecialPattern.Replace(Text, ReadSpecial);
		FoldedText folded = new(plain);
		List<FoldedWord> words = folded.Words.Where(static word => !word.IsPart).Take(MaximumTerms).ToList();
		SearchDictionary dictionary = SearchDictionary.Shared;
		bool onlyFillers = words.TrueForAll(word => dictionary.IsFiller(folded[word].ToString()));
		foreach (FoldedWord word in words)
		{
			string letters = folded[word].ToString();
			_terms.Add(new SearchTerm(letters, folded.SourceRange(word.Start, word.Length), !onlyFillers && dictionary.IsFiller(letters)));
		}
		Letters = folded.Letters;
		MeaningfulLetters = string.Concat(words.Where((_, index) => !_terms[index].IsFiller).Select(word => folded[word].ToString()));
		_alternatives = new Lazy<List<SearchAlternative>>(() => [.. FindParts(folded, words), .. FindPhrases(folded, words, dictionary)]);
	}

	public string Text { get; }

	public bool IsEmpty => _terms.Count == 0 && _excluded.Count == 0;

	internal IReadOnlyList<SearchTerm> Terms => _terms;

	internal IReadOnlyList<SearchAlternative> Alternatives => _alternatives.Value;

	internal IReadOnlyList<string> Excluded => _excluded;

	internal IReadOnlyList<string> Phrases => _phrases;

	internal string Letters { get; }

	internal string MeaningfulLetters { get; }

	internal bool IsWholeQuery(SearchAlternative alternative) =>
		!_terms.Where((term, index) => !term.IsFiller && (index < alternative.FirstTerm || index >= alternative.FirstTerm + alternative.TermCount)).Any();

	[GeneratedRegex("(?<!\\S)-(?<excluded>[\\p{L}\\p{N}]\\S*)|(?<![\\p{N}.])(?<phrase>\\d+(?:\\.\\d+)+)(?![\\p{L}\\p{N}.])|[\"“”„«](?<phrase>[^\"“”„«»]+)[\"“”»]", RegexOptions.CultureInvariant)]
	private static partial Regex SpecialPattern { get; }

	private string ReadSpecial(Match match)
	{
		string phrase = new FoldedText(match.Groups["phrase"].Value).Letters;
		if (phrase.Length > 0)
		{
			_phrases.Add(phrase);
			return match.Value;
		}
		string excluded = new FoldedText(match.Groups["excluded"].Value).Letters;
		if (excluded.Length > 0)
			_excluded.Add(excluded);
		return new string(' ', match.Length);
	}

	private static IEnumerable<SearchAlternative> FindParts(FoldedText folded, List<FoldedWord> words)
	{
		for (int index = 0; index < words.Count; index++)
		{
			FoldedWord whole = words[index];
			string[] parts = folded.Words
				.Where(word => word.IsPart && word.Start >= whole.Start && word.End <= whole.End)
				.Select(word => folded[word].ToString())
				.ToArray();
			if (parts.Length > 0)
				yield return new SearchAlternative(parts, index, 1, JoinedWords);
		}
	}

	private IEnumerable<SearchAlternative> FindPhrases(FoldedText folded, List<FoldedWord> words, SearchDictionary dictionary)
	{
		for (int first = 0; first < words.Count; first++)
		{
			for (int count = 1; count <= LongestPhrase && first + count <= words.Count; count++)
			{
				FoldedWord last = words[first + count - 1];
				string letters = folded.Letters[words[first].Start..last.End];
				if (count == 2 && words[first].End == last.Start)
					yield return new SearchAlternative([letters], first, count, JoinedWords);
				IReadOnlyList<DictionaryTarget> targets = dictionary.Find(letters);
				bool isGuess = targets.Count == 0 && count <= LongestGuess && !_terms[first].IsFiller && !_terms[first + count - 1].IsFiller;
				if (isGuess)
					targets = dictionary.Guess(letters);
				foreach (DictionaryTarget target in targets)
					yield return new SearchAlternative(target.Words, first, count, target.Closeness, isGuess);
			}
		}
	}
}
