using Mz1500.Core.Io;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the Z80 PIO control word processing and the mode 3 interrupt
/// generation, using the same setup sequence as the GALAGA sample cartridge
/// (mode 3, direction 3Fh, interrupt control 37h, mask EFh, vector 38h).
/// </summary>
public class Z80PioTests
{
    private readonly Z80Pio pio = new();

    private void SetupGalagaStylePortA()
    {
        pio.WritePort(0xFC, 0xCF); // mode 3, direction follows
        pio.WritePort(0xFC, 0x3F); // direction: bits 0-5 input
        pio.WritePort(0xFC, 0x37); // interrupt control: OR, active high, mask follows
        pio.WritePort(0xFC, 0xEF); // mask: monitor PA4 only (8253 OUT0)
        pio.WritePort(0xFC, 0x38); // interrupt vector
    }

    [Fact]
    public void Mode3_MonitoredLineRising_RequestsInterruptWithVector()
    {
        SetupGalagaStylePortA();
        pio.WritePort(0xFC, 0x83); // enable interrupts

        // PA4 rising edge (8253 OUT0 going high) requests the interrupt.
        pio.SetPortAInput(0x10, 0x10);
        Assert.True(pio.InterruptRequested);

        // The acknowledgement returns the vector and clears the request.
        Assert.Equal((byte?)0x38, pio.AcknowledgeInterrupt());
        Assert.False(pio.InterruptRequested);
    }

    [Fact]
    public void Mode3_RequestIsRearmedOnlyWhenTheLineChanges()
    {
        SetupGalagaStylePortA();
        pio.WritePort(0xFC, 0x83); // enable interrupts

        pio.SetPortAInput(0x10, 0x10); // rising edge: request
        pio.AcknowledgeInterrupt();

        // The line staying high must not request again (level is ignored).
        pio.SetPortAInput(0x10, 0x10);
        Assert.False(pio.InterruptRequested);

        // Falling then rising edge requests again, like the next 8253 period.
        pio.SetPortAInput(0x10, 0x00);
        Assert.False(pio.InterruptRequested);
        pio.SetPortAInput(0x10, 0x10);
        Assert.True(pio.InterruptRequested);
    }

    [Fact]
    public void Mode3_UnmonitoredLineDoesNotRequest()
    {
        SetupGalagaStylePortA();
        pio.WritePort(0xFC, 0x83); // enable interrupts

        // PA5 (OUT2) is masked off by EFh.
        pio.SetPortAInput(0x20, 0x20);
        Assert.False(pio.InterruptRequested);
    }

    [Fact]
    public void InterruptControlWithMaskFollow_DisablesInterruptsUntilMaskWrite()
    {
        SetupGalagaStylePortA();

        // The interrupt control word 37h disabled the interrupts again; the
        // line state change while disabled does not request anything.
        pio.SetPortAInput(0x10, 0x10);
        Assert.False(pio.InterruptRequested);
    }

    [Fact]
    public void DisabledInterrupts_AreNotAcknowledged()
    {
        SetupGalagaStylePortA();

        // The request cannot be raised because the interrupt is still disabled.
        pio.SetPortAInput(0x10, 0x10);
        Assert.Null(pio.AcknowledgeInterrupt());
    }

    [Fact]
    public void DataRead_CombinesInputPinsAndOutputBits()
    {
        pio.WritePort(0xFC, 0xCF); // mode 3
        pio.WritePort(0xFC, 0x3F); // bits 0-5 input, bits 6-7 output
        pio.WritePort(0xFE, 0xC0); // port A data: output bits 6-7 high

        pio.SetPortAInput(0x3F, 0x0F);

        Assert.Equal(0xCF, pio.ReadPort(0xFE));
    }

    [Fact]
    public void Mode0Output_DataReadReturnsTheWrittenValue()
    {
        pio.WritePort(0xFC, 0x0F); // port A mode 0 (output)
        pio.WritePort(0xFE, 0xA5);

        Assert.Equal(0xA5, pio.ReadPort(0xFE));
    }

    [Fact]
    public void Reset_DisablesInterruptsAndClearsRequests()
    {
        SetupGalagaStylePortA();
        pio.WritePort(0xFC, 0x83);
        pio.SetPortAInput(0x10, 0x10);

        pio.Reset();

        Assert.False(pio.InterruptRequested);
        Assert.Null(pio.AcknowledgeInterrupt());
    }
}
