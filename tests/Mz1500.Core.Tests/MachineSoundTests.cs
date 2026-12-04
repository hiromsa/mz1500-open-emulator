using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Machine level tests for the sound hardware: PSG port routing (E9h/F2h/F3h),
/// the 8253 BEEP timer and the 8255 port C sound gate, driven by real Z80 programs.
/// </summary>
public class MachineSoundTests
{
    [Fact]
    public void PortF2_WritesOnlyTheLeftPsg()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        RunProgram(machine, [0x3E, 0x8E, 0xD3, 0xF2, 0x18, 0xFE]); // ld a,8Eh / out (F2h),a / jr $

        Assert.Equal(0x0E, machine.PsgLeft.GetTonePeriod(0));
        Assert.Equal(1, machine.PsgRight.GetTonePeriod(0)); // reset value
    }

    [Fact]
    public void PortE9_WritesBothPsgs()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        RunProgram(machine, [0x3E, 0x8E, 0xD3, 0xE9, 0x18, 0xFE]); // ld a,8Eh / out (E9h),a / jr $

        Assert.Equal(0x0E, machine.PsgLeft.GetTonePeriod(0));
        Assert.Equal(0x0E, machine.PsgRight.GetTonePeriod(0));
    }

    [Fact]
    public void Beep_WithSoundGateEnabled_ProducesSignalChanges()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        RunProgram(machine,
        [
            0x3E, 0x36, 0x32, 0x07, 0xE0, // ld a,36h / ld (E007h),a : 8253 ch0 mode 3
            0x3E, 0x20, 0x32, 0x04, 0xE0, // ld a,20h / ld (E004h),a : count LSB (800 -> ~1.1 kHz)
            0x3E, 0x03, 0x32, 0x04, 0xE0, // ld a,03h / ld (E004h),a : count MSB
            0x3E, 0x01, 0x32, 0x03, 0xE0, // ld a,01h / ld (E003h),a : BSR set PC0 (gate on)
            0x18, 0xFE,                   // jr $
        ]);

        Assert.True(machine.Beep.SignalChanges > 100, $"changes: {machine.Beep.SignalChanges}");
    }

    [Fact]
    public void Beep_WithSoundGateDisabled_StaysSilent()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        RunProgram(machine,
        [
            0x3E, 0x36, 0x32, 0x07, 0xE0, // ld a,36h / ld (E007h),a : 8253 ch0 mode 3
            0x3E, 0x20, 0x32, 0x04, 0xE0, // ld a,20h / ld (E004h),a : count LSB
            0x3E, 0x03, 0x32, 0x04, 0xE0, // ld a,03h / ld (E004h),a : count MSB
            0x18, 0xFE,                   // jr $  (gate stays off)
        ]);

        Assert.Equal(0, machine.Beep.SignalChanges);
    }

    [Fact]
    public void E008Write_GatesTheBeepCounter()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        RunProgram(machine,
        [
            0x3E, 0x36, 0x32, 0x07, 0xE0, // ld a,36h / ld (E007h),a : 8253 ch0 mode 3
            0x3E, 0x20, 0x32, 0x04, 0xE0, // ld a,20h / ld (E004h),a : count LSB
            0x3E, 0x03, 0x32, 0x04, 0xE0, // ld a,03h / ld (E004h),a : count MSB
            0x3E, 0x01, 0x32, 0x03, 0xE0, // ld a,01h / ld (E003h),a : BSR set PC0
            0x3E, 0x01, 0x32, 0x08, 0xE0, // ld a,01h / ld (E008h),a : gate 0 on
            0x18, 0xFE,                   // jr $
        ]);

        var before = machine.Beep.SignalChanges;
        Assert.True(before > 20, $"no oscillation: {before}");

        // Stop the tone by gating the counter off through E008h (bit 0 = 0),
        // the way ROPOKO and other games silence the BEEP.
        machine.Memory.Ram[0x1200] = 0xAF; // xor a
        machine.Memory.Ram[0x1201] = 0x32; // ld (E008h),a
        machine.Memory.Ram[0x1202] = 0x08;
        machine.Memory.Ram[0x1203] = 0xE0;
        machine.Memory.Ram[0x1204] = 0x18; // jr $
        machine.Memory.Ram[0x1205] = 0xFE;
        machine.Cpu.Registers.PC = 0x1200;
        for (var frame = 0; frame < 5; frame++)
        {
            machine.RunFrame();
        }

        // The gated counter holds its output high, so the oscillation stops.
        Assert.True(machine.Pit.GetOutput(0));
        Assert.True(machine.Beep.SignalChanges - before < 5,
            $"changes kept increasing: {before} -> {machine.Beep.SignalChanges}");

        // Writing bit 0 = 1 restarts the counter (and the tone).
        machine.Memory.Ram[0x1200] = 0x3E; // ld a,01h
        machine.Memory.Ram[0x1201] = 0x01;
        machine.Memory.Ram[0x1202] = 0x32; // ld (E008h),a
        machine.Memory.Ram[0x1203] = 0x08;
        machine.Memory.Ram[0x1204] = 0xE0;
        machine.Memory.Ram[0x1205] = 0x18; // jr $
        machine.Memory.Ram[0x1206] = 0xFE;
        machine.Cpu.Registers.PC = 0x1200;
        for (var frame = 0; frame < 5; frame++)
        {
            machine.RunFrame();
        }

        Assert.True(machine.Beep.SignalChanges - before >= 10,
            $"gate on did not restart the tone: {before} -> {machine.Beep.SignalChanges}");
    }

    [Fact]
    public void RunFrame_GeneratesSoundSamples()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        for (var frame = 0; frame < 60; frame++)
        {
            machine.RunFrame();
        }

        var expected = (long)(48000.0 * 60 * HardwareConstants.TStatesPerFrame / HardwareConstants.CpuClockHz);
        Assert.InRange(machine.Sound.AvailableSamples, expected - 60, expected + 60);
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
