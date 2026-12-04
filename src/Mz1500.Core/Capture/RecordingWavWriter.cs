namespace Mz1500.Core.Capture;

/// <summary>
/// Writes the captured sound into a plain PCM16 stereo WAV file while a video
/// recording runs. The WAV is merged into the recorded MP4 after the recording
/// stopped, which keeps the live ffmpeg process free of any second input that
/// could stall its demuxer (and thereby desynchronize sound and picture).
/// </summary>
public sealed class RecordingWavWriter : IDisposable
{
    private readonly Stream stream;
    private readonly byte[] pcmBuffer;
    private readonly int sampleRate;
    private bool headerFinalized;
    private bool disposed;

    /// <summary>Creates the WAV file and writes its header placeholder.</summary>
    /// <param name="path">Destination WAV file path.</param>
    /// <param name="sampleRate">Sample rate in Hz.</param>
    public RecordingWavWriter(string path, int sampleRate)
    {
        this.sampleRate = sampleRate;
        stream = OpenStream(path);
        pcmBuffer = new byte[8192]; // 4096 stereo pairs worth of PCM16
        WriteHeader();
    }

    /// <summary>Opens the WAV file for writing. Virus scanners and similar
    /// tools briefly hold brand-new files open, so a few quick retries are
    /// made before giving up.</summary>
    private static Stream OpenStream(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Number of stereo sample pairs written so far.</summary>
    public long PairsWritten { get; private set; }

    /// <summary>
    /// Appends stereo interleaved float samples (values -1..1) as PCM16.
    /// </summary>
    public void WriteFloatStereo(ReadOnlySpan<float> samples)
    {
        var pairs = samples.Length / 2;
        if (pairs == 0)
        {
            return;
        }

        var offset = 0;
        while (offset < samples.Length)
        {
            var floatsToWrite = Math.Min(samples.Length - offset, pcmBuffer.Length / 2);
            var bytesToWrite = floatsToWrite * 2;
            for (var i = 0; i < floatsToWrite; i++)
            {
                var value = Math.Clamp(samples[offset + i], -1f, 1f);
                var pcm = (short)(value * 32767f);
                pcmBuffer[2 * i] = (byte)pcm;
                pcmBuffer[2 * i + 1] = (byte)((uint)pcm >> 8);
            }

            stream.Write(pcmBuffer, 0, bytesToWrite);
            offset += floatsToWrite;
        }

        PairsWritten += pairs;
    }

    /// <summary>Writes the final sizes into the header and flushes the file.</summary>
    public void Finish()
    {
        if (headerFinalized)
        {
            return;
        }

        headerFinalized = true;
        stream.Flush();

        // RIFF chunk size (file length - 8) and data chunk size
        var fileLength = stream.Length;
        var dataSize = PairsWritten * 4;
        stream.Position = 4;
        WriteInt32((int)(fileLength - 8));
        stream.Position = 40;
        WriteInt32((int)dataSize);
        stream.Position = fileLength;
        stream.Flush();
    }

    private void WriteHeader()
    {
        // 44 byte canonical PCM WAV header, data size patched on Finish
        var byteRate = sampleRate * 2 * 2; // stereo, 16 bit
        stream.Write("RIFF"u8);
        WriteInt32(36); // patched on Finish
        stream.Write("WAVE"u8);
        stream.Write("fmt "u8);
        WriteInt32(16);          // format chunk length
        WriteInt16(1);           // PCM
        WriteInt16(2);           // channels
        WriteInt32(sampleRate);
        WriteInt32(byteRate);
        WriteInt16(4);           // block align (2 channels * 2 bytes)
        WriteInt16(16);          // bits per sample
        stream.Write("data"u8);
        WriteInt32(0); // patched on Finish
    }

    private void WriteInt32(int value)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 24));
    }

    private void WriteInt16(short value)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)((uint)value >> 8));
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Finish();
        stream.Dispose();
    }
}
