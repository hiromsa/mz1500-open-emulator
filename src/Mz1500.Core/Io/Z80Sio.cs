using Mz1500.Core.State;

namespace Mz1500.Core.Io;

/// <summary>Input signal kinds of the Z80 SIO.</summary>
public enum SioSignal
{
    /// <summary>Received data byte (from the external device).</summary>
    Receive,

    /// <summary>Break detected on the receive line.</summary>
    Break,

    /// <summary>DCD carrier input level (true = high).</summary>
    Dcd,

    /// <summary>CTS input level (true = high).</summary>
    Cts,

    /// <summary>External synchronization input (true = high).</summary>
    ExternalSync,

    /// <summary>Clears the receive buffers (hack, no real pin).</summary>
    ClearReceive,
}

/// <summary>
/// Z80 SIO dual channel serial input/output controller, ported from the
/// Common Source Code Project implementation (z80sio.cpp). The MZ-1500 uses
/// one chip for the quick disk (ports F4h-F7h: channel A carries the data,
/// channel B DTR line drives the disk motor) with a 101,562.5 Hz clock in
/// synchronous x1 mode. The transmit/receive shift events of the reference
/// (registered in microsecond units) are driven here by T state timestamps
/// processed from <see cref="AdvanceTo"/>.
/// </summary>
public sealed class Z80Sio(double cpuClockHz, int basePort = 0xF4) : IIoPortDevice
{
    private const int SyncBit1 = 1;
    private const int SyncBit2 = 2;

    // Port address (F4h+F4..) to internal SIO address conversion, as wired by
    // the reference machine definition (mz700.cpp z80_sio_addr).
    private static readonly int[] PortMap = [0, 2, 1, 3];

    private readonly Channel[] channels = [new(), new()];
    private double currentT;

    /// <summary>Raised when the RTS output changes: (channel, isHigh). WR5 bit1 = 1 pulls RTS low.</summary>
    public event Action<int, bool>? RtsChanged;

    /// <summary>Raised when the DTR output changes: (channel, isHigh). WR5 bit7 = 1 pulls DTR low.</summary>
    public event Action<int, bool>? DtrChanged;

    /// <summary>Raised when a byte completes shifting out: (channel, data).</summary>
    public event Action<int, int>? DataSent;

    /// <summary>Raised when the SYNC/HUNT output changes: (channel, isHigh). High while hunting.</summary>
    public event Action<int, bool>? SyncOutputChanged;

    /// <summary>Raised while WR5 bit4 keeps the break output asserted: (channel, on).</summary>
    public event Action<int, bool>? BreakOutputChanged;

    /// <summary>Raised when the transmitter becomes idle (send buffer empty).</summary>
    public event Action<int>? TransmitIdle;

    /// <summary>Raised when the pre-receive FIFO drained: the device should supply the next byte.</summary>
    public event Action<int>? ReceiveDrained;

    /// <summary>True while this chip requests an interrupt (channel A or B).</summary>
    public bool InterruptRequested => channels[0].RequestInterrupt || channels[1].RequestInterrupt;

    /// <summary>
    /// Interrupt vector to place on the data bus (IM2 low byte). Reflects the
    /// status affected vector computed for channel B when WR1 bit2 is set.
    /// </summary>
    public byte InterruptVector => channels[1].Vector;

    /// <summary>Sets the transmit clock of a channel in Hz (0 disables timed shifting).</summary>
    public void SetTxClock(int channel, double clockHz)
    {
        if (channels[channel].TxClock != clockHz)
        {
            channels[channel].TxClock = clockHz;
            UpdateTxTiming(channel);
        }
    }

    /// <summary>Sets the receive clock of a channel in Hz (0 disables timed reception).</summary>
    public void SetRxClock(int channel, double clockHz)
    {
        if (channels[channel].RxClock != clockHz)
        {
            channels[channel].RxClock = clockHz;
            UpdateRxTiming(channel);
        }
    }

    /// <summary>Resets the chip to its power-on register state (WR0 command 0x18 clears one channel).</summary>
    public void Reset()
    {
        foreach (var channel in channels)
        {
            channel.Reset();
        }

        currentT = 0;
        UpdateInterrupt();
    }

