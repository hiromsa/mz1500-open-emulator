using System.Text;

namespace Mz1500.Core.Storage;

/// <summary>
/// Block structured image of a Quick Disk cartridge.
/// The image is held in a 65536 entry buffer where each entry is either a data
/// byte (0x00-0xFF) or a control marker: <see cref="DataBreak"/> (block
/// boundary) or <see cref="DataEmpty"/> (unrecorded area). A .qdf file is
/// parsed into this structure, a .mzt tape image is converted by synthesizing
/// the block structure. Ported from the reference implementation
/// (Common Source Code Project, quickdisk.cpp).
/// </summary>
public sealed class QuickDiskImage
{
    public const int BufferSize = 0x10000;
    public const int MztHeaderSize = 128;
    public const int InfoBlockSize = 64;
    public const int QdfFileSize = 0x14010;

    public const ushort DataSync = 0x16;
    public const ushort DataMark = 0xA5;
    public const ushort DataCrc = 0xFF;
    public const ushort DataBreak = 0x100;
    public const ushort DataEmpty = 0x101;

    public const int HeaderBlockId = 0;
    public const int DataBlockId = 5;
    public const int BsdHeaderBlockId = 2;
    public const int BsdDataBlockId = 3;
    public const int BsdDataBlockIdLast = 7;
    public const int BsdDataBlockSize = 1026;
    public const int BsdAttributeId = 3;

    private const string QdfSignature = "-QD format-";
    private const int QdfDataOffset = 2700;
    private const int QdfFirstGapSize = 2032 + 2793;
    private const int QdfBlockFileGapSize = 2793;
    private const int QdfBlockGapSize = 254;

    private readonly ushort[] buffer = new ushort[BufferSize];
    private int writeIndex;

    internal int BufferVersion { get; private set; } = 1;

    /// <summary>Raw block buffer: data bytes and control markers.</summary>
    public ushort[] Buffer => buffer;

    /// <summary>
    /// Number of damaged (non data mark) blocks seen while loading a raw
    /// image. Zero for cleanly generated images.
    /// </summary>
    public int DamagedBlockCount { get; private set; }

    /// <summary>File offset of the last damaged block (diagnostics).</summary>
    public int LastDamagedBlockOffset { get; private set; } = -1;

    /// <summary>
    /// Block count recorded in the block file (directory). Counts the blocks
    /// after the leading block file; valid only after loading an image.
    /// </summary>
    public int BlockCount => buffer[4];

    /// <summary>True when the buffer was modified after loading (write back required).</summary>
    public bool Modified { get; set; }

    /// <summary>Clears the buffer to the unrecorded state.</summary>
    public void Clear()
    {
        buffer.AsSpan().Fill(DataEmpty);
        writeIndex = 0;
        Modified = false;
        DamagedBlockCount = 0;
        LastDamagedBlockOffset = -1;
        BufferVersion++;
    }

    /// <summary>
    /// Writes one entry at the given position, mirroring WRITE_BUFFER of the
    /// reference implementation: writes past the end of the buffer are ignored
    /// and <see cref="Modified"/> is set only when the content changes.
    /// Returns the position of the next entry.
    /// </summary>
    public int WriteEntry(int position, ushort value)
    {
        if (position < BufferSize)
        {
            if (buffer[position] != value)
            {
                buffer[position] = value;
                Modified = true;
                BufferVersion++;
            }

            position++;
        }

        return position;
    }

    /// <summary>
    /// Loads a raw .qdf disk image. The scan starts at byte 2700 (media gap);
    /// the image signature at the file top is not used, as in the reference.
    /// </summary>
    public void LoadQdf(ReadOnlySpan<byte> image)
    {
        Clear();

        var reader = new QdfReader(image) { Position = QdfDataOffset };
        var blockFilePending = true;
        writeIndex = 0;
        buffer[writeIndex++] = DataBreak;

        int data;
        while ((data = reader.ReadByte()) != -1)
        {
            // Skip the BiSync bytes at the block top.
            do
            {
                data = reader.ReadByte();
            }
            while (data == DataSync);

            if (data == 0)
            {
                continue; // garbage BiSync data
            }

            if (data == -1)
            {
                break; // end of image reached while skipping
            }

            if (data != DataMark)
            {
                ParseAbnormalBlock(ref reader, data);
            }
            else
            {
                ParseNormalBlock(ref reader, data, ref blockFilePending);

                // Skip the BiSync bytes at the block end and mark the unrecorded
                // gap that follows (only for blocks with a valid data mark).
                do
                {
                    data = reader.ReadByte();
                }
                while (data == DataSync);

                buffer[writeIndex] = DataEmpty;
            }
        }
    }

