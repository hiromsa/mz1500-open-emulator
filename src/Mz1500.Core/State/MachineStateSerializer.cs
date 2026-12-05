using System.IO.Compression;
using System.Text;
using Mz1500.Core.Machine;

namespace Mz1500.Core.State;

/// <summary>
/// Container holding shared immutable snapshots of all removable media devices
/// at a single point in time.
/// </summary>
internal sealed class MachineMediaSet(
    QuickDiskMediaSnapshot quickDisk,
    FloppyMediaSnapshot[] floppy,
    TapeMediaSnapshot tape)
{
    public QuickDiskMediaSnapshot QuickDisk { get; } = quickDisk;
    public FloppyMediaSnapshot[] Floppy { get; } = floppy;
    public TapeMediaSnapshot Tape { get; } = tape;

    public void WriteTo(BinaryWriter writer)
    {
        QuickDisk.WriteTo(writer);
        writer.Write(Floppy.Length);
        for (var i = 0; i < Floppy.Length; i++)
        {
            Floppy[i].WriteTo(writer);
        }

        Tape.WriteTo(writer);
    }

    public static MachineMediaSet ReadFrom(BinaryReader reader)
    {
        var qd = QuickDiskMediaSnapshot.ReadFrom(reader);
        var fdCount = reader.ReadInt32();
        var fd = new FloppyMediaSnapshot[fdCount];
        for (var i = 0; i < fdCount; i++)
        {
            fd[i] = FloppyMediaSnapshot.ReadFrom(reader);
        }

        var tape = TapeMediaSnapshot.ReadFrom(reader);
        return new MachineMediaSet(qd, fd, tape);
    }
}

/// <summary>
/// Lightweight header metadata stored at the start of a .mzstate file so the UI
/// can display slot timestamps and media info without decompressing the payload.
/// </summary>
public sealed record MachineStateMetadata(
    DateTime SavedAtUtc,
    long FrameCount,
    string SessionLabel,
    string MediaSummary);

/// <summary>
/// Serializes and deserializes complete <see cref="Mz1500Machine"/> state snapshots
/// (CPU, memory, sound chips, I/O controllers, and attached media images) to and from
/// compressed .mzstate files as well as raw fixed-size byte buffers for rewind history.
/// </summary>
public static class MachineStateSerializer
{
    private static readonly byte[] FileMagic = Encoding.ASCII.GetBytes("MZ15ST01");
    private const int FormatVersion = 1;

    /// <summary>Saves the complete machine state and inserted media into a compressed .mzstate file.</summary>
    public static MachineStateMetadata SaveToFile(
        Mz1500Machine machine,
        string filePath,
        string sessionLabel = "")
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var metadata = new MachineStateMetadata(
            DateTime.UtcNow,
            machine.FrameCount,
            sessionLabel,
            BuildMediaSummary(machine));

        var coreBytes = CaptureCoreBytes(machine);
        var media = machine.CaptureMediaSnapshots(previous: null);

        var tempPath = filePath + ".tmp";
        using (var fileStream = File.Create(tempPath))
        using (var headerWriter = new BinaryWriter(fileStream, Encoding.UTF8, leaveOpen: true))
        {
            headerWriter.Write(FileMagic);
            headerWriter.Write(FormatVersion);
            headerWriter.Write(metadata.SavedAtUtc.Ticks);
            headerWriter.Write(metadata.FrameCount);
            headerWriter.Write(metadata.SessionLabel);
            headerWriter.Write(metadata.MediaSummary);
            headerWriter.Flush();

            using var gzip = new GZipStream(fileStream, CompressionLevel.Fastest, leaveOpen: true);
            using var payloadWriter = new BinaryWriter(gzip, Encoding.UTF8, leaveOpen: true);
            payloadWriter.Write(coreBytes.Length);
            payloadWriter.Write(coreBytes);
            media.WriteTo(payloadWriter);
            payloadWriter.Flush();
        }

