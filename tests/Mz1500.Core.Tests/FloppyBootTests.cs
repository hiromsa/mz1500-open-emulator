using System.Buffers.Binary;
using System.Text;
using Mz1500.Core.Machine;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Tests;

/// <summary>
/// End-to-end floppy disk boot tests using the real MZ-1500 IPL/EXT ROMs
/// and standard MZ-1500 .d88 side layout (logical track t at D88 C=t/2, H=1-(t%2)).
/// Skipped silently when romsample is not available.
/// </summary>
public class FloppyBootTests
{
    private static readonly string RomDirectory = FindRomDirectory();

    public static bool RomAvailable =>
        File.Exists(Path.Combine(RomDirectory, "IPL.ROM")) &&
        File.Exists(Path.Combine(RomDirectory, "EXT.ROM"));

    [Theory]
    [InlineData(1)]   // Logical Track 0, Side 0, Sector 2 -> D88 C=0, H=1, R=2
    [InlineData(16)]  // Logical Track 1 (Side 1), Sector 1 -> D88 C=0, H=0, R=1 (verifies DDh side selection)
    public void FloppyBoot_IplLoadsAndExecutesProgramFromSide0AndSide1(ushort startLogicalSector)
    {
        if (!RomAvailable)
        {
            return;
        }

        // Logical 2D image (40 cyl * 2 sides * 16 sectors * 256 bytes = 327,680 bytes).
        var raw = new byte[40 * 2 * 16 * 256];

        // Directory record at logical sector 0.
        raw[0x00] = 0x03;
        Encoding.ASCII.GetBytes("IPLPRO").CopyTo(raw, 0x01);
        Encoding.ASCII.GetBytes("FDTEST\r").CopyTo(raw, 0x07);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(0x14, 2), 0x0100); // size: 256 bytes
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(0x16, 2), 0x1200); // load address
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(0x18, 2), 0x1200); // exec address
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(0x1E, 2), startLogicalSector);

        // Small Z80 payload at target logical sector:
        // 1200: LD A, 42h; LD (2000h), A; JR $ (18 FE)
        var bodyOffset = startLogicalSector * 256;
        raw[bodyOffset + 0] = 0x3E;
        raw[bodyOffset + 1] = 0x42;
        raw[bodyOffset + 2] = 0x32;
        raw[bodyOffset + 3] = 0x00;
        raw[bodyOffset + 4] = 0x20;
        raw[bodyOffset + 5] = 0x18;
        raw[bodyOffset + 6] = 0xFE;

        // Sharp MZ-1500 (MB8876 inverted data bus) stores sector payloads bitwise-inverted.
        for (var i = 0; i < raw.Length; i++)
        {
            raw[i] = (byte)~raw[i];
        }

        // Build D88 using standard MZ-1500/mz1500.exe/MZDiskExplorer head mapping: H = 1 - (logicalTrack % 2).
        var d88 = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
        Assert.True(d88.Open(FloppyDiskImage.CreateBlankD88Bytes(FloppyMediaType.Media2D, "FDTEST"), ".d88"));
        for (var c = 0; c < 40; c++)
        {
            for (var h = 0; h < 2; h++)
            {
                d88.FormatTrack(c, h);
                var logicalTrack = c * 2 + (1 - h);
                for (var s = 0; s < 16; s++)
                {
                    d88.InsertSector((byte)c, (byte)h, (byte)(s + 1), 1, false, false, 0xFF, 256);
                    var srcOffset = (logicalTrack * 16 + s) * 256;
                    for (var b = 0; b < 256; b++)
                    {
                        d88.WriteSectorByte(b, raw[srcOffset + b]);
                    }
                }
            }
        }

        d88.SyncBuffer();
        var d88Bytes = d88.ToD88Bytes();

        var machine = new Mz1500Machine();
        machine.LoadRoms(RomDirectory);
        Assert.True(machine.FloppyController.OpenDisk(0, d88Bytes, ".d88"));
        machine.Reset();

        // IPL auto-detects the FDC and boots the inserted floppy disk (takes ~1.5-2.5s).
        for (var frame = 0; frame < 300; frame++)
        {
            machine.RunFrame();
            if (machine.Memory.Read(0x2000) == 0x42)
            {
                break;
            }
        }

        Assert.Equal(0x42, machine.Memory.Read(0x2000));
        Assert.InRange(machine.Cpu.Registers.PC, (ushort)0x1205, (ushort)0x1207);
    }

    [Fact]
    public void FloppyInterface_WhenDisabled_ExposesOpenBusOnPortsD8ToDF()
    {
        var machine = new Mz1500Machine();
        machine.FloppyEnabled = true;
        machine.FloppyInterface.WritePort(0xD9, 0x5A); // inverted 0xA5 probe
        Assert.Equal(0x5A, machine.FloppyInterface.ReadPort(0xD9));

        machine.FloppyEnabled = false;
        Assert.False(machine.FloppyInterface.HandlesPort(0xD9));
        Assert.Equal(0xFF, machine.FloppyInterface.ReadPort(0xD9));
    }

    private static string FindRomDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "romsample")))
        {
            directory = directory.Parent;
        }

        return directory is null ? "romsample" : Path.Combine(directory.FullName, "romsample");
    }
}
