using Mz1500.Core.Machine;
using Mz1500.Core.Sound.Reverb;

namespace Mz1500.Core.Sound;

/// <summary>
/// Generates short, self-contained stereo test tones using the emulator's exact
/// DCSG chips (<see cref="Sn76489An"/> / <see cref="WavetableDcsg"/>) and
/// <see cref="AlgorithmicReverb"/> so audio style and reverb settings can be
/// auditioned from the settings UI without disturbing a running machine.
/// </summary>
public static class SoundPreviewSynthesizer
{
    public const double DefaultPitchHz = 440.0;

    /// <summary>
    /// Renders a fixed-pitch stereo preview of the selected DCSG tone style
    /// (stock SN76489AN square wave or wavetable DCSG).
    /// </summary>
    public static float[] RenderDcsgStylePreview(
        bool wavetableEnabled,
        DcsgWaveform waveform,
        double masterVolume = 1.0,
        double pitchHz = DefaultPitchHz,
        int sampleRate = SoundSystem.DefaultSampleRate,
        double durationSeconds = 0.60)
    {
        var totalSamples = Math.Max(1, (int)Math.Round(sampleRate * durationSeconds));
        var chip = CreateDcsgChip(wavetableEnabled, waveform, sampleRate);
        ConfigureTone(chip, pitchHz, attenuation: 0);

        var mixBuffer = new int[totalSamples * 2];
        chip.Mix(mixBuffer, totalSamples);

        var gain = (float)Math.Clamp(masterVolume, 0.0, 1.0);
        var output = new float[totalSamples * 2];
        ConvertToStereoFloats(mixBuffer, output, gain);
        ApplyFadeIn(output, totalSamples, (int)(sampleRate * 0.008));
        ApplyFadeOut(output, totalSamples, (int)(sampleRate * 0.060));
        return output;
    }

    /// <summary>
    /// Renders a short fixed-pitch staccato tone followed by silence passed
    /// through <see cref="AlgorithmicReverb"/> so wet level, room size, and
    /// high-frequency damping can be auditioned clearly.
    /// </summary>
    public static float[] RenderReverbPreview(
        bool reverbEnabled,
        double wet,
        double roomSize,
        double damping,
        bool wavetableEnabled = false,
        DcsgWaveform waveform = DcsgWaveform.RoundedSaw,
        double masterVolume = 1.0,
        double pitchHz = DefaultPitchHz,
        int sampleRate = SoundSystem.DefaultSampleRate,
        double noteSeconds = 0.16,
        double tailSeconds = 1.50)
    {
        var noteSamples = Math.Max(1, (int)Math.Round(sampleRate * noteSeconds));
        var effectiveTailSeconds = reverbEnabled ? tailSeconds : 0.12;
        var tailSamples = Math.Max(1, (int)Math.Round(sampleRate * effectiveTailSeconds));
        var totalSamples = noteSamples + tailSamples;

        var chip = CreateDcsgChip(wavetableEnabled, waveform, sampleRate);
        ConfigureTone(chip, pitchHz, attenuation: 0);

        var mixBuffer = new int[totalSamples * 2];
        chip.Mix(mixBuffer.AsSpan(0, noteSamples * 2), noteSamples);

        // Silence channel 0 cleanly before rendering the decay tail.
        chip.WriteData(0x9F);
        chip.Mix(mixBuffer.AsSpan(noteSamples * 2, tailSamples * 2), tailSamples);

        var output = new float[totalSamples * 2];
        ConvertToStereoFloats(mixBuffer, output, 1.0f);
        ApplyFadeIn(output, noteSamples, (int)(sampleRate * 0.005));

        // Smooth the note release over 12 ms at the end of the staccato burst
        // so the dry transient stays crisp without a click entering the reverb.
        var releaseSamples = Math.Min(noteSamples / 2, (int)(sampleRate * 0.012));
        var releaseStart = noteSamples - releaseSamples;
        for (var i = 0; i < releaseSamples; i++)
        {
            var scale = 1f - (i + 1f) / releaseSamples;
            var idx = (releaseStart + i) * 2;
            output[idx] *= scale;
            output[idx + 1] *= scale;
        }

        if (reverbEnabled)
        {
            var reverb = new AlgorithmicReverb
            {
                Enabled = true,
                Wet = (float)Math.Clamp(wet, 0.0, 1.0),
                RoomSize = (float)Math.Clamp(roomSize, 0.0, 1.0),
                Damping = (float)Math.Clamp(damping, 0.0, 1.0),
            };
            reverb.Initialize(sampleRate);

            const int batchSize = 1024;
            for (var offset = 0; offset < totalSamples; offset += batchSize)
            {
                var count = Math.Min(batchSize, totalSamples - offset);
                reverb.Process(output.AsSpan(offset * 2, count * 2), count);
            }
        }

        ApplyFadeOut(output, totalSamples, (int)(sampleRate * 0.040));

        var gain = (float)Math.Clamp(masterVolume, 0.0, 1.0);
        for (var i = 0; i < output.Length; i++)
        {
            output[i] = Math.Clamp(output[i] * gain, -1f, 1f);
        }

        return output;
    }

    private static DcsgChipBase CreateDcsgChip(bool wavetableEnabled, DcsgWaveform waveform, int sampleRate)
    {
        DcsgChipBase chip;
        if (wavetableEnabled)
        {
            var wavetable = new WavetableDcsg(HardwareConstants.CpuClockHz, leftGain: 1.0, rightGain: 1.0);
            wavetable.SetWaveform(waveform);
            chip = wavetable;
        }
        else
        {
            chip = new Sn76489An(HardwareConstants.CpuClockHz, leftGain: 1.0, rightGain: 1.0);
        }

        chip.Initialize(sampleRate);
        return chip;
    }

    private static void ConfigureTone(DcsgChipBase chip, double pitchHz, int attenuation)
    {
        var clampedHz = Math.Max(40.0, pitchHz);
        var divider = Math.Clamp((int)Math.Round(HardwareConstants.CpuClockHz / (32.0 * clampedHz)), 1, 1023);
        chip.WriteData((byte)(0x80 | (divider & 0x0F)));
        chip.WriteData((byte)((divider >> 4) & 0x3F));
        chip.WriteData((byte)(0x90 | (attenuation & 0x0F)));
    }

    private static void ConvertToStereoFloats(ReadOnlySpan<int> source, Span<float> destination, float gain)
    {
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = Math.Clamp(source[i] / 32768f * gain, -1f, 1f);
        }
    }

    private static void ApplyFadeIn(Span<float> stereo, int frameCount, int fadeFrames)
    {
        var count = Math.Min(frameCount, fadeFrames);
        if (count <= 0)
        {
            return;
        }

        for (var i = 0; i < count; i++)
        {
            var scale = i / (float)count;
            stereo[2 * i] *= scale;
            stereo[2 * i + 1] *= scale;
        }
    }

    private static void ApplyFadeOut(Span<float> stereo, int frameCount, int fadeFrames)
    {
        var count = Math.Min(frameCount, fadeFrames);
        if (count <= 0)
        {
            return;
        }

        var start = frameCount - count;
        for (var i = 0; i < count; i++)
        {
            var scale = 1f - (i + 1f) / count;
            var idx = (start + i) * 2;
            stereo[idx] *= scale;
            stereo[idx + 1] *= scale;
        }
    }
}
