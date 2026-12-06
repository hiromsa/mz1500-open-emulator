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
    private static readonly Action<Z80Processor, ulong> SetTStatesElapsedSinceReset = CompilePropertySetter<ulong>(nameof(Z80Processor.TStatesElapsedSinceReset));
    private static readonly Action<Z80Processor, ulong> SetTStatesElapsedSinceStart = CompilePropertySetter<ulong>(nameof(Z80Processor.TStatesElapsedSinceStart));
    private static readonly Action<Z80Processor, bool> SetIsHalted = CompilePropertySetter<bool>(nameof(Z80Processor.IsHalted));
    private static readonly Action<Z80Processor, StopReason> SetStopReason = CompilePropertySetter<StopReason>(nameof(Z80Processor.StopReason));
    private static readonly Action<Z80Processor, ProcessorState> SetProcessorState = CompilePropertySetter<ProcessorState>(nameof(Z80Processor.State));
    private static readonly Action<Z80Processor, short> SetStartOfStack = CompilePropertySetter<short>(nameof(Z80Processor.StartOfStack));
    private static readonly Func<Z80Processor, bool> GetNmiInterruptPending = CompilePropertyGetter<bool>("NmiInterruptPending");
    private static readonly Action<Z80Processor, bool> SetNmiInterruptPending = CompilePropertySetter<bool>("NmiInterruptPending");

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

    /// <summary>Current Z80 interrupt mode (0, 1, or 2).</summary>
    public int InterruptMode => processor.InterruptMode;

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

    private static Func<Z80Processor, T> CompilePropertyGetter<T>(string propertyName)
    {
        var property = typeof(Z80Processor).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{propertyName} property not found on Z80Processor.");
        var getter = property.GetGetMethod(nonPublic: true)
            ?? throw new InvalidOperationException($"{propertyName} has no getter.");

        var instance = Expression.Parameter(typeof(Z80Processor), "processor");
        var call = Expression.Call(Expression.Convert(instance, property.DeclaringType!), getter);
        return Expression.Lambda<Func<Z80Processor, T>>(call, instance).Compile();
    }

    private static Action<Z80Processor, T> CompilePropertySetter<T>(string propertyName)
    {
        var property = typeof(Z80Processor).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{propertyName} property not found on Z80Processor.");
        var setter = property.GetSetMethod(nonPublic: true)
            ?? throw new InvalidOperationException($"{propertyName} has no setter.");

        var instance = Expression.Parameter(typeof(Z80Processor), "processor");
        var value = Expression.Parameter(typeof(T), "value");
        var call = Expression.Call(Expression.Convert(instance, property.DeclaringType!), setter, value);
        return Expression.Lambda<Action<Z80Processor, T>>(call, instance, value).Compile();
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

    /// <summary>Optional debug predicate returning true to break execution right before the instruction at PC runs.</summary>
    public Func<ushort, bool>? BreakBeforeInstruction { get; set; }

    /// <summary>
    /// Executes instructions until the T state counter reaches or exceeds the target.
    /// Execution can overshoot the target by at most one instruction.
    /// </summary>
    public void RunUntilTState(long targetTStates)
    {
        var hook = BeforeInstruction;
        var breakCheck = BreakBeforeInstruction;
        if (hook is not null || breakCheck is not null)
        {
            while (TStatesElapsed < targetTStates)
            {
                var pc = Registers.PC;
                if (breakCheck?.Invoke(pc) == true)
                {
                    return;
                }

                hook?.Invoke(pc);
                ExecuteNextInstruction();
            }
            return;
        }

        while (TStatesElapsed < targetTStates)
        {
            ExecuteNextInstruction();
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(processor.TStatesElapsedSinceStart);
        writer.Write(processor.TStatesElapsedSinceReset);
        writer.Write((int)processor.StopReason);
        writer.Write((int)processor.State);
        writer.Write(processor.IsHalted);
        writer.Write(processor.InterruptMode);
        writer.Write(processor.StartOfStack);
        writer.Write(GetNmiInterruptPending(processor));

        var r = processor.Registers;
        writer.Write(r.AF);
        writer.Write(r.BC);
        writer.Write(r.DE);
        writer.Write(r.HL);
        writer.Write(r.Alternate.AF);
        writer.Write(r.Alternate.BC);
        writer.Write(r.Alternate.DE);
        writer.Write(r.Alternate.HL);
        writer.Write(r.IX);
        writer.Write(r.IY);
        writer.Write(r.PC);
        writer.Write(r.SP);
        writer.Write(r.I);
        writer.Write(r.R);
        writer.Write((byte)r.IFF1);
        writer.Write((byte)r.IFF2);
    }

    internal void LoadState(BinaryReader reader)
    {
        SetTStatesElapsedSinceStart(processor, reader.ReadUInt64());
        SetTStatesElapsedSinceReset(processor, reader.ReadUInt64());
        SetStopReason(processor, (StopReason)reader.ReadInt32());
        SetProcessorState(processor, (ProcessorState)reader.ReadInt32());
        SetIsHalted(processor, reader.ReadBoolean());
        processor.InterruptMode = reader.ReadByte();
        SetStartOfStack(processor, reader.ReadInt16());
        SetNmiInterruptPending(processor, reader.ReadBoolean());

        var r = processor.Registers;
        r.AF = reader.ReadInt16();
        r.BC = reader.ReadInt16();
        r.DE = reader.ReadInt16();
        r.HL = reader.ReadInt16();
        r.Alternate.AF = reader.ReadInt16();
        r.Alternate.BC = reader.ReadInt16();
        r.Alternate.DE = reader.ReadInt16();
        r.Alternate.HL = reader.ReadInt16();
        r.IX = reader.ReadInt16();
        r.IY = reader.ReadInt16();
        r.PC = reader.ReadUInt16();
        r.SP = reader.ReadInt16();
        r.I = reader.ReadByte();
        r.R = reader.ReadByte();
        r.IFF1 = reader.ReadByte();
        r.IFF2 = reader.ReadByte();
    }
}
