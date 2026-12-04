using Mz1500.Core.Machine;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Tests;

public class Mb8876FdcTests
{
    private const double ClockHz = HardwareConstants.CpuClockHz;

    [Fact]
    public void Mb8876Registers_AreActiveLow()
    {
        var fdc = new Mb8876Fdc(ClockHz);
        // Track and sector registers invert written/read values.
        fdc.WriteRegister(1, unchecked((byte)~0x15));
        fdc.WriteRegister(2, unchecked((byte)~0x09));
        Assert.Equal(unchecked((byte)~0x15), fdc.ReadRegister(1));
        Assert.Equal(unchecked((byte)~0x09), fdc.ReadRegister(2));

        // Status bit7 (NOT READY) is active-high internally, so active-low read yields bit7=0.
        var rawStatus = fdc.ReadRegister(0);
        Assert.Equal(0, rawStatus & 0x80);
    }

    [Fact]
    public void SeekRestoreAndReadSector_WorkWithInvertedDataBus()
    {
        var fdc = new Mb8876Fdc(ClockHz);
        fdc.SetDriveType(0, FloppyMediaType.Media2D);
        var raw = new byte[40 * 2 * 16 * 256];
        for (var i = 0; i < 256; i++)
        {
            raw[(2 * 16 + 3) * 256 + i] = (byte)(i ^ 0x5A); // cylinder 1, side 0, sector 4
        }

        Assert.True(fdc.OpenDisk(0, raw, ".2d"));
        fdc.SetMotor(true);
        fdc.SelectDrive(0);
        fdc.SelectSide(0);

        // Seek to track 1: write ~1 to data reg, issue Seek (0x10).
        fdc.WriteRegister(3, unchecked((byte)~0x01));
        fdc.WriteRegister(0, unchecked((byte)~0x10));
        fdc.AdvanceTo(0.05 * ClockHz); // 50ms > 6ms seek

        Assert.False(fdc.IrqActive == false); // IRQ raised on seek completion
        Assert.Equal(unchecked((byte)~0x01), fdc.ReadRegister(1));

        // Read Sector 4 on Track 1: write ~4 to sector reg, issue Read Data (0x80).
        fdc.WriteRegister(2, unchecked((byte)~0x04));
        fdc.WriteRegister(0, unchecked((byte)~0x80));

        var received = new List<byte>();
        var t = 0.05 * ClockHz;
        while (received.Count < 256 && t < 1.0 * ClockHz)
        {
            t += 100;
            fdc.AdvanceTo(t);
            if (fdc.DrqActive)
            {
                received.Add((byte)~fdc.ReadRegister(3));
            }
        }

        Assert.Equal(256, received.Count);
        for (var i = 0; i < 256; i++)
        {
            Assert.Equal((byte)(i ^ 0x5A), received[i]);
        }

        Assert.True(fdc.IrqActive);
        var st = (byte)~fdc.ReadRegister(0);
        Assert.Equal(0, st & 0x1D); // no BUSY/CRC/RECNFND/LOST
    }

    [Fact]
    public void WriteSector_UpdatesImageAndRespectsWriteProtect()
    {
        var fdc = new Mb8876Fdc(ClockHz);
        fdc.SetDriveType(0, FloppyMediaType.Media2D);
        var raw = new byte[40 * 2 * 16 * 256];
        Assert.True(fdc.OpenDisk(0, raw, ".2d"));
        fdc.SetMotor(true);
        fdc.SelectDrive(0);
        fdc.SelectSide(0);

        // Write Sector 1 on Track 0 (command 0xA0).
        fdc.WriteRegister(1, unchecked((byte)~0x00));
        fdc.WriteRegister(2, unchecked((byte)~0x01));
        fdc.WriteRegister(0, unchecked((byte)~0xA0));

        var sent = 0;
        var t = 0.0;
        while (sent < 256 && t < 1.0 * ClockHz)
        {
            t += 100;
            fdc.AdvanceTo(t);
            if (fdc.DrqActive)
            {
                fdc.WriteRegister(3, unchecked((byte)~(byte)(sent + 0x10)));
                sent++;
            }
        }

        Assert.Equal(256, sent);
        fdc.AdvanceTo(t + 1000);
        Assert.True(fdc.IrqActive);

        var disk = fdc.GetDisk(0);
        Assert.True(disk.GetTrack(0, 0));
        Assert.True(disk.GetSector(0, 0, 0));
        Assert.Equal(0x10, disk.ReadSectorByte(0));
        Assert.Equal(0x0F, disk.ReadSectorByte(255));

        // Now write protect and verify Write Data fails with WRITEFAULT (bit5).
        fdc.SetDiskProtected(0, true);
        fdc.WriteRegister(0, unchecked((byte)~0xA0));
        fdc.AdvanceTo(t + 10000);
        var status = (byte)~fdc.ReadRegister(0);
        Assert.NotEqual(0, status & 0x20);
    }

