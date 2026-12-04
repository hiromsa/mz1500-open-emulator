using Avalonia.Input;

namespace Mz1500.Gui;

/// <summary>
/// Translates Avalonia key events to the Windows virtual key codes used by
/// the keyboard matrix (<see cref="Mz1500.Core.Input.KeyboardMatrix"/>).
/// Letters and digits share their values between both enums; named keys and
/// the OEM punctuation keys are mapped explicitly.
/// </summary>
public static class KeyMap
{
    private static readonly Dictionary<Key, int> SpecialKeys = new()
    {
        [Key.Enter] = 0x0D,
        [Key.Return] = 0x0D,
        [Key.Back] = 0x08,
        [Key.Tab] = 0x09,
        [Key.Space] = 0x20,
        [Key.LeftShift] = 0x10,
        [Key.RightShift] = 0x10,
        [Key.LeftCtrl] = 0x11,
        [Key.RightCtrl] = 0x11,
        [Key.Left] = 0x25,
        [Key.Up] = 0x26,
        [Key.Right] = 0x27,
        [Key.Down] = 0x28,
        [Key.Insert] = 0x2D,
        [Key.Delete] = 0x2E,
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
        [Key.F9] = 0x78,
    };

    /// <summary>
    /// Returns the virtual key code of a key down/up event, or null when the
    /// key has no MZ-1500 matrix position.
    /// </summary>
    public static int? ToVirtualKey(Key key, string? keySymbol)
    {
        if (SpecialKeys.TryGetValue(key, out var virtualKey))
        {
            return virtualKey;
        }

        // letters and digits: the Avalonia Key values are NOT the Windows VK
        // codes (Key.F == 0x31, Key.A == 0x2C...), shift them into the ASCII
        // range that the VK codes of letters and digits use
        if (key is >= Key.A and <= Key.Z)
        {
            return (int)key - (int)Key.A + 'A';
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return (int)key - (int)Key.D0 + '0';
        }

        // numpad digits behave as their main row equivalents
        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            return (int)key - (int)Key.NumPad0 + '0';
        }

        // fall back to the produced character for shifted punctuation
        if (keySymbol?.Length == 1)
        {
            return keySymbol[0] switch
            {
                ',' => 0xBC,
                '.' => 0xBE,
                '-' or '=' or '+' => 0xBD,
                '/' or '?' => 0xBF,
                ';' => 0xBA,
                '\'' or '^' => 0xDE,
                '[' or '{' => 0xDB,
                ']' or '}' => 0xDD,
                '\\' or '|' or '`' => 0xDC,
                ':' => 0xBA,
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
