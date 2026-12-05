using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Mz1500.Core.Machine;

namespace Mz1500.Core.State;

/// <summary>
/// Maintains a rolling timeline of machine snapshots encoded as symmetric sparse XOR deltas
/// so the player can rewind and step forward across recent gameplay (up to 60 seconds by default)
/// with minimal CPU and memory overhead.
/// </summary>
public sealed class RewindHistory
{
    private sealed class HistoryEntry(byte[] sparseXorDelta, MachineMediaSet media, long frameCount)
    {
        public byte[] SparseXorDelta { get; set; } = sparseXorDelta;
        public MachineMediaSet Media { get; } = media;
        public long FrameCount { get; } = frameCount;
    }

    private readonly List<HistoryEntry> entries = [];
    private byte[]? cursorCoreBytes;
    private byte[]? scratchCoreBytes;
    private int cursor = -1;
    private int framesSinceLastCapture;
    private int intervalFrames = 5;
    private int maxDurationSeconds = 60;
    private bool enabled = true;

    /// <summary>Whether automatic snapshot recording per frame is enabled.</summary>
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value)
            {
                return;
            }

            enabled = value;
            if (!enabled)
            {
                Clear();
            }
        }
    }

    /// <summary>Number of executed emulation frames between automatic rewind snapshots (1..30).</summary>
    public int IntervalFrames
    {
        get => intervalFrames;
        set
        {
            intervalFrames = Math.Clamp(value, 1, 30);
            TrimToLimit();
        }
    }

    /// <summary>Maximum retained rewind window in seconds (5..300).</summary>
    public int MaxDurationSeconds
    {
        get => maxDurationSeconds;
        set
        {
            maxDurationSeconds = Math.Clamp(value, 5, 300);
            TrimToLimit();
        }
    }

    /// <summary>Maximum number of stored snapshots for the current interval and duration.</summary>
    public int MaxEntries => Math.Max(2, (int)Math.Ceiling(maxDurationSeconds * HardwareConstants.FramesPerSecond / intervalFrames) + 1);

    /// <summary>Total number of snapshots currently stored in the history.</summary>
    public int Count => entries.Count;

    /// <summary>Zero-based index of the current cursor position within <see cref="Count"/> (-1 when empty).</summary>
    public int CurrentIndex => cursor;

    /// <summary>True when at least one older snapshot is available to rewind to.</summary>
    public bool CanStepBackward => cursor > 0;

    /// <summary>True when at least one newer snapshot (after rewinding) is available to step forward to.</summary>
    public bool CanStepForward => cursor >= 0 && cursor < entries.Count - 1;

    /// <summary>Current frame count at the cursor position, or 0 when empty.</summary>
    public long CurrentFrameCount => cursor >= 0 ? entries[cursor].FrameCount : 0;

    /// <summary>Newest frame count in the history, or 0 when empty.</summary>
    public long LatestFrameCount => entries.Count > 0 ? entries[^1].FrameCount : 0;

    /// <summary>Estimated total memory occupied by stored delta buffers in bytes.</summary>
    public long EstimatedMemoryBytes
    {
        get
        {
            long total = (cursorCoreBytes?.Length ?? 0) + (scratchCoreBytes?.Length ?? 0);
            foreach (var entry in entries)
            {
                total += entry.SparseXorDelta.Length;
            }

            return total;
        }
    }

    /// <summary>Discards all recorded history snapshots.</summary>
    public void Clear()
    {
        entries.Clear();
        cursor = -1;
        framesSinceLastCapture = 0;
        cursorCoreBytes = null;
        scratchCoreBytes = null;
    }

    /// <summary>Clears existing history and records the machine's current state as the new origin.</summary>
    public void ResetToCurrent(Mz1500Machine machine)
    {
        Clear();
        if (enabled)
        {
            CaptureSnapshot(machine);
        }
    }

    /// <summary>
    /// Called after each executed frame on the emulation thread.
    /// Truncates any discarded forward branch if execution resumed from an earlier point,
    /// and captures a new snapshot when the frame interval elapses.
    /// </summary>
    public void OnFrameExecuted(Mz1500Machine machine)
    {
        if (!enabled)
        {
            return;
        }

        // Resuming normal execution after a rewind discards the now-obsolete future branch.
        if (cursor >= 0 && cursor < entries.Count - 1)
        {
            entries.RemoveRange(cursor + 1, entries.Count - (cursor + 1));
            framesSinceLastCapture = 0;
        }

        if (entries.Count == 0)
        {
            CaptureSnapshot(machine);
            framesSinceLastCapture = 0;
            return;
        }

        framesSinceLastCapture++;
        if (framesSinceLastCapture >= intervalFrames)
        {
            CaptureSnapshot(machine);
            framesSinceLastCapture = 0;
        }
    }

    /// <summary>
    /// Captures the exact current frame into history if frames have elapsed since the last
    /// automatic checkpoint, ensuring the user can step back forward to the exact moment
    /// they began rewinding.
    /// </summary>
    public void CaptureBeforeRewind(Mz1500Machine machine)
    {
        if (!enabled)
        {
            return;
        }

        if (entries.Count == 0 || (cursor == entries.Count - 1 && entries[cursor].FrameCount != machine.FrameCount))
        {
            CaptureSnapshot(machine);
            framesSinceLastCapture = 0;
        }
    }

    /// <summary>Rewinds the machine to the previous snapshot in history.</summary>
    public bool StepBackward(Mz1500Machine machine)
    {
        if (!CanStepBackward || cursorCoreBytes is null)
        {
            return false;
        }

        ApplySparseXor(cursorCoreBytes, entries[cursor].SparseXorDelta);
        cursor--;
        RestoreMachineAtCursor(machine);
        return true;
    }

    /// <summary>Advances the machine to the next snapshot in history (undoing an over-rewind).</summary>
    public bool StepForward(Mz1500Machine machine)
    {
        if (!CanStepForward || cursorCoreBytes is null)
        {
            return false;
        }

        cursor++;
        ApplySparseXor(cursorCoreBytes, entries[cursor].SparseXorDelta);
        RestoreMachineAtCursor(machine);
        return true;
    }

    private void RestoreMachineAtCursor(Mz1500Machine machine)
    {
        machine.RestoreMediaSnapshots(entries[cursor].Media);
        MachineStateSerializer.RestoreCoreBytes(machine, cursorCoreBytes!);
        framesSinceLastCapture = 0;
    }

    private void CaptureSnapshot(Mz1500Machine machine)
    {
        var previousMedia = cursor >= 0 ? entries[cursor].Media : null;
        var media = machine.CaptureMediaSnapshots(previousMedia);

        if (cursorCoreBytes is null || entries.Count == 0)
        {
            cursorCoreBytes = MachineStateSerializer.CaptureCoreBytes(machine);
            entries.Clear();
            entries.Add(new HistoryEntry([], media, machine.FrameCount));
            cursor = 0;
            return;
        }

        if (scratchCoreBytes is null || scratchCoreBytes.Length != cursorCoreBytes.Length)
        {
            scratchCoreBytes = new byte[cursorCoreBytes.Length];
        }

        var captured = MachineStateSerializer.CaptureCoreBytes(machine, scratchCoreBytes);
        if (!ReferenceEquals(captured, scratchCoreBytes) || captured.Length != cursorCoreBytes.Length)
        {
            // Fallback if layout size ever differed unexpectedly
            cursorCoreBytes = captured;
            entries.Clear();
            entries.Add(new HistoryEntry([], media, machine.FrameCount));
            cursor = 0;
            return;
        }

        var delta = ComputeSparseXor(cursorCoreBytes, scratchCoreBytes);
        Buffer.BlockCopy(scratchCoreBytes, 0, cursorCoreBytes, 0, cursorCoreBytes.Length);

        entries.Add(new HistoryEntry(delta, media, machine.FrameCount));
        cursor = entries.Count - 1;
        TrimToLimit();
    }

    private void TrimToLimit()
    {
        var limit = MaxEntries;
        if (entries.Count <= limit)
        {
            return;
        }

        var removeCount = entries.Count - limit;
        if (cursor >= 0 && cursor < removeCount)
        {
            // Keep the active cursor reachable if limit was shrunk while rewound
            removeCount = cursor;
        }

        if (removeCount <= 0)
        {
            return;
        }

        entries.RemoveRange(0, removeCount);
        cursor -= removeCount;
        if (entries.Count > 0)
        {
            entries[0].SparseXorDelta = [];
        }
    }

    /// <summary>
    /// Computes a symmetric sparse XOR delta between two equal-length buffers.
    /// Encodes changed spans as [int32 offset][int32 length][length bytes of a^b].
    /// </summary>
    internal static byte[] ComputeSparseXor(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current)
    {
        var length = previous.Length;
        using var stream = new MemoryStream(4096);
        Span<byte> intBuf = stackalloc byte[4];

        var prevUlong = MemoryMarshal.Cast<byte, ulong>(previous[..(length & ~7)]);
        var currUlong = MemoryMarshal.Cast<byte, ulong>(current[..(length & ~7)]);
        var qwordCount = prevUlong.Length;

        var i = 0;
        while (i < qwordCount)
        {
            if (prevUlong[i] == currUlong[i])
            {
                i++;
                continue;
            }

            var startByte = i * 8;
            var lastNonZeroQword = i;
            var zeroRun = 0;
            i++;
            while (i < qwordCount)
            {
                if (prevUlong[i] == currUlong[i])
                {
                    zeroRun++;
                    // Merge gaps of 1 qword (8 bytes) because a new chunk header itself costs 8 bytes.
                    if (zeroRun >= 2)
                    {
                        i++;
                        break;
                    }
                }
                else
                {
                    lastNonZeroQword = i;
                    zeroRun = 0;
                }

                i++;
            }

            var endByte = (lastNonZeroQword + 1) * 8;
            WriteXorChunk(stream, intBuf, previous, current, startByte, endByte - startByte);
        }

        // Handle any trailing 0..7 bytes beyond the ulong-aligned prefix
        var tailStart = qwordCount * 8;
        if (tailStart < length)
        {
            var changed = false;
            for (var k = tailStart; k < length; k++)
            {
                if (previous[k] != current[k])
                {
                    changed = true;
                    break;
                }
            }

            if (changed)
            {
                WriteXorChunk(stream, intBuf, previous, current, tailStart, length - tailStart);
            }
        }

        return stream.ToArray();
    }

    private static void WriteXorChunk(
        MemoryStream stream,
        Span<byte> intBuf,
        ReadOnlySpan<byte> previous,
        ReadOnlySpan<byte> current,
        int offset,
        int chunkLength)
    {
        BinaryPrimitives.WriteInt32LittleEndian(intBuf, offset);
        stream.Write(intBuf);
        BinaryPrimitives.WriteInt32LittleEndian(intBuf, chunkLength);
        stream.Write(intBuf);

        for (var j = 0; j < chunkLength; j++)
        {
            stream.WriteByte((byte)(previous[offset + j] ^ current[offset + j]));
        }
    }

    /// <summary>
    /// Applies a sparse XOR delta in place. Because XOR is its own inverse,
    /// the exact same operation steps both backward and forward.
    /// </summary>
    internal static void ApplySparseXor(Span<byte> buffer, ReadOnlySpan<byte> sparseDelta)
    {
        var pos = 0;
        while (pos + 8 <= sparseDelta.Length)
        {
            var offset = BinaryPrimitives.ReadInt32LittleEndian(sparseDelta.Slice(pos, 4));
            var chunkLength = BinaryPrimitives.ReadInt32LittleEndian(sparseDelta.Slice(pos + 4, 4));
            pos += 8;

            for (var j = 0; j < chunkLength; j++)
            {
                buffer[offset + j] ^= sparseDelta[pos + j];
            }

            pos += chunkLength;
        }
    }
}
