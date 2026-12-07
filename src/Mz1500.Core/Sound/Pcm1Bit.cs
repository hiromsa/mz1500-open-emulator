namespace Mz1500.Core.Sound;

/// <summary>
/// One bit PCM sound source used for the MZ-1500 BEEP: the output of the 8253
/// channel 0, gated by 8255 port C bit 0, drives the speaker input.
/// The signal level is integrated at CPU T state precision, so every generated
/// sample reflects the exact duty cycle of the pulse train within its window.
/// When the signal does not change for a while (two frames) the output decays
/// to zero to suppress DC offset, like the reference implementation (pcm1bit.cpp).
/// The real speaker is driven through an AC coupled amplifier which blocks DC,
/// so a one pole high pass (dcCutHz) is applied to the output as well: without
/// it the frozen signal level at the end of a tone (8253 gate off holds OUT0
/// high, the PC0 mask holds it low) would be emitted as a full scale DC step
/// with a long tail, audible as a click every time the BEEP starts or stops.
/// The small built-in speaker also rolls off the higher harmonics of the raw
/// square wave, so a one pole low pass (speakerLpfHz, 2.5 kHz by default) is
/// applied as well: the duty integrator emits the fractionally positioned edge
/// as a single intermediate sample, and without the low pass that one-sample
/// step (a ~5-6 k jump next to the full scale edges) buzzes audibly ("buzzy"
/// tone). The low pass spreads that transition over a few samples like the
/// real speaker does. Keep dcCutHz low as well: a cut off close to the
/// tone period modulates the flat parts of the square wave (a ripple of about
/// 2*pi*fc/fs*peak per sample) which is audible as grittiness.
/// </summary>
public sealed class Pcm1Bit(
    double clockHz,
    int peakAmplitude = 8000,
    double staticThresholdTStates = 119472,
    double leftGain = 1.0,
    double rightGain = 1.0,
    double dcCutHz = 10.0,
    double speakerLpfHz = 2500.0) : ISoundChip
{
    private double tStatesPerSample = 1.0;
    private long samplesRendered;
    private double integratedT; // machine T state up to which the signal level was integrated
    private double positiveT; // T states the signal was high within the current sample window
    private double negativeT;
    private double lastSignalChangeT = double.NegativeInfinity;
    private int lastLevelLeft;
    private int lastLevelRight;
    private bool signal;

    // DC blocking filter state per channel: y[n] = x[n] - x[n-1] + R * y[n-1].
    private double dcFilterR = 1.0; // pole radius; 1.0 disables the filter
    private double prevDcInputLeft, prevDcOutputLeft;
    private double prevDcInputRight, prevDcOutputRight;

    // Speaker low pass state per channel: y[n] = y[n-1] + a * (x[n] - y[n-1]).
    private double lpfAlpha = 1.0; // 1.0 disables the filter (pass through)
    private double lpfLeft;
    private double lpfRight;
    private bool monitorMuted;
    private float monitorLevel;

    public string Name => "1-Bit PCM (BEEP)";

    /// <summary>Output gain of the left channel (1.0 = full level, runtime adjustable).</summary>
    public double LeftGain { get; set; } = leftGain;

    /// <summary>Output gain of the right channel (1.0 = full level, runtime adjustable).</summary>
    public double RightGain { get; set; } = rightGain;

    /// <summary>Current signal level of the speaker input.</summary>
    public bool Signal => signal;

    /// <summary>Number of signal transitions since the last reset (diagnostics).</summary>
    public long SignalChanges { get; private set; }

    /// <summary>Mutes (or unmutes) BEEP output for the sound monitor.</summary>
    public void SetMonitorMuted(bool muted) => monitorMuted = muted;

    /// <summary>Whether BEEP output is muted by the sound monitor.</summary>
    public bool IsMonitorMuted => monitorMuted;

    /// <summary>Peak BEEP output level (0-1) during the recent mixing batch, for meter displays.</summary>
    public float GetOutputLevel() => monitorLevel;

    /// <summary>
    /// Sets the speaker input signal level at the given machine T state.
    /// T states must be non-decreasing between calls.
    /// </summary>
    public void SetSignal(bool level, double tState)
    {
        if (level == signal)
        {
            return;
        }

        IntegrateTo(tState);
        signal = level;
        lastSignalChangeT = tState;
        SignalChanges++;
    }

    /// <summary>
    /// Fast-forwards the internal sample timeline without synthesizing intermediate
    /// samples (used when audio synthesis is suppressed during fast-forward).
    /// </summary>
    public void SkipTo(double tState)
    {
        if (tStatesPerSample > 0)
        {
            samplesRendered = (long)Math.Floor(tState / tStatesPerSample + 1e-9);
        }

        integratedT = tState;
        positiveT = negativeT = 0;
        lastSignalChangeT = double.NegativeInfinity;
        lastLevelLeft = lastLevelRight = 0;
        prevDcInputLeft = prevDcOutputLeft = 0;
        prevDcInputRight = prevDcOutputRight = 0;
        lpfLeft = lpfRight = 0;
        monitorLevel = 0f;
    }

    public void Reset()
    {
        samplesRendered = 0;
        integratedT = 0;
        positiveT = negativeT = 0;
        lastSignalChangeT = double.NegativeInfinity;
        lastLevelLeft = lastLevelRight = 0;
        signal = false;
        SignalChanges = 0;
        prevDcInputLeft = prevDcOutputLeft = 0;
        prevDcInputRight = prevDcOutputRight = 0;
        lpfLeft = lpfRight = 0;
        monitorLevel = 0f; // the monitor mute survives a machine reset
    }

    public void Initialize(int sampleRateHz)
    {
        tStatesPerSample = clockHz / sampleRateHz;
        dcFilterR = dcCutHz > 0 ? Math.Exp(-2.0 * Math.PI * dcCutHz / sampleRateHz) : 1.0;
        lpfAlpha = speakerLpfHz > 0 ? 1.0 - Math.Exp(-2.0 * Math.PI * speakerLpfHz / sampleRateHz) : 1.0;
    }

    public void Mix(Span<int> buffer, int sampleCount)
    {
        var batchPeak = 0;
        for (var i = 0; i < sampleCount; i++)
        {
            var windowEnd = (samplesRendered + 1) * tStatesPerSample;
            IntegrateTo(windowEnd);
            samplesRendered++;

            if (windowEnd - lastSignalChangeT < staticThresholdTStates)
            {
                // Active: the sample value is the duty cycle of the pulse train.
                var total = positiveT + negativeT;
                var level = total > 0
                    ? peakAmplitude * (positiveT - negativeT) / total
                    : signal ? peakAmplitude : -peakAmplitude;
                lastLevelLeft = (int)(level * LeftGain);
                lastLevelRight = (int)(level * RightGain);
            }
            else
            {
                // Static signal: fade the last level out to suppress DC offset.
                if (lastLevelLeft > 0)
                {
                    lastLevelLeft--;
                }
                else if (lastLevelLeft < 0)
                {
                    lastLevelLeft++;
                }

                if (lastLevelRight > 0)
                {
                    lastLevelRight--;
                }
                else if (lastLevelRight < 0)
                {
                    lastLevelRight++;
                }
            }

            positiveT = negativeT = 0;
            var dcLeft = ApplyDcBlock(lastLevelLeft, ref prevDcInputLeft, ref prevDcOutputLeft);
            var dcRight = ApplyDcBlock(lastLevelRight, ref prevDcInputRight, ref prevDcOutputRight);
            var outLeft = ApplySpeakerLpf(dcLeft, ref lpfLeft);
            var outRight = ApplySpeakerLpf(dcRight, ref lpfRight);
            if (!monitorMuted)
            {
                buffer[2 * i] += outLeft;
                buffer[2 * i + 1] += outRight;
                var peak = Math.Max(Math.Abs(outLeft), Math.Abs(outRight));
                if (peak > batchPeak)
                {
                    batchPeak = peak;
                }
            }
        }

        monitorLevel = monitorMuted || peakAmplitude <= 0
            ? 0f
            : Math.Clamp((float)batchPeak / peakAmplitude, 0f, 1f);
    }

    /// <summary>
    /// One pole DC blocking filter modelling the AC coupling of the speaker
    /// amplifier: y[n] = x[n] - x[n-1] + R * y[n-1] with R = exp(-2*pi*fc/fs).
    /// The cut off must stay low (10 Hz): higher values shorten the discharge
    /// transient after a frozen signal but modulate the square wave itself.
    /// </summary>
    private int ApplyDcBlock(int input, ref double prevInput, ref double prevOutput)
    {
        if (dcFilterR >= 1.0)
        {
            return input;
        }

        var output = input - prevInput + dcFilterR * prevOutput;
        prevInput = input;
        prevOutput = output;
        return (int)Math.Round(output);
    }

    /// <summary>
    /// One pole low pass modelling the limited bandwidth of the small built-in
    /// speaker: y[n] = y[n-1] + a * (x[n] - y[n-1]) with a = 1 - exp(-2*pi*fc/fs).
    /// It rolls off the harsh upper harmonics of the raw square wave.
    /// </summary>
    private int ApplySpeakerLpf(int input, ref double state)
    {
        if (lpfAlpha >= 1.0)
        {
            return input;
        }

        state += lpfAlpha * (input - state);
        return (int)Math.Round(state);
    }

    private void IntegrateTo(double tState)
    {
        if (tState <= integratedT)
        {
            return;
        }

        var delta = tState - integratedT;
        if (signal)
        {
            positiveT += delta;
        }
        else
        {
            negativeT += delta;
        }

        integratedT = tState;
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(samplesRendered);
        writer.Write(integratedT);
        writer.Write(positiveT);
        writer.Write(negativeT);
        writer.Write(lastSignalChangeT);
        writer.Write(lastLevelLeft);
        writer.Write(lastLevelRight);
        writer.Write(signal);
        writer.Write(SignalChanges);
        writer.Write(prevDcInputLeft);
        writer.Write(prevDcOutputLeft);
        writer.Write(prevDcInputRight);
        writer.Write(prevDcOutputRight);
        writer.Write(lpfLeft);
        writer.Write(lpfRight);
    }

    internal void LoadState(BinaryReader reader)
    {
        samplesRendered = reader.ReadInt64();
        integratedT = reader.ReadDouble();
        positiveT = reader.ReadDouble();
        negativeT = reader.ReadDouble();
        lastSignalChangeT = reader.ReadDouble();
        lastLevelLeft = reader.ReadInt32();
        lastLevelRight = reader.ReadInt32();
        signal = reader.ReadBoolean();
        SignalChanges = reader.ReadInt64();
        prevDcInputLeft = reader.ReadDouble();
        prevDcOutputLeft = reader.ReadDouble();
        prevDcInputRight = reader.ReadDouble();
        prevDcOutputRight = reader.ReadDouble();
        lpfLeft = reader.ReadDouble();
        lpfRight = reader.ReadDouble();
    }
}
