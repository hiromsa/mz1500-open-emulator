namespace Mz1500.Core.Video;

/// <summary>
/// Scale2x (AdvMAME2x / EPX) pixel art scaler. Expands the source 2x in both
/// directions while keeping solid fills and straight lines pixel exact: only
/// the corners where two equal colors meet diagonally are rounded. The four
/// neighbors A (up) / B (right) / C (left) / D (down) of each source pixel P
/// decide the 2x2 output quadrants E0 (top left) / E1 (top right) /
/// E2 (bottom left) / E3 (bottom right).
/// </summary>
public static class Scale2xFilter
{
    /// <summary>Width of the expanded buffer for the given source width.</summary>
    public static int GetOutputWidth(int sourceWidth) => sourceWidth * 2;

    /// <summary>Height of the expanded buffer for the given source height.</summary>
    public static int GetOutputHeight(int sourceHeight) => sourceHeight * 2;

    /// <summary>
    /// Expands the 32bpp source (width x height) into destination
    /// (width*2 x height*2). Source pixels at the borders are clamped, so an
    /// edge pixel acts as its own outside neighbor.
    /// </summary>
    public static void Apply(ReadOnlySpan<uint> source, Span<uint> destination, int width, int height)
    {
        var dstWidth = width * 2;

        for (var y = 0; y < height; y++)
        {
            var yUp = Math.Max(0, y - 1);
            var yDown = Math.Min(height - 1, y + 1);

            for (var x = 0; x < width; x++)
            {
                var xLeft = Math.Max(0, x - 1);
                var xRight = Math.Min(width - 1, x + 1);

                var p = source[y * width + x];
                var a = source[yUp * width + x];
                var b = source[y * width + xRight];
                var c = source[y * width + xLeft];
                var d = source[yDown * width + x];

                var e0 = p;
                var e1 = p;
                var e2 = p;
                var e3 = p;

                // interpolate only when two equal colors meet diagonally at a
                // corner; fills and straight lines never take this branch
                if (c != b && a != d)
                {
                    if (a == c) e0 = a;
                    if (a == b) e1 = b;
                    if (d == c) e2 = c;
                    if (d == b) e3 = d;
                }

                var dstIndex = y * 2 * dstWidth + x * 2;
                destination[dstIndex] = e0;
                destination[dstIndex + 1] = e1;
                destination[dstIndex + dstWidth] = e2;
                destination[dstIndex + dstWidth + 1] = e3;
            }
        }
    }
}
