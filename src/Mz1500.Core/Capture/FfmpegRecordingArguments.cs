using System.Globalization;

namespace Mz1500.Core.Capture;

/// <summary>
/// Builds the command lines of the external ffmpeg processes used for video
/// recording. While recording, only the video runs: BGRA frames are streamed
/// on standard input and encoded into an MP4, while the sound is captured
/// into a plain WAV file. After the recording stopped, a short merge pass
/// multiplexes the WAV into the MP4 (the video is not re-encoded).
/// Keeping the audio out of the live ffmpeg process removes any chance of
/// the single demuxer thread throttling one stream against the other, which
/// would desynchronize the sound from the picture.
/// </summary>
public static class FfmpegRecordingArguments
{
    /// <summary>
    /// Builds the ffmpeg arguments of the recording pass (video only).
    /// </summary>
    /// <param name="width">Video frame width in pixels.</param>
    /// <param name="height">Video frame height in pixels.</param>
    /// <param name="videoFramerate">Framerate of the frames written to stdin
    /// (the emulated frame rate, divided by the frame skip).</param>
    /// <param name="videoPath">Destination MP4 file path (video only).</param>
    public static string[] BuildVideoOnly(
        int width,
        int height,
        double videoFramerate,
        string videoPath)
    {
        return
        [
            "-hide_banner",
            "-loglevel", "error",
            "-y",

            // video input (input 0, standard input): the rawvideo stream
            // analysis reads one frame, so the video must be fed right away.
            // Wallclock timestamps tie the video timeline to the arrival time
            // of every frame, which keeps it in step with the audio file
            // (also recorded at a real time pace) even when a frame is slow
            "-f", "rawvideo",
            "-use_wallclock_as_timestamps", "1",
            "-pixel_format", "bgra",
            "-video_size", $"{width}x{height}",
            "-framerate", videoFramerate.ToString("0.####", CultureInfo.InvariantCulture),
            // the stream analysis must not wait for more data than one frame
            "-probesize", "4096",
            "-analyzeduration", "0",
            "-i", "-",

            // video encoder: H.264, fast preset, near transparent quality.
            // The MP4 muxer is selected explicitly because the temporary file
            // uses the .m4v extension
            "-c:v", "libx264",
            "-preset", "veryfast",
            "-crf", "18",
            "-pix_fmt", "yuv420p",
            "-f", "mp4",
            videoPath,
        ];
    }

    /// <summary>
    /// Builds the ffmpeg arguments of the merge pass: the WAV file captured
    /// during the recording is encoded to AAC and multiplexed into the video
    /// MP4 (the video stream is copied without re-encoding).
    /// </summary>
    /// <param name="videoPath">The MP4 file with the recorded video.</param>
    /// <param name="wavPath">The WAV file with the recorded audio.</param>
    /// <param name="outputPath">Destination MP4 file path (video + audio).</param>
    public static string[] BuildMux(
        string videoPath,
        string wavPath,
        string outputPath)
    {
        return
        [
            "-hide_banner",
            "-loglevel", "error",
            "-y",
            "-i", videoPath,
            "-i", wavPath,

            "-c:v", "copy",
            "-c:a", "aac",
            "-b:a", "192k",

            // keep both streams the same length (the audio may run a few
            // frames longer because the video timeline ends with the last
            // submitted frame)
            "-shortest",
            outputPath,
        ];
    }
}