    /// <summary>
    /// Parses a block whose data mark was damaged. Collects the block contents
    /// until a run of BiSync bytes followed by a gap byte, validates the CRC
    /// and appends a recovered 0x16 byte when the CRC fails (BiSync byte loss).
    /// </summary>
    private void ParseAbnormalBlock(ref QdfReader reader, int firstByte)
    {
        DamagedBlockCount++;
        LastDamagedBlockOffset = reader.Position - 1;

        var temp = new ushort[BufferSize - 1];
        var tempIndex = 0;
        var syncTopIndex = 0;
        var syncRun = 0;
        var syncRunPrevious = 0;
        temp[tempIndex++] = (ushort)firstByte;

        int data;
        while ((data = reader.ReadByte()) != -1)
        {
            if (data == DataSync)
            {
                if (syncRun == 0)
                {
                    syncTopIndex = tempIndex;
                }

                syncRun++;
            }
            else
            {
                syncRunPrevious = syncRun;
                syncRun = 0;
            }

            if (syncRunPrevious >= 4 && syncRun == 0 && data == 0x00)
            {
                // Block end detected: trim the trailing BiSync run and check the CRC.
                var dataSize = syncTopIndex;
                tempIndex = syncTopIndex;
                if (dataSize >= 2)
                {
                    var storedCrc = (ushort)(temp[tempIndex - 2] + (temp[tempIndex - 1] << 8));
                    var calculatedCrc = CalculateCrc(temp.AsSpan(0, dataSize - 2));
                    if (calculatedCrc != storedCrc)
                    {
                        // CRC mismatch caused by a lost BiSync byte: try with one more 0x16.
                        temp[tempIndex++] = DataSync;
                        dataSize++;
                    }
                }

                Append(DataSync);
                Append(DataSync);
                for (var i = 0; i < dataSize; i++)
                {
                    Append(temp[i]);
                }

                Append(DataSync);
                Append(DataSync);
                Append(DataBreak);
                return;
            }

            temp[tempIndex++] = (ushort)data;
            if (tempIndex > BufferSize - 2)
            {
                break;
            }
        }
    }

    /// <summary>Parses a block that starts with a valid data mark (0xA5).</summary>
    private void ParseNormalBlock(ref QdfReader reader, int dataMark, ref bool blockFilePending)
    {
        Append(DataSync);
        Append(DataSync);

        if (blockFilePending)
        {
            // The first block is the block file (directory): mark, block count, CRC.
            for (var i = 0; i < 4; i++)
            {
                Append(dataMark);
                dataMark = reader.ReadByte();
            }

            blockFilePending = false;
        }
        else
        {
            Append(dataMark); // data mark
            Append(reader.ReadByte()); // block flag
            var dataSize = reader.ReadByte();
            Append(dataSize); // data size (L)
            dataSize |= reader.ReadByte() << 8;
            Append(dataSize >> 8); // data size (H)
            for (var i = 0; i < dataSize; i++)
            {
                Append(reader.ReadByte()); // data
            }

            Append(reader.ReadByte()); // CRC (L)
            Append(reader.ReadByte()); // CRC (H)
        }

        Append(DataSync);
        Append(DataSync);
        Append(DataBreak);
    }

