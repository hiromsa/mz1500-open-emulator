using Mz1500.Core.Capture;
using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the recording tap of the sound system: while a tap is set every
/// mixed sample must be copied into it, without affecting the playback buffer.
/// </summary>
public class SoundSystemRecordingTapTests
{
    private static (SoundSystem Sound, Sn76489An Chip) CreateSound()
    {
        var mixer = new SoundMixer();
        var chip = new Sn76489An(HardwareConstants.CpuClockHz);
        mixer.Add(chip);
        var sound = new SoundSystem(mixer, HardwareConstants.CpuClockHz, 48000);
        sound.Reset();
        return (sound, chip);
    }

    [Fact]
    public void SetRecordingTap_ReceivesEveryGeneratedSample()
    {
        var (sound, chip) = CreateSound();
        var tap = new RecordingAudioTap();
        sound.SetRecordingTap(tap);

        chip.WriteData(0x90); // loudest tone
        sound.AdvanceTo(HardwareConstants.TStatesPerFrame);

        var stored = sound.AvailableSamples;
        Assert.True(stored > 0);

        var drained = new float[stored * 2 + 16];
        var count = (int)(stored * 2);
        Assert.Equal(count, tap.Drain(drained));
        Assert.Contains(drained[..count], value => Math.Abs(value) > 0.01f);
    }

    [Fact]
    public void RecordingTap_ReceivesVolumeAppliedSamples()
    {
        var (sound, chip) = CreateSound();
        sound.MasterVolume = 0f; // silence: the tap must see the same
        var tap = new RecordingAudioTap();
        sound.SetRecordingTap(tap);

        chip.WriteData(0x90);
        sound.AdvanceTo(HardwareConstants.TStatesPerFrame * 4);

        var drained = new float[200000];
        var count = tap.Drain(drained);
        Assert.True(count > 0);
        Assert.All(drained[..count], value => Assert.Equal(0f, value));
    }

    [Fact]
    public void SetRecordingTap_NullStopsWriting()
    {
        var (sound, chip) = CreateSound();
        var tap = new RecordingAudioTap();
        sound.SetRecordingTap(tap);

        chip.WriteData(0x90);
        sound.AdvanceTo(HardwareConstants.TStatesPerFrame);
        sound.SetRecordingTap(null);

        var first = new float[200000];
        var received = tap.Drain(first);
        Assert.True(received > 0);

        sound.AdvanceTo(HardwareConstants.TStatesPerFrame);
        Assert.Equal(0, tap.Drain(new float[200000]));
    }

    [Fact]
    public void ClearOutputBuffer_DiscardsTheStoredPlaybackSamples()
    {
        var (sound, chip) = CreateSound();
        chip.WriteData(0x90);
        sound.AdvanceTo(HardwareConstants.TStatesPerFrame);
        Assert.True(sound.AvailableSamples > 0);

        sound.ClearOutputBuffer();
        Assert.Equal(0, sound.AvailableSamples);
        Assert.Equal(0, sound.Read(new float[100000]));
    }
}
