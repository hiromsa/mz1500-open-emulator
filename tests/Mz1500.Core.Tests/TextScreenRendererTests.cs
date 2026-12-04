using Mz1500.Core.Memory;
using Mz1500.Core.Video;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the text screen renderer.
/// </summary>
public class TextScreenRendererTests
{
    private readonly Mz1500Memory memory = new();
    private readonly TextScreen screen;
    private readonly TextScreenRenderer renderer;
    private readonly byte[] frameBuffer = new byte[320 * 200];

    public TextScreenRendererTests()
    {
        memory.Reset();
        screen = new TextScreen(memory);
        renderer = new TextScreenRenderer(memory, screen);
    }

    private void PutCell(int row, int column, byte code, byte attribute)
    {
        var cell = row * 40 + column;
        memory.Vram[cell] = code;
        memory.Vram[0x800 + cell] = attribute;
    }

    [Fact]
    public void CharacterPattern_IsRenderedWithForegroundAndBackgroundColors()
    {
        // Character 'A' (code 01h in the MZ display code set), white on black.
        PutCell(0, 0, 0x01, 0x70);

        // Give the font a known pattern: vertical bar on the first font line.
        memory.FontRom[(0x01 << 3) + 0] = 0xF0; // top line: ####....

        renderer.RenderScanline(0, frameBuffer);

        Assert.Equal(7, frameBuffer[0]); // foreground (white)
        Assert.Equal(7, frameBuffer[1]);
        Assert.Equal(7, frameBuffer[2]);
        Assert.Equal(7, frameBuffer[3]);
        Assert.Equal(0, frameBuffer[4]); // background (black)
        Assert.Equal(0, frameBuffer[5]);
        Assert.Equal(0, frameBuffer[6]);
        Assert.Equal(0, frameBuffer[7]);
        // Second column keeps the reset attribute (71h): blue background.
        Assert.Equal(1, frameBuffer[8]);
    }

    [Fact]
    public void FontPatternLine_SelectsTheRowWithinTheCharacterCell()
    {
        PutCell(2, 0, 0x01, 0x70); // row 2 -> scanlines 16-23

        memory.FontRom[(0x01 << 3) + 5] = 0x0F; // fifth line: ....####

        var scanline = 2 * 8 + 5;
        renderer.RenderScanline(scanline, frameBuffer);

        Assert.Equal(0, frameBuffer[scanline * 320 + 0]);
        Assert.Equal(7, frameBuffer[scanline * 320 + 7]);
    }

    [Fact]
    public void AttributeBit7_SelectsCharacterCodeBit11()
    {
        // Color attribute bit 7 extends the character code to 512 entries;
        // keep the foreground white (70h) in the lower bits.
        PutCell(0, 0, 0x00, 0x70 | 0x80);

        // Character code becomes 800h in the font ROM (bit 11 set).
        memory.FontRom[0x800] = 0xFF;

        renderer.RenderScanline(0, frameBuffer);

        Assert.Equal(7, frameBuffer[0]); // foreground from the second half of the font ROM
    }

    [Fact]
    public void PaletteWrite_RendererKeepsRawColorNumbers()
    {
        PutCell(0, 0, 0x00, 0x70); // white on black

        memory.FontRom[0] = 0xFF;
        screen.WritePort(0xF1, 0x71); // palette[7] = 1 (blue)

        renderer.RenderScanline(0, frameBuffer);

        // The renderer must NOT apply the palette: the frame buffer keeps the
        // raw color number (7) and the display side applies the F1h palette.
        Assert.Equal(7, frameBuffer[0]);
        Assert.Equal(1, screen.Palette[7]);
    }

    [Fact]
    public void PcgPriority_PcgOverlaysText()
    {
        PutCell(0, 0, 0x00, 0x70);
        var cell = 0;
        memory.Vram[0x400 + cell] = 0x00; // PCG code 0
        memory.Vram[0xC00 + cell] = 0x08; // PCG enabled

        memory.FontRom[0] = 0xF0; // text covers the left half of the cell
        // PCG planes: B+R = magenta (3)
        memory.PcgRam[0] = 0x0F; // plane B: right half
        memory.PcgRam[0x2000] = 0x0F; // plane R

        screen.WritePort(0xF0, 0x01); // PCG visible, text in front

        renderer.RenderScanline(0, frameBuffer);

        // Text foreground (7) wins on the left half,
        // PCG color (3) shows where text has no dots.
        Assert.Equal(7, frameBuffer[0]);
        Assert.Equal(3, frameBuffer[4]);
    }

    [Fact]
    public void PcgInFront_PcgWinsOverTextForeground()
    {
        PutCell(0, 0, 0x00, 0x70);
        memory.Vram[0x400] = 0x00;
        memory.Vram[0xC00] = 0x08;

        memory.FontRom[0] = 0xF0; // text covers the left half of the cell
        memory.PcgRam[0x4000] = 0xF0; // plane G: left half

        screen.WritePort(0xF0, 0x03); // PCG visible and in front

        renderer.RenderScanline(0, frameBuffer);

        // PCG color (green = 4) wins over the text foreground on the left half,
        // right half has no PCG and no text dots -> background.
        Assert.Equal(4, frameBuffer[0]);
        Assert.Equal(0, frameBuffer[4]);
    }
}
