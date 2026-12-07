namespace Mz1500.Core.Storage;

/// <summary>
/// Cassette tape (CMT) data recorder. Converts a .mzt tape image into a PWM
/// waveform (48 kHz, one byte per sample: FFh = high / 00h = low) and plays it
/// back through the EAR line, following the reference implementation
/// (datarec.cpp, "format info written in 試験に出るX1" MZ format):
/// low 1 s, leader, header block twice, low 1 s, leader, data block.
/// Recording (PWM to image) is not implemented, as in the reference.
/// </summary>
public sealed class DataRecorder(double cpuClockHz)
{
    /// <summary>Waveform sample rate in Hz (fixed, as in the reference).</summary>
    public const int SampleRate = 48000;

    // '1' bit: 24 high + 29 low samples, '0' bit: 11 high + 15 low samples
    private const int OneHighSamples = 24;
    private const int OneLowSamples = 29;
    private const int ZeroHighSamples = 11;
    private const int ZeroLowSamples = 15;

    private const int MztHeaderSize = 128;

    private readonly double samplePeriodT = cpuClockHz / SampleRate;

    private byte[] sourceMztImage = [];
    private byte[] waveform = [];
    private int tapeVersion = 1;
    private int recordingVersion = 1;
    private int position;
    private bool playing;
    private bool remote;
    private bool earSignal;
    private bool trigger;
    private double currentT;
    private double nextSampleT = -1;

    /// <summary>File path of the currently loaded tape image, if loaded from a file.</summary>
    public string? FilePath { get; private set; }

    /// <summary>True while the tape motor runs (drives 8255 port C bit 4).</summary>
    public bool IsRemote => remote;

    /// <summary>True while a tape image is loaded and playable.</summary>
    public bool IsPlaying => playing;

    /// <summary>Current playback position in waveform samples.</summary>
    public int TapePosition => position;

    // Recording decoder constants and state (PWM on 8255 PC1 -> .mzt).
    // WrBit writes '0' (~820 T high) and '1' (~1790 T high); midpoint ~1300 T.
    private const double OneBitThresholdT = 1300.0;
    private const int MinPreambleOnes = 15;

    private enum RecordPhase
    {
        SeekPreamble,
        WaitPreambleZero,
        WaitSyncOne,
        ReadBytes,
        SkipTrailingOnes,
    }

    private readonly MemoryStream recordedStream = new();
    private readonly List<byte> recordBuffer = [];
    private RecordPhase recordPhase = RecordPhase.SeekPreamble;
    private bool micSignal;
    private double micRiseT;
    private int preambleOnes;
    private int byteBitPhase; // 0 = hunt start bit '1', 1..8 = MSB..LSB
    private int currentByte;
    private int expectedBlockBytes;
    private bool skipCopy2;
    private byte[]? pendingHeader;

    /// <summary>Total waveform length in samples.</summary>
    public int TapeLength => waveform.Length;

    /// <summary>Playback PWM waveform samples (read-only span).</summary>
    public ReadOnlySpan<byte> WaveformSpan => waveform;

    /// <summary>True when at least one complete .mzt file has been recorded.</summary>
    public bool HasRecordedData => recordedStream.Length > 0;

    /// <summary>Total bytes of recorded .mzt image data available.</summary>
    public int RecordedBytesCount => (int)recordedStream.Length;

    /// <summary>Number of complete .mzt files recorded since the last clear.</summary>
    public int RecordedFileCount { get; private set; }

    /// <summary>Raised when the remote (motor) signal changes.</summary>
    public event Action<bool>? RemoteChanged;

    /// <summary>Raised when the EAR (read data) output changes.</summary>
    public event Action<bool>? EarChanged;

    /// <summary>
    /// Loads a .mzt tape image and builds the playback waveform. An already
    /// loaded tape is replaced; the playback position resets to the beginning.
    /// </summary>
    public void OpenTape(byte[] mztImage) => OpenTape(mztImage, filePath: null);

    /// <summary>
    /// Loads a .mzt tape image with an optional source file path and builds the playback waveform.
    /// </summary>
    public void OpenTape(byte[] mztImage, string? filePath)
    {
        sourceMztImage = mztImage.ToArray();
        FilePath = filePath;
        waveform = BuildWaveform(mztImage);
        position = 0;
        SetEarSignal(false);
        playing = waveform.Length > 0;
        tapeVersion++;
        UpdateEvent();
    }

    /// <summary>Loads a .mzt tape image file.</summary>
    public void OpenTape(string path) => OpenTape(File.ReadAllBytes(path), path);

