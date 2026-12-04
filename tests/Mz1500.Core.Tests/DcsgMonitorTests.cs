using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the DCSG sound monitor: per channel mute of the chip, the
/// Solo / On / Mute switch semantics of the machine and the meter levels.
/// </summary>
public class DcsgMonitorTests
{
    private const double ClockHz = HardwareConstants.CpuClockHz;
    private const int SampleRate = 48000;

    private static Sn76489An CreatePsg()
    {
        var psg = new Sn76489An(ClockHz);
        psg.Reset();
        psg.Initialize(SampleRate);
        return psg;
    }

    /// <summary>Plays a 0xFE divider tone on one channel (0-2) at the given attenuation.</summary>
    private static void PlayTone(DcsgChipBase psg, int channel, int attenuation = 0)
    {
        var low = channel * 2;
        psg.WriteData((byte)(0x80 | (low << 4) | 0x0E)); // tone divider low nibble
        psg.WriteData((byte)((low << 4) | 0x0F)); // tone divider high bits
        psg.WriteData((byte)(0x80 | ((low + 1) << 4) | attenuation)); // attenuation latch
    }

    private static int Peak(int[] buffer, int channelOffset) =>
        Enumerable.Range(0, buffer.Length / 2).Select(i => Math.Abs(buffer[i * 2 + channelOffset])).Max();

    [Fact]
    public void Sn76489An_MutedChannel_DoesNotContributeToTheOutput()
    {
        var psg = CreatePsg();
        PlayTone(psg, 0);
        var buffer = new int[800];
        psg.Mix(buffer, 400);
        Assert.True(Peak(buffer, 0) > 6000);

        psg.SetChannelMuted(0, true);
        Array.Clear(buffer);
        psg.Mix(buffer, 400);
        Assert.Equal(0, Peak(buffer, 0));
        Assert.Equal(0f, psg.GetChannelLevel(0));

        psg.SetChannelMuted(0, false);
        Array.Clear(buffer);
        psg.Mix(buffer, 400);
        Assert.True(Peak(buffer, 0) > 6000); // unmuting restores the tone
    }

    [Fact]
    public void Sn76489An_ChannelMute_IsChannelSpecific()
    {
        var psg = CreatePsg();
        PlayTone(psg, 0);
        PlayTone(psg, 1);
        psg.SetChannelMuted(0, true);
        var buffer = new int[800];
        psg.Mix(buffer, 400);
        Assert.True(Peak(buffer, 0) > 6000); // channel 1 still sounds
        Assert.True(psg.GetChannelLevel(1) > 0.9f);
        Assert.Equal(0f, psg.GetChannelLevel(0));
    }

    [Fact]
    public void Sn76489An_ChannelLevel_TracksTheChannelOutput()
    {
        var psg = CreatePsg();
        PlayTone(psg, 0); // loudest attenuation step
        PlayTone(psg, 1, attenuation: 4); // four -2 dB steps ≈ 0.4 of full scale
        var buffer = new int[800];
        psg.Mix(buffer, 400);

        Assert.InRange(psg.GetChannelLevel(0), 0.9f, 1.0f);
        Assert.InRange(psg.GetChannelLevel(1), 0.3f, 0.5f);
        Assert.Equal(0f, psg.GetChannelLevel(2)); // silent channels stay at zero
        Assert.Equal(0f, psg.GetChannelLevel(3));
    }

    [Fact]
    public void Sn76489An_Reset_KeepsTheMonitorMutes()
    {
        var psg = CreatePsg();
        psg.SetChannelMuted(2, true);
        psg.Reset();
        Assert.True(psg.IsChannelMuted(2));
        Assert.Equal(0f, psg.GetChannelLevel(2));
    }

    [Fact]
    public void Machine_SetDcsgChannelSwitch_MuteAndSolo()
    {
        var machine = new Mz1500Machine();
        machine.SetDcsgChannelSwitch(0, 2, DcsgChannelSwitch.Mute);
        Assert.True(machine.PsgLeft.IsChannelMuted(2));
        Assert.False(machine.PsgLeft.IsChannelMuted(1));
        Assert.False(machine.PsgRight.IsChannelMuted(2));
        Assert.Equal(DcsgChannelSwitch.Mute, machine.GetDcsgChannelSwitch(0, 2));

        // a soloed channel takes priority over every channel of both chips,
        // but a muted channel stays silent even while another one solos
        machine.SetDcsgChannelSwitch(1, 1, DcsgChannelSwitch.Solo);
        Assert.True(machine.IsDcsgChannelAudible(1, 1));
        Assert.False(machine.IsDcsgChannelAudible(1, 0));
        Assert.False(machine.IsDcsgChannelAudible(0, 3));
        Assert.False(machine.IsDcsgChannelAudible(0, 2));
        Assert.True(machine.PsgRight.IsChannelMuted(0));
        Assert.False(machine.PsgRight.IsChannelMuted(1));

        machine.SetDcsgChannelSwitch(1, 1, DcsgChannelSwitch.On);
        machine.SetDcsgChannelSwitch(0, 2, DcsgChannelSwitch.On);
        Assert.True(machine.IsDcsgChannelAudible(0, 0)); // all channels audible again
        Assert.False(machine.PsgLeft.IsChannelMuted(2));
    }

    [Fact]
    public void Machine_MutedChannel_IsSilentInTheMixedOutput()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        PlayTone(machine.PsgLeft, 0); // a loud tone on the left chip
        machine.SetDcsgChannelSwitch(0, 0, DcsgChannelSwitch.Mute);
        machine.Sound.AdvanceTo(2 * HardwareConstants.TStatesPerFrame);

        var buffer = new float[200000];
        var read = machine.Sound.Read(buffer);
        Assert.True(read > 1000);
        Assert.True(buffer[..read].Select(Math.Abs).Max() < 0.001f);

        machine.SetDcsgChannelSwitch(0, 0, DcsgChannelSwitch.On);
        machine.Sound.AdvanceTo(3 * HardwareConstants.TStatesPerFrame);
        read = machine.Sound.Read(buffer);
        Assert.True(buffer[..read].Select(Math.Abs).Max() > 0.1f);
    }

    [Fact]
    public void Machine_GetDcsgChannelLevels_ReturnsEightValues()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        PlayTone(machine.PsgLeft, 0);
        machine.Sound.AdvanceTo(2 * HardwareConstants.TStatesPerFrame);

        var levels = machine.GetDcsgChannelLevels();
        Assert.Equal(8, levels.Length);
        Assert.InRange(levels[0], 0.9f, 1.0f); // the left chip's first channel sounds
        Assert.All(levels, level => Assert.InRange(level, 0f, 1f));
    }
}