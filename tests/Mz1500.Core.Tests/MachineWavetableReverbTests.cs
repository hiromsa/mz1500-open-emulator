using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>
/// Machine level tests for the opt-in sound enhancements: the wavetable DCSG
/// mode (chip switching) and the master algorithmic reverb. Both are off by
/// default so the stock MZ-1500 sound is unchanged.
/// </summary>
public class MachineWavetableReverbTests
{
    private const int SampleRate = 48000;
    [Fact]
    public void Machine_EnhancementsAreDisabledByDefault()
    {
        var machine = new Mz1500Machine();
        machine.Reset();

        Assert.False(machine.DcsgWavetableEnabled);
        Assert.False(machine.ReverbEnabled);
        Assert.False(machine.Reverb.Enabled);
        Assert.IsType<Sn76489An>(machine.PsgLeft);
        Assert.IsType<Sn76489An>(machine.PsgRight);
    }

    [Fact]
    public void Machine_WavetableMode_SwitchesTheChipsAndKeepsTheRegisters()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        machine.PsgLeft.WriteData(0x8E);
        machine.PsgLeft.WriteData(0x0F);
        machine.PsgLeft.WriteData(0x90); // loudest
        machine.PsgRight.WriteData(0xC4);
        machine.PsgRight.WriteData(0x06);

        machine.DcsgWavetableEnabled = true;

