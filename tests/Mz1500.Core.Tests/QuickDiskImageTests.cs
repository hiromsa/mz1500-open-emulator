using System.Text;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the quick disk block image (QDF/MZT conversion).
/// Tests that use the sample files are skipped silently when the qdfsample
/// directory is not available (the samples are not part of the repository).
/// </summary>
public class QuickDiskImageTests
{
    private static readonly string SampleDirectory = FindSampleDirectory();

    public static bool SamplesAvailable =>
        File.Exists(Path.Combine(SampleDirectory, "sample.qdf")) &&
        File.Exists(Path.Combine(SampleDirectory, "sample.MZT"));

    [Fact]
    public void CalculateCrc_MatchesCrc16ArcCheckValue()
    {
        // Known CRC-16/ARC check value for the ASCII digits "123456789".
        var entries = "123456789".Select(c => (ushort)c).ToArray();

        Assert.Equal((ushort)0xBB3D, QuickDiskImage.CalculateCrc(entries));
    }

    [Fact]
    public void WriteEntry_MarksImageModifiedOnlyWhenContentChanges()
    {
        var image = new QuickDiskImage();
        image.Clear();
        Assert.False(image.Modified);

        var next = image.WriteEntry(0, QuickDiskImage.DataBreak);
        Assert.Equal(1, next);
        Assert.True(image.Modified);

        image.Modified = false;
        image.WriteEntry(0, QuickDiskImage.DataBreak); // same value: no change
        Assert.False(image.Modified);

        // Writes past the end of the buffer are ignored.
        Assert.Equal(QuickDiskImage.BufferSize, image.WriteEntry(QuickDiskImage.BufferSize, 0));
    }

    [Fact]
    public void CreateBlankQdfBytes_FormattedContainsValidZeroFileBlockFile()
    {
        var qdf = QuickDiskImage.CreateBlankQdfBytes(formatted: true);
        Assert.Equal(QuickDiskImage.QdfFileSize, qdf.Length);
        Assert.Equal("-QD format-", Encoding.ASCII.GetString(qdf, 0, 11));

        var image = new QuickDiskImage();
        image.LoadQdf(qdf);
        Assert.Equal(0, image.DamagedBlockCount);
        Assert.Equal(0, image.BlockCount);
        Assert.Equal(QuickDiskImage.DataBreak, image.Buffer[0]);
        Assert.Equal(QuickDiskImage.DataMark, image.Buffer[3]);
        Assert.Equal(QuickDiskImage.DataEmpty, image.Buffer[10]);

        var resaved = image.SaveQdf();
        Assert.Equal(qdf, resaved);
    }

    [Fact]
    public void CreateBlankQdfBytes_UnformattedContainsHeaderOnly()
    {
        var qdf = QuickDiskImage.CreateBlankQdfBytes(formatted: false);
        Assert.Equal(QuickDiskImage.QdfFileSize, qdf.Length);
        Assert.Equal("-QD format-", Encoding.ASCII.GetString(qdf, 0, 11));
        for (var i = 11; i < 16; i++)
        {
            Assert.Equal(0xFF, qdf[i]);
        }

        Assert.All(qdf.Skip(16), b => Assert.Equal(0, b));
    }

