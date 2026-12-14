namespace Mz1500.Core.Sound;

/// <summary>
/// Common core of the MZ-1500 DCSG chips (SN76489AN): the write-only latch
/// protocol, the 16-step logarithmic attenuator (2 dB per step), the tone /
/// noise channel state and the sound monitor bookkeeping (per channel mute
/// switches and meter levels). The tone generation itself is implemented by
/// the derived classes: <see cref="Sn76489An"/> keeps the original flip-flop
/// square wave (stock machine sound), while <see cref="WavetableDcsg"/>
/// replaces the three tone generators with phase accumulators reading fixed
/// wave tables. Ported from the Common Source Code Project (sn76489an.cpp).
/// </summary>
public abstract class DcsgChipBase : ISoundChip
{
    // SN76489A(N) noise generator: 15-bit shift register (bits 16..2 in a 17-bit space),
    // tapping bit 2 (mask 0x04) and bit 3 (mask 0x08) with feedback into bit 16 (0x10000).
    protected const uint NoiseFeedback = 0x10000;
    protected const int NoiseDestinationTap = 2;
    protected const int NoiseSourceTap = 3;

    protected readonly ChannelState[] Channels = [new(), new(), new(), new()];
    protected readonly ushort[] Registers = new ushort[8];
    protected readonly int[] AmplitudeTable = new int[16];
    protected readonly bool[] MutedChannels = new bool[4]; // monitor mute (Solo / Mute switch)
    protected readonly int[] BatchPeaks = new int[4]; // scratch peak per channel, per Mix batch
    protected readonly float[] ChannelLevels = new float[4]; // meter level 0-1 of the last batch
    private readonly int peakAmplitude;

    protected int LatchIndex;
    protected uint NoiseGenerator = NoiseFeedback;
    protected int Diff; // counter decrement per sample, in 1/16 clock units

    /// <summary>Chip input clock in Hz (the CPU clock of the MZ-1500).</summary>
    protected double ClockHz { get; }

    public abstract string Name { get; }

    /// <summary>Output gain of the left channel (1.0 = full level, runtime adjustable).</summary>
    public double LeftGain { get; set; }

    /// <summary>Output gain of the right channel (1.0 = full level, runtime adjustable).</summary>
    public double RightGain { get; set; }

    protected DcsgChipBase(
        double clockHz,
        int peakAmplitude = 8000,
        double leftGain = 1.0,
        double rightGain = 1.0)
    {
        ClockHz = clockHz;
        this.peakAmplitude = peakAmplitude;
        LeftGain = leftGain;
        RightGain = rightGain;
    }

    /// <summary>Writes one byte to the data port (latch/command or second data byte).</summary>
    public void WriteData(byte value)
    {
        if ((value & 0x80) != 0)
        {
            LatchIndex = (value >> 4) & 7;
            switch (LatchIndex)
            {
                case 0 or 2 or 4: // tone frequency, low 4 bits
                    Registers[LatchIndex] = (ushort)((Registers[LatchIndex] & 0x3F0) | (value & 0x0F));
                    UpdateTonePeriod(LatchIndex >> 1);
                    break;
                case 1 or 3 or 5 or 7: // tone/noise attenuation
                    Registers[LatchIndex] = (ushort)(value & 0x0F);
                    Channels[LatchIndex >> 1].Volume = AmplitudeTable[value & 0x0F];
                    break;
                case 6: // noise: feedback mode and shift rate
                    Registers[6] = value;
                    var rate = value & 3;
                    Channels[3].Period = rate == 3 ? Channels[2].Period << 1 : 1 << (rate + 5);
                    NoiseGenerator = NoiseFeedback;
                    Channels[3].Signal = false;
                    break;
            }
        }
        else
        {
            switch (LatchIndex & 7)
            {
                case 0 or 2 or 4: // tone frequency, high 6 bits
                    Registers[LatchIndex] = (ushort)((Registers[LatchIndex] & 0x0F) | ((value << 4) & 0x3F0));
                    UpdateTonePeriod(LatchIndex >> 1);
                    break;
            }
        }
    }

    public virtual void Reset()
    {
        for (var i = 0; i < 4; i++)
        {
            Channels[i].Count = 0;
            Channels[i].Period = 1;
            Channels[i].Volume = 0;
            Channels[i].Signal = false;
        }

        for (var i = 0; i < 8; i += 2)
        {
            Registers[i] = 0;
            Registers[i + 1] = 0x0F; // attenuation 15 = silent
        }

        NoiseGenerator = NoiseFeedback;
        Array.Clear(ChannelLevels); // the monitor mutes survive a machine reset
    }

    public virtual void Initialize(int sampleRateHz)
    {
        double amplitude = peakAmplitude;
        for (var i = 0; i < 15; i++)
        {
            AmplitudeTable[i] = (int)amplitude;
            amplitude /= 1.258925412; // -2 dB per attenuation step
        }

        AmplitudeTable[15] = 0;
        Diff = (int)(16.0 * ClockHz / sampleRateHz + 0.5);
    }

