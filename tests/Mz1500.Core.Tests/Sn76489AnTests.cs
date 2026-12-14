using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the SN76489AN PSG: command latching, register updates and mixing.
/// </summary>
public class Sn76489AnTests
{
    private const double ClockHz = HardwareConstants.CpuClockHz;
    private const int SampleRate = 48000;

    private readonly Sn76489An psg = new(ClockHz);

    public Sn76489AnTests()
    {
        psg.Reset();
        psg.Initialize(SampleRate);
    }

    [Fact]
    public void ToneFrequency_IsWrittenInTwoBytes()
    {
        psg.WriteData(0x8E); // latch ch0 tone, low nibble = E
        psg.WriteData(0x0F); // high 6 bits -> divider = 0x0FE (254)
        Assert.Equal(254, psg.GetTonePeriod(0));
    }

    [Fact]
    public void ToneFrequency_ZeroDivider_IsReplacedBy0x400()
    {
        psg.WriteData(0x80); // latch ch0 tone, divider low = 0
        psg.WriteData(0x00); // divider high = 0
        Assert.Equal(0x400, psg.GetTonePeriod(0));
    }

    [Fact]
    public void VolumeCommands_SetTheAttenuation()
    {
        psg.WriteData(0x90); // ch0 attenuation 0 (loudest)
        psg.WriteData(0x9F); // ch0 attenuation 15 (silent)
        psg.WriteData(0xF0); // noise attenuation 0
        Assert.Equal(15, psg.GetAttenuation(0));
        Assert.Equal(0, psg.GetAttenuation(3));
    }

    [Fact]
    public void Reset_SilencesAllChannels()
    {
        psg.WriteData(0x90);
        psg.Reset();
        Assert.Equal(15, psg.GetAttenuation(0));
    }

    [Fact]
    public void NoiseRate3_FollowsChannel2TonePeriod()
    {
        // Set channel 2 tone divider to 100.
        psg.WriteData(0xC4); // latch ch2 tone, low nibble = 4
        psg.WriteData(0x06); // high 6 bits -> divider = 100
        Assert.Equal(100, psg.GetTonePeriod(2));

        psg.WriteData(0xE3); // noise: rate 3 (follows ch2), periodic mode
        Assert.Equal(100 << 1, psg.GetTonePeriod(3));
    }

    [Fact]
    public void NoiseRate3_UpdatesWhenChannel2LowNibbleChanges()
    {
        psg.WriteData(0xC4); // latch ch2 tone, low nibble = 4
        psg.WriteData(0x06); // high 6 bits -> divider = 100
        psg.WriteData(0xE3); // noise: rate 3 (follows ch2), periodic mode

        psg.WriteData(0xCA); // update ch2 low nibble only -> divider = 106
        Assert.Equal(106, psg.GetTonePeriod(2));
        Assert.Equal(106 << 1, psg.GetTonePeriod(3));
    }

    [Fact]
    public void Mix_PeriodicNoiseRate3_Produces15StepFrequency()
    {
        psg.WriteData(0xC0); // ch2 divider low = 0
        psg.WriteData(0x01); // ch2 divider = 16 -> shift rate = 3579545 / (32 * 16) ~= 6991.3 Hz
        psg.WriteData(0xDF); // ch2 silent
        psg.WriteData(0xE3); // noise: rate 3 (follows ch2), periodic mode
        psg.WriteData(0xF0); // noise attenuation 0

        // A 15-bit TI SN76489AN LFSR repeats every 15 shifts in periodic mode:
        // 3579545 / (32 * 16 * 15) ~= 466.1 Hz.
        var buffer = new int[SampleRate * 2];
        psg.Mix(buffer, SampleRate);
        var risingCrossings = 0;
        for (var i = 1; i < SampleRate; i++)
        {
            if (buffer[2 * (i - 1)] < 0 && buffer[2 * i] >= 0)
            {
                risingCrossings++;
            }
        }

        Assert.InRange(risingCrossings, 460, 472);
    }

    [Fact]
    public void NoiseLfsr_Has15BitPeriodicAndMaximalWhitePeriods()
    {
        var probe = new NoiseProbeDcsg(ClockHz);
        probe.Reset();
        probe.Initialize(SampleRate);

        probe.WriteData(0xE0); // periodic noise
        var periodicStates = new Dictionary<uint, int>();
        int periodicLength;
        for (var step = 0; ; step++)
        {
            if (periodicStates.TryGetValue(probe.CurrentNoiseGenerator, out var firstStep))
            {
                periodicLength = step - firstStep;
                break;
            }

            periodicStates[probe.CurrentNoiseGenerator] = step;
            probe.StepNoise();
        }

        Assert.Equal(15, periodicLength);

        probe.WriteData(0xE4); // white noise
        var whiteStates = new Dictionary<uint, int>();
        int whiteLength;
        for (var step = 0; ; step++)
        {
            if (whiteStates.TryGetValue(probe.CurrentNoiseGenerator, out var firstStep))
            {
                whiteLength = step - firstStep;
                break;
            }

            whiteStates[probe.CurrentNoiseGenerator] = step;
            probe.StepNoise();
        }

        Assert.Equal(32767, whiteLength);
    }

    [Fact]
    public void Mix_WithAllChannelsSilent_ProducesSilence()
    {
        var buffer = new int[200];
        psg.Mix(buffer, 100);
        Assert.All(buffer, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Mix_ToneProducesTheExpectedFrequency()
    {
        psg.WriteData(0x8E); // ch0 tone divider = 254 (about 440 Hz)
        psg.WriteData(0x0F);
        psg.WriteData(0x90); // ch0 attenuation 0

        // Render one second and count output transitions: the tone frequency is
        // clock / (32 * divider) = 3579545 / (32 * 254) = about 440.2 Hz.
        var buffer = new int[SampleRate * 2];
        psg.Mix(buffer, SampleRate);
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
    public void Mix_RespectsThePerChipChannelGains()
    {
        var leftOnly = new Sn76489An(ClockHz, leftGain: 1.0, rightGain: 0.0);
        leftOnly.Reset();
        leftOnly.Initialize(SampleRate);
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
    public void Mix_Attenuation15_OutputIsSilent()
    {
        psg.WriteData(0x8E);
        psg.WriteData(0x0F);
        psg.WriteData(0x9F); // attenuation 15 = silent

        var buffer = new int[200];
        psg.Mix(buffer, 100);
        Assert.All(buffer, sample => Assert.Equal(0, sample));
    }

    private sealed class NoiseProbeDcsg(double clockHz) : DcsgChipBase(clockHz)
    {
        public override string Name => "NoiseProbe";

        public uint CurrentNoiseGenerator => NoiseGenerator;

        public void StepNoise() => AdvanceNoise();

        public override void Mix(Span<int> buffer, int sampleCount)
        {
        }
    }
}
