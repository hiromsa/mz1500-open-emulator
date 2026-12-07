using Mz1500.Core.Machine;
using Mz1500.Core.Sound;
using Mz1500.Core.Sound.Reverb;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the sound sample scheduling and the output ring buffer.
/// </summary>
public class SoundSystemTests
{
    [Fact]
    public void AdvanceTo_GeneratesSamplesProportionalToElapsedTime()
    {
        var mixer = new SoundMixer();
        var sound = new SoundSystem(mixer, HardwareConstants.CpuClockHz, 48000);
        sound.Reset();

        var tStates = 10 * HardwareConstants.TStatesPerFrame;
        sound.AdvanceTo(tStates);

        var expected = (long)(48000.0 * tStates / HardwareConstants.CpuClockHz);
        Assert.InRange(sound.AvailableSamples, expected - 2, expected + 2);
    }

    [Fact]
    public void Read_DrainsTheBufferAndReturnsZerosWhenEmpty()
    {
        var mixer = new SoundMixer();
        var sound = new SoundSystem(mixer, HardwareConstants.CpuClockHz, 48000);
        sound.Reset();
        sound.AdvanceTo(HardwareConstants.TStatesPerFrame);

        var buffer = new float[100000];
        var read = sound.Read(buffer);
        Assert.True(read > 700 && read <= buffer.Length);
        Assert.Equal(0, sound.AvailableSamples);

        var secondRead = sound.Read(buffer);
        Assert.Equal(0, secondRead);
    }

    [Fact]
    public void Reset_ClearsTheBuffer()
    {
        var mixer = new SoundMixer();
        var sound = new SoundSystem(mixer, HardwareConstants.CpuClockHz, 48000);
        sound.Reset();
        sound.AdvanceTo(HardwareConstants.TStatesPerFrame);
        Assert.True(sound.AvailableSamples > 0);

        sound.Reset();
        Assert.Equal(0, sound.AvailableSamples);
    }

    [Fact]
    public void BufferFull_DropsSamplesInsteadOfBlocking()
    {
        var mixer = new SoundMixer();
        var sound = new SoundSystem(mixer, HardwareConstants.CpuClockHz, 48000);
        sound.Reset();

        // Generate more than the 2 second capacity without reading.
        sound.AdvanceTo((long)(3 * HardwareConstants.CpuClockHz));

        Assert.True(sound.DroppedSamples > 0);
        Assert.True(sound.AvailableSamples <= 2 * 48000);
    }

    // --- master effects -------------------------------------------------------

    /// <summary>A trivial effect that scales every sample, for testing the chain.</summary>
    private sealed class GainEffect(float gain) : ISoundEffect
    {
        public string Name => "Gain";
        public bool Enabled { get; set; }

        public void Initialize(int sampleRateHz)
        {
        }

        public void Reset()
        {
        }

        public void Process(Span<float> buffer, int sampleCount)
        {
            for (var i = 0; i < sampleCount * 2; i++)
            {
                buffer[i] *= gain;
            }
        }
    }

    private static (SoundSystem Sound, Sn76489An Chip, List<float> Output) RenderOneSecond(GainEffect? effect)
    {
        var mixer = new SoundMixer();
        var chip = new Sn76489An(HardwareConstants.CpuClockHz);
        mixer.Add(chip);
        var sound = new SoundSystem(mixer, HardwareConstants.CpuClockHz, 48000);
        sound.Reset();
        if (effect is not null)
        {
            sound.AddEffect(effect);
        }

        chip.WriteData(0x8E); // tone divider 254 (about 440 Hz)
        chip.WriteData(0x0F);
        chip.WriteData(0x90); // loudest
        sound.AdvanceTo(HardwareConstants.TStatesPerFrame * 2);

        var buffer = new float[100000];
        var read = sound.Read(buffer);
        return (sound, chip, [.. buffer[..read]]);
    }

    [Fact]
    public void EnabledEffect_IsAppliedToTheMixedOutput()
    {
        var (_, _, withEffect) = RenderOneSecond(new GainEffect(2f) { Enabled = true });
        var (_, _, withoutEffect) = RenderOneSecond(null);

        var peak = withEffect.Select(Math.Abs).Max();
        Assert.InRange(peak, 0.4f, 0.9f); // 2 x (7937 / 32768) with clipping headroom
        Assert.True(withEffect.Select(Math.Abs).Max() > withoutEffect.Select(Math.Abs).Max() * 1.5);
    }

    [Fact]
    public void DisabledEffect_IsBypassedEntirely()
    {
        var (_, _, bypassed) = RenderOneSecond(new GainEffect(2f) { Enabled = false });
        var (_, _, direct) = RenderOneSecond(null);
        Assert.Equal(direct, bypassed);
    }

    [Fact]
    public void SuppressSynthesis_SkipsOutputWhileKeepingPcmTimelineAligned()
    {
        var mixer = new SoundMixer();
        var psg = new Sn76489An(HardwareConstants.CpuClockHz);
        var beep = new Pcm1Bit(HardwareConstants.CpuClockHz, dcCutHz: 0, speakerLpfHz: 0);
        mixer.Add(psg);
        mixer.Add(beep);
        var sound = new SoundSystem(mixer, HardwareConstants.CpuClockHz, 48000);
        sound.Reset();

        // Advance 10 frames with synthesis suppressed.
        sound.SuppressSynthesis = true;
        var suppressedEndT = HardwareConstants.TStatesPerFrame * 10L;
        sound.AdvanceTo(suppressedEndT);
        Assert.Equal(0, sound.AvailableSamples);

        // Resume normal synthesis and generate 2 frames of a tone.
        sound.SuppressSynthesis = false;
        psg.WriteData(0x8E);
        psg.WriteData(0x0F);
        psg.WriteData(0x90);
        beep.SetSignal(true, suppressedEndT + 1000);
        sound.AdvanceTo(suppressedEndT + HardwareConstants.TStatesPerFrame * 2L);

        var buf = new float[16000];
        var read = sound.Read(buf);
        Assert.InRange(read / 2, 1500, 1700); // ~2 frames (33.3 ms @ 48 kHz = ~1600 pairs)
        Assert.True(buf[..read].Select(Math.Abs).Max() > 0.1f);
    }

    [Fact]
    public void PushTapeTurboMonitorAudio_ProducesBoundedAudibleSamples_AndRespectsZeroGain()
    {
        var mixer = new SoundMixer();
        var sound = new SoundSystem(mixer, HardwareConstants.CpuClockHz, 48000);
        sound.Reset();

        // Simulate alternating PWM waveform samples
        var waveform = new byte[4000];
        for (var i = 0; i < waveform.Length; i++)
        {
            waveform[i] = (i % 20 < 10) ? (byte)0xFF : (byte)0x00;
        }

        sound.PushTapeTurboMonitorAudio(waveform, 0, waveform.Length, 720, tapeGain: 0f);
        Assert.Equal(0, sound.AvailableSamples);

        sound.PushTapeTurboMonitorAudio(waveform, 0, waveform.Length, 720, tapeGain: 0.25f);
        Assert.Equal(720, sound.AvailableSamples);

        var buf = new float[2000];
        var read = sound.Read(buf);
        Assert.Equal(1440, read);
        Assert.True(buf[..read].Select(Math.Abs).Max() > 0.002f);
    }
}
