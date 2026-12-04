using System.Diagnostics;
using Mz1500.Core.Capture;
using Mz1500.Core.Machine;
using Mz1500.Core.Sound;
using Xunit.Abstractions;

namespace Mz1500.Core.Tests;

/// <summary>
/// Integration tests running the real ffmpeg executable. They return early
/// (silently pass) when ffmpeg is not installed on the machine running the
/// tests.
/// </summary>
public class FfmpegVideoRecorderIntegrationTests(ITestOutputHelper output)
{
    private static string? FindFfmpeg() => FfmpegLocator.FindInPath();

    private static string? FindFfprobe(string ffmpeg)
    {
        var candidate = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in pathVariable.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var probePath = Path.Combine(directory.Trim(), "ffprobe.exe");
                if (File.Exists(probePath))
                {
                    return probePath;
                }
            }
            catch
            {
                // skip malformed PATH entries
            }
        }

        return null;
    }

    private static uint[] CreatePalette()
    {
        var palette = new uint[8];
        for (var i = 0; i < palette.Length; i++)
        {
            palette[i] = 0xFF000000u | (uint)(0x202020 * i);
        }

        return palette;
    }

    [Fact]
    public async Task StartAndStop_ProducesAnMp4File()
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
        {
            return; // ffmpeg not installed
        }

        var outputPath = Path.Combine(Path.GetTempPath(), $"mz1500_rec_test_{Guid.NewGuid():N}.mp4");
        try
        {
            using var recorder = new FfmpegVideoRecorder(ffmpeg, HardwareConstants.FramesPerSecond, 60, 320, 200);
            recorder.Start(outputPath);

            var frame = new byte[320 * 200 * 4];
            var palette = CreatePalette();
            for (var i = 0; i < 60; i++) // about one second of video
            {
                Array.Fill(frame, (byte)(i % 8));
                recorder.SubmitFrame(frame);

                var audio = new float[800 * 2];
                for (var s = 0; s < audio.Length; s++)
                {
                    audio[s] = (s % 2 == 0 ? 1 : -1) * 0.3f;
                }

                recorder.AudioTap.Write(audio);
                await Task.Delay(8); // roughly real time so the senders keep up
            }

            await recorder.StopAsync();

            Assert.Equal(VideoRecordingState.Idle, recorder.State);
            Assert.True(File.Exists(outputPath));
            Assert.True(new FileInfo(outputPath).Length > 1000);
            Assert.True(recorder.FramesRecorded >= 55, $"frames recorded: {recorder.FramesRecorded}");
            Assert.Equal(0, recorder.AudioDroppedSamples);
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    [Fact]
    public async Task HalfRate_RecordsHalfTheFrames()
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
        {
            return;
        }

        var outputPath = Path.Combine(Path.GetTempPath(), $"mz1500_rec_test_{Guid.NewGuid():N}.mp4");
        try
        {
            using var recorder = new FfmpegVideoRecorder(ffmpeg, HardwareConstants.FramesPerSecond, 30, 320, 200);
            recorder.Start(outputPath);

            var frame = new byte[320 * 200 * 4];
            for (var i = 0; i < 60; i++)
            {
                Array.Fill(frame, (byte)(i % 8));
                recorder.SubmitFrame(frame);
                recorder.AudioTap.Write(new float[800 * 2]);
                await Task.Delay(8);
            }

            await recorder.StopAsync();

            // every other frame is skipped: 30 recorded out of 60 submitted
            Assert.True(recorder.FramesRecorded >= 25 && recorder.FramesRecorded <= 35,
                $"frames recorded: {recorder.FramesRecorded}");
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    [Fact]
    public async Task AvSync_MeasuresStreamDurations()
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
        {
            return;
        }

        var ffprobe = FindFfprobe(ffmpeg);
        if (ffprobe is null)
        {
            output.WriteLine("ffprobe not found; skipping the stream measurement");
            return;
        }

        var outputPath = Path.Combine(Path.GetTempPath(), $"mz1500_avsync_{Guid.NewGuid():N}.mp4");
        try
        {
            using var recorder = new FfmpegVideoRecorder(ffmpeg, HardwareConstants.FramesPerSecond, 60, 320, 200);
            recorder.Start(outputPath);

            var frame = new byte[320 * 200 * 4];
            const int frameCount = 300; // about 5-12 seconds of wall clock time
            var audioBuffer = new float[801 * 2];
            var stopwatch = Stopwatch.StartNew();
            var suppliedPairs = 0L;
            for (var i = 0; i < frameCount; i++)
            {
                Array.Fill(frame, (byte)(i % 8));
                recorder.SubmitFrame(frame);

                // generate the audio in step with wall clock time: the machine
                // produces its samples at a real time pace as well
                var targetPairs = (long)(stopwatch.Elapsed.TotalSeconds * SoundSystem.DefaultSampleRate);
                while (suppliedPairs < targetPairs)
                {
                    var count = (int)Math.Min(801, targetPairs - suppliedPairs);
                    FillBeep(audioBuffer, count, suppliedPairs);
                    recorder.AudioTap.Write(audioBuffer.AsSpan(0, count * 2));
                    suppliedPairs += count;
                }

                await Task.Delay(16);
            }

            // let the remaining wall-clock audio through
            var remainingPairs = (long)(stopwatch.Elapsed.TotalSeconds * SoundSystem.DefaultSampleRate) - suppliedPairs;
            if (remainingPairs > 0)
            {
                var count = (int)Math.Min(remainingPairs, audioBuffer.Length / 2);
                FillBeep(audioBuffer, count, suppliedPairs);
                recorder.AudioTap.Write(audioBuffer.AsSpan(0, count * 2));
                suppliedPairs += count;
            }

            await recorder.StopAsync();

            output.WriteLine(
                $"frames recorded: {recorder.FramesRecorded}, frames dropped: {recorder.FramesDropped}, audio pairs dropped: {recorder.AudioDroppedSamples}");

            Assert.Equal(0, recorder.FramesDropped);
            Assert.Equal(0, recorder.AudioDroppedSamples);

            double? videoDuration = null;
            double? audioDuration = null;
            foreach (var (selector, isVideo) in new[] { ("v:0", true), ("a:0", false) })
            {
                var psi = new ProcessStartInfo(ffprobe,
                        $"-v error -select_streams {selector} -show_entries stream=start_time,duration,nb_frames -of default=noprint_wrappers=1 \"{outputPath}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(psi)!;
                var text = process.StandardOutput.ReadToEnd();
                process.WaitForExit(5000);
                output.WriteLine($"stream {selector}: {text.Trim().ReplaceLineEndings("; ")}");

                var duration = ParseStreamValue(text, "duration");
                if (duration is not null)
                {
                    if (isVideo)
                    {
                        videoDuration = duration;
                    }
                    else
                    {
                        audioDuration = duration;
                    }
                }
            }

            Assert.True(videoDuration is not null, "the video stream has no duration");
            Assert.True(audioDuration is not null, "the audio stream has no duration");

            // the video timestamps are the frame arrival times and the audio
            // timeline is the sample count: both track the same wall clock
            output.WriteLine(
                $"duration difference: {Math.Abs(videoDuration.Value - audioDuration.Value) * 1000:0} ms");
            Assert.True(Math.Abs(videoDuration.Value - audioDuration.Value) < 0.05,
                $"video {videoDuration.Value:0.000}s vs audio {audioDuration.Value:0.000}s differ");
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    private static void FillBeep(float[] buffer, int pairs, long basePairs)
    {
        for (var pair = 0; pair < pairs; pair++)
        {
            var t = (double)(basePairs + pair) / SoundSystem.DefaultSampleRate;
            var value = 0.4 * Math.Sin(2 * Math.PI * 1000 * t);
            buffer[2 * pair] = (float)value;
            buffer[2 * pair + 1] = (float)value;
        }
    }

    private static double? ParseStreamValue(string text, string key)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            var separator = trimmed.IndexOf('=');
            if (separator <= 0 || trimmed[..separator] != key)
            {
                continue;
            }

            var value = trimmed[(separator + 1)..];
            if (value == "N/A")
            {
                continue;
            }

            if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    [Fact]
    public async Task InvalidOutputPath_EndsInFailedState()
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
        {
            return;
        }

        var badPath = Path.Combine(Path.GetTempPath(), "no_such_dir_xyzzy", "out.mp4");
        using var recorder = new FfmpegVideoRecorder(ffmpeg, HardwareConstants.FramesPerSecond, 60, 320, 200);
        try
        {
            recorder.Start(badPath);
        }
        catch (FfmpegRecordingException)
        {
            return; // ffmpeg exited before connecting: the start failed as expected
        }

        var frame = new byte[320 * 200 * 4];
        recorder.SubmitFrame(frame);

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (recorder.State == VideoRecordingState.Recording && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.Equal(VideoRecordingState.Failed, recorder.State);
        Assert.NotNull(recorder.FailureMessage);
        await recorder.StopAsync(); // no-op when already failed
    }
}

