using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Voidstrap.Core.Search;

internal enum LetterKind
{
	Separator,
	Small,
	Capital,
	Digit,
	Ideographic,
	Unspaced,
}

internal readonly record struct FoldedLetter(string Letters, LetterKind Kind);

internal static class LetterFolding
{
	private const int FirstHangulSyllable = 0xAC00;
	private const int LastHangulSyllable = 0xD7A3;
	private const int HangulVowelCount = 21;
	private const int HangulTailCount = 28;
	private const string HangulLeads = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ";
	private const string HangulVowels = "ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ";
	private const string HangulTails = "ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ";

	private static readonly Dictionary<char, string> HangulCompounds = new()
	{
		['ㅘ'] = "ㅗㅏ",
		['ㅙ'] = "ㅗㅐ",
		['ㅚ'] = "ㅗㅣ",
		['ㅝ'] = "ㅜㅓ",
		['ㅞ'] = "ㅜㅔ",
		['ㅟ'] = "ㅜㅣ",
		['ㅢ'] = "ㅡㅣ",
		['ㄳ'] = "ㄱㅅ",
		['ㄵ'] = "ㄴㅈ",
		['ㄶ'] = "ㄴㅎ",
		['ㄺ'] = "ㄹㄱ",
		['ㄻ'] = "ㄹㅁ",
		['ㄼ'] = "ㄹㅂ",
		['ㄽ'] = "ㄹㅅ",
		['ㄾ'] = "ㄹㅌ",
		['ㄿ'] = "ㄹㅍ",
		['ㅀ'] = "ㄹㅎ",
		['ㅄ'] = "ㅂㅅ",
	};

	private static readonly Dictionary<char, string> Replacements = new()
	{
		['ß'] = "ss",
		['æ'] = "ae",
		['œ'] = "oe",
		['ø'] = "o",
		['ł'] = "l",
		['đ'] = "d",
		['ð'] = "d",
		['þ'] = "th",
		['ħ'] = "h",
		['ŧ'] = "t",
		['ŋ'] = "n",
		['ı'] = "i",
		['ə'] = "e",
		['ς'] = "σ",
		['є'] = "е",
		['ґ'] = "г",
		['ى'] = "ي",
		['ی'] = "ي",
		['ې'] = "ي",
		['ک'] = "ك",
		['ة'] = "ه",
		['ە'] = "ه",
		['ہ'] = "ه",
		['ھ'] = "ه",
		['ٱ'] = "ا",
		['ך'] = "כ",
		['ם'] = "מ",
		['ן'] = "נ",
		['ף'] = "פ",
		['ץ'] = "צ",
	};

	private static readonly FoldedLetter[] Ascii = Enumerable.Range(0, 128).Select(static value => FoldAscii((char)value)).ToArray();

	private static readonly ConcurrentDictionary<Rune, FoldedLetter> Known = new();

	public static FoldedLetter Fold(Rune rune) => rune.IsAscii ? Ascii[rune.Value] : Known.GetOrAdd(rune, Compute);

	private static FoldedLetter FoldAscii(char letter)
	{
		if (!char.IsAsciiLetterOrDigit(letter))
			return new FoldedLetter(string.Empty, LetterKind.Separator);
		LetterKind kind = char.IsAsciiDigit(letter) ? LetterKind.Digit : char.IsAsciiLetterUpper(letter) ? LetterKind.Capital : LetterKind.Small;
		return new FoldedLetter(char.ToLowerInvariant(letter).ToString(), kind);
	}

	private static FoldedLetter Compute(Rune rune)
	{
		if (IsDropped(rune))
			return new FoldedLetter(string.Empty, LetterKind.Small);
		UnicodeCategory category = Rune.GetUnicodeCategory(rune);
		if (!IsPartOfWord(category))
			return new FoldedLetter(string.Empty, LetterKind.Separator);
		if (category == UnicodeCategory.DecimalDigitNumber)
			return new FoldedLetter(((int)Rune.GetNumericValue(rune)).ToString(CultureInfo.InvariantCulture), LetterKind.Digit);
		return new FoldedLetter(FoldLetters(rune), KindOf(rune, category));
	}