    [Fact]
    public void WriteTrack_FormatsNewTrackAndSectors()
    {
        var fdc = new Mb8876Fdc(ClockHz);
        fdc.SetDriveType(0, FloppyMediaType.Media2D);
        Assert.True(fdc.OpenDisk(0, FloppyDiskImage.CreateBlankD88Bytes(FloppyMediaType.Media2D), ".d88"));
        fdc.SetMotor(true);
        fdc.SelectDrive(0);
        fdc.SelectSide(0);

        // Build minimal Write Track stream for 1 sector (C=0, H=0, R=1, N=1 -> 256 bytes).
        var stream = new List<byte>();
        stream.AddRange(Enumerable.Repeat((byte)0x4E, 16));
        stream.AddRange(Enumerable.Repeat((byte)0x00, 12));
        stream.AddRange([0xF5, 0xF5, 0xF5, 0xFE, 0x00, 0x00, 0x01, 0x01, 0xF7]);
        stream.AddRange(Enumerable.Repeat((byte)0x4E, 22));
        stream.AddRange(Enumerable.Repeat((byte)0x00, 12));
        stream.AddRange([0xF5, 0xF5, 0xF5, 0xFB]);
        for (var i = 0; i < 256; i++) stream.Add((byte)(0xA0 + (i & 0x0F)));
        stream.Add(0xF7);
        while (stream.Count < 6250) stream.Add(0x4E);

        fdc.WriteRegister(0, unchecked((byte)~0xF0)); // Write Track
        var idx = 0;
        var t = 0.0;
        while (idx < stream.Count && t < 1.0 * ClockHz)
        {
            t += 100;
            fdc.AdvanceTo(t);
            if (fdc.DrqActive)
            {
                fdc.WriteRegister(3, unchecked((byte)~stream[idx++]));
            }
        }

        Assert.Equal(6250, idx);
        var disk = fdc.GetDisk(0);
        Assert.True(disk.GetTrack(0, 0));
        Assert.Equal(1, disk.SectorCount);
        Assert.True(disk.GetSector(0, 0, 0));
        Assert.Equal(0xA0, disk.ReadSectorByte(0));
        Assert.Equal(0xAF, disk.ReadSectorByte(15));
    }

    [Fact]
    public void Interface_HandlesDriveMotorTimersActiveLowSideAndIrq()
    {
        var fdc = new Mb8876Fdc(ClockHz);
        var iface = new FloppyDiskInterface(fdc, ClockHz);

        // Drive select via DCh bit2=1.
        iface.WritePort(0xDC, 0x05); // drive 1 selected, motor bit=0
        Assert.Equal(1, fdc.SelectedDrive);

        // Motor L->H spins up after 560ms, H->L spins down after 1500ms.
        iface.WritePort(0xDC, 0x84);
        iface.AdvanceTo(0.50 * ClockHz);
        Assert.False(fdc.IsMotorOn);
        iface.AdvanceTo(0.60 * ClockHz);
        Assert.True(fdc.IsMotorOn);

        iface.WritePort(0xDC, 0x04);
        iface.AdvanceTo(1.80 * ClockHz);
        Assert.True(fdc.IsMotorOn);
        iface.AdvanceTo(2.20 * ClockHz);
        Assert.False(fdc.IsMotorOn);

        // DDh passes bit0 directly (matching CSP mz700/floppy.cpp & MZDiskExplorer D88 layout):
        // EXT.ROM FFh (bit0=1) -> H=1 (logical Side 0), FEh (bit0=0) -> H=0 (logical Side 1).
        iface.WritePort(0xDD, 0xFF);
        Assert.Equal(1, fdc.SelectedSide);
        iface.WritePort(0xDD, 0xFE);
        Assert.Equal(0, fdc.SelectedSide);

        // DEh density: bit0=0 -> MFM, bit0=1 -> FM.
        iface.WritePort(0xDE, 0x01);
        Assert.False(fdc.GetDisk(0).DriveMfm);
        iface.WritePort(0xDE, 0x00);
        Assert.True(fdc.GetDisk(0).DriveMfm);

        // DFh IRQ enable on DRQ.
        var raw = new byte[40 * 2 * 16 * 256];
        Assert.True(fdc.OpenDisk(0, raw, ".2d"));
        iface.WritePort(0xDC, 0x84);
        iface.AdvanceTo(3.0 * ClockHz);
        iface.WritePort(0xDD, 0xFE); // select H=0 (Track 0, Side 0 of solid .2d)
        iface.WritePort(0xDF, 0x01);
        fdc.WriteRegister(1, unchecked((byte)~0x00));
        fdc.WriteRegister(2, unchecked((byte)~0x01));
        fdc.WriteRegister(0, unchecked((byte)~0x80));

        for (var t = 3.0 * ClockHz; t < 3.5 * ClockHz && !iface.InterruptRequested; t += 100)
        {
            iface.AdvanceTo(t);
            fdc.AdvanceTo(t);
        }

        Assert.True(iface.InterruptRequested);
        iface.AcknowledgeInterrupt();
        Assert.False(iface.InterruptRequested);
    }
}
