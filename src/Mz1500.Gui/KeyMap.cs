using Avalonia.Input;
using Mz1500.Core.Input;

namespace Mz1500.Gui;

/// <summary>Shift modifier handling when translating a host key press to the MZ-1500 matrix.</summary>
public enum ShiftOverride
{
    /// <summary>Follow the physical host Shift key state.</summary>
    Preserve,

    /// <summary>Suppress MZ-1500 SHIFT even while the host Shift key is held (e.g. JIS Shift+- for '=').</summary>
    ForceReleased,

    /// <summary>Assert MZ-1500 SHIFT even if the host Shift key is not held (e.g. US unshifted apostrophe).</summary>
    ForcePressed,
}

/// <summary>Resolved MZ-1500 matrix virtual key and required SHIFT override for a host key event.</summary>
public readonly record struct ResolvedHostKey(int VirtualKeyCode, ShiftOverride ShiftOverride = ShiftOverride.Preserve);

/// <summary>Describes one configurable MZ-1500 special key and its Help documentation.</summary>
public sealed record MzSpecialKeyDescriptor(
    int VirtualKeyCode,
    string KeyLabel,
    string HelpDescription,
    string DefaultDisplay,
    Key[] DefaultKeys,
    PhysicalKey[] DefaultPhysicalKeys);

/// <summary>
/// Translates Avalonia key events to the MZ-1500 keyboard matrix (<see cref="KeyboardMatrix"/>),
/// combining intuitive BASIC symbol entry with customizable per-special-key bindings.
/// </summary>
public static class KeyMap
{
    /// <summary>All MZ-1500 special keys that can be individually viewed and remapped.</summary>
    public static IReadOnlyList<MzSpecialKeyDescriptor> SpecialKeysCatalog { get; } =
    [
        new(
            0x21,
            "GRAPH",
            "グラフィック・漢字入力モード切替（英数で解除）",
            "無変換 / PageUp",
            [Key.ImeNonConvert, Key.PageUp],
            [PhysicalKey.NonConvert, PhysicalKey.PageUp]),
        new(
            0x22,
            "カナ",
            "カタカナ切替（Ctrl併用でひらがな、英数で解除）",
            "変換・カナ / PageDown",
            [Key.ImeConvert, Key.KanaMode, Key.PageDown],
            [PhysicalKey.Convert, PhysicalKey.KanaMode, PhysicalKey.PageDown]),
        new(
            0x09,
            "英数",
            "ノーマル（英数）入力モードへ戻す",
            "Tab",
            [Key.Tab],
            [PhysicalKey.Tab]),
        new(
            0x08,
            "BREAK",
            "BS動作 / Shift併用（Shift+BREAK）で実行中断",
            "Pause / Backspace",
            [Key.Pause, Key.Back],
            [PhysicalKey.Pause, PhysicalKey.Backspace]),
        new(
            0x2D,
            "INST",
            "1文字挿入 / Shift併用で画面クリア（CLR）",
            "Insert",
            [Key.Insert],
            [PhysicalKey.Insert]),
        new(
            0x2E,
            "DEL",
            "1文字削除 / Shift併用でカーソル原点移動（HOME）",
            "Delete",
            [Key.Delete],
            [PhysicalKey.Delete]),
        new(
            0x78,
            "=",
            "右上の独立「=」キー（通常「=」文字入力でも動作）",
            "F9",
            [Key.F9],
            [PhysicalKey.F9]),
        new(
            0xE2,
            "? / →",
            "右下の独立「?」キー（Shift併用で「→」、通常「?」でも動作）",
            "\\ (ろ)",
            [Key.OemBackslash],
            [PhysicalKey.IntlRo]),
    ];

    private static readonly Dictionary<Key, int> StandardKeys = new()
    {
        [Key.Enter] = 0x0D,
        [Key.Return] = 0x0D,
        [Key.Space] = 0x20,
        [Key.LeftShift] = 0x10,
        [Key.RightShift] = 0x10,
        [Key.LeftCtrl] = 0x11,
        [Key.RightCtrl] = 0x11,
        [Key.Left] = 0x25,
        [Key.Up] = 0x26,
        [Key.Right] = 0x27,
        [Key.Down] = 0x28,
        [Key.OemComma] = 0xBC,
        [Key.OemPeriod] = 0xBE,
        [Key.OemMinus] = 0xBD,
        [Key.OemPlus] = 0xBB,
        [Key.OemQuestion] = 0xBF,
        [Key.OemSemicolon] = 0xBA,
        [Key.OemQuotes] = 0xDE,
        [Key.OemOpenBrackets] = 0xDB,
        [Key.OemCloseBrackets] = 0xDD,
        [Key.OemPipe] = 0xDC,
        [Key.OemTilde] = 0xC0,
        [Key.F1] = 0x70,
        [Key.F2] = 0x71,
        [Key.F3] = 0x72,
        [Key.F4] = 0x73,
        [Key.F5] = 0x74,
    };

