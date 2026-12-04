using Mz1500.Core.Io;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the Z80 SIO register protocol, BISYNC hunt synchronization,
/// shifting and interrupt behavior. The clocks are set equal to the CPU clock
/// so that one 8 bit byte takes exactly 8 T states.
/// </summary>
public class Z80SioTests
{
    private const int PortAData = 0xF4;
    private const int PortAControl = 0xF6;
    private const int PortBControl = 0xF7;
    private const double ByteT = 8.0; // one byte = 8 clocks at x1, 8 bit

    private readonly Z80Sio sio = new(1_000_000.0);

    public Z80SioTests()
    {
        sio.Reset();
        sio.SetTxClock(0, 1_000_000.0);
        sio.SetRxClock(0, 1_000_000.0);
        sio.SetTxClock(1, 1_000_000.0);
        sio.SetRxClock(1, 1_000_000.0);
    }

    private void ConfigureBiSyncChannelA(byte wr3 = 0xD3)
    {
        sio.WritePort(PortAControl, 0x04); // select WR4
        sio.WritePort(PortAControl, 0x10); // BISYNC, x1 clock
        sio.WritePort(PortAControl, 0x06); // select WR6
        sio.WritePort(PortAControl, 0x16); // sync character 1
        sio.WritePort(PortAControl, 0x07); // select WR7
        sio.WritePort(PortAControl, 0x16); // sync character 2
        sio.WritePort(PortAControl, 0x03); // select WR3
        sio.WritePort(PortAControl, wr3); // 8 bit, receive enable, enter hunt
    }

    [Fact]
    public void PortMapping_ChannelsAreIndependent()
    {
        // Enter hunt on channel B only.
        sio.WritePort(PortBControl, 0x04);
        sio.WritePort(PortBControl, 0x10); // MONOSYNC
        sio.WritePort(PortBControl, 0x06);
        sio.WritePort(PortBControl, 0x16);
        sio.WritePort(PortBControl, 0x03);
        sio.WritePort(PortBControl, 0xD1); // 8 bit, receive enable, hunt

        var rr0B = sio.ReadPort(PortBControl);
        var rr0A = sio.ReadPort(PortAControl);

        Assert.Equal(0x10, rr0B & 0x10); // channel B hunting
        Assert.Equal(0x00, rr0A & 0x10); // channel A still synchronized
    }

    [Fact]
    public void Hunt_BiSyncCharactersEstablishSynchronization()
    {
        var syncOutputs = new List<bool>();
        sio.SyncOutputChanged += (_, level) => syncOutputs.Add(level);

        ConfigureBiSyncChannelA(0xD1); // hunt, sync characters buffered

        Assert.Equal(0x10, sio.ReadPort(PortAControl) & 0x10); // hunting

        sio.ReceiveByte(0, 0x16);
        sio.ReceiveByte(0, 0x16);
        sio.AdvanceTo(ByteT * 2 + 1);

        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x10); // synchronized
        Assert.Equal([true, false], syncOutputs);

