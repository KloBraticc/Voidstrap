using System.Numerics;

namespace Voidstrap.Core.Search;

internal readonly record struct WordMatch(float Quality, int Start, int Length)
{
	public static readonly WordMatch None = default;

	public bool IsMatch => Quality > 0f;
}

internal static class WordMatcher
{
	private const int LongestWord = 40;
	private const int ShortestStem = 6;

	public static WordMatch Match(ReadOnlySpan<char> term, ReadOnlySpan<char> word)
	{
		if (term.IsEmpty || word.IsEmpty)
			return WordMatch.None;
		float coverage = Math.Min(1f, (float)term.Length / word.Length);
		int position = word.IndexOf(term);
		if (position == 0)
			return new WordMatch(term.Length == word.Length ? 1f : 0.78f + 0.17f * coverage, 0, term.Length);
		if (term.StartsWith(word) && term.Length - word.Length <= LongestEnding(word.Length))
			return new WordMatch(0.93f - 0.08f * (term.Length - word.Length), 0, word.Length);
		if (position > 0 && (term.Length >= 3 || !char.IsAscii(term[0]) && word.Length <= 3))
		{
			float inside = position + term.Length == word.Length ? 0.56f : 0.48f;
			return new WordMatch((term.Length == 3 ? inside - 0.18f : inside) + 0.2f * coverage, position, term.Length);
		}
		int shared = term.CommonPrefixLength(word);
		int leftover = Math.Max(term.Length, word.Length) - shared;
		return leftover <= 2 && shared >= 3 * leftover + 2 ? new WordMatch(0.72f, 0, shared) : WordMatch.None;
	}

	public static WordMatch MatchLoosely(ReadOnlySpan<char> term, ulong termLetters, ReadOnlySpan<char> word, ulong wordLetters)
	{
		if (word.Length < 2 || word.Length > LongestWord)
			return WordMatch.None;
		int typos = AllowedTypos(term.Length);
		if (typos == 0 || BitOperations.PopCount(termLetters & ~wordLetters) > typos)
			return MatchStem(term, word);
		if (term.Length == 3 && (word.Length != 3 || termLetters != wordLetters))
			return WordMatch.None;
		int distance = CountTypos(term, word, typos, out int distanceToStart);
		float quality = 0f;
		if (distance <= typos)
			quality = 0.78f * (1f - (float)distance / Math.Max(term.Length, word.Length));
		else if (distanceToStart <= typos && term.Length >= 5)
			quality = 0.66f * (1f - (float)distanceToStart / term.Length);
		if (quality == 0f)
			return MatchStem(term, word);
		return new WordMatch(term[0] == word[0] ? quality : quality * 0.8f, 0, word.Length);
	}

	public static bool AllowsTypos(ReadOnlySpan<char> term) => AllowedTypos(term.Length) > 0 && !term.ContainsAnyInRange('0', '9');

	public static ulong LettersOf(ReadOnlySpan<char> word)
	{
		ulong letters = 0;
		foreach (char letter in word)
			letters |= 1UL << (letter & 63);
		return letters;
	}

	private static int AllowedTypos(int length) => length switch
	{
		< 3 => 0,
		< 7 => 1,
		< 12 => 2,
		_ => 3,
	};

	private static int LongestEnding(int wordLength) => wordLength switch
	{
		< 3 => 0,
		< 5 => 1,
		_ => 3,
	};

	private static WordMatch MatchStem(ReadOnlySpan<char> term, ReadOnlySpan<char> word)
	{
		int shared = term.CommonPrefixLength(word);
		if (shared < ShortestStem || term.Length - shared > 3 || word.Length - shared > 5)
			return WordMatch.None;
		return new WordMatch(0.3f + 0.35f * shared / Math.Max(term.Length, word.Length), 0, shared);
	}

	private static int CountTypos(ReadOnlySpan<char> term, ReadOnlySpan<char> word, int limit, out int toStart)
	{
		int width = word.Length + 1;
		Span<int> rows = stackalloc int[3 * width];
		Span<int> beforeLast = rows[..width];
		Span<int> last = rows.Slice(width, width);
		Span<int> current = rows.Slice(2 * width, width);
		for (int column = 0; column < width; column++)
			last[column] = column;
		for (int row = 1; row <= term.Length; row++)
		{
			current[0] = row;
			int lowest = row;
			for (int column = 1; column < width; column++)
			{
				int change = last[column - 1] + (term[row - 1] == word[column - 1] ? 0 : 1);
				int typos = Math.Min(change, Math.Min(last[column], current[column - 1]) + 1);
				if (row > 1 && column > 1 && term[row - 1] == word[column - 2] && term[row - 2] == word[column - 1])
					typos = Math.Min(typos, beforeLast[column - 2] + 1);
				current[column] = typos;
				lowest = Math.Min(lowest, typos);
			}
			if (lowest > limit)
			{
				toStart = lowest;
				return lowest;
			}
			Span<int> oldest = beforeLast;
			beforeLast = last;
			last = current;
			current = oldest;
		}
		toStart = last[1];
		for (int column = 2; column < width; column++)
			toStart = Math.Min(toStart, last[column]);
		return last[word.Length];
	}
}