        Assert.IsType<WavetableDcsg>(machine.PsgLeft);
        Assert.IsType<WavetableDcsg>(machine.PsgRight);
        Assert.Equal(254, machine.PsgLeft.GetTonePeriod(0)); // state carried over
        Assert.Equal(0, machine.PsgLeft.GetAttenuation(0));
        Assert.Equal(100, machine.PsgRight.GetTonePeriod(2));
    }

    [Fact]
    public void Machine_WavetableMode_ReceivesThePsgPortWrites()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        machine.DcsgWavetableEnabled = true;
        RunProgram(machine, [0x3E, 0x8E, 0xD3, 0xF2, 0x18, 0xFE]); // out (F2h), 8Eh

        Assert.Equal(0x0E, machine.PsgLeft.GetTonePeriod(0));
        Assert.Equal(1, machine.PsgRight.GetTonePeriod(0)); // the right chip keeps its reset value
    }

    [Fact]
    public void Machine_WavetableMode_SwitchesBackToTheRetroChip()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        machine.PsgLeft.WriteData(0x8E);
        machine.PsgLeft.WriteData(0x0F);
        machine.DcsgWavetableEnabled = true;
        machine.DcsgWavetableEnabled = false;

        Assert.IsType<Sn76489An>(machine.PsgLeft);
        Assert.IsType<Sn76489An>(machine.PsgRight);
        Assert.Equal(254, machine.PsgLeft.GetTonePeriod(0));
    }

    [Fact]
    public void Machine_WaveformSetting_AppliesToBothWavetableChips()
    {
        var machine = new Mz1500Machine();
        machine.DcsgWaveform = DcsgWaveform.PulseTriangle;
        machine.DcsgWavetableEnabled = true;

        var left = (WavetableDcsg)machine.PsgLeft;
        var right = (WavetableDcsg)machine.PsgRight;
        Assert.All(Enumerable.Range(0, 3), channel =>
        {
            Assert.Equal(DcsgWaveform.PulseTriangle, left.GetWaveform(channel));
            Assert.Equal(DcsgWaveform.PulseTriangle, right.GetWaveform(channel));
        });
    }

    [Fact]
    public void Machine_ReverbSettings_AreAppliedToTheEffect()
    {
        var machine = new Mz1500Machine();
        machine.SetReverbMix(0.4);
        machine.SetReverbRoomSize(0.9);
        machine.SetReverbDamping(0.3);
        machine.SetReverbPreDelay(45);

        Assert.Equal(0.4f, machine.Reverb.Wet);
        Assert.Equal(0.9f, machine.Reverb.RoomSize);
        Assert.Equal(0.3f, machine.Reverb.Damping);
        Assert.Equal(45f, machine.Reverb.PreDelayMs);
        Assert.False(machine.Reverb.Enabled); // still off until it is switched on

        machine.ReverbEnabled = true;
        Assert.True(machine.Reverb.Enabled);
    }

    [Fact]
    public void Machine_Reverb_AddsATailAfterTheToneStops()
    {
        var dry = RenderToneAndSilence(reverbEnabled: false);
        var wet = RenderToneAndSilence(reverbEnabled: true);

        // The last 0.4 seconds (after the tone was silenced) hold the tail.
        var tailStart = dry.Length - (int)(0.4 * SampleRate);
        var dryTailPeak = dry[tailStart..].Select(Math.Abs).Max();
        var wetTailPeak = wet[tailStart..].Select(Math.Abs).Max();

        Assert.True(dryTailPeak < 0.0001f, $"the stock output is not silent: {dryTailPeak}");
        Assert.True(wetTailPeak > 0.0005f, $"no reverb tail: {wetTailPeak}");
    }

    [Fact]
    public void SoundPreviewSynthesizer_DcsgStyle_ProducesDistinctAudibleWaveforms()
    {
        var stock = SoundPreviewSynthesizer.RenderDcsgStylePreview(
            wavetableEnabled: false,
            DcsgWaveform.RoundedSaw);
        var saw = SoundPreviewSynthesizer.RenderDcsgStylePreview(
            wavetableEnabled: true,
            DcsgWaveform.RoundedSaw);
        var stack = SoundPreviewSynthesizer.RenderDcsgStylePreview(
            wavetableEnabled: true,
            DcsgWaveform.PulseStack);

        Assert.Equal(stock.Length, saw.Length);
        Assert.True(stock.Select(Math.Abs).Max() > 0.05f);
        Assert.True(saw.Select(Math.Abs).Max() > 0.05f);
        Assert.True(stack.Select(Math.Abs).Max() > 0.05f);

        var stockVsSawDiff = stock.Zip(saw, (a, b) => Math.Abs(a - b)).Max();
        var sawVsStackDiff = saw.Zip(stack, (a, b) => Math.Abs(a - b)).Max();
        Assert.True(stockVsSawDiff > 0.01f);
        Assert.True(sawVsStackDiff > 0.01f);

        // Smooth fade-out at the tail avoids clicks.
        Assert.True(Math.Abs(saw[^1]) < 0.005f);
    }

    [Fact]
    public void SoundPreviewSynthesizer_ReverbPreview_AddsAudibleTailWhenEnabled()
    {
        var dry = SoundPreviewSynthesizer.RenderReverbPreview(
            reverbEnabled: false,
            wet: 0.5,
            roomSize: 0.8,
            damping: 0.2,
            noteSeconds: 0.12,
            tailSeconds: 0.80);
        var lowWet = SoundPreviewSynthesizer.RenderReverbPreview(
            reverbEnabled: true,
            wet: 0.2,
            roomSize: 0.8,
            damping: 0.2,
            noteSeconds: 0.12,
            tailSeconds: 0.80);
        var highWet = SoundPreviewSynthesizer.RenderReverbPreview(
            reverbEnabled: true,
            wet: 0.9,
            roomSize: 0.8,
            damping: 0.2,
            noteSeconds: 0.12,
            tailSeconds: 0.80);

        Assert.True(dry.Select(Math.Abs).Max() > 0.05f);

        // Tail region well after the 120 ms note ends.
        var tailStart = (int)(0.25 * SampleRate) * 2;
        var lowWetPeak = lowWet[tailStart..].Select(Math.Abs).Max();
        var highWetPeak = highWet[tailStart..].Select(Math.Abs).Max();

        Assert.True(lowWetPeak > 0.001f);
        Assert.True(highWetPeak > lowWetPeak * 2f);
    }

    /// <summary>
    /// Plays a loud tone on the left PSG for a few frames, silences the channel
    /// and renders 30 more frames so only the reverb tail would remain.
    /// </summary>
    private static float[] RenderToneAndSilence(bool reverbEnabled)
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        machine.ReverbEnabled = reverbEnabled;
        machine.SetReverbMix(1.0);

        RunProgram(machine,
        [
            0x3E, 0x8E, 0xD3, 0xF2, // tone divider low nibble (left PSG)
            0x3E, 0x0F, 0xD3, 0xF2, // divider high bits (254)
            0x3E, 0x90, 0xD3, 0xF2, // attenuation 0 (loudest)
            0x18, 0xFE,
        ]);

        machine.PsgLeft.WriteData(0x9F); // silence the tone channel again
        for (var frame = 0; frame < 30; frame++)
        {
            machine.RunFrame();
        }

        var buffer = new float[2 * 1000000];
        var read = machine.Sound.Read(buffer);
        return buffer[..read];
    }

    private static void RunProgram(Mz1500Machine machine, byte[] program)
    {
        program.CopyTo(machine.Memory.Ram, 0x1200);
        machine.Cpu.Registers.PC = 0x1200;
        machine.Cpu.Registers.SP = unchecked((short)0xFF00);
        for (var frame = 0; frame < 5; frame++)
        {
            machine.RunFrame();
        }
    }
}
