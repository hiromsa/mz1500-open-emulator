using Mz1500.Gui;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for ClipboardImageHelper DIB encoding and guard conditions.
/// </summary>
public class ClipboardImageHelperTests
{
    [Fact]
    public void BuildBottomUpDib_WritesValidHeaderAndFlipsRowsVertically()
    {
        // 2x2 BGRA image: top row = Blue, Green; bottom row = Red, White
        byte[] bgra =
        [
            0xFF, 0x00, 0x00, 0xFF,  0x00, 0xFF, 0x00, 0xFF,
            0x00, 0x00, 0xFF, 0xFF,  0xFF, 0xFF, 0xFF, 0xFF,
        ];

        var dib = ClipboardImageHelper.BuildBottomUpDib(bgra, 2, 2);

        Assert.Equal(40 + 16, dib.Length);
        Assert.Equal(40, BitConverter.ToInt32(dib, 0));   // biSize
        Assert.Equal(2, BitConverter.ToInt32(dib, 4));    // biWidth
        Assert.Equal(2, BitConverter.ToInt32(dib, 8));    // biHeight (positive = bottom-up)
        Assert.Equal(1, BitConverter.ToUInt16(dib, 12));  // biPlanes
        Assert.Equal(32, BitConverter.ToUInt16(dib, 14)); // biBitCount
        Assert.Equal(0, BitConverter.ToInt32(dib, 16));   // biCompression (BI_RGB)
        Assert.Equal(16, BitConverter.ToInt32(dib, 20));  // biSizeImage

        // Bottom row (Red, White) comes first in bottom-up DIB
        Assert.Equal([0x00, 0x00, 0xFF, 0xFF], dib[40..44]);
        Assert.Equal([0xFF, 0xFF, 0xFF, 0xFF], dib[44..48]);
        // Top row (Blue, Green) comes second
        Assert.Equal([0xFF, 0x00, 0x00, 0xFF], dib[48..52]);
        Assert.Equal([0x00, 0xFF, 0x00, 0xFF], dib[52..56]);
    }

    [Fact]
    public void TrySetImage_InvalidDimensionsOrBuffer_ReturnsFalse()
    {
        Assert.False(ClipboardImageHelper.TrySetImage([], 0, 10));
        Assert.False(ClipboardImageHelper.TrySetImage(new byte[4], 2, 2));
    }
}
