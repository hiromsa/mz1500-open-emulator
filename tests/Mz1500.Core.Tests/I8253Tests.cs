using Mz1500.Core.Io;
using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the 8253 PIT register access protocol and timer operation.
/// </summary>
public class I8253Tests
{
    private readonly I8253 pit = new(HardwareConstants.PitChannel0ClockHz, HardwareConstants.CpuClockHz);

    [Fact]
    public void WriteCount_LsbThenMsb_IsStored()
    {
        pit.Reset();

        pit.Write(0xE007, 0x74); // counter 1: mode 3, LSB+MSB
        pit.Write(0xE005, 0x34); // LSB
        pit.Write(0xE005, 0x12); // MSB

        // The count register reaches the counter on the first input clock
        // after the write (the delay); drive one falling edge on the
        // external clock line to load it.
        pit.WriteClockLine(1, true, 0);
        pit.WriteClockLine(1, false, 4);

        // Read back: LSB first, then MSB (latched on first read).
        Assert.Equal(0x34, pit.Read(0xE005));
        Assert.Equal(0x12, pit.Read(0xE005));
    }

    [Fact]
    public void WriteCount_MsbOnly_IsStoredInHighByte()
    {
        pit.Reset();

        pit.Write(0xE007, 0x24); // counter 0: mode 2, MSB only
        pit.Write(0xE004, 0x0C); // MSB -> count = 0x0C00

        pit.AdvanceTo(4); // one clock pulse loads the count register (delay = 1)

        // MSB-only mode: a single read returns the high byte.
        Assert.Equal(0x0C, pit.Read(0xE004));
    }

    [Fact]
    public void LatchCommand_FreezesTheCountValue()
    {
        pit.Reset();

        pit.Write(0xE007, 0x30); // counter 0: mode 0, LSB+MSB
        pit.Write(0xE004, 0xCD);
        pit.Write(0xE004, 0xAB);

        pit.AdvanceTo(4); // one clock pulse loads the count register (delay = 1)

        pit.Write(0xE007, 0x00); // latch counter 0

        Assert.Equal(0xCD, pit.Read(0xE004));
        Assert.Equal(0xAB, pit.Read(0xE004));
    }

    [Fact]
    public void Read_WithoutLatchOrProtocol_ReturnsLatchedValue()
    {
        pit.Reset();

        pit.Write(0xE007, 0x10); // counter 0: mode 0, LSB only
        pit.Write(0xE004, 0x5A);

        pit.AdvanceTo(4); // one clock pulse loads the count register (delay = 1)

        Assert.Equal(0x5A, pit.Read(0xE004));
    }

    [Fact]
    public void HandlesAddress_CoversE004ToE007Only()
    {
        Assert.True(pit.HandlesAddress(0xE004));
        Assert.True(pit.HandlesAddress(0xE007));
        Assert.False(pit.HandlesAddress(0xE003));
        Assert.False(pit.HandlesAddress(0xE008));
    }

    [Fact]
    public void Mode3_GeneratesSquareWaveAtClockDividedByCount()
    {
        pit.Reset();
        var rising = 0;
        pit.OutputChanged += (_, level, _) => rising += level ? 1 : 0;

        pit.Write(0xE007, 0x36); // counter 0: mode 3, LSB+MSB
        pit.Write(0xE004, 0x7E); // LSB
        pit.Write(0xE004, 0x03); // MSB -> count 894 -> 894886.25/894 = 1000.99 Hz

        // Run 0.1 seconds of machine time: expect about 100 rising edges.
        pit.AdvanceTo((long)(HardwareConstants.CpuClockHz / 10));
        Assert.InRange(rising, 95, 106);
    }

    [Fact]
    public void GateLow_StopsCounting()
    {
        pit.Reset();
        var edges = 0;
        pit.OutputChanged += (_, _, _) => edges++;

        pit.Write(0xE007, 0x36);
        pit.Write(0xE004, 0x7E);
        pit.Write(0xE004, 0x03);
        pit.SetGate(0, false);
        pit.AdvanceTo((long)(HardwareConstants.CpuClockHz / 10));

        Assert.Equal(0, edges);
    }

