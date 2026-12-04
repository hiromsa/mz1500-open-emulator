using System.Buffers.Binary;
using System.Text;
using Mz1500.Core.Machine;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Tests;

public class BootableD88ConverterTests
{
    [Fact]
    public void Convert_SingleMachineCodeMzt_SucceedsAndBootsOnRealRoms()
    {
        // Z80 program at 1200h: LD A, 5Ah; LD (2000h), A; JR $
        byte[] body = [0x3E, 0x5A, 0x32, 0x00, 0x20, 0x18, 0xFE];
        var mzt = BuildMztEntry(0x01, "D88CONV", 0x1200, 0x1200, body);

        var result = BootableD88Converter.Convert(mzt, ".mzt", "D88CONV");
        Assert.True(result.Success);
        Assert.NotNull(result.D88Bytes);
        Assert.Equal("D88CONV", result.ProgramName);
        Assert.Equal((ushort)0x1200, result.LoadAddress);
        Assert.Equal((ushort)0x1200, result.ExecAddress);
        Assert.Equal(body.Length, result.PayloadSize);

        // Verify MZDiskExplorer / mz1500.exe compatible D88 layout:
        // logical sector 0 (IPLPRO) at C=0, H=1, R=1; bitmap at C=0, H=1, R=16;
        // directory at C=0, H=0, R=1; payload at logical sector 48 (C=1, H=0, R=1).
        var image = new FloppyDiskImage { DriveType = FloppyMediaType.Media2D };
        Assert.True(image.Open(result.D88Bytes, ".d88"));
        Assert.True(image.GetTrack(0, 1));
        Assert.True(image.GetSector(0, 1, 0));
        Assert.Equal((byte)0x03, (byte)~image.ReadSectorByte(0));
        Assert.Equal("IPLPRO", Encoding.ASCII.GetString(
            Enumerable.Range(1, 6).Select(i => (byte)~image.ReadSectorByte(i)).ToArray()));
        Assert.Equal(0xFF, (byte)~image.ReadSectorByte(0x1D));
        Assert.Equal(48, (byte)~image.ReadSectorByte(0x1E));
        Assert.True(image.GetSector(0, 1, 15));
        Assert.Equal(0x01, (byte)~image.ReadSectorByte(0));
        Assert.Equal(48, (byte)~image.ReadSectorByte(1));
        Assert.True(image.GetTrack(0, 0));
        Assert.True(image.GetSector(0, 0, 0));
        Assert.Equal(0x80, (byte)~image.ReadSectorByte(0));
        Assert.True(image.GetTrack(1, 0));
        Assert.True(image.GetSector(1, 0, 0));
        Assert.Equal(0x3E, (byte)~image.ReadSectorByte(0));

        if (!FloppyBootTests.RomAvailable)
        {
            return;
        }

        var machine = new Mz1500Machine();
        machine.LoadRoms(FindRepoPath("romsample"));
        Assert.True(machine.FloppyController.OpenDisk(0, result.D88Bytes, ".d88"));
        machine.Reset();

        for (var frame = 0; frame < 300; frame++)
        {
            machine.RunFrame();
            if (machine.Memory.Read(0x2000) == 0x5A)
            {
                break;
            }
        }

        Assert.Equal(0x5A, machine.Memory.Read(0x2000));
        Assert.InRange(machine.Cpu.Registers.PC, (ushort)0x1205, (ushort)0x1207);
    }

    [Fact]
    public void Convert_SingleFileQdf_SucceedsAndBootsOnRealRoms()
    {
        // Z80 program at 1500h: LD A, A5h; LD (2100h), A; JR $
        byte[] body = [0x3E, 0xA5, 0x32, 0x00, 0x21, 0x18, 0xFE];
        var mzt = BuildMztEntry(0x01, "QDFCONV", 0x1500, 0x1500, body);
        var qd = new QuickDiskImage();
        qd.LoadMzt(mzt);
        var qdf = qd.SaveQdf();

        var result = BootableD88Converter.Convert(qdf, ".qdf", "QDFCONV");
        Assert.True(result.Success);
        Assert.NotNull(result.D88Bytes);
        Assert.Equal((ushort)0x1500, result.LoadAddress);
        Assert.Equal((ushort)0x1500, result.ExecAddress);

        if (!FloppyBootTests.RomAvailable)
        {
            return;
        }

        var machine = new Mz1500Machine();
        machine.LoadRoms(FindRepoPath("romsample"));
        Assert.True(machine.FloppyController.OpenDisk(0, result.D88Bytes, ".d88"));
        machine.Reset();

        for (var frame = 0; frame < 300; frame++)
        {
            machine.RunFrame();
            if (machine.Memory.Read(0x2100) == 0xA5)
            {
                break;
            }
        }

        Assert.Equal(0xA5, machine.Memory.Read(0x2100));
        Assert.InRange(machine.Cpu.Registers.PC, (ushort)0x1505, (ushort)0x1507);
    }

