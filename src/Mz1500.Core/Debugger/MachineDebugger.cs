using System.Globalization;

namespace Mz1500.Core.Debugger;

[Flags]
public enum MemoryWatchMode
{
    None = 0,
    Read = 1,
    Write = 2,
    ReadWrite = Read | Write,
}

public enum SoundLogChip
{
    Dcsg1,
    Dcsg2,
    Ym2151,
}

public sealed record SoundWriteLogEntry(
    long Frame,
    int Scanline,
    ushort Pc,
    SoundLogChip Chip,
    byte RegisterOrPort,
    byte Value,
    string Summary);

/// <summary>
/// Runtime debugger attached to <see cref="Machine.Mz1500Machine"/>: manages execution breakpoints,
/// memory read/write watchpoints, symbol tables, and sound chip register write logging.
/// </summary>
public sealed class MachineDebugger
{
    public const int MaxSoundLogEntries = 512;

    private readonly HashSet<ushort> breakpoints = [];
    private readonly Dictionary<ushort, MemoryWatchMode> watchpoints = [];
    private readonly Dictionary<ushort, string> symbols = [];
    private readonly Queue<SoundWriteLogEntry> soundLogs = new(MaxSoundLogEntries);

    private ushort? stepOverTarget;
    private ushort? suppressBreakpointOnceAddress;
    private ushort currentInstructionPc;
    private int currentInstructionLength = 1;
    private byte lastDcsg1Latch;
    private byte lastDcsg2Latch;

    public bool DidBreak { get; private set; }
    public string? BreakReason { get; private set; }
    public bool SoundTraceEnabled { get; set; }
    public SoundLogChip? SoundBreakChip { get; set; }
    public byte? SoundBreakRegister { get; set; }
    public bool StepOverActive => stepOverTarget.HasValue;

    public bool HasActiveCpuHooks =>
        breakpoints.Count > 0 || stepOverTarget.HasValue;

    public bool HasActiveMemoryHooks => watchpoints.Count > 0;

    public IReadOnlyCollection<ushort> Breakpoints => breakpoints;
    public IReadOnlyDictionary<ushort, MemoryWatchMode> Watchpoints => watchpoints;
    public IReadOnlyDictionary<ushort, string> Symbols => symbols;

    public event Action? StateChanged;

    public void AddBreakpoint(ushort address)
    {
        if (breakpoints.Add(address))
        {
            StateChanged?.Invoke();
        }
    }

    public bool RemoveBreakpoint(ushort address)
    {
        var removed = breakpoints.Remove(address);
        if (removed) StateChanged?.Invoke();
        return removed;
    }

    public bool ToggleBreakpoint(ushort address)
    {
        var added = !breakpoints.Remove(address);
        if (added) breakpoints.Add(address);
        StateChanged?.Invoke();
        return added;
    }

    public void ClearBreakpoints()
    {
        if (breakpoints.Count > 0)
        {
            breakpoints.Clear();
            StateChanged?.Invoke();
        }
    }

    public void SetWatchpoint(ushort address, MemoryWatchMode mode)
    {
        if (mode == MemoryWatchMode.None)
        {
            if (watchpoints.Remove(address)) StateChanged?.Invoke();
            return;
        }

        watchpoints[address] = mode;
        StateChanged?.Invoke();
    }

    public void ClearWatchpoints()
    {
        if (watchpoints.Count > 0)
        {
            watchpoints.Clear();
            StateChanged?.Invoke();
        }
    }

    public void ArmStepOver(ushort returnAddress) => stepOverTarget = returnAddress;

    public void CancelStepOver() => stepOverTarget = null;

    public void PrepareResume(ushort currentPc)
    {
        DidBreak = false;
        BreakReason = null;
        if (breakpoints.Contains(currentPc))
        {
            suppressBreakpointOnceAddress = currentPc;
        }
    }

    public void ClearBreakState()
    {
        DidBreak = false;
        BreakReason = null;
        stepOverTarget = null;
    }