    /// <summary>Removes the tape image.</summary>
    public void CloseTape()
    {
        sourceMztImage = [];
        FilePath = null;
        waveform = [];
        position = 0;
        playing = false;
        tapeVersion++;
        SetEarSignal(false);
        UpdateEvent();
    }

    /// <summary>
    /// Rewinds the tape to the beginning and stops playback while syncing the
    /// 8255 motor status line and preserving the current TRIG latch state.
    /// </summary>
    public void Rewind()
    {
        position = 0;
        playing = waveform.Length > 0;
        SetEarSignal(false);
        ResetRecorderDecoder();
        SetRemote(false);
    }

    /// <summary>
    /// Resets the interface: rewinds to the beginning and clears the motor,
    /// TRIG edge latch, and signal lines.
    /// </summary>
    public void Reset()
    {
        trigger = false;
        Rewind();
    }

    /// <summary>
    /// Resets the internal T-state clock to zero. Called on full machine reset
    /// when the CPU T-state counter restarts from 0 (distinct from tape rewind).
    /// </summary>
    public void ResetClock()
    {
        currentT = 0;
        nextSampleT = -1;
        micRiseT = 0;
        UpdateEvent();
    }

    /// <summary>Returns a copy of all complete .mzt files recorded from port C (MIC).</summary>
    public byte[] GetRecordedMztBytes() => recordedStream.ToArray();

    /// <summary>Discards any recorded .mzt files and resets the recording decoder.</summary>
    public void ClearRecording()
    {
        recordedStream.SetLength(0);
        RecordedFileCount = 0;
        pendingHeader = null;
        ResetRecorderDecoder();
        recordingVersion++;
    }

    /// <summary>
    /// Handles a write to 8255 port C: bit 1 carries the MIC (write data) pulse
    /// decoded into .mzt blocks when the motor runs, and bit 3 the TRIG signal
    /// whose low-to-high edge toggles the motor remote signal.
    /// </summary>
    public void WritePortC(byte value)
    {
        var signal = (value & 0x08) != 0;
        if (signal && !trigger)
        {
            // L->H: remote signal is switched
            SetRemote(!remote);
        }

        trigger = signal;

        var mic = (value & 0x02) != 0;
        if (mic != micSignal)
        {
            if (mic)
            {
                micRiseT = currentT;
            }
            else if (remote && currentT > micRiseT)
            {
                ProcessRecordedBit((currentT - micRiseT) >= OneBitThresholdT);
            }

            micSignal = mic;
        }
    }

    private void ResetRecorderDecoder()
    {
        micSignal = false;
        micRiseT = currentT;
        recordPhase = RecordPhase.SeekPreamble;
        preambleOnes = 0;
        byteBitPhase = 0;
        currentByte = 0;
        expectedBlockBytes = 0;
        skipCopy2 = false;
        recordBuffer.Clear();
        recordingVersion++;
    }

    private void ProcessRecordedBit(bool bit)
    {
        switch (recordPhase)
        {
            case RecordPhase.SeekPreamble:
                if (bit)
                {
                    preambleOnes++;
                }
                else if (preambleOnes >= MinPreambleOnes)
                {
                    recordPhase = RecordPhase.WaitPreambleZero;
                    preambleOnes = 0;
                }
                else
                {
                    preambleOnes = 0;
                }
                break;

            case RecordPhase.WaitPreambleZero:
                if (bit)
                {
                    // Final '1' marking end of '0' preamble gap
                    BeginBlockDecode(pendingHeader is null ? MztHeaderSize : Math.Max(1, pendingHeader[0x12] | (pendingHeader[0x13] << 8)));
                }
                break;

            case RecordPhase.SkipTrailingOnes:
                if (!bit)
                {
                    // Entered 256 '0' gap before header copy 2: decode copy 2 to advance cleanly
                    BeginBlockDecode(MztHeaderSize);
                    skipCopy2 = true;
                }
                break;

            case RecordPhase.ReadBytes:
                if (byteBitPhase == 0)
                {
                    if (bit)
                    {
                        byteBitPhase = 1;
                        currentByte = 0;
                    }
                    break;
                }

                currentByte = (currentByte << 1) | (bit ? 1 : 0);
                if (byteBitPhase < 8)
                {
                    byteBitPhase++;
                    break;
                }

                byteBitPhase = 0;
                recordBuffer.Add((byte)currentByte);
                recordingVersion++;
                if (recordBuffer.Count >= expectedBlockBytes + 2)
                {
                    CompleteRecordedBlock();
                }
                break;
        }
    }

    private void BeginBlockDecode(int payloadBytes)
    {
        expectedBlockBytes = payloadBytes;
        recordBuffer.Clear();
        byteBitPhase = 0;
        currentByte = 0;
        recordPhase = RecordPhase.ReadBytes;
        recordingVersion++;
    }

