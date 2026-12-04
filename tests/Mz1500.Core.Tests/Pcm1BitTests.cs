using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the 1-bit PCM (BEEP) source: duty cycle integration and fade out.
/// </summary>
public class Pcm1BitTests
{
    private const double ClockHz = HardwareConstants.CpuClockHz;
    private const int SampleRate = 48000;

    private readonly Pcm1Bit beep = new(
        ClockHz,
        peakAmplitude: 8000,
        staticThresholdTStates: 2 * HardwareConstants.TStatesPerFrame);

    public Pcm1BitTests()
    {
        beep.Reset();
        beep.Initialize(SampleRate);
    }

    [Fact]
    public void ConstantHighSignal_ProducesPositivePeak()
    {
        beep.SetSignal(true, 0);
        var buffer = new int[20];
        beep.Mix(buffer, 10);
        // The speaker low pass needs a couple of samples to rise, the steady
        // level must reach the positive peak.
        Assert.True(buffer.Max() > 7000, $"peak {buffer.Max()}");
    }

    [Fact]
    public void ConstantLowSignal_ProducesNegativePeak()
    {
        // A single transition from low... signal starts low without any change,
        // so the output stays faded out until the signal changes.
        beep.SetSignal(true, 0);
        beep.SetSignal(false, 0.5);
        var buffer = new int[20];
        beep.Mix(buffer, 10);
        Assert.True(buffer.Min() < -7000, $"peak {buffer.Min()}");
    }

    [Fact]
    public void WindowWithHalfHighDuty_ProducesNearZeroSample()
    {
        var tStatesPerSample = ClockHz / SampleRate;
        beep.SetSignal(true, 0);
        beep.SetSignal(false, tStatesPerSample / 2); // high for half a sample window

        var buffer = new int[2];
        beep.Mix(buffer, 1);
        Assert.True(Math.Abs(buffer[0]) < 8000, $"sample {buffer[0]}");
    }

    [Fact]
    public void StaticSignal_FadesOutAfterTwoFrames()
    {
        beep.SetSignal(true, 0);

        // Render more than the static threshold (2 frames worth of samples).
        var thresholdSamples = (int)(2 * HardwareConstants.TStatesPerFrame / tStatesPerSample) + 100;
        var buffer = new int[thresholdSamples * 2];
        beep.Mix(buffer, thresholdSamples);

        // Early samples reach the peak once the speaker low pass has risen,
        // the tail fades toward zero.
        var peak = buffer.Max(Math.Abs);
        var tail = Math.Max(Math.Abs(buffer[^2]), Math.Abs(buffer[^1]));
        Assert.InRange(peak, 7000, 8000);
        Assert.True(tail < peak, $"tail {tail} should fade below peak {peak}");
    }

