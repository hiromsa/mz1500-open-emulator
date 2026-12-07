using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the runtime volume controls: the per chip gains (DCSG / BEEP /
/// YM2151), the master volume of the mixed stream and the machine level
/// setter methods used by the GUI settings dialog.
/// </summary>
public class SoundVolumeTests
{
    private const double ClockHz = HardwareConstants.CpuClockHz;
    private const int SampleRate = 48000;

    private static Sn76489An CreateTonePsg(double leftGain)
    {
        var psg = new Sn76489An(ClockHz, leftGain: leftGain, rightGain: 1.0);
        psg.Reset();
        psg.Initialize(SampleRate);
        psg.WriteData(0x8E); // ch0 tone divider = 254
        psg.WriteData(0x0F);
        psg.WriteData(0x90); // loudest
        return psg;
    }

    private static Pcm1Bit CreateToneBeep(double gain)
    {
        // filters disabled for a plain amplitude comparison
        var beep = new Pcm1Bit(ClockHz, dcCutHz: 0, speakerLpfHz: 0);
        beep.Reset();
        beep.Initialize(SampleRate);
        var halfPeriod = ClockHz / 2000.0; // 1 kHz square wave
        for (var i = 0; i < 40; i++)
        {
            beep.SetSignal(i % 2 == 0, i * halfPeriod);
        }

        beep.LeftGain = beep.RightGain = gain;
        return beep;
    }

    private static SoundSystem CreateSoundWithTonePsg(float masterVolume)
    {
        var mixer = new SoundMixer();
        var psg = new Sn76489An(ClockHz);
        psg.Initialize(SampleRate);
        mixer.Add(psg);
        var sound = new SoundSystem(mixer, ClockHz, SampleRate);
        sound.Reset(); // resets the chips as well, so program the tone afterwards
        psg.WriteData(0x8E); // ch0 tone divider = 254
        psg.WriteData(0x0F);
        psg.WriteData(0x90); // loudest
        sound.MasterVolume = masterVolume;
        return sound;
    }

    private static int PeakOfChannel(int[] buffer, int channelOffset) =>
        Enumerable.Range(0, buffer.Length / 2)
            .Select(i => Math.Abs(buffer[i * 2 + channelOffset]))
            .Max();

    [Fact]
    public void Sn76489An_LeftGain_ScalesTheOutputAmplitude()
    {
        var psg = CreateTonePsg(1.0);
        var buffer = new int[800];
        psg.Mix(buffer, 400);
        var fullPeak = PeakOfChannel(buffer, 0); // left channel only
        Assert.True(fullPeak > 6000);

        psg.LeftGain = 0.5;
        Array.Clear(buffer);
        psg.Mix(buffer, 400);
        var halfPeak = PeakOfChannel(buffer, 0);

        Assert.InRange(halfPeak, fullPeak / 2 - 2, fullPeak / 2 + 2);
    }

    [Fact]
    public void Sn76489An_LeftGainZero_MutesTheLeftChannelOnly()
    {
        var psg = CreateTonePsg(1.0);
        psg.LeftGain = 0;
        var buffer = new int[800];
        psg.Mix(buffer, 400);
        Assert.All(Enumerable.Range(0, 400).Select(i => buffer[i * 2]), sample => Assert.Equal(0, sample));
        Assert.True(PeakOfChannel(buffer, 1) > 6000); // right channel unaffected
    }

    [Fact]
    public void Pcm1Bit_Gain_ScalesTheOutputAmplitude()
    {
        var full = CreateToneBeep(1.0);
        var fullBuffer = new int[800];
        full.Mix(fullBuffer, 400);
        var fullPeak = fullBuffer.Select(Math.Abs).Max();
        Assert.True(fullPeak > 4000);

        var half = CreateToneBeep(0.5);
        var halfBuffer = new int[800];
        half.Mix(halfBuffer, 400);
        var halfPeak = halfBuffer.Select(Math.Abs).Max();

        Assert.InRange(halfPeak, fullPeak / 2 - 2, fullPeak / 2 + 2);
    }

    [Fact]
    public void SoundSystem_MasterVolume_ScalesTheOutputSamples()
    {
        var sound = CreateSoundWithTonePsg(1f);
        sound.AdvanceTo(2 * HardwareConstants.TStatesPerFrame);
        var buffer = new float[200000];
        var read = sound.Read(buffer);
        Assert.True(read > 1000);
        var fullPeak = buffer[..read].Select(Math.Abs).Max();
        Assert.True(fullPeak > 0.1f);

        var halved = CreateSoundWithTonePsg(0.5f);
        halved.AdvanceTo(2 * HardwareConstants.TStatesPerFrame);
        var halfBuffer = new float[200000];
        var halfRead = halved.Read(halfBuffer);
        var halfPeak = halfBuffer[..halfRead].Select(Math.Abs).Max();

        Assert.InRange(halfPeak, fullPeak / 2 - 0.01f, fullPeak / 2 + 0.01f);
    }

    [Fact]
    public void Ym2151_SetOutputVolume_ScalesTheOutputAmplitude()
    {
        var fullChip = new Ym2151(3579545);
        fullChip.Initialize(SampleRate);
        Ym2151PitchTests.ProgramTestNote(fullChip, keyOn: true);

        var halfChip = new Ym2151(3579545);
        halfChip.Initialize(SampleRate);
        Ym2151PitchTests.ProgramTestNote(halfChip, keyOn: true);
        halfChip.SetOutputVolume(0.5);

        var count = SampleRate / 10;
        var fullBuffer = new int[2 * count];
        var halfBuffer = new int[2 * count];
        fullChip.Mix(fullBuffer, count);
        halfChip.Mix(halfBuffer, count);

        var fullPeak = fullBuffer.Select(Math.Abs).Max();
        var halfPeak = halfBuffer.Select(Math.Abs).Max();
        Assert.True(fullPeak > 800, $"expected an audible note, peak was {fullPeak}");
        var tolerance = fullPeak / 20; // the volume table rounds to 0.5 dB steps
        Assert.InRange(halfPeak, fullPeak / 2 - tolerance, fullPeak / 2 + tolerance);
    }

    [Fact]
    public void Ym2151_SetOutputVolumeZero_IsSilent()
    {
        var chip = new Ym2151(3579545);
        chip.Initialize(SampleRate);
        Ym2151PitchTests.ProgramTestNote(chip, keyOn: true);
        chip.SetOutputVolume(0);
        var buffer = new int[2000];
        chip.Mix(buffer, 1000);
        Assert.All(buffer, sample => Assert.Equal(0, sample));
    }
    [Fact]
    public void Machine_SetDcsgVolume_AppliesToOneChipAtATime()
    {
        var machine = new Mz1500Machine();
        machine.SetDcsgVolume(0, 0.25); // default pan = center feeds both sides
        Assert.Equal(0.25, machine.PsgLeft.LeftGain);
        Assert.Equal(0.25, machine.PsgLeft.RightGain);
        Assert.Equal(1.0, machine.PsgRight.RightGain); // the right chip keeps its default

        machine.SetDcsgVolume(1, 0.5);
        Assert.Equal(0.5, machine.PsgRight.RightGain);
        Assert.Equal(0.5, machine.PsgRight.LeftGain);
    }

    [Fact]
    public void Machine_SetDcsgPan_MapsTheFivePositionsToChipGains()
    {
        var machine = new Mz1500Machine();
        machine.SetDcsgPan(0, AudioPan.Left);
        Assert.Equal((1.0, 0.0), (machine.PsgLeft.LeftGain, machine.PsgLeft.RightGain));

        machine.SetDcsgPan(0, AudioPan.CenterLeft);
        Assert.Equal((1.0, 0.5), (machine.PsgLeft.LeftGain, machine.PsgLeft.RightGain));

        machine.SetDcsgPan(0, AudioPan.Center);
        Assert.Equal((1.0, 1.0), (machine.PsgLeft.LeftGain, machine.PsgLeft.RightGain));

        machine.SetDcsgPan(1, AudioPan.CenterRight);
        Assert.Equal((0.5, 1.0), (machine.PsgRight.LeftGain, machine.PsgRight.RightGain));

        machine.SetDcsgPan(1, AudioPan.Right);
        Assert.Equal((0.0, 1.0), (machine.PsgRight.LeftGain, machine.PsgRight.RightGain));
    }

    [Fact]
    public void Machine_SetDcsgPan_CombinesWithTheChipVolume()
    {
        var machine = new Mz1500Machine();
        machine.SetDcsgVolume(0, 0.5);
        machine.SetDcsgPan(0, AudioPan.Left);
        Assert.Equal((0.5, 0.0), (machine.PsgLeft.LeftGain, machine.PsgLeft.RightGain));
    }

    [Fact]
    public void Machine_PanVolumeAndSwitches_SurviveMachineReset()
    {
        var machine = new Mz1500Machine();
        machine.SetDcsgVolume(0, 0.5);
        machine.SetDcsgPan(0, AudioPan.Left);
        machine.SetDcsgChannelSwitch(1, 3, DcsgChannelSwitch.Mute);
        machine.Reset();
        Assert.Equal((0.5, 0.0), (machine.PsgLeft.LeftGain, machine.PsgLeft.RightGain));
        Assert.True(machine.PsgRight.IsChannelMuted(3));
        Assert.Equal(DcsgChannelSwitch.Mute, machine.GetDcsgChannelSwitch(1, 3));
    }

    [Fact]
    public void Machine_SetBeepVolume_AppliesToBothChannels()
    {
        var machine = new Mz1500Machine();
        machine.SetBeepVolume(0.5);
        Assert.Equal(0.5, machine.Beep.LeftGain);
        Assert.Equal(0.5, machine.Beep.RightGain);
    }

    [Fact]
    public void Machine_SetMasterVolume_AppliesToTheSoundSystem()
    {
        var machine = new Mz1500Machine();
        machine.SetMasterVolume(0.5);
        Assert.Equal(0.5f, machine.Sound.MasterVolume);
    }

    [Fact]
    public void Machine_TapeAudio_ProducesAudiblePlaybackAndScalesWithTapeVolume()
    {
        var header = new byte[128];
        header[0] = 0x01;
        System.Text.Encoding.ASCII.GetBytes("TAPE\r").CopyTo(header, 1);
        header[0x12] = 0x10;
        header[0x15] = 0x12;
        header[0x17] = 0x12;
        var mzt = new byte[128 + 16];
        header.CopyTo(mzt, 0);

        float MeasureTapePeak(double volume)
        {
            var machine = new Mz1500Machine();
            machine.SetTapeVolume(volume);
            machine.DataRecorder.OpenTape(mzt);
            machine.DataRecorder.SetRemote(true);
            for (var f = 0; f < 100; f++)
            {
                machine.RunFrame();
            }

            var buf = new float[200_000];
            var read = machine.Sound.Read(buf);
            return read > 0 ? buf[..read].Select(Math.Abs).Max() : 0f;
        }

        var mutedPeak = MeasureTapePeak(0.0);
        var modestPeak = MeasureTapePeak(0.20);
        var loudPeak = MeasureTapePeak(0.80);

        Assert.Equal(0f, mutedPeak);
        Assert.True(modestPeak > 0.005f);
        Assert.True(loudPeak > modestPeak * 2.5f);
    }
}
