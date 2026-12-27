using System.Text;

namespace Voidstrap.Core.Search;

public readonly record struct TextRange(int Start, int Length)
{
	public int End => Start + Length;
}

internal readonly record struct FoldedWord(int Start, int Length, bool IsPart)
{
	public int End => Start + Length;
}

internal sealed class FoldedText
{
	private const string ArabicArticle = "ال";
	private const int ShortestWithArticle = 5;

	private readonly List<TextRange> _origins;
	private readonly List<FoldedWord> _words = [];
	private readonly List<int> _breaks = [];

	public FoldedText(string? source)
	{
		Source = source ?? string.Empty;
		_origins = new List<TextRange>(Source.Length);
		StringBuilder letters = new(Source.Length);
		LetterKind previous = LetterKind.Separator;
		LetterKind beforePrevious = LetterKind.Separator;
		int wordStart = 0;
		int previousStart = 0;
		int position = 0;
		foreach (Rune rune in Source.EnumerateRunes())
		{
			int origin = position;
			position += rune.Utf16SequenceLength;
			FoldedLetter letter = LetterFolding.Fold(rune);
			if (letter.Letters.Length == 0 && letter.Kind != LetterKind.Separator)
			{
				if (previous != LetterKind.Separator)
					_origins[^1] = _origins[^1] with { Length = position - _origins[^1].Start };
				continue;
			}
			if (previous != LetterKind.Separator && (letter.Kind == LetterKind.Separator || GramLength(letter.Kind) != GramLength(previous)))
			{
				AddWord(letters, wordStart, letters.Length, GramLength(previous));
				previous = LetterKind.Separator;
				beforePrevious = LetterKind.Separator;
			}
			if (letter.Kind == LetterKind.Separator)
				continue;
			if (previous == LetterKind.Separator)
				wordStart = letters.Length;
			else if (previous == LetterKind.Capital && beforePrevious == LetterKind.Capital && letter.Kind == LetterKind.Small)
				_breaks.Add(previousStart);
			else if (StartsPart(previous, letter.Kind))
				_breaks.Add(letters.Length);
			previousStart = letters.Length;
			beforePrevious = previous;
			previous = letter.Kind;
			letters.Append(letter.Letters);
			for (int index = 0; index < letter.Letters.Length; index++)
				_origins.Add(new TextRange(origin, position - origin));
		}
		if (previous != LetterKind.Separator)
			AddWord(letters, wordStart, letters.Length, GramLength(previous));
		Letters = letters.ToString();
	}

	public string Source { get; }

	public string Letters { get; }

	public IReadOnlyList<FoldedWord> Words => _words;

	public ReadOnlySpan<char> this[FoldedWord word] => Letters.AsSpan(word.Start, word.Length);

	public IEnumerable<string> WholeWords() => _words.Where(static word => !word.IsPart).Select(word => Letters.Substring(word.Start, word.Length));

	public TextRange SourceRange(int start, int length)
	{
		int from = _origins[start].Start;
		return new TextRange(from, _origins[start + length - 1].End - from);
	}

	private static int GramLength(LetterKind kind) => kind switch
	{
		LetterKind.Ideographic => 2,
		LetterKind.Unspaced => 3,
		_ => 0,
	};

	private static bool StartsPart(LetterKind previous, LetterKind current) =>
		(previous == LetterKind.Small && current == LetterKind.Capital) || (previous == LetterKind.Digit) != (current == LetterKind.Digit);

	private void AddWord(StringBuilder letters, int start, int end, int gramLength)
	{
		if (gramLength > 0 && end - start > gramLength)
		{
			for (int gram = start; gram + gramLength <= end; gram++)
				_words.Add(new FoldedWord(gram, gramLength, false));
			_breaks.Clear();
			return;
		}
		_words.Add(new FoldedWord(start, end - start, false));
		if (end - start >= ShortestWithArticle && letters[start] == ArabicArticle[0] && letters[start + 1] == ArabicArticle[1])
			_words.Add(new FoldedWord(start + ArabicArticle.Length, end - start - ArabicArticle.Length, true));
		if (_breaks.Count == 0)
			return;
		int part = start;
		foreach (int next in _breaks.Append(end))
		{
			if (next > part)
				_words.Add(new FoldedWord(part, next - part, true));
			part = next;
		}
		_breaks.Clear();
	}
}
