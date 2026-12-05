using System.Buffers.Binary;
using System.Text;
using Mz1500.Core.State;

namespace Mz1500.Core.Storage;

/// <summary>
/// Floppy disk image handler supporting D88-family containers (.d88 / .d77 / .d8e / .1dd,
/// including multi-bank files) and raw sector images (.2d and standard PC/MZ formats).
/// Ported from the Common Source Code Project (disk.cpp), replacing raw pointers with
/// buffer offsets and managing write-back on close/eject.
/// </summary>
public sealed class FloppyDiskImage
{
    public const int DiskBufferSize = 0x380000;  // 3.5 MB
    public const int TrackBufferSize = 0x080000; // 0.5 MB
    public const int D88HeaderSize = 0x2B0;
    public const int MaxTrackEntries = 164;

    private static readonly ushort[] CrcCcittTable = BuildCrcCcittTable();
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private sealed record SolidFormat(
        FloppyMediaType MediaType,
        int Cylinders,
        int Sides,
        int Sectors,
        int SectorSize,
        bool Mfm,
        int Sectors2 = 0,
        int SectorSize2 = 0,
        bool Mfm2 = false);

    // Physical format table for raw sector images (ordered so Sharp MZ 2D/2DD match cleanly).
    private static readonly SolidFormat[] SolidFormats =
    [
        new(FloppyMediaType.Media2D, 40, 2, 16, 256, true),   // MZ / X1 2D 320KB
        new(FloppyMediaType.Media2DD, 80, 2, 16, 256, true),  // MZ 2DD 640KB
        new(FloppyMediaType.Media2D, 35, 1, 16, 128, false),  // 1S 70KB
        new(FloppyMediaType.Media2D, 35, 2, 16, 128, false),  // 2S 140KB
        new(FloppyMediaType.Media2DD, 77, 1, 26, 128, false), // 1S 250KB
        new(FloppyMediaType.Media2D, 40, 1, 8, 512, true),    // 1D 160KB
        new(FloppyMediaType.Media2D, 40, 1, 9, 512, true),    // 1D 180KB
        new(FloppyMediaType.Media2D, 40, 1, 10, 512, true),   // 1D 200KB
        new(FloppyMediaType.Media2D, 35, 2, 8, 512, true),    // 2D 280KB
        new(FloppyMediaType.Media2D, 35, 2, 9, 512, true),    // 2D 315KB
        new(FloppyMediaType.Media2D, 35, 2, 10, 512, true),   // 2D 350KB
        new(FloppyMediaType.Media2D, 40, 2, 8, 512, true),    // 2D 320KB
        new(FloppyMediaType.Media2D, 40, 2, 9, 512, true),    // 2D 360KB
        new(FloppyMediaType.Media2D, 40, 2, 10, 512, true),   // 2D 400KB
        new(FloppyMediaType.Media2DD, 80, 2, 8, 512, true),   // 2DD 640KB
        new(FloppyMediaType.Media2DD, 80, 2, 9, 512, true),   // 2DD 720KB
        new(FloppyMediaType.Media2DD, 81, 2, 9, 512, true),   // 2DD 729KB
        new(FloppyMediaType.Media2DD, 80, 2, 10, 512, true),  // 2DD 800KB
        new(FloppyMediaType.Media2HD, 77, 2, 26, 128, false, 26, 256, true), // 2HD 998KB
        new(FloppyMediaType.Media2HD, 77, 2, 26, 256, true),  // 2HD 1001KB
        new(FloppyMediaType.Media2HD, 80, 2, 15, 512, true),  // 2HC 1200KB
        new(FloppyMediaType.Media2HD, 77, 2, 8, 1024, true),  // 2HD 1232KB
        new(FloppyMediaType.Media144, 80, 2, 18, 512, true),  // 2HD 1440KB
        new(FloppyMediaType.Media144, 80, 2, 21, 512, true),  // 2HD 1680KB
        new(FloppyMediaType.Media144, 82, 2, 21, 512, true),  // 2HD 1722KB
        new(FloppyMediaType.Media144, 80, 2, 36, 512, true),  // 2ED 2880KB
    ];

    private byte[]? buffer;
    private byte[]? trackData;
    private byte[]? tempTrimBuffer;
    private byte[]? fdiHeader;

    private string origPath = string.Empty;
    private string destPath = string.Empty;
    private int fileSize;
    private int fileBank;
    private int origFileSize;
    private uint origCrc32;
    private bool trimRequired;

    private bool isD8eImage;
    private bool is1ddImage;
    private bool isSolidImage;
    private bool isFdiImage;
    private int solidCylinders;
    private int solidSides;
    private int solidSectors;
    private int solidSectorSize;
    private bool solidMfm;
    private int solidSectors2;
    private int solidSectorSize2;
    private bool solidMfm2;

    private int currentTrackOffset = -1;
    private int sectorOffset = -1;
    private int unstableOffset = -1;
    private readonly Random random = new();
    private int bufferVersion = 1;

    public FloppyDiskImage(int driveNumber = 0)
    {
        DriveNumber = driveNumber;
    }

    public int DriveNumber { get; }

    /// <summary>Underlying D88 image buffer (allocated lazily upon disk insertion).</summary>
    public byte[] Buffer => buffer ??= new byte[DiskBufferSize + TrackBufferSize];

    /// <summary>Raw track image buffer built by <see cref="MakeTrack"/> and written by Write Track.</summary>
    public byte[] Track => trackData ??= new byte[TrackBufferSize];

    public bool Inserted { get; private set; }
    public bool Ejected { get; set; }
    public bool WriteProtected { get; set; }
    public bool Changed { get; set; }
    public FloppyMediaType MediaType { get; private set; } = FloppyMediaType.Unknown;
    public bool TwoSide { get; private set; }

    public string? FilePath => Inserted ? origPath : null;
    public int BankIndex => Inserted ? fileBank : 0;
    public string DiskTitle { get; private set; } = string.Empty;

    // Track state
    public int SectorCount { get; private set; }
    public bool TrackMfm { get; private set; }
    public bool InvalidFormat { get; private set; }
    public int CurrentTrack { get; private set; }
    public int CurrentSide { get; private set; }

    public int[] SyncPositions { get; } = new int[512];
    public int[] Am1Positions { get; } = new int[512];
    public int[] IdPositions { get; } = new int[512];
    public int[] DataPositions { get; } = new int[512];

    // Sector state
    public int SectorSize { get; set; }
    public byte[] Id { get; } = new byte[6]; // C, H, R, N, CRC_H, CRC_L
    public bool SectorMfm { get; private set; }
    public bool Deleted { get; private set; }
    public bool AddrCrcError { get; private set; }
    public bool DataCrcError { get; private set; }

    // Drive configuration
    public FloppyMediaType DriveType { get; set; } = FloppyMediaType.Unknown;
    public int DriveRpm { get; set; }
    public bool DriveMfm { get; set; } = true;
    public int TrackSizeOverride { get; set; }
    public bool CorrectTiming { get; set; }
    public bool IgnoreCrc { get; set; }

    /// <summary>Lists all disk banks inside a D88-family file (returns empty for raw/solid images).</summary>
    public static IReadOnlyList<FloppyBankInfo> GetBanks(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is not (".d88" or ".d8e" or ".d77" or ".1dd") || !File.Exists(filePath))
        {
            return [];
        }

