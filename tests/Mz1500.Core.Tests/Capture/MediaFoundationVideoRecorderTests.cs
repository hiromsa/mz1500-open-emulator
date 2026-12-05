using System.Runtime.InteropServices;
using System.Text;
using Mz1500.Core.Capture;
using static Mz1500.Core.Capture.MediaFoundationInterop;

namespace Mz1500.Core.Tests.Capture;

public sealed class MediaFoundationVideoRecorderTests : IDisposable
{
    private readonly string tempDir;

    public MediaFoundationVideoRecorderTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"mz1500-mf-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        catch
        {
            // best effort temp cleanup
        }
    }

    [Fact]
    public void Constructor_RejectsInvalidParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MediaFoundationVideoRecorder(0, 60, 320, 200));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MediaFoundationVideoRecorder(59.94, 0, 320, 200));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MediaFoundationVideoRecorder(59.94, 60, 0, 200));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MediaFoundationVideoRecorder(59.94, 60, 320, 0));
    }

    [Fact]
    public async Task Start_WhenAlreadyRecording_ThrowsInvalidOperationException()
    {
        var outputPath = Path.Combine(tempDir, "double-start.mp4");
        using var recorder = new MediaFoundationVideoRecorder(59.94, 60, 320, 200);
        recorder.Start(outputPath);

        Assert.Throws<InvalidOperationException>(() => recorder.Start(outputPath));

        await recorder.StopAsync();
    }

    [Fact]
    public async Task SubmitFrame_WithWrongSize_IsIgnored()
    {
        var outputPath = Path.Combine(tempDir, "wrong-size.mp4");
        using var recorder = new MediaFoundationVideoRecorder(59.94, 60, 320, 200);
        recorder.Start(outputPath);

        recorder.SubmitFrame(new byte[100]);
        await recorder.StopAsync();

        Assert.Equal(0, recorder.FramesRecorded);
        Assert.False(File.Exists(outputPath));
    }

    [Fact]
    public async Task Record30Fps_SkipsEveryOtherFrame()
    {
        var outputPath = Path.Combine(tempDir, "fps30.mp4");
        using var recorder = new MediaFoundationVideoRecorder(59.94, 30, 320, 200);
        recorder.Start(outputPath);

        var frame = CreateSplitColorBgraFrame(320, 200);
        for (var i = 0; i < 20; i++)
        {
            recorder.SubmitFrame(frame);
            await Task.Delay(16);
        }

        await recorder.StopAsync();

        Assert.Equal(VideoRecordingState.Idle, recorder.State);
        Assert.Equal(10, recorder.FramesRecorded);
        Assert.True(File.Exists(outputPath));
    }

    [Fact]
    public async Task RecordAndStopAsync_ProducesMp4WithTopDownOrientationAndAudio()
    {
        const int width = 320;
        const int height = 200;
        var outputPath = Path.Combine(tempDir, "split-color-audio.mp4");

        using var recorder = new MediaFoundationVideoRecorder(59.94, 60, width, height);
        recorder.Start(outputPath);
        Assert.Equal(VideoRecordingState.Recording, recorder.State);

        var frame = CreateSplitColorBgraFrame(width, height);
        var audioChunk = CreateSineStereoFloats(800, 48000, 440.0);

        for (var i = 0; i < 24; i++)
        {
            recorder.SubmitFrame(frame);
            recorder.AudioTap.Write(audioChunk);
            await Task.Delay(5);
        }

        await recorder.StopAsync();

        Assert.Equal(VideoRecordingState.Idle, recorder.State);
        Assert.Null(recorder.FailureMessage);
        Assert.Equal(24, recorder.FramesRecorded);
        Assert.True(File.Exists(outputPath));

        var fileBytes = await File.ReadAllBytesAsync(outputPath);
        Assert.True(fileBytes.Length > 2048, $"Expected non-trivial MP4 output, got {fileBytes.Length} bytes.");
        Assert.Equal("ftyp", Encoding.ASCII.GetString(fileBytes, 4, 4));

        var decoded = DecodeMp4Summary(outputPath, width, height);
        Assert.True(decoded.VideoSampleCount > 0, "Expected decoded H.264 video frames.");
        Assert.True(decoded.AudioSampleCount > 0, "Expected decoded AAC audio samples.");
        Assert.True(decoded.TopPixelB > 180 && decoded.TopPixelR < 60,
            $"Expected top half to be blue (top-down RGB32), got BGR=({decoded.TopPixelB},{decoded.TopPixelR}).");
        Assert.True(decoded.BottomPixelR > 180 && decoded.BottomPixelB < 60,
            $"Expected bottom half to be red (top-down RGB32), got BGR=({decoded.BottomPixelB},{decoded.BottomPixelR}).");
    }

    [Fact]
    public async Task RecordNonMultipleOf16Height_480x300_Succeeds()
    {
        const int width = 480;
        const int height = 300;
        var outputPath = Path.Combine(tempDir, "scale150.mp4");

        using var recorder = new MediaFoundationVideoRecorder(59.94, 60, width, height);
        recorder.Start(outputPath);

        var frame = CreateSplitColorBgraFrame(width, height);
        for (var i = 0; i < 12; i++)
        {
            recorder.SubmitFrame(frame);
            await Task.Delay(16);
        }

        await recorder.StopAsync();

        Assert.Equal(VideoRecordingState.Idle, recorder.State);
        Assert.Equal(12, recorder.FramesRecorded);
        Assert.True(new FileInfo(outputPath).Length > 1024);
    }

    private static byte[] CreateSplitColorBgraFrame(int width, int height)
    {
        var buffer = new byte[width * height * 4];
        var halfY = height / 2;

        for (var y = 0; y < height; y++)
        {
            var isTop = y < halfY;
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                buffer[offset + 0] = isTop ? (byte)255 : (byte)0; // B
                buffer[offset + 1] = 0;                           // G
                buffer[offset + 2] = isTop ? (byte)0 : (byte)255; // R
                buffer[offset + 3] = 255;                         // A
            }
        }

        return buffer;
    }

    private static float[] CreateSineStereoFloats(int stereoPairs, int sampleRate, double frequencyHz)
    {
        var samples = new float[stereoPairs * 2];
        for (var i = 0; i < stereoPairs; i++)
        {
            var v = 0.25f * MathF.Sin((float)(2.0 * Math.PI * frequencyHz * i / sampleRate));
            samples[i * 2] = v;
            samples[i * 2 + 1] = v;
        }

        return samples;
    }

    private readonly record struct DecodedSummary(
        int VideoSampleCount,
        int AudioSampleCount,
        byte TopPixelB,
        byte TopPixelR,
        byte BottomPixelB,
        byte BottomPixelR);

    private static DecodedSummary DecodeMp4Summary(string path, int width, int height)
    {
        DecodedSummary? result = null;
        Exception? threadEx = null;

        var thread = new Thread(() =>
        {
            var comInit = false;
            var mfStarted = false;
            IMFAttributes? attrs = null;
            IMFSourceReader? reader = null;
            IMFMediaType? rgbType = null;
            IMFMediaType? pcmType = null;

            try
            {
                var hrCom = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded);
                if (hrCom >= 0)
                {
                    comInit = true;
                }
                else if (hrCom != RpcEChangedMode)
                {
                    ThrowIfFailed(hrCom, "CoInitializeEx(Test)");
                }

                ThrowIfFailed(MFStartup(MfVersion, 0), "MFStartup(Test)");
                mfStarted = true;

                ThrowIfFailed(MFCreateAttributes(out attrs, 1), "MFCreateAttributes(Test)");
                ThrowIfFailed(attrs.SetUINT32(in MfSourceReaderEnableVideoProcessing, 1), "EnableVideoProcessing");
                ThrowIfFailed(MFCreateSourceReaderFromURL(path, attrs, out reader), "MFCreateSourceReaderFromURL");

                ThrowIfFailed(MFCreateMediaType(out rgbType), "MFCreateMediaType(RGB32)");
                ThrowIfFailed(rgbType.SetGUID(in MfMtMajorType, in MfMediaTypeVideo), "RGB32.Major");
                ThrowIfFailed(rgbType.SetGUID(in MfMtSubtype, in MfVideoFormatRgb32), "RGB32.Sub");
                ThrowIfFailed(reader.SetCurrentMediaType(MfSourceReaderFirstVideoStream, IntPtr.Zero, rgbType), "SetCurrentMediaType(Video)");

                ThrowIfFailed(reader.GetCurrentMediaType(MfSourceReaderFirstVideoStream, out var currentVideoType), "GetCurrentMediaType");
                var actualStride = currentVideoType.GetUINT32(in MfMtDefaultStride, out var strideRaw) == 0
                    ? unchecked((int)strideRaw)
                    : 0;
                ReleaseComObject(currentVideoType);

                ThrowIfFailed(MFCreateMediaType(out pcmType), "MFCreateMediaType(PCM)");
                ThrowIfFailed(pcmType.SetGUID(in MfMtMajorType, in MfMediaTypeAudio), "PCM.Major");
                ThrowIfFailed(pcmType.SetGUID(in MfMtSubtype, in MfAudioFormatPcm), "PCM.Sub");
                ThrowIfFailed(reader.SetCurrentMediaType(MfSourceReaderFirstAudioStream, IntPtr.Zero, pcmType), "SetCurrentMediaType(Audio)");

                var videoSamples = 0;
                byte topB = 0, topR = 0, bottomB = 0, bottomR = 0;

                while (true)
                {
                    ThrowIfFailed(
                        reader.ReadSample(MfSourceReaderFirstVideoStream, 0, out _, out var flags, out _, out var sample),
                        "ReadSample(Video)");

                    if ((flags & MfSourceReaderFlagEndOfStream) != 0)
                    {
                        ReleaseComObject(sample);
                        break;
                    }

                    if (sample is null)
                    {
                        continue;
                    }

                    try
                    {
                        videoSamples++;
                        if (videoSamples == 2)
                        {
                            ThrowIfFailed(sample.ConvertToContiguousBuffer(out var buffer), "ConvertToContiguousBuffer");
                            try
                            {
                                ThrowIfFailed(buffer.Lock(out var ptr, out _, out var curLen), "Buffer.Lock");
                                try
                                {
                                    var bytes = new byte[(int)curLen];
                                    Marshal.Copy(ptr, bytes, 0, bytes.Length);
                                    var stride = bytes.Length / height;
                                    var topOffset = (actualStride < 0 ? (height - 10) : 10) * Math.Abs(actualStride > 0 ? actualStride : stride) + (width / 2) * 4;
                                    var bottomOffset = (actualStride < 0 ? 10 : (height - 10)) * Math.Abs(actualStride > 0 ? actualStride : stride) + (width / 2) * 4;
                                    topB = bytes[topOffset + 0];
                                    topR = bytes[topOffset + 2];
                                    bottomB = bytes[bottomOffset + 0];
                                    bottomR = bytes[bottomOffset + 2];
                                }
                                finally
                                {
                                    buffer.Unlock();
                                }
                            }
                            finally
                            {
                                ReleaseComObject(buffer);
                            }
                        }
                    }
                    finally
                    {
                        ReleaseComObject(sample);
                    }
                }

                var audioSamples = 0;
                while (true)
                {
                    ThrowIfFailed(
                        reader.ReadSample(MfSourceReaderFirstAudioStream, 0, out _, out var flags, out _, out var sample),
                        "ReadSample(Audio)");

                    if ((flags & MfSourceReaderFlagEndOfStream) != 0)
                    {
                        ReleaseComObject(sample);
                        break;
                    }

                    if (sample is not null)
                    {
                        audioSamples++;
                        ReleaseComObject(sample);
                    }
                }

                result = new DecodedSummary(videoSamples, audioSamples, topB, topR, bottomB, bottomR);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                ReleaseComObject(pcmType);
                ReleaseComObject(rgbType);
                ReleaseComObject(reader);
                ReleaseComObject(attrs);
                if (mfStarted)
                {
                    MFShutdown();
                }
                if (comInit)
                {
                    CoUninitialize();
                }
            }
        });

        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();

        if (threadEx is not null)
        {
            throw threadEx;
        }

        return result!.Value;
    }
}
