using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>Tests for the YM2151 (OPM) wrapper: register protocol, timers, status and synthesis.</summary>
public class Ym2151Tests
{
    internal const int SampleRate = 48000;

    [Fact]
    public void WriteAddress_LatchesRegister_DataGoesToLatchedRegister()
    {
        var chip = new Ym2151(3579545);
        chip.WriteAddress(0x28);
        chip.WriteData(0x4C);
        chip.WriteAddress(0x30);
        chip.WriteData(0x80);

        Assert.True(chip.TryGetRegister(0x28, out var kc));
        Assert.Equal(0x4C, kc);
        Assert.True(chip.TryGetRegister(0x30, out var kf));
        Assert.Equal(0x80, kf);
        Assert.False(chip.TryGetRegister(0x20, out _));
    }

    [Fact]
    public void Reset_ClearsRegisterLog_AndStatus()
    {
        var chip = new Ym2151(3579545);
        chip.WriteAddress(0x28);
        chip.WriteData(0x4C);
        chip.Reset();

        Assert.False(chip.TryGetRegister(0x28, out _));
        Assert.Equal(0, chip.ReadStatus() & 0x7F);
    }

    [Fact]
    public void StatusRead_ShowsBusyAfterRegisterWrite_ThenClears()
    {
        var chip = new Ym2151(3579545);
        chip.WriteAddress(0x60);
        chip.WriteData(0x00);

        // Immediately after the write the chip reports busy (bit 7).
        Assert.Equal(0x80, chip.ReadStatus());

        // With the clock advanced beyond the busy period (no new write) it is clear.
        chip.SetClockProvider(() => 1000);
        Assert.Equal(0, chip.ReadStatus());
    }

    [Fact]
    public void TimerBOverflow_SetsStatusBit_AndRaisesIrqEvent()
    {
        var chip = new Ym2151(3579545);
        chip.Initialize(SampleRate);
        var events = new List<bool>();
        chip.IrqChanged += events.Add;

        // Timer B period 256*16*64 = 262144 chip clocks; enable + IRQ enable.
        chip.WriteAddress(0x12);
        chip.WriteData(0x00);
        chip.WriteAddress(0x14);
        chip.WriteData(0x0A);
        Assert.Equal(0x80, chip.ReadStatus()); // consume the busy flag

        chip.AdvanceChipClocks(262143);
        Assert.Equal(0, chip.ReadStatus() & 0x7F);

        chip.AdvanceChipClocks(2);
        Assert.Equal(0x02, chip.ReadStatus() & 0x7F);
        Assert.True(events.Count > 0);
        Assert.True(events[^1]);

        // Writing the flag reset bit clears the overflow flag and the IRQ.
        var now = 1000L;
        chip.SetClockProvider(() => now);
        chip.WriteAddress(0x14);
        chip.WriteData(0x20);
        Assert.Equal(0x80, chip.ReadStatus()); // busy right after the write, timer flag cleared
        now += chip.BusyPeriodTStates; // advance beyond the busy period
        Assert.Equal(0x00, chip.ReadStatus());
        Assert.False(events[^1]);
    }

    [Fact]
    public void TimerAOverflow_SetsStatusBit_WhenEnabled()
    {
        var chip = new Ym2151(3579545);
        chip.Initialize(SampleRate);
        // Timer A: 1024*64 = 65536 clocks; enable + flag enable (bit 2).
        chip.WriteAddress(0x10);
        chip.WriteData(0x00);
        chip.WriteAddress(0x11);
        chip.WriteData(0x00);
        chip.WriteAddress(0x14);
        chip.WriteData(0x05);
        chip.SetClockProvider(() => 1000);
        chip.ReadStatus();

        chip.AdvanceChipClocks(65540);
        Assert.Equal(0x01, chip.ReadStatus() & 0x7F);
    }

    [Fact]
    public void Mix_WithoutVoices_ProducesSilence()
    {
        var chip = new Ym2151(3579545);
        chip.Initialize(SampleRate);
        var buffer = new int[2 * 1000];
        chip.Mix(buffer, 1000);
        Assert.All(buffer, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Mix_ProgrammedNote_ProducesTone_AndDecaysAfterKeyOff()
    {
        var chip = new Ym2151(3579545);
        chip.Initialize(SampleRate);
        Ym2151PitchTests.ProgramTestNote(chip, keyOn: true);

        var buffer = new int[2 * SampleRate / 5];
        chip.Mix(buffer, SampleRate / 5);
        var peak = buffer.Select(Math.Abs).Max();
        Assert.True(peak > 800, $"expected an audible note, peak was {peak}");

        // Key off: the release finishes quickly and the tail end is silent.
        chip.WriteAddress(0x08);
        chip.WriteData(0x00);
        var tail = new int[2 * SampleRate / 2];
        chip.Mix(tail, SampleRate / 2);
        var lateTailPeak = tail[(2 * 16000)..].Select(Math.Abs).Max();
        Assert.True(lateTailPeak < peak / 10, $"expected decay, late tail peak was {lateTailPeak}");
    }
}