    private void CompleteRecordedBlock()
    {
        var payloadLen = expectedBlockBytes;
        var sum = 0;
        for (var i = 0; i < payloadLen; i++)
        {
            sum += int.PopCount(recordBuffer[i]);
        }

        var recordedSum = (recordBuffer[payloadLen] << 8) | recordBuffer[payloadLen + 1];
        var valid = sum == recordedSum;

        if (pendingHeader is null)
        {
            if (valid && payloadLen == MztHeaderSize && !skipCopy2)
            {
                pendingHeader = recordBuffer.GetRange(0, MztHeaderSize).ToArray();
            }

            if (!skipCopy2)
            {
                // Header copy 2 always follows after trailing '1' + 256 '0's; consume it
                // so data bytes in copy 2 never trigger a false preamble match.
                recordPhase = RecordPhase.SkipTrailingOnes;
                return;
            }

            // Copy 2 finished; if copy 1 was corrupt and copy 2 is valid, recover header
            if (pendingHeader is null && valid && payloadLen == MztHeaderSize)
            {
                pendingHeader = recordBuffer.GetRange(0, MztHeaderSize).ToArray();
            }

            skipCopy2 = false;
            recordPhase = RecordPhase.SeekPreamble;
            preambleOnes = 0;
            return;
        }

        if (skipCopy2)
        {
            // Recover fallback copy 2 header if copy 1 had bad checksum
            skipCopy2 = false;
            recordPhase = RecordPhase.SeekPreamble;
            preambleOnes = 0;
            return;
        }

        if (valid)
        {
            recordedStream.Write(pendingHeader, 0, MztHeaderSize);
            for (var i = 0; i < payloadLen; i++)
            {
                recordedStream.WriteByte(recordBuffer[i]);
            }

            RecordedFileCount++;
        }

        pendingHeader = null;
        recordPhase = RecordPhase.SeekPreamble;
        preambleOnes = 0;
        recordingVersion++;
    }

    /// <summary>Sets the motor remote signal (also used by the UI play/stop buttons).</summary>
    public void SetRemote(bool value)
    {
        remote = value;
        RemoteChanged?.Invoke(remote);
        UpdateEvent();
    }

    /// <summary>Processes waveform samples scheduled before the given T state.</summary>
    public void AdvanceTo(double tState)
    {
        if (tState <= currentT)
        {
            return;
        }

        while (nextSampleT >= 0 && nextSampleT <= tState)
        {
            currentT = nextSampleT;
            var signal = (waveform[position] & 0x80) != 0;
            position++;
            SetEarSignal(signal);

            if (position >= waveform.Length)
            {
                playing = false;
                SetEarSignal(false);
                SetRemote(false); // end of tape
                break;
            }

            nextSampleT = currentT + samplePeriodT;
        }

        currentT = tState;
    }

    private void SetEarSignal(bool signal)
    {
        if (signal != earSignal)
        {
            earSignal = signal;
            EarChanged?.Invoke(earSignal);
        }
    }

    private void UpdateEvent()
    {
        if (remote && playing && position < waveform.Length)
        {
            if (nextSampleT < 0)
            {
                nextSampleT = currentT + samplePeriodT;
            }
        }
        else
        {
            nextSampleT = -1;
        }
    }

