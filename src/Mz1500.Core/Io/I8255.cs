using Mz1500.Core.State;

namespace Mz1500.Core.Io;

/// <summary>
/// Intel 8255 PPI of the MZ-1500, memory mapped at E000h-E003h.
/// Port A: keyboard scan column strobe (output), Port B: keyboard matrix data (input),
/// Port C: system control signals (SOUNDMSK, CMT lines, V-BLANK status...).
/// Only mode 0 (basic input/output) and the port C bit set/reset command are implemented,
/// which is all the MZ-1500 hardware uses.
/// </summary>
public sealed class I8255 : IMemoryMappedDevice
{
    private readonly byte[] writeRegister = new byte[3];
    private readonly byte[] readRegister = new byte[3];
    private readonly byte[] readMask = new byte[3]; // FFh bit = input pin

    /// <summary>Raised when port A is written (keyboard column strobe).</summary>
    public event Action<byte>? PortAWritten;

    /// <summary>Raised when port C is written (sound mask, CMT control lines).</summary>
    public event Action<byte>? PortCWritten;

    /// <summary>
    /// Supplies the port B input pins (keyboard matrix rows) on demand:
    /// consulted on every port B read so that key state changes between
    /// column strobes are visible.
    /// </summary>
    public Func<byte>? PortBDataSource { get; set; }

    /// <summary>
    /// Invoked right before reading port C so external devices (such as the
    /// data recorder EAR line) can advance to the current CPU T-state.
    /// </summary>
    public Action? PortCReading { get; set; }

    public bool HandlesAddress(int address) => address is >= 0xE000 and <= 0xE003;

    /// <summary>Resets the chip: all pins become inputs, output registers keep their values.</summary>
    public void Reset()
    {
        for (var i = 0; i < 3; i++)
        {
            readMask[i] = 0xFF;
            readRegister[i] = 0;
        }
    }

    public byte Read(int address)
    {
        var port = address & 3;
        if (port > 2)
        {
            return 0xFF;
        }

        if (port == 1 && PortBDataSource is not null)
        {
            readRegister[1] = PortBDataSource();
        }
        else if (port == 2)
        {
            PortCReading?.Invoke();
        }

        // Input pins return the value driven by the external device,
        // output pins return the last written value.
        return (byte)((readRegister[port] & readMask[port]) | (writeRegister[port] & ~readMask[port]));
    }

    public void Write(int address, byte value)
    {
        var port = address & 3;
        switch (port)
        {
            case 0:
                writeRegister[0] = value;
                PortAWritten?.Invoke(value);
                break;
            case 1:
                writeRegister[1] = value;
                break;
            case 2:
                writeRegister[2] = value;
                PortCWritten?.Invoke(value);
                break;
            default:
                WriteControl(value);
                break;
        }
    }

    private void WriteControl(byte value)
    {
        if ((value & 0x80) != 0)
        {
            // Mode set flag: configure pin directions for mode 0.
            readMask[0] = (value & 0x10) != 0 ? (byte)0xFF : (byte)0x00;
            readMask[1] = (value & 0x02) != 0 ? (byte)0xFF : (byte)0x00;
            readMask[2] = (byte)(((value & 0x08) != 0 ? 0xF0 : 0x00) | ((value & 0x01) != 0 ? 0x0F : 0x00));
        }
        else
        {
            // Port C bit set/reset command.
            var bit = (value >> 1) & 7;
            if ((value & 1) != 0)
            {
                writeRegister[2] |= (byte)(1 << bit);
            }
            else
            {
                writeRegister[2] &= (byte)~(1 << bit);
            }

            PortCWritten?.Invoke(writeRegister[2]);
        }
    }

    /// <summary>Drives the port B input pins (keyboard matrix data).</summary>
    public void SetPortBInput(byte data) => readRegister[1] = data;

    /// <summary>Drives the V-BLANK input at port C bit 7 (low while blanking).</summary>
    public void SetVBlank(bool blanking)
    {
        SetPortCInput(0x80, blanking ? (byte)0 : (byte)0x80);
    }

    /// <summary>Drives the 556 timer output at port C bit 6.</summary>
    public void SetBlink(bool on)
    {
        SetPortCInput(0x40, on ? (byte)0x40 : (byte)0x00);
    }

    /// <summary>Drives the data recorder motor remote input at port C bit 4.</summary>
    public void SetMotorRemote(bool on)
    {
        SetPortCInput(0x10, on ? (byte)0x10 : (byte)0x00);
    }

    /// <summary>Drives the data recorder EAR (read data) input at port C bit 5.</summary>
    public void SetEar(bool high)
    {
        SetPortCInput(0x20, high ? (byte)0x20 : (byte)0x00);
    }

    private void SetPortCInput(byte mask, byte data)
    {
        readRegister[2] = (byte)((readRegister[2] & ~mask) | (data & mask));
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(writeRegister);
        writer.Write(readRegister);
        writer.Write(readMask);
    }

    internal void LoadState(BinaryReader reader)
    {
        reader.ReadExactly(writeRegister);
        reader.ReadExactly(readRegister);
        reader.ReadExactly(readMask);
    }
}
