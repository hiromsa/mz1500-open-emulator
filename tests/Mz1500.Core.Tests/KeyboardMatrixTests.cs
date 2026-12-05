using Mz1500.Core.Input;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the keyboard matrix scanning.
/// </summary>
public class KeyboardMatrixTests
{
    private readonly KeyboardMatrix keyboard = new();

    [Fact]
    public void NoKeyPressed_ReturnsFF()
    {
        keyboard.Reset();

        Assert.Equal(0xFF, keyboard.GetPortBData());
    }

    [Fact]
    public void PressedKey_PullsItsRowLow_WhenItsColumnIsSelected()
    {
        keyboard.Reset();

        // Column 0 contains { 0x0D, 0xBA, 0xBB, 0x00, 0x09, 0x78, 0x21, 0x22 }:
        // row 6 (0x21 = left shift) etc. Press 'x' (0x78) which is row 5.
        keyboard.SetKey(0x78, true);
        keyboard.SetColumn(0);

        Assert.Equal(0xFF & ~(1 << 5), keyboard.GetPortBData());
    }

    [Fact]
    public void PressedKey_IsInvisible_WhenAnotherColumnIsSelected()
    {
        keyboard.Reset();

        keyboard.SetKey(0x78, true);
        keyboard.SetColumn(1);

        Assert.Equal(0xFF, keyboard.GetPortBData());
    }

    [Fact]
    public void ColumnAbove9_ReturnsFF()
    {
        keyboard.Reset();
        keyboard.SetColumn(10);

        Assert.Equal(0xFF, keyboard.GetPortBData());
    }

    [Fact]
    public void ColumnIsMaskedToLower4Bits()
    {
        keyboard.Reset();
        keyboard.SetKey(0x31, true); // '1' is in column 5, row 7

        keyboard.SetColumn(0x05 | 0x10); // upper bits must be ignored

        Assert.Equal(0xFF & ~(1 << 7), keyboard.GetPortBData());
    }

    [Fact]
    public void SoftwareKeyboardLayer_CombinesWithPhysicalAndGamepadWithoutCancelling()
    {
        keyboard.Reset();
        keyboard.SetKey(0x20, true);
        keyboard.SetSoftwareKey(0x20, true);
        Assert.True(keyboard.IsKeyPressed(0x20));

        // Releasing software Space keeps physical Space active (col 6, row 4).
        keyboard.SetSoftwareKey(0x20, false);
        keyboard.SetColumn(6);
        Assert.Equal(0xFF & ~(1 << 4), keyboard.GetPortBData());
        Assert.True(keyboard.IsKeyPressed(0x20));

        // Software key alone activates the bit; ClearSoftwareKeys releases it.
        keyboard.SetKey(0x20, false);
        keyboard.SetSoftwareKey(0x20, true);
        Assert.Equal(0xFF & ~(1 << 4), keyboard.GetPortBData());

        keyboard.ClearSoftwareKeys();
        Assert.Equal(0xFF, keyboard.GetPortBData());
        Assert.False(keyboard.IsKeyPressed(0x20));
    }
}
