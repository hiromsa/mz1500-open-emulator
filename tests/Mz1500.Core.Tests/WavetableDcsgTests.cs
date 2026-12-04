using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the wavetable DCSG variant: phase accumulator tone generation,
/// the fixed wave tables, the sound monitor bookkeeping and the unchanged
/// LFSR noise generator.
/// </summary>
public class WavetableDcsgTests
{
    private const double ClockHz = HardwareConstants.CpuClockHz;
    private const int SampleRate = 48000;

    private readonly WavetableDcsg chip = new(ClockHz);

    public WavetableDcsgTests()
    {
        chip.Reset();
        chip.Initialize(SampleRate);
    }

    [Fact]
    public void ToneFrequency_IsWrittenInTwoBytes()
    {
        chip.WriteData(0x8E); // latch ch0 tone, low nibble = E
        chip.WriteData(0x0F); // high 6 bits -> divider = 0x0FE (254)
        Assert.Equal(254, chip.GetTonePeriod(0));
    }

    [Fact]
    public void ToneFrequency_ZeroDivider_IsReplacedBy0x400()
    {
        chip.WriteData(0x80);
        chip.WriteData(0x00);
        Assert.Equal(0x400, chip.GetTonePeriod(0));
    }

    [Fact]
    public void VolumeCommands_SetTheAttenuation()
    {
        chip.WriteData(0x90); // ch0 attenuation 0 (loudest)
        chip.WriteData(0x9F); // ch0 attenuation 15 (silent)
        chip.WriteData(0xF0); // noise attenuation 0
        Assert.Equal(15, chip.GetAttenuation(0));
        Assert.Equal(0, chip.GetAttenuation(3));
    }

    [Fact]
    public void Reset_SilencesAllChannels()
    {
        chip.WriteData(0x90);
        chip.Reset();
        Assert.Equal(15, chip.GetAttenuation(0));
    }