        // WR3 bit1 = 0: the sync characters themselves are buffered
        Assert.Equal(0x16, sio.ReadPort(PortAData));
        Assert.Equal(0x16, sio.ReadPort(PortAData));
    }

    [Fact]
    public void Hunt_SyncCharactersAreNotBuffered_WhenWr3Bit1Set()
    {
        ConfigureBiSyncChannelA(0xD3); // hunt, sync characters not buffered

        sio.ReceiveByte(0, 0x16);
        sio.ReceiveByte(0, 0x16);
        sio.ReceiveByte(0, 0xA5);
        sio.AdvanceTo(ByteT * 3 + 1);

        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x10);
        Assert.Equal(0xA5, sio.ReadPort(PortAData));
        Assert.Equal(0x00, sio.ReadPort(PortAData)); // buffer drained
    }

    [Fact]
    public void Hunt_WrongSecondSyncCharacterRestartsHunt()
    {
        ConfigureBiSyncChannelA(0xD3);

        sio.ReceiveByte(0, 0x16); // matches WR6
        sio.ReceiveByte(0, 0x24); // does not match WR7
        sio.ReceiveByte(0, 0x16);
        sio.ReceiveByte(0, 0x16);
        sio.AdvanceTo(ByteT * 4 + 1);

        // The mismatching byte restores the "expect sync1" state, so the
        // following 16h 16h pair establishes synchronization at byte 4.
        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x10);
    }

    [Fact]
    public void Receive_InterruptStaysRequestedUntilTheDataIsRead()
    {
        ConfigureBiSyncChannelA(0xD3);

        // WR1 ch.A = 0x10: interrupt on all received characters
        sio.WritePort(PortAControl, 0x01);
        sio.WritePort(PortAControl, 0x10);
        // vector on channel B with the status affects bit
        sio.WritePort(PortBControl, 0x02);
        sio.WritePort(PortBControl, 0x20);
        sio.WritePort(PortBControl, 0x01);
        sio.WritePort(PortBControl, 0x04);

        sio.ReceiveByte(0, 0x16);
        sio.ReceiveByte(0, 0x16);
        sio.AdvanceTo(ByteT * 2 + 1);
        Assert.False(sio.InterruptRequested);

        sio.ReceiveByte(0, 0x42);
        sio.AdvanceTo(ByteT * 3 + 1);

        Assert.True(sio.InterruptRequested);
        // channel A receive: affect = 4 | 2 -> vector = (0x20 & 0xF1) | (6 << 1)
        Assert.Equal(0x2C, sio.InterruptVector);

        Assert.Equal(0x42, sio.ReadPort(PortAData));
        Assert.False(sio.InterruptRequested);
    }

    [Fact]
    public void ReceiveOverflow_RaisesErrorInterruptAndRR1Overrun()
    {
        ConfigureBiSyncChannelA(0xD3);

        sio.ReceiveByte(0, 0x16);
        sio.ReceiveByte(0, 0x16);
        for (var data = 1; data <= 5; data++)
        {
            sio.ReceiveByte(0, data); // four fill the receive FIFO, the fifth overflows
        }

        sio.AdvanceTo(ByteT * 7 + 1);

        Assert.True(sio.InterruptRequested); // error interrupt has priority

        sio.WritePort(PortAControl, 0x01); // select RR1
        var rr1 = sio.ReadPort(PortAControl);
        Assert.Equal(0x20, rr1 & 0x20); // overrun

        sio.WritePort(PortAControl, 0x30); // WR0: error reset
        Assert.False(sio.InterruptRequested);

        sio.WritePort(PortAControl, 0x01);
        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x20);
    }

    [Fact]
    public void Transmit_ShiftsOutTheByteThenUnderruns()
    {
        var sent = new List<int>();
        var idleCount = 0;
        sio.DataSent += (_, data) => sent.Add(data);
        sio.TransmitIdle += _ => idleCount++;

        ConfigureBiSyncChannelA(0xD3);

        // 8 data bits on transmit, transmitter still disabled
        sio.WritePort(PortAControl, 0x05);
        sio.WritePort(PortAControl, 0xC0);
        // data first, then enable the transmitter
        sio.WritePort(PortAData, 0xA5);
        sio.WritePort(PortAControl, 0x05);
        sio.WritePort(PortAControl, 0xC8);

        sio.AdvanceTo(ByteT + 1); // load into the shift register
        Assert.Empty(sent);

        sio.AdvanceTo(ByteT * 2 + 1); // shift out
        Assert.Single(sent);
        Assert.Equal(0xA5, sent[0]);
        Assert.Equal(2, idleCount); // TXDONE pulses while the buffer is empty (load + shift events)
        Assert.Equal(0x04, sio.ReadPort(PortAControl) & 0x04); // send buffer empty

        sio.AdvanceTo(ByteT * 3 + 1); // nothing left: underrun
        Assert.Equal(0x40, sio.ReadPort(PortAControl) & 0x40);

        sio.WritePort(PortAControl, 0xC0); // WR0: reset transmit underrun
        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x40);
    }

    [Fact]
    public void ChannelReset_ClearsRegistersAndPendingInterrupts()
    {
        ConfigureBiSyncChannelA(0xD3);
        sio.WritePort(PortAControl, 0x01);
        sio.WritePort(PortAControl, 0x10); // receive interrupts enabled

        sio.ReceiveByte(0, 0x16);
        sio.ReceiveByte(0, 0x16);
        sio.ReceiveByte(0, 0x99);
        sio.AdvanceTo(ByteT * 3 + 1);
        Assert.True(sio.InterruptRequested);

        sio.WritePort(PortAControl, 0x18); // WR0: channel reset

        Assert.False(sio.InterruptRequested);
        Assert.Equal(0x00, sio.ReadPort(PortAData)); // buffers cleared
        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x01); // no receive data
    }

    [Fact]
    public void Wr5_RtsAndDtrOutputsFollowTheRegisterBits()
    {
        var rts = new List<bool>();
        var dtr = new List<bool>();
        sio.RtsChanged += (_, level) => rts.Add(level);
        sio.DtrChanged += (_, level) => dtr.Add(level);

        sio.WritePort(PortAControl, 0x05);
        sio.WritePort(PortAControl, 0x0A); // RTS bit = 1 pulls the line low
        Assert.Equal([false], rts);

        sio.WritePort(PortAControl, 0x05);
        sio.WritePort(PortAControl, 0x88); // RTS high again, DTR low
        Assert.Equal([false, true], rts);
        Assert.Equal([false], dtr);
    }

    [Fact]
    public void DcdTransition_RaisesStatusInterruptReflectedInRr0()
    {
        ConfigureBiSyncChannelA(0xD3);
        sio.WritePort(PortAControl, 0x01);
        sio.WritePort(PortAControl, 0x01); // WR1: external/status interrupt enabled

        Assert.Equal(0x00, sio.ReadPort(PortAControl) & 0x08); // DCD high

        sio.WriteSignal(SioSignal.Dcd, 0, 0, 1);

        Assert.True(sio.InterruptRequested);
        Assert.Equal(0x08, sio.ReadPort(PortAControl) & 0x08); // DCD low

        sio.WritePort(PortAControl, 0x10); // WR0: reset status interrupt
        Assert.False(sio.InterruptRequested);
    }
}