    /// <summary>
    /// Builds the PWM waveform of a .mzt image (128 byte headers concatenated
    /// with bodies). Per file: low 1 s, leader ('0' bits), 40 '1' + 40 '0' +
    /// 1 '1' preamble, the 128 byte header block twice (separated by '0' bits
    /// and a '1'), low 1 s, leader, 20 '1' + 20 '0' + 1 '1' preamble and the
    /// data block. Each block ends with the 16 bit count of '1' data bits
    /// (high byte first).
    /// </summary>
    public static byte[] BuildWaveform(ReadOnlySpan<byte> mztImage)
    {
        using var buffer = new MemoryStream(1 << 20);

        void PutSignal(bool high, int length)
        {
            for (var i = 0; i < length; i++)
            {
                buffer.WriteByte((byte)(high ? 0xFF : 0x00));
            }
        }

        void PutBit(bool bit)
        {
            if (bit)
            {
                PutSignal(true, OneHighSamples);
                PutSignal(false, OneLowSamples);
            }
            else
            {
                PutSignal(true, ZeroHighSamples);
                PutSignal(false, ZeroLowSamples);
            }
        }

        void PutBits(bool bit, int count)
        {
            for (var i = 0; i < count; i++)
            {
                PutBit(bit);
            }
        }

        void PutByte(int value)
        {
            PutBit(true); // start bit
            for (var i = 0; i < 8; i++)
            {
                PutBit((value & (0x80 >> i)) != 0);
            }
        }

        void PutBlock(ReadOnlySpan<byte> data)
        {
            var oneBitCount = 0;
            foreach (var value in data)
            {
                PutByte(value);
                oneBitCount += int.PopCount(value);
            }

            PutByte(oneBitCount >> 8); // checksum high byte
            PutByte(oneBitCount & 0xFF); // checksum low byte
        }

        var position = 0;
        var remaining = mztImage.Length;
        while (remaining > MztHeaderSize)
        {
            var header = mztImage.Slice(position, MztHeaderSize);
            position += MztHeaderSize;
            remaining -= MztHeaderSize;

            var size = header[0x12] | (header[0x13] << 8);
            var body = mztImage.Slice(position, Math.Min(size, Math.Max(0, remaining)));
            position += size;
            remaining -= size;

            // header part
            PutSignal(false, SampleRate); // low 1 s
            PutBits(false, 10000); // leader
            PutBits(true, 40);
            PutBits(false, 40);
            PutBit(true);
            PutBlock(header);
            PutBit(true);
            PutBits(false, 256);
            PutBlock(header); // the header block is recorded twice
            PutBit(true);

            // data part
            PutSignal(false, SampleRate); // low 1 s
            PutBits(false, 10000); // leader
            PutBits(true, 20);
            PutBits(false, 20);
            PutBit(true);
            PutBlock(body);
            PutBit(true);
        }

        return buffer.ToArray();
    }

    internal State.TapeMediaSnapshot CaptureMediaSnapshot(State.TapeMediaSnapshot? previous)
    {
        if (previous is not null &&
            previous.TapeVersion == tapeVersion &&
            previous.RecordingVersion == recordingVersion)
        {
            return previous;
        }

        return new State.TapeMediaSnapshot(
            tapeVersion,
            recordingVersion,
            FilePath,
            sourceMztImage,
            waveform,
            recordedStream.ToArray(),
            recordBuffer.ToArray(),
            pendingHeader?.ToArray());
    }

    internal void RestoreMediaSnapshot(State.TapeMediaSnapshot snapshot)
    {
        if (snapshot.TapeVersion != tapeVersion || snapshot.TapeVersion < 0)
        {
            FilePath = snapshot.FilePath;
            sourceMztImage = snapshot.MztImage.Length > 0 ? snapshot.MztImage.ToArray() : [];
            waveform = snapshot.Waveform.Length > 0 ? snapshot.Waveform : [];
            tapeVersion++;
        }

        if (snapshot.RecordingVersion != recordingVersion || snapshot.RecordingVersion < 0)
        {
            recordedStream.SetLength(0);
            if (snapshot.RecordedBytes.Length > 0)
            {
                recordedStream.Write(snapshot.RecordedBytes, 0, snapshot.RecordedBytes.Length);
            }

            recordBuffer.Clear();
            if (snapshot.RecordBuffer.Length > 0)
            {
                recordBuffer.AddRange(snapshot.RecordBuffer);
            }

            pendingHeader = snapshot.PendingHeader?.ToArray();
            recordingVersion++;
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(position);
        writer.Write(playing);
        writer.Write(remote);
        writer.Write(earSignal);
        writer.Write(trigger);
        writer.Write(currentT);
        writer.Write(nextSampleT);
        writer.Write((int)recordPhase);
        writer.Write(micSignal);
        writer.Write(micRiseT);
        writer.Write(preambleOnes);
        writer.Write(byteBitPhase);
        writer.Write(currentByte);
        writer.Write(expectedBlockBytes);
        writer.Write(skipCopy2);
        writer.Write(RecordedFileCount);
    }

    internal void LoadState(BinaryReader reader)
    {
        position = reader.ReadInt32();
        playing = reader.ReadBoolean();
        remote = reader.ReadBoolean();
        earSignal = reader.ReadBoolean();
        trigger = reader.ReadBoolean();
        currentT = reader.ReadDouble();
        nextSampleT = reader.ReadDouble();
        recordPhase = (RecordPhase)reader.ReadInt32();
        micSignal = reader.ReadBoolean();
        micRiseT = reader.ReadDouble();
        preambleOnes = reader.ReadInt32();
        byteBitPhase = reader.ReadInt32();
        currentByte = reader.ReadInt32();
        expectedBlockBytes = reader.ReadInt32();
        skipCopy2 = reader.ReadBoolean();
        RecordedFileCount = reader.ReadInt32();
    }
}
