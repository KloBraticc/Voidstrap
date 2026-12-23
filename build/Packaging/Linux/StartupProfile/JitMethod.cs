using System.Text.RegularExpressions;

namespace StartupProfile;

internal sealed record JitType(string Name, List<JitType> Arguments, List<int> ArrayRanks);

internal sealed partial record JitMethod(string Text, JitType Owner, string Name, List<JitType> Arguments, List<JitType> Parameters)
{
	public static JitMethod? Parse(string line)
	{
		Match match = CompiledMethod().Match(line);
		if (!match.Success || match.Value.Contains("(dynamicClass)") || match.Value.Contains("IL_STUB"))
			return null;
		try
		{
			return new Reader(match.Groups[1].Value).ReadMethod();
		}
		catch (FormatException)
		{
			return null;
		}
	}

	[GeneratedRegex(@"^\s*\d+: JIT compiled (.*) \[.*\]$")]
	private static partial Regex CompiledMethod();

	private sealed class Reader(string text)
	{
		private int _position;

		public JitMethod ReadMethod()
		{
			JitType owner = ReadType();
			Expect(':');
			string name = ReadName("[(");
			List<JitType> arguments = Take('[') ? ReadTypes(']') : [];
			Expect('(');
			return new JitMethod(text, owner, name, arguments, ReadTypes(')'));
		}

		private JitType ReadType()
		{
			string name = ReadName("[](),:");
			List<JitType> arguments = [];
			List<int> ranks = [];
			while (Take('['))
			{
				int start = _position;
				int rank = 1;
				while (Take(','))
					rank++;
				if (Take(']'))
				{
					ranks.Add(rank);
					continue;
				}
				_position = start;
				arguments = ReadTypes(']');
			}
			return new JitType(name, arguments, ranks);
		}

		private List<JitType> ReadTypes(char end)
		{
			List<JitType> types = [];
			while (!Take(end))
			{
				types.Add(ReadType());
				Take(',');
			}
			return types;
		}

		private string ReadName(string terminators)
		{
			int start = _position;
			int depth = 0;
			while (_position < text.Length && (depth > 0 || !terminators.Contains(text[_position])))
			{
				depth += text[_position] switch
				{
					'<' => 1,
					'>' => -1,
					_ => 0
				};
				_position++;
			}
			if (_position == start || _position == text.Length)
				throw new FormatException("Unexpected method name: " + text);
			return text[start.._position];
		}

		private bool Take(char expected)
		{
			if (_position == text.Length || text[_position] != expected)
				return false;
			_position++;
			return true;
		}

		private void Expect(char expected)
		{
			if (!Take(expected))
				throw new FormatException("Unexpected method name: " + text);
		}
	}
}
