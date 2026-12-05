using Mz1500.Core.Io;
using Mz1500.Core.State;

namespace Mz1500.Core.Memory;

/// <summary>
/// MZ-1R12 32 KB battery-backed CMOS RAM expansion board:
/// - Port F8h read: resets the 15-bit address counter and returns 00h when installed.
/// - Port F8h write: latches the upper 7 bits (A14..A8) of the address counter.
/// - Port F9h read: reads the byte at the current address and increments (mod 32 KB).
/// - Port F9h write: latches the lower 8 bits (A7..A0) of the address counter.
/// - Port FAh write: writes a byte at the current address and increments (mod 32 KB).
/// </summary>
public sealed class CmosRamBoard : IIoPortDevice
{
    public const int Capacity = 0x8000;
    public const byte EmptyFill = 0xFF;
    private const int AddressMask = Capacity - 1;

    private readonly byte[] memory = new byte[Capacity];
    private ushort addressCounter;

    /// <summary>Creates an unprogrammed MZ-1R12 CMOS RAM board (all bytes initialized to <see cref="EmptyFill"/>).</summary>
    public CmosRamBoard()
    {
        // Uninitialized MZ-1R12 SRAM must be FFh (not 00h); official EXT.ROM validates
        // bootability via a zero-based popcount checksum where 00h falsely passes and jumps to 0000h.
        Array.Fill(memory, EmptyFill);
    }

    /// <summary>When false, ports F8h-FAh behave as unpopulated open bus (FFh).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Direct access to the 32 KB CMOS SRAM contents.</summary>
    public byte[] Memory => memory;

    /// <summary>Current 15-bit auto-incrementing CMOS address counter.</summary>
    public ushort AddressCounter => addressCounter;

    /// <summary>Resets only the address counter (CMOS data persists across reset).</summary>
    public void ResetAddress() => addressCounter = 0;

    /// <summary>Clears all 32 KB of CMOS memory to <see cref="EmptyFill"/> and resets the address counter.</summary>
    public void Clear()
    {
        Array.Fill(memory, EmptyFill);
        addressCounter = 0;
    }

    /// <summary>Loads an existing CMOS image into memory (padded with <see cref="EmptyFill"/> / truncated to 32 KB).</summary>
    public void LoadBytes(ReadOnlySpan<byte> data)
    {
        Array.Fill(memory, EmptyFill);
        var count = Math.Min(data.Length, memory.Length);
        data[..count].CopyTo(memory);
        addressCounter = 0;
    }

    public bool HandlesPort(int address) => Enabled && address is 0xF8 or 0xF9 or 0xFA;

    public byte ReadPort(int address)
    {
        if (!Enabled)
        {
            return 0xFF;
        }

        switch (address)
        {
            case 0xF8:
                addressCounter = 0;
                return 0x00;

            case 0xF9:
            {
                var value = memory[addressCounter];
                addressCounter = (ushort)((addressCounter + 1) & AddressMask);
                return value;
            }

            default:
                return 0xFF;
        }
    }

    public void WritePort(int address, byte value)
    {
        if (!Enabled)
        {
            return;
        }

        switch (address)
        {
            case 0xF8:
                addressCounter = (ushort)((addressCounter & 0x00FF) | ((value & 0x7F) << 8));
                break;

            case 0xF9:
                addressCounter = (ushort)((addressCounter & 0x7F00) | value);
                break;

            case 0xFA:
                memory[addressCounter] = value;
                addressCounter = (ushort)((addressCounter + 1) & AddressMask);
                break;
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(Enabled);
        writer.Write(addressCounter);
        writer.Write(memory);
    }

    internal void LoadState(BinaryReader reader)
    {
        Enabled = reader.ReadBoolean();
        addressCounter = reader.ReadUInt16();
        reader.ReadExactly(memory);
    }
}
