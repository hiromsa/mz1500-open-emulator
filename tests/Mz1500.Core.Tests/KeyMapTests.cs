using Avalonia.Input;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the GUI key translation. The Avalonia Key enum values are NOT
/// the Windows virtual key codes (Key.F == 0x31, which is VK '1'!), so
/// KeyMap must shift letters/digits into the ASCII range used by the VK
/// codes of the keyboard matrix.
/// </summary>
public class KeyMapTests
{
    [Fact]
    public void FghKeys_MapToThemselvesNotDigits()
    {
        // regression: F/G/H used to be sent as VK '1'/'2'/'3'
        Assert.Equal(0x46, Mz1500.Gui.KeyMap.ToVirtualKey(Key.F, null));
        Assert.Equal(0x47, Mz1500.Gui.KeyMap.ToVirtualKey(Key.G, null));
        Assert.Equal(0x48, Mz1500.Gui.KeyMap.ToVirtualKey(Key.H, null));
    }

    [Fact]
    public void Letters_ReturnAsciiVirtualKeyCodes()
    {
        for (var c = 'A'; c <= 'Z'; c++)
        {
            var key = Enum.Parse<Key>(c.ToString());
            Assert.Equal(c, Mz1500.Gui.KeyMap.ToVirtualKey(key, null));
        }
    }

    [Fact]
    public void Digits_ReturnAsciiVirtualKeyCodes()
    {
        for (var c = '0'; c <= '9'; c++)
        {
            var key = Enum.Parse<Key>("D" + c);
            Assert.Equal(c, Mz1500.Gui.KeyMap.ToVirtualKey(key, null));
        }
    }

    [Fact]
    public void NumpadDigits_MapToMainRowDigits()
    {
        Assert.Equal(0x30, Mz1500.Gui.KeyMap.ToVirtualKey(Key.NumPad0, null));
        Assert.Equal(0x35, Mz1500.Gui.KeyMap.ToVirtualKey(Key.NumPad5, null));
        Assert.Equal(0x39, Mz1500.Gui.KeyMap.ToVirtualKey(Key.NumPad9, null));
    }

    [Fact]
    public void NamedKeys_ReturnWindowsVirtualKeyCodes()
    {
        Assert.Equal(0x0D, Mz1500.Gui.KeyMap.ToVirtualKey(Key.Enter, null));
        Assert.Equal(0x20, Mz1500.Gui.KeyMap.ToVirtualKey(Key.Space, null));
        Assert.Equal(0x10, Mz1500.Gui.KeyMap.ToVirtualKey(Key.LeftShift, null));
        Assert.Equal(0x11, Mz1500.Gui.KeyMap.ToVirtualKey(Key.RightCtrl, null));
        Assert.Equal(0x25, Mz1500.Gui.KeyMap.ToVirtualKey(Key.Left, null));
        Assert.Equal(0xBA, Mz1500.Gui.KeyMap.ToVirtualKey(Key.OemSemicolon, null));
    }

    [Fact]
    public void ShiftedPunctuation_FallsBackToKeySymbol()
    {
        Assert.Equal(0xBF, Mz1500.Gui.KeyMap.ToVirtualKey(Key.OemQuestion, "?"));
        Assert.Equal(0xDB, Mz1500.Gui.KeyMap.ToVirtualKey(Key.OemOpenBrackets, "{"));
    }

    [Fact]
    public void CharToVirtualKey_MapsLettersDigitsAndNamedKeys()
    {
        Assert.Equal(0x51, Mz1500.Gui.KeyMap.CharToVirtualKey('q'));
        Assert.Equal(0x51, Mz1500.Gui.KeyMap.CharToVirtualKey('Q'));
        Assert.Equal(0x30, Mz1500.Gui.KeyMap.CharToVirtualKey('0'));
        Assert.Equal(0x20, Mz1500.Gui.KeyMap.CharToVirtualKey(' '));
        Assert.Equal(0x0D, Mz1500.Gui.KeyMap.CharToVirtualKey('\r'));
        Assert.Equal(0x0D, Mz1500.Gui.KeyMap.CharToVirtualKey('\n'));
        Assert.Equal(0x09, Mz1500.Gui.KeyMap.CharToVirtualKey('\t'));
        Assert.Equal(0xBC, Mz1500.Gui.KeyMap.CharToVirtualKey(','));
        Assert.Null(Mz1500.Gui.KeyMap.CharToVirtualKey('あ'));
    }

    [Fact]
    public void ScalePresetGestures_ParseToDigitKeysNotControlKeys()
    {
        for (var i = 1; i <= 8; i++)
        {
            var gesture = KeyGesture.Parse($"Ctrl+D{i}");
            var expectedKey = Enum.Parse<Key>($"D{i}");
            Assert.Equal(KeyModifiers.Control, gesture.KeyModifiers);
            Assert.Equal(expectedKey, gesture.Key);
        }
    }
}
