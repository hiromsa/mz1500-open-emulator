using Mz1500.Core.Io;

namespace Mz1500.Core.Sound;

/// <summary>
/// The PSG I/O ports of the MZ-1500: E9h writes the same data to both the left
/// and right PSGs, F2h addresses the left (PSG 1) and F3h the right (PSG 2).
/// The chip selectors are functions so the machine can switch between the
/// retro and the wavetable DCSG chips without re-registering the ports.
/// </summary>
public sealed class PsgPorts(Func<DcsgChipBase> left, Func<DcsgChipBase> right) : IIoPortDevice
{
    /// <summary>Optional debug event raised on port E9h/F2h/F3h writes with (port, value).</summary>
    public event Action<int, byte>? PortWritten;

    public bool HandlesPort(int address) => address is 0xE9 or 0xF2 or 0xF3;

    public byte ReadPort(int address) => 0xFF; // the PSG data port is write-only

    public void WritePort(int address, byte value)
    {
        switch (address)
        {
            case 0xE9:
                left().WriteData(value);
                right().WriteData(value);
                PortWritten?.Invoke(address, value);
                break;
            case 0xF2:
                left().WriteData(value);
                PortWritten?.Invoke(address, value);
                break;
            case 0xF3:
                right().WriteData(value);
                PortWritten?.Invoke(address, value);
                break;
        }
    }
}