    [Fact]
    public void LoadMzt_SynthesizesBlockFileAndBlocks()
    {
        var body = Enumerable.Range(0, 0x100).Select(i => (byte)i).ToArray();
        var mzt = BuildMzt((0x01, "TEST", 0x1200, 0x1500, body));

        var image = new QuickDiskImage();
        image.LoadMzt(mzt);

        var buffer = image.Buffer;

        // Block file: BREAK | SYNC SYNC | MARK | count | CRC CRC | SYNC SYNC | BREAK.
        Assert.Equal(QuickDiskImage.DataBreak, buffer[0]);
        Assert.Equal(QuickDiskImage.DataSync, buffer[1]);
        Assert.Equal(QuickDiskImage.DataSync, buffer[2]);
        Assert.Equal(QuickDiskImage.DataMark, buffer[3]);
        Assert.Equal(2u, buffer[4]); // one information block + one data block
        Assert.Equal(QuickDiskImage.DataBreak, buffer[9]);
        Assert.Equal(2, image.BlockCount);

        // Information block starts at index 10; its 64 byte payload at 16.
        Assert.Equal(QuickDiskImage.DataSync, buffer[10]);
        Assert.Equal(QuickDiskImage.DataMark, buffer[12]);
        Assert.Equal(QuickDiskImage.HeaderBlockId, buffer[13]);
        Assert.Equal(QuickDiskImage.InfoBlockSize, buffer[14]);
        Assert.Equal(0x01u, buffer[16]); // attribute
        Assert.Equal((ushort)'T', buffer[17]); // file name
        Assert.Equal(0x00u, buffer[16 + 20]); // file size L (0x100)
        Assert.Equal(0x01u, buffer[16 + 21]); // file size H
        Assert.Equal(0x00u, buffer[16 + 22]); // load address L (0x1200)
        Assert.Equal(0x12u, buffer[16 + 23]); // load address H
        Assert.Equal(0x00u, buffer[16 + 24]); // exec address L (0x1500)
        Assert.Equal(0x15u, buffer[16 + 25]); // exec address H

        // Data block follows the 75 entry information block, body is contiguous.
        var dataBlockStart = 10 + 75;
        Assert.Equal(QuickDiskImage.DataMark, buffer[dataBlockStart + 2]);
        Assert.Equal(QuickDiskImage.DataBlockId, buffer[dataBlockStart + 3]);
        Assert.Equal(0x00u, buffer[dataBlockStart + 4]); // size L
        Assert.Equal(0x01u, buffer[dataBlockStart + 5]); // size H
        for (var i = 0; i < body.Length; i++)
        {
            Assert.Equal(body[i], buffer[dataBlockStart + 6 + i]);
        }

        Assert.Equal(QuickDiskImage.DataBreak, buffer[dataBlockStart + 6 + body.Length + 4]);
        Assert.Equal(QuickDiskImage.DataEmpty, buffer[dataBlockStart + 6 + body.Length + 5]);
    }

    [Fact]
    public void LoadMzt_BsdFileIsSplitIntoBlocksOf1026Bytes()
    {
        var body = Enumerable.Range(0, 2000).Select(i => (byte)(i & 0xFF)).ToArray();
        var mzt = BuildMzt((0x03, "BSD", 0x0000, 0x0000, body));

        var image = new QuickDiskImage();
        image.LoadMzt(mzt);

        // One information block (id 2) + two BSD data blocks (ids 3 and 7).
        Assert.Equal(3, image.BlockCount);

        // Saving back merges the BSD blocks: the file size is padded up to a
        // multiple of 1026, as in the reference implementation.
        var saved = image.SaveMzt();
        var files = ParseMzt(saved);
        Assert.Single(files);
        Assert.Equal(2052, files[0].Size);
        Assert.Equal(body, files[0].Body[..2000]);
        Assert.All(files[0].Body[2000..], value => Assert.Equal(0, value));
    }

    [Fact]
    public void MztToQdfRoundTrip_PreservesTheTapeImage()
    {
        var loader = Enumerable.Range(0, 0x2000).Select(i => (byte)(i * 7)).ToArray();
        var program = Enumerable.Range(0, 0x3000).Select(i => (byte)(i * 13)).ToArray();
        var mzt = BuildMzt(
            (0x01, "LOADER", 0xB000, 0xB000, loader),
            (0x01, "PROGRAM", 0x1200, 0x3700, program));

        var image = new QuickDiskImage();
        image.LoadMzt(mzt);
        Assert.Equal(4, image.BlockCount);

        var qdf = image.SaveQdf();
        Assert.Equal(QuickDiskImage.QdfFileSize, qdf.Length);
        Assert.Equal("-QD format-", Encoding.ASCII.GetString(qdf, 0, 11));

        var reloaded = new QuickDiskImage();
        reloaded.LoadQdf(qdf);
        Assert.Equal(4, reloaded.BlockCount);
        Assert.True(reloaded.DamagedBlockCount == 0,
            $"damaged block at file offset 0x{reloaded.LastDamagedBlockOffset:X}");
        Assert.Equal(mzt, reloaded.SaveMzt()); // byte identical round trip
    }

