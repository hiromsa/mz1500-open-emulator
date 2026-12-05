namespace Mz1500.Core.Sound;

/// <summary>
/// Wavetable variant of the DCSG: the three tone generators are replaced by
/// 32-bit phase accumulators (wrapping at 2^32) that loop a hardcoded 32-sample
/// wave table at the frequency of the programmed divider, with linear
/// interpolation between the table entries. The frequency relation of the
/// stock chip (clock / (32 * divider)) is kept, so existing software plays in
/// tune. The noise channel keeps the original 15-bit LFSR generator of the
/// SN76489AN, which is what game sound effects and drum parts are built on.
/// </summary>
public sealed class WavetableDcsg(
    double clockHz,
    int peakAmplitude = 8000,
    double leftGain = 1.0,
    double rightGain = 1.0) : DcsgChipBase(clockHz, peakAmplitude, leftGain, rightGain)
{
    private const int PhaseBits = 32;
    private const int TableBits = 5; // 32 samples per wave table
    private const int FractionBits = 15;

    private readonly uint[] phaseSteps = new uint[3];
    private readonly uint[] phases = new uint[3];
    private readonly DcsgWaveform[] waveforms =
        [DcsgWaveform.RoundedSaw, DcsgWaveform.RoundedSaw, DcsgWaveform.RoundedSaw];
    private readonly sbyte[][] tables =
        [DcsgWaveformTable.GetTable(DcsgWaveform.RoundedSaw),
         DcsgWaveformTable.GetTable(DcsgWaveform.RoundedSaw),
         DcsgWaveformTable.GetTable(DcsgWaveform.RoundedSaw)];
    private int sampleRateHz;

    public override string Name => "Wavetable DCSG";

    /// <summary>Sets the wave table of all three tone channels.</summary>
    public void SetWaveform(DcsgWaveform waveform)
    {
        for (var channel = 0; channel < 3; channel++)
        {
            SetWaveform(channel, waveform);
        }
    }

    /// <summary>Sets the wave table of one tone channel (0-2).</summary>
    public void SetWaveform(int channel, DcsgWaveform waveform)
    {
        waveforms[channel] = waveform;
        tables[channel] = DcsgWaveformTable.GetTable(waveform);
    }

    /// <summary>Current wave table of a tone channel (0-2).</summary>
    public DcsgWaveform GetWaveform(int channel) => waveforms[channel];

    public override void Initialize(int sampleRateHz)
    {
        base.Initialize(sampleRateHz);
        this.sampleRateHz = sampleRateHz;
        for (var channel = 0; channel < 3; channel++)
        {
            RecalculatePhaseStep(channel);
        }
    }

    protected override void UpdateTonePeriod(int channel)
    {
        base.UpdateTonePeriod(channel);
        if (sampleRateHz > 0)
        {
            RecalculatePhaseStep(channel);
        }
    }

    public override void CopyStateFrom(DcsgChipBase source)
    {
        base.CopyStateFrom(source); // rebuilds the phase steps via OnStateCopied
        if (source is WavetableDcsg other)
        {
            Array.Copy(other.phases, phases, phases.Length);
        }
    }

    protected override void OnStateCopied()
    {
        for (var channel = 0; channel < 3; channel++)
        {
            RecalculatePhaseStep(channel);
        }
    }

    public override void Mix(Span<int> buffer, int sampleCount)
    {
        Array.Clear(BatchPeaks);
        for (var i = 0; i < sampleCount; i++)
        {
            var sumLeft = 0;
            var sumRight = 0;

            // Tone channels 0-2: 32 bit phase accumulator looping the wave table.
            for (var j = 0; j < 3; j++)
            {
                var channel = Channels[j];
                var volume = channel.Volume;

                // The phase keeps running while silent, so the waveform does
                // not restart on every attenuation / mute change.
                phases[j] += phaseSteps[j];
                if (MutedChannels[j] || volume == 0)
                {
                    continue;
                }

                var table = tables[j];
                var index = (int)(phases[j] >> (PhaseBits - TableBits)); // top 5 bits → 0-31
                var fraction = (int)((phases[j] >> (PhaseBits - TableBits - FractionBits))
                    & ((1 << FractionBits) - 1));
                var next = (index + 1) & (DcsgWaveformTable.Length - 1);

                // Linear interpolation between the neighbouring entries, scaled
                // by the attenuator volume, in fixed point (15 fraction bits * 7 value bits).
                var interpolated = (table[index] << FractionBits) + (table[next] - table[index]) * fraction;
                var sample = (int)(((long)interpolated * volume + (1 << (FractionBits + 6))) >> (FractionBits + 7));
                if (sample > BatchPeaks[j])
                {
                    BatchPeaks[j] = sample;
                }

                sumLeft += (int)(sample * LeftGain);
                sumRight += (int)(sample * RightGain);
            }

            // Noise channel: the original LFSR generator of the SN76489AN.
            var noise = Channels[3];
            if (!MutedChannels[3] && noise.Volume != 0)
            {
                var previousSignal = noise.Signal;
                var previousCount = noise.Count;
                noise.Count -= Diff;
                if (noise.Count < 0)
                {
                    noise.Count += noise.Period << 8;
                    AdvanceNoise();
                }

                // Linear interpolation of the edge sample for reduced aliasing.
                var sample = previousSignal != noise.Signal && previousCount < Diff
                    ? noise.Volume * (2 * previousCount - Diff) / Diff
                    : noise.Volume;
                if (sample > BatchPeaks[3])
                {
                    BatchPeaks[3] = sample;
                }

                var signed = previousSignal ? sample : -sample;
                sumLeft += (int)(signed * LeftGain);
                sumRight += (int)(signed * RightGain);
            }

            buffer[2 * i] += sumLeft;
            buffer[2 * i + 1] += sumRight;
        }

        UpdateChannelLevels();
    }

    private void RecalculatePhaseStep(int channel)
    {
        // The stock DCSG tone frequency: clock / (32 * divider). The phase step
        // maps one output sample onto the 32 bit phase circle (wrapping at 2^32).
        var frequency = ClockHz / (32.0 * Channels[channel].Period);
        phaseSteps[channel] = unchecked((uint)(frequency / sampleRateHz * 4294967296.0 + 0.5));
    }

    internal void SavePhases(BinaryWriter writer)
    {
        for (var i = 0; i < phases.Length; i++)
        {
            writer.Write(phases[i]);
        }
    }

    internal void LoadPhases(BinaryReader reader)
    {
        for (var i = 0; i < phases.Length; i++)
        {
            phases[i] = reader.ReadUInt32();
        }
    }
}
