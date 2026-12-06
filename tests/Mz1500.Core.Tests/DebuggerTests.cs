using Mz1500.Core.Debugger;
using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Unit tests for the Z80 disassembler, breakpoints, watchpoints, sound write trace,
/// and instruction/scanline stepping in <see cref="Mz1500Machine"/>.
/// </summary>
public class DebuggerTests
{
    [Fact]
    public void Z80Disassembler_DecodesBaseCbEdDdFdInstructions()
    {
        byte[] code =
        [
            0x00,                   // 0000: NOP
            0x3E, 0x42,             // 0001: LD A,$42
            0xCD, 0x34, 0x12,       // 0003: CALL $1234
            0xCB, 0x47,             // 0006: BIT 0,A
            0xED, 0xB0,             // 0008: LDIR
            0xDD, 0x7E, 0xFE,       // 000A: LD A,(IX-$02)
            0xFD, 0xCB, 0x05, 0xC6, // 000D: SET 0,(IY+$05)
            0x18, 0xFE,             // 0011: JR $0011
        ];

        byte Read(int addr) => (uint)addr < code.Length ? code[addr] : (byte)0;

        var lines = Z80Disassembler.DisassembleRange(Read, 0x0000, 8);
        Assert.Equal(8, lines.Count);
        Assert.Equal("NOP", lines[0].FullInstruction);
        Assert.Equal("LD A,$42", lines[1].FullInstruction);
        Assert.Equal("CALL $1234", lines[2].FullInstruction);
        Assert.True(lines[2].IsCallOrBlockRepeat);
        Assert.Equal((ushort)0x1234, lines[2].BranchTarget);
        Assert.Equal("BIT 0,A", lines[3].FullInstruction);
        Assert.Equal("LDIR", lines[4].FullInstruction);
        Assert.True(lines[4].IsCallOrBlockRepeat);
        Assert.Equal("LD A,(IX-$02)", lines[5].FullInstruction);
        Assert.Equal("SET 0,(IY+$05)", lines[6].FullInstruction);
        Assert.Equal(4, lines[6].Length);
        Assert.Equal("JR $0011", lines[7].FullInstruction);
    }

    [Fact]
    public void Debugger_BreakpointAndResume_StopsAndContinuesCleanly()
    {
        var machine = new Mz1500Machine();
        // Reset enters at 0000h in MonitorLow ROM: load tiny program into IPL ROM.
        var rom = new byte[0x1000];
        // 0000: JP $1200
        rom[0] = 0xC3;
        rom[1] = 0x00;
        rom[2] = 0x12;
        machine.Memory.LoadIplRom(rom);
        machine.Reset();

        // 1200: LD A,$55; LD ($2000),A; JR $1200
        machine.PokeMemory(0x1200, 0x3E);
        machine.PokeMemory(0x1201, 0x55);
        machine.PokeMemory(0x1202, 0x32);
        machine.PokeMemory(0x1203, 0x00);
        machine.PokeMemory(0x1204, 0x20);
        machine.PokeMemory(0x1205, 0x18);
        machine.PokeMemory(0x1206, 0xF9);

        machine.Debugger.AddBreakpoint(0x1202);
        machine.RunFrame();

        Assert.True(machine.Debugger.DidBreak);
        Assert.Equal((ushort)0x1202, machine.Cpu.Registers.PC);
        Assert.Equal(0x55, (byte)(machine.Cpu.Registers.AF >> 8));
        // Instruction at 1202h has NOT executed yet, so RAM 2000h is still 0.
        Assert.Equal(0x00, machine.PeekMemory(0x2000));

        // Remove breakpoint, prepare resume, and step one instruction: 2000h receives 55h.
        machine.Debugger.RemoveBreakpoint(0x1202);
        machine.Debugger.PrepareResume(machine.Cpu.Registers.PC);
        machine.StepInstruction();
        Assert.Equal(0x55, machine.PeekMemory(0x2000));
    }