    /// <summary>
    /// Processes transmit/receive shift events scheduled before the given
    /// machine T state, in chronological order.
    /// </summary>
    public void AdvanceTo(double tState)
    {
        while (true)
        {
            var earliest = double.PositiveInfinity;
            var earliestChannel = -1;
            var earliestIsSend = false;
            for (var ch = 0; ch < 2; ch++)
            {
                if (channels[ch].SendEventT >= 0 && channels[ch].SendEventT < earliest)
                {
                    earliest = channels[ch].SendEventT;
                    earliestChannel = ch;
                    earliestIsSend = true;
                }

                if (channels[ch].RecvEventT >= 0 && channels[ch].RecvEventT < earliest)
                {
                    earliest = channels[ch].RecvEventT;
                    earliestChannel = ch;
                    earliestIsSend = false;
                }
            }

            if (earliestChannel < 0 || earliest > tState)
            {
                break;
            }

            currentT = earliest;
            if (earliestIsSend)
            {
                ProcessSendEvent(earliestChannel);
            }
            else
            {
                ProcessReceiveEvent(earliestChannel);
            }
        }

        currentT = tState;
    }

    public bool HandlesPort(int address) => address >= basePort && address < basePort + 4;

    public byte ReadPort(int address) => ReadIo(PortMap[(address - basePort) & 3]);

    public void WritePort(int address, byte value) => WriteIo(PortMap[(address - basePort) & 3], value);

    /// <summary>
    /// Applies an external input signal. Channel independent signals take the
    /// channel index (0 = A, 1 = B); data and mask follow the reference
    /// write_signal protocol (data AND mask selects the signal level/value).
    /// </summary>
    public void WriteSignal(SioSignal signal, int channel, uint data, uint mask = 0xFF)
    {
        var port = channels[channel];
        var signalLevel = (data & mask) != 0;
        switch (signal)
        {
            case SioSignal.Receive:
                RegisterReceiveEvent(channel);
                if (port.Rtmp.Empty)
                {
                    port.FirstData = true;
                }

                port.Rtmp.Write((int)(data & mask));
                break;

            case SioSignal.Break:
                if (signalLevel && !port.Abort)
                {
                    port.Abort = true;
                    SetStatusInterrupt(channel);
                }

                break;

            case SioSignal.Dcd:
                if (port.Dcd != signalLevel)
                {
                    port.Dcd = signalLevel;
                    if (!signalLevel && (port.Wr[3] & 0x20) != 0)
                    {
                        port.Wr[3] |= 1; // auto enables
                    }

                    SetStatusInterrupt(channel);
                }

                break;

            case SioSignal.Cts:
                if (port.Cts != signalLevel)
                {
                    port.Cts = signalLevel;
                    if (!signalLevel && (port.Wr[3] & 0x20) != 0)
                    {
                        // auto enables: the transmitter starts as CTS goes low
                        if ((port.Wr[4] & 0x0C) != 0 && port.ShiftRegister == -1 && !port.Send.Empty)
                        {
                            RegisterFirstSendEvent(channel);
                        }
                        else
                        {
                            RegisterSendEvent(channel);
                        }

                        port.Wr[5] |= 8;
                    }

                    SetStatusInterrupt(channel);
                }

                goto case SioSignal.ExternalSync;

            case SioSignal.ExternalSync:
                // The reference implementation omits the break at the end of
                // the CTS case, so a CTS transition also evaluates the sync
                // input logic with the same level. Reproduce that behavior.
                if (port.Sync != signalLevel)
                {
                    port.Sync = signalLevel;
                    SetStatusInterrupt(channel);
                }

                break;

            case SioSignal.ClearReceive:
                if (signalLevel)
                {
                    CancelReceiveEvent(channel);
                    port.Rtmp.Clear();
                    port.Recv.Clear();
                    if (port.RecvInterruptCount != 0)
                    {
                        port.RecvInterruptCount = 0;
                        UpdateInterrupt();
                    }
                }

                break;
        }
    }

    /// <summary>Feeds one received byte into the pre-receive FIFO of a channel.</summary>
    public void ReceiveByte(int channel, int value) => WriteSignal(SioSignal.Receive, channel, (uint)value, 0xFF);

    private void SetStatusInterrupt(int channel)
    {
        var port = channels[channel];
        if (!port.StatusInterrupt)
        {
            port.StatusInterrupt = true;
            UpdateInterrupt();
        }
    }

