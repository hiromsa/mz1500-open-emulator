using Mz1500.Core.Io;
using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>Tests for the YM2151 I/O ports (0708h/0709h) and the machine integration.</summary>
public class Ym2151PortTests
{
    [Fact]
    public void Ports_WriteAddressThenData_ProgramsTheChip()
    {
        var bus = new IoPortBus();
        var chip = new Ym2151(3579545);
        bus.Register(new Ym2151Ports(chip));

        bus[0x08] = 0x28; // select register 28h (KC channel 0)
        bus[0x09] = 0x4C; // data

        Assert.True(chip.TryGetRegister(0x28, out var value));
        Assert.Equal(0x4C, value);
    }

    [Fact]
    public void Ports_Read_AddressReturnsZero_StatusReturnsChipStatus()
    {
        var bus = new IoPortBus();
        var chip = new Ym2151(3579545);
        bus.Register(new Ym2151Ports(chip));

        Assert.Equal(0x00, bus[0x08]); // presence detection (reference: set_iovalue_single_r(0x0708, 0x00))

        bus[0x09] = 0x00; // write to register 0
        Assert.Equal(0x80, bus[0x09]); // busy right after the write
    }

    [Fact]
    public void Ports_WhenBoardDisabled_DoNotRespond()
    {
        var bus = new IoPortBus();
        var chip = new Ym2151(3579545);
        bus.Register(new Ym2151Ports(chip));
        chip.Enabled = false;

        Assert.False(chip.Enabled);
        Assert.Equal(0xFF, bus[0x08]); // unmapped: open bus reads FFh
        Assert.Equal(0xFF, bus[0x09]);
    }

    [Fact]
    public void Machine_OpmIsMixedByDefault_AndCanBeRemoved()
    {
        var machine = new Mz1500Machine();
        Assert.True(machine.OpmEnabled);
        Assert.Contains(machine.Opm, machine.Mixer.Chips);

        machine.OpmEnabled = false;
        Assert.DoesNotContain(machine.Opm, machine.Mixer.Chips);

        machine.OpmEnabled = true;
        Assert.Contains(machine.Opm, machine.Mixer.Chips);
        Assert.Equal(0, machine.Opm.ReadStatus() & 0x7F); // chip was reset on re-install
    }

    [Fact]
    public void Machine_RunsFrames_WithOpmEnabled()
    {
        var machine = new Mz1500Machine();
        for (var frame = 0; frame < 5; frame++)
        {
            machine.RunFrame();
        }

        Assert.Equal(5, machine.FrameCount);
    }

    [Fact]
    public void Machine_SetOpmChipClock_AcceptsStandardClock()
    {
        var machine = new Mz1500Machine();
        machine.SetOpmChipClock(Ym2151.StandardClockHz);
        Assert.Equal(Ym2151.StandardClockHz, machine.Opm.ChipClockHz);
        machine.SetOpmChipClock(Ym2151.ReferenceClockHz);
        Assert.Equal(Ym2151.ReferenceClockHz, machine.Opm.ChipClockHz);
    }
}
