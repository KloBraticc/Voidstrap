using System.Text;
using System.Text.Json;

namespace Voidstrap.Core.Search;

internal sealed record DictionaryTarget(IReadOnlyList<string> Words, float Closeness);

internal sealed class SearchDictionary
{
	private const string ResourceName = "Search/SearchWords.json";
	private const int ShortestGuess = 4;
	private const float SameMeaning = 0.92f;
	private const float RelatedMeaning = 0.64f;
	private const float LaterWordLoss = 0.02f;
	private const float LargestLoss = 0.12f;
	private const float SurestGuess = 0.6f;

	private static readonly Lazy<SearchDictionary> Loaded = new(Load);

	private readonly Dictionary<string, List<DictionaryTarget>> _targets = new(StringComparer.Ordinal);
	private readonly HashSet<string> _fillers = new(StringComparer.Ordinal);
	private readonly List<string> _keyboards = [];

	private SearchDictionary(JsonElement root)
	{
		Dictionary<string, List<FoldedText>> meanings = new(StringComparer.Ordinal);
		foreach (JsonProperty meaning in root.GetProperty("meanings").EnumerateObject())
		{
			List<FoldedText> words = Split(meaning.Name);
			foreach (FoldedText word in words)
				meanings.TryAdd(word.Letters, words);
			foreach (FoldedText trigger in words.Concat(Split(meaning.Value.GetString())))
				AddTargets(trigger, words, SameMeaning);
		}
		foreach (JsonProperty relation in root.GetProperty("related").EnumerateObject())
		{
			List<FoldedText> targets = Split(relation.Value.GetString())
				.SelectMany(target => meanings.TryGetValue(target.Letters, out List<FoldedText>? words) ? words : [target])
				.ToList();
			foreach (FoldedText trigger in Split(relation.Name))
				AddTargets(trigger, targets, RelatedMeaning);
		}
		foreach (FoldedText filler in Split(root.GetProperty("fillers").GetString()))
			_fillers.Add(filler.Letters);
		foreach (JsonElement keyboard in root.GetProperty("keyboards").EnumerateArray())
			_keyboards.Add(keyboard.GetString() ?? string.Empty);
	}

	public static SearchDictionary Shared => Loaded.Value;

	public bool IsFiller(string letters) => _fillers.Contains(letters);

	public IReadOnlyList<DictionaryTarget> Find(string letters) => _targets.TryGetValue(letters, out List<DictionaryTarget>? targets) ? targets : [];

	public IReadOnlyList<DictionaryTarget> Guess(string letters)
	{
		if (letters.Length < ShortestGuess || !WordMatcher.AllowsTypos(letters))
			return [];
		ulong mask = WordMatcher.LettersOf(letters);
		string? closest = null;
		float likeness = SurestGuess;
		foreach (string known in _targets.Keys)
		{
			WordMatch match = WordMatcher.Match(letters, known);
			if (!match.IsMatch)
				match = WordMatcher.MatchLoosely(letters, mask, known, WordMatcher.LettersOf(known));
			if (match.Start != 0 || match.Quality <= likeness)
				continue;
			closest = known;
			likeness = match.Quality;
		}
		return closest == null ? [] : _targets[closest].Select(target => target with { Closeness = target.Closeness * likeness }).ToArray();
	}

	public IEnumerable<string> RetypeOnOtherKeyboards(string text)
	{
		StringBuilder keys = new(text.Length);
		foreach (char letter in text.ToLowerInvariant())
			keys.Append(char.IsBetween(letter, '가', '힣') ? LetterFolding.Fold(new Rune(letter)).Letters : letter.ToString());
		string typed = keys.ToString();
		string letters = new FoldedText(text).Letters;
		return _keyboards.Skip(1)
			.SelectMany(keyboard => new[] { Retype(typed, keyboard, _keyboards[0]), Retype(typed, _keyboards[0], keyboard) })
			.OfType<string>()
			.Where(retyped => new FoldedText(retyped).Letters != letters)
			.Distinct(StringComparer.Ordinal);
	}

	private static string? Retype(string text, string from, string to)
	{
		StringBuilder retyped = new(text.Length);
		foreach (char letter in text)
		{
			int key = from.IndexOf(letter);
			if (key < 0 && char.IsLetter(letter))
				return null;
			retyped.Append(key < 0 ? letter : to[key]);
		}
		string result = retyped.ToString();
		return result == text ? null : result;
	}

	private static SearchDictionary Load()
	{
		using Stream stream = typeof(SearchDictionary).Assembly.GetManifestResourceStream(ResourceName)
			?? throw new InvalidDataException("The search word list is missing");
		using JsonDocument document = JsonDocument.Parse(stream);
		return new SearchDictionary(document.RootElement);
	}

	private static List<FoldedText> Split(string? list) => (list ?? string.Empty)
		.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
		.Select(static phrase => new FoldedText(phrase))
		.Where(static phrase => phrase.Letters.Length > 0)
		.ToList();

	private void AddTargets(FoldedText trigger, List<FoldedText> targets, float closeness)
	{
		if (!_targets.TryGetValue(trigger.Letters, out List<DictionaryTarget>? known))
			_targets[trigger.Letters] = known = [];
		for (int index = 0; index < targets.Count; index++)
		{
			if (targets[index].Letters != trigger.Letters)
				known.Add(new DictionaryTarget(targets[index].WholeWords().ToArray(), closeness - Math.Min(LargestLoss, index * LaterWordLoss)));
		}
	}
}