    /// <summary>Register write (internal address 0-3: ch.A data/ctrl, ch.B data/ctrl).</summary>
    private void WriteIo(int address, int data)
    {
        var channel = (address >> 1) & 1;
        var port = channels[channel];
        var updateInterruptRequired = false;
        var updateTxTimingRequired = false;
        var updateRxTimingRequired = false;

        switch (address & 3)
        {
            case 0:
            case 2:
                // send data
                if (port.SendInterrupt)
                {
                    port.SendInterrupt = false;
                    UpdateInterrupt();
                }

                if ((port.Wr[5] & 8) != 0)
                {
                    UpdateMonosyncDataBits(channel, data);
                    if ((port.Wr[4] & 0x0C) != 0 && port.ShiftRegister == -1 && port.Send.Empty)
                    {
                        // first data after idle: start shifting half a clock later
                        CancelSendEvent(channel);
                        RegisterFirstSendEvent(channel);
                    }
                    else
                    {
                        RegisterSendEvent(channel);
                    }
                }
                else
                {
                    CancelSendEvent(channel);
                }

                port.Send.Clear();
                port.Send.Write(data);
                break;

            case 1:
            case 3:
                WriteControl(channel, data, ref updateInterruptRequired,
                    ref updateTxTimingRequired, ref updateRxTimingRequired);
                break;
        }
    }

    /// <summary>MONOSYNC: estimates the sync bit length from the transmitted data value.</summary>
    private void UpdateMonosyncDataBits(int channel, int data)
    {
        var port = channels[channel];
        var txDataBits = 5;
        if ((data & 0xE0) == 0x00)
        {
            txDataBits = 5;
        }
        else if ((data & 0xF0) == 0x80)
        {
            txDataBits = 4;
        }
        else if ((data & 0xF8) == 0xC0)
        {
            txDataBits = 3;
        }
        else if ((data & 0xFC) == 0xE0)
        {
            txDataBits = 2;
        }
        else if ((data & 0xFE) == 0xF0)
        {
            txDataBits = 1;
        }

        if (port.TxDataBits != txDataBits)
        {
            port.TxDataBits = txDataBits;
            UpdateTxTiming(channel);
        }
    }

    /// <summary>Handles a control register write selected by the WR0 pointer.</summary>
    private void WriteControl(int channel, int data, ref bool updateInterruptRequired,
        ref bool updateTxTimingRequired, ref bool updateRxTimingRequired)
    {
        var port = channels[channel];
        switch (port.Pointer)
        {
            case 0:
                WriteWr0Command(channel, data, ref updateInterruptRequired);
                break;

            case 1:
            case 2:
                if (port.Wr[port.Pointer] != data)
                {
                    updateInterruptRequired = true;
                }

                break;

            case 3:
                if ((data & 0x11) == 0x11)
                {
                    // enter hunt/sync phase
                    if (IsMonoSync(channel))
                    {
                        port.SyncBits = SyncBit1;
                    }
                    else if (IsBiSync(channel))
                    {
                        port.SyncBits = SyncBit1 | SyncBit2;
                    }

                    port.Sync = false;
                    SyncOutputChanged?.Invoke(channel, true);
                }

                if ((port.Wr[3] & 0xC0) != (data & 0xC0))
                {
                    updateRxTimingRequired = true;
                }

                break;

            case 4:
                if ((port.Wr[4] & 0xCD) != (data & 0xCD))
                {
                    updateTxTimingRequired = true;
                    updateRxTimingRequired = true;
                }

                break;

            case 5:
                if ((port.Wr[5] & 2) != (data & 2))
                {
                    RtsChanged?.Invoke(channel, (data & 2) == 0);
                }

                if ((port.Wr[5] & 0x80) != (data & 0x80))
                {
                    DtrChanged?.Invoke(channel, (data & 0x80) == 0);
                }

                if ((data & 8) != 0)
                {
                    if ((port.Wr[4] & 0x0C) != 0 && port.ShiftRegister == -1 && !port.Send.Empty)
                    {
                        RegisterFirstSendEvent(channel);
                    }
                    else
                    {
                        RegisterSendEvent(channel);
                    }
                }
                else
                {
                    CancelSendEvent(channel);
                }

                if ((data & 0x10) != 0)
                {
                    BreakOutputChanged?.Invoke(channel, true);
                }

                if ((port.Wr[5] & 0x60) != (data & 0x60))
                {
                    updateTxTimingRequired = true;
                }

                break;
        }

        port.Wr[port.Pointer] = (byte)data;
        if (updateInterruptRequired)
        {
            UpdateInterrupt();
        }

        if (updateTxTimingRequired)
        {
            UpdateTxTiming(channel);
        }

        if (updateRxTimingRequired)
        {
            UpdateRxTiming(channel);
        }

        // the register pointer returns to WR0 after each access
        port.Pointer = port.Pointer == 0 ? data & 7 : 0;
    }

