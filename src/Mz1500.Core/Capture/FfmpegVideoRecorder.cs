using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Capture;

/// <summary>Lifecycle state of a video recording.</summary>
public enum VideoRecordingState
{
    /// <summary>No recording runs (initial state, or finished cleanly).</summary>
    Idle,

    /// <summary>ffmpeg is running and receiving the streams.</summary>
    Recording,

    /// <summary>The recording failed while running; see <c>FailureMessage</c>.</summary>
    Failed,
}

/// <summary>Thrown when ffmpeg could not be started or exited with an error.</summary>
public class FfmpegRecordingException : Exception
{
    public FfmpegRecordingException(string message) : base(message)
    {
    }

    public FfmpegRecordingException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Records the emulated screen and sound into an MP4 file by streaming both
/// raw streams to an external ffmpeg process in real time: BGRA video frames
/// are written to the process standard input and 32-bit float stereo audio
/// samples to a Windows named pipe, and ffmpeg multiplexes and encodes them
/// (H.264 / AAC).
///
/// Thread usage: <see cref="Start"/> / <see cref="StopAsync"/> run on the UI
/// thread, <see cref="SubmitFrame"/> on the emulation thread (fed by the
/// frame executed hook of the runner) and two dedicated sender threads pump
/// the video and audio streams into the ffmpeg process, so a slow disk or a
/// blocked pipe never stalls the emulation.
/// </summary>
public sealed class FfmpegVideoRecorder : IDisposable
{
    /// <summary>Width of the recorded video frames (the emulated screen,
    /// scaled by the configured recording resolution).</summary>
    public int FrameWidth { get; }

    /// <summary>Height of the recorded video frames (the emulated screen,
    /// scaled by the configured recording resolution).</summary>
    public int FrameHeight { get; }

    private const int VideoQueueCapacity = 8;          // frames buffered while ffmpeg writes
    private const int AudioDrainFloats = 4800;         // 100 ms of 48 kHz stereo
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MergeTimeout = TimeSpan.FromSeconds(120);

    private readonly string ffmpegExecutable;
    private readonly double sourceFramerate;
    private readonly int targetFramerate;
    private readonly int audioSampleRate;
    private readonly int frameSkip;
    private readonly Channel<byte[]> videoChannel;
    private readonly ConcurrentStack<byte[]> framePool = [];
    private readonly Stopwatch stopwatch = new();
    private readonly CancellationTokenSource shutdown = new();

    private Process? process;
    private RecordingWavWriter? wavWriter;
    private string? videoPath;
    private string? wavPath;
    private Task<string>? stderrTask;
    private Thread? videoSenderThread;
    private Thread? wavWriterThread;
    private readonly RecordingAudioTap audioTap = new();

    private int frameCounter;
    private volatile bool recording;
    private volatile VideoRecordingState state = VideoRecordingState.Idle;
    private string? failureMessage;
    private long framesRecorded;
    private long framesDropped;

    /// <summary>
    /// Creates the recorder; the actual ffmpeg process starts in <see cref="Start"/>.
    /// The recording resolution is given by <paramref name="frameWidth"/> ×
    /// <paramref name="frameHeight"/> (the emulated 320x200 screen scaled by the
    /// configured percent); the caller submits already rendered BGRA frames of
    /// exactly that size.
    /// </summary>
    /// <param name="ffmpegExecutable">Path of the ffmpeg executable.</param>
    /// <param name="sourceFramerate">Framerate of the emulated machine (about 59.93 fps).</param>
    /// <param name="targetFramerate">Recording framerate selected in the settings (60 or 30).</param>
    /// <param name="frameWidth">Recording frame width in pixels.</param>
    /// <param name="frameHeight">Recording frame height in pixels.</param>
    /// <param name="audioSampleRate">Sample rate of the machine sound system (Hz).</param>
    public FfmpegVideoRecorder(
        string ffmpegExecutable,
        double sourceFramerate,
        int targetFramerate,
        int frameWidth,
        int frameHeight,
        int audioSampleRate = SoundSystem.DefaultSampleRate)
    {
        if (!File.Exists(ffmpegExecutable))
        {
            throw new FileNotFoundException($"ffmpeg executable not found: {ffmpegExecutable}");
        }

        if (targetFramerate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetFramerate));
        }

