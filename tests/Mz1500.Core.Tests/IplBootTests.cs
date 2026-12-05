using System.Text;
using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Boot smoke test using the real IPL/FONT ROM images.
/// Skipped silently when the romsample directory is not available
/// (the ROM images are not part of the repository).
/// </summary>
public class IplBootTests
{
    private static readonly string RomDirectory = FindRomDirectory();

    public static bool RomAvailable { get; } = File.Exists(Path.Combine(RomDirectory, "IPL.ROM"));

    [Fact]
    public void IplBoot_ShowsMediaSelectionMenu()
    {
        if (!RomAvailable)
        {
            return; // ROM images not present in this environment
        }

        var machine = new Mz1500Machine();
        machine.LoadRoms(RomDirectory);
        machine.Reset();

        // Run for four seconds of emulated time (allows MZ-1E05 FD spin-up/timeout
        // before showing the media selection menu).
        for (var frame = 0; frame < 240; frame++)
        {
            machine.RunFrame();
        }

        var screen = BuildScreenText(machine);
        Assert.Contains("F:FLOPPY DISK", screen);
        Assert.Contains("Q:QUICK DISK", screen);
        Assert.Contains("C:CASSETTE TAPE", screen);
        Assert.Contains("M:MONITOR", screen);
        Assert.Contains("PLEASE PUSH KEY", screen);
    }

    [Fact]
    public void IplBoot_WithFloppyDisabledAndEmptyCmos_ShowsMediaSelectionMenu()
    {
        if (!RomAvailable)
        {
            return;
        }

        var machine = new Mz1500Machine
        {
            FloppyEnabled = false,
            CmosRamEnabled = true,
            RamFileEnabled = true,
        };
        machine.LoadRoms(RomDirectory);
        machine.Reset();

        for (var frame = 0; frame < 180; frame++)
        {
            machine.RunFrame();
        }

        var screen = BuildScreenText(machine);
        Assert.Contains("Q:QUICK DISK", screen);
        Assert.Contains("C:CASSETTE TAPE", screen);
        Assert.Contains("M:MONITOR", screen);
        Assert.Contains("PLEASE PUSH KEY", screen);
    }

    [Fact]
    public void IplBoot_AdvancesCpuTimeByWholeFrames()
    {
        if (!RomAvailable)
        {
            return;
        }

        var machine = new Mz1500Machine();
        machine.LoadRoms(RomDirectory);
        machine.Reset();
        machine.RunFrame();

        // One frame = 59736 T states (allow a small overshoot of one instruction).
        Assert.InRange(machine.Cpu.TStatesElapsed,
            HardwareConstants.TStatesPerFrame,
            HardwareConstants.TStatesPerFrame + 23);
    }

    [Fact]
    public void IplBoot_FillsTheFrameBufferWithTheInitialBackgroundColor()
    {
        if (!RomAvailable)
        {
            return;
        }

        var machine = new Mz1500Machine();
        machine.LoadRoms(RomDirectory);
        machine.Reset();
        machine.RunFrame();

        // The screen starts as blue background (color attribute 71h, default palette).
        Assert.All(machine.FrameBuffer, pixel => Assert.Equal(1, pixel));
    }

    [Fact]
    public void IplBoot_Loads929ByteMztFromCassetteTape()
    {
        if (!RomAvailable)
        {
            return;
        }

        var body = new byte[929];
        for (var i = 0; i < body.Length; i++)
        {
            body[i] = (byte)((i * 37 + 13) & 0xFF);
        }

        // Loop at entry so PC stays at 1200h after IPL jumps to the loaded program.
        body[0] = 0x18;
        body[1] = 0xFE;

        var header = new byte[128];
        header[0] = 0x01;
        Encoding.ASCII.GetBytes("TEST\r").CopyTo(header, 1);
        header[0x12] = (byte)body.Length;
        header[0x13] = (byte)(body.Length >> 8);
        header[0x14] = 0x00;
        header[0x15] = 0x12;
        header[0x16] = 0x00;
        header[0x17] = 0x12;
        var mzt = new byte[header.Length + body.Length];
        header.CopyTo(mzt, 0);
        body.CopyTo(mzt, header.Length);

        var machine = new Mz1500Machine();
        machine.LoadRoms(RomDirectory);
        machine.Reset();
        for (var frame = 0; frame < 225; frame++)
        {
            machine.RunFrame();
        }

        machine.DataRecorder.OpenTape(mzt);
        for (var frame = 0; frame < 2000; frame++)
        {
            machine.Keyboard.SetKey('C', frame < 15);
            machine.RunFrame();
            if (machine.Cpu.Registers.PC == 0x1200)
            {
                break;
            }
        }

        Assert.Equal(0x1200, machine.Cpu.Registers.PC);
        for (var i = 0; i < body.Length; i++)
        {
            Assert.Equal(body[i], machine.Memory.Ram[0x1200 + i]);
        }
    }

    [Fact]
    public void IplBeep_ReturnsWithToneUsingE008Bit0Tempo()
    {
        if (!RomAvailable)
        {
            return;
        }

        var machine = new Mz1500Machine();
        machine.LoadRoms(RomDirectory);
        machine.Reset();
        for (var frame = 0; frame < 225; frame++)
        {
            machine.RunFrame();
        }

        // Call the stock monitor BEEP entry point ($003E) after IPL initialization.
        machine.Memory.Ram[0x2000] = 0xCD; // call 003Eh
        machine.Memory.Ram[0x2001] = 0x3E;
        machine.Memory.Ram[0x2002] = 0x00;
        machine.Memory.Ram[0x2003] = 0x18; // jr $
        machine.Memory.Ram[0x2004] = 0xFE;
        machine.Cpu.Registers.PC = 0x2000;
        machine.Cpu.Registers.SP = unchecked((short)0x10F0);

        for (var frame = 0; frame < 60; frame++)
        {
            machine.RunFrame();
            if (machine.Cpu.Registers.PC is 0x2003 or 0x2004)
            {
                break;
            }
        }

        Assert.InRange(machine.Cpu.Registers.PC, 0x2003, 0x2004);
        Assert.True(machine.Beep.SignalChanges > 100);
    }

    private static string BuildScreenText(Mz1500Machine machine)
    {
        var builder = new StringBuilder();
        for (var row = 0; row < HardwareConstants.TextRows; row++)
        {
            for (var column = 0; column < HardwareConstants.TextColumns; column++)
            {
                builder.Append(ToAscii(machine.Memory.Vram[row * HardwareConstants.TextColumns + column]));
            }

            builder.AppendLine();
        }

        return builder.ToString();
    }

    private static char ToAscii(byte code) => code switch
    {
        0x00 => ' ',
        >= 0x01 and <= 0x1A => (char)('A' + code - 1),
        >= 0x20 and <= 0x29 => (char)('0' + code - 0x20),
        0x4F => ':',
        0x61 => '!',
        _ => ' ',
    };

    private static string FindRomDirectory()
    {
        // Test assembly runs in bin/Debug/net9.0-windows: walk up to the repository root.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "romsample")))
        {
            directory = directory.Parent;
        }

        return directory is null ? "romsample" : Path.Combine(directory.FullName, "romsample");
    }
}