    /// <summary>Handles the WR0 command bits of a control write.</summary>
    private void WriteWr0Command(int channel, int data, ref bool updateInterruptRequired)
    {
        var port = channels[channel];
        switch (data & 0x38)
        {
            case 0x10:
                // reset status interrupt
                if (port.StatusInterrupt)
                {
                    port.StatusInterrupt = false;
                    updateInterruptRequired = true;
                }

                break;

            case 0x18:
                // channel reset
                CancelSendEvent(channel);
                CancelReceiveEvent(channel);
                port.NextReceiveInterrupt = false;
                port.FirstData = false;
                port.OverFlow = false;
                port.Send.Clear();
                port.Recv.Clear();
                port.Rtmp.Clear();
                port.ShiftRegister = -1;
                Array.Clear(port.Wr);
                if (port.ErrorInterrupt)
                {
                    port.ErrorInterrupt = false;
                    updateInterruptRequired = true;
                }

                if (port.RecvInterruptCount != 0)
                {
                    port.RecvInterruptCount = 0;
                    updateInterruptRequired = true;
                }

                if (port.StatusInterrupt)
                {
                    port.StatusInterrupt = false;
                    updateInterruptRequired = true;
                }

                if (port.SendInterrupt)
                {
                    port.SendInterrupt = false;
                    updateInterruptRequired = true;
                }

                port.RequestInterrupt = false;
                break;

            case 0x20:
                // enable interrupt on next receive (receive interrupt mode 1)
                port.NextReceiveInterrupt = true;
                break;

            case 0x28:
                // reset transmit interrupt
                if (port.SendInterrupt)
                {
                    port.SendInterrupt = false;
                    updateInterruptRequired = true;
                }

                break;

            case 0x30:
                // error reset
                port.OverFlow = false;
                if (port.ErrorInterrupt)
                {
                    port.ErrorInterrupt = false;
                    updateInterruptRequired = true;
                }

                break;

            case 0x38:
                // end of interrupt: interrupt acknowledge/RETI tracking is not
                // modeled (the CPU core exposes no acknowledge hook); pending
                // sources clear themselves as the CPU services them.
                break;
        }

        switch (data & 0xC0)
        {
            case 0x40:
            case 0x80:
                // reset receive CRC checker / transmit CRC generator (no CRC support)
                break;

            case 0xC0:
                // reset transmit underrun
                if (port.UnderRun)
                {
                    port.UnderRun = false;
                    if (port.StatusInterrupt)
                    {
                        port.StatusInterrupt = false;
                        updateInterruptRequired = true;
                    }
                }

                break;
        }
    }

    /// <summary>Register read (internal address 0-3: ch.A data/ctrl, ch.B data/ctrl).</summary>
    private byte ReadIo(int address)
    {
        var channel = (address >> 1) & 1;
        var port = channels[channel];

        switch (address & 3)
        {
            case 0:
            case 2:
                // receive data
                if (port.RecvInterruptCount != 0)
                {
                    // cancel pending interrupt
                    if (--port.RecvInterruptCount == 0)
                    {
                        UpdateInterrupt();
                    }
                }

                // for polling case: pull the next byte from the pre-receive FIFO
                if (!IsSyncMode(channel) && port.Recv.Empty)
                {
                    port.Recv.Write(port.Rtmp.Read());
                }

                return (byte)port.Recv.Read();

            case 1:
            case 3:
                var value = 0;
                if (port.Pointer == 0)
                {
                    // RR0
                    if (!port.Recv.Empty)
                    {
                        value |= 1;
                    }

                    if (channel == 0 && (channels[0].RequestInterrupt || channels[1].RequestInterrupt))
                    {
                        value |= 2;
                    }

                    if (!port.Send.Full)
                    {
                        value |= 4;
                    }

                    if (!port.Dcd)
                    {
                        value |= 8;
                    }

                    if (!port.Sync)
                    {
                        value |= 0x10;
                    }

                    if (!port.Cts)
                    {
                        value |= 0x20;
                    }

                    if (port.UnderRun)
                    {
                        value |= 0x40;
                    }

                    if (port.Abort)
                    {
                        value |= 0x80;
                    }
                }
                else if (port.Pointer == 1)
                {
                    // RR1: base 8Eh, bit0 = all sent, bit5 = overrun
                    value = 0x8E;
                    if (port.Send.Empty)
                    {
                        value |= 1;
                    }

                    if (port.OverFlow)
                    {
                        value |= 0x20;
                    }
                }
                else if (port.Pointer == 2)
                {
                    // RR2: interrupt vector (kept up to date on channel B)
                    value = port.Vector;
                }

                port.Pointer = 0;
                return (byte)value;
        }

        return 0xFF;
    }