    [Fact]
    public void LoadQdf_ParsesTheSampleDiskAndMatchesTheSampleTape()
    {
        if (!SamplesAvailable)
        {
            return; // sample files not present in this environment
        }

        var qdf = File.ReadAllBytes(Path.Combine(SampleDirectory, "sample.qdf"));
        Assert.Equal(QuickDiskImage.QdfFileSize, qdf.Length);

        var image = new QuickDiskImage();
        image.LoadQdf(qdf);

        // Directory records 4 blocks: two information blocks + two data blocks.
        Assert.Equal(4, image.BlockCount);

        // The block file CRC stored in the sample image validates the CRC
        // implementation against real data: the payload A5 04 has the CRC value
        // 0x937A, stored little endian as the byte pair 7A 93.
        Assert.Equal((ushort)0x937A, QuickDiskImage.CalculateCrc(new ushort[] { 0xA5, 0x04 }));

        var parsed = ParseMzt(image.SaveMzt());
        var reference = ParseMzt(File.ReadAllBytes(Path.Combine(SampleDirectory, "sample.MZT")));
        Assert.Equal(reference.Count, parsed.Count);

        // The names recorded in the two sample captures differ for the first
        // file ("GALAGA PCG" in the disk image, "GALAGA DATA" on the tape);
        // the extracted names follow the disk image, which is the source here.
        Assert.Equal("GALAGA PCG", parsed[0].Name);
        Assert.Equal(reference[1].Name, parsed[1].Name);

        for (var i = 0; i < reference.Count; i++)
        {
            Assert.Equal(reference[i].Attribute, parsed[i].Attribute);
            Assert.Equal(reference[i].Size, parsed[i].Size);
            Assert.Equal(reference[i].LoadAddress, parsed[i].LoadAddress);
            Assert.Equal(reference[i].ExecAddress, parsed[i].ExecAddress);
            Assert.Equal(reference[i].Body, parsed[i].Body);
        }
    }

    private static byte[] BuildMzt(
        params (byte Attribute, string Name, ushort LoadAddress, ushort ExecAddress, byte[] Body)[] files)
    {
        using var stream = new MemoryStream();
        foreach (var file in files)
        {
            var header = new byte[QuickDiskImage.MztHeaderSize];
            header[0] = file.Attribute;
            var name = Encoding.ASCII.GetBytes(file.Name);
            Array.Copy(name, 0, header, 1, name.Length);
            header[0x12] = (byte)file.Body.Length;
            header[0x13] = (byte)(file.Body.Length >> 8);
            header[0x14] = (byte)file.LoadAddress;
            header[0x15] = (byte)(file.LoadAddress >> 8);
            header[0x16] = (byte)file.ExecAddress;
            header[0x17] = (byte)(file.ExecAddress >> 8);
            stream.Write(header, 0, header.Length);
            stream.Write(file.Body, 0, file.Body.Length);
        }

        return stream.ToArray();
    }

    private static List<(byte Attribute, string Name, int Size, int LoadAddress, int ExecAddress, byte[] Body)>
        ParseMzt(byte[] mzt)
    {
        var files = new List<(byte, string, int, int, int, byte[])>();
        var position = 0;
        while (position + QuickDiskImage.MztHeaderSize <= mzt.Length)
        {
            var attribute = mzt[position];
            var nameBytes = mzt[(position + 1)..(position + 18)];
            var terminator = Array.IndexOf(nameBytes, (byte)0x0D);
            if (terminator < 0)
            {
                terminator = nameBytes.Length;
            }

            var name = Encoding.ASCII.GetString(nameBytes, 0, terminator).TrimEnd('\0');
            var size = mzt[position + 0x12] | (mzt[position + 0x13] << 8);
            var load = mzt[position + 0x14] | (mzt[position + 0x15] << 8);
            var exec = mzt[position + 0x16] | (mzt[position + 0x17] << 8);
            var body = mzt[(position + 0x80)..(position + 0x80 + size)];
            files.Add((attribute, name, size, load, exec, body));
            position += 0x80 + size;
        }

        return files;
    }

    private static string FindSampleDirectory()
    {
        // Test assembly runs in bin/Debug/net9.0-windows: walk up to the repository root.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "qdfsample")))
        {
            directory = directory.Parent;
        }

        return directory is null ? "qdfsample" : Path.Combine(directory.FullName, "qdfsample");
    }
}