    public bool ShouldBreakBeforeInstruction(ushort pc, int instructionLength = 1)
    {
        currentInstructionPc = pc;
        currentInstructionLength = Math.Max(1, instructionLength);

        if (suppressBreakpointOnceAddress == pc)
        {
            suppressBreakpointOnceAddress = null;
            return false;
        }

        suppressBreakpointOnceAddress = null;

        if (stepOverTarget == pc)
        {
            stepOverTarget = null;
            DidBreak = true;
            BreakReason = $"Step Over at {pc:X4}h";
            return true;
        }

        if (breakpoints.Contains(pc))
        {
            stepOverTarget = null;
            DidBreak = true;
            BreakReason = TryGetSymbol(pc, out var sym)
                ? $"Breakpoint at {pc:X4}h ({sym})"
                : $"Breakpoint at {pc:X4}h";
            return true;
        }

        return false;
    }

    public void OnMemoryAccess(int address, bool isWrite, byte value = 0)
    {
        var addr16 = (ushort)(address & 0xFFFF);
        if (!watchpoints.TryGetValue(addr16, out var mode))
        {
            return;
        }

        if (isWrite && (mode & MemoryWatchMode.Write) != 0)
        {
            DidBreak = true;
            stepOverTarget = null;
            BreakReason = $"Write Watch {addr16:X4}h <= {value:X2}h (PC={currentInstructionPc:X4}h)";
            return;
        }

        if (!isWrite && (mode & MemoryWatchMode.Read) != 0)
        {
            // Ignore opcode/immediate fetch bytes belonging to the currently executing instruction.
            if (addr16 >= currentInstructionPc && addr16 < currentInstructionPc + currentInstructionLength)
            {
                return;
            }

            DidBreak = true;
            stepOverTarget = null;
            BreakReason = $"Read Watch {addr16:X4}h (PC={currentInstructionPc:X4}h)";
        }
    }

    public void RecordDcsgWrite(long frame, int scanline, ushort pc, int port, byte value)
    {
        var isLeft = port is 0xE9 or 0xF2;
        var isRight = port is 0xE9 or 0xF3;
        if (!isLeft && !isRight) return;

        if (isLeft) RecordSingleDcsgWrite(frame, scanline, pc, SoundLogChip.Dcsg1, port, value, ref lastDcsg1Latch);
        if (isRight) RecordSingleDcsgWrite(frame, scanline, pc, SoundLogChip.Dcsg2, port, value, ref lastDcsg2Latch);
    }

    private void RecordSingleDcsgWrite(
        long frame,
        int scanline,
        ushort pc,
        SoundLogChip chip,
        int port,
        byte value,
        ref byte latch)
    {
        var summary = DescribeDcsgWrite(value, ref latch);
        var activeReg = (byte)(latch & 7);

        if (SoundBreakChip == chip && SoundBreakRegister == activeReg)
        {
            DidBreak = true;
            BreakReason = $"Sound Watch {chip} Reg {activeReg:X2}h <= {value:X2}h";
        }

        if (!SoundTraceEnabled) return;
        EnqueueSoundLog(new SoundWriteLogEntry(frame, scanline, pc, chip, (byte)port, value, summary));
    }

    public void RecordYm2151Write(long frame, int scanline, ushort pc, byte register, byte value)
    {
        if (SoundBreakChip == SoundLogChip.Ym2151 && SoundBreakRegister == register)
        {
            DidBreak = true;
            BreakReason = $"Sound Watch OPM Reg {register:X2}h <= {value:X2}h";
        }

        if (!SoundTraceEnabled) return;
        EnqueueSoundLog(new SoundWriteLogEntry(
            frame,
            scanline,
            pc,
            SoundLogChip.Ym2151,
            register,
            value,
            DescribeYm2151Write(register, value)));
    }

    private void EnqueueSoundLog(SoundWriteLogEntry entry)
    {
        if (soundLogs.Count >= MaxSoundLogEntries)
        {
            soundLogs.Dequeue();
        }

        soundLogs.Enqueue(entry);
    }

    public IReadOnlyList<SoundWriteLogEntry> SnapshotSoundLogs() => [.. soundLogs];

    public void ClearSoundLogs() => soundLogs.Clear();

    public void ResetRuntimeTrackers()
    {
        lastDcsg1Latch = 0;
        lastDcsg2Latch = 0;
        stepOverTarget = null;
        suppressBreakpointOnceAddress = null;
        DidBreak = false;
        BreakReason = null;
    }

