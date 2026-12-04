using Mz1500.Core.Io;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the 8255 PPI register behavior.
/// </summary>
public class I8255Tests
{
    private readonly I8255 ppi = new();

    [Fact]
    public void Reset_MakesAllPinsInputs()
    {
        ppi.Reset();

        // Port C reads the externally driven inputs (zero after reset).
        Assert.Equal(0x00, ppi.Read(0xE002));
    }

    [Fact]
    public void Mode0_OutputPorts_ReadBackTheWrittenValue()
    {
        ppi.Reset();

        // Control word 80h: all ports output.
        ppi.Write(0xE003, 0x80);
        ppi.Write(0xE000, 0x55);

        Assert.Equal(0x55, ppi.Read(0xE000));
    }

    [Fact]
    public void Mode0_InputPorts_ReadTheExternalSignals()
    {
        ppi.Reset();

        // Control word 9Bh: all ports input.
        ppi.Write(0xE003, 0x9B);

        ppi.SetPortBInput(0x3C);
        Assert.Equal(0x3C, ppi.Read(0xE001));
    }

    [Fact]
    public void PortC_ReadsMixesInputsAndOutputs()
    {
        ppi.Reset();

        // Control word 88h: port C upper half input, lower half output.
        ppi.Write(0xE003, 0x88);
        ppi.Write(0xE002, 0x21); // low nibble output

        ppi.SetVBlank(false); // PC7 = 1 (display period)

        // Upper nibble from inputs (bit7=1, bits 6-4=0), lower nibble from the output register.
        Assert.Equal(0x80 | 0x01, ppi.Read(0xE002));
    }

    [Fact]
    public void PortCBitSetReset_ModifiesTheOutputRegister()
    {
        ppi.Reset();
        ppi.Write(0xE003, 0x80); // all output

        ppi.Write(0xE003, 0x01); // set PC0
        ppi.Write(0xE003, 0x03); // set PC1
        ppi.Write(0xE003, 0x00); // reset PC0

        Assert.Equal(0x02, ppi.Read(0xE002));
    }

    [Fact]
    public void SetVBlank_DrivesPortCBit7()
    {
        ppi.Reset();
        ppi.Write(0xE003, 0x9B); // all input

        ppi.SetVBlank(true);
        Assert.Equal(0x00, ppi.Read(0xE002) & 0x80);

        ppi.SetVBlank(false);
        Assert.Equal(0x80, ppi.Read(0xE002) & 0x80);
    }

    [Fact]
    public void SetBlink_DrivesPortCBit6()
    {
        ppi.Reset();
        ppi.Write(0xE003, 0x9B);

        ppi.SetBlink(true);
        Assert.Equal(0x40, ppi.Read(0xE002) & 0x40);

        ppi.SetBlink(false);
        Assert.Equal(0x00, ppi.Read(0xE002) & 0x40);
    }

    [Fact]
    public void PortAWrittenEvent_IsRaisedOnWrite()
    {
        byte? written = null;
        ppi.PortAWritten += data => written = data;

        ppi.Write(0xE000, 0x07);

        Assert.Equal((byte?)0x07, written);
    }

    [Fact]
    public void HandlesAddress_CoversE000ToE003Only()
    {
        Assert.True(ppi.HandlesAddress(0xE000));
        Assert.True(ppi.HandlesAddress(0xE003));
        Assert.False(ppi.HandlesAddress(0xE004));
        Assert.False(ppi.HandlesAddress(0xDFFF));
    }
}
