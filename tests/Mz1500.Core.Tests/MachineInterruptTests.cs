using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Machine level interrupt tests: the 8253 channel 0 output drives the PIO
/// port A bit 4 input, whose mode 3 interrupt (IM2 vector from the PIO)
/// reaches the CPU — the mechanism the GALAGA sample cartridge uses for its
/// music driver tick.
/// </summary>
public class MachineInterruptTests
{
    private const ushort ProgramAddress = 0x1200;
    private const ushort HandlerAddress = 0x1300;
    private const ushort VectorTableAddress = 0x1038;
    private const ushort CounterAddress = 0xC000;

    [Fact]
    public void PioInterrupt_8253OutputDrivesTheHandler()
    {
        var machine = RunInterruptProgram(enablePioInterrupt: true);

        // Channel 0 with a count of 1000 at 894.9 kHz produces about 75
        // rising edges over 5 frames, each incrementing the counter byte.
        var count = machine.Memory.Read(CounterAddress);
        Assert.True(count is > 20 and <= byte.MaxValue, $"unexpected interrupt count: {count}");
    }

    [Fact]
    public void WithoutPioInterruptEnable_NoInterruptIsTaken()
    {
        var machine = RunInterruptProgram(enablePioInterrupt: false);

        Assert.Equal(0, machine.Memory.Read(CounterAddress));
    }

    [Fact]
    public void TimerInterrupt_Out2AndPc2GateDrivesRst38Handler()
    {
        var romDirectory = FindRomDirectory();
        if (romDirectory is null)
        {
            return; // ROM images not present in this environment
        }

        var machine = RunTimerInterruptProgram(romDirectory, openGate: true);

        // Channel 1 (clocked once per scanline, count 20) falls about 13 times
        // per frame; every 4th falling edge clocks channel 2 to its terminal
        // count, so roughly 3 interrupts per frame are serviced by the RAM
        // hook that the program installs at the monitor's RST 38h jump.
        var count = machine.Memory.Read(CounterAddress);
        Assert.True(count is > 5 and <= byte.MaxValue, $"unexpected interrupt count: {count}");
    }

    [Fact]
    public void TimerInterrupt_WithoutPc2Gate_NoInterruptIsTaken()
    {
        var romDirectory = FindRomDirectory();
        if (romDirectory is null)
        {
            return; // ROM images not present in this environment
        }

        var machine = RunTimerInterruptProgram(romDirectory, openGate: false);

        Assert.Equal(0, machine.Memory.Read(CounterAddress));
    }

