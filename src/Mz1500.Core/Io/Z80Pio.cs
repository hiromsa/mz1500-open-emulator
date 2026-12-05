namespace Mz1500.Core.Io;

/// <summary>
/// Z80 PIO of the MZ-1500, I/O ports FCh-FFh. As wired on the MZ-1500 the port
/// address lines are swapped: FCh = port A control, FDh = port B control,
/// FEh = port A data, FFh = port B data. Port A inputs are driven by the 8253
/// outputs (PA4 = OUT0, PA5 = OUT2) and the printer status lines (PA0/PA1),
/// port B outputs the printer data.
/// Mode 0 (byte output) and mode 3 (bit control) with the mode 3 interrupt
/// generation are implemented; the handshaked modes 1/2 are not used by the
/// MZ-1500 hardware. Behavior ported from the Common Source Code Project
/// implementation (z80pio.cpp).
/// </summary>
public sealed class Z80Pio : IIoPortDevice
{
    private const byte ModeOutput = 0x00;
    private const byte ModeInput = 0x40;
    private const byte ModeControl = 0xC0;

    private readonly Port[] ports = [new(), new()]; // port A, port B

    public bool HandlesPort(int address) => address is >= 0xFC and <= 0xFF;

    public byte ReadPort(int address) => (address & 3) switch
    {
        2 => ReadData(ports[0]), // FEh: port A data
        3 => ReadData(ports[1]), // FFh: port B data
        // Control port reads return the mode status of both ports.
        _ => (byte)(ports[0].Mode | (ports[1].Mode >> 4)),
    };

    public void WritePort(int address, byte value)
    {
        switch (address & 3)
        {
            case 0:
                WriteControl(ports[0], value); // FCh: port A control
                break;
            case 1:
                WriteControl(ports[1], value); // FDh: port B control
                break;
            case 2:
                WriteData(ports[0], value); // FEh: port A data
                break;
            default:
                WriteData(ports[1], value); // FFh: port B data
                break;
        }
    }

    /// <summary>True when a port with enabled interrupts requests an interrupt.</summary>
    public bool InterruptRequested => ports.Any(p => p.InterruptEnabled && p.InterruptRequested);

    /// <summary>
    /// Acknowledges the highest priority pending request (port A before port B):
    /// clears the request and returns its vector. The request is raised again
    /// only when a monitored port line changes (edge re-arm behavior).
    /// </summary>
    public byte? AcknowledgeInterrupt()
    {
        foreach (var port in ports)
        {
            if (port.InterruptEnabled && port.InterruptRequested)
            {
                port.InterruptRequested = false;
                return port.Vector;
            }
        }

        return null;
    }

    /// <summary>Drives external input pins of port A (8253 outputs, printer status).</summary>
    public void SetPortAInput(byte mask, byte data)
    {
        var port = ports[0];
        var newValue = (byte)((port.InputRegister & ~mask) | (data & mask));

        // The interrupt condition is re-evaluated only when a pin level actually
        // changes, like the signal events of the reference implementation.
        var changed = newValue != port.InputRegister;
        port.InputRegister = newValue;
        if (changed && port.Mode == ModeControl)
        {
            CheckMode3Interrupt(port);
        }
    }

    /// <summary>Resets the chip to its power-on state (all ports input, no interrupts).</summary>
    public void Reset()
    {
        foreach (var port in ports)
        {
            port.Reset();
        }
    }

