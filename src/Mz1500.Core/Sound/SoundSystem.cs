using Mz1500.Core.Capture;
using Mz1500.Core.Machine;
using Mz1500.Core.Sound.Reverb;

namespace Mz1500.Core.Sound;

/// <summary>
/// Bridges the machine timeline (CPU T states) to the audio output stream.
/// The machine calls <see cref="AdvanceTo"/> at scanline granularity; completed
/// samples are mixed, normalized to floats and stored in a ring buffer that the
/// playback layer (or a file writer) drains at its own pace. Samples generated
/// while the buffer is full are counted as dropped. Master effects (e.g. the
/// algorithmic reverb) are applied to the mixed stream before it is stored.
/// </summary>
public sealed class SoundSystem
{
    public const int DefaultSampleRate = 48000;
    private const int BufferSeconds = 2;
    private const int MaxBatchSamples = 4096;

    private readonly SoundMixer mixer;
    private readonly double tStatesPerSample;
    private readonly double samplesPerFrame;
    private readonly float[] ring; // stereo interleaved floats
    private readonly int capacity;
    private readonly int[] mixBuffer = new int[MaxBatchSamples * 2];
    private readonly float[] effectBuffer = new float[MaxBatchSamples * 2];
    private readonly List<ISoundEffect> effects = [];
    private readonly float[] tapBuffer = new float[MaxBatchSamples * 2];
    private RecordingAudioTap? recordingTap;
    private double recordingTurboSampleRemainder;
    private float turboDcPrevIn;
    private float turboDcPrevOut;
    private float turboLpfState;
    private float recordingTurboDcPrevIn;
    private float recordingTurboDcPrevOut;
    private float recordingTurboLpfState;
    private readonly object gate = new();

    private long samplesGenerated;
    private int head;  // ring index of the oldest stored sample (in stereo pairs)
    private int storedPairs;
    private long droppedSamples;
    private volatile float masterVolume = 1f;
    private volatile bool suppressSynthesis;
    private bool wasSuppressed;

    /// <summary>
    /// When true, <see cref="AdvanceTo"/> advances the sample timeline without
    /// running chip/effect synthesis (used during fast-forward tape/QD loading
    /// when audio is discarded, keeping CPU/timer/media timing exact).
    /// </summary>
    public bool SuppressSynthesis
    {
        get => suppressSynthesis;
        set => suppressSynthesis = value;
    }

    /// <summary>
    /// Master output volume as a linear gain (1.0 = full level, 0 = silent),
    /// applied when the mixed samples are stored into the ring buffer.
    /// Thread safe: the UI thread sets it, the emulation thread reads it.
    /// </summary>
    public float MasterVolume
    {
        get => masterVolume;
        set => masterVolume = value;
    }

    public SoundSystem(SoundMixer mixer, double cpuClockHz, int sampleRateHz = DefaultSampleRate)
    {
        this.mixer = mixer;
        SampleRate = sampleRateHz;
        tStatesPerSample = cpuClockHz / sampleRateHz;
        samplesPerFrame = HardwareConstants.TStatesPerFrame / tStatesPerSample;
        capacity = sampleRateHz * BufferSeconds;
        ring = new float[capacity * 2];
        mixer.Initialize(sampleRateHz);
    }

    /// <summary>Output sample rate in Hz.</summary>
    public int SampleRate { get; }

    /// <summary>Number of stereo sample pairs ready for reading (thread safe).</summary>
    public long AvailableSamples
    {
        get
        {
            lock (gate)
            {
                return storedPairs;
            }
        }
    }

    /// <summary>Samples dropped because the ring buffer was full (diagnostics).</summary>
    public long DroppedSamples => droppedSamples;

    public void Reset()
    {
        lock (gate)
        {
            head = 0;
            storedPairs = 0;
        }

        droppedSamples = 0;
        samplesGenerated = 0;
        wasSuppressed = false;
        turboDcPrevIn = 0f;
        turboDcPrevOut = 0f;
        turboLpfState = 0f;
        recordingTurboSampleRemainder = 0.0;
        recordingTurboDcPrevIn = 0f;
        recordingTurboDcPrevOut = 0f;
        recordingTurboLpfState = 0f;
        mixer.Reset();
        foreach (var effect in effects)
        {
            effect.Reset();
        }
    }

    /// <summary>
    /// Registers the tap a running video recording reads the sound stream
    /// from. While a tap is set, every mixed sample is copied into it (in
    /// addition to the playback ring buffer); pass null to stop recording.
    /// </summary>
    public void SetRecordingTap(RecordingAudioTap? tap)
    {
        lock (gate)
        {
            recordingTap = tap;
            recordingTurboSampleRemainder = 0.0;
            recordingTurboDcPrevIn = 0f;
            recordingTurboDcPrevOut = 0f;
            recordingTurboLpfState = 0f;
        }
    }