    [Fact]
    public void Mode0_RaisesOutputOnceAtTerminalCount()
    {
        pit.Reset();

        pit.Write(0xE007, 0x30); // counter 0: mode 0, LSB+MSB
        pit.Write(0xE004, 0x0A); // count 10
        pit.Write(0xE004, 0x00);
        Assert.False(pit.GetOutput(0)); // mode 0 starts low

        // Count edges while the counter is running (not the initial mode set transition).
        var rising = 0;
        var falling = 0;
        pit.OutputChanged += (_, level, _) =>
        {
            if (level)
            {
                rising++;
            }
            else
            {
                falling++;
            }
        };

        pit.AdvanceTo(100); // 100 T states = 25 pulses > 10 counts
        Assert.True(pit.GetOutput(0));
        Assert.Equal(1, rising);
        Assert.Equal(0, falling);
    }

    [Fact]
    public void ReadWhileCounting_ReturnsTheLiveCount()
    {
        pit.Reset();

        pit.Write(0xE007, 0x36); // counter 0: mode 3, LSB+MSB
        pit.Write(0xE004, 0xE8); // LSB
        pit.Write(0xE004, 0x03); // MSB -> count 1000
        pit.AdvanceTo(1600); // 1600 T states = 400 pulses -> live count 600

        var lsb = pit.Read(0xE004);
        var msb = pit.Read(0xE004);
        var count = lsb | (msb << 8);
        Assert.InRange(count, 500, 700);
    }

    [Fact]
    public void WriteClockLine_OnlyFallingEdgesClockTheCounter()
    {
        pit.Reset();

        pit.Write(0xE007, 0x54); // counter 1: mode 2, LSB only
        pit.Write(0xE005, 0x04); // count 4

        var outputLowCount = 0;
        pit.OutputChanged += (channel, level, _) =>
        {
            if (channel == 1 && !level)
            {
                outputLowCount++;
            }
        };

        // Rising edges must not count; only the falling edges do.
        pit.WriteClockLine(1, true, 0);
        pit.WriteClockLine(1, false, 4); // delay consumed, count loads
        pit.WriteClockLine(1, true, 8);
        pit.WriteClockLine(1, false, 12); // count 4 -> 3
        pit.WriteClockLine(1, true, 16);
        pit.WriteClockLine(1, false, 20); // count 3 -> 2
        pit.WriteClockLine(1, true, 24);
        pit.WriteClockLine(1, false, 28); // count 2 -> 1 -> output low

        Assert.Equal(1, outputLowCount);
    }

    [Fact]
    public void CountRewriteWhileClockLineLow_SwallowsOnlyOneClock()
    {
        pit.Reset();

        var rising = 0;
        pit.OutputChanged += (channel, level, _) =>
        {
            if (channel == 2 && level)
            {
                rising++;
            }
        };

        pit.Write(0xE007, 0xB0); // counter 2: mode 0, LSB+MSB
        // Arm the counter while its clock line is low (e.g. right after the
        // OUT1 falling edge): delay = prev_in ? 2 : 1 -> 1.
        pit.WriteClockLine(2, true, 0);
        pit.WriteClockLine(2, false, 4);
        pit.Write(0xE006, 0x01); // count 1
        pit.Write(0xE006, 0x00);

        pit.WriteClockLine(2, true, 8);
        pit.WriteClockLine(2, false, 12); // 1st falling edge: delay consumed, count loads
        Assert.False(pit.GetOutput(2));

        pit.WriteClockLine(2, true, 16);
        pit.WriteClockLine(2, false, 20); // 2nd falling edge: count 1 -> 0, fires
        Assert.True(pit.GetOutput(2));
        Assert.Equal(1, rising);
    }

