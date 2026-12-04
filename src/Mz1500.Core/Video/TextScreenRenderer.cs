using Mz1500.Core.Memory;

namespace Mz1500.Core.Video;

/// <summary>
/// Renders the MZ-1500 text screen (with PCG overlay) into a 320x200 frame buffer
/// of color numbers (0-7), one scanline at a time, exactly like the video hardware
/// does. The F1h palette is NOT applied here: like the hardware palette RAM it is
/// applied once when the frame is displayed (GUI/CLI).
/// </summary>
public sealed class TextScreenRenderer(Mz1500Memory memory, TextScreen screen)
{
    /// <summary>
    /// Renders a single scanline (0-199) into the frame buffer (320 bytes of palette indexes).
    /// </summary>
    public void RenderScanline(int scanline, byte[] frameBuffer)
    {
        var vram = memory.Vram;
        var font = memory.FontRom;
        var pcg = memory.PcgRam;

        var row = scanline >> 3;          // text row (0-24)
        var fontLine = scanline & 7;      // line within the character cell
        var cell = Machine.HardwareConstants.TextColumns * row;
        var destOffset = Machine.HardwareConstants.ScreenWidth * scanline;

        for (var column = 0; column < Machine.HardwareConstants.TextColumns; column++, cell++)
        {
            var attribute = vram[0x800 + cell];
            var pcgAttribute = vram[0xC00 + cell];

            // Text character code: bits 0-7 from the text VRAM, bit 11 from the color attribute.
            var textCode = (vram[cell] << 3) | ((attribute & 0x80) << 4);
            var textColor = font[textCode | fontLine];

            var backgroundColor = (byte)(attribute & 7);
            var foregroundColor = (byte)((attribute >> 4) & 7);

            var dest = destOffset + column * 8;
            if (screen.PcgVisible && (pcgAttribute & 8) != 0)
            {
                // PCG character code: bits 0-7 from D400h area, bits 11-12 from the PCG attribute.
                var pcgCode = (vram[0x400 + cell] << 3) | ((pcgAttribute & 0xC0) << 5);
                var patternB = pcg[pcgCode | fontLine];
                var patternR = pcg[(pcgCode | fontLine) | 0x2000];
                var patternG = pcg[(pcgCode | fontLine) | 0x4000];

                for (var bit = 0; bit < 8; bit++)
                {
                    var mask = 0x80 >> bit;
                    var pcgDot = ((patternB & mask) != 0 ? 1 : 0)
                        | ((patternR & mask) != 0 ? 2 : 0)
                        | ((patternG & mask) != 0 ? 4 : 0);

                    byte color;
                    if (screen.PcgInFront)
                    {
                        // PCG > foreground text
                        color = pcgDot != 0
                            ? (byte)pcgDot
                            : (textColor & mask) != 0 ? foregroundColor : backgroundColor;
                    }
                    else
                    {
                        // Foreground text > PCG > background
                        color = (textColor & mask) != 0
                            ? foregroundColor
                            : pcgDot != 0 ? (byte)pcgDot : backgroundColor;
                    }

                    frameBuffer[dest + bit] = color;
                }
            }
            else
            {
                // Text only
                for (var bit = 0; bit < 8; bit++)
                {
                    frameBuffer[dest + bit] = (textColor & (0x80 >> bit)) != 0
                        ? foregroundColor
                        : backgroundColor;
                }
            }
        }
    }

    /// <summary>Renders the whole visible screen (all 200 scanlines).</summary>
    public void RenderFrame(byte[] frameBuffer)
    {
        for (var line = 0; line < Machine.HardwareConstants.DisplayScanlines; line++)
        {
            RenderScanline(line, frameBuffer);
        }
    }
}
