using System.Text;
using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Quick disk boot regression test using the real ROM images and the sample
/// cartridge (GALAGA: loader to 0xB000, program body to 0x1200, executed from
/// its body area). Skipped silently when the sample directories are not
/// available (they are not part of the repository).
/// </summary>
public class QuickDiskBootTests
{
    private static readonly string RomDirectory = FindSampleDirectory("romsample");
    private static readonly string SampleDirectory = FindSampleDirectory("qdfsample");

    public static bool SamplesAvailable =>
        File.Exists(Path.Combine(RomDirectory, "IPL.ROM")) &&
        File.Exists(Path.Combine(SampleDirectory, "sample.qdf"));

    [Fact]
    public void QuickDiskBoot_IplLoadsTheDiskAndRunsTheProgram()
    {
        if (!SamplesAvailable)
        {
            return; // sample files not present in this environment
        }

        var machine = new Mz1500Machine();
        machine.LoadRoms(RomDirectory);
        machine.QuickDisk.OpenDisk(Path.Combine(SampleDirectory, "sample.qdf"));
        machine.Reset();

        // Press Q on the media selection menu once the MZ-1E05 FD check times out (~3 s).
        var motorWasOn = false;
        var gameFrames = 0;
        for (var frame = 0; frame < 900; frame++)
        {
            machine.Keyboard.SetKey(0x51, frame >= 240 && frame < 255);
            machine.RunFrame();
            motorWasOn |= machine.QuickDisk.IsMotorOn;

            // Once the load finished, the program executes inside its loaded
            // body area (0x1200..0xD1E0 for the sample cartridge).
            if (!machine.QuickDisk.IsMotorOn && machine.Cpu.Registers.PC is >= 0x1200 and < 0xD1E0)
            {
                gameFrames++;
            }
        }

        Assert.True(motorWasOn, "the quick disk motor never started");
        Assert.True(gameFrames > 30, $"the loaded program did not run (frames in body area: {gameFrames})");

        // The tail of the loaded body (0xCFE0..0xD000 = 0x1200 + 0xBE00) still
        // matches the original cartridge contents.
        var reference = ParseMzt(File.ReadAllBytes(Path.Combine(SampleDirectory, "sample.MZT")))[1].Body;
        for (var i = 0; i < 32; i++)
        {
            Assert.Equal(reference[reference.Length - 32 + i], machine.Memory.Read(0xD000 - 32 + i));
        }
    }

    /// <summary>Splits a .mzt tape image into (attribute, name, size, addresses, body).</summary>
    private static List<(byte Attribute, string Name, int Size, int LoadAddress, int ExecAddress, byte[] Body)> ParseMzt(
        byte[] mzt)
    {
        var files = new List<(byte, string, int, int, int, byte[])>();
        var position = 0;
        while (position + 128 <= mzt.Length)
        {
            var size = mzt[position + 0x12] | (mzt[position + 0x13] << 8);
            files.Add((
                mzt[position],
                Encoding.ASCII.GetString(mzt, position + 1, 17),
                size,
                mzt[position + 0x14] | (mzt[position + 0x15] << 8),
                mzt[position + 0x16] | (mzt[position + 0x17] << 8),
                mzt[(position + 0x80)..(position + 0x80 + size)]));
            position += 0x80 + size;
        }

        return files;
    }

    private static string FindSampleDirectory(string name)
    {
        // Test assembly runs in bin/Debug/net9.0-windows: walk up to the repository root.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, name)))
        {
            directory = directory.Parent;
        }

        return directory is null ? name : Path.Combine(directory.FullName, name);
    }
}
