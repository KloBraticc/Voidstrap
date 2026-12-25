using System.Windows.Forms;

namespace Voidstrap.KeyRouting;

public enum OpposingKeyPriority
{
    LastPressed = 0,
    Neutral = 1,
    FirstListed = 2,
    FirstPressed = 3
}

public enum KeyRouteDecision
{
    Forward,
    Swallow
}

public readonly record struct RoutedKey(int VirtualKey, bool Down);

public sealed class OpposingKeyResolver
{
    public const string DefaultKeys = "A D, W S";

    private const int KeyCount = 256;

    private const int MissedReleaseChecks = 2;

    private static readonly char[] GroupSeparators = [',', ';', '|'];

    private static readonly char[] KeySeparators = [' ', '\t', '/', '+'];

    private static readonly Dictionary<string, Keys> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LeftArrow"] = Keys.Left,
        ["RightArrow"] = Keys.Right,
        ["UpArrow"] = Keys.Up,
        ["DownArrow"] = Keys.Down,
        ["←"] = Keys.Left,
        ["→"] = Keys.Right,
        ["↑"] = Keys.Up,
        ["↓"] = Keys.Down,
        ["Spacebar"] = Keys.Space,
        ["Esc"] = Keys.Escape,
        ["Comma"] = Keys.Oemcomma,
        ["Period"] = Keys.OemPeriod,
        ["Slash"] = Keys.OemQuestion,
        ["Semicolon"] = Keys.OemSemicolon,
        ["Quote"] = Keys.OemQuotes,
        ["OpenBracket"] = Keys.OemOpenBrackets,
        ["CloseBracket"] = Keys.OemCloseBrackets,
        ["Backslash"] = Keys.OemPipe,
        ["Minus"] = Keys.OemMinus,
        ["Equals"] = Keys.Oemplus,
        ["Backquote"] = Keys.Oemtilde,
        ["."] = Keys.OemPeriod,
        ["'"] = Keys.OemQuotes,
        ["["] = Keys.OemOpenBrackets,
        ["]"] = Keys.OemCloseBrackets,
        ["\\"] = Keys.OemPipe,
        ["-"] = Keys.OemMinus,
        ["="] = Keys.Oemplus,
        ["`"] = Keys.Oemtilde,
    };

    private static readonly Dictionary<int, string> PunctuationNames = KeyAliases
        .Where(static alias => alias.Key.Length > 1 && (int)alias.Value >= 0xBA)
        .ToDictionary(static alias => (int)alias.Value, static alias => alias.Key);

    private readonly int[] _groupIndex = new int[KeyCount];
    private readonly bool[] _held = new bool[KeyCount];
    private readonly bool[] _sent = new bool[KeyCount];
    private readonly long[] _order = new long[KeyCount];
    private readonly int[] _missedChecks = new int[KeyCount];
    private int[][] _groups = [];
    private OpposingKeyPriority _priority;
    private long _clock;

    public void Configure(IReadOnlyList<int[]> groups, OpposingKeyPriority priority)
    {
        Reset();
        Array.Clear(_groupIndex);
        var accepted = new List<int[]>(groups.Count);
        foreach (int[] group in groups)
        {
            var keys = new List<int>(group.Length);
            foreach (int key in group)
            {
                if (IsAllowedKey(key) && _groupIndex[key] == 0 && !keys.Contains(key))
                    keys.Add(key);
            }
            if (keys.Count < 2)
                continue;
            accepted.Add([.. keys]);
            foreach (int key in keys)
                _groupIndex[key] = accepted.Count;
        }
        _groups = [.. accepted];
        _priority = Enum.IsDefined(priority) ? priority : OpposingKeyPriority.LastPressed;
    }

    public void Reset()
    {
        Array.Clear(_held);
        Array.Clear(_sent);
        Array.Clear(_order);
        Array.Clear(_missedChecks);
        _clock = 0;
    }

    public bool IsMapped(int virtualKey)
    {
        return (uint)virtualKey < KeyCount && _groupIndex[virtualKey] != 0;
    }

    public bool IsHeld(int virtualKey)
    {
        return (uint)virtualKey < KeyCount && _held[virtualKey];
    }

    public void Synchronize(Func<int, bool> isDown)
    {
        Reset();
        foreach (int[] group in _groups)
        {
            foreach (int key in group)
                _held[key] = _sent[key] = isDown(key);
        }
    }

    public bool ReleaseMissed(Func<int, bool> isDown)
    {
        bool released = false;
        foreach (int[] group in _groups)
        {
            foreach (int key in group)
            {
                if (!_held[key] || !_sent[key] || isDown(key))
                {
                    _missedChecks[key] = 0;
                    continue;
                }
                if (++_missedChecks[key] < MissedReleaseChecks)
                    continue;
                _held[key] = _sent[key] = false;
                _order[key] = _missedChecks[key] = 0;
                released = true;
            }
        }
        return released;
    }

    public KeyRouteDecision Route(int virtualKey, bool down, bool takeOver, List<RoutedKey> output)
    {
        if (!IsMapped(virtualKey))
            return KeyRouteDecision.Forward;

        if (down && (!_held[virtualKey] || _order[virtualKey] == 0))
            _order[virtualKey] = ++_clock;
        bool released = !down && _held[virtualKey];
        _held[virtualKey] = down;
        _missedChecks[virtualKey] = 0;
        if (!takeOver || (!down && !released))
        {
            _sent[virtualKey] = down;
            return KeyRouteDecision.Forward;
        }

        int[] group = _groups[_groupIndex[virtualKey] - 1];
        int active = PickActive(group);
        foreach (int key in group)
        {
            if (key != active && _sent[key])
            {
                _sent[key] = false;
                output.Add(new RoutedKey(key, false));
            }
        }
        if (active >= 0 && !_sent[active])
        {
            _sent[active] = true;
            output.Add(new RoutedKey(active, true));
        }
        else if (down && virtualKey == active)
        {
            return KeyRouteDecision.Forward;
        }

        if (output.Count == 0 || output[^1] != new RoutedKey(virtualKey, down))
            return KeyRouteDecision.Swallow;
        output.RemoveAt(output.Count - 1);
        return KeyRouteDecision.Forward;
    }

    private int PickActive(int[] group)
    {
        int active = -1;
        int heldCount = 0;
        foreach (int key in group)
        {
            if (!_held[key])
                continue;
            heldCount++;
            bool wins = _priority switch
            {
                OpposingKeyPriority.LastPressed => active >= 0 && _order[key] > _order[active],
                OpposingKeyPriority.FirstPressed => active >= 0 && _order[key] < _order[active],
                _ => false
            };
            if (active < 0 || wins)
                active = key;
        }
        return heldCount > 1 && _priority == OpposingKeyPriority.Neutral ? -1 : active;
    }

    public static bool IsMovementGroup(int[] group) => Array.TrueForAll(group, static key => key is 'W' or 'A' or 'S' or 'D');

    public static List<int[]> ParseGroups(string? text, List<string>? rejected = null)
    {
        var groups = new List<int[]>();
        if (string.IsNullOrWhiteSpace(text))
            return groups;
        var used = new HashSet<int>();
        foreach (string part in text.Split(GroupSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var keys = new List<int>();
            foreach (string token in part.Split(KeySeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                int key = ParseKey(token);
                if (key != 0 && !used.Contains(key) && !keys.Contains(key))
                    keys.Add(key);
                else
                    rejected?.Add(token);
            }
            if (keys.Count < 2)
            {
                foreach (int key in keys)
                    rejected?.Add(KeyName(key));
                continue;
            }
            used.UnionWith(keys);
            groups.Add([.. keys]);
        }
        return groups;
    }

    public static string FormatGroups(IEnumerable<int[]> groups)
    {
        var parts = new List<string>();
        foreach (int[] group in groups)
            parts.Add(string.Join(" ", Array.ConvertAll(group, KeyName)));
        return string.Join(", ", parts);
    }

    public static int ParseKey(string token)
    {
        if (KeyAliases.TryGetValue(token, out Keys alias))
            return (int)alias;
        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            return c is >= 'A' and <= 'Z' or >= '0' and <= '9' ? c : 0;
        }
        if (int.TryParse(token, out _) || !Enum.TryParse(token, ignoreCase: true, out Keys parsed))
            return 0;
        int key = (int)parsed;
        return IsAllowedKey(key) ? key : 0;
    }

    public static string KeyName(int virtualKey)
    {
        if (virtualKey is >= 'A' and <= 'Z' or >= '0' and <= '9')
            return ((char)virtualKey).ToString();
        return PunctuationNames.TryGetValue(virtualKey, out string? name) ? name : ((Keys)virtualKey).ToString();
    }

    private static bool IsAllowedKey(int key)
    {
        return key is > 0x07 and < KeyCount
            and not (0x10 or 0x11 or 0x12 or 0x5B or 0x5C)
            and not (>= 0xA0 and <= 0xA5);
    }
}
