namespace Mz1500.Core.Io;

/// <summary>
/// Intel 8253 PIT of the MZ-1500, memory mapped at E004h-E007h.
/// Channel 0 is driven by a constant clock of CPU/4 (about 894.9 kHz) and generates
/// the BEEP tone (its output is ANDed with 8255 port C bit 0 before the speaker) and
/// the timer input of Z80 PIO port A bit 4. Channel 1 is clocked by the inverted video
/// BLANK signal (one falling edge per scanline, clocks 160-220) and channel 2 by the
/// channel 1 output (OUT1 AND 8255 PC2 -> Z80 /INT interrupt source).
/// Counting logic ported from the Common Source Code Project implementation (i8253.cpp):
/// external clock lines are level driven (WriteClockLine) and the count register is
/// loaded after the "delay" input clocks following a count write or gate rise have been
/// swallowed (delay = prev_in ? 2 : 1).
/// </summary>
public sealed class I8253(double channel0ClockHz, double cpuClockHz) : IMemoryMappedDevice
{
    private static readonly int[] ModeTable = [0, 1, 2, 3, 4, 5, 2, 3];

    private readonly Counter[] counters =
    [
        new(), new(), new(),
    ];
    private readonly double pulsesPerTState = channel0ClockHz / cpuClockHz;

    private long lastTState;
    private double clockAccumulator; // fractional channel 0 pulses
    private double knownT; // machine time of the last AdvanceTo
    private double currentPulseT; // machine time of the pulse being processed

    /// <summary>Raised when a counter output changes: (channel, level, machine T state).</summary>
    public event Action<int, bool, double>? OutputChanged;

    public bool HandlesAddress(int address) => address is >= 0xE004 and <= 0xE007;

    /// <summary>Resets the chip to its power-on register state.</summary>
    public void Reset()
    {
        foreach (var counter in counters)
        {
            counter.Reset();
        }

        lastTState = 0;
        clockAccumulator = 0;
        knownT = 0;
    }

    /// <summary>Current output level of a counter (0-2).</summary>
    public bool GetOutput(int channel) => counters[channel].Out;

    /// <summary>Sets the GATE input of a counter (high while counting on the MZ-1500).</summary>
    public void SetGate(int channel, bool on)
    {
        var counter = counters[channel];
        var previous = counter.Gate;
        counter.Gate = on;
        if (previous && !on)
        {
            if (counter.Mode is not (1 or 5))
            {
                counter.Started = false;
            }

            if (counter.Mode is 2 or 3)
            {
                SetOutput(channel, true);
            }
        }
        else if (!previous && on)
        {
            // Reference i8253.cpp input_gate: restart the count; the count
            // register is loaded after one input clock has been swallowed
            // (delay = 1) in all modes except 0 and 4.
            if (counter.Mode is not (0 or 4))
            {
                counter.DelayClocks = 1;
            }

            counter.Started = true; // start_count (gate is high here)
            if (counter.Mode == 1)
            {
                SetOutput(channel, false);
            }
        }
    }

    /// <summary>
    /// Advances the channel 0 constant clock to the given machine T state.
    /// Output changes are reported with the exact T state of the responsible pulse.
    /// </summary>
    public void AdvanceTo(long tState)
    {
        if (tState <= lastTState)
        {
            return;
        }

        var startAccumulator = clockAccumulator;
        clockAccumulator += (tState - lastTState) * pulsesPerTState;
        var pulses = (int)clockAccumulator;
        clockAccumulator -= pulses;
        var startT = (double)lastTState;
        lastTState = tState;
        knownT = tState;

        var counter = counters[0];
        if (!counter.Started || !counter.Gate)
        {
            return;
        }

        for (var i = 0; i < pulses; i++)
        {
            currentPulseT = startT + (i + 1 - startAccumulator) / pulsesPerTState;
            InputPulse(0, counter, currentPulseT);
        }
    }

    /// <summary>
    /// Drives the external clock input line of a counter (channels 1 and 2).
    /// Mirrors the reference write_signal: the counter is clocked by the
    /// falling edge (High -> Low) of the line, and the current level is
    /// remembered to compute the delay after a count write (prev_in).
    /// The level is updated before the counter is clocked: an interrupt
    /// handler re-arming the counter runs after the edge has completed
    /// (at the next instruction boundary), so it must see the new level.
    /// </summary>
    public void WriteClockLine(int channel, bool level, double tState)
    {
        var counter = counters[channel];
        var previous = counter.PrevClockLine;
        counter.PrevClockLine = level;
        if (previous && !level)
        {
            InputPulse(channel, counter, tState);
        }
    }

