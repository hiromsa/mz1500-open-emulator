using Mz1500.Core.Storage;

namespace Mz1500.Core.State;

/// <summary>
/// Immutable snapshot of the Quick Disk image buffer and metadata, shared across
/// rewind history entries while the disk contents remain unchanged.
/// </summary>
internal sealed class QuickDiskMediaSnapshot
{
    public static readonly QuickDiskMediaSnapshot Empty = new(
        bufferVersion: 0,
        filePath: null,
        isInserted: false,
        isProtected: false,
        writeIndex: 0,
        damagedBlockCount: 0,
        lastDamagedBlockOffset: -1,
        modified: false,
        buffer: []);

    public int BufferVersion { get; }
    public string? FilePath { get; }
    public bool IsInserted { get; }
    public bool IsProtected { get; }
    public int WriteIndex { get; }
    public int DamagedBlockCount { get; }
    public int LastDamagedBlockOffset { get; }
    public bool Modified { get; }
    public ushort[] Buffer { get; }

    public QuickDiskMediaSnapshot(
        int bufferVersion,
        string? filePath,
        bool isInserted,
        bool isProtected,
        int writeIndex,
        int damagedBlockCount,
        int lastDamagedBlockOffset,
        bool modified,
        ushort[] buffer)
    {
        BufferVersion = bufferVersion;
        FilePath = filePath;
        IsInserted = isInserted;
        IsProtected = isProtected;
        WriteIndex = writeIndex;
        DamagedBlockCount = damagedBlockCount;
        LastDamagedBlockOffset = lastDamagedBlockOffset;
        Modified = modified;
        Buffer = buffer;
    }

    public void WriteTo(BinaryWriter writer)
    {
        writer.Write(IsInserted);
        writer.Write(IsProtected);
        writer.Write(FilePath ?? string.Empty);
        if (!IsInserted)
        {
            return;
        }

        writer.Write(WriteIndex);
        writer.Write(DamagedBlockCount);
        writer.Write(LastDamagedBlockOffset);
        writer.Write(Modified);
        writer.Write(Buffer.Length);
        for (var i = 0; i < Buffer.Length; i++)
        {
            writer.Write(Buffer[i]);
        }
    }

    public static QuickDiskMediaSnapshot ReadFrom(BinaryReader reader)
    {
        var isInserted = reader.ReadBoolean();
        var isProtected = reader.ReadBoolean();
        var filePath = reader.ReadString();
        if (!isInserted)
        {
            return Empty;
        }

        var writeIndex = reader.ReadInt32();
        var damagedBlockCount = reader.ReadInt32();
        var lastDamagedBlockOffset = reader.ReadInt32();
        var modified = reader.ReadBoolean();
        var len = reader.ReadInt32();
        var buf = new ushort[len];
        for (var i = 0; i < len; i++)
        {
            buf[i] = reader.ReadUInt16();
        }

        return new QuickDiskMediaSnapshot(
            bufferVersion: -1,
            filePath: string.IsNullOrEmpty(filePath) ? null : filePath,
            isInserted: true,
            isProtected: isProtected,
            writeIndex: writeIndex,
            damagedBlockCount: damagedBlockCount,
            lastDamagedBlockOffset: lastDamagedBlockOffset,
            modified: modified,
            buffer: buf);
    }
}

/// <summary>
/// Immutable snapshot of one floppy drive's backing image buffer and format metadata,
/// shared across rewind history entries while the disk image buffer is unchanged.
/// </summary>
internal sealed class FloppyMediaSnapshot
{
    public static readonly FloppyMediaSnapshot Empty = new();