    [Fact]
    public void Mix_WithAllChannelsSilent_ProducesSilence()
    {
        var buffer = new int[200];
        chip.Mix(buffer, 100);
        Assert.All(buffer, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Mix_ToneProducesTheStockDcsgFrequency()
    {
        chip.SetWaveform(DcsgWaveform.Square);
        chip.WriteData(0x8E); // ch0 tone divider = 254 (about 440 Hz)
        chip.WriteData(0x0F);
        chip.WriteData(0x90); // ch0 attenuation 0

        // Render one second and count output transitions: the tone frequency is
        // clock / (32 * divider) = 3579545 / (32 * 254) = about 440.2 Hz.
        var buffer = new int[SampleRate * 2];
        chip.Mix(buffer, SampleRate);
        var transitions = 0;
        for (var i = 1; i < SampleRate; i++)
        {
            if ((buffer[2 * i] >= 0) != (buffer[2 * (i - 1)] >= 0))
            {
                transitions++;
            }
        }

        Assert.InRange(transitions, 2 * 435, 2 * 446);
    }

    [Fact]
    public void Mix_Attenuation15_OutputIsSilent()
    {
        chip.WriteData(0x8E);
        chip.WriteData(0x0F);
        chip.WriteData(0x9F); // attenuation 15 = silent

        var buffer = new int[200];
        chip.Mix(buffer, 100);
        Assert.All(buffer, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Mix_RespectsThePerChipChannelGains()
    {
        var leftOnly = new WavetableDcsg(ClockHz, leftGain: 1.0, rightGain: 0.0);
        leftOnly.Reset();
        leftOnly.Initialize(SampleRate);
        leftOnly.SetWaveform(DcsgWaveform.Square); // peaks at 127/128 of the volume
        leftOnly.WriteData(0x8E);
        leftOnly.WriteData(0x0F);
        leftOnly.WriteData(0x90); // loudest

        var buffer = new int[200 * 2];
        leftOnly.Mix(buffer, 200);
        var peakLeft = buffer.Where((_, i) => i % 2 == 0).Select(Math.Abs).Max();
        var peakRight = buffer.Where((_, i) => i % 2 == 1).Select(Math.Abs).Max();

        Assert.InRange(peakLeft, 7000, 8000);
        Assert.Equal(0, peakRight);
    }

    [Fact]
    public void Mix_MeterLevels_TrackTheChannelOutput()
    {
        chip.WriteData(0x8E);
        chip.WriteData(0x0F);
        chip.WriteData(0x90); // ch0 loudest
        chip.Mix(new int[1000], 500);

        Assert.InRange(chip.GetChannelLevel(0), 0.6f, 1.0f);
        Assert.Equal(0f, chip.GetChannelLevel(1));
        Assert.Equal(0f, chip.GetChannelLevel(3));
    }

    [Fact]
    public void Waveform_ChangesTheOutputTimbre()
    {
        chip.WriteData(0x8E);
        chip.WriteData(0x0F);
        chip.WriteData(0x90);

        var square = RenderWithWaveform(DcsgWaveform.Square);
        var saw = RenderWithWaveform(DcsgWaveform.RoundedSaw);
        var pulse = RenderWithWaveform(DcsgWaveform.PulseTriangle);
        var stack = RenderWithWaveform(DcsgWaveform.PulseStack);

        Assert.NotEqual(square, saw);
        Assert.NotEqual(saw, pulse);
        Assert.NotEqual(square, pulse);
        Assert.NotEqual(stack, saw);
        Assert.NotEqual(stack, pulse);
        Assert.NotEqual(stack, square);
    }

    [Fact]
    public void WaveTables_AreBipolarBoundedAndDcFree()
    {
        foreach (DcsgWaveform waveform in Enum.GetValues<DcsgWaveform>())
        {
            var table = DcsgWaveformTable.GetTable(waveform);
            Assert.Equal(DcsgWaveformTable.Length, table.Length);
            Assert.All(table, sample => Assert.InRange(sample, (sbyte)-128, (sbyte)127));
            Assert.True(table.Max() > 60, $"{waveform} has no positive peak");
            Assert.True(table.Min() < -60, $"{waveform} has no negative peak");
            // DC offsets would drift the speaker and dull the timbre: every
            // hardcoded table must sum up to (nearly) zero.
            Assert.InRange(table.Sum(sample => (int)sample), -4, 4);
        }
    }

    [Fact]
    public void SetWaveform_PerChannel()
    {
        chip.SetWaveform(DcsgWaveform.Square);
        chip.SetWaveform(2, DcsgWaveform.RoundedSaw);
        Assert.Equal(DcsgWaveform.Square, chip.GetWaveform(0));
        Assert.Equal(DcsgWaveform.Square, chip.GetWaveform(1));
        Assert.Equal(DcsgWaveform.RoundedSaw, chip.GetWaveform(2));
    }

    [Fact]
    public void NoiseChannel_MatchesTheStockLfsrOutput()
    {
        // With the tone channels silent, the wavetable variant must reproduce
        // the stock SN76489AN noise bit for bit (same LFSR and edge logic).
        var retro = new Sn76489An(ClockHz);
        retro.Reset();
        retro.Initialize(SampleRate);
        ConfigureNoiseOnly(retro);
        ConfigureNoiseOnly(chip);

        var stock = new int[1000];
        var wavetable = new int[1000];
        retro.Mix(stock, 500);
        chip.Mix(wavetable, 500);
        Assert.Equal(stock, wavetable);
    }

    [Fact]
    public void CopyStateFrom_RetroChip_CarriesTheRegisters()
    {
        var retro = new Sn76489An(ClockHz);
        retro.Reset();
        retro.Initialize(SampleRate);
        retro.WriteData(0x8E);
        retro.WriteData(0x0F);
        retro.WriteData(0x90);

        chip.CopyStateFrom(retro);
        Assert.Equal(254, chip.GetTonePeriod(0));
        Assert.Equal(0, chip.GetAttenuation(0));
    }

    [Fact]
    public void CopyStateFrom_WavetableChip_ContinuesTheTonePhase()
    {
        var first = new WavetableDcsg(ClockHz);
        first.Reset();
        first.Initialize(SampleRate);
        first.WriteData(0x8E);
        first.WriteData(0x0F);
        first.WriteData(0x90);

        first.Mix(new int[400], 200); // run the phase ahead

        var second = new WavetableDcsg(ClockHz);
        second.Reset();
        second.Initialize(SampleRate);
        second.WriteData(0x9F); // deliberately different state
        second.CopyStateFrom(first);

        var expected = new int[600];
        var actual = new int[600];
        first.Mix(expected, 300);
        second.Mix(actual, 300);
        Assert.Equal(expected, actual);
    }

    private int[] RenderWithWaveform(DcsgWaveform waveform)
    {
        chip.Reset();
        chip.Initialize(SampleRate);
        chip.SetWaveform(waveform);
        chip.WriteData(0x8E);
        chip.WriteData(0x0F);
        chip.WriteData(0x90);

        var buffer = new int[SampleRate];
        chip.Mix(buffer, SampleRate / 2);
        return buffer;
    }

    private static void ConfigureNoiseOnly(DcsgChipBase chip)
    {
        for (var channel = 0; channel < 3; channel++)
        {
            chip.WriteData((byte)(0x90 | (channel * 2 << 4) | 0x0F)); // tone silent
        }

        chip.WriteData(0xE0); // noise: rate 0, periodic mode
        chip.WriteData(0xF0); // noise loudest
    }
}
