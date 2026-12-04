namespace Mz1500.Core.Video;

/// <summary>Color palette profile applied when the display colors are composed
/// from the frame buffer color numbers.</summary>
public enum ColorProfileMode
{
    /// <summary>Digital RGB primaries, exactly as the program draws them.</summary>
    RawDigital,

    /// <summary>Softened phosphor colors of a period color CRT monitor
    /// (desaturated, slightly warm white, lifted black).</summary>
    CrtPhosphor,
}