    private static string? FindRomDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "romsample", "IPL.ROM")))
            {
                return Path.Combine(directory.FullName, "romsample");
            }

            directory = directory.Parent!;
        }

        return null;
    }

    /// <summary>
    /// Runs a program that uses the monitor-style direct interrupt: the 8253
    /// channel 2 output ANDed with the 8255 port C bit 2 gate. The handler is
    /// installed at the RAM hook 1038h that RST 38h (IM1) jumps to, exactly
    /// like PACMAN does, and re-arms the counter to drop the interrupt line.
    /// </summary>
    private static Mz1500Machine RunTimerInterruptProgram(string romDirectory, bool openGate)
    {
        var machine = new Mz1500Machine();
        machine.LoadRoms(romDirectory);
        machine.Reset();

        var program = new List<byte>
        {
            // 8253 channel 1: mode 2, count 20 (clocked by BLANK each scanline).
            0x3E, 0x74, 0x32, 0x07, 0xE0, // ld a,74h / ld (E007h),a : control
            0x3E, 0x14, 0x32, 0x05, 0xE0, // ld a,14h / ld (E005h),a : count low
            0x3E, 0x00, 0x32, 0x05, 0xE0, // ld a,00h / ld (E005h),a : count high
            // 8253 channel 2: mode 0, count 4 (clocked by the OUT1 falling edges).
            0x3E, 0xB0, 0x32, 0x07, 0xE0, // ld a,B0h / ld (E007h),a : control
            0x3E, 0x04, 0x32, 0x06, 0xE0, // ld a,04h / ld (E006h),a : count low
            0x3E, 0x00, 0x32, 0x06, 0xE0, // ld a,00h / ld (E006h),a : count high
            // 8255 bit set/reset: open (05h) or close (04h) the PC2 gate.
            0x3E, (byte)(openGate ? 0x05 : 0x04), 0x32, 0x03, 0xE0,
            // RST 38h hook at 1038h: jp 1300h (the ROM RST 38h vector jumps there).
            0x21, 0x00, 0x13,             // ld hl,1300h
            0x22, 0x39, 0x10,             // ld (1039h),hl
            0x3E, 0xC3, 0x32, 0x38, 0x10, // ld a,C3h / ld (1038h),a
            0xED, 0x56,                   // im 1 (as the monitor leaves it)
            0xFB,                         // ei
            0x18, 0xFE,                   // jr $ : idle until interrupted
        };

        // Interrupt handler at 1300h: count the interrupt, then re-arm the
        // channel 2 counter so OUT2 (and the interrupt line) goes low again.
        byte[] handler =
        [
            0xF5,                         // push af
            0x3A, 0x00, 0xC0,             // ld a,(C000h)
            0x3C,                         // inc a
            0x32, 0x00, 0xC0,             // ld (C000h),a
            0x3E, 0xB0, 0x32, 0x07, 0xE0, // ld a,B0h / ld (E007h),a : re-arm ctrl
            0x3E, 0x04, 0x32, 0x06, 0xE0, // ld a,04h / ld (E006h),a : count low
            0x3E, 0x00, 0x32, 0x06, 0xE0, // ld a,00h / ld (E006h),a : count high
            0xF1,                         // pop af
            0xFB,                         // ei
            0xED, 0x4D,                   // reti
        ];

        program.CopyTo(machine.Memory.Ram, ProgramAddress);
        handler.CopyTo(machine.Memory.Ram, HandlerAddress);
        machine.Cpu.Registers.PC = ProgramAddress;
        machine.Cpu.Registers.SP = unchecked((short)0xFF00);

        for (var frame = 0; frame < 5; frame++)
        {
            machine.RunFrame();
        }

        return machine;
    }

    private static Mz1500Machine RunInterruptProgram(bool enablePioInterrupt)
    {
        var machine = new Mz1500Machine();
        machine.Reset();

        var program = new List<byte>
        {
            // PIO port A like GALAGA: mode 3, bits 0-5 input, interrupt on PA4
            // (OR, active high), mask EFh, vector 38h.
            0x3E, 0xCF, 0xD3, 0xFC, // ld a,CFh   / out (FCh),a : mode 3
            0x3E, 0x3F, 0xD3, 0xFC, // ld a,3Fh   / out (FCh),a : direction
            0x3E, 0x37, 0xD3, 0xFC, // ld a,37h   / out (FCh),a : int control, mask follows
            0x3E, 0xEF, 0xD3, 0xFC, // ld a,EFh   / out (FCh),a : mask, monitor PA4
            0x3E, 0x38, 0xD3, 0xFC, // ld a,38h   / out (FCh),a : vector
            // 8253 channel 0: mode 2 rate generator, count 1000 (about 895 Hz,
            // roughly 75 interrupts over the 5 test frames).
            0x3E, 0x34, 0x32, 0x07, 0xE0, // ld a,34h / ld (E007h),a : control
            0x3E, 0xE8, 0x32, 0x04, 0xE0, // ld a,E8h / ld (E004h),a : count low
            0x3E, 0x03, 0x32, 0x04, 0xE0, // ld a,03h / ld (E004h),a : count high
            // IM2 vector table at 1038h, I = 10h.
            0x21, 0x00, 0x13,             // ld hl,1300h
            0x22, 0x38, 0x10,             // ld (1038h),hl
            0x3E, 0x10, 0xED, 0x47,       // ld a,10h / ld i,a
            0xED, 0x5E,                   // im 2
        };

        if (enablePioInterrupt)
        {
            program.AddRange([0x3E, 0x83, 0xD3, 0xFC]); // ld a,83h / out (FCh),a : enable
        }

        program.AddRange(
        [
            0xFB,       // ei
            0x18, 0xFE, // jr $ : idle until interrupted
        ]);

        // Interrupt handler at 1300h: increment the counter byte and return.
        byte[] handler =
        [
            0xF5,                         // push af
            0x3A, 0x00, 0xC0,             // ld a,(C000h)
            0x3C,                         // inc a
            0x32, 0x00, 0xC0,             // ld (C000h),a
            0xF1,                         // pop af
            0xFB,                         // ei
            0xED, 0x4D,                   // reti
        ];

        program.CopyTo(machine.Memory.Ram, ProgramAddress);
        handler.CopyTo(machine.Memory.Ram, HandlerAddress);
        machine.Cpu.Registers.PC = ProgramAddress;
        machine.Cpu.Registers.SP = unchecked((short)0xFF00);

        for (var frame = 0; frame < 5; frame++)
        {
            machine.RunFrame();
        }

        return machine;
    }
}