    /// <summary>Transmit shift event: moves one byte from the buffer to the line.</summary>
    private void ProcessSendEvent(int channel)
    {
        var port = channels[channel];
        port.SendEventT = -1;

        var underRun = true;
        if (port.ShiftRegister != -1)
        {
            // send data in shift register
            DataSent?.Invoke(channel, port.ShiftRegister);
            port.ShiftRegister = -1;
            underRun = false;
        }

        if (!port.Send.Empty)
        {
            // load data in send buffer to shift register
            port.ShiftRegister = port.Send.Read();
            underRun = false;
        }

        if (underRun && !port.UnderRun)
        {
            port.UnderRun = true;
            SetStatusInterrupt(channel);
        }

        if (port.Send.Empty)
        {
            // transmitter interrupt
            if (!port.SendInterrupt)
            {
                port.SendInterrupt = true;
                UpdateInterrupt();
            }

            TransmitIdle?.Invoke(channel);
        }

        RegisterSendEvent(channel);
    }

    /// <summary>Receive shift event: latches one byte from the pre-receive FIFO.</summary>
    private void ProcessReceiveEvent(int channel)
    {
        var port = channels[channel];
        port.RecvEventT = -1;

        if ((port.Wr[3] & 1) == 0)
        {
            // receiver disabled
            RegisterReceiveEvent(channel);
            return;
        }

        var updateInterruptRequired = false;
        if (port.Recv.Full)
        {
            // overflow
            if (!port.OverFlow)
            {
                port.OverFlow = true;
                if (!port.ErrorInterrupt)
                {
                    port.ErrorInterrupt = true;
                    updateInterruptRequired = true;
                }
            }
        }
        else
        {
            var data = port.Rtmp.Read();
            var requestNextData = ProcessSyncHunt(channel, data, ref updateInterruptRequired);

            if (!requestNextData)
            {
                // load received data into buffer
                port.Recv.Write(data);

                // quit abort
                if (port.Abort)
                {
                    port.Abort = false;
                    if (!port.StatusInterrupt)
                    {
                        port.StatusInterrupt = true;
                        updateInterruptRequired = true;
                    }
                }

                // check receive interrupt
                var request = false;
                if ((port.Wr[1] & 0x18) == 8 && (port.FirstData || port.NextReceiveInterrupt))
                {
                    request = true;
                }
                else if ((port.Wr[1] & 0x10) != 0)
                {
                    request = true;
                }

                if (request && port.RecvInterruptCount++ == 0)
                {
                    updateInterruptRequired = true;
                }

                port.FirstData = port.NextReceiveInterrupt = false;
            }
        }

        // request_next_data: ask the device for the next byte or stop the
        // receive events (the label sits after the overflow branch in the
        // reference, so it also runs when the receive FIFO was full)
        var firstData = port.FirstData;
        if (port.Rtmp.Empty)
        {
            // request data in this message; the callback may push the next
            // byte into the pre-receive FIFO
            ReceiveDrained?.Invoke(channel);
        }

        // re-check after the callback: only stop the events when the device
        // supplied nothing (two separate checks in the reference)
        if (port.Rtmp.Empty)
        {
            port.RecvEventT = -1; // no data received: end of block
        }
        else
        {
            RegisterReceiveEvent(channel);
            port.FirstData = firstData;
        }

        if (updateInterruptRequired)
        {
            UpdateInterrupt();
        }
    }