    public byte Read(int address)
    {
        var channel = address & 3;
        if (channel > 2)
        {
            return 0xFF;
        }

        var counter = counters[channel];

        // If not latched, latch the current count on first read.
        if (!counter.CountLatched && !counter.LowReadPending && !counter.HighReadPending)
        {
            counter.Latch = (ushort)counter.Count;
            counter.CountLatched = true;
            SetReadOrder(counter);
        }

        if (counter.LowReadPending)
        {
            counter.LowReadPending = false;
            if (!counter.HighReadPending)
            {
                counter.CountLatched = false;
            }

            return (byte)(counter.Latch & 0xFF);
        }

        if (counter.HighReadPending)
        {
            counter.HighReadPending = false;
            counter.CountLatched = false;
            return (byte)((counter.Latch >> 8) & 0xFF);
        }

        return 0xFF;
    }

    public void Write(int address, byte value)
    {
        var channel = address & 3;
        if (channel > 2)
        {
            WriteControl(value);
            return;
        }

        var counter = counters[channel];
        if (!counter.LowWritePending && !counter.HighWritePending)
        {
            counter.LowWritePending = (counter.ControlRegister & 0x10) != 0;
            counter.HighWritePending = (counter.ControlRegister & 0x20) != 0;
        }

        if (counter.LowWritePending)
        {
            counter.CountRegister = value;
            counter.LowWritePending = false;
        }
        else if (counter.HighWritePending)
        {
            if ((counter.ControlRegister & 0x30) == 0x20)
            {
                counter.CountRegister = (ushort)(value << 8);
            }
            else
            {
                counter.CountRegister |= (ushort)(value << 8);
            }

            counter.HighWritePending = false;
        }

        // Apply the count when the byte sequence of the access mode is complete.
        if (!counter.LowWritePending && !counter.HighWritePending)
        {
            CountWritten(channel, counter);
        }
    }

    /// <summary>
    /// Applies a completed count register write. Reference i8253.cpp write_io8:
    /// the output level is set first (low for mode 0, high otherwise). Mode 0/4
    /// counters always restart with the new count; mode 2/3 counters only start
    /// if they are not running yet (a running counter picks the new count up at
    /// the next reload). The count register itself is loaded after the first
    /// input clocks have been swallowed: delay = prev_in ? 2 : 1, where prev_in
    /// is the current level of the clock input line.
    /// </summary>
    private void CountWritten(int channel, Counter counter)
    {
        SetOutput(channel, counter.Mode != 0);
        if (counter.Mode is 0 or 4)
        {
            // restart with new count
            counter.DelayClocks = counter.PrevClockLine ? 2 : 1;
            counter.Started = counter.Gate;
        }
        else if (counter.Mode is 2 or 3 && !counter.Started)
        {
            // start with new counter after the current count is finished
            counter.DelayClocks = counter.PrevClockLine ? 2 : 1;
            counter.Started = counter.Gate;
        }

        // Modes 1/5 wait for the gate trigger before counting.
    }

    private void WriteControl(byte value)
    {
        var channel = (value >> 6) & 3;
        if (channel > 2)
        {
            return; // read-back command not supported by the 8253
        }

        var counter = counters[channel];
        if ((value & 0x30) != 0)
        {
            counter.ControlRegister = value;
            counter.Mode = ModeTable[(value >> 1) & 7];
            counter.CountLatched = false;
            counter.LowReadPending = counter.HighReadPending = false;
            counter.LowWritePending = counter.HighWritePending = false;
            counter.CountRegister = 0;
            counter.Started = false;
            SetOutput(channel, counter.Mode != 0);
        }
        else if (!counter.CountLatched)
        {
            // Counter latch command.
            counter.Latch = (ushort)counter.Count;
            counter.CountLatched = true;
            SetReadOrder(counter);
        }
    }