    public int BufferVersion { get; init; }
    public bool Inserted { get; init; }
    public string OrigPath { get; init; } = string.Empty;
    public string DestPath { get; init; } = string.Empty;
    public int FileSize { get; init; }
    public int FileBank { get; init; }
    public int OrigFileSize { get; init; }
    public uint OrigCrc32 { get; init; }
    public bool TrimRequired { get; init; }
    public bool IsD8eImage { get; init; }
    public bool Is1ddImage { get; init; }
    public bool IsSolidImage { get; init; }
    public bool IsFdiImage { get; init; }
    public int SolidCylinders { get; init; }
    public int SolidSides { get; init; }
    public int SolidSectors { get; init; }
    public int SolidSectorSize { get; init; }
    public bool SolidMfm { get; init; }
    public int SolidSectors2 { get; init; }
    public int SolidSectorSize2 { get; init; }
    public bool SolidMfm2 { get; init; }
    public byte[]? FdiHeader { get; init; }
    public string DiskTitle { get; init; } = string.Empty;
    public FloppyMediaType MediaType { get; init; } = FloppyMediaType.Unknown;
    public bool TwoSide { get; init; }
    public byte[] BufferData { get; init; } = [];
    public byte[]? StagingTrackData { get; init; }
    public byte[]? RawTrackData { get; init; }

    public void WriteTo(BinaryWriter writer)
    {
        writer.Write(Inserted);
        if (!Inserted)
        {
            return;
        }

        writer.Write(OrigPath);
        writer.Write(DestPath);
        writer.Write(FileSize);
        writer.Write(FileBank);
        writer.Write(OrigFileSize);
        writer.Write(OrigCrc32);
        writer.Write(TrimRequired);
        writer.Write(IsD8eImage);
        writer.Write(Is1ddImage);
        writer.Write(IsSolidImage);
        writer.Write(IsFdiImage);
        writer.Write(SolidCylinders);
        writer.Write(SolidSides);
        writer.Write(SolidSectors);
        writer.Write(SolidSectorSize);
        writer.Write(SolidMfm);
        writer.Write(SolidSectors2);
        writer.Write(SolidSectorSize2);
        writer.Write(SolidMfm2);
        WriteOptionalBytes(writer, FdiHeader);
        writer.Write(DiskTitle);
        writer.Write((int)MediaType);
        writer.Write(TwoSide);
        WriteOptionalBytes(writer, BufferData);
        WriteOptionalBytes(writer, StagingTrackData);
        WriteOptionalBytes(writer, RawTrackData);
    }

    public static FloppyMediaSnapshot ReadFrom(BinaryReader reader)
    {
        var inserted = reader.ReadBoolean();
        if (!inserted)
        {
            return Empty;
        }

        return new FloppyMediaSnapshot
        {
            BufferVersion = -1,
            Inserted = true,
            OrigPath = reader.ReadString(),
            DestPath = reader.ReadString(),
            FileSize = reader.ReadInt32(),
            FileBank = reader.ReadInt32(),
            OrigFileSize = reader.ReadInt32(),
            OrigCrc32 = reader.ReadUInt32(),
            TrimRequired = reader.ReadBoolean(),
            IsD8eImage = reader.ReadBoolean(),
            Is1ddImage = reader.ReadBoolean(),
            IsSolidImage = reader.ReadBoolean(),
            IsFdiImage = reader.ReadBoolean(),
            SolidCylinders = reader.ReadInt32(),
            SolidSides = reader.ReadInt32(),
            SolidSectors = reader.ReadInt32(),
            SolidSectorSize = reader.ReadInt32(),
            SolidMfm = reader.ReadBoolean(),
            SolidSectors2 = reader.ReadInt32(),
            SolidSectorSize2 = reader.ReadInt32(),
            SolidMfm2 = reader.ReadBoolean(),
            FdiHeader = ReadOptionalBytes(reader),
            DiskTitle = reader.ReadString(),
            MediaType = (FloppyMediaType)reader.ReadInt32(),
            TwoSide = reader.ReadBoolean(),
            BufferData = ReadOptionalBytes(reader) ?? [],
            StagingTrackData = ReadOptionalBytes(reader),
            RawTrackData = ReadOptionalBytes(reader),
        };
    }

