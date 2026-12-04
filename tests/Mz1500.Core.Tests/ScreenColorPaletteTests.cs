using Mz1500.Core.Video;

namespace Mz1500.Core.Tests;

/// <summary>
/// The display color tables of the two color profiles. The RawDigital values
/// are the digital RGB primaries the machine documentation states, the
/// CrtPhosphor values are the fixed soft analog palette of the period monitor
/// look (see ScreenEffects.md).
/// </summary>
public class ScreenColorPaletteTests
{
    [Fact]
    public void RawDigital_MatchesDigitalRgbPrimaries()
    {
        uint[] expected =
        [
            0xFF000000, // black
            0xFF0000FF, // blue
            0xFFFF0000, // red
            0xFFFF00FF, // magenta
            0xFF00FF00, // green
            0xFF00FFFF, // cyan
            0xFFFFFF00, // yellow
            0xFFFFFFFF, // white
        ];
        Assert.Equal(expected, ScreenColorPalette.GetArgbColors(ColorProfileMode.RawDigital));
    }

    [Fact]
    public void CrtPhosphor_MatchesSpecifiedPalette()
    {
        uint[] expected =
        [
            0xFF121216, // black   #121216
            0xFF2D55EB, // blue    #2D55EB
            0xFFE6372D, // red     #E6372D
            0xFFDC41D7, // magenta #DC41D7
            0xFF37E14B, // green   #37E14B
            0xFF41DCE6, // cyan    #41DCE6
            0xFFF0E646, // yellow  #F0E646
            0xFFF2F0E8, // white   #F2F0E8
        ];
        Assert.Equal(expected, ScreenColorPalette.GetArgbColors(ColorProfileMode.CrtPhosphor));
    }

    [Fact]
    public void BothProfiles_HaveEightColors()
    {
        Assert.Equal(8, ScreenColorPalette.GetArgbColors(ColorProfileMode.RawDigital).Length);
        Assert.Equal(8, ScreenColorPalette.GetArgbColors(ColorProfileMode.CrtPhosphor).Length);
    }

    [Fact]
    public void Profiles_DifferInEveryVisibleColor()
    {
        var raw = ScreenColorPalette.GetArgbColors(ColorProfileMode.RawDigital);
        var crt = ScreenColorPalette.GetArgbColors(ColorProfileMode.CrtPhosphor);
        for (var i = 1; i < 8; i++)
        {
            Assert.NotEqual(raw[i], crt[i]);
        }
    }
}
