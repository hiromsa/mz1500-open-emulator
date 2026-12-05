using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Mz1500.Core.Sound;
using static Mz1500.Core.Capture.MediaFoundationInterop;

namespace Mz1500.Core.Capture;

/// <summary>
/// Records the emulated screen and sound directly into an MP4 (H.264 + AAC)
/// file using the built-in Windows Media Foundation <see cref="IMFSinkWriter"/>
/// pipeline, requiring no external executables such as ffmpeg.
///
/// Thread usage: <see cref="Start"/> / <see cref="StopAsync"/> run on the UI
/// thread, <see cref="SubmitFrame"/> runs on the emulation thread without
/// blocking, and one dedicated COM-initialized MTA worker thread feeds video
/// frames and stereo audio samples into Media Foundation.
/// </summary>
public sealed class MediaFoundationVideoRecorder : IVideoRecorder
{
    private const int VideoQueueCapacity = 8;
    private const int AudioChunkPairs = 2048;
    private const int AacAvgBytesPerSecond = 24000; // 192 kbps
    private const long HnsPerSecond = 10_000_000L;

    private readonly record struct QueuedFrame(byte[] Buffer, long TimestampHns);

    private readonly double sourceFramerate;
    private readonly int targetFramerate;
    private readonly int audioSampleRate;
    private readonly int audioChannels;
    private readonly int frameSkip;
    private readonly long frameDurationHns;
    private readonly int frameByteSize;

    private readonly Channel<QueuedFrame> videoChannel;
    private readonly ConcurrentStack<byte[]> framePool = [];
    private readonly Stopwatch stopwatch = new();
    private readonly RecordingAudioTap audioTap = new();

    private Thread? writerThread;
    private TaskCompletionSource? writerCompletion;
    private ManualResetEventSlim? initCompleted;
    private Exception? initException;

    private int frameCounter;
    private volatile bool recording;
    private volatile VideoRecordingState state = VideoRecordingState.Idle;
    private string? failureMessage;
    private long framesRecorded;
    private long framesDropped;