    public abstract void Mix(Span<int> buffer, int sampleCount);

    /// <summary>
    /// Copies the chip state (registers, channel periods and volumes, noise
    /// generator) from another chip, so switching between the retro and the
    /// wavetable DCSG does not interrupt a playing song.
    /// </summary>
    public virtual void CopyStateFrom(DcsgChipBase source)
    {
        Array.Copy(source.Registers, Registers, Registers.Length);
        LatchIndex = source.LatchIndex;
        NoiseGenerator = source.NoiseGenerator;
        for (var i = 0; i < Channels.Length; i++)
        {
            Channels[i].Count = source.Channels[i].Count;
            Channels[i].Period = source.Channels[i].Period;
            Channels[i].Volume = source.Channels[i].Volume;
            Channels[i].Signal = source.Channels[i].Signal;
        }

        // Rebuild the derived phase state without touching the copied periods
        // (the reset state deliberately keeps period 1 while the registers are
        // still zero, and that exact state must be reproduced as well).
        OnStateCopied();
    }

    /// <summary>Hook for derived classes to rebuild their derived phase state
    /// (e.g. the phase step) after the base state has been copied.</summary>
    protected virtual void OnStateCopied()
    {
    }

    /// <summary>Mutes (or unmutes) a channel (0-3) for the sound monitor.</summary>
    public void SetChannelMuted(int channel, bool muted) => MutedChannels[channel] = muted;

    /// <summary>Whether the channel (0-3) is muted by the sound monitor.</summary>
    public bool IsChannelMuted(int channel) => MutedChannels[channel];

    /// <summary>Peak output level of a channel (0-3) during the recent mixing
    /// (0-1 relative to the loudest attenuation step), for meter displays.</summary>
    public float GetChannelLevel(int channel) => ChannelLevels[channel];

    /// <summary>Current tone period (10-bit divider, 0 is used as 0x400) of a tone channel (0-2).</summary>
    public int GetTonePeriod(int channel) => Channels[channel].Period;

    /// <summary>Current attenuation (0 = loudest, 15 = silent) of a channel (0-3).</summary>
    public int GetAttenuation(int channel) => Registers[channel * 2 + 1];

    /// <summary>Raw register value (0-7: tone/attenuation/noise) for debugger inspection.</summary>
    public int GetRegisterValue(int index) => Registers[index & 7];

    protected virtual void UpdateTonePeriod(int channel)
    {
        var period = Registers[channel * 2];
        Channels[channel].Period = period != 0 ? period : 0x400;
        if (channel == 2 && (Registers[6] & 3) == 3)
        {
            // Noise rate 3 follows the channel 2 tone period.
            Channels[3].Period = Channels[2].Period << 1;
        }
    }

    protected void AdvanceNoise()
    {
        var feedback = (int)((NoiseGenerator >> NoiseDestinationTap) & 1);
        if ((Registers[6] & 4) != 0)
        {
            // White noise: XOR of both taps; periodic noise uses the destination tap only.
            feedback ^= (int)((NoiseGenerator >> NoiseSourceTap) & 1);
        }

        NoiseGenerator >>= 1;
        if (feedback != 0)
        {
            NoiseGenerator |= NoiseFeedback;
        }

        Channels[3].Signal = (NoiseGenerator & 1) != 0;
    }

    /// <summary>Updates the meter levels with the peaks of the finished mixing
    /// batch (0-1, relative to the loudest attenuation step). Muted channels stay at zero.</summary>
    protected void UpdateChannelLevels()
    {
        var fullScale = AmplitudeTable[0];
        if (fullScale <= 0)
        {
            return;
        }

        for (var j = 0; j < 4; j++)
        {
            ChannelLevels[j] = (float)BatchPeaks[j] / fullScale;
        }
    }

    protected sealed class ChannelState
    {
        public int Count; // phase counter in 1/16 clock units
        public int Period; // half period in clocks (<< 8 when loaded into Count)
        public int Volume;
        public bool Signal;
    }

    internal virtual void SaveState(BinaryWriter writer)
    {
        for (var i = 0; i < Registers.Length; i++)
        {
            writer.Write(Registers[i]);
        }

        writer.Write(LatchIndex);
        writer.Write(NoiseGenerator);
        foreach (var ch in Channels)
        {
            writer.Write(ch.Count);
            writer.Write(ch.Period);
            writer.Write(ch.Volume);
            writer.Write(ch.Signal);
        }
    }

    internal virtual void LoadState(BinaryReader reader)
    {
        for (var i = 0; i < Registers.Length; i++)
        {
            Registers[i] = reader.ReadUInt16();
        }

        LatchIndex = reader.ReadInt32();
        NoiseGenerator = reader.ReadUInt32();
        foreach (var ch in Channels)
        {
            ch.Count = reader.ReadInt32();
            ch.Period = reader.ReadInt32();
            ch.Volume = reader.ReadInt32();
            ch.Signal = reader.ReadBoolean();
        }

        OnStateCopied();
    }
}
