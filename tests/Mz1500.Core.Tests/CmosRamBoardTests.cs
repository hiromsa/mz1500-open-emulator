using Mz1500.Core.Machine;
using Mz1500.Core.Memory;
using Xunit;

namespace Mz1500.Core.Tests;

public class CmosRamBoardTests
{
    [Fact]
    public void WriteAndRead_Uses15BitCounterAndWrapsAt32Kb()
    {
        var board = new CmosRamBoard();

        // Set address to 0x7FFE via F8h (high) and F9h (low)
        board.WritePort(0xF8, 0xFF); // upper bit masked to 7 bits -> 0x7F
        board.WritePort(0xF9, 0xFE);
        Assert.Equal(0x7FFE, board.AddressCounter);

        board.WritePort(0xFA, 0x11);
        board.WritePort(0xFA, 0x22);
        Assert.Equal(0x0000, board.AddressCounter); // wrapped from 0x7FFF -> 0x0000
        board.WritePort(0xFA, 0x33);

        // Reading F8h resets address counter to 0 and returns 0x00
        Assert.Equal(0x00, board.ReadPort(0xF8));
        Assert.Equal(0x0000, board.AddressCounter);
        Assert.Equal(0x33, board.ReadPort(0xF9));

        board.WritePort(0xF8, 0x7F);
        board.WritePort(0xF9, 0xFE);
        Assert.Equal(0x11, board.ReadPort(0xF9));
        Assert.Equal(0x22, board.ReadPort(0xF9));
        Assert.Equal(0x33, board.ReadPort(0xF9));
    }

    [Fact]
    public void DisabledBoard_ReturnsOpenBusAndDoesNotHandlePorts()
    {
        var board = new CmosRamBoard { Enabled = false };

        Assert.False(board.HandlesPort(0xF8));
        Assert.False(board.HandlesPort(0xF9));
        Assert.False(board.HandlesPort(0xFA));
        Assert.Equal(0xFF, board.ReadPort(0xF8));
        board.WritePort(0xF8, 0x00);
        board.WritePort(0xF9, 0x05);
        board.WritePort(0xFA, 0xAB);
        Assert.Equal(CmosRamBoard.EmptyFill, board.Memory[5]);
    }

    [Fact]
    public void NewAndClearedBoard_IsFilledWithFF()
    {
        var board = new CmosRamBoard();
        Assert.All(board.Memory, b => Assert.Equal(CmosRamBoard.EmptyFill, b));

        board.WritePort(0xFA, 0x12);
        board.Clear();
        Assert.Equal(0, board.AddressCounter);
        Assert.All(board.Memory, b => Assert.Equal(CmosRamBoard.EmptyFill, b));
    }

    [Fact]
    public void MachineReset_PreservesMemoryAndResetsAddressCounter()
    {
        var machine = new Mz1500Machine { CmosRamEnabled = true };
        machine.Reset();

        // Write 0x5A to CMOS offset 0x0010 via Z80 I/O instructions at 0x1200
        // LD A,0x00; OUT (0xF8),A; LD A,0x10; OUT (0xF9),A; LD A,0x5A; OUT (0xFA),A
        byte[] prog =
        [
            0x3E, 0x00, 0xD3, 0xF8,
            0x3E, 0x10, 0xD3, 0xF9,
            0x3E, 0x5A, 0xD3, 0xFA,
        ];
        prog.CopyTo(machine.Memory.Ram, 0x1200);
        machine.Cpu.Registers.PC = 0x1200;
        for (var i = 0; i < 6; i++)
        {
            machine.Cpu.ExecuteNextInstruction();
        }

        Assert.Equal(0x0011, machine.CmosRam.AddressCounter);
        Assert.Equal(0x5A, machine.CmosRam.Memory[0x10]);

        machine.Reset();
        Assert.Equal(0x0000, machine.CmosRam.AddressCounter);
        Assert.Equal(0x5A, machine.CmosRam.Memory[0x10]);

        // Read back via Z80 IN A,(0xF9) after seeking to 0x0010
        byte[] readProg =
        [
            0x3E, 0x00, 0xD3, 0xF8,
            0x3E, 0x10, 0xD3, 0xF9,
            0xDB, 0xF9,
        ];
        readProg.CopyTo(machine.Memory.Ram, 0x1200);
        machine.Cpu.Registers.PC = 0x1200;
        for (var i = 0; i < 5; i++)
        {
            machine.Cpu.ExecuteNextInstruction();
        }

        Assert.Equal(0x5A, machine.Cpu.Registers.A);
    }
}
