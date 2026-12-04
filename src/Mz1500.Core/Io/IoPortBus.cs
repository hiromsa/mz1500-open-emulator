using Konamiman.Z80dotNet;

namespace Mz1500.Core.Io;

/// <summary>
/// The Z80 I/O port space (256 ports). Dispatches IN/OUT accesses to the registered devices.
/// Accesses not handled by any device are ignored on write and return FFh on read.
/// </summary>
public sealed class IoPortBus : IMemory
{
    private readonly List<IIoPortDevice> devices = [];

    /// <summary>Registers a device. Devices are consulted in registration order.</summary>
    public void Register(IIoPortDevice device) => devices.Add(device);

    public int Size => 0x100;

    public byte this[int address]
    {
        get
        {
            address &= 0xFF;
            foreach (var device in devices)
            {
                if (device.HandlesPort(address))
                {
                    return device.ReadPort(address);
                }
            }

            return 0xFF;
        }
        set
        {
            address &= 0xFF;
            foreach (var device in devices)
            {
                if (device.HandlesPort(address))
                {
                    device.WritePort(address, value);
                    return;
                }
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

/// <summary>
/// A do-nothing I/O device used as a placeholder for devices not implemented yet
/// (PSG, SIO, PIO, FDC...). Writes are discarded, reads return FFh.
/// </summary>
public sealed class NullIoPortDevice(int basePort, int portCount) : IIoPortDevice
{
    public bool HandlesPort(int address) => address >= basePort && address < basePort + portCount;

    public byte ReadPort(int address) => 0xFF;

    public void WritePort(int address, byte value)
    {
    }
}
