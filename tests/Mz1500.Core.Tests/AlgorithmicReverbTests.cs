using Mz1500.Core.Sound.Reverb;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the algorithmic reverb: dry/wet mixing, the pre-delay, the decay
/// behaviour and the stability of the comb / all-pass network.
/// </summary>
public class AlgorithmicReverbTests
{
    private const int SampleRate = 48000;

    private static AlgorithmicReverb CreateReverb()
    {
        var reverb = new AlgorithmicReverb();
        reverb.Initialize(SampleRate);
        return reverb;
    }

    [Fact]
    public void Reverb_IsDisabledByDefault() => Assert.False(CreateReverb().Enabled);

    [Fact]
    public void DryOnly_PassesTheInputThrough()
    {
        var reverb = CreateReverb();
        reverb.Enabled = true;
        reverb.Dry = 1f;
        reverb.Wet = 0f;

        var buffer = CreateTone(1000);
        var input = (float[])buffer.Clone();
        reverb.Process(buffer, buffer.Length / 2);

        Assert.Equal(input, buffer);
    }

    [Fact]
    public void WetOnly_DelaysTheTailBeyondThePreDelay()
    {
        var reverb = CreateReverb();
        reverb.Enabled = true;
        reverb.Dry = 0f;
        reverb.Wet = 1f;
        reverb.PreDelayMs = 30f;

        // A single impulse at the very beginning of one rendered second.
        var buffer = new float[2 * SampleRate];
        buffer[0] = 1f;
        reverb.Process(buffer, SampleRate);

        // Within the pre-delay (with a small safety margin) nothing comes back.
        var preDelaySamples = (int)(SampleRate * 0.029);
        for (var i = 0; i < preDelaySamples; i++)
        {
            Assert.Equal(0f, buffer[2 * i]);
            Assert.Equal(0f, buffer[2 * i + 1]);
        }

        // Later the tail is clearly audible.
        var tailPeak = 0f;
        for (var i = 3400; i < SampleRate; i++)
        {
            tailPeak = Math.Max(tailPeak, Math.Abs(buffer[2 * i]));
        }

        Assert.True(tailPeak > 0.01f, $"no reverb tail: {tailPeak}");
    }

    [Fact]
    public void ImpulseResponse_DecaysToSilence()
    {
        var reverb = CreateReverb();
        reverb.Enabled = true;
        reverb.Dry = 0f;
        reverb.Wet = 1f;

        var buffer = new float[2 * SampleRate * 2]; // two seconds
        buffer[0] = 1f;
        reverb.Process(buffer, SampleRate * 2);

        var early = Energy(buffer, (int)(0.3 * SampleRate), (int)(0.6 * SampleRate));
        var late = Energy(buffer, (int)(1.2 * SampleRate), (int)(1.8 * SampleRate));
        Assert.True(early > 0f, "no early tail");
        Assert.True(late < early * 0.2f, $"the tail does not decay: early {early} late {late}");
    }

    [Fact]
    public void Process_StaysFiniteWithALoudInput()
    {
        var reverb = CreateReverb();
        reverb.Enabled = true;
        reverb.Wet = 1f;
        reverb.RoomSize = 1f; // maximum feedback
        reverb.Damping = 0f; // no absorption: the worst case for ringing

        var buffer = CreateTone(2000);
        reverb.Process(buffer, buffer.Length / 2);

        Assert.All(buffer, sample => Assert.True(
            float.IsFinite(sample) && Math.Abs(sample) < 8f,
            $"unstable output: {sample}"));
    }

    [Fact]
    public void StereoChannels_GetDifferentTails()
    {
        var reverb = CreateReverb();
        reverb.Enabled = true;
        reverb.Dry = 0f;
        reverb.Wet = 1f;

        var buffer = new float[2 * SampleRate];
        buffer[0] = 1f; // a mono impulse
        reverb.Process(buffer, SampleRate);

        var differ = false;
        for (var i = 2000; i < SampleRate; i++)
        {
            if (Math.Abs(buffer[2 * i] - buffer[2 * i + 1]) > 1e-4f)
            {
                differ = true;
                break;
            }
        }

        Assert.True(differ, "the left and right tails are identical");
    }

    [Fact]
    public void RoomSize_IncreasesTheTailLength()
    {
        const float windowStart = 1.0f;
        const float windowEnd = 1.5f;

        var smallRoom = RenderImpulse(roomSize: 0.2f, windowStart, windowEnd);
        var largeRoom = RenderImpulse(roomSize: 0.95f, windowStart, windowEnd);
        Assert.True(largeRoom > smallRoom * 2f,
            $"room size does not lengthen the tail: small {smallRoom} large {largeRoom}");
    }

    [Fact]
    public void Reset_ClearsTheTail()
    {
        var reverb = CreateReverb();
        reverb.Enabled = true;
        reverb.Dry = 0f;
        reverb.Wet = 1f;

        var buffer = new float[2 * SampleRate];
        buffer[0] = 1f;
        reverb.Process(buffer, SampleRate);
        Assert.Contains(buffer[2000..], sample => sample != 0f);

        reverb.Reset();
        Array.Clear(buffer);
        reverb.Process(buffer, SampleRate);
        Assert.All(buffer, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void WetAndDry_AreClampedToTheValidRange()
    {
        var reverb = CreateReverb();
        reverb.Wet = 5f;
        reverb.Dry = -3f;
        reverb.RoomSize = 12f;
        reverb.Damping = -1f;
        reverb.PreDelayMs = 1000f;
        Assert.Equal(1f, reverb.Wet);
        Assert.Equal(0f, reverb.Dry);
        Assert.Equal(1f, reverb.RoomSize);
        Assert.Equal(0f, reverb.Damping);
        Assert.InRange(reverb.PreDelayMs, 0f, 100f);
    }

    private static float[] CreateTone(int hertz)
    {
        var buffer = new float[2 * SampleRate]; // one second
        for (var i = 0; i < SampleRate; i++)
        {
            var value = MathF.Sin(2 * MathF.PI * hertz * i / SampleRate) * 0.9f;
            buffer[2 * i] = value;
            buffer[2 * i + 1] = value;
        }

        return buffer;
    }

    private static float Energy(float[] buffer, int fromSample, int toSample)
    {
        var sum = 0f;
        for (var i = fromSample; i < toSample; i++)
        {
            sum += buffer[2 * i] * buffer[2 * i] + buffer[2 * i + 1] * buffer[2 * i + 1];
        }

        return sum;
    }

    private static float RenderImpulse(float roomSize, float windowStartSeconds, float windowEndSeconds)
    {
        var reverb = CreateReverb();
        reverb.Enabled = true;
        reverb.Dry = 0f;
        reverb.Wet = 1f;
        reverb.RoomSize = roomSize;

        var buffer = new float[2 * SampleRate * 2]; // two seconds
        buffer[0] = 1f;
        reverb.Process(buffer, SampleRate * 2);
        return Energy(buffer, (int)(windowStartSeconds * SampleRate), (int)(windowEndSeconds * SampleRate));
    }
}
