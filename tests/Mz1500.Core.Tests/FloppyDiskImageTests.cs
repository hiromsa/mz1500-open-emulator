using System.Buffers.Binary;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Tests;

public class FloppyDiskImageTests
{
    [Fact]
    public void CreateBlankD88Bytes_ProducesValidEmptyHeader()
    {
        var bytes = FloppyDiskImage.CreateBlankD88Bytes(FloppyMediaType.Media2D, "TESTDISK");
        Assert.Equal(FloppyDiskImage.D88HeaderSize, bytes.Length);
        Assert.Equal(0x00, bytes[0x1A]); // writable
        Assert.Equal((byte)FloppyMediaType.Media2D, bytes[0x1B]);
        Assert.Equal((uint)FloppyDiskImage.D88HeaderSize, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x1C, 4)));

        var image = new FloppyDiskImage();
        Assert.True(image.Open(bytes, ".d88"));
        Assert.True(image.Inserted);
        Assert.Equal("TESTDISK", image.DiskTitle);
        Assert.Equal(FloppyMediaType.Media2D, image.MediaType);
        Assert.False(image.WriteProtected);
    }

    [Fact]
    public void FormatAndWriteSector_PersistsThroughSyncAndReload()
    {
        var blank = FloppyDiskImage.CreateBlankD88Bytes(FloppyMediaType.Media2D);
        var image = new FloppyDiskImage();
        image.DriveType = FloppyMediaType.Media2D;
        Assert.True(image.Open(blank, ".d88"));

        Assert.True(image.FormatTrack(0, 0));
        image.InsertSector(0, 0, 1, 1, deleted: false, dataCrcError: false, fillData: 0xE5, length: 256);
        Assert.True(image.WriteSectorByte(0, 0x42));
        Assert.True(image.WriteSectorByte(255, 0x99));
        image.SyncBuffer();

        var saved = image.ToD88Bytes();
        var reloaded = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
        Assert.True(reloaded.Open(saved, ".d88"));
        Assert.True(reloaded.GetTrack(0, 0));
        Assert.Equal(1, reloaded.SectorCount);
        Assert.True(reloaded.GetSector(0, 0, 0));
        Assert.Equal(256, reloaded.SectorSize);
        Assert.Equal(0x42, reloaded.ReadSectorByte(0));
        Assert.Equal(0x99, reloaded.ReadSectorByte(255));
    }

    [Fact]
    public void MultiBankD88_ListsBanksAndWritesBackOnlySelectedBank()
    {
        var bank0 = CreateSingleSectorD88("DISK_A", 0x11);
        var bank1 = CreateSingleSectorD88("DISK_B", 0x22);
        var combined = new byte[bank0.Length + bank1.Length];
        bank0.CopyTo(combined, 0);
        bank1.CopyTo(combined, bank0.Length);

        var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_test_{Guid.NewGuid():N}.d88");
        try
        {
            File.WriteAllBytes(tempFile, combined);
            var banks = FloppyDiskImage.GetBanks(tempFile);
            Assert.Equal(2, banks.Count);
            Assert.Equal("DISK_A", banks[0].Name);
            Assert.Equal("DISK_B", banks[1].Name);

            var image = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
            Assert.True(image.Open(tempFile, bank: 1));
            Assert.Equal("DISK_B", image.DiskTitle);
            Assert.True(image.GetTrack(0, 0));
            Assert.True(image.GetSector(0, 0, 0));
            Assert.Equal(0x22, image.ReadSectorByte(0));
            Assert.True(image.WriteSectorByte(0, 0x77));
            image.Close();

            // Re-open bank 0 and bank 1 from disk to verify bank 0 stayed untouched.
            var check0 = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
            Assert.True(check0.Open(tempFile, bank: 0));
            Assert.True(check0.GetTrack(0, 0));
            Assert.True(check0.GetSector(0, 0, 0));
            Assert.Equal(0x11, check0.ReadSectorByte(0));

            var check1 = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
            Assert.True(check1.Open(tempFile, bank: 1));
            Assert.True(check1.GetTrack(0, 0));
            Assert.True(check1.GetSector(0, 0, 0));
            Assert.Equal(0x77, check1.ReadSectorByte(0));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void Solid2DImage_LoadsAndWritesBackInPlace()
    {
        const int size2D = 40 * 2 * 16 * 256;
        var raw = new byte[size2D];
        raw[0] = 0xAA;
        raw[16 * 256] = 0xBB; // Track 0, Side 1, Sector 1

        var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_test_{Guid.NewGuid():N}.2d");
        try
        {
            File.WriteAllBytes(tempFile, raw);
            var image = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
            Assert.True(image.Open(tempFile));
            Assert.Equal(FloppyMediaType.Media2D, image.MediaType);
            Assert.True(image.TwoSide);

            Assert.True(image.GetTrack(0, 0));
            Assert.True(image.GetSector(0, 0, 0));
            Assert.Equal(0xAA, image.ReadSectorByte(0));

            Assert.True(image.GetTrack(0, 1));
            Assert.True(image.GetSector(0, 1, 0));
            Assert.Equal(0xBB, image.ReadSectorByte(0));
            Assert.True(image.WriteSectorByte(5, 0xCC));
            image.Close();

            var updated = File.ReadAllBytes(tempFile);
            Assert.Equal(size2D, updated.Length);
            Assert.Equal(0xCC, updated[16 * 256 + 5]);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void TwoDMediaInTwoDdDrive_UsesDoubleStepping()
    {
        var raw = new byte[40 * 2 * 16 * 256];
        raw[2 * 16 * 256] = 0x55; // Logical cylinder 1, side 0

        var image = new FloppyDiskImage { DriveType = FloppyMediaType.Media2DD };
        Assert.True(image.Open(raw, ".2d"));

        Assert.True(image.GetTrack(0, 0));
        Assert.False(image.GetTrack(1, 0)); // odd physical track is unformatted on 2DD drive
        Assert.True(image.GetTrack(2, 0));
        Assert.True(image.GetSector(2, 0, 0));
        Assert.Equal(0x55, image.ReadSectorByte(0));
    }

    private static byte[] CreateSingleSectorD88(string title, byte fill)
    {
        var image = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
        image.Open(FloppyDiskImage.CreateBlankD88Bytes(FloppyMediaType.Media2D, title), ".d88");
        image.FormatTrack(0, 0);
        image.InsertSector(0, 0, 1, 1, deleted: false, dataCrcError: false, fillData: fill, length: 256);
        image.SyncBuffer();
        return image.ToD88Bytes();
    }
}