    private static void WriteOptionalBytes(BinaryWriter writer, byte[]? data)
    {
        if (data is null)
        {
            writer.Write(-1);
            return;
        }

        writer.Write(data.Length);
        writer.Write(data);
    }

    private static byte[]? ReadOptionalBytes(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        return length < 0 ? null : reader.ReadBytes(length);
    }
}

/// <summary>
/// Immutable snapshot of the cassette tape playback image and any decoded recording buffer,
/// shared across rewind history entries while tape data does not change.
/// </summary>
internal sealed class TapeMediaSnapshot
{
    public static readonly TapeMediaSnapshot Empty = new(
        tapeVersion: 0,
        recordingVersion: 0,
        filePath: null,
        mztImage: [],
        waveform: [],
        recordedBytes: [],
        recordBuffer: [],
        pendingHeader: null);

    public int TapeVersion { get; }
    public int RecordingVersion { get; }
    public string? FilePath { get; }
    public byte[] MztImage { get; }
    public byte[] Waveform { get; }
    public byte[] RecordedBytes { get; }
    public byte[] RecordBuffer { get; }
    public byte[]? PendingHeader { get; }

    public TapeMediaSnapshot(
        int tapeVersion,
        int recordingVersion,
        string? filePath,
        byte[] mztImage,
        byte[] waveform,
        byte[] recordedBytes,
        byte[] recordBuffer,
        byte[]? pendingHeader)
    {
        TapeVersion = tapeVersion;
        RecordingVersion = recordingVersion;
        FilePath = filePath;
        MztImage = mztImage;
        Waveform = waveform;
        RecordedBytes = recordedBytes;
        RecordBuffer = recordBuffer;
        PendingHeader = pendingHeader;
    }

    public void WriteTo(BinaryWriter writer)
    {
        writer.Write(FilePath ?? string.Empty);
        writer.Write(MztImage.Length);
        writer.Write(MztImage);
        // Only write raw waveform when the source MZT image is unavailable (e.g. legacy/synthetic).
        if (MztImage.Length == 0)
        {
            writer.Write(Waveform.Length);
            writer.Write(Waveform);
        }

        writer.Write(RecordedBytes.Length);
        writer.Write(RecordedBytes);
        writer.Write(RecordBuffer.Length);
        writer.Write(RecordBuffer);
        writer.Write(PendingHeader is not null);
        if (PendingHeader is not null)
        {
            writer.Write(PendingHeader.Length);
            writer.Write(PendingHeader);
        }
    }

    public static TapeMediaSnapshot ReadFrom(BinaryReader reader)
    {
        var filePath = reader.ReadString();
        var mztLen = reader.ReadInt32();
        var mztImage = mztLen > 0 ? reader.ReadBytes(mztLen) : [];
        byte[] waveform;
        if (mztLen > 0)
        {
            waveform = DataRecorder.BuildWaveform(mztImage);
        }
        else
        {
            var waveLen = reader.ReadInt32();
            waveform = waveLen > 0 ? reader.ReadBytes(waveLen) : [];
        }

        var recLen = reader.ReadInt32();
        var recorded = recLen > 0 ? reader.ReadBytes(recLen) : [];
        var bufLen = reader.ReadInt32();
        var recordBuf = bufLen > 0 ? reader.ReadBytes(bufLen) : [];
        byte[]? pendingHeader = null;
        if (reader.ReadBoolean())
        {
            var hdrLen = reader.ReadInt32();
            pendingHeader = reader.ReadBytes(hdrLen);
        }

        return new TapeMediaSnapshot(
            tapeVersion: -1,
            recordingVersion: -1,
            filePath: string.IsNullOrEmpty(filePath) ? null : filePath,
            mztImage: mztImage,
            waveform: waveform,
            recordedBytes: recorded,
            recordBuffer: recordBuf,
            pendingHeader: pendingHeader);
    }
}