    [Fact]
    public void Debugger_WriteWatchpoint_BreaksOnDataWrite()
    {
        var machine = new Mz1500Machine();
        var rom = new byte[0x1000];
        // 0000: LD A,$99; LD ($2100),A; JR 0005
        rom[0] = 0x3E; rom[1] = 0x99;
        rom[2] = 0x32; rom[3] = 0x00; rom[4] = 0x21;
        rom[5] = 0x18; rom[6] = 0xFE;
        machine.Memory.LoadIplRom(rom);
        machine.Reset();

        machine.Debugger.SetWatchpoint(0x2100, MemoryWatchMode.Write);
        machine.RunFrame();

        Assert.True(machine.Debugger.DidBreak);
        Assert.Equal(0x99, machine.PeekMemory(0x2100));
        Assert.Contains("2100h", machine.Debugger.BreakReason);
    }

    [Fact]
    public void Debugger_SoundTraceAndConditionBreak_RecordDcsgAndOpmWrites()
    {
        var machine = new Mz1500Machine();
        machine.OpmEnabled = true;
        machine.Debugger.SoundTraceEnabled = true;

        var rom = new byte[0x1000];
        // 0000: LD A,$85; OUT ($F2),A; LD A,$08; LD BC,$0708; OUT (C),A; LD A,$78; INC C; OUT (C),A; JR $0012
        rom[0x00] = 0x3E; rom[0x01] = 0x85;
        rom[0x02] = 0xD3; rom[0x03] = 0xF2;
        rom[0x04] = 0x3E; rom[0x05] = 0x08;
        rom[0x06] = 0x01; rom[0x07] = 0x08; rom[0x08] = 0x07;
        rom[0x09] = 0xED; rom[0x0A] = 0x79;
        rom[0x0B] = 0x3E; rom[0x0C] = 0x78;
        rom[0x0D] = 0x0C;
        rom[0x0E] = 0xED; rom[0x0F] = 0x79;
        rom[0x10] = 0x18; rom[0x11] = 0xFE;
        machine.Memory.LoadIplRom(rom);
        machine.Reset();

        machine.Debugger.SoundBreakChip = SoundLogChip.Ym2151;
        machine.Debugger.SoundBreakRegister = 0x08;
        machine.SyncDebugHooks();

        machine.RunFrame();

        Assert.True(machine.Debugger.DidBreak);
        Assert.Contains("OPM Reg 08h", machine.Debugger.BreakReason);
        Assert.Equal(0x0F, machine.Opm.GetKeyOnMask(0));

        var logs = machine.Debugger.SnapshotSoundLogs();
        Assert.Contains(logs, l => l.Chip == SoundLogChip.Dcsg1 && l.Value == 0x85);
        Assert.Contains(logs, l => l.Chip == SoundLogChip.Ym2151 && l.RegisterOrPort == 0x08 && l.Value == 0x78);
    }

    [Fact]
    public void Machine_StepScanline_AdvancesFullFrameToExactFrameCount()
    {
        var machine = new Mz1500Machine();
        var rom = new byte[0x1000];
        rom[0] = 0x18; rom[1] = 0xFE; // JR $0000
        machine.Memory.LoadIplRom(rom);
        machine.Reset();

        Assert.Equal(0, machine.FrameCount);
        Assert.Equal(0, machine.CurrentScanline);

        for (var i = 0; i < HardwareConstants.ScanlinesPerFrame; i++)
        {
            machine.StepScanline();
        }

        Assert.Equal(1, machine.FrameCount);
        Assert.Equal(0, machine.CurrentScanline);
    }

    [Fact]
    public void Debugger_LoadSymbols_ParsesStandardFormats()
    {
        var debugger = new MachineDebugger();
        var count = debugger.LoadSymbolsFromText(
            """
            ; comment
            1200 START_MAIN
            KEY_SCAN EQU $0850
            PLAY_BGM = 0xC100
            """);

        Assert.Equal(3, count);
        Assert.True(debugger.TryGetSymbol(0x1200, out var s1) && s1 == "START_MAIN");
        Assert.True(debugger.TryGetSymbol(0x0850, out var s2) && s2 == "KEY_SCAN");
        Assert.True(debugger.TryGetSymbol(0xC100, out var s3) && s3 == "PLAY_BGM");
    }
}
