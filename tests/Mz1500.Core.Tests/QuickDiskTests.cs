using System.Text;
using Mz1500.Core.Io;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Tests;

/// <summary>
/// Integration tests of the quick disk drive with the SIO: the drive streams
/// the cartridge blocks through the serial channel, and written bytes are
/// recorded back into the block buffer. Clocks are 1 MHz so 1 byte = 8 T.
/// </summary>
public class QuickDiskTests
{
    private const int PortAData = 0xF4;
    private const int PortAControl = 0xF6;
    private const int PortBControl = 0xF7;
    private const double ByteT = 8.0;
    private const double RestoreT = 100.0; // 100 us at 1 MHz

    private readonly Z80Sio sio = new(1_000_000.0);
    private readonly QuickDisk disk;

    public QuickDiskTests()
    {
        disk = new QuickDisk(sio, 1_000_000.0);
        sio.Reset();
        disk.Reset();
        sio.SetTxClock(0, 1_000_000.0);
        sio.SetRxClock(0, 1_000_000.0);
        sio.SetTxClock(1, 1_000_000.0);
        sio.SetRxClock(1, 1_000_000.0);
    }

    private static byte[] BuildMzt(params (byte Attribute, string Name, ushort LoadAddress, ushort ExecAddress, byte[] Body)[] files)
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

    /// <summary>Configures SIO channel A as the quick disk expects: BISYNC 16h/16h.</summary>
    private void ConfigureSioChannelA()
    {
        sio.WritePort(PortAControl, 0x04);
        sio.WritePort(PortAControl, 0x10); // BISYNC, x1
        sio.WritePort(PortAControl, 0x06);
        sio.WritePort(PortAControl, 0x16);
        sio.WritePort(PortAControl, 0x07);
        sio.WritePort(PortAControl, 0x16);
        sio.WritePort(PortAControl, 0x03);
        sio.WritePort(PortAControl, 0xD3); // 8 bit, receive enable, hunt, sync not buffered
    }

    /// <summary>Pulls DTRB low through WR5: the motor starts.</summary>
    private void StartMotor()
    {
        sio.WritePort(PortBControl, 0x05);
        sio.WritePort(PortBControl, 0x80);
    }