    /// <summary>
    /// Creates a built-in Media Foundation recorder; writing begins when <see cref="Start"/> is called.
    /// </summary>
    public MediaFoundationVideoRecorder(
        double sourceFramerate,
        int targetFramerate,
        int frameWidth,
        int frameHeight,
        int audioSampleRate = SoundSystem.DefaultSampleRate,
        int audioChannels = 2)
    {
        if (sourceFramerate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFramerate));
        }

        if (targetFramerate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetFramerate));
        }

        if (frameWidth <= 0 || frameHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWidth), "The frame size must be positive.");
        }

        if (audioSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(audioSampleRate));
        }

        if (audioChannels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(audioChannels));
        }

        this.sourceFramerate = sourceFramerate;
        this.targetFramerate = targetFramerate;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        this.audioSampleRate = audioSampleRate;
        this.audioChannels = audioChannels;
        frameSkip = Math.Max(1, (int)Math.Round(sourceFramerate / targetFramerate));
        frameDurationHns = Math.Max(1L, (long)Math.Round(HnsPerSecond / (sourceFramerate / frameSkip)));
        frameByteSize = frameWidth * frameHeight * 4;

        videoChannel = Channel.CreateBounded<QueuedFrame>(new BoundedChannelOptions(VideoQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
    }

    /// <inheritdoc />
    public int FrameWidth { get; }

    /// <inheritdoc />
    public int FrameHeight { get; }

    /// <inheritdoc />
    public VideoRecordingState State => state;

    /// <inheritdoc />
    public string? FailureMessage => failureMessage;

    /// <inheritdoc />
    public string OutputPath { get; private set; } = string.Empty;

    /// <inheritdoc />
    public long FramesRecorded => Volatile.Read(ref framesRecorded);

    /// <inheritdoc />
    public long FramesDropped => Volatile.Read(ref framesDropped);

    /// <inheritdoc />
    public long AudioDroppedSamples => audioTap.DroppedFloats / audioChannels;

    /// <inheritdoc />
    public TimeSpan Elapsed => stopwatch.Elapsed;

    /// <inheritdoc />
    public double VideoFramerate => sourceFramerate / frameSkip;

    /// <inheritdoc />
    public RecordingAudioTap AudioTap => audioTap;

    /// <inheritdoc />
    public void Start(string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (state is VideoRecordingState.Recording)
        {
            throw new InvalidOperationException("Recording is already in progress.");
        }

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        OutputPath = outputPath;
        failureMessage = null;
        initException = null;
        Interlocked.Exchange(ref framesRecorded, 0);
        Interlocked.Exchange(ref framesDropped, 0);
        frameCounter = 0;

        initCompleted = new ManualResetEventSlim(false);
        writerCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        writerThread = new Thread(() => RunWriterThread(outputPath))
        {
            IsBackground = true,
            Name = "MZ1500 MF Video Writer",
        };
        writerThread.SetApartmentState(ApartmentState.MTA);
        writerThread.Start();

        initCompleted.Wait();
        initCompleted.Dispose();
        initCompleted = null;

        if (initException is not null)
        {
            writerThread.Join(5000);
            writerThread = null;
            writerCompletion = null;
            state = VideoRecordingState.Failed;
            failureMessage = initException.Message;
            if (initException is VideoRecordingException recordedEx)
            {
                throw recordedEx;
            }

            throw new VideoRecordingException(initException.Message, initException);
        }

        state = VideoRecordingState.Recording;
        recording = true;
        stopwatch.Restart();
    }

    /// <inheritdoc />
    public void SubmitFrame(ReadOnlySpan<byte> bgraFrame)
    {
        if (!recording || bgraFrame.Length != frameByteSize)
        {
            return;
        }

        var index = frameCounter++;
        if (frameSkip > 1 && index % frameSkip != 0)
        {
            return;
        }

        var timestampHns = (long)Math.Round(index * HnsPerSecond / sourceFramerate);
        var buffer = RentFrameBuffer();
        bgraFrame.CopyTo(buffer);

        var queued = new QueuedFrame(buffer, timestampHns);
        if (!videoChannel.Writer.TryWrite(queued))
        {
            if (videoChannel.Reader.TryRead(out var dropped))
            {
                ReturnFrameBuffer(dropped.Buffer);
                Interlocked.Increment(ref framesDropped);
            }

            if (!videoChannel.Writer.TryWrite(queued))
            {
                ReturnFrameBuffer(buffer);
            }
        }
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        var completion = writerCompletion;
        if (completion is null || state is not VideoRecordingState.Recording)
        {
            return;
        }

        recording = false;
        audioTap.Close();
        videoChannel.Writer.TryComplete();

        await completion.Task.ConfigureAwait(false);

        if (writerThread is not null)
        {
            await Task.Run(() => writerThread.Join(10_000)).ConfigureAwait(false);
            writerThread = null;
        }

        writerCompletion = null;
        stopwatch.Stop();

        if (failureMessage is not null)
        {
            state = VideoRecordingState.Failed;
            throw new VideoRecordingException(failureMessage);
        }

        state = VideoRecordingState.Idle;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (state is VideoRecordingState.Recording)
        {
            try
            {
                StopAsync().GetAwaiter().GetResult();
            }
            catch
            {
                // Dispose must never throw
            }
        }
    }

    private void RunWriterThread(string outputPath)
    {
        var comInitialized = false;
        var mfStarted = false;
        IMFSinkWriter? sinkWriter = null;
        uint videoStreamIndex = 0;
        uint audioStreamIndex = 0;

        try
        {
            var hrCom = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded);
            if (hrCom >= 0)
            {
                comInitialized = true;
            }
            else if (hrCom != RpcEChangedMode)
            {
                ThrowIfFailed(hrCom, "CoInitializeEx");
            }

            ThrowIfFailed(MFStartup(MfVersion, 0), "MFStartup");
            mfStarted = true;

            sinkWriter = CreateConfiguredSinkWriter(outputPath, out videoStreamIndex, out audioStreamIndex);
            ThrowIfFailed(sinkWriter.BeginWriting(), "IMFSinkWriter.BeginWriting");
        }
        catch (Exception ex)
        {
            initException = ex;
            initCompleted?.Set();
            ReleaseComObject(sinkWriter);
            if (mfStarted)
            {
                MFShutdown();
            }
            if (comInitialized)
            {
                CoUninitialize();
            }
            writerCompletion?.TrySetResult();
            return;
        }

        initCompleted?.Set();

        long totalAudioPairsWritten = 0;
        long totalVideoFramesWritten = 0;
        var floatScratch = new float[AudioChunkPairs * audioChannels];
        var pcmScratch = new short[AudioChunkPairs * audioChannels];

        try
        {
            PumpStreams(
                sinkWriter,
                videoStreamIndex,
                audioStreamIndex,
                floatScratch,
                pcmScratch,
                ref totalVideoFramesWritten,
                ref totalAudioPairsWritten);

            // IMFSinkWriter.Finalize fails if an added stream received zero samples.
            if (totalVideoFramesWritten > 0)
            {
                if (totalAudioPairsWritten == 0)
                {
                    Array.Clear(pcmScratch);
                    var silentPairs = Math.Min(AudioChunkPairs, audioSampleRate / 10);
                    WritePcmSample(sinkWriter, audioStreamIndex, pcmScratch, silentPairs, ref totalAudioPairsWritten);
                }

                ThrowIfFailed(sinkWriter.Finalize(), "IMFSinkWriter.Finalize");
            }
        }
        catch (Exception ex)
        {
            failureMessage ??= ex.Message;
            state = VideoRecordingState.Failed;
        }
        finally
        {
            while (videoChannel.Reader.TryRead(out var leftover))
            {
                ReturnFrameBuffer(leftover.Buffer);
            }

            ReleaseComObject(sinkWriter);
            MFShutdown();
            if (comInitialized)
            {
                CoUninitialize();
            }

            writerCompletion?.TrySetResult();
        }

        if (totalVideoFramesWritten == 0 && File.Exists(outputPath))
        {
            try
            {
                File.Delete(outputPath);
            }
            catch
            {
                // best effort cleanup for zero-frame recordings
            }
        }
    }

    private void PumpStreams(
        IMFSinkWriter sinkWriter,
        uint videoStreamIndex,
        uint audioStreamIndex,
        float[] floatScratch,
        short[] pcmScratch,
        ref long totalVideoFramesWritten,
        ref long totalAudioPairsWritten)
    {
        var reader = videoChannel.Reader;

        while (true)
        {
            var didWork = false;

            while (reader.TryRead(out var frame))
            {
                didWork = true;
                try
                {
                    WriteVideoSample(sinkWriter, videoStreamIndex, frame.Buffer, frame.TimestampHns);
                    totalVideoFramesWritten++;
                    Interlocked.Increment(ref framesRecorded);
                }
                finally
                {
                    ReturnFrameBuffer(frame.Buffer);
                }

                DrainAvailableAudio(
                    sinkWriter,
                    audioStreamIndex,
                    floatScratch,
                    pcmScratch,
                    ref totalAudioPairsWritten,
                    drainAll: false);
            }

            if (DrainAvailableAudio(
                    sinkWriter,
                    audioStreamIndex,
                    floatScratch,
                    pcmScratch,
                    ref totalAudioPairsWritten,
                    drainAll: audioTap.IsClosed))
            {
                didWork = true;
            }

            if (reader.Completion.IsCompleted && audioTap.IsClosed && audioTap.AvailablePairs == 0)
            {
                break;
            }

            if (!didWork)
            {
                Thread.Sleep(4);
            }
        }
    }

    private bool DrainAvailableAudio(
        IMFSinkWriter sinkWriter,
        uint audioStreamIndex,
        float[] floatScratch,
        short[] pcmScratch,
        ref long totalAudioPairsWritten,
        bool drainAll)
    {
        var wroteAny = false;
        while (audioTap.AvailablePairs >= AudioChunkPairs || (drainAll && audioTap.AvailablePairs > 0))
        {
            var floatsRead = audioTap.Drain(floatScratch);
            var pairCount = floatsRead / audioChannels;
            if (pairCount <= 0)
            {
                break;
            }

            var sampleCount = pairCount * audioChannels;
            for (var i = 0; i < sampleCount; i++)
            {
                pcmScratch[i] = (short)Math.Clamp((int)MathF.Round(floatScratch[i] * 32767.0f), short.MinValue, short.MaxValue);
            }

            WritePcmSample(sinkWriter, audioStreamIndex, pcmScratch, pairCount, ref totalAudioPairsWritten);
            wroteAny = true;
        }

        return wroteAny;
    }

    private IMFSinkWriter CreateConfiguredSinkWriter(
        string outputPath,
        out uint videoStreamIndex,
        out uint audioStreamIndex)
    {
        IMFAttributes? writerAttributes = null;
        IMFMediaType? videoOutType = null;
        IMFMediaType? videoInType = null;
        IMFMediaType? audioOutType = null;
        IMFMediaType? audioInType = null;

        try
        {
            ThrowIfFailed(MFCreateAttributes(out writerAttributes, 2), "MFCreateAttributes");
            ThrowIfFailed(writerAttributes.SetGUID(in MfTranscodeContainerType, in MfTranscodeContainerTypeMpeg4), "SetContainerType");
            ThrowIfFailed(writerAttributes.SetUINT32(in MfSinkWriterDisableThrottling, 1), "DisableThrottling");

            ThrowIfFailed(
                MFCreateSinkWriterFromURL(outputPath, IntPtr.Zero, writerAttributes, out var sinkWriter),
                "MFCreateSinkWriterFromURL");

            try
            {
                (videoOutType, videoInType) = CreateVideoMediaTypes();
                ThrowIfFailed(sinkWriter.AddStream(videoOutType, out videoStreamIndex), "AddStream(Video)");
                ThrowIfFailed(sinkWriter.SetInputMediaType(videoStreamIndex, videoInType, null), "SetInputMediaType(Video)");

                (audioOutType, audioInType) = CreateAudioMediaTypes();
                ThrowIfFailed(sinkWriter.AddStream(audioOutType, out audioStreamIndex), "AddStream(Audio)");
                ThrowIfFailed(sinkWriter.SetInputMediaType(audioStreamIndex, audioInType, null), "SetInputMediaType(Audio)");
            }
            catch
            {
                ReleaseComObject(sinkWriter);
                throw;
            }

            return sinkWriter;
        }
        finally
        {
            ReleaseComObject(audioInType);
            ReleaseComObject(audioOutType);
            ReleaseComObject(videoInType);
            ReleaseComObject(videoOutType);
            ReleaseComObject(writerAttributes);
        }
    }

    private (IMFMediaType OutType, IMFMediaType InType) CreateVideoMediaTypes()
    {
        var fpsNum = (uint)Math.Max(1, Math.Round(VideoFramerate * 1000.0));
        const uint fpsDen = 1000;
        var frameSize = PackSize((uint)FrameWidth, (uint)FrameHeight);
        var frameRate = PackSize(fpsNum, fpsDen);
        var aspect = PackSize(1, 1);
        var bitrate = (uint)Math.Clamp((long)FrameWidth * FrameHeight * Math.Max(1, targetFramerate) / 3, 4_000_000L, 20_000_000L);

        ThrowIfFailed(MFCreateMediaType(out var outType), "MFCreateMediaType(VideoOut)");
        ThrowIfFailed(outType.SetGUID(in MfMtMajorType, in MfMediaTypeVideo), "VideoOut.MajorType");
        ThrowIfFailed(outType.SetGUID(in MfMtSubtype, in MfVideoFormatH264), "VideoOut.Subtype");
        ThrowIfFailed(outType.SetUINT32(in MfMtAvgBitrate, bitrate), "VideoOut.Bitrate");
        ThrowIfFailed(outType.SetUINT32(in MfMtInterlaceMode, MfVideoInterlaceProgressive), "VideoOut.Interlace");
        ThrowIfFailed(outType.SetUINT64(in MfMtFrameSize, frameSize), "VideoOut.FrameSize");
        ThrowIfFailed(outType.SetUINT64(in MfMtFrameRate, frameRate), "VideoOut.FrameRate");
        ThrowIfFailed(outType.SetUINT64(in MfMtPixelAspectRatio, aspect), "VideoOut.PixelAspect");

        ThrowIfFailed(MFCreateMediaType(out var inType), "MFCreateMediaType(VideoIn)");
        ThrowIfFailed(inType.SetGUID(in MfMtMajorType, in MfMediaTypeVideo), "VideoIn.MajorType");
        ThrowIfFailed(inType.SetGUID(in MfMtSubtype, in MfVideoFormatRgb32), "VideoIn.Subtype");
        ThrowIfFailed(inType.SetUINT32(in MfMtInterlaceMode, MfVideoInterlaceProgressive), "VideoIn.Interlace");
        ThrowIfFailed(inType.SetUINT64(in MfMtFrameSize, frameSize), "VideoIn.FrameSize");
        ThrowIfFailed(inType.SetUINT64(in MfMtFrameRate, frameRate), "VideoIn.FrameRate");
        ThrowIfFailed(inType.SetUINT64(in MfMtPixelAspectRatio, aspect), "VideoIn.PixelAspect");
        // Positive stride selects top-down orientation for 32-bit BGRA frames.
        ThrowIfFailed(inType.SetUINT32(in MfMtDefaultStride, (uint)(FrameWidth * 4)), "VideoIn.DefaultStride");

        return (outType, inType);
    }

    private (IMFMediaType OutType, IMFMediaType InType) CreateAudioMediaTypes()
    {
        var blockAlign = (uint)(audioChannels * sizeof(short));
        var pcmBytesPerSec = (uint)(audioSampleRate * blockAlign);

        ThrowIfFailed(MFCreateMediaType(out var outType), "MFCreateMediaType(AudioOut)");
        ThrowIfFailed(outType.SetGUID(in MfMtMajorType, in MfMediaTypeAudio), "AudioOut.MajorType");
        ThrowIfFailed(outType.SetGUID(in MfMtSubtype, in MfAudioFormatAac), "AudioOut.Subtype");
        ThrowIfFailed(outType.SetUINT32(in MfMtAudioBitsPerSample, 16), "AudioOut.BitsPerSample");
        ThrowIfFailed(outType.SetUINT32(in MfMtAudioSamplesPerSecond, (uint)audioSampleRate), "AudioOut.SampleRate");
        ThrowIfFailed(outType.SetUINT32(in MfMtAudioNumChannels, (uint)audioChannels), "AudioOut.Channels");
        ThrowIfFailed(outType.SetUINT32(in MfMtAudioAvgBytesPerSecond, AacAvgBytesPerSecond), "AudioOut.AvgBytesPerSec");
        ThrowIfFailed(outType.SetUINT32(in MfMtAacPayloadType, 0), "AudioOut.PayloadType");

        ThrowIfFailed(MFCreateMediaType(out var inType), "MFCreateMediaType(AudioIn)");
        ThrowIfFailed(inType.SetGUID(in MfMtMajorType, in MfMediaTypeAudio), "AudioIn.MajorType");
        ThrowIfFailed(inType.SetGUID(in MfMtSubtype, in MfAudioFormatPcm), "AudioIn.Subtype");
        ThrowIfFailed(inType.SetUINT32(in MfMtAudioBitsPerSample, 16), "AudioIn.BitsPerSample");
        ThrowIfFailed(inType.SetUINT32(in MfMtAudioSamplesPerSecond, (uint)audioSampleRate), "AudioIn.SampleRate");
        ThrowIfFailed(inType.SetUINT32(in MfMtAudioNumChannels, (uint)audioChannels), "AudioIn.Channels");
        ThrowIfFailed(inType.SetUINT32(in MfMtAudioBlockAlignment, blockAlign), "AudioIn.BlockAlign");
        ThrowIfFailed(inType.SetUINT32(in MfMtAudioAvgBytesPerSecond, pcmBytesPerSec), "AudioIn.AvgBytesPerSec");

        return (outType, inType);
    }

    private void WriteVideoSample(IMFSinkWriter sinkWriter, uint streamIndex, byte[] bgraFrame, long timestampHns) =>
        WriteSampleCore(
            sinkWriter,
            streamIndex,
            frameByteSize,
            timestampHns,
            frameDurationHns,
            destPtr => Marshal.Copy(bgraFrame, 0, destPtr, frameByteSize),
            "Video");

    private void WritePcmSample(
        IMFSinkWriter sinkWriter,
        uint streamIndex,
        short[] pcmScratch,
        int pairCount,
        ref long totalAudioPairsWritten)
    {
        var sampleCount = pairCount * audioChannels;
        var byteLength = sampleCount * sizeof(short);
        var timestampHns = totalAudioPairsWritten * HnsPerSecond / audioSampleRate;
        var durationHns = Math.Max(1L, pairCount * HnsPerSecond / audioSampleRate);

        WriteSampleCore(
            sinkWriter,
            streamIndex,
            byteLength,
            timestampHns,
            durationHns,
            destPtr => Marshal.Copy(pcmScratch, 0, destPtr, sampleCount),
            "Audio");

        totalAudioPairsWritten += pairCount;
    }

    private static void WriteSampleCore(
        IMFSinkWriter sinkWriter,
        uint streamIndex,
        int byteLength,
        long timestampHns,
        long durationHns,
        Action<IntPtr> copyToBuffer,
        string streamLabel)
    {
        IMFMediaBuffer? buffer = null;
        IMFSample? sample = null;
        var locked = false;

        try
        {
            ThrowIfFailed(MFCreateMemoryBuffer((uint)byteLength, out buffer), $"MFCreateMemoryBuffer({streamLabel})");
            ThrowIfFailed(buffer.Lock(out var destPtr, out _, out _), $"IMFMediaBuffer.Lock({streamLabel})");
            locked = true;
            copyToBuffer(destPtr);
            ThrowIfFailed(buffer.Unlock(), $"IMFMediaBuffer.Unlock({streamLabel})");
            locked = false;
            ThrowIfFailed(buffer.SetCurrentLength((uint)byteLength), $"SetCurrentLength({streamLabel})");

            ThrowIfFailed(MFCreateSample(out sample), $"MFCreateSample({streamLabel})");
            ThrowIfFailed(sample.AddBuffer(buffer), $"AddBuffer({streamLabel})");
            ThrowIfFailed(sample.SetSampleTime(timestampHns), $"SetSampleTime({streamLabel})");
            ThrowIfFailed(sample.SetSampleDuration(durationHns), $"SetSampleDuration({streamLabel})");

            ThrowIfFailed(sinkWriter.WriteSample(streamIndex, sample), $"WriteSample({streamLabel})");
        }
        finally
        {
            if (locked && buffer is not null)
            {
                buffer.Unlock();
            }

            ReleaseComObject(sample);
            ReleaseComObject(buffer);
        }
    }

    private byte[] RentFrameBuffer() =>
        framePool.TryPop(out var buffer) ? buffer : new byte[frameByteSize];

    private void ReturnFrameBuffer(byte[] buffer)
    {
        if (framePool.Count < VideoQueueCapacity * 2)
        {
            framePool.Push(buffer);
        }
    }
}
