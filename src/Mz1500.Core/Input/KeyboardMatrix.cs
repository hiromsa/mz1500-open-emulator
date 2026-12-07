namespace Mz1500.Core.Input;

/// <summary>
/// The 10 columns x 8 rows keyboard matrix of the MZ-1500, read through the
/// 8255 PPI (port A selects the column, port B returns the row data).
/// Key codes follow the Windows virtual key codes, as in the reference implementation.
/// </summary>
public sealed class KeyboardMatrix
{
    /// <summary>Virtual key code table: [column, row within the port B byte].</summary>
    private static readonly int[,] KeyMap =
    {
        { 0x0D, 0xBA, 0xBB, 0x00, 0x09, 0x78, 0x21, 0x22 },
        { 0x00, 0x00, 0x00, 0xDD, 0xDB, 0xC0, 0x5A, 0x59 },
        { 0x58, 0x57, 0x56, 0x55, 0x54, 0x53, 0x52, 0x51 },
        { 0x50, 0x4F, 0x4E, 0x4D, 0x4C, 0x4B, 0x4A, 0x49 },
        { 0x48, 0x47, 0x46, 0x45, 0x44, 0x43, 0x42, 0x41 },
        { 0x38, 0x37, 0x36, 0x35, 0x34, 0x33, 0x32, 0x31 },
        { 0xBE, 0xBC, 0x39, 0x30, 0x20, 0xBD, 0xDE, 0xDC },
        { 0xBF, 0xE2, 0x25, 0x27, 0x28, 0x26, 0x2E, 0x2D },
        { 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x11, 0x08 },
        { 0x00, 0x00, 0x00, 0x74, 0x73, 0x72, 0x71, 0x70 },
    };

    private readonly bool[] keyState = new bool[256];
    private readonly bool[] gamepadState = new bool[256];
    private readonly bool[] softwareKeyState = new bool[256];
    private int column;

    /// <summary>Selects the scan column (lower 4 bits written to 8255 port A).</summary>
    public void SetColumn(int column) => this.column = column & 0x0F;

    /// <summary>Sets the pressed state of a key given its virtual key code.</summary>
    public void SetKey(int virtualKeyCode, bool pressed) => keyState[virtualKeyCode & 0xFF] = pressed;

    /// <summary>Sets the pressed state of a key from the on-screen software keyboard.</summary>
    public void SetSoftwareKey(int virtualKeyCode, bool pressed) => softwareKeyState[virtualKeyCode & 0xFF] = pressed;

    /// <summary>Releases all keys currently held by the software keyboard layer.</summary>
    public void ClearSoftwareKeys() => Array.Clear(softwareKeyState, 0, softwareKeyState.Length);

    /// <summary>Returns true if the virtual key is pressed by any input source.</summary>
    public bool IsKeyPressed(int virtualKeyCode)
    {
        var vk = virtualKeyCode & 0xFF;
        return keyState[vk] || gamepadState[vk] || softwareKeyState[vk];
    }

    /// <summary>Returns true if the virtual key is pressed by physical keyboard or game controller.</summary>
    public bool IsHardwareOrGamepadKeyPressed(int virtualKeyCode)
    {
        var vk = virtualKeyCode & 0xFF;
        return keyState[vk] || gamepadState[vk];
    }

    /// <summary>Returns true if the virtual key is pressed on the physical keyboard layer.</summary>
    public bool IsPhysicalKeyPressed(int virtualKeyCode) => keyState[virtualKeyCode & 0xFF];

    /// <summary>
    /// Replaces the set of virtual keys currently held by a mapped game controller.
    /// Kept separate from <see cref="SetKey"/> so physical keyboard and controller
    /// presses on the same MZ-1500 key combine cleanly without cancelling each other.
    /// </summary>
    public void ApplyGamepadKeys(ReadOnlySpan<int> pressedVirtualKeys)
    {
        Array.Clear(gamepadState, 0, gamepadState.Length);
        foreach (var virtualKeyCode in pressedVirtualKeys)
        {
            if ((uint)virtualKeyCode < gamepadState.Length)
            {
                gamepadState[virtualKeyCode] = true;
            }
        }
    }

    /// <summary>Releases all keys currently held by the game controller layer.</summary>
    public void ClearGamepadKeys() => Array.Clear(gamepadState, 0, gamepadState.Length);

    /// <summary>Clears the pressed state of all keys.</summary>
    public void Reset()
    {
        Array.Clear(keyState, 0, keyState.Length);
        Array.Clear(gamepadState, 0, gamepadState.Length);
        Array.Clear(softwareKeyState, 0, softwareKeyState.Length);
        column = 0;
    }

    /// <summary>
    /// Returns the row data read through 8255 port B for the selected column:
    /// a pressed key pulls its bit low, FFh when no key is pressed.
    /// </summary>
    public byte GetPortBData()
    {
        var data = 0xFF;
        if (column < KeyMap.GetLength(0))
        {
            for (var row = 0; row < 8; row++)
            {
                var vk = KeyMap[column, row] & 0xFF;
                if (keyState[vk] || gamepadState[vk] || softwareKeyState[vk])
                {
                    data &= ~(1 << row);
                }
            }
        }

        return (byte)data;
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(column);
        for (var i = 0; i < keyState.Length; i++)
        {
            writer.Write(keyState[i]);
        }
    }

    internal void LoadState(BinaryReader reader)
    {
        Array.Clear(gamepadState, 0, gamepadState.Length);
        Array.Clear(softwareKeyState, 0, softwareKeyState.Length);
        column = reader.ReadInt32();
        for (var i = 0; i < keyState.Length; i++)
        {
            keyState[i] = reader.ReadBoolean();
        }
    }
}
