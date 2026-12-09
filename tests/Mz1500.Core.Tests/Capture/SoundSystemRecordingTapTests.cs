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

    [Fact]
    public void PushTurboRecordingFrameAudio_MatchesVideoFrameTimelineAcrossNormalAndTurboMix()
    {
        var (sound, chip) = CreateSound();
        var tap = new RecordingAudioTap(capacityFloats: 1_000_000);
        sound.SetRecordingTap(tap);

        // 1) Normal frames
        chip.WriteData(0x90);
        const int normalFrames1 = 20;
        long tState = 0;
        for (var i = 0; i < normalFrames1; i++)
        {
            tState += HardwareConstants.TStatesPerFrame;
            sound.AdvanceTo(tState);
        }

        // 2) Turbo frames (64x fast-forward per frame: suppressed synthesis + turbo audio/silence)
        var waveform = new byte[4096];
        for (var i = 0; i < waveform.Length; i++)
        {
            waveform[i] = (byte)((i & 8) != 0 ? 0xFF : 0x00);
        }

        sound.SuppressSynthesis = true;
        const int turboFrames = 50;
        for (var i = 0; i < turboFrames; i++)
        {
            tState += HardwareConstants.TStatesPerFrame * 16;
            sound.AdvanceTo(tState);
            if (i < 25)
            {
                sound.PushTurboRecordingFrameAudio(waveform, 0, waveform.Length, 0.4f);
            }
            else
            {
                sound.PushTurboRecordingFrameAudio(ReadOnlySpan<byte>.Empty, 0, 0, 0f);
            }
        }
        sound.SuppressSynthesis = false;

        // 3) Resume normal frames
        const int normalFrames2 = 20;
        for (var i = 0; i < normalFrames2; i++)
        {
            tState += HardwareConstants.TStatesPerFrame;
            sound.AdvanceTo(tState);
        }

        var totalOutputFrames = normalFrames1 + turboFrames + normalFrames2;
        var expectedPairs = totalOutputFrames *
            ((double)HardwareConstants.TStatesPerFrame * sound.SampleRate / HardwareConstants.CpuClockHz);

        var actualPairs = tap.AvailablePairs;
        Assert.InRange(Math.Abs(actualPairs - expectedPairs), 0.0, 2.0);
    }
}
