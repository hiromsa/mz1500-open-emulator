using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Smoke tests that verify the test pipeline and the core constants.
/// </summary>
public class HardwareConstantsTests
{
    [Fact]
    public void CpuClockHz_MatchesMz1500CpuFrequency()
    {
        Assert.Equal(3_579_545.0, HardwareConstants.CpuClockHz);
    }

    [Fact]
    public void TStatesPerFrame_IsDerivedFromScanlineTiming()
    {
        // One frame is 262 scanlines of 228 CPU clocks (NTSC CRTC M60719 timing).
        Assert.Equal(262 * 228, HardwareConstants.TStatesPerFrame);
    }

    [Fact]
    public void FramesPerSecond_IsDerivedFromClockAndFrameTStates()
    {
        Assert.Equal(3_579_545.0 / (262 * 228), HardwareConstants.FramesPerSecond, precision: 6);
    }
}