    /// <summary>
    /// Hunt phase handling of a received byte. Returns true when the byte was
    /// consumed by the hunt logic (not loaded into the receive buffer).
    /// </summary>
    private bool ProcessSyncHunt(int channel, int data, ref bool updateInterruptRequired)
    {
        var port = channels[channel];
        if (!IsSyncMode(channel) || port.SyncBits == 0)
        {
            return false;
        }

        var requestNextData = false;
        if ((port.SyncBits & SyncBit1) != 0)
        {
            if (data != port.Wr[6])
            {
                return true;
            }

            port.SyncBits &= ~SyncBit1;
        }
        else if ((port.SyncBits & SyncBit2) != 0)
        {
            if (data != port.Wr[7])
            {
                port.SyncBits |= SyncBit1;
                return true;
            }

            port.SyncBits &= ~SyncBit2;
        }

        if (port.SyncBits == 0)
        {
            // leave hunt/sync phase
            if (!port.StatusInterrupt)
            {
                port.StatusInterrupt = true;
                updateInterruptRequired = true;
            }

            port.Sync = true;
            SyncOutputChanged?.Invoke(channel, false);
        }

        if ((port.Wr[3] & 2) != 0)
        {
            // sync char is not loaded into buffer
            requestNextData = true;
        }

        return requestNextData;
    }

    /// <summary>Recomputes the transmit interval from WR4/WR5 and the clock.</summary>
    private void UpdateTxTiming(int channel)
    {
        var port = channels[channel];
        var bitsX2 = (port.Wr[4] & 1) * 2;
        bitsX2 += (port.Wr[5] & 0x60) switch
        {
            0x20 => 2 * 7,
            0x40 => 2 * 6,
            0x60 => 2 * 8,
            _ => 2 * port.TxDataBits,
        };
        bitsX2 += (port.Wr[4] & 0x0C) switch
        {
            0x04 => 4, // 2 * (1 + 1)
            0x08 => 5, // 2 * (1 + 1.5)
            0x0C => 6, // 2 * (1 + 2)
            _ => 0, // sync mode
        };
        bitsX2 *= (port.Wr[4] & 0xC0) switch
        {
            0x40 => 16,
            0x80 => 32,
            0xC0 => 64,
            _ => 1,
        };
        port.TxBitsX2 = bitsX2;
        if (port.TxClock != 0)
        {
            port.TxIntervalT = bitsX2 / 2.0 / port.TxClock * cpuClockHz;
        }
    }

    /// <summary>Recomputes the receive interval from WR3/WR4 and the clock.</summary>
    private void UpdateRxTiming(int channel)
    {
        var port = channels[channel];
        var bitsX2 = (port.Wr[4] & 1) * 2;
        bitsX2 += (port.Wr[3] & 0xC0) switch
        {
            0x40 => 2 * 7,
            0x80 => 2 * 6,
            0xC0 => 2 * 8,
            _ => 2 * 5,
        };
        bitsX2 += (port.Wr[4] & 0x0C) switch
        {
            0x04 => 4,
            0x08 => 5,
            0x0C => 6,
            _ => 0,
        };
        bitsX2 *= (port.Wr[4] & 0xC0) switch
        {
            0x40 => 16,
            0x80 => 32,
            0xC0 => 64,
            _ => 1,
        };
        port.RxBitsX2 = bitsX2;
        if (port.RxClock != 0)
        {
            port.RxIntervalT = bitsX2 / 2.0 / port.RxClock * cpuClockHz;
        }
    }

    /// <summary>
    /// Recomputes the per channel interrupt request flags, the status affected
    /// vector and the chip level request from the pending sources.
    /// </summary>
    private void UpdateInterrupt()
    {
        for (var channel = 0; channel < 2; channel++)
        {
            var port = channels[channel];
            var channelBit = channel != 0 ? 0 : 4;
            if (port.ErrorInterrupt)
            {
                port.RequestInterrupt = true;
                port.Affect = channelBit | 3;
            }
            else if (port.RecvInterruptCount != 0 && (port.Wr[1] & 0x18) != 0)
            {
                port.RequestInterrupt = true;
                port.Affect = channelBit | 2;
            }
            else if (port.StatusInterrupt && (port.Wr[1] & 1) != 0)
            {
                port.RequestInterrupt = true;
                port.Affect = channelBit | 1;
            }
            else if (port.SendInterrupt && (port.Wr[1] & 2) != 0)
            {
                port.RequestInterrupt = true;
                port.Affect = channelBit | 0;
            }
            else
            {
                port.RequestInterrupt = false;
            }
        }

        // create vector (kept on channel B, returned by RR2 and the bus)
        if ((channels[1].Wr[1] & 4) != 0)
        {
            var affect = 3; // no interrupt pending
            for (var channel = 0; channel < 2; channel++)
            {
                if (channels[channel].RequestInterrupt)
                {
                    affect = channels[channel].Affect;
                    break;
                }
            }

            channels[1].Vector = (byte)((channels[1].Wr[2] & 0xF1) | (affect << 1));
        }
        else
        {
            channels[1].Vector = channels[1].Wr[2];
        }
    }

