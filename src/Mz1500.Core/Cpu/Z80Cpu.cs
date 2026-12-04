using System.Linq.Expressions;
using System.Reflection;
using Konamiman.Z80dotNet;

namespace Mz1500.Core.Cpu;

/// <summary>
/// Thin wrapper around the Z80dotNet processor. The machine drives the CPU
/// one instruction at a time and tracks the elapsed T states per scanline/frame.
/// </summary>
public sealed class Z80Cpu
{
    private readonly Z80Processor processor = new();

    // Z80dotNet exposes the T state counters read only; the video memory bus
    // arbitration needs to fast-forward them (CPU stalls while the CRTC reads
    // the VRAM). The setter exists but is non public, so it is accessed with
    // a compiled expression (the NuGet package version is pinned to 1.1.0;
    // the machine wait tests fail immediately if this ever breaks).
    // The "since reset" counter is the accumulator; writing the "since start"
    // counter only moves the start reference without shifting the timeline.
    private static readonly Action<Z80Processor, ulong> SetTStatesElapsedSinceReset = CompileTStatesSetter();

    public Z80Cpu(IMemory memoryBus, IMemory portBus)
    {
        processor.Memory = memoryBus;
        processor.PortsSpace = portBus;
        processor.AutoStopOnDiPlusHalt = false;
        processor.AutoStopOnRetWithStackEmpty = false;
    }

    /// <summary>CPU registers (PC, SP, AF...).</summary>
    public IZ80Registers Registers => processor.Registers;

    /// <summary>T states elapsed since the last CPU reset.</summary>
    public long TStatesElapsed => (long)processor.TStatesElapsedSinceReset;

    /// <summary>True when the CPU executed a HALT instruction.</summary>
    public bool IsHalted => processor.IsHalted;

    /// <summary>
    /// Adds wait state clocks to the T state counters, used to emulate the
    /// video memory bus arbitration: the stalled cycles belong to the machine
    /// timeline but execute no instructions.
    /// </summary>
    public void AddTStates(long tStates)
    {
        if (tStates > 0)
        {
            SetTStatesElapsedSinceReset(processor, processor.TStatesElapsedSinceReset + (ulong)tStates);
        }
    }

    private static Action<Z80Processor, ulong> CompileTStatesSetter()
    {
        var property = typeof(Z80Processor).GetProperty(nameof(Z80Processor.TStatesElapsedSinceReset))
            ?? throw new InvalidOperationException("TStatesElapsedSinceReset property not found on Z80Processor.");
        var setter = property.GetSetMethod(nonPublic: true)
            ?? throw new InvalidOperationException("TStatesElapsedSinceStart has no setter.");

        var instance = Expression.Parameter(typeof(Z80Processor), "processor");
        var value = Expression.Parameter(typeof(ulong), "value");
        var call = Expression.Call(Expression.Convert(instance, property.DeclaringType!), setter, value);
        return Expression.Lambda<Action<Z80Processor, ulong>>(call, instance, value).Compile();
    }

    /// <summary>Resets the CPU (PC = 0, interrupts disabled, T state counter zeroed).</summary>
    public void Reset() => processor.Reset();

    /// <summary>Registers an interrupt source polled by the CPU (IM2 vector on acknowledge).</summary>
    public void RegisterInterruptSource(IZ80InterruptSource source) => processor.RegisterInterruptSource(source);

    /// <summary>Executes a single instruction at the current PC.</summary>
    /// <returns>The number of T states the instruction consumed.</returns>
    public int ExecuteNextInstruction() => processor.ExecuteNextInstruction();

    /// <summary>Optional hook called before each instruction in <see cref="RunUntilTState"/> with the current PC.</summary>
    public Action<ushort>? BeforeInstruction { get; set; }

    /// <summary>
    /// Executes instructions until the T state counter reaches or exceeds the target.
    /// Execution can overshoot the target by at most one instruction.
    /// </summary>
    public void RunUntilTState(long targetTStates)
    {
        if (BeforeInstruction is { } hook)
        {
            while (TStatesElapsed < targetTStates)
            {
                hook(Registers.PC);
                ExecuteNextInstruction();
            }
            return;
        }

        while (TStatesElapsed < targetTStates)
        {
            ExecuteNextInstruction();
        }
    }
}
