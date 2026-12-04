namespace Mz1500.Core.Sound;

/// <summary>
/// Stereo pan position of a DCSG (SN76489AN) chip in five steps. The center
/// position feeds both output channels at full level (the stock MZ-1500 wiring),
/// the left / right positions mute the opposite side.
/// </summary>
public enum AudioPan
{
    Left = 0,
    CenterLeft = 1,
    Center = 2,
    CenterRight = 3,
    Right = 4,
}

/// <summary>Gain tables for the <see cref="AudioPan"/> positions.</summary>
public static class AudioPanGains
{
    /// <summary>Returns the (left, right) output gains of a pan position.
    /// Center is (1, 1), so the default keeps the stock output level.</summary>
    public static (double Left, double Right) GetGains(AudioPan pan) => pan switch
    {
        AudioPan.Left => (1.0, 0.0),
        AudioPan.CenterLeft => (1.0, 0.5),
        AudioPan.Center => (1.0, 1.0),
        AudioPan.CenterRight => (0.5, 1.0),
        AudioPan.Right => (0.0, 1.0),
        _ => (1.0, 1.0),
    };
}