	private static string FoldLetters(Rune rune)
	{
		if (rune.Value is >= FirstHangulSyllable and <= LastHangulSyllable)
			return SpellHangul(rune.Value - FirstHangulSyllable);
		if (IsKana(rune.Value))
			return FoldKana((char)rune.Value).ToString();
		if (rune.Value is >= 0x3131 and <= 0x318E)
			return SplitCompound((char)rune.Value);
		StringBuilder folded = new();
		foreach (Rune piece in rune.ToString().Normalize(NormalizationForm.FormKD).EnumerateRunes())
		{
			if (IsDropped(piece) || !IsPartOfWord(Rune.GetUnicodeCategory(piece)))
				continue;
			Rune lower = Rune.ToLowerInvariant(piece);
			if (IsKana(lower.Value))
				folded.Append(FoldKana((char)lower.Value));
			else if (lower.IsBmp && Replacements.TryGetValue((char)lower.Value, out string? replacement))
				folded.Append(replacement);
			else
				folded.Append(lower.ToString());
		}
		return folded.ToString();
	}

	private static string SpellHangul(int syllable)
	{
		string spelled = HangulLeads[syllable / (HangulVowelCount * HangulTailCount)]
			+ SplitCompound(HangulVowels[syllable / HangulTailCount % HangulVowelCount]);
		int tail = syllable % HangulTailCount;
		return tail == 0 ? spelled : spelled + SplitCompound(HangulTails[tail - 1]);
	}

	private static string SplitCompound(char letter) => HangulCompounds.TryGetValue(letter, out string? pieces) ? pieces : letter.ToString();

	private static bool IsKana(int value) => value is >= 0x3041 and <= 0x30FF;

	private static char FoldKana(char letter) => letter is >= 'ァ' and <= 'ヶ' ? (char)(letter - 0x60) : letter;

	private static LetterKind KindOf(Rune rune, UnicodeCategory category)
	{
		if (IsKana(rune.Value) || rune.Value is >= 0x2E80 and <= 0x3007 or >= 0x31F0 and <= 0x31FF or >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0xFF66 and <= 0xFF9F or >= 0x20000 and <= 0x3FFFF)
			return LetterKind.Ideographic;
		if (rune.Value is >= 0x0E00 and <= 0x0EFF or >= 0x1000 and <= 0x109F or >= 0x1780 and <= 0x17FF)
			return LetterKind.Unspaced;
		return category switch
		{
			UnicodeCategory.UppercaseLetter or UnicodeCategory.TitlecaseLetter => LetterKind.Capital,
			UnicodeCategory.OtherNumber => LetterKind.Digit,
			_ => LetterKind.Small,
		};
	}

	private static bool IsPartOfWord(UnicodeCategory category) => category is
		UnicodeCategory.UppercaseLetter
		or UnicodeCategory.LowercaseLetter
		or UnicodeCategory.TitlecaseLetter
		or UnicodeCategory.ModifierLetter
		or UnicodeCategory.OtherLetter
		or UnicodeCategory.NonSpacingMark
		or UnicodeCategory.SpacingCombiningMark
		or UnicodeCategory.DecimalDigitNumber
		or UnicodeCategory.LetterNumber
		or UnicodeCategory.OtherNumber;

	private static bool IsDropped(Rune rune) => rune.Value is
		0x00AD
		or >= 0x02B9 and <= 0x02DF
		or >= 0x0300 and <= 0x036F
		or >= 0x0483 and <= 0x0487
		or >= 0x0591 and <= 0x05BD
		or 0x05BF or 0x05C1 or 0x05C2 or 0x05C4 or 0x05C5 or 0x05C7
		or >= 0x0610 and <= 0x061A
		or 0x0640
		or >= 0x064B and <= 0x065F
		or 0x0670
		or >= 0x06D6 and <= 0x06ED
		or >= 0x1AB0 and <= 0x1AFF
		or >= 0x1DC0 and <= 0x1DFF
		or >= 0x200B and <= 0x200F
		or >= 0x202A and <= 0x202E
		or >= 0x2060 and <= 0x2064
		or >= 0x20D0 and <= 0x20FF
		or >= 0xFE00 and <= 0xFE0F
		or >= 0xFE20 and <= 0xFE2F
		or 0xFEFF;
}
