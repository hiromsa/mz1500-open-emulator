using Mz1500.Core.Capture;

namespace Mz1500.Core.Tests;

/// <summary>Tests for the color-number to BGRA frame conversion.</summary>
public class RecordingFrameConverterTests
{
    [Fact]
    public void ConvertToBgra_AppliesThePaletteInBgraByteOrder()
    {
        // 0xAARRGGBB entries are written as words, so the memory layout
        // (little endian) must be B, G, R, A — the ffmpeg bgra format.
        var palette = new uint[]
        {
            0xFF112233, // black index 0: B=33 G=22 R=11
            0x8044BB55, // index 1: B=55 G=BB R=44
        };
        var colorNumbers = new byte[] { 0, 1, 1, 0 };
        var bgra = new byte[colorNumbers.Length * 4];

        RecordingFrameConverter.ConvertToBgra(colorNumbers, palette, bgra);

        Assert.Equal([0x33, 0x22, 0x11, 0xFF], bgra[..4]);
        Assert.Equal([0x55, 0xBB, 0x44, 0xFF], bgra[4..8]); // alpha forced opaque
        Assert.Equal([0x55, 0xBB, 0x44, 0xFF], bgra[8..12]);
        Assert.Equal([0x33, 0x22, 0x11, 0xFF], bgra[12..16]);
    }

    [Fact]
    public void ConvertToBgra_MasksTheColorNumberToEightColors()
    {
        var palette = new uint[] { 0xFF010203, 0, 0, 0, 0, 0, 0, 0xFF070809 };
        var colorNumbers = new byte[] { 0x08, 0x09, 0xFF }; // 8 & 7 = 0, 9 & 7 = 1
        var bgra = new byte[colorNumbers.Length * 4];

        RecordingFrameConverter.ConvertToBgra(colorNumbers, palette, bgra);

        Assert.Equal(0x03, bgra[0]);
        Assert.Equal(0x09, bgra[8]);
    }

    [Fact]
    public void ConvertToBgra_ConvertsAFullFrame()
    {
        var width = 320;
        var height = 200;
        var palette = new uint[8];
        Array.Fill(palette, 0xFF102030);
        var frame = new byte[width * height];
        Array.Fill(frame, (byte)3);
        var bgra = new byte[width * height * 4];

        RecordingFrameConverter.ConvertToBgra(frame, palette, bgra);

        Assert.Equal(width * height * 4, bgra.Length);
        for (var pixel = 0; pixel < width * height; pixel++)
        {
            Assert.Equal(0x30, bgra[pixel * 4]);     // B
            Assert.Equal(0x20, bgra[pixel * 4 + 1]); // G
            Assert.Equal(0x10, bgra[pixel * 4 + 2]); // R
            Assert.Equal(0xFF, bgra[pixel * 4 + 3]); // A
        }
    }

    [Fact]
    public void ConvertToBgra_SmallDestination_Throws()
    {
        Assert.Throws<ArgumentException>(
            () => RecordingFrameConverter.ConvertToBgra(new byte[10], new uint[8], new byte[10]));
    }

    [Fact]
    public void NearestUpscale_DoublesEachPixelForAnIntegerScale()
    {
        // a 2x1 source (red, blue) becomes a 4x2 frame where each source
        // pixel is expanded into a 2x2 block
        var source = new byte[]
        {
            0x10, 0x20, 0x30, 0xFF, // red-ish
            0x40, 0x50, 0x60, 0xFF, // blue-ish
        };
        var destination = new byte[4 * 2 * 4];

        RecordingFrameConverter.NearestUpscale(source, 2, 1, destination, 4, 2);

        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var expected = (x < 2 ? source[..4] : source[4..8]);
                var offset = (y * 4 + x) * 4;
                var actual = destination[offset..(offset + 4)];
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public void NearestUpscale_SamplesTheTopLeftPixelForAFractionalScale()
    {
        // 150%: each destination pixel x maps to source x * 2 / 3
        var source = new byte[3 * 1 * 4];
        for (var x = 0; x < 3; x++)
        {
            source[x * 4] = (byte)(x + 1); // B byte carries the source x + 1
        }
        var destination = new byte[4 * 1 * 4]; // 3 * 1.5 = 4.5 → 4 pixels

        RecordingFrameConverter.NearestUpscale(source, 3, 1, destination, 4, 1);

        // destination x → source floor(x * 3 / 4) = 0, 0, 1, 2
        Assert.Equal(1, destination[0]);
        Assert.Equal(1, destination[4]);
        Assert.Equal(2, destination[8]);
        Assert.Equal(3, destination[12]);
    }

    [Fact]
    public void NearestUpscale_SameSizeCopiesTheFrameUnchanged()
    {
        var source = new byte[2 * 2 * 4];
        for (var i = 0; i < source.Length; i++)
        {
            source[i] = (byte)i;
        }
        var destination = new byte[2 * 2 * 4];

        RecordingFrameConverter.NearestUpscale(source, 2, 2, destination, 2, 2);

        Assert.Equal(source, destination);
    }

    [Fact]
    public void NearestUpscale_SmallDestination_Throws()
    {
        Assert.Throws<ArgumentException>(
            () => RecordingFrameConverter.NearestUpscale(new byte[16], 2, 2, new byte[10], 2, 2));
    }
}
