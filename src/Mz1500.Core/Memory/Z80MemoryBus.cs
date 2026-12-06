using Konamiman.Z80dotNet;
using Mz1500.Core.Io;

namespace Mz1500.Core.Memory;

/// <summary>
/// Adapter that connects the Z80 CPU (Z80dotNet) to the MZ-1500 memory system.
/// Dispatches accesses to the memory mapped I/O area (E000h-E00Fh) while the
/// VRAM/I/O bank is mapped, and forwards everything else to <see cref="Mz1500Memory"/>.
/// </summary>
public sealed class Z80MemoryBus(Mz1500Memory memory, params IMemoryMappedDevice[] mmioDevices) : IMemory
{
    private const int MmioBaseAddress = 0xE000;
    private const int MmioLastAddress = 0xE00F;

    private readonly IMemoryMappedDevice[] mmioDevices = mmioDevices;

    /// <summary>
    /// Invoked on every CPU memory access (address masked to 16 bits) so the
    /// video memory bus arbitration can charge CPU wait states.
    /// </summary>
    public Action<int>? MemoryAccessHook { get; set; }

    /// <summary>Optional debug watch hook receiving (address, isWrite, writtenValue).</summary>
    public Action<int, bool, byte>? DebugAccessHook { get; set; }

    public int Size => 0x10000;

    public byte this[int address]
    {
        get
        {
            address &= 0xFFFF;
            MemoryAccessHook?.Invoke(address);
            var value = IsMmioEnabled && IsMmioAddress(address)
                ? DispatchRead(address)
                : memory.Read(address);
            DebugAccessHook?.Invoke(address, false, value);
            return value;
        }
        set
        {
            address &= 0xFFFF;
            MemoryAccessHook?.Invoke(address);
            DebugAccessHook?.Invoke(address, true, value);
            if (IsMmioEnabled && IsMmioAddress(address))
            {
                DispatchWrite(address, value);
                return;
            }

            memory.Write(address, value);
        }
    }

    /// <summary>Memory mapped I/O is only visible while the monitor high bank is mapped
    /// and the PCG bank is not taking over the D000h-EFFFh area.</summary>
    private bool IsMmioEnabled =>
        (memory.Banks & MemoryBankFlags.MonitorHigh) != 0 &&
        (memory.Banks & MemoryBankFlags.Pcg) == 0;

    private static bool IsMmioAddress(int address) => address is >= MmioBaseAddress and <= MmioLastAddress;

    private byte DispatchRead(int address)
    {
        foreach (var device in mmioDevices)
        {
            if (device.HandlesAddress(address))
            {
                return device.Read(address);
            }
        }

        return 0xFF;
    }

    private void DispatchWrite(int address, byte value)
    {
        foreach (var device in mmioDevices)
        {
            if (device.HandlesAddress(address))
            {
                device.Write(address, value);
                return;
            }
        }
    }

    public byte[] GetContents(int start, int length)
    {
        var result = new byte[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = this[start + i];
        }

        return result;
    }

    public void SetContents(int start, byte[] contents, int startIndex = 0, int? length = null)
    {
        var count = length ?? (contents.Length - startIndex);
        for (var i = 0; i < count; i++)
        {
            this[start + i] = contents[startIndex + i];
        }
    }
}
