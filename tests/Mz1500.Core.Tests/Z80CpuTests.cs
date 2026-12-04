using Mz1500.Core.Cpu;
using Mz1500.Core.Io;
using Mz1500.Core.Memory;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the Z80 CPU wrapper (execution and T state accounting).
/// </summary>
public class Z80CpuTests
{
    private static (Z80Cpu Cpu, Mz1500Memory Memory) CreateCpu()
    {
        var memory = new Mz1500Memory();
        memory.Reset();
        memory.WriteControlPort(0xE0, 0); // all RAM
        memory.WriteControlPort(0xE1, 0);
        var cpu = new Z80Cpu(new Z80MemoryBus(memory), new IoPortBus());
        cpu.Reset();
        return (cpu, memory);
    }

    [Fact]
    public void Reset_StartsAtAddressZeroWithNoElapsedTime()
    {
        var (cpu, _) = CreateCpu();

        Assert.Equal(0u, cpu.Registers.PC);
        Assert.Equal(0, cpu.TStatesElapsed);
    }

    [Fact]
    public void ExecuteNextInstruction_UpdatesRegistersAndTStates()
    {
        var (cpu, memory) = CreateCpu();

        // Program: LD A, 07h (7 T states); ADD A, 04h (7 T states); INC A (4 T states).
        memory.Ram.AsSpan(0, 5).Clear();
        memory.Ram[0] = 0x3E;
        memory.Ram[1] = 0x07;
        memory.Ram[2] = 0xC6;
        memory.Ram[3] = 0x04;
        memory.Ram[4] = 0x3C;

        cpu.ExecuteNextInstruction();
        Assert.Equal(0x07, cpu.Registers.A);
        Assert.Equal(7, cpu.TStatesElapsed);

        cpu.ExecuteNextInstruction();
        Assert.Equal(0x0B, cpu.Registers.A);

        cpu.ExecuteNextInstruction();
        Assert.Equal(0x0C, cpu.Registers.A);
        Assert.Equal(18, cpu.TStatesElapsed);
    }

    [Fact]
    public void RunUntilTState_StopsNearTarget()
    {
        var (cpu, _) = CreateCpu();

        cpu.RunUntilTState(1000);

        // RAM is filled with NOP (4 T states): execution may overshoot by one instruction.
        Assert.InRange(cpu.TStatesElapsed, 1000, 1003);
    }
}

