namespace Mz1500.Core.Capture;

/// <summary>Selects which video encoder backend produces MP4 recordings.</summary>
public enum VideoRecordingBackend
{
    /// <summary>Built-in Windows Media Foundation (H.264 + AAC) encoder requiring no external executables.</summary>
    BuiltIn = 0,

    /// <summary>External <c>ffmpeg.exe</c> process encoder.</summary>
    Ffmpeg = 1,
}

/// <summary>Lifecycle state of a video recording.</summary>
public enum VideoRecordingState
{
    /// <summary>No recording runs (initial state, or finished cleanly).</summary>
    Idle,

    /// <summary>The recorder is running and receiving video and audio streams.</summary>
    Recording,

    /// <summary>The recording failed while running; see <see cref="IVideoRecorder.FailureMessage"/>.</summary>
    Failed,
}

/// <summary>Thrown when starting or finalizing a video recording fails.</summary>
public class VideoRecordingException : Exception
{
    public VideoRecordingException(string message) : base(message)
    {
    }

    public VideoRecordingException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Common contract for real-time MP4 video/audio recorders used by the emulator UI.
/// </summary>
public interface IVideoRecorder : IDisposable
{
    /// <summary>Width of the recorded video frames in pixels.</summary>
    int FrameWidth { get; }

    /// <summary>Height of the recorded video frames in pixels.</summary>
    int FrameHeight { get; }

    /// <summary>Current lifecycle state.</summary>
    VideoRecordingState State { get; }

    /// <summary>Reason why <see cref="State"/> entered <see cref="VideoRecordingState.Failed"/>, or <c>null</c>.</summary>
    string? FailureMessage { get; }

    /// <summary>Target MP4 file path passed to <see cref="Start"/>.</summary>
    string OutputPath { get; }

    /// <summary>Total frames accepted into the recorder.</summary>
    long FramesRecorded { get; }

    /// <summary>Total frames dropped because the encoder fell behind real time.</summary>
    long FramesDropped { get; }

    /// <summary>Stereo audio pairs dropped because the audio buffer overflowed.</summary>
    long AudioDroppedSamples { get; }

    /// <summary>Elapsed wall-clock time since recording started.</summary>
    TimeSpan Elapsed { get; }

    /// <summary>Actual encoded video frame rate (accounting for frame skipping).</summary>
    double VideoFramerate { get; }

    /// <summary>Audio ring buffer fed by the emulator sound mixer.</summary>
    RecordingAudioTap AudioTap { get; }

    /// <summary>Starts recording into <paramref name="outputPath"/>.</summary>
    void Start(string outputPath);

    /// <summary>Queues one BGRA frame without blocking the emulation thread.</summary>
    void SubmitFrame(ReadOnlySpan<byte> bgraFrame);

    /// <summary>Flushes buffered video and audio, finalizes the MP4 file, and stops recording.</summary>
    Task StopAsync();
}