    /// <summary>
    /// Discards the samples stored in the playback ring buffer (not the mixer
    /// state). Used when a recording starts so the recorded audio stream begins
    /// at the same point in time as the recorded video frames.
    /// </summary>
    public void ClearOutputBuffer()
    {
        lock (gate)
        {
            head = 0;
            storedPairs = 0;
        }
    }

    /// <summary>
    /// Registers a master effect (e.g. the algorithmic reverb) applied to the
    /// mixed stereo stream. The effect starts bypassed until it is enabled.
    /// </summary>
    public void AddEffect(ISoundEffect effect)
    {
        effects.Add(effect);
        effect.Initialize(SampleRate);
    }

    /// <summary>Unregisters a master effect.</summary>
    public bool RemoveEffect(ISoundEffect effect) => effects.Remove(effect);

    /// <summary>
    /// Generates samples for all machine time up to the given CPU T state.
    /// Must be called with non-decreasing T states and after the devices that
    /// feed the sound chips (8253 timer) have been advanced to the same state.
    /// </summary>
    public void AdvanceTo(long tState)
    {
        var targetCount = (long)Math.Floor(tState / tStatesPerSample + 1e-9);
        if (suppressSynthesis)
        {
            if (targetCount > samplesGenerated)
            {
                samplesGenerated = targetCount;
            }

            wasSuppressed = true;
            return;
        }

        if (wasSuppressed)
        {
            wasSuppressed = false;
            mixer.ResyncToTime(tState);
        }

        while (samplesGenerated < targetCount)
        {
            var batch = (int)Math.Min(MaxBatchSamples, targetCount - samplesGenerated);
            mixer.Mix(mixBuffer.AsSpan(0, batch * 2), batch);

            // Enabled master effects receive the mixed stream as floats (-1..1)
            // and may modify it in place; disabled ones are bypassed entirely.
            var effectUsed = false;
            foreach (var effect in effects)
            {
                if (effect.Enabled)
                {
                    effectUsed = true;
                    break;
                }
            }

            if (effectUsed)
            {
                for (var i = 0; i < batch * 2; i++)
                {
                    effectBuffer[i] = mixBuffer[i] / 32768f;
                }

                foreach (var effect in effects)
                {
                    if (effect.Enabled)
                    {
                        effect.Process(effectBuffer.AsSpan(0, batch * 2), batch);
                    }
                }

                PushSamples(effectBuffer, batch);
            }
            else
            {
                PushSamples(mixBuffer, batch);
            }

            samplesGenerated += batch;
        }
    }

    /// <summary>
    /// Reads up to buffer.Length floats (stereo interleaved) from the ring buffer.
    /// Returns the number of floats actually read; short reads mean underrun.
    /// </summary>
    public int Read(Span<float> buffer)
    {
        lock (gate)
        {
            var pairs = Math.Min(buffer.Length / 2, storedPairs);
            var floats = pairs * 2;
            var first = Math.Min(floats, (capacity - head) * 2);
            ring.AsSpan(head * 2, first).CopyTo(buffer);
            if (floats > first)
            {
                ring.AsSpan(0, floats - first).CopyTo(buffer[first..]);
            }

            head = (head + pairs) % capacity;
            storedPairs -= pairs;
            return floats;
        }
    }

    /// <summary>
    /// Emits a real-time stereo audio slice representing high-speed tape data
    /// transfer during fast-forward loading, keeping latency bounded.
    /// </summary>
    public void PushTapeTurboMonitorAudio(
        ReadOnlySpan<byte> waveform,
        int startPos,
        int endPos,
        int samplePairs,
        float tapeGain)
    {
        if (samplePairs <= 0 || tapeGain <= 0f || masterVolume <= 0f || waveform.Length == 0)
        {
            return;
        }

        var clampedStart = Math.Clamp(startPos, 0, waveform.Length - 1);
        var clampedEnd = Math.Clamp(endPos, clampedStart + 1, waveform.Length);
        var span = clampedEnd - clampedStart;

        lock (gate)
        {
            // Keep at most ~90 ms buffered during turbo bursts so audio never lags behind gameplay.
            var maxTurboBuffered = SampleRate / 11;
            if (storedPairs >= maxTurboBuffered)
            {
                return;
            }

            var pairsToWrite = Math.Min(samplePairs, Math.Min(capacity - storedPairs, maxTurboBuffered - storedPairs));
            var baseScale = tapeGain * (4000f / 32768f) * masterVolume;

            for (var i = 0; i < pairsToWrite; i++)
            {
                var sample = SynthesizeNextTapeTurboSample(
                    waveform, clampedStart, span, i, pairsToWrite, baseScale,
                    ref turboDcPrevIn, ref turboDcPrevOut, ref turboLpfState);
                var tail = (head + storedPairs) % capacity;
                ring[tail * 2] = sample;
                ring[tail * 2 + 1] = sample;
                storedPairs++;
            }
        }
    }

