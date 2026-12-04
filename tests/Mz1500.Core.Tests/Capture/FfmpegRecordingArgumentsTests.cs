using Mz1500.Core.Capture;

namespace Mz1500.Core.Tests;

/// <summary>Tests for the ffmpeg command lines used by the video recording.</summary>
public class FfmpegRecordingArgumentsTests
{
    private static readonly string[] arguments =
        FfmpegRecordingArguments.BuildVideoOnly(320, 200, 59.9401, @"C:\out\video.tmp.mp4");

    private static readonly string[] mergeArguments =
        FfmpegRecordingArguments.BuildMux(@"C:\out\video.tmp.mp4", @"C:\out\video.wav", @"C:\out\video.mp4");

    [Fact]
    public void BuildVideoOnly_SetsUpTheRawBgraVideoInput()
    {
        var sizeIndex = Array.IndexOf(arguments, "-video_size");
        Assert.Equal("320x200", arguments[sizeIndex + 1]);

        var formatIndex = Array.IndexOf(arguments, "-pixel_format");
        Assert.Equal("bgra", arguments[formatIndex + 1]);

        var rateIndex = Array.IndexOf(arguments, "-framerate");
        Assert.Equal("59.9401", arguments[rateIndex + 1]);

        var inputIndexes = FindInputIndexes();
        Assert.Single(inputIndexes);
        // the video comes from standard input
        Assert.Equal("-", arguments[inputIndexes[0] + 1]);
    }

    [Fact]
    public void BuildVideoOnly_KeepsTheStreamAnalysisFromWaitingForData()
    {
        // without these the stream analysis of a raw input would wait for the
        // default probe size (5 MB) and the recording start would deadlock
        Assert.Contains("4096", arguments);
        Assert.Contains("0", arguments); // analyzeduration
    }

    [Fact]
    public void BuildVideoOnly_WallclockTimestampsKeepVideoAndAudioInStep()
    {
        // the video timeline is the frame arrival time; the audio timeline is
        // the sample count of the WAV file. Both track real time, which is
        // what keeps sound and picture synchronized in the merged file
        var index = Array.IndexOf(arguments, "-use_wallclock_as_timestamps");
        Assert.Equal("1", arguments[index + 1]);
    }

    [Fact]
    public void BuildVideoOnly_EncodesH264Video()
    {
        Assert.Contains("libx264", arguments);
        Assert.Contains("yuv420p", arguments); // MP4 compatible pixel format
        Assert.DoesNotContain("aac", arguments); // the audio is merged later
    }

    [Fact]
    public void BuildVideoOnly_PutsTheVideoPathLast()
    {
        Assert.Equal(@"C:\out\video.tmp.mp4", arguments[^1]);
    }

    [Fact]
    public void BuildMux_CopiesTheVideoAndEncodesTheWavToAac()
    {
        var inputIndexes = mergeArguments.Select((argument, index) => (argument, index))
            .Where(pair => pair.argument == "-i")
            .Select(pair => pair.index)
            .ToArray();
        Assert.Equal(2, inputIndexes.Length);
        Assert.Equal(@"C:\out\video.tmp.mp4", mergeArguments[inputIndexes[0] + 1]);
        Assert.Equal(@"C:\out\video.wav", mergeArguments[inputIndexes[1] + 1]);

        Assert.Contains("copy", mergeArguments); // the video is not re-encoded
        Assert.Contains("aac", mergeArguments);
        Assert.Equal(@"C:\out\video.mp4", mergeArguments[^1]);
    }

    private static int[] FindInputIndexes() =>
        arguments.Select((argument, index) => (argument, index))
            .Where(pair => pair.argument == "-i")
            .Select(pair => pair.index)
            .ToArray();
}