        return GetBanks(File.ReadAllBytes(filePath));
    }

    /// <summary>Lists all disk banks inside a D88-family byte array.</summary>
    public static IReadOnlyList<FloppyBankInfo> GetBanks(byte[] data)
    {
        var banks = new List<FloppyBankInfo>();
        long offset = 0;
        var index = 0;
        while (offset + 0x20 <= data.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset + 0x1C, 4));
            if (size < 0x20 || offset + size > data.Length)
            {
                break;
            }

            var name = ReadD88Title(data.AsSpan((int)offset, 17));
            var writeProtected = data[offset + 0x1A] != 0;
            var mediaType = Enum.IsDefined(typeof(FloppyMediaType), data[offset + 0x1B])
                ? (FloppyMediaType)data[offset + 0x1B]
                : FloppyMediaType.Unknown;

            banks.Add(new FloppyBankInfo(index++, name, mediaType, writeProtected, offset, size));
            offset += size;
        }

        return banks;
    }

    /// <summary>Creates a blank unformatted D88 image byte array (0x2B0 byte header).</summary>
    public static byte[] CreateBlankD88Bytes(FloppyMediaType mediaType, string title = "BLANK")
    {
        var header = new byte[D88HeaderSize];
        var titleBytes = Encoding.ASCII.GetBytes(title);
        Array.Copy(titleBytes, 0, header, 0, Math.Min(titleBytes.Length, 16));
        header[0x1A] = 0;
        header[0x1B] = (byte)mediaType;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x1C, 4), D88HeaderSize);
        return header;
    }

    /// <summary>Creates a blank unformatted D88 file on disk.</summary>
    public static void CreateBlankD88File(string filePath, FloppyMediaType mediaType, string title = "BLANK")
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(filePath, CreateBlankD88Bytes(mediaType, title));
    }

    /// <summary>Opens a disk image from a file path.</summary>
    public bool Open(string filePath, int bank = 0)
    {
        if (Inserted && string.Equals(origPath, filePath, StringComparison.OrdinalIgnoreCase) && fileBank == bank)
        {
            return true;
        }

        if (bank < 0 || !File.Exists(filePath))
        {
            return false;
        }

        var data = File.ReadAllBytes(filePath);
        return Open(data, Path.GetExtension(filePath), bank, filePath);
    }

    /// <summary>Opens a disk image from memory (optionally backed by a file path for write-back).</summary>
    public bool Open(byte[] data, string extension, int bank = 0, string? filePath = null)
    {
        if (Inserted)
        {
            Close();
        }

        if (bank < 0)
        {
            return false;
        }

        var buf = Buffer;
        Array.Clear(buf, 0, buf.Length);
        fileBank = 0;
        WriteProtected = false;
        MediaType = FloppyMediaType.Unknown;
        DiskTitle = string.Empty;
        isD8eImage = is1ddImage = isSolidImage = isFdiImage = false;
        trimRequired = false;
        TrackMfm = DriveMfm;
        fileSize = 0;

        origPath = filePath ?? string.Empty;
        destPath = filePath ?? string.Empty;
        var ext = extension.ToLowerInvariant();

        if (ext is ".d88" or ".d8e" or ".d77" or ".1dd")
        {
            if (!LoadD88Container(data, ext, bank))
            {
                return false;
            }
        }
        else if (!LoadSolidImage(data, ext))
        {
            return false;
        }

        FinalizeLoadedImage();
        bufferVersion++;
        return Inserted;
    }

    /// <summary>Ejects the disk image, writing modifications back to the backing file if any.</summary>
    public void Close()
    {
        if (Inserted)
        {
            var buf = Buffer;
            if (trimRequired)
            {
                TrimBuffer();
                trimRequired = false;
            }

            buf[0x1A] = WriteProtected ? (byte)0x10 : (byte)0x00;

            if (!string.IsNullOrEmpty(destPath) &&
                !(fileSize == origFileSize && ComputeCrc32(buf.AsSpan(0, fileSize)) == origCrc32))
            {
                WriteBackToFile();
            }

            Ejected = true;
        }

        Inserted = false;
        WriteProtected = false;
        fileSize = 0;
        SectorSize = 0;
        SectorCount = 0;
        currentTrackOffset = -1;
        sectorOffset = -1;
        unstableOffset = -1;
        DiskTitle = string.Empty;
        origPath = string.Empty;
        destPath = string.Empty;
        bufferVersion++;
    }

    public byte ReadSectorByte(int index)
    {
        if (sectorOffset < 0 || index < 0 || index >= SectorSize)
        {
            return 0;
        }

        var buf = Buffer;
        var data = buf[sectorOffset + index];
        if (unstableOffset >= 0)
        {
            var mask = buf[unstableOffset + index];
            if (mask != 0)
            {
                data = (byte)((data & ~mask) | (random.Next(256) & mask));
            }
        }

        return data;
    }

    public bool WriteSectorByte(int index, byte value)
    {
        if (sectorOffset < 0 || index < 0 || index >= SectorSize)
        {
            return false;
        }

        var buf = Buffer;
        if (buf[sectorOffset + index] != value)
        {
            buf[sectorOffset + index] = value;
            bufferVersion++;
            return true;
        }

        return false;
    }

    public bool GetTrack(int track, int side)
    {
        if (!AdjustTrackForDrive(ref track))
        {
            return false;
        }

        return GetTrackCore(track, side);
    }

    public bool MakeTrack(int track, int side)
    {
        if (!AdjustTrackForDrive(ref track))
        {
            return false;
        }

        return MakeTrackCore(track, side);
    }

    public bool GetSector(int track, int side, int index)
    {
        if (!AdjustTrackForDrive(ref track))
        {
            return false;
        }

        return GetSectorCore(track, side, index);
    }

    public bool GetSectorInfo(
        int track,
        int side,
        int index,
        out byte c,
        out byte h,
        out byte r,
        out byte n,
        out bool mfm,
        out int length)
    {
        c = h = r = n = 0;
        mfm = false;
        length = 0;

        if (!AdjustTrackForDrive(ref track))
        {
            return false;
        }

        return GetSectorInfoCore(track, side, index, out c, out h, out r, out n, out mfm, out length);
    }

    public void SetDeleted(bool value)
    {
        if (sectorOffset >= 0x10)
        {
            var buf = Buffer;
            var hdr = sectorOffset - 0x10;
            buf[hdr + 7] = value ? (byte)0x10 : (byte)0x00;
            if ((buf[hdr + 8] & 0xF0) is 0x00 or 0x10)
            {
                buf[hdr + 8] = (byte)((buf[hdr + 8] & 0x0F) | buf[hdr + 7]);
            }
        }

        Deleted = value;
        bufferVersion++;
    }

    public void SetDataCrcError(bool value)
    {
        if (sectorOffset >= 0x10)
        {
            var buf = Buffer;
            var hdr = sectorOffset - 0x10;
            buf[hdr + 8] = (byte)((buf[hdr + 8] & 0x0F) | (value ? 0xB0 : buf[hdr + 7]));
        }

        DataCrcError = value;
        bufferVersion++;
    }

    public void SetDataMarkMissing()
    {
        if (sectorOffset >= 0x10)
        {
            var buf = Buffer;
            var hdr = sectorOffset - 0x10;
            buf[hdr + 8] = (byte)((buf[hdr + 8] & 0x0F) | 0xF0);
            buf[hdr + 14] = 0;
            buf[hdr + 15] = 0;
        }

        DataCrcError = false;
        bufferVersion++;
    }

    public bool FormatTrack(int track, int side)
    {
        if (!AdjustTrackForDrive(ref track))
        {
            return false;
        }

        return FormatTrackCore(track, side);
    }

    public void InsertSector(byte c, byte h, byte r, byte n, bool deleted, bool dataCrcError, byte fillData, int length)
    {
        var buf = Buffer;
        var pos = DiskBufferSize;
        SectorCount++;
        for (var i = 0; i < SectorCount - 1; i++)
        {
            buf[pos + 4] = (byte)(SectorCount & 0xFF);
            buf[pos + 5] = (byte)((SectorCount >> 8) & 0xFF);
            var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
            pos += dataSize + 0x10;
        }

        if (pos + 0x10 + length > DiskBufferSize + TrackBufferSize)
        {
            SectorCount--;
            return;
        }

        Array.Clear(buf, pos, 0x10);
        buf[pos + 0] = c;
        buf[pos + 1] = h;
        buf[pos + 2] = r;
        buf[pos + 3] = n;
        buf[pos + 4] = (byte)(SectorCount & 0xFF);
        buf[pos + 5] = (byte)((SectorCount >> 8) & 0xFF);
        buf[pos + 6] = TrackMfm ? (byte)0x00 : (byte)0x40;
        buf[pos + 7] = deleted ? (byte)0x10 : (byte)0x00;
        buf[pos + 8] = dataCrcError ? (byte)0xB0 : buf[pos + 7];
        buf[pos + 14] = (byte)(length & 0xFF);
        buf[pos + 15] = (byte)((length >> 8) & 0xFF);
        Array.Fill(buf, fillData, pos + 16, length);

        SetSectorInfo(pos);
        bufferVersion++;
    }

    public void SyncBuffer()
    {
        if (trimRequired)
        {
            TrimBuffer();
            trimRequired = false;
        }
    }

    public int GetMaxTracks()
    {
        if (DriveType != FloppyMediaType.Unknown)
        {
            return DriveType != FloppyMediaType.Media2D ? 84 : 42;
        }

        if (Inserted)
        {
            return MediaType != FloppyMediaType.Media2D ? 84 : 42;
        }

        return 84;
    }

    public int GetRpm()
    {
        if (DriveRpm > 0)
        {
            return DriveRpm;
        }

        if (Inserted && CheckMediaType())
        {
            return MediaType == FloppyMediaType.Media2HD ? 360 : 300;
        }

        return DriveType == FloppyMediaType.Media2HD ? 360 : 300;
    }

    public int GetTrackSize()
    {
        if (TrackSizeOverride != 0)
        {
            return TrackSizeOverride;
        }

        if (Inserted)
        {
            return MediaType switch
            {
                FloppyMediaType.Media144 => 12500,
                FloppyMediaType.Media2HD => 10410,
                _ => TrackMfm ? 6250 : 3100,
            };
        }

        return DriveType switch
        {
            FloppyMediaType.Media144 => 12500,
            FloppyMediaType.Media2HD => 10410,
            _ => DriveMfm ? 6250 : 3100,
        };
    }

    public double GetUsecPerTrack() => 1_000_000.0 / (GetRpm() / 60.0);

    public double GetUsecPerBytes(int bytes) =>
        1_000_000.0 / (GetTrackSize() * (GetRpm() / 60.0)) * bytes;

    public int GetBytesPerUsec(double usec) =>
        (int)(usec / GetUsecPerBytes(1) + 0.5);

    public bool CheckMediaType() => DriveType switch
    {
        FloppyMediaType.Media2D => MediaType is FloppyMediaType.Media2D or FloppyMediaType.Media2DD,
        FloppyMediaType.Media2DD => MediaType is FloppyMediaType.Media2D or FloppyMediaType.Media2DD,
        FloppyMediaType.Media2HD => MediaType == FloppyMediaType.Media2HD,
        FloppyMediaType.Media144 => MediaType == FloppyMediaType.Media144,
        FloppyMediaType.Unknown => true,
        _ => false,
    };

    /// <summary>Extracts the current D88-format bytes of the inserted disk (for testing or export).</summary>
    public byte[] ToD88Bytes()
    {
        if (!Inserted)
        {
            return [];
        }

        if (trimRequired)
        {
            TrimBuffer();
            trimRequired = false;
        }

        var buf = Buffer;
        buf[0x1A] = WriteProtected ? (byte)0x10 : (byte)0x00;
        return buf[..fileSize];
    }

    // --- internal loaders / serializers -------------------------------------

    private bool LoadD88Container(byte[] data, string ext, int bank)
    {
        long offset = 0;
        for (var i = 0; i < bank; i++)
        {
            if (offset + 0x20 > data.Length)
            {
                return false;
            }

            offset += BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset + 0x1C, 4));
        }

        if (offset + 0x20 > data.Length)
        {
            return false;
        }

        var bankSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset + 0x1C, 4));
        if (bankSize < 0x20 || offset + bankSize > data.Length || bankSize > DiskBufferSize)
        {
            return false;
        }

        var buf = Buffer;
        Array.Copy(data, (int)offset, buf, 0, bankSize);
        fileSize = bankSize;
        fileBank = bank;

        if (ext == ".d8e")
        {
            isD8eImage = true;
        }
        else if (ext == ".1dd")
        {
            is1ddImage = true;
            MediaType = FloppyMediaType.Media2DD;
        }

        Inserted = Changed = true;

        // Normalize big-endian sector counts occasionally found in old D88 dumps.
        for (var trkSide = 0; trkSide < MaxTrackEntries; trkSide++)
        {
            var trkOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
            if (!IsValidTrackOffset(trkOffset))
            {
                break;
            }

            var pos = trkOffset;
            var sectorNum = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 4, 2));
            var isBe = buf[pos + 4] == 0 && buf[pos + 5] >= 4;
            if (isBe)
            {
                sectorNum = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(pos + 4, 2));
                BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 4, 2), sectorNum);
            }

            for (var i = 0; i < sectorNum; i++)
            {
                if (isBe)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 4, 2), sectorNum);
                }

                var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
                pos += dataSize + 0x10;
            }
        }

        return true;
    }

    private bool LoadSolidImage(byte[] data, string ext)
    {
        var dataOffset = 0;
        if (ext == ".fdi")
        {
            if (data.Length < 4096)
            {
                return false;
            }

            fdiHeader = data[..4096];
            dataOffset = 4096;
            isFdiImage = true;
        }

        var payloadSize = data.Length - dataOffset;
        SolidFormat? matched = null;

        if (ext == ".2d" && payloadSize == 40 * 2 * 16 * 256)
        {
            matched = new SolidFormat(FloppyMediaType.Media2D, 40, 2, 16, 256, true);
        }
        else if (ext == ".hdm" && payloadSize == 77 * 2 * 8 * 1024)
        {
            matched = new SolidFormat(FloppyMediaType.Media2HD, 77, 2, 8, 1024, true);
        }
        else if (ext == ".hd5" && payloadSize == 80 * 2 * 15 * 512)
        {
            matched = new SolidFormat(FloppyMediaType.Media2HD, 80, 2, 15, 512, true);
        }
        else if (ext == ".hd4" && payloadSize == 80 * 2 * 18 * 512)
        {
            matched = new SolidFormat(FloppyMediaType.Media144, 80, 2, 18, 512, true);
        }
        else if (ext == ".hdb" && payloadSize == 77 * 2 * 26 * 256)
        {
            matched = new SolidFormat(FloppyMediaType.Media2HD, 77, 2, 26, 256, true);
        }
        else if (ext == ".dd9" && payloadSize == 80 * 2 * 9 * 512)
        {
            matched = new SolidFormat(FloppyMediaType.Media2DD, 80, 2, 9, 512, true);
        }
        else if (ext == ".dd6" && payloadSize == 80 * 2 * 8 * 512)
        {
            matched = new SolidFormat(FloppyMediaType.Media2DD, 80, 2, 8, 512, true);
        }
        else if (ext == ".xdf" && payloadSize == 77 * 2 * 8 * 1024)
        {
            matched = new SolidFormat(FloppyMediaType.Media2HD, 77, 2, 8, 1024, true);
        }
        else if (ext == ".sf7" && payloadSize == 40 * 1 * 16 * 256)
        {
            matched = new SolidFormat(FloppyMediaType.Media2D, 40, 1, 16, 256, true);
        }
        else if (ext == ".img" && payloadSize == 70 * 1 * 16 * 256)
        {
            matched = new SolidFormat(FloppyMediaType.Media2DD, 70, 1, 16, 256, true);
        }
        else
        {
            foreach (var format in SolidFormats)
            {
                var length = format.Sectors2 == 0
                    ? format.Cylinders * format.Sides * format.Sectors * format.SectorSize
                    : format.Sectors * format.SectorSize +
                      (format.Cylinders * format.Sides - 1) * format.Sectors2 * format.SectorSize2;
                if (payloadSize == length)
                {
                    matched = format;
                    break;
                }
            }
        }

        if (matched is null)
        {
            return false;
        }

        if (!ConvertSolidToD88(data.AsSpan(dataOffset), matched))
        {
            return false;
        }

        Inserted = Changed = isSolidImage = true;
        return true;
    }

    private bool ConvertSolidToD88(ReadOnlySpan<byte> source, SolidFormat format)
    {
        MediaType = format.MediaType;
        solidCylinders = format.Cylinders;
        solidSides = format.Sides;
        solidSectors = format.Sectors;
        solidSectorSize = format.SectorSize;
        solidMfm = format.Mfm;
        solidSectors2 = format.Sectors2;
        solidSectorSize2 = format.SectorSize2;
        solidMfm2 = format.Mfm2;

        var buf = Buffer;
        Array.Clear(buf, 0, D88HeaderSize);
        var titleBytes = "SOLID"u8;
        titleBytes.CopyTo(buf);

        var n = 0;
        for (var i = 0; i < 8; i++)
        {
            if (format.SectorSize == (128 << i))
            {
                n = i;
                break;
            }
        }

        var nsec = format.Sectors;
        var secSize = format.SectorSize;
        var mfm = format.Mfm;

        var writePos = D88HeaderSize;
        var srcPos = 0;
        var trackIndex = 0;

        for (var c = 0; c < format.Cylinders; c++)
        {
            for (var h = 0; h < format.Sides; h++)
            {
                if (trackIndex >= MaxTrackEntries)
                {
                    return false;
                }

                BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x20 + trackIndex * 4, 4), (uint)writePos);
                trackIndex += format.Sides == 1 ? 2 : 1;

                for (var s = 0; s < nsec; s++)
                {
                    if (writePos + 0x10 + secSize > DiskBufferSize)
                    {
                        return false;
                    }

                    Array.Clear(buf, writePos, 0x10);
                    buf[writePos + 0] = (byte)c;
                    buf[writePos + 1] = (byte)h;
                    buf[writePos + 2] = (byte)(s + 1);
                    buf[writePos + 3] = (byte)n;
                    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(writePos + 4, 2), (ushort)nsec);
                    buf[writePos + 6] = mfm ? (byte)0x00 : (byte)0x40;
                    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(writePos + 14, 2), (ushort)secSize);

                    var toCopy = Math.Min(secSize, Math.Max(0, source.Length - srcPos));
                    if (toCopy > 0)
                    {
                        source.Slice(srcPos, toCopy).CopyTo(buf.AsSpan(writePos + 0x10, toCopy));
                    }

                    if (toCopy < secSize)
                    {
                        Array.Fill(buf, (byte)0xE5, writePos + 0x10 + toCopy, secSize - toCopy);
                    }

                    srcPos += secSize;
                    writePos += 0x10 + secSize;
                }

                if (format.Sectors2 != 0)
                {
                    nsec = format.Sectors2;
                    secSize = format.SectorSize2;
                    mfm = format.Mfm2;
                    for (var i = 0; i < 8; i++)
                    {
                        if (secSize == (128 << i))
                        {
                            n = i;
                            break;
                        }
                    }
                }
            }
        }

        buf[0x1A] = 0;
        buf[0x1B] = (byte)(format.MediaType == FloppyMediaType.Media144
            ? FloppyMediaType.Media2HD
            : format.MediaType);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x1C, 4), (uint)writePos);
        fileSize = writePos;
        return true;
    }

    private void FinalizeLoadedImage()
    {
        var buf = Buffer;
        DiskTitle = ReadD88Title(buf.AsSpan(0, 17));

        if (MediaType == FloppyMediaType.Unknown)
        {
            var headerType = buf[0x1B];
            MediaType = Enum.IsDefined(typeof(FloppyMediaType), headerType)
                ? (FloppyMediaType)headerType
                : FloppyMediaType.Unknown;

            if (MediaType == FloppyMediaType.Media2HD)
            {
                for (var trkSide = 0; trkSide < MaxTrackEntries; trkSide++)
                {
                    var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
                    if (!IsValidTrackOffset(offset))
                    {
                        continue;
                    }

                    var secNum = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 4, 2));
                    var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 14, 2));
                    if (secNum >= 18 && dataSize == 512)
                    {
                        MediaType = FloppyMediaType.Media144;
                    }

                    break;
                }
            }
        }

        var validSides = 0;
        for (var trk = 0; trk < 82; trk++)
        {
            for (var side = 0; side < 2; side++)
            {
                var trkSide = trk * 2 + side;
                var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
                if (IsValidTrackOffset(offset))
                {
                    validSides |= 1 << side;
                }
            }

            if (validSides == 3)
            {
                break;
            }
        }

        TwoSide = validSides != 1;

        if (buf[0x1A] != 0)
        {
            buf[0x1A] = 0x10;
            WriteProtected = true;
        }

        origFileSize = fileSize;
        origCrc32 = ComputeCrc32(buf.AsSpan(0, fileSize));
    }

    private void WriteBackToFile()
    {
        var buf = Buffer;
        byte[]? preBuffer = null;
        byte[]? postBuffer = null;

        var ext = Path.GetExtension(destPath).ToLowerInvariant();
        if (ext is ".d88" or ".d8e" or ".d77" or ".1dd" && File.Exists(destPath))
        {
            try
            {
                var existing = File.ReadAllBytes(destPath);
                long offset = 0;
                for (var i = 0; i < fileBank && offset + 0x20 <= existing.Length; i++)
                {
                    offset += BinaryPrimitives.ReadUInt32LittleEndian(existing.AsSpan((int)offset + 0x1C, 4));
                }

                if (offset > 0 && offset <= existing.Length)
                {
                    preBuffer = existing[..(int)offset];
                }

                if (offset + 0x20 <= existing.Length)
                {
                    var endOffset = offset + BinaryPrimitives.ReadUInt32LittleEndian(existing.AsSpan((int)offset + 0x1C, 4));
                    if (endOffset < existing.Length)
                    {
                        postBuffer = existing[(int)endOffset..];
                    }
                }
            }
            catch
            {
                preBuffer = null;
                postBuffer = null;
            }
        }

        if (isSolidImage && HasSolidFormatChanged())
        {
            destPath = origPath + ".D88";
            isSolidImage = false;
        }

        try
        {
            using var stream = File.Create(destPath);
            if (preBuffer is not null)
            {
                stream.Write(preBuffer);
            }

            if (isSolidImage)
            {
                if (isFdiImage && fdiHeader is not null)
                {
                    stream.Write(fdiHeader);
                }

                for (var trkSide = 0; trkSide < MaxTrackEntries; trkSide++)
                {
                    var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
                    if (!IsValidTrackOffset(offset))
                    {
                        continue;
                    }

                    var pos = offset;
                    var secNum = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 4, 2));
                    for (var i = 0; i < secNum; i++)
                    {
                        var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
                        stream.Write(buf, pos + 0x10, dataSize);
                        pos += dataSize + 0x10;
                    }
                }
            }
            else
            {
                stream.Write(buf, 0, fileSize);
            }

            if (postBuffer is not null)
            {
                stream.Write(postBuffer);
            }
        }
        catch
        {
            // Ignore write-back failures on read-only paths so eject never crashes the UI.
        }
    }

    private bool HasSolidFormatChanged()
    {
        var buf = Buffer;
        var tracks = 0;
        var expectedSectors = solidSectors;
        var expectedSize = solidSectorSize;
        var expectedMfm = solidMfm;

        for (var trkSide = 0; trkSide < MaxTrackEntries; trkSide++)
        {
            var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
            if (!IsValidTrackOffset(offset))
            {
                continue;
            }

            if (solidSides == 1 && (trkSide & 1) == 1)
            {
                return true;
            }

            tracks++;
            var pos = offset;
            var secNum = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 4, 2));
            if (secNum != expectedSectors)
            {
                return true;
            }

            for (var i = 0; i < secNum; i++)
            {
                var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
                if (dataSize != expectedSize || buf[pos + 6] != (expectedMfm ? (byte)0x00 : (byte)0x40))
                {
                    return true;
                }

                pos += dataSize + 0x10;
            }

            if (solidSectors2 != 0)
            {
                expectedSectors = solidSectors2;
                expectedSize = solidSectorSize2;
                expectedMfm = solidMfm2;
            }
        }

        return tracks != solidCylinders * solidSides;
    }

    // --- track / sector parsing ---------------------------------------------

    private bool AdjustTrackForDrive(ref int track)
    {
        if (MediaType == FloppyMediaType.Media2D && DriveType == FloppyMediaType.Media2DD)
        {
            if (track >= 0)
            {
                if ((track & 1) != 0)
                {
                    return false; // Odd track on 2D media in 2DD drive is unformatted
                }

                track >>= 1;
            }
        }
        else if (MediaType == FloppyMediaType.Media2DD && DriveType == FloppyMediaType.Media2D)
        {
            if (track >= 0)
            {
                track <<= 1;
            }
        }

        return true;
    }

    private bool GetTrackCore(int track, int side)
    {
        SectorSize = 0;
        SectorCount = 0;
        InvalidFormat = false;

        if (!(Inserted && CheckMediaType()))
        {
            return false;
        }

        var trkSide = is1ddImage ? track : track * 2 + (side & 1);
        if (trkSide < 0 || trkSide >= MaxTrackEntries)
        {
            return false;
        }

        CurrentTrack = track;
        CurrentSide = side;

        var buf = Buffer;
        var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
        if (!IsValidTrackOffset(offset))
        {
            return false;
        }

        currentTrackOffset = offset;
        sectorOffset = -1;
        SectorCount = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 4, 2));
        var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 14, 2));

        TrackMfm = false;
        if (SectorCount == 0)
        {
            TrackMfm = DriveMfm;
        }
        else
        {
            var pos = offset;
            for (var i = 0; i < SectorCount; i++)
            {
                dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
                if (buf[pos + 6] == 0x00)
                {
                    TrackMfm = true;
                    break;
                }

                pos += dataSize + 0x10;
            }
        }

        var syncSize = TrackMfm ? 12 : 6;
        var amSize = TrackMfm ? 3 : 0;
        var gap0Size = TrackMfm ? 80 : 40;
        var gap1Size = TrackMfm ? 50 : 26;
        var gap2Size = TrackMfm ? 22 : 11;
        var gap3Size = 0;

        if (MediaType is FloppyMediaType.Media144 or FloppyMediaType.Media2HD)
        {
            if (TrackMfm)
            {
                if (dataSize == 256 && SectorCount == 26) gap3Size = 54;
                if (dataSize == 512 && SectorCount == 15) gap3Size = 84;
                if (dataSize == 1024 && SectorCount == 8) gap3Size = 116;
            }
            else
            {
                if (dataSize == 128 && SectorCount == 26) gap3Size = 27;
                if (dataSize == 256 && SectorCount == 15) gap3Size = 42;
                if (dataSize == 512 && SectorCount == 8) gap3Size = 58;
            }
        }
        else
        {
            if (TrackMfm)
            {
                if (dataSize == 256 && SectorCount == 16) gap3Size = 51;
                if (dataSize == 512 && SectorCount == 9) gap3Size = 80;
                if (dataSize == 1024 && SectorCount == 5) gap3Size = 116;
            }
            else
            {
                if (dataSize == 128 && SectorCount == 16) gap3Size = 27;
                if (dataSize == 256 && SectorCount == 9) gap3Size = 42;
                if (dataSize == 512 && SectorCount == 5) gap3Size = 58;
            }
        }

        var scanPos = offset;
        var total = 0;
        var validSectors = 0;
        for (var i = 0; i < SectorCount; i++)
        {
            dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(scanPos + 14, 2));
            SyncPositions[i] = total;
            total += syncSize + (amSize + 1) + (4 + 2) + gap2Size;
            if (dataSize > 0)
            {
                total += syncSize + (amSize + 1) + dataSize + 2;
                validSectors++;
            }

            scanPos += dataSize + 0x10;
        }

        total += syncSize + (amSize + 1);

        var trackSize = GetTrackSize();
        if (gap3Size == 0)
        {
            gap3Size = (trackSize - total - gap0Size - gap1Size) / (validSectors + 1);
        }

        var gap4Size = trackSize - total - gap0Size - gap1Size - gap3Size * validSectors;
        if (gap3Size < 8 || gap4Size < 8)
        {
            gap0Size = gap1Size = gap3Size = (trackSize - total) / (2 + validSectors + 1);
            gap4Size = trackSize - total - gap0Size - gap1Size - gap3Size * validSectors;
        }

        if (gap3Size < 8 || gap4Size < 8)
        {
            gap0Size = gap1Size = gap3Size = gap4Size = 8;
            InvalidFormat = true;
        }

        var preambleSize = gap0Size + syncSize + (amSize + 1) + gap1Size;
        if (InvalidFormat)
        {
            total -= syncSize + (amSize + 1);
            for (var i = 0; i < SectorCount; i++)
            {
                SyncPositions[i] = total > 0
                    ? SyncPositions[i] * (trackSize - preambleSize - gap4Size) / total
                    : 0;
            }
        }

        scanPos = offset;
        total = preambleSize;
        SyncPositions[SyncPositions.Length - 1] = gap0Size;

        for (var i = 0; i < SectorCount; i++)
        {
            dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(scanPos + 14, 2));
            if (InvalidFormat)
            {
                total = preambleSize + SyncPositions[i];
            }

            SyncPositions[i] = total;
            total += syncSize;
            Am1Positions[i] = total;
            total += amSize + 1;
            IdPositions[i] = total;
            total += (4 + 2) + gap2Size;
            if (dataSize > 0)
            {
                total += syncSize + (amSize + 1);
                DataPositions[i] = total;
                total += dataSize + 2 + gap3Size;
            }
            else
            {
                DataPositions[i] = total;
            }

            scanPos += dataSize + 0x10;
        }

        return true;
    }

    private bool MakeTrackCore(int track, int side)
    {
        var trackSize = GetTrackSize();
        var trk = Track;

        if (!GetTrackCore(track, side))
        {
            for (var i = 0; i < trackSize; i++)
            {
                trk[i] = (byte)random.Next(256);
            }

            return false;
        }

        var syncSize = TrackMfm ? 12 : 6;
        var amSize = TrackMfm ? 3 : 0;
        var gap2Size = TrackMfm ? 22 : 11;
        var gapData = TrackMfm ? (byte)0x4E : (byte)0xFF;

        Array.Fill(trk, gapData, 0, trackSize);
        var q = SyncPositions[SyncPositions.Length - 1];
        for (var i = 0; i < syncSize; i++) trk[q++] = 0x00;
        for (var i = 0; i < amSize; i++) trk[q++] = 0xC2;
        trk[q++] = 0xFC;

        var buf = Buffer;
        var secPos = currentTrackOffset;
        for (var i = 0; i < SectorCount; i++)
        {
            var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(secPos + 14, 2));
            var p = SyncPositions[i];

            for (var j = 0; j < syncSize; j++)
            {
                if (p < trackSize) trk[p++] = 0x00;
            }

            ushort crc = 0xFFFF;
            for (var j = 0; j < amSize; j++)
            {
                if (p < trackSize) trk[p++] = 0xA1;
                crc = StepCrc(crc, 0xA1);
            }

            if (p < trackSize) trk[p++] = 0xFE;
            crc = StepCrc(crc, 0xFE);

            for (var k = 0; k < 4; k++)
            {
                var b = buf[secPos + k];
                if (p < trackSize) trk[p++] = b;
                crc = StepCrc(crc, b);
            }

            if (p < trackSize) trk[p++] = (byte)((crc >> 8) & 0xFF);
            if (p < trackSize) trk[p++] = (byte)(crc & 0xFF);

            for (var j = 0; j < gap2Size; j++)
            {
                if (p < trackSize) trk[p++] = gapData;
            }

            if (dataSize > 0)
            {
                for (var j = 0; j < syncSize; j++)
                {
                    if (p < trackSize) trk[p++] = 0x00;
                }

                crc = 0xFFFF;
                for (var j = 0; j < amSize; j++)
                {
                    if (p < trackSize) trk[p++] = 0xA1;
                    crc = StepCrc(crc, 0xA1);
                }

                var am2 = buf[secPos + 7] != 0 ? (byte)0xF8 : (byte)0xFB;
                if (p < trackSize) trk[p++] = am2;
                crc = StepCrc(crc, am2);

                var unstablePos = GetUnstableSectorOffset(currentTrackOffset, i);
                for (var j = 0; j < dataSize; j++)
                {
                    var val = buf[secPos + 0x10 + j];
                    if (p < trackSize)
                    {
                        var mask = unstablePos >= 0 ? buf[unstablePos + j] : (byte)0;
                        trk[p++] = (byte)((val & ~mask) | (random.Next(256) & mask));
                    }

                    crc = StepCrc(crc, val);
                }

                if (p < trackSize) trk[p++] = (byte)((crc >> 8) & 0xFF);
                if (p < trackSize) trk[p++] = (byte)(crc & 0xFF);
            }

            secPos += dataSize + 0x10;
        }

        bufferVersion++;
        return true;
    }

    private bool GetSectorCore(int track, int side, int index)
    {
        SectorSize = 0;
        SectorCount = 0;
        sectorOffset = -1;
        unstableOffset = -1;

        if (!(Inserted && CheckMediaType()))
        {
            return false;
        }

        if (track == -1 && side == -1)
        {
            track = CurrentTrack;
            side = CurrentSide;
        }

        var trkSide = is1ddImage ? track : track * 2 + (side & 1);
        if (trkSide < 0 || trkSide >= MaxTrackEntries)
        {
            return false;
        }

        var buf = Buffer;
        var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
        if (!IsValidTrackOffset(offset))
        {
            return false;
        }

        SectorCount = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 4, 2));
        if (index < 0 || index >= SectorCount)
        {
            return false;
        }

        unstableOffset = GetUnstableSectorOffset(offset, index);
        var pos = offset;
        for (var i = 0; i < index; i++)
        {
            var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
            pos += dataSize + 0x10;
        }

        SetSectorInfo(pos);
        return true;
    }

    private bool GetSectorInfoCore(
        int track,
        int side,
        int index,
        out byte c,
        out byte h,
        out byte r,
        out byte n,
        out bool mfm,
        out int length)
    {
        c = h = r = n = 0;
        mfm = false;
        length = 0;

        if (track == -1 && side == -1)
        {
            track = CurrentTrack;
            side = CurrentSide;
        }

        var trkSide = is1ddImage ? track : track * 2 + (side & 1);
        if (trkSide < 0 || trkSide >= MaxTrackEntries)
        {
            return false;
        }

        var buf = Buffer;
        var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
        if (!IsValidTrackOffset(offset))
        {
            return false;
        }

        var secNum = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset + 4, 2));
        if (index < 0 || index >= secNum)
        {
            return false;
        }

        var pos = offset;
        for (var i = 0; i < index; i++)
        {
            var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
            pos += dataSize + 0x10;
        }

        c = buf[pos + 0];
        h = buf[pos + 1];
        r = buf[pos + 2];
        n = buf[pos + 3];
        mfm = buf[pos + 6] == 0;
        length = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
        return true;
    }

    private void SetSectorInfo(int pos)
    {
        var buf = Buffer;
        var amSize = TrackMfm ? 3 : 0;
        ushort crc = 0xFFFF;
        for (var i = 0; i < amSize; i++)
        {
            crc = StepCrc(crc, 0xA1);
        }

        crc = StepCrc(crc, 0xFE);
        for (var i = 0; i < 4; i++)
        {
            Id[i] = buf[pos + i];
            crc = StepCrc(crc, buf[pos + i]);
        }

        Id[4] = (byte)((crc >> 8) & 0xFF);
        Id[5] = (byte)(crc & 0xFF);

        SectorMfm = buf[pos + 6] == 0;
        Deleted = buf[pos + 7] != 0;
        AddrCrcError = (buf[pos + 8] & 0xF0) == 0xA0;
        DataCrcError = (buf[pos + 8] & 0xF0) == 0xB0;
        sectorOffset = pos + 0x10;
        SectorSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
    }

    private bool FormatTrackCore(int track, int side)
    {
        if (!(Inserted && CheckMediaType()))
        {
            return false;
        }

        var trkSide = is1ddImage ? track : track * 2 + (side & 1);
        if (trkSide < 0 || trkSide >= MaxTrackEntries)
        {
            return false;
        }

        if (trimRequired)
        {
            TrimBuffer();
            trimRequired = false;
        }

        var buf = Buffer;
        Array.Clear(buf, DiskBufferSize, TrackBufferSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4), (uint)DiskBufferSize);

        trimRequired = true;
        SectorSize = 0;
        SectorCount = 0;
        sectorOffset = -1;
        unstableOffset = -1;
        TrackMfm = DriveMfm;
        bufferVersion++;
        return true;
    }

    private void TrimBuffer()
    {
        var buf = Buffer;
        var tmp = tempTrimBuffer ??= new byte[DiskBufferSize];
        Array.Clear(tmp, 0, tmp.Length);
        Array.Copy(buf, 0, tmp, 0, 0x20);

        var maxTracks = MaxTrackEntries;
        var trackLimit = MediaType == FloppyMediaType.Media2D ? 84 : MaxTrackEntries;

        for (var trkSide = 0; trkSide < MaxTrackEntries; trkSide++)
        {
            var srcOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
            if (srcOffset != 0)
            {
                if (srcOffset < D88HeaderSize)
                {
                    maxTracks = Math.Min((srcOffset - 0x20) >> 2, trackLimit);
                }

                break;
            }
        }

        var destOffset = D88HeaderSize;
        for (var trkSide = 0; trkSide < maxTracks; trkSide++)
        {
            var srcOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trkSide * 4, 4));
            var destTrkOffset = 0;

            if (IsValidTrackOffset(srcOffset))
            {
                var pos = srcOffset;
                var secNum = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 4, 2));
                if (secNum != 0)
                {
                    destTrkOffset = destOffset;
                    for (var i = 0; i < secNum; i++)
                    {
                        var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
                        Array.Copy(buf, pos, tmp, destOffset, dataSize + 0x10);
                        destOffset += dataSize + 0x10;
                        pos += dataSize + 0x10;
                    }

                    if (trkSide == GetTrackNum(pos))
                    {
                        secNum = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 4, 2));
                        for (var i = 0; i < secNum; i++)
                        {
                            var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
                            Array.Copy(buf, pos, tmp, destOffset, dataSize + 0x10);
                            destOffset += dataSize + 0x10;
                            pos += dataSize + 0x10;
                        }
                    }
                }
            }

            BinaryPrimitives.WriteUInt32LittleEndian(tmp.AsSpan(0x20 + trkSide * 4, 4), (uint)destTrkOffset);
        }

        fileSize = destOffset;
        BinaryPrimitives.WriteUInt32LittleEndian(tmp.AsSpan(0x1C, 4), (uint)fileSize);

        Array.Clear(buf, 0, buf.Length);
        Array.Copy(tmp, 0, buf, 0, Math.Min(buf.Length, fileSize));
        currentTrackOffset = -1;
        sectorOffset = -1;
        unstableOffset = -1;
        bufferVersion++;
    }

    private int GetTrackNum(int position)
    {
        var buf = Buffer;
        var result = -1;
        var totalSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x1C, 4));
        if (position < totalSize)
        {
            var maxTracks = MaxTrackEntries;
            for (var trk = 0; trk < MaxTrackEntries; trk++)
            {
                var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trk * 4, 4));
                if (offset != 0)
                {
                    if (offset < D88HeaderSize)
                    {
                        maxTracks = Math.Min((offset - 0x20) >> 2, MaxTrackEntries);
                    }

                    break;
                }
            }

            for (var trk = 0; trk < maxTracks; trk++)
            {
                var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + trk * 4, 4));
                if (offset != 0 && position >= offset)
                {
                    if (position == offset)
                    {
                        return trk;
                    }

                    result = Math.Max(trk, result);
                }
            }
        }

        return result;
    }

    private int GetUnstableSectorOffset(int trackOffset, int index)
    {
        var buf = Buffer;
        var track = GetTrackNum(trackOffset);
        if (track < 0)
        {
            return -1;
        }

        var pos = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x20 + track * 4, 4));
        var num = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 4, 2));
        for (var i = 0; i < num; i++)
        {
            var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
            pos += dataSize + 0x10;
        }

        if (track == GetTrackNum(pos))
        {
            num = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 4, 2));
            for (var i = 0; i < num; i++)
            {
                var idx = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 9, 2));
                if (idx == index)
                {
                    return pos + 0x10;
                }

                var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos + 14, 2));
                pos += dataSize + 0x10;
            }
        }

        return -1;
    }

    private static bool IsValidTrackOffset(int offset) =>
        offset >= 0x20 && offset < DiskBufferSize + TrackBufferSize;

    private static string ReadD88Title(ReadOnlySpan<byte> raw)
    {
        var len = raw.IndexOf((byte)0);
        if (len < 0)
        {
            len = raw.Length;
        }

        return Encoding.ASCII.GetString(raw[..len]).TrimEnd();
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF_FFFFu;
        foreach (var b in data)
        {
            crc = (crc >> 8) ^ Crc32Table[(crc ^ b) & 0xFF];
        }

        return ~crc;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var crc = i;
            for (var b = 0; b < 8; b++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB8_8320u : crc >> 1;
            }

            table[i] = crc;
        }

        return table;
    }

    private static ushort StepCrc(ushort crc, byte data) =>
        (ushort)((crc << 8) ^ CrcCcittTable[((crc >> 8) ^ data) & 0xFF]);

    private static ushort[] BuildCrcCcittTable()
    {
        var table = new ushort[256];
        for (var i = 0; i < 256; i++)
        {
            var crc = (ushort)(i << 8);
            for (var b = 0; b < 8; b++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }

            table[i] = crc;
        }

        return table;
    }

    internal State.FloppyMediaSnapshot CaptureMediaSnapshot(State.FloppyMediaSnapshot? previous)
    {
        if (!Inserted)
        {
            return State.FloppyMediaSnapshot.Empty;
        }

        if (previous is not null &&
            previous.Inserted &&
            previous.BufferVersion == bufferVersion)
        {
            return previous;
        }

        var buf = Buffer;
        var dataLen = Math.Clamp(fileSize, 0, DiskBufferSize);
        var bufCopy = dataLen > 0 ? buf.AsSpan(0, dataLen).ToArray() : [];

        byte[]? stagingCopy = null;
        if (trimRequired)
        {
            var stagingSpan = buf.AsSpan(DiskBufferSize, TrackBufferSize);
            var lastNonZero = stagingSpan.LastIndexOfAnyExcept((byte)0);
            if (lastNonZero >= 0)
            {
                stagingCopy = stagingSpan[..(lastNonZero + 1)].ToArray();
            }
        }

        byte[]? trackCopy = null;
        if (trackData is not null)
        {
            var trackSize = Math.Clamp(GetTrackSize(), 0, TrackBufferSize);
            if (trackSize > 0)
            {
                trackCopy = trackData.AsSpan(0, trackSize).ToArray();
            }
        }

        return new State.FloppyMediaSnapshot
        {
            BufferVersion = bufferVersion,
            Inserted = true,
            OrigPath = origPath,
            DestPath = destPath,
            FileSize = fileSize,
            FileBank = fileBank,
            OrigFileSize = origFileSize,
            OrigCrc32 = origCrc32,
            TrimRequired = trimRequired,
            IsD8eImage = isD8eImage,
            Is1ddImage = is1ddImage,
            IsSolidImage = isSolidImage,
            IsFdiImage = isFdiImage,
            SolidCylinders = solidCylinders,
            SolidSides = solidSides,
            SolidSectors = solidSectors,
            SolidSectorSize = solidSectorSize,
            SolidMfm = solidMfm,
            SolidSectors2 = solidSectors2,
            SolidSectorSize2 = solidSectorSize2,
            SolidMfm2 = solidMfm2,
            FdiHeader = fdiHeader?.ToArray(),
            DiskTitle = DiskTitle,
            MediaType = MediaType,
            TwoSide = TwoSide,
            BufferData = bufCopy,
            StagingTrackData = stagingCopy,
            RawTrackData = trackCopy,
        };
    }

    internal void RestoreMediaSnapshot(State.FloppyMediaSnapshot snapshot)
    {
        if (!snapshot.Inserted)
        {
            if (Inserted)
            {
                // Eject in-memory without writing back to the host file
                Inserted = false;
                fileSize = 0;
                origPath = string.Empty;
                destPath = string.Empty;
                DiskTitle = string.Empty;
                bufferVersion++;
            }

            return;
        }

        if (Inserted && snapshot.BufferVersion > 0 && snapshot.BufferVersion == bufferVersion)
        {
            return;
        }

        var buf = Buffer;
        Array.Clear(buf, 0, buf.Length);
        if (snapshot.BufferData.Length > 0)
        {
            Array.Copy(snapshot.BufferData, 0, buf, 0, Math.Min(snapshot.BufferData.Length, DiskBufferSize));
        }

        if (snapshot.StagingTrackData is { Length: > 0 } staging)
        {
            Array.Copy(staging, 0, buf, DiskBufferSize, Math.Min(staging.Length, TrackBufferSize));
        }

        if (snapshot.RawTrackData is { Length: > 0 } rawTrack)
        {
            var trk = Track;
            Array.Clear(trk, 0, trk.Length);
            Array.Copy(rawTrack, 0, trk, 0, Math.Min(rawTrack.Length, TrackBufferSize));
        }
        else if (trackData is not null)
        {
            Array.Clear(trackData, 0, trackData.Length);
        }

        origPath = snapshot.OrigPath;
        destPath = snapshot.DestPath;
        fileSize = snapshot.FileSize;
        fileBank = snapshot.FileBank;
        origFileSize = snapshot.OrigFileSize;
        origCrc32 = snapshot.OrigCrc32;
        trimRequired = snapshot.TrimRequired;
        isD8eImage = snapshot.IsD8eImage;
        is1ddImage = snapshot.Is1ddImage;
        isSolidImage = snapshot.IsSolidImage;
        isFdiImage = snapshot.IsFdiImage;
        solidCylinders = snapshot.SolidCylinders;
        solidSides = snapshot.SolidSides;
        solidSectors = snapshot.SolidSectors;
        solidSectorSize = snapshot.SolidSectorSize;
        solidMfm = snapshot.SolidMfm;
        solidSectors2 = snapshot.SolidSectors2;
        solidSectorSize2 = snapshot.SolidSectorSize2;
        solidMfm2 = snapshot.SolidMfm2;
        fdiHeader = snapshot.FdiHeader?.ToArray();
        DiskTitle = snapshot.DiskTitle;
        MediaType = snapshot.MediaType;
        TwoSide = snapshot.TwoSide;
        Inserted = true;
        bufferVersion++;
    }

    internal void SaveDynamicState(BinaryWriter writer)
    {
        writer.Write(Inserted);
        writer.Write(Ejected);
        writer.Write(WriteProtected);
        writer.Write(Changed);
        writer.Write((int)MediaType);
        writer.Write(TwoSide);
        writer.Write(SectorCount);
        writer.Write(TrackMfm);
        writer.Write(InvalidFormat);
        writer.Write(CurrentTrack);
        writer.Write(CurrentSide);
        writer.Write(SectorSize);
        writer.Write(Id);
        writer.Write(SectorMfm);
        writer.Write(Deleted);
        writer.Write(AddrCrcError);
        writer.Write(DataCrcError);
        writer.Write((int)DriveType);
        writer.Write(DriveRpm);
        writer.Write(DriveMfm);
        writer.Write(TrackSizeOverride);
        writer.Write(CorrectTiming);
        writer.Write(IgnoreCrc);
        writer.Write(currentTrackOffset);
        writer.Write(sectorOffset);
        writer.Write(unstableOffset);
        WriteIntArray(writer, SyncPositions);
        WriteIntArray(writer, Am1Positions);
        WriteIntArray(writer, IdPositions);
        WriteIntArray(writer, DataPositions);
    }

    internal void LoadDynamicState(BinaryReader reader)
    {
        Inserted = reader.ReadBoolean();
        Ejected = reader.ReadBoolean();
        WriteProtected = reader.ReadBoolean();
        Changed = reader.ReadBoolean();
        MediaType = (FloppyMediaType)reader.ReadInt32();
        TwoSide = reader.ReadBoolean();
        SectorCount = reader.ReadInt32();
        TrackMfm = reader.ReadBoolean();
        InvalidFormat = reader.ReadBoolean();
        CurrentTrack = reader.ReadInt32();
        CurrentSide = reader.ReadInt32();
        SectorSize = reader.ReadInt32();
        reader.ReadExactly(Id);
        SectorMfm = reader.ReadBoolean();
        Deleted = reader.ReadBoolean();
        AddrCrcError = reader.ReadBoolean();
        DataCrcError = reader.ReadBoolean();
        DriveType = (FloppyMediaType)reader.ReadInt32();
        DriveRpm = reader.ReadInt32();
        DriveMfm = reader.ReadBoolean();
        TrackSizeOverride = reader.ReadInt32();
        CorrectTiming = reader.ReadBoolean();
        IgnoreCrc = reader.ReadBoolean();
        currentTrackOffset = reader.ReadInt32();
        sectorOffset = reader.ReadInt32();
        unstableOffset = reader.ReadInt32();
        ReadIntArray(reader, SyncPositions);
        ReadIntArray(reader, Am1Positions);
        ReadIntArray(reader, IdPositions);
        ReadIntArray(reader, DataPositions);
    }

    private static void WriteIntArray(BinaryWriter writer, int[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            writer.Write(values[i]);
        }
    }

    private static void ReadIntArray(BinaryReader reader, int[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadInt32();
        }
    }
}