        if (frameWidth <= 0 || frameHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWidth), "The frame size must be positive.");
        }

        this.ffmpegExecutable = ffmpegExecutable;
        this.sourceFramerate = sourceFramerate;
        this.targetFramerate = targetFramerate;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        this.audioSampleRate = audioSampleRate;
        frameSkip = Math.Max(1, (int)Math.Round(sourceFramerate / targetFramerate));

        videoChannel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(VideoQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
    }

    /// <summary>Current lifecycle state of the recording.</summary>
    public VideoRecordingState State => state;

    /// <summary>Error message when the recording failed while running.</summary>
    public string? FailureMessage => failureMessage;

    /// <summary>Destination file path of the running or last recording.</summary>
    public string OutputPath { get; private set; } = string.Empty;

    /// <summary>Video frames handed to ffmpeg so far.</summary>
    public long FramesRecorded => Volatile.Read(ref framesRecorded);

    /// <summary>Video frames dropped because ffmpeg fell behind real time.</summary>
    public long FramesDropped => Volatile.Read(ref framesDropped);

    /// <summary>Audio stereo pairs dropped because the sender fell behind real time.</summary>
    public long AudioDroppedSamples => audioTap.DroppedFloats / 2;

    /// <summary>Real time elapsed since the recording started.</summary>
    public TimeSpan Elapsed => stopwatch.Elapsed;

    /// <summary>Framerate of the frames actually submitted (source rate / frame skip).</summary>
    public double VideoFramerate => sourceFramerate / frameSkip;

    /// <summary>The sound tap the machine sound system writes its samples into.</summary>
    public RecordingAudioTap AudioTap => audioTap;

    /// <summary>
    /// Starts ffmpeg and the sender threads. Throws <see cref="FfmpegRecordingException"/>
    /// (or IO exceptions) when ffmpeg cannot be started.
    /// </summary>
    public void Start(string outputPath)
    {
        if (state is not VideoRecordingState.Idle)
        {
            throw new InvalidOperationException("This recorder already ran; create a new recorder for the next recording.");
        }

        // the video is recorded into a temporary MP4 and the sound into a
        // temporary WAV file; after the recording stopped a short merge pass
        // encodes the WAV to AAC and multiplexes both into the final file.
        // The temp files share the output name with their own extension
        // (double extensions like .mp4.wav are kept off the disk on purpose:
        // some virus scanners lock files with suspicious double extensions
        // while they are being written)
        OutputPath = outputPath;
        videoPath = Path.ChangeExtension(outputPath, ".m4v");
        wavPath = Path.ChangeExtension(outputPath, ".wav");

        var startInfo = new ProcessStartInfo(ffmpegExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in FfmpegRecordingArguments.BuildVideoOnly(
                     FrameWidth, FrameHeight, VideoFramerate, videoPath))
        {
            startInfo.ArgumentList.Add(argument);
        }

        process = Process.Start(startInfo)
            ?? throw new FfmpegRecordingException("ffmpeg could not be started.");

        stderrTask = process.StandardError.ReadToEndAsync();

        // detect an ffmpeg that dies on its own (e.g. invalid output file):
        // without this the senders would just keep waiting on their pipes
        process.EnableRaisingEvents = true;
        process.Exited += OnFfmpegExited;

        state = VideoRecordingState.Recording;
        recording = true;
        stopwatch.Restart();

        // the video sender feeds stdin right away (ffmpeg reads one frame
        // while analyzing the input); the WAV writer opens its file lazily
        // when the first audio samples arrive
        wavWriter = null;
        wavWriterThread = StartSenderThread(WavWriterLoop, "MZ-1500 wav writer");
        videoSenderThread = StartSenderThread(VideoSenderLoop, "MZ-1500 video sender");
    }

    /// <summary>
    /// Submits the current frame for recording (called on the emulation thread
    /// after every executed machine frame). <paramref name="bgraFrame"/> must
    /// be a rendered BGRA frame of the recording resolution. In 30 fps mode
    /// every other frame is skipped. Frames are queued for the sender thread;
    /// when ffmpeg falls behind, the oldest queued frame is dropped to stay
    /// in real time.
    /// </summary>
    public void SubmitFrame(ReadOnlySpan<byte> bgraFrame)
    {
        if (!recording)
        {
            return;
        }

        if (bgraFrame.Length != FrameWidth * FrameHeight * 4)
        {
            return; // frames of a different size cannot be recorded
        }

        frameCounter++;
        if (frameSkip > 1 && (frameCounter & 1) == 0)
        {
            return;
        }

        var buffer = RentFrameBuffer();
        bgraFrame.CopyTo(buffer);

        if (!videoChannel.Writer.TryWrite(buffer))
        {
            // the queue is full (ffmpeg is behind): drop the oldest queued frame
            if (videoChannel.Reader.TryRead(out var dropped))
            {
                ReturnFrameBuffer(dropped);
                Interlocked.Increment(ref framesDropped);
            }

            videoChannel.Writer.TryWrite(buffer);
        }
    }

    /// <summary>
    /// Stops the recording: the streams are closed, ffmpeg finalizes the file
    /// and the method waits for its exit. Throws <see cref="FfmpegRecordingException"/>
    /// when ffmpeg reports an error.
    /// </summary>
    public async Task StopAsync()
    {
        var current = process;
        if (current is null || state is not VideoRecordingState.Recording)
        {
            return;
        }

        recording = false;
        audioTap.Close();
        videoChannel.Writer.TryComplete();

        var videoJoined = await Task.Run(() => videoSenderThread?.Join(5000) ?? true);
        if (!videoJoined)
        {
            // the video sender is stuck in a pipe write (ffmpeg stopped
            // reading): cancel the pending waits and kill ffmpeg so that the
            // write fails and the thread can exit
            shutdown.Cancel();
            TryKillProcessTree();
            await Task.Run(() => videoSenderThread?.Join(10000) ?? true);
        }

        // the WAV writer drains the tap until it is closed and empty, then
        // finalizes the header; give it enough time for the last seconds of
        // sound that still sit in the tap
        var wavJoined = await Task.Run(() => wavWriterThread?.Join(15000) ?? true);
        if (!wavJoined)
        {
            shutdown.Cancel();
            await Task.Run(() => wavWriterThread?.Join(10000) ?? true);
        }

        TryCloseStdin(); // video stream EOF (normally already closed by the sender)

        string stderr;
        try
        {
            await current.WaitForExitAsync(CancellationToken.None).WaitAsync(ExitTimeout);
        }
        catch (TimeoutException)
        {
            TryKillProcessTree();
            await current.WaitForExitAsync(CancellationToken.None);
            stderr = await ReadStderrAsync();
            throw new FfmpegRecordingException(
                $"ffmpeg did not finish within {ExitTimeout.TotalSeconds:0} seconds and was killed: {GetStderrTail(stderr)}");
        }

        state = VideoRecordingState.Idle;
        stopwatch.Stop();

        stderr = await ReadStderrAsync();
        if (failureMessage is not null)
        {
            TryDeleteFile(videoPath);
            TryDeleteFile(wavPath);
            throw new FfmpegRecordingException(
                $"{failureMessage} (ffmpeg exit code {current.ExitCode}: {GetStderrTail(stderr)})");
        }

        if (current.ExitCode != 0)
        {
            TryDeleteFile(videoPath);
            TryDeleteFile(wavPath);
            throw new FfmpegRecordingException(
                $"ffmpeg exited with code {current.ExitCode}: {GetStderrTail(stderr)}");
        }

        // merge the audio WAV into the video MP4 (the video is copied, not
        // re-encoded, so the merge takes only a couple of seconds)
        await RunMergeAsync(videoPath!, wavPath!, OutputPath, stderr);
    }

    public void Dispose()
    {
        shutdown.Cancel(); // unlock pending waits so the threads can exit

        if (state is VideoRecordingState.Recording)
        {
            // window closed while recording: finalize synchronously as a last resort
            try
            {
                StopAsync().GetAwaiter().GetResult();
            }
            catch
            {
                // Dispose must not throw
            }
        }

        if (process is not null)
        {
            TryKillProcessTree();
            process.Dispose();
            process = null;
        }

        wavWriter?.Dispose();
        wavWriter = null;
        shutdown.Dispose();
    }

    // --- ffmpeg process and streams -------------------------------------------

    private void TryCloseStdin()
    {
        try
        {
            process?.StandardInput.BaseStream.Close();
        }
        catch
        {
            // the process may already have exited
        }
    }

    private void TryKillProcessTree()
    {
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // the process may already have exited
        }
    }

    private async Task<string> ReadStderrAsync() =>
        stderrTask is null ? string.Empty : await stderrTask.ConfigureAwait(false);

    private static string GetStderrTail(string stderr)
    {
        var text = stderr.Trim();
        if (text.Length == 0)
        {
            return "no error output";
        }

        return text.Length <= 400 ? text : "..." + text[^400..];
    }

    /// <summary>Runs the merge pass that encodes the captured WAV to AAC and
    /// multiplexes it with the recorded video into the final MP4 file, then
    /// removes the temporary files.</summary>
    private async Task RunMergeAsync(string videoFile, string wavFile, string outputPath, string recordedStderr)
    {
        var startInfo = new ProcessStartInfo(ffmpegExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        foreach (var argument in FfmpegRecordingArguments.BuildMux(videoFile, wavFile, outputPath))
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var merge = Process.Start(startInfo)
                ?? throw new FfmpegRecordingException("ffmpeg could not be started.");
            var mergeStderr = merge.StandardError.ReadToEndAsync();

            try
            {
                await merge.WaitForExitAsync(CancellationToken.None).WaitAsync(MergeTimeout);
            }
            catch (TimeoutException)
            {
                TryKillMergeProcesses(merge);
                throw new FfmpegRecordingException(
                    $"ffmpeg did not finish merging within {MergeTimeout.TotalSeconds:0} seconds.");
            }

            if (merge.ExitCode != 0)
            {
                throw new FfmpegRecordingException(
                    $"ffmpeg could not merge the recorded audio: {GetStderrTail(await mergeStderr)}");
            }
        }
        catch (Exception)
        {
            TryDeleteFile(outputPath); // remove a partially merged output
            throw;
        }
        finally
        {
            TryDeleteFile(videoFile);
            TryDeleteFile(wavFile);
        }
    }

    private static void TryKillMergeProcesses(Process merge)
    {
        try
        {
            merge.Kill(entireProcessTree: true);
        }
        catch
        {
            // already exited
        }
    }

    private static void TryDeleteFile(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // deleting a temp file must never fail the recording
        }
    }

    // --- sender threads ---------------------------------------------------------

    private static Thread StartSenderThread(Action loop, string name)
    {
        var thread = new Thread(new ThreadStart(loop))
        {
            Name = name,
            IsBackground = true,
        };
        thread.Start();
        return thread;
    }

    private static Task JoinThreadAsync(Thread? thread) =>
        thread is null ? Task.CompletedTask : Task.Run(thread.Join);

    private void VideoSenderLoop()
    {
        var reader = videoChannel.Reader;
        try
        {
            var stream = process!.StandardInput.BaseStream;
            while (reader.WaitToReadAsync(shutdown.Token).AsTask().GetAwaiter().GetResult())
            {
                while (reader.TryRead(out var frame))
                {
                    stream.Write(frame, 0, frame.Length);
                    ReturnFrameBuffer(frame);
                    Interlocked.Increment(ref framesRecorded);
                }
            }

            // channel completed: end of the video stream
            stream.Close();
        }
        catch (OperationCanceledException)
        {
            TryCloseStdin();
        }
        catch (Exception exception)
        {
            RecordSenderFailure(exception);
        }
    }

    private void WavWriterLoop()
    {
        try
        {
            var buffer = new float[AudioDrainFloats];
            while (true)
            {
                var count = audioTap.Drain(buffer);
                if (count == 0)
                {
                    if (audioTap.IsClosed)
                    {
                        break;
                    }

                    Thread.Sleep(4);
                    continue;
                }

                // open the wav file lazily, with the first audio samples: some
                // virus scanners briefly hold brand-new files open, so a short
                // retry loop keeps the recording alive if the first open fails
                if (wavWriter is null)
                {
                    wavWriter = OpenWavWriterWithRetry();
                }

                wavWriter.WriteFloatStereo(buffer.AsSpan(0, count));
            }

            // end of the recording: patch the WAV header sizes and release the
            // file so the merge pass can open it
            wavWriter?.Dispose();
            wavWriter = null;
        }
        catch (Exception exception)
        {
            wavWriter?.Dispose();
            wavWriter = null;
            RecordSenderFailure(exception);
        }
    }

    /// <summary>Opens the WAV file, retrying for a few seconds while another
    /// process (e.g. a virus scanner) holds the brand-new file briefly.</summary>
    private RecordingWavWriter OpenWavWriterWithRetry()
    {
        var deadline = Environment.TickCount64 + 5000;
        while (true)
        {
            try
            {
                return new RecordingWavWriter(wavPath!, audioSampleRate);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Remembers the first sender failure and stops feeding ffmpeg.</summary>
    private void RecordSenderFailure(Exception exception)
    {
        failureMessage ??= $"streaming to ffmpeg failed: {exception.Message}";
        FailRecording(failureMessage);
    }

    /// <summary>Marks the recording as failed when ffmpeg exits on its own
    /// while the recording still runs (called on a thread pool thread).</summary>
    private void OnFfmpegExited(object? sender, EventArgs args)
    {
        if (!recording)
        {
            return; // the user already stopped the recording normally
        }

        var exitCode = sender is Process exited ? exited.ExitCode : -1;
        FailRecording($"ffmpeg exited unexpectedly (code {exitCode}): {GetStderrTail(stderrTask is { IsCompleted: true } task ? task.Result : string.Empty)}");
    }

    /// <summary>Marks the recording as failed and stops feeding ffmpeg.</summary>
    private void FailRecording(string message)
    {
        if (state is not VideoRecordingState.Recording)
        {
            return;
        }

        failureMessage ??= message;
        state = VideoRecordingState.Failed;
        recording = false;
        videoChannel.Writer.TryComplete();
        audioTap.Close();
        TryCloseStdin();
    }

    // --- frame buffer pool ------------------------------------------------------

    private byte[] RentFrameBuffer() =>
        framePool.TryPop(out var buffer) ? buffer : new byte[FrameWidth * FrameHeight * 4];

    private void ReturnFrameBuffer(byte[] buffer) => framePool.Push(buffer);
}