    /// <summary>
    /// Loads a .mzt tape image (128 byte headers concatenated with bodies) and
    /// synthesizes the quick disk block structure.
    /// </summary>
    public void LoadMzt(ReadOnlySpan<byte> image)
    {
        Clear();

        // Create the block file (directory); its count entry is patched for
        // every block appended below.
        Append(DataBreak);
        Append(DataSync);
        Append(DataSync);
        Append(DataMark);
        var blockCountIndex = writeIndex;
        Append(0);
        Append(DataCrc);
        Append(DataCrc);
        Append(DataSync);
        Append(DataSync);
        Append(DataBreak);

        var position = 0;
        var remaining = image.Length;
        var numBlocks = 0;

        while (remaining >= MztHeaderSize)
        {
            var header = image.Slice(position, MztHeaderSize);
            position += MztHeaderSize;
            remaining -= MztHeaderSize;

            var size = header[0x12] | (header[0x13] << 8);
            // The reference reads the body into a work buffer, so a truncated
            // body is zero filled beyond the end of the file.
            var body = image.Slice(position, Math.Min(size, Math.Max(0, remaining)));
            position += size;
            remaining -= size;

            // Information block (file header, 64 bytes).
            buffer[blockCountIndex] = (ushort)++numBlocks;
            Append(DataSync);
            Append(DataSync);
            Append(DataMark);
            Append(header[0] != BsdAttributeId ? HeaderBlockId : BsdHeaderBlockId);
            Append(InfoBlockSize);
            Append(0);
            Append(header[0]); // attribute
            for (var i = 0; i < 17; i++)
            {
                Append(header[1 + i]); // file name
            }

            Append(header[0x3E]); // lock
            Append(header[0x3F]); // secret
            Append(header[0x12]); // file size
            Append(header[0x13]);
            Append(header[0x14]); // load address
            Append(header[0x15]);
            Append(header[0x16]); // exec address
            Append(header[0x17]);
            for (var i = 26; i < InfoBlockSize; i++)
            {
                Append(0); // comment
            }

            Append(DataCrc);
            Append(DataCrc);
            Append(DataSync);
            Append(DataSync);
            Append(DataBreak);

            if (header[0] != BsdAttributeId)
            {
                // Data block.
                buffer[blockCountIndex] = (ushort)++numBlocks;
                Append(DataSync);
                Append(DataSync);
                Append(DataMark);
                Append(DataBlockId);
                Append(size & 0xFF);
                Append(size >> 8);
                for (var i = 0; i < size; i++)
                {
                    Append(BodyByte(body, i));
                }

                Append(DataCrc);
                Append(DataCrc);
                Append(DataSync);
                Append(DataSync);
                Append(DataBreak);
            }
            else
            {
                // BSD data: split into blocks of 1026 bytes, the last one is
                // flagged as the final block of the file.
                var chunkStart = 0;
                int flagIndex;
                do
                {
                    buffer[blockCountIndex] = (ushort)++numBlocks;
                    Append(DataSync);
                    Append(DataSync);
                    Append(DataMark);
                    flagIndex = writeIndex;
                    Append(BsdDataBlockId);
                    Append(BsdDataBlockSize & 0xFF);
                    Append(BsdDataBlockSize >> 8);
                    for (var i = 0; i < BsdDataBlockSize; i++)
                    {
                        Append(BodyByte(body, chunkStart + i));
                    }

                    Append(DataCrc);
                    Append(DataCrc);
                    Append(DataSync);
                    Append(DataSync);
                    Append(DataBreak);
                    chunkStart += BsdDataBlockSize;
                }
                while (chunkStart < size);

                buffer[flagIndex] = BsdDataBlockIdLast;
            }
        }
    }

