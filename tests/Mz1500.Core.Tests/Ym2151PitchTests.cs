using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>Pitch measurement of the YM2151 output and chip clock switching.</summary>
public class Ym2151PitchTests
{
    [Fact]
    public void ChipClockChange_ChangesTheOutputPitch()
    {
        const int samples = 49152;
        var reference = MeasureFrequency(Ym2151.ReferenceClockHz, samples);
        var standard = MeasureFrequency(Ym2151.StandardClockHz, samples);

        // The test voice sounds about 537 Hz at 4 MHz; 3.58 MHz is 10.5% lower.
        Assert.InRange(reference, 520, 555);
        Assert.InRange(standard, 460, 500);
        var ratio = standard / reference;
        Assert.InRange(ratio, 0.875, 0.915);
    }

    private static double MeasureFrequency(int clockHz, int samples)
    {
        var chip = new Ym2151(3579545);
        chip.SetChipClock(clockHz);
        chip.Initialize(Ym2151Tests.SampleRate);
        ProgramTestNote(chip);

        var buffer = new int[2 * samples];
        chip.Mix(buffer, samples);
        var crossings = 0;
        for (var i = 1; i < samples; i++)
        {
            if (buffer[2 * (i - 1)] < 0 && buffer[2 * i] >= 0)
            {
                crossings++;
            }
        }

        return crossings * (double)Ym2151Tests.SampleRate / samples;
    }

    /// <summary>Programs a simple single operator voice on channel 0 (algorithm 7).</summary>
    internal static void ProgramTestNote(Ym2151 chip, bool keyOn = true)
    {
        void Write(int register, int value)
        {
            chip.WriteAddress((byte)register);
            chip.WriteData((byte)value);
        }

        Write(0x08, 0x00); // key off channel 0
        Write(0x20, 0xC7); // RL = L+R, FB = 0, ALG = 7 (all carriers)
        Write(0x28, 0x4C); // KC
        Write(0x30, 0x80); // KF
        Write(0x40, 0x01); // op0: DT1 = 0, MUL = 1
        Write(0x60, 0x00); // op0: TL = 0
        Write(0x80, 0x1F); // op0: KS = 0, AR = 31 (fast attack)
        Write(0xA0, 0x1F); // op0: AME = 0, D1R = 31 (fast decay)
        Write(0xC0, 0x05); // op0: DT2 = 0, D2R = 5
        Write(0xE0, 0x5F); // op0: D1L = 5, RR = 15 (fast release)
        if (keyOn)
        {
            Write(0x08, 0x08); // key on: channel 0 (bits 0-2), operator 0 (bit 3)
        }
    }
}
