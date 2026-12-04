using System.Buffers.Binary;
using System.Text;

namespace Mz1500.Core.Storage;

/// <summary>
/// Result of converting a .mzt / .qdf image into a bootable .d88 floppy disk image.
/// </summary>
public sealed record BootableD88ConversionResult(
    bool Success,
    byte[]? D88Bytes,
    string Message,
    string? ProgramName = null,
    ushort LoadAddress = 0,
    ushort ExecAddress = 0,
    int PayloadSize = 0);

/// <summary>
/// Converts a single-file machine-code .mzt / .qdf / .q20 image into an IPLPRO
/// bootable 2D .d88 floppy disk image for the MZ-1500 (MZ-1E05 / MB8876).
/// Multi-file images, non-machine-code files (attribute != 0x01), and programs
/// that load additional data from QD/CMT at runtime are rejected or noted.
/// </summary>
public static class BootableD88Converter
{
    public const int SectorsPerTrack2D = 16;
    public const int SectorSize2D = 256;
    public const int Cylinders2D = 40;
    public const int Sides2D = 2;
    public const int StartLogicalSector = 48;

    private const int TotalSectors2D = Cylinders2D * Sides2D * SectorsPerTrack2D;
    private const int MaxPayloadBytes2D = (TotalSectors2D - StartLogicalSector) * SectorSize2D;

    private sealed record MztEntry(
        byte Attribute,
        string Name,
        ushort Size,
        ushort LoadAddress,
        ushort ExecAddress,
        byte[] Body);

    /// <summary>
    /// Converts the given .mzt / .qdf / .q20 / .mzf / .m12 bytes into a bootable 2D .d88 image.
    /// </summary>
    public static BootableD88ConversionResult Convert(byte[] sourceBytes, string extension, string? diskTitle = null)
    {
        byte[] mztBytes;
        var ext = extension.ToLowerInvariant();
        if (ext == ".qdf")
        {
            var qd = new QuickDiskImage();
            qd.LoadQdf(sourceBytes);
            mztBytes = qd.SaveMzt();
        }
        else if (ext is ".mzt" or ".q20" or ".mzf" or ".m12")
        {
            mztBytes = sourceBytes;
        }
        else
        {
            return new BootableD88ConversionResult(false, null, $"Unsupported file extension: {extension}");
        }

        var entries = ParseMztEntries(mztBytes);
        if (entries.Count == 0)
        {
            return new BootableD88ConversionResult(
                false,
                null,
                "No valid MZ file entries were found in this image.");
        }

        if (entries.Count > 1)
        {
            return new BootableD88ConversionResult(
                false,
                null,
                $"Multi-file images ({entries.Count} files) are not supported.\n" +
                "Only single-file machine-code programs that load in one shot can be converted to a bootable .d88.");
        }

        var entry = entries[0];
        if (entry.Attribute != 0x01)
        {
            return new BootableD88ConversionResult(
                false,
                null,
                $"Only machine-code programs (attribute 0x01) are supported (found attribute 0x{entry.Attribute:X2}).");
        }

        if (entry.Size == 0 || entry.Body.Length == 0)
        {
            return new BootableD88ConversionResult(false, null, "The program body is empty.");
        }

        if (entry.Body.Length > MaxPayloadBytes2D)
        {
            return new BootableD88ConversionResult(
                false,
                null,
                $"Program size ({entry.Body.Length} bytes) exceeds 2D disk capacity ({MaxPayloadBytes2D} bytes).");
        }

        if (entry.LoadAddress is < 0x1200 or >= 0xCE00 || entry.LoadAddress + entry.Body.Length > 0xCE00)
        {
            return new BootableD88ConversionResult(
                false,
                null,
                $"Load range {entry.LoadAddress:X4}h-{entry.LoadAddress + entry.Body.Length - 1:X4}h overlaps the IPL/EXT ROM or work area (supported: 1200h-CDFFh).");
        }

        var title = string.IsNullOrWhiteSpace(diskTitle) ? entry.Name : diskTitle;
        var d88Bytes = BuildBootable2dD88(entry, title);

        return new BootableD88ConversionResult(
            true,
            d88Bytes,
            $"Converted '{entry.Name}' ({entry.Body.Length} bytes, load {entry.LoadAddress:X4}h, exec {entry.ExecAddress:X4}h).",
            entry.Name,
            entry.LoadAddress,
            entry.ExecAddress,
            entry.Body.Length);
    }

