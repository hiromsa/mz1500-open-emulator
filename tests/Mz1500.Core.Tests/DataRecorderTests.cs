using System.Text;
using Mz1500.Core.Machine;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the data recorder: the MZT to PWM waveform conversion (verified
/// by decoding the waveform back), the motor remote logic and the machine
/// wiring through 8255 port C.
/// </summary>
public class DataRecorderTests
{
    private const double SampleT = HardwareConstants.CpuClockHz / DataRecorder.SampleRate;

    private readonly DataRecorder recorder = new(HardwareConstants.CpuClockHz);

    private static byte[] BuildMzt(params (byte Attribute, string Name, ushort LoadAddress, ushort ExecAddress, byte[] Body)[] files)
    {
        using var stream = new MemoryStream();
        foreach (var file in files)
        {
            var header = new byte[128];
            header[0] = file.Attribute;
            var name = Encoding.ASCII.GetBytes(file.Name);
            Array.Copy(name, 0, header, 1, name.Length);
            header[0x12] = (byte)file.Body.Length;
            header[0x13] = (byte)(file.Body.Length >> 8);
            header[0x14] = (byte)file.LoadAddress;
            header[0x15] = (byte)(file.LoadAddress >> 8);
            header[0x16] = (byte)file.ExecAddress;
            header[0x17] = (byte)(file.ExecAddress >> 8);
            stream.Write(header, 0, header.Length);
            stream.Write(file.Body, 0, file.Body.Length);
        }

        return stream.ToArray();
    }

    private static (List<int> Bytes, int Checksum) DecodeDataBlock(byte[] waveform, int bodyLength)
    {
        var bits = DecodeBits(waveform);

        // Skip header part: 10000 '0' leader + 40 '1' + 40 '0' + 1 '1' +
        // 130 header bytes + 1 '1' + 256 '0' + 130 header bytes + 1 '1'
        var bit = 0;
        while (bit < bits.Count && bits[bit] == 0)
        {
            bit++;
        }

        bit += 81 + 130 * 9 + 1 + 256 + 130 * 9 + 1;

        // Skip data part leader ('0' bits) and preamble: 20 '1' + 20 '0' + 1 '1'
        while (bit < bits.Count && bits[bit] == 0)
        {
            bit++;
        }

        bit += 41;
        var (block, _) = DecodeBytes(bits, bit, bodyLength + 2);
        var checksum = (block[bodyLength] << 8) | block[bodyLength + 1];
        return (block.Take(bodyLength).ToList(), checksum);
    }

    /// <summary>Converts the waveform into a bit list (1 = high run of 24 samples, 0 = 11).</summary>
    private static List<int> DecodeBits(byte[] waveform)
    {
        var bits = new List<int>(1 << 20);
        var index = 0;
        while (index < waveform.Length)
        {
            if ((waveform[index] & 0x80) == 0)
            {
                index++;
                continue;
            }

            var run = 0;
            while (index < waveform.Length && (waveform[index] & 0x80) != 0)
            {
                run++;
                index++;
            }

            bits.Add(run >= 18 ? 1 : 0);
        }

        return bits;
    }

    /// <summary>Decodes a byte sequence starting at the given bit index (start bit + 8 data bits).</summary>
    private static (List<int> Bytes, int NextBit) DecodeBytes(List<int> bits, int startBit, int count)
    {
        var bytes = new List<int>(count);
        var bit = startBit;
        for (var i = 0; i < count; i++)
        {
            if (bits[bit] != 1)
            {
                throw new InvalidOperationException($"missing start bit at {bit}");
            }

            var value = 0;
            for (var b = 0; b < 8; b++)
            {
                value = (value << 1) | bits[bit + 1 + b];
            }

            bytes.Add(value);
            bit += 9;
        }

        return (bytes, bit);
    }

    [Fact]
    public void BuildWaveform_DecodesBackToTheHeaderBlock()
    {
        var mzt = BuildMzt((0x01, "TEST", 0x1200, 0x1500, [0xDE, 0xAD, 0xBE, 0xEF]));
        var waveform = DataRecorder.BuildWaveform(mzt);

        var bits = DecodeBits(waveform);

        // skip the leader ('0' bits) and the preamble: 40 '1' + 40 '0' + 1 '1'
        var bit = 0;
        while (bit < bits.Count && bits[bit] == 0)
        {
            bit++;
        }

        Assert.Equal(Enumerable.Repeat(1, 40), bits.GetRange(bit, 40));
        Assert.Equal(Enumerable.Repeat(0, 40), bits.GetRange(bit + 40, 40));
        Assert.Equal(1, bits[bit + 80]);
        bit += 81;

        // the header block: 128 bytes + 2 checksum bytes
        var (block, _) = DecodeBytes(bits, bit, 130);
        for (var i = 0; i < 128; i++)
        {
            Assert.Equal(mzt[i], block[i]);
        }

        // checksum = number of '1' data bits of the 128 header bytes
        var ones = 0;
        for (var i = 0; i < 128; i++)
        {
            ones += int.PopCount(mzt[i]);
        }

        Assert.Equal(ones >> 8, block[128]);
        Assert.Equal(ones & 0xFF, block[129]);

        // followed by the separator, 256 '0' bits and the header recorded again
        Assert.Equal(1, bits[bit + 130 * 9]);
        var secondStart = bit + 130 * 9 + 1 + 256;
        Assert.Equal(1, bits[secondStart]);
        var (second, _) = DecodeBytes(bits, secondStart, 2);
        Assert.Equal(block[0], second[0]);
    }

    [Fact]
    public void BuildWaveform_UsesTheX1BitTiming()
    {
        var mzt = BuildMzt((0x01, "T", 0x1200, 0x1500, [1]));
        var waveform = DataRecorder.BuildWaveform(mzt);

        // run length encode the first part of the leader and the preamble
        var runs = new List<(bool High, int Length)>();
        var index = 0;
        while (index < waveform.Length && runs.Count < 1 + 2 * 10000 + 80)
        {
            var high = (waveform[index] & 0x80) != 0;
            var run = 0;
            while (index < waveform.Length && ((waveform[index] & 0x80) != 0) == high)
            {
                run++;
                index++;
            }

            runs.Add((high, run));
        }

        // 1 s of silence then the leader: '0' bits are H11/L15
        Assert.Equal((false, DataRecorder.SampleRate), runs[0]);
        for (var i = 1; i < 41; i++)
        {
            Assert.Equal(i % 2 == 1 ? (true, 11) : (false, 15), runs[i]);
        }

        // after 10000 '0' leader bits (2 runs each) the 40 '1' bits: H24/L29
        var oneBits = runs.Skip(1 + 2 * 10000).Take(80).ToList();
        for (var i = 0; i < 40; i++)
        {
            Assert.Equal(i % 2 == 0 ? (true, 24) : (false, 29), oneBits[i]);
        }
    }

    [Fact]
    public void TrigEdge_TogglesTheRemoteSignal()
    {
        var remoteStates = new List<bool>();
        recorder.RemoteChanged += remoteStates.Add;

        Assert.False(recorder.IsRemote);

        recorder.WritePortC(0x08); // TRIG L->H: motor on
        Assert.True(recorder.IsRemote);
        recorder.WritePortC(0x08); // stays high: no change
        Assert.True(recorder.IsRemote);
        recorder.WritePortC(0x00); // H->L
        recorder.WritePortC(0x08); // L->H again: motor off
        Assert.False(recorder.IsRemote);

        Assert.Equal([true, false], remoteStates);
    }

    [Fact]
    public void AdvanceTo_PlaysSamplesAtTheConfiguredRate()
    {
        var earEvents = new List<bool>();
        recorder.EarChanged += earEvents.Add;

        recorder.OpenTape(BuildMzt((0x01, "T", 0x1200, 0x1500, [1, 2, 3])));
        recorder.SetRemote(true);

        // 200 samples: still inside the 1 second silence (the accumulated
        // sample timestamps carry a tiny floating point error, so advance
        // half a sample past the exact multiple)
        recorder.AdvanceTo(200 * SampleT + SampleT / 2);
        Assert.Equal(200, recorder.TapePosition);
        Assert.Empty(earEvents);

        // into the leader: the EAR line follows the '0' bit pulses (H11/L15)
        var leaderStart = DataRecorder.SampleRate;
        recorder.AdvanceTo((leaderStart + 50) * SampleT + SampleT / 2);
        Assert.Equal(leaderStart + 50, recorder.TapePosition);
        Assert.NotEmpty(earEvents);

        // without the remote the playback pauses
        recorder.SetRemote(false);
        var paused = recorder.TapePosition;
        recorder.AdvanceTo((leaderStart + 500) * SampleT);
        Assert.Equal(paused, recorder.TapePosition);
    }

    [Fact]
    public void EndOfTape_TurnsTheRemoteAndPlayingOff_AndResetRestoresPlayable()
    {
        recorder.OpenTape(BuildMzt((0x01, "T", 0x1200, 0x1500, [1, 2, 3])));
        recorder.SetRemote(true);
        Assert.True(recorder.IsRemote);
        Assert.True(recorder.IsPlaying);

        recorder.AdvanceTo(double.MaxValue);

        Assert.Equal(recorder.TapeLength, recorder.TapePosition);
        Assert.False(recorder.IsRemote);
        Assert.False(recorder.IsPlaying);

        // Even if PC3 toggles remote later at end of tape, IsPlaying remains false until Reset/Rewind.
        recorder.WritePortC(0x08);
        Assert.False(recorder.IsPlaying);

        recorder.Reset();
        Assert.True(recorder.IsPlaying);
        Assert.Equal(0, recorder.TapePosition);
    }

    [Fact]
    public void MachineWiring_PortCReflectsRemoteAndEar()
    {
        var machine = new Mz1500Machine();
        machine.DataRecorder.OpenTape(BuildMzt((0x01, "T", 0x1200, 0x1500, [1])));
        machine.Reset();

        // no motor: PC4 low, EAR line low
        Assert.Equal(0x00, machine.Ppi.Read(0xE002) & 0x30);

        // TRIG edge through the real 8255 port C write starts the motor
        machine.Ppi.Write(0xE002, 0x08);
        Assert.Equal(0x10, machine.Ppi.Read(0xE002) & 0x10);

        // inside the leader's first high pulse the EAR line reads high
        machine.DataRecorder.AdvanceTo((DataRecorder.SampleRate + 2) * SampleT);
        Assert.Equal(0x20, machine.Ppi.Read(0xE002) & 0x20);

        // and low again inside the low part of the same '0' bit (H11/L15)
        machine.DataRecorder.AdvanceTo((DataRecorder.SampleRate + 11 + 2) * SampleT);
        Assert.Equal(0x00, machine.Ppi.Read(0xE002) & 0x20);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(200)]
    [InlineData(929)]
    public void BuildWaveform_PreservesDataBlockChecksumWhenHighByteHasOneBits(int bodyLength)
    {
        var body = new byte[bodyLength];
        for (var i = 0; i < body.Length; i++)
        {
            body[i] = (byte)((i * 37 + 13) & 0xFF);
        }

        var mzt = BuildMzt((0x01, "TEST\r", 0x1200, 0x1200, body));
        var waveform = DataRecorder.BuildWaveform(mzt);

        var (decodedBody, decodedChecksum) = DecodeDataBlock(waveform, bodyLength);
        var expectedChecksum = body.Sum(b => int.PopCount(b));

        Assert.Equal(body.Select(b => (int)b), decodedBody);
        Assert.Equal(expectedChecksum, decodedChecksum);
    }

    [Fact]
    public void ResetClock_RestartsTimelineAfterAdvance()
    {
        recorder.OpenTape(BuildMzt((0x01, "T\r", 0x1200, 0x1200, [1])));
        recorder.SetRemote(true);
        recorder.AdvanceTo((DataRecorder.SampleRate + 10) * SampleT);
        Assert.True(recorder.TapePosition > DataRecorder.SampleRate);

        recorder.Reset();
        recorder.ResetClock();
        recorder.SetRemote(true);
        recorder.AdvanceTo(SampleT + 1);

        Assert.Equal(1, recorder.TapePosition);
    }

    [Fact]
    public void OpenAndCloseTape_ClearHighEarSignal()
    {
        var earEvents = new List<bool>();
        recorder.EarChanged += earEvents.Add;

        recorder.OpenTape(BuildMzt((0x01, "T\r", 0x1200, 0x1200, [1])));
        recorder.SetRemote(true);
        recorder.AdvanceTo((DataRecorder.SampleRate + 2) * SampleT);
        Assert.Equal([true], earEvents);

        recorder.CloseTape();
        Assert.Equal([true, false], earEvents);
    }

    [Fact]
    public void WritePortC_RecordsPwmWaveIntoExactMztImage()
    {
        var body1 = Enumerable.Range(0, 200).Select(i => (byte)(i * 7 + 3)).ToArray();
        var body2 = new byte[] { 0x3E, 0x01, 0xC9 };
        var mzt = BuildMzt(
            (0x01, "REC1\r", 0x1200, 0x1200, body1),
            (0x01, "REC2\r", 0x2000, 0x2000, body2));
        var wf = DataRecorder.BuildWaveform(mzt);

        recorder.SetRemote(true);
        var prevEar = false;
        for (var i = 0; i < wf.Length; i++)
        {
            var ear = (wf[i] & 0x80) != 0;
            if (ear != prevEar)
            {
                recorder.AdvanceTo((i + 1) * SampleT);
                recorder.WritePortC(ear ? (byte)0x02 : (byte)0x00);
                prevEar = ear;
            }
        }

        Assert.True(recorder.HasRecordedData);
        Assert.Equal(2, recorder.RecordedFileCount);
        Assert.Equal(mzt, recorder.GetRecordedMztBytes());
    }
}