    /// <summary>
    /// Clocks one falling edge into a counter, updating its output level
    /// (reference i8253.cpp input_clock with clock = 1). The counter only
    /// runs while Started; while DelayClocks is pending the input clocks are
    /// swallowed and the count register is loaded on the last one.
    /// </summary>
    private void InputPulse(int channel, Counter counter, double tState)
    {
        if (!counter.Started)
        {
            return;
        }

        if (counter.DelayClocks > 0)
        {
            counter.DelayClocks--;
            if (counter.DelayClocks == 0)
            {
                // the count register reaches the counter
                counter.Count = CountValue(counter);
            }

            return;
        }

        counter.Count--;
        var reload = CountValue(counter);
        if (counter.Mode == 3)
        {
            // Square wave generator: output is high in the first half of the period.
            SetOutput(channel, counter.Count > (reload >> 1), tState);
            if (counter.Count <= 0)
            {
                counter.Count += reload;
                SetOutput(channel, counter.Count > (reload >> 1), tState);
            }
        }
        else
        {
            if (counter.Count <= 1 && counter.Mode is 2 or 4 or 5)
            {
                SetOutput(channel, false, tState);
            }

            if (counter.Count <= 0)
            {
                // The counter state is updated BEFORE the output rises: the
                // OutputChanged event triggers the interrupt handling of the
                // machine synchronously, and a handler that re-arms this
                // counter (Started = true, new delay) must not be overwritten
                // afterwards (reference input_clock performs its state changes
                // before the interrupt can be taken at the next instruction).
                if (counter.Mode is 2 or 3)
                {
                    counter.Count += reload;
                }
                else
                {
                    // One shot modes stop after terminal count.
                    counter.Started = false;
                    counter.Count = 0x10000;
                }

                SetOutput(channel, true, tState);
            }
        }
    }

    private void SetOutput(int channel, bool level) => SetOutput(channel, level, knownT);

    private void SetOutput(int channel, bool level, double tState)
    {
        var counter = counters[channel];
        if (counter.Out == level)
        {
            return;
        }

        counter.Out = level;
        OutputChanged?.Invoke(channel, level, tState);
    }

    private static void SetReadOrder(Counter counter)
    {
        counter.LowReadPending = (counter.ControlRegister & 0x10) != 0;
        counter.HighReadPending = (counter.ControlRegister & 0x20) != 0;
    }

    private static int CountValue(Counter counter) => counter.CountRegister switch
    {
        0 => 0x10000,
        1 when counter.Mode == 3 => 0x10001, // mode 3 with count 1 keeps the output high
        _ => counter.CountRegister,
    };

    private sealed class Counter
    {
        public byte ControlRegister;
        public int Mode = 3;
        public ushort CountRegister;
        public int Count = 0x10000; // live counter value
        public int DelayClocks; // input clocks swallowed after a count write/gate rise
        public ushort Latch;
        public bool CountLatched;
        public bool LowReadPending;
        public bool HighReadPending;
        public bool LowWritePending;
        public bool HighWritePending;
        public bool Started;
        public bool Gate = true;
        public bool PrevClockLine; // level of the external clock input line (prev_in)
        public bool Out = true;

        public void Reset()
        {
            ControlRegister = 0x34; // mode 3, read/write least+most significant byte
            Mode = 3;
            CountRegister = 0;
            Count = 0x10000;
            DelayClocks = 0;
            Latch = 0;
            CountLatched = false;
            LowReadPending = HighReadPending = false;
            LowWritePending = HighWritePending = false;
            Started = false;
            Gate = true;
            PrevClockLine = false;
            Out = true;
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(lastTState);
        writer.Write(clockAccumulator);
        writer.Write(knownT);
        writer.Write(currentPulseT);
        foreach (var counter in counters)
        {
            writer.Write(counter.ControlRegister);
            writer.Write(counter.Mode);
            writer.Write(counter.CountRegister);
            writer.Write(counter.Count);
            writer.Write(counter.DelayClocks);
            writer.Write(counter.Latch);
            writer.Write(counter.CountLatched);
            writer.Write(counter.LowReadPending);
            writer.Write(counter.HighReadPending);
            writer.Write(counter.LowWritePending);
            writer.Write(counter.HighWritePending);
            writer.Write(counter.Started);
            writer.Write(counter.Gate);
            writer.Write(counter.PrevClockLine);
            writer.Write(counter.Out);
        }
    }

    internal void LoadState(BinaryReader reader)
    {
        lastTState = reader.ReadInt64();
        clockAccumulator = reader.ReadDouble();
        knownT = reader.ReadDouble();
        currentPulseT = reader.ReadDouble();
        foreach (var counter in counters)
        {
            counter.ControlRegister = reader.ReadByte();
            counter.Mode = reader.ReadInt32();
            counter.CountRegister = reader.ReadUInt16();
            counter.Count = reader.ReadInt32();
            counter.DelayClocks = reader.ReadInt32();
            counter.Latch = reader.ReadUInt16();
            counter.CountLatched = reader.ReadBoolean();
            counter.LowReadPending = reader.ReadBoolean();
            counter.HighReadPending = reader.ReadBoolean();
            counter.LowWritePending = reader.ReadBoolean();
            counter.HighWritePending = reader.ReadBoolean();
            counter.Started = reader.ReadBoolean();
            counter.Gate = reader.ReadBoolean();
            counter.PrevClockLine = reader.ReadBoolean();
            counter.Out = reader.ReadBoolean();
        }
    }
}