    private static byte[] BuildBootable2dD88(MztEntry entry, string diskTitle)
    {
        var raw = new byte[TotalSectors2D * SectorSize2D];

        // Logical sector 0 (Track 0 -> D88 C=0, H=1, R=1): EXT.ROM / MZDiskExplorer IPLPRO record.
        raw[0x00] = 0x03;
        "IPLPRO"u8.CopyTo(raw.AsSpan(0x01));

        var cleanName = new string(entry.Name.Where(c => c is >= ' ' and <= '~').Take(10).ToArray());
        if (string.IsNullOrEmpty(cleanName))
        {
            cleanName = "PROGRAM";
        }

        Encoding.ASCII.GetBytes(cleanName).CopyTo(raw, 0x07);
        raw[0x07 + cleanName.Length] = 0x0D;

        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(0x14, 2), entry.Size);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(0x16, 2), entry.LoadAddress);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(0x18, 2), entry.ExecAddress);
        raw[0x1D] = 0xFF; // Master disk flag (MZDiskExplorer PutBoot)
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(0x1E, 2), StartLogicalSector);

        // Logical sector 15 (Track 0 -> D88 C=0, H=1, R=16): MZ 2D40 allocation bitmap.
        var payloadSectors = (entry.Body.Length + SectorSize2D - 1) / SectorSize2D;
        var bitmapOffset = 15 * SectorSize2D;
        raw[bitmapOffset + 0] = 0x01; // volume number
        raw[bitmapOffset + 1] = StartLogicalSector;
        BinaryPrimitives.WriteUInt16LittleEndian(
            raw.AsSpan(bitmapOffset + 2, 2),
            (ushort)(StartLogicalSector + payloadSectors));
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(bitmapOffset + 4, 2), TotalSectors2D);
        raw[bitmapOffset + 255] = 0x00; // 1 sector (256 B) per cluster
        for (var i = StartLogicalSector; i < StartLogicalSector + payloadSectors; i++)
        {
            raw[bitmapOffset + i / 8] |= (byte)(1 << (i % 8));
        }

        // Logical sectors 16..23 (Track 1 -> D88 C=0, H=0, R=1..8): empty 2D directory marker.
        raw[16 * SectorSize2D] = 0x80;

        // Logical sector 48+: program payload (avoids overwriting bitmap/directory).
        entry.Body.CopyTo(raw, StartLogicalSector * SectorSize2D);

        // MZ-1500 (MB8876 active-low data bus without inverter) expects bitwise-inverted sector data.
        for (var i = 0; i < raw.Length; i++)
        {
            raw[i] = (byte)~raw[i];
        }

        var safeTitle = new string(diskTitle.Where(c => c is >= ' ' and <= '~').Take(16).ToArray());
        if (string.IsNullOrEmpty(safeTitle))
        {
            safeTitle = "MZ1500DISK";
        }

        var d88 = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
        d88.Open(FloppyDiskImage.CreateBlankD88Bytes(FloppyMediaType.Media2D, safeTitle), ".d88");

        for (var c = 0; c < Cylinders2D; c++)
        {
            for (var h = 0; h < Sides2D; h++)
            {
                d88.FormatTrack(c, h);
                // Standard MZ-1500 D88 layout (mz1500.exe & MZDiskExplorer): logical track t sits at C=t/2, H=1-(t%2).
                var logicalTrack = c * 2 + (1 - h);
                for (var s = 0; s < SectorsPerTrack2D; s++)
                {
                    d88.InsertSector(
                        (byte)c,
                        (byte)h,
                        (byte)(s + 1),
                        1,
                        deleted: false,
                        dataCrcError: false,
                        fillData: 0xFF,
                        length: SectorSize2D);

                    var baseOffset = (logicalTrack * SectorsPerTrack2D + s) * SectorSize2D;
                    for (var b = 0; b < SectorSize2D; b++)
                    {
                        d88.WriteSectorByte(b, raw[baseOffset + b]);
                    }
                }
            }
        }

        d88.SyncBuffer();
        return d88.ToD88Bytes();
    }

    private static List<MztEntry> ParseMztEntries(byte[] data)
    {
        var entries = new List<MztEntry>();
        var pos = 0;
        while (pos + 128 <= data.Length)
        {
            var attr = data[pos];
            var rawName = data.AsSpan(pos + 1, 17);
            var endIdx = rawName.IndexOf((byte)0x0D);
            if (endIdx < 0)
            {
                endIdx = rawName.IndexOf((byte)0x00);
            }

            if (endIdx < 0)
            {
                endIdx = rawName.Length;
            }

            var name = Encoding.ASCII.GetString(rawName[..endIdx]).Trim();
            var size = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 0x12, 2));
            var load = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 0x14, 2));
            var exec = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 0x16, 2));

            pos += 128;
            var available = Math.Min(size, Math.Max(0, data.Length - pos));
            var body = new byte[size];
            if (available > 0)
            {
                Array.Copy(data, pos, body, 0, available);
            }

            pos += available;
            entries.Add(new MztEntry(attr, name, size, load, exec, body));
        }

        return entries;
    }
}