    private static readonly Dictionary<PhysicalKey, int> StandardPhysicalKeys = new()
    {
        [PhysicalKey.Enter] = 0x0D,
        [PhysicalKey.NumPadEnter] = 0x0D,
        [PhysicalKey.Space] = 0x20,
        [PhysicalKey.ShiftLeft] = 0x10,
        [PhysicalKey.ShiftRight] = 0x10,
        [PhysicalKey.ControlLeft] = 0x11,
        [PhysicalKey.ControlRight] = 0x11,
        [PhysicalKey.ArrowLeft] = 0x25,
        [PhysicalKey.ArrowUp] = 0x26,
        [PhysicalKey.ArrowRight] = 0x27,
        [PhysicalKey.ArrowDown] = 0x28,
        [PhysicalKey.F1] = 0x70,
        [PhysicalKey.F2] = 0x71,
        [PhysicalKey.F3] = 0x72,
        [PhysicalKey.F4] = 0x73,
        [PhysicalKey.F5] = 0x74,
    };

    /// <summary>
    /// Resolves a host key event using any custom per-special-key bindings and symbolic BASIC entry.
    /// </summary>
    public static ResolvedHostKey? Resolve(
        IReadOnlyDictionary<int, HostKeyBinding>? specialOverrides,
        Key key,
        PhysicalKey physicalKey,
        string? keySymbol)
    {
        if (key is Key.LeftShift or Key.RightShift
            || physicalKey is PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight)
        {
            return new ResolvedHostKey(0x10);
        }

        if (key is Key.LeftCtrl or Key.RightCtrl
            || physicalKey is PhysicalKey.ControlLeft or PhysicalKey.ControlRight)
        {
            return new ResolvedHostKey(0x11);
        }

        // 1. Custom special-key overrides take highest precedence.
        if (specialOverrides is not null)
        {
            foreach (var descriptor in SpecialKeysCatalog)
            {
                if (specialOverrides.TryGetValue(descriptor.VirtualKeyCode, out var custom)
                    && MatchesHostBinding(custom, key, physicalKey))
                {
                    return new ResolvedHostKey(descriptor.VirtualKeyCode);
                }
            }
        }

        // 2. Non-overridden special-key defaults (ignored when overridden or claimed).
        foreach (var descriptor in SpecialKeysCatalog)
        {
            if (specialOverrides is not null && specialOverrides.ContainsKey(descriptor.VirtualKeyCode))
            {
                continue;
            }

            if (MatchesDefaultDescriptor(descriptor, key, physicalKey))
            {
                return new ResolvedHostKey(descriptor.VirtualKeyCode);
            }
        }

        // 3. Function & navigation keys (CR, Space, Arrows, F1..F5).
        if (StandardPhysicalKeys.TryGetValue(physicalKey, out var stdPhysVk))
        {
            return new ResolvedHostKey(stdPhysVk);
        }

        if (key is Key.Enter or Key.Return or Key.Space
            or Key.Left or Key.Up or Key.Right or Key.Down
            or Key.F1 or Key.F2 or Key.F3 or Key.F4 or Key.F5
            && StandardKeys.TryGetValue(key, out var stdKeyVk))
        {
            return new ResolvedHostKey(stdKeyVk);
        }

        // 4. Symbolic character translation so PC keycap symbols (=, +, *, ?, etc.)
        // enter MZ-1500 BASIC directly regardless of JIS/US layout differences.
        if (keySymbol is { Length: 1 }
            && keySymbol[0] >= ' '
            && TryMapSymbolicCharacter(keySymbol[0]) is { } symbolic)
        {
            return symbolic;
        }

        // 5. Standard positional fallback (e.g. Ctrl+key combinations without printable KeySymbol).
        if (ToStandardPositionalVirtualKey(key, physicalKey, keySymbol) is { } positionalVk)
        {
            return new ResolvedHostKey(positionalVk);
        }

        return null;
    }