    /// <summary>
    /// Emits exactly one video frame's worth of audio (tape turbo sound if active,
    /// or silence otherwise) into the recording tap so the audio timeline stays
    /// sample-accurate with submitted video frames during fast-forward bursts.
    /// </summary>
    public void PushTurboRecordingFrameAudio(
        ReadOnlySpan<byte> waveform,
        int startPos,
        int endPos,
        float tapeGain)
    {
        lock (gate)
        {
            var tap = recordingTap;
            if (tap is null)
            {
                return;
            }

            var total = samplesPerFrame + recordingTurboSampleRemainder;
            var totalPairs = (int)Math.Floor(total + 1e-9);
            recordingTurboSampleRemainder = total - totalPairs;
            if (totalPairs <= 0)
            {
                return;
            }

            var hasTapeAudio = tapeGain > 0f && masterVolume > 0f && waveform.Length > 0 && endPos > startPos;
            var clampedStart = hasTapeAudio ? Math.Clamp(startPos, 0, waveform.Length - 1) : 0;
            var clampedEnd = hasTapeAudio ? Math.Clamp(endPos, clampedStart + 1, waveform.Length) : 0;
            var span = clampedEnd - clampedStart;
            var baseScale = tapeGain * (4000f / 32768f) * masterVolume;

            var written = 0;
            while (written < totalPairs)
            {
                var batch = Math.Min(MaxBatchSamples, totalPairs - written);
                if (hasTapeAudio)
                {
                    for (var i = 0; i < batch; i++)
                    {
                        var sample = SynthesizeNextTapeTurboSample(
                            waveform, clampedStart, span, written + i, totalPairs, baseScale,
                            ref recordingTurboDcPrevIn, ref recordingTurboDcPrevOut, ref recordingTurboLpfState);
                        tapBuffer[2 * i] = sample;
                        tapBuffer[2 * i + 1] = sample;
                    }
                }
                else
                {
                    Array.Clear(tapBuffer, 0, batch * 2);
                    recordingTurboDcPrevIn = 0f;
                    recordingTurboDcPrevOut = 0f;
                    recordingTurboLpfState = 0f;
                }

                tap.Write(tapBuffer.AsSpan(0, batch * 2));
                written += batch;
            }
        }
    }

    private static float SynthesizeNextTapeTurboSample(
        ReadOnlySpan<byte> waveform,
        int clampedStart,
        int span,
        int index,
        int totalPairs,
        float baseScale,
        ref float dcPrevIn,
        ref float dcPrevOut,
        ref float lpfState)
    {
        const float dcR = 0.995f;
        const float lpfAlpha = 0.25f;

        var srcIndex = clampedStart + (int)((long)index * span / Math.Max(1, totalPairs));
        var raw = (waveform[srcIndex] & 0x80) != 0 ? 1f : -1f;
        var dc = raw - dcPrevIn + dcR * dcPrevOut;
        dcPrevIn = raw;
        dcPrevOut = dc;
        lpfState += lpfAlpha * (dc - lpfState);
        return Math.Clamp(lpfState * baseScale, -1f, 1f);
    }

    private void PushSamples(int[] source, int pairs)
    {
        lock (gate)
        {
            if (storedPairs + pairs > capacity)
            {
                droppedSamples += pairs;
                return;
            }

            var tap = recordingTap;
            for (var i = 0; i < pairs; i++)
            {
                var tail = (head + storedPairs) % capacity;
                var left = Clamp(source[2 * i]) / 32768f * masterVolume;
                var right = Clamp(source[2 * i + 1]) / 32768f * masterVolume;
                ring[tail * 2] = left;
                ring[tail * 2 + 1] = right;
                if (tap is not null)
                {
                    tapBuffer[2 * i] = left;
                    tapBuffer[2 * i + 1] = right;
                }

                storedPairs++;
            }

            tap?.Write(tapBuffer.AsSpan(0, pairs * 2));
        }
    }

    private void PushSamples(float[] source, int pairs)
    {
        lock (gate)
        {
            if (storedPairs + pairs > capacity)
            {
                droppedSamples += pairs;
                return;
            }

            var tap = recordingTap;
            for (var i = 0; i < pairs; i++)
            {
                var tail = (head + storedPairs) % capacity;
                // The effects may overshoot the -1..1 range, so clamp here.
                var left = Math.Clamp(source[2 * i], -1f, 1f) * masterVolume;
                var right = Math.Clamp(source[2 * i + 1], -1f, 1f) * masterVolume;
                ring[tail * 2] = left;
                ring[tail * 2 + 1] = right;
                if (tap is not null)
                {
                    tapBuffer[2 * i] = left;
                    tapBuffer[2 * i + 1] = right;
                }

                storedPairs++;
            }

            tap?.Write(tapBuffer.AsSpan(0, pairs * 2));
        }
    }

    private static short Clamp(int value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(samplesGenerated);
    }

    internal void LoadState(BinaryReader reader)
    {
        samplesGenerated = reader.ReadInt64();
        ClearOutputBuffer();
        foreach (var effect in effects)
        {
            effect.Reset();
        }
    }
}
