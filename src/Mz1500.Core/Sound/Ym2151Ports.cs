using Mz1500.Core.Io;

namespace Mz1500.Core.Sound;

/// <summary>
/// The I/O ports of the YM2151 (OPM) board: 0708h (write: register address,
/// read: always 00h so software can detect the board) and 0709h (write:
/// register data, read: status). The MZ-1500 I/O bus decodes the low 8 bits
/// of the port address, matching the reference build (io.cpp 0x0708/0x0709).
/// When the board is disabled (not installed) both ports are unresponsive:
/// reads return FFh like the reference build without the option enabled.
/// </summary>
public sealed class Ym2151Ports(Ym2151 chip) : IIoPortDevice
{
    public bool HandlesPort(int address) => chip.Enabled && address is 0x08 or 0x09;

    public byte ReadPort(int address) => address == 0x08 ? (byte)0x00 : (byte)chip.ReadStatus();

    public void WritePort(int address, byte value)
    {
        if (address == 0x08)
        {
            chip.WriteAddress(value);
        }
        else
        {
            chip.WriteData(value);
        }
    }
}