    public bool TryGetSymbol(ushort address, out string name) => symbols.TryGetValue(address, out name!);

    public int LoadSymbolsFromText(string text)
    {
        symbols.Clear();
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var commentIdx = line.IndexOf(';');
            if (commentIdx >= 0) line = line[..commentIdx];
            line = line.Trim();
            if (line.Length == 0) continue;

            // Format 1: "1234 LABEL" or "$1234 LABEL"
            var tokens = line.Split([' ', '\t', '=', ':'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) continue;

            if (TryParseHexAddress(tokens[0], out var addrFirst))
            {
                symbols[addrFirst] = tokens[1];
                continue;
            }

            // Format 2: "LABEL EQU $1234" or "LABEL = $1234"
            for (var i = 1; i < tokens.Length; i++)
            {
                if (!string.Equals(tokens[i], "EQU", StringComparison.OrdinalIgnoreCase)
                    && TryParseHexAddress(tokens[i], out var addrLater))
                {
                    symbols[addrLater] = tokens[0];
                    break;
                }
            }
        }

        return symbols.Count;
    }

    public static bool TryParseHexAddress(string raw, out ushort address)
    {
        address = 0;
        var span = raw.Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            span = span[2..];
        }
        else if (span.StartsWith("$", StringComparison.Ordinal))
        {
            span = span[1..];
        }
        else if (span.EndsWith("h", StringComparison.OrdinalIgnoreCase))
        {
            span = span[..^1];
        }

        return span.Length is > 0 and <= 4
            && ushort.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
    }

    private static string DescribeDcsgWrite(byte value, ref byte latch)
    {
        if ((value & 0x80) != 0)
        {
            latch = (byte)((value >> 4) & 7);
            var ch = latch >> 1;
            if ((latch & 1) != 0)
            {
                var att = value & 0x0F;
                return att == 15 ? $"Ch{ch} Mute (Vol=15)" : $"Ch{ch} Vol={15 - att}/15";
            }

            if (latch == 6)
            {
                var mode = (value & 4) != 0 ? "White" : "Periodic";
                var rate = (value & 3) switch { 0 => "512", 1 => "1024", 2 => "2048", _ => "Ch2" };
                return $"Noise {mode} Rate={rate}";
            }

            return $"Tone{ch} Low={value & 0x0F:X1}h";
        }

        var dCh = (latch & 7) >> 1;
        return latch == 6
            ? $"Noise Data={value:X2}h"
            : $"Tone{dCh} High={value & 0x3F:X2}h";
    }

    private static string DescribeYm2151Write(byte reg, byte val) => reg switch
    {
        0x08 => $"KeyOn Ch={val & 7} Slots={(val >> 3) & 0x0F:X1}h",
        0x0F => $"Noise {(val & 0x80) != 0} Freq={val & 0x1F}",
        0x10 => $"TimerA High={val:X2}h",
        0x11 => $"TimerA Low={val & 3}",
        0x12 => $"TimerB={val:X2}h",
        0x14 => $"TimerCtrl={val:X2}h",
        0x18 => $"LFO Freq={val:X2}h",
        0x1B => $"CT={(val >> 6) & 3} Wave={val & 3}",
        >= 0x20 and <= 0x27 => $"Ch{reg - 0x20} LR={(val >> 6) & 3} FB={(val >> 3) & 7} ALG={val & 7}",
        >= 0x28 and <= 0x2F => $"Ch{reg - 0x28} KC={val:X2}h",
        >= 0x30 and <= 0x37 => $"Ch{reg - 0x30} KF={val >> 2}",
        >= 0x60 and <= 0x7F => $"Ch{reg & 7} Op{(reg - 0x60) >> 3} TL={val & 0x7F}",
        >= 0x80 and <= 0x9F => $"Ch{reg & 7} Op{(reg - 0x80) >> 3} KS={val >> 6} AR={val & 0x1F}",
        >= 0xE0 and <= 0xFF => $"Ch{reg & 7} Op{(reg - 0xE0) >> 3} D1L={val >> 4} RR={val & 0x0F}",
        _ => $"Reg {reg:X2}h = {val:X2}h",
    };
}
