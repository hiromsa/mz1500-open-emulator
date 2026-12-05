using Mz1500.Core.Io;
using Mz1500.Core.Memory;
using Mz1500.Core.State;

namespace Mz1500.Core.Video;

/// <summary>
/// State of the MZ-1500 text/PCG screen: the priority register (I/O port F0h)
/// and the 8 entry color palette (I/O port F1h).
/// </summary>
public sealed class TextScreen(Mz1500Memory memory) : IIoPortDevice
{
    /// <summary>RGB values of the 8 display colors, indexed by color number
    /// (0=black, 1=blue, 2=red, 3=magenta, 4=green, 5=cyan, 6=yellow, 7=white).</summary>
    public static readonly int[] RgbColors =
    {
        0x000000, 0x0000FF, 0xFF0000, 0xFF00FF, 0x00FF00, 0x00FFFF, 0xFFFF00, 0xFFFFFF,
    };

    private readonly byte[] palette = [0, 1, 2, 3, 4, 5, 6, 7];

    /// <summary>Priority register written to port F0h. Bit 0: show PCG, bit 1: PCG in front of text.</summary>
    public byte Priority { get; private set; }

    /// <summary>Current palette: maps the color number (index) to the displayed color (value).</summary>
    public byte[] Palette => palette;

    /// <summary>True when PCG characters are displayed (priority bit 0 set).</summary>
    public bool PcgVisible => (Priority & 1) != 0;

    /// <summary>True when PCG has priority over the foreground text (priority bit 1 set).</summary>
    public bool PcgInFront => (Priority & 2) != 0;

    public bool HandlesPort(int address) => address is 0xF0 or 0xF1;

    /// <summary>Restores the default state (PCG hidden, identity palette).</summary>
    public void Reset()
    {
        Priority = 0;
        for (var i = 0; i < palette.Length; i++)
        {
            palette[i] = (byte)i;
        }
    }

    public byte ReadPort(int address) => 0xFF; // F0h/F1h are write-only

    public void WritePort(int address, byte value)
    {
        switch (address)
        {
            case 0xF0:
                Priority = value;
                break;
            case 0xF1:
                palette[(value >> 4) & 7] = (byte)(value & 7);
                break;
        }
    }

    /// <summary>Reads the character code of a text cell (offset 0-999 within the text VRAM).</summary>
    public byte GetCharacterCode(int cellIndex) => memory.Vram[cellIndex];

    /// <summary>Reads the PCG character code of a text cell (D400h-D7FFh area).</summary>
    public byte GetPcgCode(int cellIndex) => memory.Vram[0x400 + cellIndex];

    /// <summary>Reads the color attribute of a text cell (D800h-DBFFh area).</summary>
    public byte GetColorAttribute(int cellIndex) => memory.Vram[0x800 + cellIndex];

    /// <summary>Reads the PCG attribute of a text cell (DC00h-DFFFh area).</summary>
    public byte GetPcgAttribute(int cellIndex) => memory.Vram[0xC00 + cellIndex];

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(Priority);
        writer.Write(palette);
    }

    internal void LoadState(BinaryReader reader)
    {
        Priority = reader.ReadByte();
        reader.ReadExactly(palette);
    }
}
