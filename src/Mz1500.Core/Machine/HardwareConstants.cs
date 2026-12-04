namespace Mz1500.Core.Machine;

/// <summary>
/// Hardware constants of the Sharp MZ-1500.
/// </summary>
public static class HardwareConstants
{
    /// <summary>Z80A CPU clock frequency in Hz (3.579545 MHz).</summary>
    public const double CpuClockHz = 3_579_545.0;

    /// <summary>Number of scanlines per video frame (NTSC).</summary>
    public const int ScanlinesPerFrame = 262;

    /// <summary>Number of visible (displayed) scanlines.</summary>
    public const int DisplayScanlines = 200;

    /// <summary>CPU clock cycles (T states) per scanline.</summary>
    public const int ClocksPerScanline = 228;

    /// <summary>CPU T-states spent per scanline.</summary>
    public const int TStatesPerScanline = ClocksPerScanline;

    /// <summary>CPU T-states spent per video frame (228 * 262 = 59736).</summary>
    public const int TStatesPerFrame = ScanlinesPerFrame * ClocksPerScanline;

    /// <summary>Video frames per second (CpuClockHz / TStatesPerFrame, about 59.93 Hz).</summary>
    public const double FramesPerSecond = CpuClockHz / TStatesPerFrame;

    /// <summary>Screen width in pixels (40 columns * 8 pixels).</summary>
    public const int ScreenWidth = 320;

    /// <summary>Screen height in pixels (25 rows * 8 pixels).</summary>
    public const int ScreenHeight = 200;

    /// <summary>Text screen columns.</summary>
    public const int TextColumns = 40;

    /// <summary>Text screen rows.</summary>
    public const int TextRows = 25;

    /// <summary>Number of text characters on the screen (40 * 25).</summary>
    public const int TextCapacity = TextColumns * TextRows;

    /// <summary>Clock (T state) at which the H-BLANK period starts within a scanline.
    /// Clocks 0-159 are the display period, 160-227 are blanking.</summary>
    public const int HBlankStartClock = 160;

    /// <summary>Clock (T state) at which the BLANK signal ends within a scanline
    /// (reference memory.cpp: BLANK_CLK_E = 220). The inverted BLANK line clocks
    /// 8253 channel 1: it falls at clock 160 and rises again at clock 220,
    /// giving one falling edge per scanline.</summary>
    public const int BlankEndClock = 220;

    /// <summary>Scanline at which the V-BLANK period starts (at clock 161 of that line).</summary>
    public const int VBlankStartScanline = DisplayScanlines - 1;

    /// <summary>Scanline at which the V-BLANK period ends (at clock 161 of that line).</summary>
    public const int VBlankEndScanline = ScanlinesPerFrame - 1;

    /// <summary>Toggle interval of the tempo signal (E008h bit 0), in T states (about 32 Hz).</summary>
    public const long TempoToggleTStates = (long)(CpuClockHz / 64);

    /// <summary>Toggle interval of the 556 timer output (8255 port C bit 6), in T states (about 1.5 Hz).</summary>
    public const long BlinkToggleTStates = (long)(CpuClockHz / 3);

    /// <summary>
    /// Input clock of the 8253 PIT channel 0 (BEEP tone source) in Hz:
    /// PHI/16 = CPU clock / 4 = 894886.25 Hz.
    /// </summary>
    public const double PitChannel0ClockHz = CpuClockHz / 4.0;

    /// <summary>
    /// Transmit/receive clock of the quick disk SIO in Hz (synchronous x1):
    /// one 8 bit byte takes about 78.77 us = 282 T states.
    /// </summary>
    public const double QuickDiskSioClockHz = 101_562.5;
}
