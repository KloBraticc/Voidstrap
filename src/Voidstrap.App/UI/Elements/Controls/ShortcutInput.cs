using System.Windows.Input;

namespace Voidstrap.UI.Elements.Controls;

internal static class ShortcutInput
{
    private const int MaximumModifiers = 2;

    public static Key KeyOf(KeyEventArgs e) =>
        e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };

    public static bool IsModifier(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    public static OverlayShortcut Combine(Key key)
    {
        ModifierKeys held = Keyboard.Modifiers;
        uint modifiers = 0;
        if (held.HasFlag(ModifierKeys.Control))
            modifiers |= OverlayShortcut.Control;
        if (held.HasFlag(ModifierKeys.Alt))
            modifiers |= OverlayShortcut.Alt;
        if (held.HasFlag(ModifierKeys.Shift))
            modifiers |= OverlayShortcut.Shift;
        if (held.HasFlag(ModifierKeys.Windows))
            modifiers |= OverlayShortcut.Windows;
        return new OverlayShortcut { Modifiers = modifiers, Key = (uint)KeyInterop.VirtualKeyFromKey(key) };
    }

    public static string? Problem(OverlayShortcut shortcut) =>
        System.Numerics.BitOperations.PopCount(shortcut.Modifiers) > MaximumModifiers ? Strings.Ui_Keybindings_MaxKeysHint
        : !shortcut.IsSet ? Strings.Ui_Keybindings_ModifierHint
        : null;
}