    [Fact]
    public void MotorStart_RestoresToHomeThenStreamsTheDisk()
    {
        var body = Enumerable.Range(0, 0x100).Select(i => (byte)(i ^ 0x5A)).ToArray();
        disk.OpenDisk(BuildMzt((0x01, "TEST", 0x1200, 0x1500, body)), isTapeImage: true);
        ConfigureSioChannelA();
        StartMotor();

        Assert.True(disk.IsMotorOn);
        Assert.True(disk.IsHome); // still at home until the restore completes

        // Restore (100 us): the head rewinds and the first byte is offered.
        disk.AdvanceTo(RestoreT);
        sio.AdvanceTo(RestoreT);
        Assert.False(disk.IsHome);

        // The block file follows: 16h 16h then A5 ... Stream until the
        // receiver has latched the sync characters and the first payload.
        disk.AdvanceTo(RestoreT + ByteT * 6);
        sio.AdvanceTo(RestoreT + ByteT * 6);

        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x10); // synchronized
        Assert.Equal(0x01, sio.ReadPort(PortAControl) & 0x01); // receive data available
        Assert.Equal(0xA5, sio.ReadPort(PortAData)); // block file: mark + block count
        Assert.Equal(0x02, sio.ReadPort(PortAData));
        Assert.True(disk.ReadAccessLamp());
    }

    [Fact]
    public void EndOfDisk_RewindsWhileTheMotorIsHeld()
    {
        disk.OpenDisk(BuildMzt((0x01, "T", 0x1200, 0x1500, [1, 2, 3])), isTapeImage: true);
        ConfigureSioChannelA();
        StartMotor();

        // The stream stalls at the first block boundary (the drive waits for
        // the SIO to re-enter hunt), then the 1 second end of disk event
        // fires: with the motor held the drive rewinds to the home position.
        // The end event is registered one second after the last sent byte
        // (about T 100), so assert inside the rewind window.
        var end = RestoreT + 1_000_050;
        disk.AdvanceTo(end);
        sio.AdvanceTo(end);

        Assert.True(disk.IsHome); // reached the end of the disk
        Assert.True(disk.IsMotorOn); // motor held: the drive rewinds

        // After the restore period the head left the home position and the
        // block file is offered from the beginning again.
        disk.AdvanceTo(end + RestoreT);
        sio.AdvanceTo(end + RestoreT);
        Assert.False(disk.IsHome);
        Assert.True(disk.ReadAccessLamp());
    }

    [Fact]
    public void MotorRelease_StopsTheDriveAtTheNextEndOfDisk()
    {
        disk.OpenDisk(BuildMzt((0x01, "T", 0x1200, 0x1500, [1, 2, 3])), isTapeImage: true);
        ConfigureSioChannelA();
        StartMotor();

        var end = RestoreT + 1_200_000;
        disk.AdvanceTo(end);
        sio.AdvanceTo(end);

        // DTRB high: the computer no longer requests the motor.
        sio.WritePort(PortBControl, 0x05);
        sio.WritePort(PortBControl, 0x00);

        // The next end of disk event stops the motor instead of rewinding.
        disk.AdvanceTo(end + 2_400_000);
        sio.AdvanceTo(end + 2_400_000);

        Assert.False(disk.IsMotorOn);
        Assert.True(disk.IsHome);
    }

    [Fact]
    public void WritePath_RecordsSentBytesAsABlock()
    {
        ConfigureSioChannelA();
        StartMotor();

        // RTSA low: the drive enters write mode (WR5: RTS + TX enable + 8 bit).
        sio.WritePort(PortAControl, 0x05);
        sio.WritePort(PortAControl, 0xEA);
        Assert.True(disk.IsWriting);

        // The send buffer holds one byte: shift each byte out before the next.
        sio.WritePort(PortAData, 0xA5);
        disk.AdvanceTo(ByteT);
        sio.AdvanceTo(ByteT); // load into the shift register
        disk.AdvanceTo(ByteT * 2);
        sio.AdvanceTo(ByteT * 2); // shifted out

        sio.WritePort(PortAData, 0x04);
        disk.AdvanceTo(ByteT * 3);
        sio.AdvanceTo(ByteT * 3);
        disk.AdvanceTo(ByteT * 4);
        sio.AdvanceTo(ByteT * 4);

        // Send the break: the drive closes the block with CRC and sync marks.
        sio.WritePort(PortAControl, 0x05);
        sio.WritePort(PortAControl, 0xFA); // WR5 bit4: send break

        var buffer = disk.Image.Buffer;
        Assert.Equal(QuickDiskImage.DataSync, buffer[0]); // sync pair on first data
        Assert.Equal(QuickDiskImage.DataSync, buffer[1]);
        Assert.Equal(0xA5u, buffer[2]);
        Assert.Equal(0x04u, buffer[3]);
        Assert.Equal(QuickDiskImage.DataCrc, buffer[4]); // CRC placeholder pair
        Assert.Equal(QuickDiskImage.DataCrc, buffer[5]);
        Assert.Equal(QuickDiskImage.DataSync, buffer[6]);
        Assert.Equal(QuickDiskImage.DataSync, buffer[7]);
        Assert.Equal(QuickDiskImage.DataBreak, buffer[8]);
        Assert.True(disk.Image.Modified);
    }

    [Fact]
    public void DiskInsertion_IsReflectedInTheSioStatusInputs()
    {
        ConfigureSioChannelA();

        // No disk: DCD-A high -> RR0 bit3 clear.
        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x08);

        disk.OpenDisk(BuildMzt((0x01, "T", 0x1200, 0x1500, [1])), isTapeImage: true);

        // Disk inserted: DCD-A low -> RR0 bit3 set.
        Assert.Equal(0x08, sio.ReadPort(PortAControl) & 0x08);
        Assert.True(disk.IsInserted);
    }

    [Fact]
    public void IsActiveIo_TracksComputerMotorRequestSeparatelyFromCoastDown()
    {
        disk.OpenDisk(BuildMzt((0x01, "T", 0x1200, 0x1500, [1, 2, 3])), isTapeImage: true);
        ConfigureSioChannelA();

        Assert.False(disk.IsMotorOn);
        Assert.False(disk.IsActiveIo);

        // Pulling DTRB low starts the drive under active computer request.
        StartMotor();
        Assert.True(disk.IsMotorOn);
        Assert.True(disk.IsActiveIo);

        // Releasing DTRB (motor off request) immediately clears IsActiveIo even
        // while the drive is still spinning down until EndOfDisk.
        sio.WritePort(PortBControl, 0x05);
        sio.WritePort(PortBControl, 0x00);
        Assert.True(disk.IsMotorOn);
        Assert.False(disk.IsActiveIo);

        // Reset clears both flags cleanly.
        StartMotor();
        Assert.True(disk.IsActiveIo);
        disk.Reset();
        Assert.False(disk.IsMotorOn);
        Assert.False(disk.IsActiveIo);
    }
}
