using Mz1500.Core.Machine;
using Mz1500.Gui;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for separate monitor ROM and font ROM directory loading and resolution.
/// </summary>
public class RomLoadingTests
{
    [Fact]
    public void LoadRoms_SeparateMonitorAndFontDirectories_LoadsBothCorrectly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mz1500_rom_test_{Guid.NewGuid():N}");
        var monitorDir = Path.Combine(root, "monitor");
        var fontDir = Path.Combine(root, "font");
        Directory.CreateDirectory(monitorDir);
        Directory.CreateDirectory(fontDir);

        try
        {
            var monitorIpl = new byte[0x1000];
            monitorIpl[0] = 0xC3;
            monitorIpl[1] = 0x34;
            monitorIpl[2] = 0x12;

            var monitorExt = new byte[0x1800];
            monitorExt[0] = 0x00;
            monitorExt[1] = 0x76;

            var monitorFont = new byte[0x1000];
            monitorFont[0] = 0x11;

            var customFont = new byte[0x1000];
            customFont[0] = 0xA5;
            customFont[0x200] = 0x5A;

            File.WriteAllBytes(Path.Combine(monitorDir, "IPL.ROM"), monitorIpl);
            File.WriteAllBytes(Path.Combine(monitorDir, "EXT.ROM"), monitorExt);
            File.WriteAllBytes(Path.Combine(monitorDir, "FONT.ROM"), monitorFont);
            File.WriteAllBytes(Path.Combine(fontDir, "FONT.ROM"), customFont);

            var machine = new Mz1500Machine();
            machine.LoadRoms(monitorDir, fontDir);
            machine.Reset();

            Assert.Equal(0xC3, machine.Memory.Read(0x0000));
            Assert.Equal(0x34, machine.Memory.Read(0x0001));
            Assert.Equal(0x00, machine.Memory.Read(0xE800));
            Assert.Equal(0x76, machine.Memory.Read(0xE801));
            Assert.Equal(0xA5, machine.Memory.FontRom[0]);
            Assert.Equal(0x5A, machine.Memory.FontRom[0x200]);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void LoadRoms_NullFontDirectory_FallsBackToMonitorDirectoryAndClearsMissingImages()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mz1500_rom_test_{Guid.NewGuid():N}");
        var fullDir = Path.Combine(root, "full");
        var iplOnlyDir = Path.Combine(root, "iplonly");
        Directory.CreateDirectory(fullDir);
        Directory.CreateDirectory(iplOnlyDir);

        try
        {
            var ipl = new byte[0x1000];
            ipl[0] = 0xF3;
            var ext = new byte[0x1800];
            ext[0] = 0x00;
            var font = new byte[0x1000];
            font[8] = 0x7E;

            File.WriteAllBytes(Path.Combine(fullDir, "IPL.ROM"), ipl);
            File.WriteAllBytes(Path.Combine(fullDir, "EXT.ROM"), ext);
            File.WriteAllBytes(Path.Combine(fullDir, "FONT.ROM"), font);

            var ipl2 = new byte[0x1000];
            ipl2[0] = 0xFB;
            File.WriteAllBytes(Path.Combine(iplOnlyDir, "IPL.ROM"), ipl2);

            var machine = new Mz1500Machine();
            machine.LoadRoms(fullDir, null);
            machine.Reset();
            Assert.Equal(0xF3, machine.Memory.Read(0x0000));
            Assert.Equal(0x00, machine.Memory.Read(0xE800));
            Assert.Equal(0x7E, machine.Memory.FontRom[8]);

            // Switching to a directory missing EXT.ROM and FONT.ROM clears stale ROM contents.
            machine.LoadRoms(iplOnlyDir, null);
            machine.Reset();
            Assert.Equal(0xFB, machine.Memory.Read(0x0000));
            Assert.Equal(0xFF, machine.Memory.Read(0xE800));
            Assert.Equal(0x00, machine.Memory.FontRom[8]);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void RomLocator_HonorsExplicitMonitorAndFontDirectories()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mz1500_locator_test_{Guid.NewGuid():N}");
        var monitorDir = Path.Combine(root, "mon");
        var fontDir = Path.Combine(root, "font");
        Directory.CreateDirectory(monitorDir);
        Directory.CreateDirectory(fontDir);

        try
        {
            File.WriteAllBytes(Path.Combine(monitorDir, "IPL.ROM"), [0x00]);
            File.WriteAllBytes(Path.Combine(fontDir, "FONT.ROM"), [0x00]);

            Assert.Equal(monitorDir, RomLocator.FindMonitor(monitorDir));
            Assert.Equal(fontDir, RomLocator.FindFont(fontDir, monitorDir));

            // When fontDir is unset and monitorDir lacks FONT.ROM, fallback finds repo/default or monitorDir.
            var missingFontPath = Path.Combine(root, "does-not-exist");
            File.WriteAllBytes(Path.Combine(monitorDir, "FONT.ROM"), [0x00]);
            Assert.Equal(monitorDir, RomLocator.FindFont(missingFontPath, monitorDir));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