    private static void WriteControl(Port port, byte value)
    {
        if (port.SetDirectionPending)
        {
            port.Direction = value;
            port.SetDirectionPending = false;
        }
        else if (port.SetMaskPending)
        {
            // The mask write completes the interrupt setup: only unmasked lines
            // (0 bits) are monitored and interrupts become enabled again.
            port.Mask = value;
            port.SetMaskPending = false;
            port.InterruptEnabled = port.InterruptEnabledTemp;
        }
        else if ((value & 0x01) == 0)
        {
            // Interrupt vector (bit 0 clear).
            port.Vector = value;
        }
        else if ((value & 0x0F) == 0x03)
        {
            // Interrupt control without mask follow.
            port.InterruptEnabled = (value & 0x80) != 0;
        }
        else if ((value & 0x0F) == 0x07)
        {
            // Interrupt control: bits 6/5 select AND/OR and high/low, bit 4
            // announces the mask register that is written next. Interrupts stay
            // disabled until that mask write arrives.
            port.InterruptControl = value;
            port.InterruptEnabled = (value & 0x80) != 0;
            if ((value & 0x10) != 0)
            {
                port.SetMaskPending = true;
                port.InterruptRequested = false;
                port.InterruptEnabledTemp = port.InterruptEnabled;
                port.InterruptEnabled = false;
            }
        }
        else if ((value & 0x0F) == 0x0F)
        {
            // Mode select: mode 3 is followed by the direction register
            // (1 = input bit, 0 = output bit).
            var mode = (byte)(value & 0xC0);
            if (mode == ModeOutput)
            {
                port.Direction = 0x00;
            }
            else if (mode == ModeInput)
            {
                port.Direction = 0xFF;
            }
            else
            {
                port.SetDirectionPending = true;
            }

            port.Mode = mode;
        }
    }

    private static void WriteData(Port port, byte value)
    {
        port.OutputRegister = value;
        if (port.Mode == ModeControl)
        {
            CheckMode3Interrupt(port);
        }
    }

    private static byte ReadData(Port port) =>
        (byte)((port.InputRegister & port.Direction) | (port.OutputRegister & ~port.Direction));

    /// <summary>
    /// Evaluates the mode 3 interrupt condition: the monitored lines (0 bits of
    /// the mask) are tested against the port value using the AND/OR and
    /// high/low logic selected by the interrupt control word.
    /// </summary>
    private static void CheckMode3Interrupt(Port port)
    {
        var monitored = (byte)~port.Mask;
        var portValue = (byte)((port.InputRegister & port.Direction) | (port.OutputRegister & ~port.Direction));
        var active = (byte)(portValue & monitored);

        port.InterruptRequested = (port.InterruptControl & 0x60) switch
        {
            0x00 => active != monitored, // AND, active low: all monitored lines low
            0x20 => active != 0,         // OR, active high: any monitored line high
            0x40 => active == 0,         // AND, active high: all monitored lines high
            _ => active == monitored,    // OR, active low: any monitored line low
        };
    }

    private sealed class Port
    {
        public byte Mode = ModeInput;
        public byte Direction = 0xFF; // 1 = input bit, 0 = output bit
        public byte Mask = 0xFF;
        public byte Vector;
        public byte InterruptControl;
        public bool SetDirectionPending;
        public bool SetMaskPending;
        public bool InterruptEnabled;
        public bool InterruptEnabledTemp;
        public bool InterruptRequested;
        public byte OutputRegister;
        public byte InputRegister;

        public void Reset()
        {
            Mode = ModeInput;
            Direction = 0xFF;
            Mask = 0xFF;
            Vector = 0;
            InterruptControl = 0;
            SetDirectionPending = false;
            SetMaskPending = false;
            InterruptEnabled = false;
            InterruptEnabledTemp = false;
            InterruptRequested = false;
            OutputRegister = 0;
            InputRegister = 0;
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        foreach (var port in ports)
        {
            writer.Write(port.Mode);
            writer.Write(port.Direction);
            writer.Write(port.Mask);
            writer.Write(port.Vector);
            writer.Write(port.InterruptControl);
            writer.Write(port.SetDirectionPending);
            writer.Write(port.SetMaskPending);
            writer.Write(port.InterruptEnabled);
            writer.Write(port.InterruptEnabledTemp);
            writer.Write(port.InterruptRequested);
            writer.Write(port.OutputRegister);
            writer.Write(port.InputRegister);
        }
    }

    internal void LoadState(BinaryReader reader)
    {
        foreach (var port in ports)
        {
            port.Mode = reader.ReadByte();
            port.Direction = reader.ReadByte();
            port.Mask = reader.ReadByte();
            port.Vector = reader.ReadByte();
            port.InterruptControl = reader.ReadByte();
            port.SetDirectionPending = reader.ReadBoolean();
            port.SetMaskPending = reader.ReadBoolean();
            port.InterruptEnabled = reader.ReadBoolean();
            port.InterruptEnabledTemp = reader.ReadBoolean();
            port.InterruptRequested = reader.ReadBoolean();
            port.OutputRegister = reader.ReadByte();
            port.InputRegister = reader.ReadByte();
        }
    }
}