    [Fact]
    public void Convert_RealSingleFileSample_BootsIntoProgramRange()
    {
        var samplePath = Path.Combine(FindRepoPath("qdfsample"), "ROPOKO (Program).mzt");
        var romDir = FindRepoPath("romsample");
        if (!File.Exists(samplePath) || !FloppyBootTests.RomAvailable)
        {
            return;
        }

        var result = BootableD88Converter.Convert(File.ReadAllBytes(samplePath), ".mzt", "ROPOKO");
        Assert.True(result.Success);
        Assert.NotNull(result.D88Bytes);
        Assert.Equal((ushort)0x4969, result.LoadAddress);
        Assert.Equal((ushort)0x4969, result.ExecAddress);

        var machine = new Mz1500Machine();
        machine.LoadRoms(romDir);
        Assert.True(machine.FloppyController.OpenDisk(0, result.D88Bytes, ".d88"));
        machine.Reset();

        var enteredProgram = false;
        for (var frame = 0; frame < 400; frame++)
        {
            machine.RunFrame();
            if (machine.Cpu.Registers.PC is >= 0x4969 and < 0xCE00)
            {
                enteredProgram = true;
                break;
            }
        }

        Assert.True(enteredProgram, $"Expected PC to reach converted program range, got {machine.Cpu.Registers.PC:X4}h");
    }

    [Fact]
    public void Convert_MultiFileMzt_IsRejectedWithExplanation()
    {
        var part1 = BuildMztEntry(0x01, "LOADER", 0x1200, 0x1200, [0x00, 0xC9]);
        var part2 = BuildMztEntry(0x01, "BODY", 0x2000, 0x2000, [0x00, 0xC9]);
        var multi = new byte[part1.Length + part2.Length];
        part1.CopyTo(multi, 0);
        part2.CopyTo(multi, part1.Length);

        var result = BootableD88Converter.Convert(multi, ".mzt");
        Assert.False(result.Success);
        Assert.Null(result.D88Bytes);
        Assert.Contains("Multi-file", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Convert_NonMachineCodeAttribute_IsRejectedWithExplanation()
    {
        var basic = BuildMztEntry(0x02, "BASIC", 0x6000, 0x0000, [0x01, 0x02, 0x03]);

        var result = BootableD88Converter.Convert(basic, ".mzt");
        Assert.False(result.Success);
        Assert.Null(result.D88Bytes);
        Assert.Contains("0x01", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Convert_OutOfRangeLoadAddress_IsRejectedWithExplanation()
    {
        var outOfRange = BuildMztEntry(0x01, "HIGH", 0xE000, 0xE000, [0xC9]);

        var result = BootableD88Converter.Convert(outOfRange, ".mzt");
        Assert.False(result.Success);
        Assert.Null(result.D88Bytes);
        Assert.Contains("1200h", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] BuildMztEntry(byte attribute, string name, ushort loadAddress, ushort execAddress, byte[] body)
    {
        var mzt = new byte[128 + body.Length];
        mzt[0x00] = attribute;
        var nameBytes = Encoding.ASCII.GetBytes(name);
        Array.Copy(nameBytes, 0, mzt, 0x01, Math.Min(nameBytes.Length, 16));
        mzt[0x01 + Math.Min(nameBytes.Length, 16)] = 0x0D;
        BinaryPrimitives.WriteUInt16LittleEndian(mzt.AsSpan(0x12, 2), (ushort)body.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(mzt.AsSpan(0x14, 2), loadAddress);
        BinaryPrimitives.WriteUInt16LittleEndian(mzt.AsSpan(0x16, 2), execAddress);
        body.CopyTo(mzt, 128);
        return mzt;
    }

    private static string FindRepoPath(string folderName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, folderName)))
        {
            directory = directory.Parent;
        }

        return directory is null ? folderName : Path.Combine(directory.FullName, folderName);
    }
}
