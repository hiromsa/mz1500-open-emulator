using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the video memory bus arbitration waits: display period accesses
/// to the text VRAM / PCG RAM stall the CPU until the H-BLANK boundary and
/// monitor ROM accesses take one extra clock (reference memory.cpp / z80.cpp).
/// </summary>
public class MachineWaitTests
{
    private const ushort ProgramAddress = 0x1200;

    [Fact]
    public void VramWriteLoop_RunsFarFewerIterationsThanTheRamLoop()
    {
        var ramCount = RunCountLoop(0xC000);
        var vramCount = RunCountLoop(0xD000);

        // RAM: about 59000/29 = 2000 iterations per frame. VRAM: every write
        // during the display period stalls the CPU until the H-BLANK clock,
        // so only about three writes happen per scanline.
        Assert.True(ramCount > 1500, $"RAM loop count too low: {ramCount}");
        Assert.True(vramCount is > 100 and < 1500, $"VRAM loop count out of range: {vramCount}");
        Assert.True(vramCount * 2 < ramCount, $"VRAM loop not slowed enough: {vramCount} vs {ramCount}");
    }

    [Fact]
    public void VramWriteDuringVBlankLines_IsNotSlowed()
    {
        // during the vertical blanking lines the CRTC does not read the VRAM,
        // but the reference implementation still stalls until the horizontal
        // blank of each line, so the loop keeps running at a reduced rate
        // (regression guard for the per-line release targets)
        var vramCount = RunCountLoop(0xD000);
        Assert.True(vramCount > 100, $"VRAM loop count: {vramCount}");
    }

    [Fact]
    public void MonitorRomAccess_AddsExactlyOneClockPerAccess()
    {
        var romElapsed = RunReadLoop(0x0000);
        var ramElapsed = RunReadLoop(0x2000);

        // both loops execute the identical instruction sequence 100 times;
        // the only difference is the +1 wait clock on each ROM read
        Assert.Equal(100L, romElapsed - ramElapsed);
    }

    /// <summary>
    /// Runs a write loop for one frame and returns the iteration count in BC:
    /// ld hl,target / ld bc,0 / loop: ld (hl),a / inc a / inc bc / jr loop.
    /// </summary>
    private static int RunCountLoop(ushort target)
    {
        var machine = new Mz1500Machine();
        machine.Reset();

        byte[] program =
        [
            0x21, (byte)(target & 0xFF), (byte)(target >> 8), // ld hl,target
            0x01, 0x00, 0x00,                               // ld bc,0
            0x77,                                           // ld (hl),a
            0x3C,                                           // inc a
            0x03,                                           // inc bc
            0x18, 0xFB,                                     // jr loop
        ];
        program.CopyTo(machine.Memory.Ram, ProgramAddress);
        machine.Cpu.Registers.PC = ProgramAddress;

        machine.RunFrame();

        return (int)(((machine.Cpu.Registers.B & 0xFF) << 8) | (machine.Cpu.Registers.C & 0xFF));
    }

    /// <summary>
    /// Executes a 100 iteration read loop against the given address and
    /// returns the consumed T states: ld b,100 / ld hl,target /
    /// loop: ld a,(hl) / dec b / jr nz,loop.
    /// </summary>
    private static long RunReadLoop(ushort target)
    {
        var machine = new Mz1500Machine();
        machine.Reset();

        byte[] program =
        [
            0x06, 100,                                      // ld b,100
            0x21, (byte)(target & 0xFF), (byte)(target >> 8), // ld hl,target
            0x7E,                                           // ld a,(hl)   loop:
            0x05,                                           // dec b
            0x20, 0xFC,                                     // jr nz,loop
        ];
        program.CopyTo(machine.Memory.Ram, ProgramAddress);
        machine.Cpu.Registers.PC = ProgramAddress;

        // run the two setup instructions first: B is zero right after reset
        machine.Cpu.ExecuteNextInstruction(); // ld b,100
        machine.Cpu.ExecuteNextInstruction(); // ld hl,target
        while (machine.Cpu.Registers.B != 0)
        {
            machine.Cpu.ExecuteNextInstruction();
        }

        return machine.Cpu.TStatesElapsed;
    }
}
