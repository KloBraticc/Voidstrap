using System.Text;

namespace Voidstrap.Utility;

/// <summary>
/// Minimal comment-preserving editor for Mocktail's config.yaml (two-space indented mappings).
/// Only the keys that are touched change; everything else, including comments, stays as written.
/// </summary>
internal sealed class MocktailYaml
{
	private readonly List<string> _lines;

	public MocktailYaml(string text) => _lines = text.Replace("\r\n", "\n").Split('\n').ToList();

	public override string ToString() => string.Join("\n", _lines);

	public string? Get(string path)
	{
		int index = Locate(path.Split('.'), create: false);
		if (index < 0)
			return null;
		string line = _lines[index];
		return Unquote(line[(line.IndexOf(':') + 1)..]);
	}

	/// <summary>Sets a scalar. A null value removes the key.</summary>
	public void Set(string path, string? value, bool quote = false)
	{
		string[] parts = path.Split('.');
		int index = Locate(parts, create: value is not null);
		if (index < 0)
			return;
		if (value is null)
		{
			_lines.RemoveAt(index);
			return;
		}

		int indent = (parts.Length - 1) * 2;
		RemoveChildren(index, indent);
		_lines[index] = new string(' ', indent) + parts[^1] + ": " + Quote(value, quote);
	}

	private int Locate(string[] parts, bool create)
	{
		int start = 0, end = _lines.Count;
		for (int depth = 0; depth < parts.Length; depth++)
		{
			int indent = depth * 2;
			int index = IndexOfKey(parts[depth], indent, start, end);
			if (index < 0)
			{
				if (!create)
					return -1;
				index = LastContent(start, end) + 1;
				_lines.Insert(index, new string(' ', indent) + parts[depth] + ":");
				end++;
			}
			if (depth == parts.Length - 1)
				return index;
			start = index + 1;
			end = BlockEnd(index, indent, end);
		}
		return -1;
	}

	private int IndexOfKey(string key, int indent, int start, int end)
	{
		for (int i = start; i < end; i++)
		{
			string line = _lines[i];
			if (!IsContent(line) || Indent(line) != indent)
				continue;
			if (line.AsSpan(indent).StartsWith(key + ":", StringComparison.Ordinal))
				return i;
		}
		return -1;
	}

	private int BlockEnd(int index, int indent, int limit)
	{
		for (int i = index + 1; i < limit; i++)
			if (IsContent(_lines[i]) && Indent(_lines[i]) <= indent)
				return i;
		return limit;
	}

	private int LastContent(int start, int end)
	{
		for (int i = end - 1; i >= start; i--)
			if (IsContent(_lines[i]))
				return i;
		return start - 1;
	}

	/// <summary>Drops a nested mapping that is being replaced by a scalar (e.g. a custom "device:" block).</summary>
	private void RemoveChildren(int index, int indent)
	{
		string line = _lines[index];
		if (line[(line.IndexOf(':') + 1)..].Trim().Length != 0)
			return;
		int i = index + 1;
		while (i < _lines.Count)
		{
			if (!IsContent(_lines[i]))
			{
				i++;
				continue;
			}
			if (Indent(_lines[i]) <= indent)
				break;
			_lines.RemoveAt(i);
		}
	}

	private static bool IsContent(string line)
	{
		string trimmed = line.TrimStart();
		return trimmed.Length > 0 && trimmed[0] != '#';
	}

	private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

	private static string Unquote(string raw)
	{
		string value = raw.Trim();
		if (value.Length >= 2 && value[0] == '"')
		{
			StringBuilder builder = new();
			for (int i = 1; i < value.Length; i++)
			{
				char c = value[i];
				if (c == '\\' && i + 1 < value.Length)
					builder.Append(value[++i]);
				else if (c == '"')
					break;
				else
					builder.Append(c);
			}
			return builder.ToString();
		}
		if (value.Length >= 2 && value[0] == '\'')
		{
			int close = value.IndexOf('\'', 1);
			return (close > 0 ? value[1..close] : value[1..]).Replace("''", "'");
		}
		int comment = value.IndexOf(" #", StringComparison.Ordinal);
		return (comment >= 0 ? value[..comment] : value).Trim();
	}

	private static string Quote(string value, bool force)
	{
		bool safe = value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '/' or '-');
		return safe && !force ? value : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
	}
}