    private bool IsMonoSync(int channel) => (channels[channel].Wr[4] & 0x3C) == 0x00;

    private bool IsBiSync(int channel) => (channels[channel].Wr[4] & 0x3C) == 0x10;

    private bool IsSyncMode(int channel) => (channels[channel].Wr[4] & 0x3C) is 0x00 or 0x10;

    private void RegisterSendEvent(int channel)
    {
        if (channels[channel].TxClock != 0 && channels[channel].SendEventT < 0)
        {
            channels[channel].SendEventT = currentT + channels[channel].TxIntervalT;
        }
    }

    private void RegisterFirstSendEvent(int channel)
    {
        if (channels[channel].TxClock != 0 && channels[channel].SendEventT < 0)
        {
            // half a clock after the first data / enable
            channels[channel].SendEventT = currentT + 0.5 / channels[channel].TxClock * cpuClockHz;
        }
    }

    private void CancelSendEvent(int channel) => channels[channel].SendEventT = -1;

    private void RegisterReceiveEvent(int channel)
    {
        if (channels[channel].RxClock != 0 && channels[channel].RecvEventT < 0)
        {
            channels[channel].RecvEventT = currentT + channels[channel].RxIntervalT;
        }
    }

    private void CancelReceiveEvent(int channel) => channels[channel].RecvEventT = -1;

    /// <summary>Per channel register file and shift state of the SIO.</summary>
    private sealed class Channel
    {
        public int Pointer;
        public readonly byte[] Wr = new byte[8];
        public byte Vector;

        public bool NextReceiveInterrupt;
        public bool FirstData;
        public bool OverFlow;
        public bool UnderRun;
        public bool Abort;

        /// <summary>Synchronization state: false while hunting for the sync characters.</summary>
        public bool Sync = true;

        /// <summary>Pending sync characters during the hunt phase (SyncBit1/2).</summary>
        public int SyncBits;

        public double TxClock;
        public double TxIntervalT;
        public double RxClock;
        public double RxIntervalT;
        public int TxDataBits = 5;
        public int TxBitsX2;
        public int RxBitsX2;

        // buffers (send=1, recv=4, rtmp=8 as in the reference)
        public readonly Fifo Send = new(1);
        public readonly Fifo Recv = new(4);
        public readonly Fifo Rtmp = new(8);
        public int ShiftRegister = -1;
        public double SendEventT = -1;
        public double RecvEventT = -1;

        // interrupt sources, priority: error > receive > status > send
        public bool ErrorInterrupt;
        public int RecvInterruptCount;
        public bool StatusInterrupt;
        public bool SendInterrupt;
        public bool RequestInterrupt;
        public int Affect;

        // input signals
        public bool Dcd = true;
        public bool Cts = true;

        public void Reset()
        {
            Pointer = 0;
            NextReceiveInterrupt = false;
            FirstData = false;
            OverFlow = false;
            UnderRun = false;
            Abort = false;
            Send.Clear();
            Recv.Clear();
            Rtmp.Clear();
            ShiftRegister = -1;
            SendEventT = -1;
            RecvEventT = -1;
            Array.Clear(Wr);
            ErrorInterrupt = false;
            RecvInterruptCount = 0;
            StatusInterrupt = false;
            SendInterrupt = false;
            RequestInterrupt = false;
        }
    }

    /// <summary>Fixed size FIFO as used by the reference (drops writes when full, reads 0 when empty).</summary>
    private sealed class Fifo(int capacity)
    {
        private readonly int[] buffer = new int[capacity];
        private int count;
        private int readIndex;
        private int writeIndex;

        public bool Empty => count == 0;

        public bool Full => count == capacity;

