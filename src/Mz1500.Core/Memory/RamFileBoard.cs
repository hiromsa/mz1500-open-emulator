using Mz1500.Core.Io;
using Mz1500.Core.State;

namespace Mz1500.Core.Memory;

/// <summary>
/// MZ-1R18 64 KB RAM file expansion board (ports EAh data read/write with
/// auto-increment, EBh write sets the 16-bit address counter using B as the
/// high byte and data as the low byte).
/// </summary>
public sealed class RamFileBoard(Func<byte> getHighAddressByte) : IIoPortDevice
{
    public const int Capacity = 0x10000;

    private readonly byte[] memory = new byte[Capacity];
    private ushort addressCounter;

    /// <summary>When false, ports EAh-EBh behave as unpopulated open bus (FFh).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Direct access to the 64 KB SRAM contents.</summary>
    public byte[] Memory => memory;

    /// <summary>Current 16-bit auto-incrementing SRAM address counter.</summary>
    public ushort AddressCounter => addressCounter;

    /// <summary>Resets only the address counter (SRAM content persists across reset).</summary>
    public void ResetAddress() => addressCounter = 0;

    /// <summary>Clears all 64 KB of SRAM and resets the address counter.</summary>
    public void Clear()
    {
        Array.Clear(memory, 0, memory.Length);
        addressCounter = 0;
    }

    public bool HandlesPort(int address) => Enabled && address is 0xEA or 0xEB;

    public byte ReadPort(int address) =>
        Enabled && address == 0xEA ? memory[addressCounter++] : (byte)0xFF;

    public void WritePort(int address, byte value)
    {
        if (!Enabled)
        {
            return;
        }

        if (address == 0xEB)
        {
            addressCounter = (ushort)((getHighAddressByte() << 8) | value);
        }
        else if (address == 0xEA)
        {
            memory[addressCounter++] = value;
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