    /// <summary>Extracts the recorded files as a .mzt tape image.</summary>
    public byte[] SaveMzt()
    {
        var output = new MemoryStream();
        var blockCount = buffer[4];
        var position = 10;
        var header = new byte[MztHeaderSize];
        var bsdBuffer = new byte[0x10000];
        var bsdTotal = 0;
        var lastBsd = false;

        for (var i = 0; i < blockCount; i++)
        {
            if (position >= BufferSize || buffer[position] == DataEmpty)
            {
                break;
            }

            var bsdId = buffer[position + 3] & 7;
            var id = buffer[position + 3] & 1;
            var size = buffer[position + 4] | (buffer[position + 5] << 8);
            position += 6;

            if (id == HeaderBlockId)
            {
                if (lastBsd)
                {
                    // Flush the BSD file accumulated so far.
                    header[0x13] = (byte)(bsdTotal >> 8);
                    header[0x12] = (byte)bsdTotal;
                    output.Write(header, 0, MztHeaderSize);
                    output.Write(bsdBuffer, 0, bsdTotal);
                    lastBsd = false;
                }

                Array.Clear(header);
                header[0x00] = (byte)buffer[position + 0]; // attribute
                for (var n = 1; n <= 17; n++)
                {
                    header[n] = (byte)buffer[position + n]; // file name
                }

                header[0x3E] = (byte)buffer[position + 18]; // lock
                header[0x3F] = (byte)buffer[position + 19]; // secret
                header[0x12] = (byte)buffer[position + 20]; // file size
                header[0x13] = (byte)buffer[position + 21];
                header[0x14] = (byte)buffer[position + 22]; // load address
                header[0x15] = (byte)buffer[position + 23];
                header[0x16] = (byte)buffer[position + 24]; // exec address
                header[0x17] = (byte)buffer[position + 25];

                if (bsdId != BsdHeaderBlockId)
                {
                    output.Write(header, 0, MztHeaderSize);
                }
                else
                {
                    // BSD file: hold the header until the data blocks are complete.
                    bsdTotal = 0;
                }
            }
            else
            {
                if (bsdId == BsdDataBlockId || bsdId == BsdDataBlockIdLast)
                {
                    var copyLength = Math.Min(size, bsdBuffer.Length - bsdTotal);
                    for (var n = 0; n < copyLength; n++)
                    {
                        bsdBuffer[bsdTotal + n] = (byte)buffer[position + n];
                    }

                    bsdTotal += size;
                    if (bsdId == BsdDataBlockIdLast)
                    {
                        lastBsd = true;
                    }
                }
                else
                {
                    for (var n = 0; n < size; n++)
                    {
                        output.WriteByte((byte)buffer[position + n]);
                    }
                }
            }

            // Skip the data, CRC, BiSync and break entries of this block.
            position += size + 5;
        }

        if (lastBsd)
        {
            header[0x13] = (byte)(bsdTotal >> 8);
            header[0x12] = (byte)bsdTotal;
            output.Write(header, 0, MztHeaderSize);
            output.Write(bsdBuffer, 0, bsdTotal);
        }

        return output.ToArray();
    }

    /// <summary>
    /// Serializes the block buffer as a raw .qdf image. Block CRCs are
    /// recalculated over the payload (data mark to the end of the data).
    /// </summary>
    public byte[] SaveQdf()
    {
        var output = new MemoryStream(QdfFileSize);
        var fileSize = 0;
        var blockFile = true;

        // Image header and the media top gap before the block file area.
        output.Write(Encoding.ASCII.GetBytes(QdfSignature));
        for (var i = 0; i < 5; i++)
        {
            output.WriteByte(0xFF);
        }

        fileSize = 16;
        for (var i = 0; i < QdfFirstGapSize; i++)
        {
            output.WriteByte(0);
            fileSize++;
        }

        var temp = new ushort[BufferSize - 1];
        var position = 0;
        while (true)
        {
            position++;
            if (position >= BufferSize)
            {
                break;
            }

            if (buffer[position] == DataEmpty && fileSize <= QdfFileSize)
            {
                break;
            }

            // Collect one block (without the break marker).
            var tempSize = 0;
            while (position < BufferSize && buffer[position] != DataBreak)
            {
                temp[tempSize++] = buffer[position++];
            }

            if (position >= BufferSize)
            {
                break; // garbage block at the end of the buffer
            }

            if ((temp[0] != DataSync && temp[1] != DataSync) || tempSize < 5)
            {
                continue;
            }

            // Recalculate the CRC over the payload (data mark .. data end).
            var crc = tempSize >= 6 ? CalculateCrc(temp.AsSpan(2, tempSize - 6)) : 0;
            temp[tempSize - 4] = (ushort)(crc & 0xFF);
            temp[tempSize - 3] = (ushort)(crc >> 8);

            // Leading and trailing BiSync runs plus the send break gap.
            for (var i = 0; i < 8; i++)
            {
                output.WriteByte((byte)DataSync);
                fileSize++;
            }

            for (var i = 0; i < tempSize; i++)
            {
                output.WriteByte((byte)temp[i]);
                fileSize++;
            }

            for (var i = 0; i < 4; i++)
            {
                output.WriteByte((byte)DataSync);
                fileSize++;
            }

            var gapSize = blockFile ? QdfBlockFileGapSize : QdfBlockGapSize;
            blockFile = false;
            for (var i = 0; i < gapSize; i++)
            {
                output.WriteByte(0);
                fileSize++;
            }
        }

        // Fill the image up to the fixed media size.
        while (fileSize < QdfFileSize)
        {
            output.WriteByte(0);
            fileSize++;
        }

        return output.ToArray();
    }

