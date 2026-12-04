namespace Mz1500.Core.Video;

/// <summary>Screen rendering style selected in the GUI View menu.</summary>
public enum ScreenFilterMode
{
    /// <summary>No filtering: nearest neighbor dot-by-dot rendering.</summary>
    None,

    /// <summary>Scale2x (EPX) expansion that rounds only the corners where
    /// differently colored dots touch diagonally; solid fills and straight
    /// lines stay pixel exact.</summary>
    SmoothPixel,

    /// <summary>CRT monitor look: scanlines, aperture grille mask, phosphor
    /// glow and vignette (GPU shader based).</summary>
    CrtRoyale,
}
