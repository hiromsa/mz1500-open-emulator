using System.Runtime.InteropServices;

namespace Mz1500.Core.Capture;

/// <summary>
/// Converts the 320x200 color-number frame buffer of the machine into the raw
/// BGRA pixel format streamed to ffmpeg: the palette entries (0xAARRGGBB) are
/// written as 32-bit words, which are stored as B,G,R,A bytes in memory
/// (little endian) — exactly the BGRA layout the ffmpeg rawvideo demuxer
/// expects for <c>-pixel_format bgra</c>.
/// </summary>
public static class RecordingFrameConverter
{
    /// <summary>
    /// Applies <paramref name="palette"/> to the color numbers and writes one
    /// BGRA pixel (4 bytes) per entry. The alpha byte is forced opaque.
    /// </summary>
    public static void ConvertToBgra(ReadOnlySpan<byte> colorNumbers, ReadOnlySpan<uint> palette, Span<byte> bgraFrame)
    {
        if (bgraFrame.Length < colorNumbers.Length * 4)
        {
            throw new ArgumentException(
                $"The destination needs {colorNumbers.Length * 4} bytes for {colorNumbers.Length} pixels.",
                nameof(bgraFrame));
        }

        var pixels = MemoryMarshal.Cast<byte, uint>(bgraFrame);
        for (var i = 0; i < colorNumbers.Length; i++)
        {
            pixels[i] = palette[colorNumbers[i] & 7] | 0xFF000000;
        }
    }

    /// <summary>
    /// Resamples a BGRA frame to the destination size with nearest neighbor
    /// sampling (upscale and downscale), keeping the crisp pixel look of the
    /// emulated screen for the video recording resolutions.
    /// </summary>
    public static void NearestUpscale(
        ReadOnlySpan<byte> sourceBgra, int sourceWidth, int sourceHeight,
        Span<byte> destinationBgra, int destinationWidth, int destinationHeight)
    {
        if (sourceBgra.Length < sourceWidth * sourceHeight * 4)
        {
            throw new ArgumentException(
                $"The source needs {sourceWidth * sourceHeight * 4} bytes.",
                nameof(sourceBgra));
        }

        if (destinationBgra.Length < destinationWidth * destinationHeight * 4)
        {
            throw new ArgumentException(
                $"The destination needs {destinationWidth * destinationHeight * 4} bytes.",
                nameof(destinationBgra));
        }

        var source = MemoryMarshal.Cast<byte, uint>(sourceBgra);
        var destination = MemoryMarshal.Cast<byte, uint>(destinationBgra);

        for (var y = 0; y < destinationHeight; y++)
        {
            var sourceRow = (int)((long)y * sourceHeight / destinationHeight) * sourceWidth;
            var destinationRow = y * destinationWidth;
            for (var x = 0; x < destinationWidth; x++)
            {
                var sourceX = (int)((long)x * sourceWidth / destinationWidth);
                destination[destinationRow + x] = source[sourceRow + sourceX];
            }
        }
    }
}
