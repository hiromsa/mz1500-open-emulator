namespace Mz1500.Core.Video;

/// <summary>
/// Display color tables of the 8 MZ-1500 color numbers as 0xAARRGGBB values,
/// indexed by color number (0=black, 1=blue, 2=red, 3=magenta, 4=green,
/// 5=cyan, 6=yellow, 7=white). The profile is applied once on the display
/// side; the frame buffer itself always keeps the raw color numbers, so the
/// port F1h palette remapping works unchanged for both profiles.
/// </summary>
public static class ScreenColorPalette
{
    /// <summary>Digital RGB primaries (what programs see in the documentation).</summary>
    private static readonly uint[] rawDigital =
    [
        0xFF000000, // black   #000000
        0xFF0000FF, // blue    #0000FF
        0xFFFF0000, // red     #FF0000
        0xFFFF00FF, // magenta #FF00FF
        0xFF00FF00, // green   #00FF00
        0xFF00FFFF, // cyan    #00FFFF
        0xFFFFFF00, // yellow  #FFFF00
        0xFFFFFFFF, // white   #FFFFFF
    ];

    /// <summary>Color CRT phosphor colors: desaturated, slightly warm peak
    /// white, and the faint residual glow (never pure black) of a real tube.</summary>
    private static readonly uint[] crtPhosphor =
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

    /// <summary>Returns the 8 display colors (0xAARRGGBB) for the profile.</summary>
    public static uint[] GetArgbColors(ColorProfileMode mode) =>
        mode == ColorProfileMode.CrtPhosphor ? crtPhosphor : rawDigital;
}
