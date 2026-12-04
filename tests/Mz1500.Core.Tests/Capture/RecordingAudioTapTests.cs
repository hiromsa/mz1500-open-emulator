using Mz1500.Core.Capture;

namespace Mz1500.Core.Tests;

/// <summary>Tests for the sound ring buffer of the video recording.</summary>
public class RecordingAudioTapTests
{
    [Fact]
    public void WriteThenDrain_ReturnsTheSameSamples()
    {
        var tap = new RecordingAudioTap();
        var samples = new float[] { 0.1f, -0.2f, 0.3f, -0.4f, 0.5f, -0.6f };
        tap.Write(samples);

        var destination = new float[16];
        var drained = tap.Drain(destination);

        Assert.Equal(samples.Length, drained);
        Assert.Equal(samples, destination[..drained]);
    }

    [Fact]
    public void Drain_InSeveralSteps_SplitsTheStoredSamples()
    {
        var tap = new RecordingAudioTap();
        var samples = new float[] { 1f, 2f, 3f, 4f, 5f, 6f };
        tap.Write(samples);

        var first = new float[2];
        Assert.Equal(2, tap.Drain(first));
        Assert.Equal([1f, 2f], first);

        var rest = new float[8];
        Assert.Equal(4, tap.Drain(rest));
        Assert.Equal([3f, 4f, 5f, 6f], rest[..4]);

        Assert.Equal(0, tap.Drain(rest)); // empty again
    }

    [Fact]
    public void RepeatedWriteAndDrain_WrapsAroundTheRing()
    {
        var tap = new RecordingAudioTap(capacityFloats: 6);
        var expected = new List<float>();
        for (var round = 0; round < 10; round++)
        {
            var chunk = new float[] { round, round + 0.5f };
            tap.Write(chunk);
            expected.AddRange(chunk);

            var drained = new float[16];
            var count = tap.Drain(drained);
            Assert.Equal(expected.Count, count);
            Assert.Equal(expected, drained[..count]);
            expected.Clear();
        }
    }

    [Fact]
    public void Overflow_DropsTheOldestSamples()
    {
        var tap = new RecordingAudioTap(capacityFloats: 8);
        tap.Write([1f, 2f, 3f, 4f, 5f, 6f]);           // fills the ring
        tap.Write([7f, 8f, 9f, 10f, 11f, 12f, 13f, 14f]); // overflows by 6

        Assert.True(tap.DroppedFloats >= 6);

        var drained = new float[8];
        Assert.Equal(8, tap.Drain(drained));
        Assert.Equal([7f, 8f, 9f, 10f, 11f, 12f, 13f, 14f], drained); // newest samples kept
    }

    [Fact]
    public void Close_StopsWritingAndTheSenderDrainsTheRest()
    {
        var tap = new RecordingAudioTap();
        tap.Write([1f, 2f, 3f]);
        tap.Close();
        tap.Write([9f, 9f]); // ignored after close

        var drained = new float[8];
        Assert.Equal(3, tap.Drain(drained));
        Assert.Equal([1f, 2f, 3f], drained[..3]);
        Assert.Equal(0, tap.Drain(drained));
        Assert.True(tap.IsClosed);
    }

    [Fact]
    public void Write_LargerThanCapacity_KeepsOnlyTheNewestSamples()
    {
        var tap = new RecordingAudioTap(capacityFloats: 4);
        tap.Write([1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f]);

        var drained = new float[4];
        Assert.Equal(4, tap.Drain(drained));
        Assert.Equal([5f, 6f, 7f, 8f], drained);
    }
}