    public static bool MatchesHostBinding(HostKeyBinding binding, Key key, PhysicalKey physicalKey)
    {
        if (Enum.TryParse<PhysicalKey>(binding.PhysicalKeyName, out var boundPhys)
            && boundPhys != PhysicalKey.None
            && physicalKey == boundPhys)
        {
            return true;
        }

        return Enum.TryParse<Key>(binding.KeyName, out var boundKey)
            && boundKey != Key.None
            && key == boundKey
            && key != Key.ImeProcessed;
    }

    private static bool MatchesDefaultDescriptor(MzSpecialKeyDescriptor descriptor, Key key, PhysicalKey physicalKey)
    {
        if (physicalKey != PhysicalKey.None)
        {
            for (var i = 0; i < descriptor.DefaultPhysicalKeys.Length; i++)
            {
                if (descriptor.DefaultPhysicalKeys[i] == physicalKey)
                {
                    return true;
                }
            }
        }

        if (key is not (Key.None or Key.ImeProcessed))
        {
            for (var i = 0; i < descriptor.DefaultKeys.Length; i++)
            {
                if (descriptor.DefaultKeys[i] == key)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static ResolvedHostKey? TryMapSymbolicCharacter(char ch) => ch switch
    {
        >= 'a' and <= 'z' => new ResolvedHostKey(ch - 'a' + 'A'),
        >= 'A' and <= 'Z' => new ResolvedHostKey(ch),
        >= '0' and <= '9' => new ResolvedHostKey(ch, ShiftOverride.ForceReleased),
        ' ' => new ResolvedHostKey(0x20),
        '!' => new ResolvedHostKey('1', ShiftOverride.ForcePressed),
        '"' => new ResolvedHostKey('2', ShiftOverride.ForcePressed),
        '#' => new ResolvedHostKey('3', ShiftOverride.ForcePressed),
        '$' => new ResolvedHostKey('4', ShiftOverride.ForcePressed),
        '%' => new ResolvedHostKey('5', ShiftOverride.ForcePressed),
        '&' => new ResolvedHostKey('6', ShiftOverride.ForcePressed),
        '\'' => new ResolvedHostKey('7', ShiftOverride.ForcePressed),
        '(' => new ResolvedHostKey('8', ShiftOverride.ForcePressed),
        ')' => new ResolvedHostKey('9', ShiftOverride.ForcePressed),
        '=' => new ResolvedHostKey(0x78, ShiftOverride.ForceReleased),
        '+' => new ResolvedHostKey(0xDE, ShiftOverride.ForceReleased),
        '*' => new ResolvedHostKey(0xDC, ShiftOverride.ForceReleased),
        '-' => new ResolvedHostKey(0xBD, ShiftOverride.ForceReleased),
        '¥' => new ResolvedHostKey(0xBD, ShiftOverride.ForcePressed),
        '\\' => new ResolvedHostKey(0xDC, ShiftOverride.ForcePressed),
        '|' => new ResolvedHostKey(0xDC, ShiftOverride.ForcePressed),
        '?' => new ResolvedHostKey(0xE2, ShiftOverride.ForceReleased),
        '_' => new ResolvedHostKey(0xE2, ShiftOverride.ForcePressed),
        '/' => new ResolvedHostKey(0xBF, ShiftOverride.ForceReleased),
        ':' => new ResolvedHostKey(0xBA, ShiftOverride.ForceReleased),
        ';' => new ResolvedHostKey(0xBB, ShiftOverride.ForceReleased),
        '@' => new ResolvedHostKey(0xC0, ShiftOverride.ForceReleased),
        '`' => new ResolvedHostKey(0xC0, ShiftOverride.ForcePressed),
        ',' => new ResolvedHostKey(0xBC, ShiftOverride.ForceReleased),
        '<' => new ResolvedHostKey(0xBC, ShiftOverride.ForcePressed),
        '.' => new ResolvedHostKey(0xBE, ShiftOverride.ForceReleased),
        '>' => new ResolvedHostKey(0xBE, ShiftOverride.ForcePressed),
        '[' => new ResolvedHostKey(0xDB, ShiftOverride.ForceReleased),
        '{' => new ResolvedHostKey(0xDB, ShiftOverride.ForcePressed),
        ']' => new ResolvedHostKey(0xDD, ShiftOverride.ForceReleased),
        '}' => new ResolvedHostKey(0xDD, ShiftOverride.ForcePressed),
        '^' => new ResolvedHostKey(0xDE, ShiftOverride.ForceReleased),
        '~' => new ResolvedHostKey(0xDE, ShiftOverride.ForcePressed),
        _ => null,
    };

    /// <summary>Returns a user-friendly display label for a host key binding.</summary>
    public static string FormatHostKeyBinding(HostKeyBinding? binding, MzSpecialKeyDescriptor descriptor)
    {
        if (binding is null)
        {
            return $"既定: {descriptor.DefaultDisplay}";
        }

        Enum.TryParse<PhysicalKey>(binding.PhysicalKeyName, out var phys);
        Enum.TryParse<Key>(binding.KeyName, out var key);
        if (phys == PhysicalKey.None && key == Key.None)
        {
            return "未割り当て";
        }

        return FormatHostKeyName(key, phys);
    }

    public static string FormatHostKeyName(Key key, PhysicalKey physicalKey) => (physicalKey, key) switch
    {
        (PhysicalKey.NonConvert, _) or (_, Key.ImeNonConvert) => "無変換",
        (PhysicalKey.Convert, _) or (_, Key.ImeConvert) => "変換",
        (PhysicalKey.KanaMode, _) or (_, Key.KanaMode) => "カタカナ/ひらがな",
        (PhysicalKey.IntlRo, _) or (_, Key.OemBackslash) => "\\ (ろ)",
        (PhysicalKey.IntlYen, _) => "¥ / |",
        (PhysicalKey.PageUp, _) or (_, Key.PageUp) => "PageUp",
        (PhysicalKey.PageDown, _) or (_, Key.PageDown) => "PageDown",
        (PhysicalKey.Backspace, _) or (_, Key.Back) => "Backspace",
        (PhysicalKey.Pause, _) or (_, Key.Pause) => "Pause",
        (PhysicalKey.Tab, _) or (_, Key.Tab) => "Tab",
        (PhysicalKey.Insert, _) or (_, Key.Insert) => "Insert",
        (PhysicalKey.Delete, _) or (_, Key.Delete) => "Delete",
        (PhysicalKey.Home, _) or (_, Key.Home) => "Home",
        (PhysicalKey.End, _) or (_, Key.End) => "End",
        (PhysicalKey.AltLeft, _) or (_, Key.LeftAlt) => "左Alt",
        (PhysicalKey.AltRight, _) or (_, Key.RightAlt) => "右Alt",
        _ when physicalKey != PhysicalKey.None && key is Key.None or Key.ImeProcessed => physicalKey.ToString(),
        _ => key.ToString(),
    };

    /// <summary>Positional key lookup kept for backward compatibility and standard Ctrl+key fallback.</summary>
    public static int? ToVirtualKey(Key key, string? keySymbol)
    {
        foreach (var descriptor in SpecialKeysCatalog)
        {
            if (MatchesDefaultDescriptor(descriptor, key, PhysicalKey.None))
            {
                return descriptor.VirtualKeyCode;
            }
        }

        return ToStandardPositionalVirtualKey(key, PhysicalKey.None, keySymbol);
    }

    private static int? ToStandardPositionalVirtualKey(Key key, PhysicalKey physicalKey, string? keySymbol)
    {
        if (StandardPhysicalKeys.TryGetValue(physicalKey, out var physicalVk))
        {
            return physicalVk;
        }

        if (StandardKeys.TryGetValue(key, out var virtualKey))
        {
            return virtualKey;
        }

        if (key is >= Key.A and <= Key.Z)
        {
            return (int)key - (int)Key.A + 'A';
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return (int)key - (int)Key.D0 + '0';
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            return (int)key - (int)Key.NumPad0 + '0';
        }

        if (physicalKey is >= PhysicalKey.A and <= PhysicalKey.Z)
        {
            return 'A' + ((int)physicalKey - (int)PhysicalKey.A);
        }

        if (physicalKey is >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9)
        {
            return '0' + ((int)physicalKey - (int)PhysicalKey.Digit0);
        }

        if (keySymbol?.Length == 1)
        {
            return keySymbol[0] switch
            {
                ',' or '<' => 0xBC,
                '.' or '>' => 0xBE,
                '-' => 0xBD,
                '/' or '?' => 0xBF,
                ';' or ':' => 0xBA,
                '\'' or '^' or '+' => 0xDE,
                '[' or '{' or '(' => 0xDB,
                ']' or '}' or ')' => 0xDD,
                '\\' or '|' or '*' => 0xDC,
                '@' or '`' => 0xC0,
                '=' => 0x78,
                _ => null,
            };
        }

        return null;
    }

    /// <summary>
    /// Maps a character (typed into the quick disk auto key setting) to the
    /// virtual key code of the keyboard matrix, or null when the character
    /// has no matrix position.
    /// </summary>
    public static int? CharToVirtualKey(char character) => character switch
    {
        >= 'a' and <= 'z' => character - 'a' + 'A',
        >= 'A' and <= 'Z' => character,
        >= '0' and <= '9' => character,
        ' ' => 0x20,
        '\r' or '\n' => 0x0D,
        '\t' => 0x09,
        ',' => 0xBC,
        '.' => 0xBE,
        '-' or '=' or '+' => 0xBD,
        '/' or '?' => 0xBF,
        ';' or ':' or '*' => 0xBA,
        '\'' or '^' => 0xDE,
        '[' or '{' => 0xDB,
        ']' or '}' => 0xDD,
        '\\' or '|' or '`' => 0xDC,
        _ => null,
    };
}

/// <summary>
/// Tracks currently depressed host keys so key-up always releases the exact MZ-1500
/// virtual key and restores the physical Shift state even when Shift is released first.
/// </summary>
public sealed class HostKeyboardSession
{
    private readonly Dictionary<int, ResolvedHostKey> activeKeys = [];
    private bool leftShiftDown;
    private bool rightShiftDown;

    public void HandleKeyDown(
        KeyboardMatrix matrix,
        IReadOnlyDictionary<int, HostKeyBinding>? specialOverrides,
        Key key,
        PhysicalKey physicalKey,
        string? keySymbol)
    {
        if (IsShiftKey(key, physicalKey))
        {
            SetPhysicalShift(key, physicalKey, pressed: true);
            SyncShiftKey(matrix);
            return;
        }

        var token = BuildToken(key, physicalKey);
        if (activeKeys.ContainsKey(token))
        {
            return;
        }

        if (KeyMap.Resolve(specialOverrides, key, physicalKey, keySymbol) is not { } resolved)
        {
            return;
        }

        activeKeys[token] = resolved;
        matrix.SetKey(resolved.VirtualKeyCode, true);
        SyncShiftKey(matrix);
    }

    public void HandleKeyUp(
        KeyboardMatrix matrix,
        Key key,
        PhysicalKey physicalKey)
    {
        if (IsShiftKey(key, physicalKey))
        {
            SetPhysicalShift(key, physicalKey, pressed: false);
            SyncShiftKey(matrix);
            return;
        }

        var token = BuildToken(key, physicalKey);
        if (!activeKeys.Remove(token, out var released))
        {
            return;
        }

        if (!IsVirtualKeyStillActive(released.VirtualKeyCode))
        {
            matrix.SetKey(released.VirtualKeyCode, false);
        }

        SyncShiftKey(matrix);
    }

    public void ClearAll(KeyboardMatrix matrix)
    {
        foreach (var entry in activeKeys.Values)
        {
            matrix.SetKey(entry.VirtualKeyCode, false);
        }

        activeKeys.Clear();
        leftShiftDown = false;
        rightShiftDown = false;
        matrix.SetKey(0x10, false);
    }

    private bool IsVirtualKeyStillActive(int virtualKeyCode)
    {
        foreach (var entry in activeKeys.Values)
        {
            if (entry.VirtualKeyCode == virtualKeyCode)
            {
                return true;
            }
        }

        return false;
    }

    private void SyncShiftKey(KeyboardMatrix matrix)
    {
        var forceOn = false;
        var forceOff = false;
        foreach (var entry in activeKeys.Values)
        {
            if (entry.ShiftOverride == ShiftOverride.ForcePressed)
            {
                forceOn = true;
            }
            else if (entry.ShiftOverride == ShiftOverride.ForceReleased)
            {
                forceOff = true;
            }
        }

        var effectiveShift = forceOn || (!forceOff && (leftShiftDown || rightShiftDown));
        matrix.SetKey(0x10, effectiveShift);
    }

    private void SetPhysicalShift(Key key, PhysicalKey physicalKey, bool pressed)
    {
        if (key == Key.RightShift || physicalKey == PhysicalKey.ShiftRight)
        {
            rightShiftDown = pressed;
        }
        else
        {
            leftShiftDown = pressed;
        }
    }

    private static bool IsShiftKey(Key key, PhysicalKey physicalKey) =>
        key is Key.LeftShift or Key.RightShift
        || physicalKey is PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight;

    private static int BuildToken(Key key, PhysicalKey physicalKey) =>
        physicalKey != PhysicalKey.None
            ? (int)physicalKey
            : ((int)key | 0x40000000);
}