    [Fact]
    public void CountRewriteWhileClockLineHigh_SwallowsTwoClocks()
    {
        pit.Reset();

        var rising = 0;
        pit.OutputChanged += (channel, level, _) =>
        {
            if (channel == 2 && level)
            {
                rising++;
            }
        };

        pit.Write(0xE007, 0xB0); // counter 2: mode 0, LSB+MSB
        pit.WriteClockLine(2, true, 0); // clock line is high while re-arming -> delay = 2
        pit.Write(0xE006, 0x01); // count 1
        pit.Write(0xE006, 0x00);

        pit.WriteClockLine(2, false, 4); // 1st falling edge: swallowed (delay 2 -> 1)
        pit.WriteClockLine(2, true, 8);
        pit.WriteClockLine(2, false, 12); // 2nd: swallowed (delay -> 0), count loads
        pit.WriteClockLine(2, true, 16);
        Assert.False(pit.GetOutput(2));

        pit.WriteClockLine(2, false, 20); // 3rd: count 1 -> 0, fires (PACMAN jingle case)
        Assert.True(pit.GetOutput(2));
        Assert.Equal(1, rising);
    }

    /// <summary>
    /// ROPOKO style timer chain: channel 1 counts video BLANK clocks
    /// (one falling edge per scanline, count 392) and channel 2 (mode 0,
    /// count 1, re-armed by the interrupt handler while the clock line is
    /// low) raises OUT2 on every second OUT1 falling edge, i.e. every
    /// 784 lines = about 20 Hz at 15700 lines/s (reference CSP intlog).
    /// </summary>
    [Fact]
    public void TimerInterruptChain_RisesEvery784Lines()
    {
        pit.Reset();

        var log = new List<string>();
        pit.OutputChanged += (channel, level, tState) =>
            log.Add($"ch{channel}{(level ? 'H' : 'L')}@{(tState / HardwareConstants.ClocksPerScanline):0.##}");

        var risingT = new List<double>();
        pit.OutputChanged += (channel, level, tState) =>
        {
            if (channel == 1)
            {
                // OUT1 drives the channel 2 clock line (machine wiring).
                pit.WriteClockLine(2, level, tState);
                return;
            }

            if (channel != 2 || !level)
            {
                return;
            }

            risingT.Add(tState);

            // The interrupt handler re-arms channel 2 right after the OUT1
            // falling edge, so its clock line is low (delay = 1).
            pit.Write(0xE007, 0xB0); // counter 2: mode 0, LSB+MSB
            pit.Write(0xE006, 0x01);
            pit.Write(0xE006, 0x00);
        };

        pit.Write(0xE007, 0x74); // counter 1: mode 2, LSB+MSB
        pit.Write(0xE005, 0x88); // count 392
        pit.Write(0xE005, 0x01);
        pit.Write(0xE007, 0xB0); // counter 2: mode 0, LSB+MSB
        pit.Write(0xE006, 0x01); // count 1
        pit.Write(0xE006, 0x00);

        // After power on both clock lines are high (OUT1 is high, BLANK starts
        // in the blanking period).
        pit.WriteClockLine(1, true, -1);
        pit.WriteClockLine(2, true, -1);

        // Feed the BLANK derived clock line for 10 frames of scanlines:
        // it falls at clock 160 and rises at clock 220 of every 228T line.
        for (var line = 0; line < 10 * HardwareConstants.ScanlinesPerFrame; line++)
        {
            var t = line * (double)HardwareConstants.ClocksPerScanline;
            pit.WriteClockLine(1, false, t + HardwareConstants.HBlankStartClock);
            pit.WriteClockLine(1, true, t + HardwareConstants.BlankEndClock);
        }

        Assert.True(risingT.Count >= 2, $"expected at least 2 interrupts, got {risingT.Count} at lines [{string.Join(',', risingT.Select(t => t / HardwareConstants.ClocksPerScanline))}] log=[{string.Join(' ', log)}]");
        var interval = risingT[^1] - risingT[^2];
        var expected = 784.0 * HardwareConstants.ClocksPerScanline;
        Assert.InRange(interval, expected - HardwareConstants.ClocksPerScanline, expected + HardwareConstants.ClocksPerScanline);
    }
}
