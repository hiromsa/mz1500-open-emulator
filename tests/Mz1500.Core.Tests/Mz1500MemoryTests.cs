using Mz1500.Core.Memory;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the memory system: bank switching and the mapped contents.
/// </summary>
public class Mz1500MemoryTests
{
    private readonly Mz1500Memory memory = new();

    private byte Read(int address) => memory.Read(address);

    private void Write(int address, byte value) => memory.Write(address, value);

    [Fact]
    public void Reset_MapsMonitorRomAndVram()
    {
        memory.Reset();

        Assert.Equal(MemoryBankFlags.MonitorLow | MemoryBankFlags.MonitorHigh, memory.Banks);
    }

    [Fact]
    public void Reset_FillsColorAttributesWithInitialValue()
    {
        memory.Reset();

        // The font color area (D800h-DBFFh) starts with white on blue (71h).
        Assert.Equal(0x71, memory.Vram[0x800]);
        Assert.Equal(0x71, memory.Vram[0x800 + 0x3FF]);
        Assert.Equal(0x00, memory.Vram[0]); // text area starts cleared
    }

    [Fact]
    public void Write_ToVramArea_IsVisibleWhileMonitorHighBankIsMapped()
    {
        memory.Reset();

        Write(0xD123, 0x5A);

        Assert.Equal(0x5A, memory.Vram[0x123]);
        Assert.Equal(0x5A, Read(0xD123));
    }

    [Fact]
    public void OutE1_MapsWholeHighAreaToRam()
    {
        memory.Reset();

        memory.WriteControlPort(0xE1, 0);

        Write(0xD123, 0x5A);
        Assert.Equal(0x5A, memory.Ram[0xD123]);
        Assert.Equal(0x5A, Read(0xD123));

        // VRAM is not visible while the RAM bank is mapped.
        Assert.Equal(0x00, memory.Vram[0x123]);
    }

    [Fact]
    public void OutE3_RestoresVramMapping()
    {
        memory.Reset();
        memory.WriteControlPort(0xE1, 0);
        memory.WriteControlPort(0xE3, 0);

        Write(0xD000, 0x11);

        Assert.Equal(0x11, memory.Vram[0]);
    }

    [Fact]
    public void Write_ToMonitorRomArea_IsIgnoredWhileMonitorLowIsMapped()
    {
        memory.Reset();

        Write(0x0100, 0xFF);

        Assert.Equal(0x00, memory.Ram[0x0100]);
    }

    [Fact]
    public void OutE0_MapsLowAreaToRam_AndE2RestoresRom()
    {
        memory.Reset();
        memory.WriteControlPort(0xE0, 0);

        Write(0x0100, 0x42);
        Assert.Equal(0x42, Read(0x0100));
        Assert.Equal(0x42, memory.Ram[0x0100]);

        memory.WriteControlPort(0xE2, 0);
        Assert.Equal(MemoryBankFlags.MonitorLow | MemoryBankFlags.MonitorHigh, memory.Banks);
    }

    [Fact]
    public void OutE5_MapsPcgPlane_AndE6UnmapsIt()
    {
        memory.Reset();
        memory.WriteControlPort(0xE1, 0); // all RAM so writes to D000h hit the RAM first

        memory.WriteControlPort(0xE5, 1); // plane B

        Write(0xD000, 0xAB);
        Assert.Equal(0xAB, memory.PcgRam[0]);
        Assert.Equal(0xAB, Read(0xD000));

        // F000h-FFFFh reads FFh while PCG is mapped.
        Assert.Equal(0xFF, Read(0xF000));

        memory.WriteControlPort(0xE6, 0);
        Assert.Equal(0x00, memory.Ram[0xD000]);
        Assert.Equal(0x00, Read(0xD000));
    }

    [Fact]
    public void OutE5_SelectsPlaneByDataValue()
    {
        memory.Reset();
        memory.WriteControlPort(0xE5, 3); // plane G

        Write(0xD800, 0x77);

        Assert.Equal(0x77, memory.PcgRam[2 * Mz1500Memory.PcgPlaneSize + 0x800]);
    }

    [Fact]
    public void OutE5WithBankZero_MapsFontRomReadOnly()
    {
        memory.Reset();
        memory.WriteControlPort(0xE5, 0);

        // Writes are discarded while the font ROM is mapped.
        Write(0xD000, 0xFF);
        Assert.Equal(0x00, memory.FontRom[0]);
        // Reads return the font ROM contents (all zeros unless a ROM is loaded).
        Assert.Equal(0x00, Read(0xD000));
    }

    [Fact]
    public void LoadExtRom_6KbImage_IsMappedAtE800()
    {
        memory.Reset();

        var image = new byte[0x1800];
        Array.Fill(image, (byte)0xAB);

        memory.LoadExtRom(image);

        // E7FF (below the mapped area) keeps the reset fill value.
        Assert.Equal(0xFF, Read(0xE7FF));
        // E800 onward contains the image.
        Assert.Equal(0xAB, Read(0xE800));
    }

    [Fact]
    public void ExtRom_IsMappedAtHighArea_WhileMonitorHighBankIsSet()
    {
        memory.Reset();
        var image = new byte[0x2000];
        image[0] = 0x12;
        image[0x1FFF] = 0x34;
        memory.LoadExtRom(image);

        Assert.Equal(0x12, Read(0xE000));
        Assert.Equal(0x34, Read(0xFFFF));
    }
}
