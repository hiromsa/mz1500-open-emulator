using Mz1500.Core.Video;

namespace Mz1500.Core.Tests;

/// <summary>
/// Scale2x (EPX) behavior: solid fills, straight lines and single dots must
/// stay pixel exact (no ghosting / mesh artifacts); only the corners where
/// two equal colors meet diagonally are rounded. Tests work on a 4x4 source
/// expanded to 8x8 (indices: y * 8 + x).
/// </summary>
public class Scale2xFilterTests
{
    private const uint Black = 0xFF000000;
    private const uint White = 0xFFFFFFFF;

    private static uint[] Expand4x4(uint[] source)
    {
        var destination = new uint[64];
        Scale2xFilter.Apply(source, destination, 4, 4);
        return destination;
    }

    [Fact]
    public void OutputSize_IsTwiceTheSource()
    {
        Assert.Equal(8, Scale2xFilter.GetOutputWidth(4));
        Assert.Equal(6, Scale2xFilter.GetOutputHeight(3));
    }

    [Fact]
    public void SolidFill_IsExpandedWithoutArtifacts()
    {
        var source = new uint[16];
        Array.Fill(source, White);
        var destination = Expand4x4(source);
        Assert.All(destination, pixel => Assert.Equal(White, pixel));
    }

    [Fact]
    public void HorizontalLine_KeepsItsExactWidth()
    {
        // white row 1 on a black screen: the line expands to rows 2-3 only
        var source = new uint[16];
        Array.Fill(source, Black);
        for (var x = 0; x < 4; x++)
        {
            source[4 + x] = White;
        }

        var destination = Expand4x4(source);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                Assert.Equal(y is 2 or 3 ? White : Black, destination[y * 8 + x]);
            }
        }
    }

    [Fact]
    public void SingleDot_GrowsToExactlyFourPixels()
    {
        var source = new uint[16];
        Array.Fill(source, Black);
        source[5] = White; // (1, 1): all neighbors are black
        var destination = Expand4x4(source);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                Assert.Equal(x is 2 or 3 && y is 2 or 3 ? White : Black, destination[y * 8 + x]);
            }
        }
    }

    [Fact]
    public void DiagonalContact_RoundsTheBlackCorner()
    {
        // white screen with black at (0,0), (1,0), (0,1), (1,1):
        // the black pixel P=(1,1) has black up / left and white right / down,
        // so its output quadrant E3 (towards the white area) becomes white
        var source = new uint[16];
        Array.Fill(source, White);
        source[0] = Black;
        source[1] = Black;
        source[4] = Black;
        source[5] = Black;
        var destination = Expand4x4(source);

        Assert.Equal(Black, destination[2 * 8 + 2]); // E0
        Assert.Equal(Black, destination[2 * 8 + 3]); // E1
        Assert.Equal(Black, destination[3 * 8 + 2]); // E2
        Assert.Equal(White, destination[3 * 8 + 3]); // E3: rounded corner
    }

    [Fact]
    public void SolidAreaAtDiagonal_KeepsItsCorner()
    {
        // same source: the white pixel P=(2,2) has only white neighbors, its
        // 2x2 output block must stay a solid white square
        var source = new uint[16];
        Array.Fill(source, White);
        source[0] = Black;
        source[1] = Black;
        source[4] = Black;
        var destination = Expand4x4(source);

        Assert.Equal(White, destination[4 * 8 + 4]);
        Assert.Equal(White, destination[4 * 8 + 5]);
        Assert.Equal(White, destination[5 * 8 + 4]);
        Assert.Equal(White, destination[5 * 8 + 5]);
    }
}
