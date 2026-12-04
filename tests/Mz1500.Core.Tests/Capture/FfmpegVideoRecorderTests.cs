using Mz1500.Core.Capture;
using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Unit tests of the recorder that do not need the real ffmpeg executable.
/// </summary>
public class FfmpegVideoRecorderTests
{
    /// <summary>Creates an empty dummy executable and returns its path.</summary>
    private static string CreateDummyExecutable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mz_ffmpeg_dummy_{Guid.NewGuid():N}.exe");
        File.WriteAllText(path, string.Empty);
        return path;
    }

    [Fact]
    public void Constructor_ComputesTheFrameSkip()
    {
        var dummy = CreateDummyExecutable();
        try
        {
            using var fullRate = new FfmpegVideoRecorder(dummy, HardwareConstants.FramesPerSecond, 60, 320, 200);
            Assert.InRange(fullRate.VideoFramerate, 59.0, 60.5);
            Assert.Equal(320, fullRate.FrameWidth);
            Assert.Equal(200, fullRate.FrameHeight);

            using var halfRate = new FfmpegVideoRecorder(dummy, HardwareConstants.FramesPerSecond, 30, 640, 400);
            Assert.InRange(halfRate.VideoFramerate, 29.0, 31.0);
            Assert.Equal(640, halfRate.FrameWidth);
            Assert.Equal(400, halfRate.FrameHeight);
        }
        finally
        {
            File.Delete(dummy);
        }
    }

    [Fact]
    public void Constructor_MissingExecutable_Throws()
    {
        Assert.Throws<FileNotFoundException>(
            () => new FfmpegVideoRecorder(Path.Combine(Path.GetTempPath(), "no_such_ffmpeg.exe"), 59.94, 60, 320, 200));
    }

    [Fact]
    public void SubmitFrame_BeforeStart_IsIgnored()
    {
        var dummy = CreateDummyExecutable();
        try
        {
            using var recorder = new FfmpegVideoRecorder(dummy, HardwareConstants.FramesPerSecond, 60, 320, 200);
            recorder.SubmitFrame(new byte[recorder.FrameWidth * recorder.FrameHeight * 4]);
            Assert.Equal(0, recorder.FramesRecorded);
            Assert.Equal(VideoRecordingState.Idle, recorder.State);
        }
        finally
        {
            File.Delete(dummy);
        }
    }

    [Fact]
    public void SubmitFrame_WrongFrameSize_IsIgnored()
    {
        var dummy = CreateDummyExecutable();
        try
        {
            using var recorder = new FfmpegVideoRecorder(dummy, HardwareConstants.FramesPerSecond, 60, 320, 200);
            recorder.SubmitFrame(new byte[640 * 400 * 4]); // a frame of another resolution
            Assert.Equal(0, recorder.FramesRecorded);
        }
        finally
        {
            File.Delete(dummy);
        }
    }

    [Fact]
    public async Task StopAsync_WithoutStart_DoesNothing()
    {
        var dummy = CreateDummyExecutable();
        try
        {
            using var recorder = new FfmpegVideoRecorder(dummy, HardwareConstants.FramesPerSecond, 60, 320, 200);
            await recorder.StopAsync(); // must not throw
            Assert.Equal(VideoRecordingState.Idle, recorder.State);
        }
        finally
        {
            File.Delete(dummy);
        }
    }
}
