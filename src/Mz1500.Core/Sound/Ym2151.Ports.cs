using Mz1500.Core.Sound.Fm;
using Mz1500.Core.State;

namespace Mz1500.Core.Sound;

/// <summary>Port access, register protocol and timing of <see cref="Ym2151"/>.</summary>
public sealed partial class Ym2151
{
    /// <summary>Writes the address (register select) port (0708h).</summary>
    public void WriteAddress(byte value) => address = value;

    /// <summary>Writes the data port (0709h): programs the latched register.</summary>
    public void WriteData(byte value)
    {
        SetRegister(address, value);
        UpdateInterrupt();
        busy = true;
        busyStartTState = CurrentTState();
    }

    /// <summary>
    /// Reads the status port (0709h): timer flags plus the busy bit while a
    /// register write is still being processed (8 microseconds).
    /// </summary>
    public int ReadStatus()
    {
        UpdateInterrupt();
        var status = opm.Status;
        if (busy)
        {
            // Reference implementation uses an 8 microsecond busy window.
            if (CurrentTState() - busyStartTState < busyTStates)
            {
                status |= 0x80;
            }

            busy = false;
        }

        return status;
    }

    /// <summary>Reads back the last value written to a register (debug aid).</summary>
    public bool TryGetRegister(int register, out byte value)
    {
        var written = register < 0x100 && registerWritten[register];
        value = written ? registerData[register] : (byte)0;
        return written;
    }

    /// <summary>Side-effect-free status read for debugger inspection.</summary>
    public byte PeekStatus() => opm.Status;

    /// <summary>Last KeyOn operator mask (bits 0-3 = M1/C1/M2/C2) for channel 0-7.</summary>
    public byte GetKeyOnMask(int channel) => keyOnMasks[channel & 7];

    /// <summary>Mutes (or unmutes) an FM channel (0-7) for the sound monitor.</summary>
    public void SetChannelMuted(int channel, bool muted) => opm.SetChannelMuted(channel, muted);

    /// <summary>Whether an FM channel (0-7) is muted by the sound monitor.</summary>
    public bool IsChannelMuted(int channel) => opm.IsChannelMuted(channel);

    /// <summary>Peak output level (0-1) of an FM channel (0-7) during the recent mixing batch.</summary>
    public float GetChannelLevel(int channel) => Enabled ? opm.GetChannelLevel(channel) : 0f;

    /// <summary>Manually advances the internal timers (for deterministic testing).</summary>
    public void AdvanceChipClocks(int clocks)
    {
        if (clocks > 0)
        {
            opm.AdvanceTimers(clocks);
            UpdateInterrupt();
        }
    }

    /// <inheritdoc />
    public void Initialize(int sampleRateHz)
    {
        this.sampleRateHz = sampleRateHz;
        chipClocksPerSample = ComputeChipClocksPerSample(chipClockHz, sampleRateHz);
        chipClockAccum = 0;
        nativeClockAccum = 0;
        prevLeft = 0;
        prevRight = 0;
        currLeft = 0;
        currRight = 0;
        opm.Reset();
    }

    /// <inheritdoc />
    public void Reset()
    {
        opm.Reset();
        Array.Clear(registerWritten);
        Array.Clear(registerData);
        Array.Clear(keyOnMasks);
        chipClockAccum = 0;
        nativeClockAccum = 0;
        prevLeft = 0;
        prevRight = 0;
        currLeft = 0;
        currRight = 0;
        busy = false;
        UpdateInterrupt();
    }

    /// <inheritdoc />
    public void Mix(Span<int> buffer, int sampleCount)
    {
        if (sampleCount <= 0)
        {
            return;
        }

        opm.ClearBatchPeaks();
        for (var i = 0; i < sampleCount; i++)
        {
            // Advance timers and native 64-clock OPM synthesis with output-sample
            // granularity, then linearly interpolate to the host sample rate.
            chipClockAccum += chipClocksPerSample;
            var clocks = (int)(chipClockAccum >> ChipClockFixedBits);
            if (clocks > 0)
            {
                chipClockAccum -= (long)clocks << ChipClockFixedBits;
                opm.AdvanceTimers(clocks);
                UpdateInterrupt();

                nativeClockAccum += clocks;
                while (nativeClockAccum >= OpmEngine.ChipClocksPerSample)
                {
                    nativeClockAccum -= OpmEngine.ChipClocksPerSample;
                    prevLeft = currLeft;
                    prevRight = currRight;
                    opm.GenerateSample(out currLeft, out currRight);
                }
            }

            var sampleL = prevLeft + (((currLeft - prevLeft) * nativeClockAccum) >> 6);
            var sampleR = prevRight + (((currRight - prevRight) * nativeClockAccum) >> 6);
            buffer[i * 2] += (sampleL * volumeFixed) >> VolumeFixedBits;
            buffer[i * 2 + 1] += (sampleR * volumeFixed) >> VolumeFixedBits;
        }

        opm.UpdateChannelLevels();
    }

    private static long ComputeChipClocksPerSample(int clockHz, int rateHz) =>
        (((long)clockHz << ChipClockFixedBits) + (rateHz / 2)) / rateHz;

    private void SetRegister(int register, byte value)
    {
        if (register >= 0x100)
        {
            return;
        }

        opm.Write(register, value);
        registerWritten[register] = true;
        registerData[register] = value;
        if (register == 0x08)
        {
            keyOnMasks[value & 7] = (byte)((value >> 3) & 0x0F);
        }

        RegisterWritten?.Invoke((byte)register, value);
    }

    private void UpdateInterrupt()
    {
        var value = opm.IrqRequested;
        if (value == irq)
        {
            return;
        }

        irq = value;
        IrqChanged?.Invoke(value);
    }

    private long CurrentTState() => clockProvider?.Invoke() ?? 0;

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(Enabled);
        writer.Write(chipClockHz);
        for (var i = 0; i < registerWritten.Length; i++)
        {
            writer.Write(registerWritten[i]);
        }

        writer.Write(registerData);
        writer.Write(address);
        writer.Write(chipClockAccum);
        writer.Write(nativeClockAccum);
        writer.Write(prevLeft);
        writer.Write(prevRight);
        writer.Write(currLeft);
        writer.Write(currRight);
        writer.Write(busyStartTState);
        writer.Write(busy);
        writer.Write(irq);
        opm.SaveState(writer);
    }

    internal void LoadState(BinaryReader reader)
    {
        Enabled = reader.ReadBoolean();
        var loadedClockHz = reader.ReadInt32();
        SetChipClock(loadedClockHz);
        for (var i = 0; i < registerWritten.Length; i++)
        {
            registerWritten[i] = reader.ReadBoolean();
        }

        reader.ReadExactly(registerData);
        address = reader.ReadByte();
        chipClockAccum = reader.ReadInt64();
        nativeClockAccum = reader.ReadInt32();
        prevLeft = reader.ReadInt32();
        prevRight = reader.ReadInt32();
        currLeft = reader.ReadInt32();
        currRight = reader.ReadInt32();
        busyStartTState = reader.ReadInt64();
        busy = reader.ReadBoolean();
        irq = reader.ReadBoolean();
        opm.LoadState(reader);
    }
}
