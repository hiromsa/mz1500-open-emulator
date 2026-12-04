namespace Mz1500.Core.Sound;

/// <summary>Fixed waveforms of the wavetable DCSG tone generators.</summary>
public enum DcsgWaveform
{
    /// <summary>The original 50% duty square wave (retro sound, -127/+127).</summary>
    Square,

    /// <summary>A sawtooth with slightly rounded corners: rich harmonics with a smoother attack.</summary>
    RoundedSaw,

    /// <summary>A mix of a 37.5% duty pulse wave and a triangle wave (hollow, organ like timbre).</summary>
    PulseTriangle,

    /// <summary>Several rectangles of different duty cycles stacked on top of each
    /// other (a pulse stack): many steep edges, the richest waveform in harmonics.</summary>
    PulseStack,
}

/// <summary>
/// Hardcoded 32-sample wave tables (-128..127) of the wavetable DCSG, in the
/// style of the Konami SCC / Namco wavetable sound units. The tables are looped
/// by a phase accumulator at the frequency programmed into the DCSG divider.
/// </summary>
public static class DcsgWaveformTable
{
    /// <summary>Number of samples of every wave table.</summary>
    public const int Length = 32;

    private static readonly sbyte[] square =
    [
        127, 127, 127, 127, 127, 127, 127, 127,
        127, 127, 127, 127, 127, 127, 127, 127,
        -127, -127, -127, -127, -127, -127, -127, -127,
        -127, -127, -127, -127, -127, -127, -127, -127,
    ];

    // Sawtooth (-127 + 254 i / 31) smoothed twice with a (1 2 1) / 4 kernel:
    // the corners of the ramp are rounded over about four samples, the table
    // stays perfectly symmetric and therefore sums up to zero (no DC).
    private static readonly sbyte[] roundedSaw =
    [
        -45, -102, -111, -102, -94, -86, -78, -70,
        -61, -53, -45, -37, -29, -20, -12, -4,
        4, 12, 20, 29, 37, 45, 53, 61,
        70, 78, 86, 94, 102, 111, 102, 45,
    ];

    // 0.6 * triangle + 0.4 * pulse (37.5% duty), DC offset removed
    // (the table sums up to exactly zero).
    private static readonly sbyte[] pulseTriangle =
    [
        -13, -3, 6, 16, 25, 35, 44, 54,
        64, 73, 83, 92, 0, 10, 19, 29,
        38, 29, 19, 10, 0, -10, -19, -29,
        -38, -48, -57, -67, -76, -86, -95, -105,
    ];

    // A pulse stack: rectangles of different duty cycles (50 / 25 / 12.5 / 6.25 %
    // and a 25 % one offset by half a cycle), weighted and added on top of each
    // other. The result is a staircase ramp with five steep edges, hence the
    // richest harmonic spectrum of the set. DC offset removed (sum ~ 0).
    private static readonly sbyte[] pulseStack =
    [
        127, 127, 99, 99, 56, 56, 56, 56,
        0, 0, 0, 0, 0, 0, 0, 0,
        -14, -14, -14, -14, -14, -14, -14, -14,
        -71, -71, -71, -71, -71, -71, -71, -71,
    ];

    /// <summary>Returns the wave table of the given waveform (shared instance, do not modify).</summary>
    public static sbyte[] GetTable(DcsgWaveform waveform) => waveform switch
    {
        DcsgWaveform.RoundedSaw => roundedSaw,
        DcsgWaveform.PulseTriangle => pulseTriangle,
        DcsgWaveform.PulseStack => pulseStack,
        _ => square,
    };
}
