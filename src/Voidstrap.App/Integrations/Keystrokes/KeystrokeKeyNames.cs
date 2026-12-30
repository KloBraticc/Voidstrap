using System.Windows.Input;

namespace Voidstrap.Integrations.Keystrokes;

internal static class KeystrokeKeyNames
{
    private static readonly HashSet<string> SupportedInputs = CreateSupportedInputs();

    public const string LeftMouse = "LMB";
    public const string RightMouse = "RMB";
    public const string MiddleMouse = "MMB";
    public const string BackMouse = "MB4";
    public const string ForwardMouse = "MB5";

    private static HashSet<string> CreateSupportedInputs()
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        for (int virtualKey = 0; virtualKey < 256; virtualKey++)
        {
            if (FromVirtualKey(virtualKey) is { } name)
                names.Add(name);
        }
        names.UnionWith([LeftMouse, RightMouse, MiddleMouse, BackMouse, ForwardMouse]);
        return names;
    }

    public static bool IsSupportedInput(string? name) =>
        !string.IsNullOrWhiteSpace(name) && SupportedInputs.Contains(name.Trim());

    public static bool IsMouseButton(string name) =>
        name.ToUpperInvariant() is LeftMouse or RightMouse or MiddleMouse or BackMouse or ForwardMouse;

    public static bool IsClickButton(string name) => name.ToUpperInvariant() is LeftMouse or RightMouse;

    public static bool IsAllowedBySettings(string name, AppSettings settings) =>
        name.ToUpperInvariant() switch
        {
            "W" or "A" or "S" or "D" => settings.KeystrokesShowKeys,
            LeftMouse or RightMouse => settings.KeystrokesShowMouseButtons,
            "SHIFT" or "SPACE" => settings.KeystrokesShowSpaceAndShift,
            _ => true,
        };

    public static string? FromEvent(KeyEventArgs e)
    {
        Key key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };
        return FromVirtualKey(KeyInterop.VirtualKeyFromKey(key));
    }

    public static string? FromButton(MouseButton button) =>
        button switch
        {
            MouseButton.Left => LeftMouse,
            MouseButton.Right => RightMouse,
            MouseButton.Middle => MiddleMouse,
            MouseButton.XButton1 => BackMouse,
            MouseButton.XButton2 => ForwardMouse,
            _ => null,
        };

    public static string? FromVirtualKey(int key) =>
        key switch
        {
            >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)key).ToString(),
            >= 0x60 and <= 0x69 => "Num" + (key - 0x60),
            >= 0x70 and <= 0x7B => "F" + (key - 0x6F),
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x10 or 0xA0 or 0xA1 => "Shift",
            0x11 or 0xA2 or 0xA3 => "Ctrl",
            0x12 or 0xA4 or 0xA5 => "Alt",
            0x14 => "CapsLock",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Insert",
            0x2E => "Delete",
            0x6A => "Num*",
            0x6B => "Num+",
            0x6D => "Num-",
            0x6E => "Num.",
            0x6F => "Num/",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => null,
        };

    public static string? FromLinuxCode(int code) =>
        code switch
        {
            1 => "Esc",
            >= 2 and <= 10 => (code - 1).ToString(CultureInfo.InvariantCulture),
            11 => "0",
            12 => "-",
            13 => "=",
            14 => "Backspace",
            15 => "Tab",
            >= 16 and <= 25 => "QWERTYUIOP"[code - 16].ToString(),
            26 => "[",
            27 => "]",
            28 or 96 => "Enter",
            29 or 97 => "Ctrl",
            >= 30 and <= 38 => "ASDFGHJKL"[code - 30].ToString(),
            39 => ";",
            40 => "'",
            41 => "`",
            42 or 54 => "Shift",
            43 => "\\",
            >= 44 and <= 50 => "ZXCVBNM"[code - 44].ToString(),
            51 => ",",
            52 => ".",
            53 => "/",
            55 => "Num*",
            56 or 100 => "Alt",
            57 => "Space",
            58 => "CapsLock",
            >= 59 and <= 68 => "F" + (code - 58),
            >= 71 and <= 73 => "Num" + (code - 64),
            74 => "Num-",
            >= 75 and <= 77 => "Num" + (code - 71),
            78 => "Num+",
            >= 79 and <= 81 => "Num" + (code - 78),
            82 => "Num0",
            83 => "Num.",
            87 => "F11",
            88 => "F12",
            98 => "Num/",
            102 => "Home",
            103 => "Up",
            104 => "PageUp",
            105 => "Left",
            106 => "Right",
            107 => "End",
            108 => "Down",
            109 => "PageDown",
            110 => "Insert",
            111 => "Delete",
            272 => LeftMouse,
            273 => RightMouse,
            274 => MiddleMouse,
            275 => BackMouse,
            276 => ForwardMouse,
            _ => null,
        };

    public static string? FromMacCode(int code) =>
        code switch
        {
            0 => "A",
            1 => "S",
            2 => "D",
            3 => "F",
            4 => "H",
            5 => "G",
            6 => "Z",
            7 => "X",
            8 => "C",
            9 => "V",
            11 => "B",
            12 => "Q",
            13 => "W",
            14 => "E",
            15 => "R",
            16 => "Y",
            17 => "T",
            18 => "1",
            19 => "2",
            20 => "3",
            21 => "4",
            22 => "6",
            23 => "5",
            24 => "=",
            25 => "9",
            26 => "7",
            27 => "-",
            28 => "8",
            29 => "0",
            30 => "]",
            31 => "O",
            32 => "U",
            33 => "[",
            34 => "I",
            35 => "P",
            36 or 76 => "Enter",
            37 => "L",
            38 => "J",
            39 => "'",
            40 => "K",
            41 => ";",
            42 => "\\",
            43 => ",",
            44 => "/",
            45 => "N",
            46 => "M",
            47 => ".",
            48 => "Tab",
            49 => "Space",
            50 => "`",
            51 => "Backspace",
            53 => "Esc",
            56 or 60 => "Shift",
            57 => "CapsLock",
            58 or 61 => "Alt",
            59 or 62 => "Ctrl",
            65 => "Num.",
            67 => "Num*",
            69 => "Num+",
            75 => "Num/",
            78 => "Num-",
            >= 82 and <= 89 => "Num" + (code - 82),
            91 => "Num8",
            92 => "Num9",
            96 => "F5",
            97 => "F6",
            98 => "F7",
            99 => "F3",
            100 => "F8",
            101 => "F9",
            103 => "F11",
            109 => "F10",
            111 => "F12",
            114 => "Insert",
            115 => "Home",
            116 => "PageUp",
            117 => "Delete",
            118 => "F4",
            119 => "End",
            120 => "F2",
            121 => "PageDown",
            122 => "F1",
            123 => "Left",
            124 => "Right",
            125 => "Down",
            126 => "Up",
            _ => null,
        };
}