        public void Write(int value)
        {
            if (count < capacity)
            {
                buffer[writeIndex++] = value;
                if (writeIndex >= capacity)
                {
                    writeIndex = 0;
                }

                count++;
            }
        }

        public int Read()
        {
            var value = 0;
            if (count > 0)
            {
                value = buffer[readIndex++];
                if (readIndex >= capacity)
                {
                    readIndex = 0;
                }

                count--;
            }

            return value;
        }

        public void Clear()
        {
            count = 0;
            readIndex = 0;
            writeIndex = 0;
        }

        public void SaveState(BinaryWriter writer)
        {
            writer.Write(count);
            writer.Write(readIndex);
            writer.Write(writeIndex);
            for (var i = 0; i < buffer.Length; i++)
            {
                writer.Write(buffer[i]);
            }
        }

        public void LoadState(BinaryReader reader)
        {
            count = reader.ReadInt32();
            readIndex = reader.ReadInt32();
            writeIndex = reader.ReadInt32();
            for (var i = 0; i < buffer.Length; i++)
            {
                buffer[i] = reader.ReadInt32();
            }
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(currentT);
        foreach (var ch in channels)
        {
            writer.Write(ch.Pointer);
            writer.Write(ch.Wr);
            writer.Write(ch.Vector);
            writer.Write(ch.NextReceiveInterrupt);
            writer.Write(ch.FirstData);
            writer.Write(ch.OverFlow);
            writer.Write(ch.UnderRun);
            writer.Write(ch.Abort);
            writer.Write(ch.Sync);
            writer.Write(ch.SyncBits);
            writer.Write(ch.TxClock);
            writer.Write(ch.TxIntervalT);
            writer.Write(ch.RxClock);
            writer.Write(ch.RxIntervalT);
            writer.Write(ch.TxDataBits);
            writer.Write(ch.TxBitsX2);
            writer.Write(ch.RxBitsX2);
            ch.Send.SaveState(writer);
            ch.Recv.SaveState(writer);
            ch.Rtmp.SaveState(writer);
            writer.Write(ch.ShiftRegister);
            writer.Write(ch.SendEventT);
            writer.Write(ch.RecvEventT);
            writer.Write(ch.ErrorInterrupt);
            writer.Write(ch.RecvInterruptCount);
            writer.Write(ch.StatusInterrupt);
            writer.Write(ch.SendInterrupt);
            writer.Write(ch.RequestInterrupt);
            writer.Write(ch.Affect);
            writer.Write(ch.Dcd);
            writer.Write(ch.Cts);
        }
    }

    internal void LoadState(BinaryReader reader)
    {
        currentT = reader.ReadDouble();
        foreach (var ch in channels)
        {
            ch.Pointer = reader.ReadInt32();
            reader.ReadExactly(ch.Wr);
            ch.Vector = reader.ReadByte();
            ch.NextReceiveInterrupt = reader.ReadBoolean();
            ch.FirstData = reader.ReadBoolean();
            ch.OverFlow = reader.ReadBoolean();
            ch.UnderRun = reader.ReadBoolean();
            ch.Abort = reader.ReadBoolean();
            ch.Sync = reader.ReadBoolean();
            ch.SyncBits = reader.ReadInt32();
            ch.TxClock = reader.ReadDouble();
            ch.TxIntervalT = reader.ReadDouble();
            ch.RxClock = reader.ReadDouble();
            ch.RxIntervalT = reader.ReadDouble();
            ch.TxDataBits = reader.ReadInt32();
            ch.TxBitsX2 = reader.ReadInt32();
            ch.RxBitsX2 = reader.ReadInt32();
            ch.Send.LoadState(reader);
            ch.Recv.LoadState(reader);
            ch.Rtmp.LoadState(reader);
            ch.ShiftRegister = reader.ReadInt32();
            ch.SendEventT = reader.ReadDouble();
            ch.RecvEventT = reader.ReadDouble();
            ch.ErrorInterrupt = reader.ReadBoolean();
            ch.RecvInterruptCount = reader.ReadInt32();
            ch.StatusInterrupt = reader.ReadBoolean();
            ch.SendInterrupt = reader.ReadBoolean();
            ch.RequestInterrupt = reader.ReadBoolean();
            ch.Affect = reader.ReadInt32();
            ch.Dcd = reader.ReadBoolean();
            ch.Cts = reader.ReadBoolean();
        }
    }
}