    /// <summary>
    /// Builds a blank QDF cartridge image (81,936 bytes). When <paramref name="formatted"/>
    /// is true (default), writes a valid 0-file block file so BASIC / QDIO Write work at once.
    /// </summary>
    public static byte[] CreateBlankQdfBytes(bool formatted = true)
    {
        var image = new QuickDiskImage();
        image.Clear();
        if (!formatted)
        {
            var raw = new byte[QdfFileSize];
            Encoding.ASCII.GetBytes(QdfSignature).CopyTo(raw, 0);
            for (var i = QdfSignature.Length; i < 16; i++)
            {
                raw[i] = 0xFF;
            }
            return raw;
        }

        image.Append(DataBreak);
        image.Append(DataSync);
        image.Append(DataSync);
        image.Append(DataMark); // data mark ($A5)
        image.Append(0); // block count = 0
        image.Append(0); // CRC low placeholder (SaveQdf recalculates)
        image.Append(0); // CRC high placeholder
        image.Append(DataSync);
        image.Append(DataSync);
        image.Append(DataBreak);
        return image.SaveQdf();
    }

    /// <summary>CRC-16/ARC: reflected polynomial 0xA001, initial value 0.</summary>
    public static ushort CalculateCrc(ReadOnlySpan<ushort> entries)
    {
        ushort crc = 0;
        foreach (var entry in entries)
        {
            crc ^= entry;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
        }

        return crc;
    }

    private void Append(int value)
    {
        if (writeIndex < BufferSize)
        {
            buffer[writeIndex++] = (ushort)value;
        }
    }

    private static ushort BodyByte(ReadOnlySpan<byte> body, int index) =>
        (ushort)(index < body.Length ? body[index] : 0);

    /// <summary>Byte reader over a raw image; ReadByte returns -1 at the end.</summary>
    private ref struct QdfReader
    {
        private readonly ReadOnlySpan<byte> image;
        public int Position;

        public QdfReader(ReadOnlySpan<byte> image)
        {
            this.image = image;
            Position = 0;
        }

        public int ReadByte() => Position < image.Length ? image[Position++] : -1;
    }

    internal State.QuickDiskMediaSnapshot CaptureSnapshot(string? filePath, bool isInserted, bool isProtected)
    {
        if (!isInserted)
        {
            return State.QuickDiskMediaSnapshot.Empty;
        }

        var copy = new ushort[BufferSize];
        Array.Copy(buffer, copy, BufferSize);
        return new State.QuickDiskMediaSnapshot(
            BufferVersion,
            filePath,
            isInserted: true,
            isProtected: isProtected,
            writeIndex: writeIndex,
            damagedBlockCount: DamagedBlockCount,
            lastDamagedBlockOffset: LastDamagedBlockOffset,
            modified: Modified,
            buffer: copy);
    }

    internal void RestoreSnapshot(State.QuickDiskMediaSnapshot snapshot)
    {
        if (!snapshot.IsInserted)
        {
            Clear();
            return;
        }

        Array.Copy(snapshot.Buffer, buffer, Math.Min(snapshot.Buffer.Length, BufferSize));
        if (snapshot.Buffer.Length < BufferSize)
        {
            buffer.AsSpan(snapshot.Buffer.Length).Fill(DataEmpty);
        }

        writeIndex = snapshot.WriteIndex;
        DamagedBlockCount = snapshot.DamagedBlockCount;
        LastDamagedBlockOffset = snapshot.LastDamagedBlockOffset;
        Modified = snapshot.Modified;
        BufferVersion++;
    }
}