    [Fact]
    public void Reset_RestoresSilence()
    {
        beep.SetSignal(true, 0);
        var buffer = new int[20];
        beep.Mix(buffer, 10);
        Assert.True(beep.SignalChanges > 0);

        beep.Reset();
        Assert.False(beep.Signal);
        Assert.Equal(0, beep.SignalChanges);

        var silent = new int[20];
        beep.Mix(silent, 10);
        Assert.All(silent, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void ConstantHighSignal_DecaysToSilenceThroughDcBlock()
    {
        // The speaker amplifier is AC coupled: a frozen (DC) input must not
        // keep the output at the peak level.
        beep.SetSignal(true, 0);

        var samples = 100 * SampleRate / 1000; // 100 ms (several filter time constants)
        var buffer = new int[samples * 2];
        beep.Mix(buffer, samples);

        var tail = Math.Max(Math.Abs(buffer[^2]), Math.Abs(buffer[^1]));
        Assert.True(tail < 800, $"DC tail {tail} should decay below 10% of the peak");
    }

    [Fact]
    public void SquareTone_KeepsFullAmplitudeThroughDcBlock()
    {
        // A 1 kHz square wave (audible tone) must pass the DC blocker untouched.
        var samples = 50 * SampleRate / 1000; // 50 ms
        var (timeline, _) = RenderTimeline(samples, BuildSquareEdges(0, 0.05, 1000.0));

        var peak = timeline.Max(Math.Abs);
        Assert.True(peak > 7000, $"tone peak {peak} should keep the audible amplitude");
    }

    [Fact]
    public void SquareTone_KeepsFlatPlateausWithoutRipple()
    {
        // Regression for the gritty BEEP tone: a DC blocker cut off near the
        // tone period modulates the flat parts of the square wave (a ripple of
        // about 2*pi*fc/fs*peak per sample, 105 at 100 Hz). With the default
        // 10 Hz cut off the plateaus must stay flat.
        var (timeline, edgeSamples) = RenderTimeline((int)(0.1 * SampleRate), BuildSquareEdges(0, 0.10, 1000.0));

        var sum = 0.0;
        var count = 0;
        var settle = new bool[timeline.Length];
        foreach (var e in edgeSamples)
        {
            for (var d = -18; d <= 18; d++)
            {
                var idx = e + d;
                if (idx >= 0 && idx < settle.Length)
                {
                    settle[idx] = true;
                }
            }
        }

        for (var i = 1; i < timeline.Length - 1; i++)
        {
            // Skip the samples the speaker low pass needs to settle an edge
            // (its exponential tail rings for over ten samples).
            if (settle[i] || settle[i - 1])
            {
                continue;
            }

            sum += Math.Abs(timeline[i] - timeline[i - 1]);
            count++;
        }

        var meanRipple = sum / Math.Max(count, 1);
        Assert.True(meanRipple < 25, $"plateau ripple {meanRipple:F1} should stay imperceptible");
    }

    [Fact]
    public void ToneThenFreeze_DcTailIsBlocked()
    {
        // Regression for the BEEP click: after a tone stops the speaker input
        // freezes (8253 gate off / PC0 mask), which used to come out as a full
        // scale DC step with a ~200 ms tail. The DC blocker must remove it.
        var total = (int)(0.16 * SampleRate); // 100 ms tone + 60 ms of frozen signal
        var (timeline, _) = RenderTimeline(total, BuildSquareEdges(0, 0.10, 1000.0));

        var window = SampleRate / 100; // mean over the last 10 ms
        var mean = timeline[^window..].Average();
        Assert.True(Math.Abs(mean) < 400, $"DC tail {mean:F0} should be blocked");
    }

    /// <summary>Edges of a square wave that starts high after one half period.</summary>
    private static List<(double t, bool level)> BuildSquareEdges(double startSec, double durationSec, double frequencyHz)
    {
        var halfPeriod = ClockHz / 2 / frequencyHz;
        var t = startSec * ClockHz + halfPeriod;
        var level = true;
        var end = (startSec + durationSec) * ClockHz;
        var edges = new List<(double, bool)>();
        while (t <= end)
        {
            edges.Add((t, level));
            level = !level;
            t += halfPeriod;
        }

        return edges;
    }

    /// <summary>Feeds the edges at their exact T states and mixes sample by sample.</summary>
    private (int[] Timeline, HashSet<int> EdgeSamples) RenderTimeline(int sampleCount, List<(double t, bool level)> edges)
    {
        var queue = new Queue<(double t, bool level)>(edges.OrderBy(e => e.t));
        var result = new int[sampleCount];
        var edgeSamples = new HashSet<int>();
        var pair = new int[2];
        for (var s = 0; s < sampleCount; s++)
        {
            var windowEnd = (s + 1) * tStatesPerSample;
            while (queue.Count > 0 && queue.Peek().t <= windowEnd)
            {
                var (edgeT, edgeLevel) = queue.Dequeue();
                beep.SetSignal(edgeLevel, edgeT);
                edgeSamples.Add(s);
            }

            pair[0] = pair[1] = 0;
            beep.Mix(pair, 1);
            result[s] = pair[0];
        }

        return (result, edgeSamples);
    }

    private double tStatesPerSample => ClockHz / SampleRate;
}