        File.Move(tempPath, filePath, overwrite: true);
        return metadata;
    }

    /// <summary>Restores the complete machine state and inserted media from a .mzstate file.</summary>
    public static MachineStateMetadata LoadFromFile(Mz1500Machine machine, string filePath)
    {
        using var fileStream = File.OpenRead(filePath);
        using var headerReader = new BinaryReader(fileStream, Encoding.UTF8, leaveOpen: true);
        var metadata = ReadHeader(headerReader);

        using var gzip = new GZipStream(fileStream, CompressionMode.Decompress, leaveOpen: true);
        using var payloadReader = new BinaryReader(gzip, Encoding.UTF8, leaveOpen: true);
        var coreLength = payloadReader.ReadInt32();
        if (coreLength <= 0 || coreLength > 16 * 1024 * 1024)
        {
            throw new InvalidDataException($"Invalid state payload size: {coreLength}");
        }

        var coreBytes = payloadReader.ReadBytes(coreLength);
        if (coreBytes.Length != coreLength)
        {
            throw new EndOfStreamException("Unexpected end of state file.");
        }

        var media = MachineMediaSet.ReadFrom(payloadReader);

        machine.RestoreMediaSnapshots(media);
        RestoreCoreBytes(machine, coreBytes);
        return metadata;
    }

    /// <summary>Reads only the metadata header of a .mzstate file.</summary>
    public static bool TryReadMetadata(string filePath, out MachineStateMetadata? metadata)
    {
        metadata = null;
        try
        {
            if (!File.Exists(filePath))
            {
                return false;
            }

            using var fileStream = File.OpenRead(filePath);
            using var reader = new BinaryReader(fileStream, Encoding.UTF8, leaveOpen: true);
            metadata = ReadHeader(reader);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static byte[] CaptureCoreBytes(Mz1500Machine machine, byte[]? destination = null)
    {
        using var stream = destination is not null
            ? new MemoryStream(destination, writable: true)
            : new MemoryStream(300 * 1024);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        machine.SaveCoreState(writer);
        writer.Flush();

        if (destination is not null && stream.Position == destination.Length)
        {
            return destination;
        }

        return stream.ToArray();
    }

    internal static void RestoreCoreBytes(Mz1500Machine machine, byte[] coreBytes)
    {
        using var stream = new MemoryStream(coreBytes, writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        machine.LoadCoreState(reader);
    }

    private static MachineStateMetadata ReadHeader(BinaryReader reader)
    {
        var magic = reader.ReadBytes(FileMagic.Length);
        if (!magic.AsSpan().SequenceEqual(FileMagic))
        {
            throw new InvalidDataException("Not a valid MZ-1500 state file.");
        }

        var version = reader.ReadInt32();
        if (version != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported state file version: {version}");
        }

        var ticks = reader.ReadInt64();
        var frameCount = reader.ReadInt64();
        var sessionLabel = reader.ReadString();
        var mediaSummary = reader.ReadString();
        return new MachineStateMetadata(
            new DateTime(ticks, DateTimeKind.Utc),
            frameCount,
            sessionLabel,
            mediaSummary);
    }

    private static string BuildMediaSummary(Mz1500Machine machine)
    {
        var parts = new List<string>(4);
        if (machine.QuickDisk.IsInserted && machine.QuickDisk.FilePath is { } qdPath)
        {
            parts.Add($"QD:{Path.GetFileName(qdPath)}");
        }

        for (var drive = 0; drive < 2; drive++)
        {
            var disk = machine.FloppyController.GetDisk(drive);
            if (disk.Inserted && disk.FilePath is { } fdPath)
            {
                parts.Add($"FD{drive + 1}:{Path.GetFileName(fdPath)}");
            }
        }

        if (machine.DataRecorder.IsPlaying)
        {
            var tapeName = machine.DataRecorder.FilePath is { } tapePath
                ? Path.GetFileName(tapePath)
                : "Tape";
            parts.Add($"Tape:{tapeName}");
        }

        return parts.Count > 0 ? string.Join(" | ", parts) : "No media";
    }
}
