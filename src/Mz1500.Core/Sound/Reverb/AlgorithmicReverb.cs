namespace Mz1500.Core.Sound.Reverb;

/// <summary>
/// DTM style algorithmic reverb (Schroeder / Freeverb topology), implemented
/// with plain float ring buffers: a shared stereo pre-delay keeps the dry
/// attack in front of the tail, a bank of five parallel comb filters with
/// prime millisecond delays and a one-pole low-pass inside the feedback loop
/// (damping) builds the tail, and three series all-pass filters diffuse it.
/// The comb delays of the right channel are slightly detuned, which spreads
/// the tail over a wide stereo image. Everything runs on simple multiply-adds
/// (no convolution), so the CPU cost is negligible at real time rates.
/// </summary>
public sealed class AlgorithmicReverb : ISoundEffect
{
    // Prime millisecond comb delays (the spread between them avoids ringing).
    private static readonly int[] combDelaysMs = [29, 31, 37, 41, 43];

    // Prime millisecond all-pass delays (diffusion, in series).
    private static readonly int[] allPassDelaysMs = [5, 7, 11];

    private const float MaxPreDelayMs = 100f;
    private const float AllPassGain = 0.5f;

    private int sampleRateHz;
    private int preDelayBufferLength; // stereo interleaved floats
    private float[] preDelayBuffer = [];
    private int preDelayPosition;

    private readonly List<CombFilter> combsLeft = [];
    private readonly List<CombFilter> combsRight = [];
    private readonly List<AllPassFilter> allPassesLeft = [];
    private readonly List<AllPassFilter> allPassesRight = [];

    private volatile bool enabled;
    private volatile float wet = 0.25f;
    private volatile float dry = 1f;
    private volatile float roomSize = 0.7f;
    private volatile float damping = 0.2f;
    private volatile float preDelayMs = 30f;

    public string Name => "Algorithmic reverb";

    /// <summary>Whether the reverb is mixed into the output (off = bypass).</summary>
    public bool Enabled { get => enabled; set => enabled = value; }

    /// <summary>Level of the reverberated signal (0 = dry only, 1 = full tail).</summary>
    public float Wet { get => wet; set => wet = Math.Clamp(value, 0f, 1f); }

    /// <summary>Level of the unprocessed input signal (1.0 = unchanged).</summary>
    public float Dry { get => dry; set => dry = Math.Clamp(value, 0f, 1f); }

    /// <summary>Room size 0-1: scales the comb feedback and therefore the decay length.</summary>
    public float RoomSize { get => roomSize; set => roomSize = Math.Clamp(value, 0f, 1f); }

    /// <summary>Damping 0-1: absorption of high frequencies in the feedback loop.</summary>
    public float Damping { get => damping; set => damping = Math.Clamp(value, 0f, 1f); }

    /// <summary>Pre-delay in milliseconds (the dry attack precedes the tail).</summary>
    public float PreDelayMs { get => preDelayMs; set => preDelayMs = Math.Clamp(value, 0f, MaxPreDelayMs); }

    public void Initialize(int sampleRateHz)
    {
        this.sampleRateHz = sampleRateHz;

        // One shared ring buffer for both channels, sized for the longest
        // possible pre-delay, so the delay time can change at run time.
        preDelayBufferLength = 2 * (int)Math.Ceiling(sampleRateHz * MaxPreDelayMs / 1000.0) + 2;
        preDelayBuffer = new float[preDelayBufferLength];
        preDelayPosition = 0;

        combsLeft.Clear();
        combsRight.Clear();
        allPassesLeft.Clear();
        allPassesRight.Clear();

        // The right channel comb / all-pass times are slightly detuned
        // (~0.5 ms) for a wide stereo image.
        var spread = Math.Max(1, sampleRateHz / 2000);
        foreach (var delayMs in combDelaysMs)
        {
            var samples = sampleRateHz * delayMs / 1000;
            combsLeft.Add(new CombFilter(samples));
            combsRight.Add(new CombFilter(samples + spread));
        }

        foreach (var delayMs in allPassDelaysMs)
        {
            var samples = sampleRateHz * delayMs / 1000;
            allPassesLeft.Add(new AllPassFilter(samples));
            allPassesRight.Add(new AllPassFilter(samples + spread));
        }
    }

    public void Reset()
    {
        Array.Clear(preDelayBuffer);
        preDelayPosition = 0;
        foreach (var comb in combsLeft)
        {
            comb.Reset();
        }

        foreach (var comb in combsRight)
        {
            comb.Reset();
        }

        foreach (var allPass in allPassesLeft)
        {
            allPass.Reset();
        }

        foreach (var allPass in allPassesRight)
        {
            allPass.Reset();
        }
    }

    public void Process(Span<float> buffer, int sampleCount)
    {
        // Stable comb feedback from the room size, and the one-pole low-pass
        // coefficient of the damping control. The comb bank is normalized with
        // the feedback factor, so the resonance gain 1 / (1 - feedback) stays
        // roughly constant over the room size range and the bank can never
        // blow up. The pre-delay is evaluated per batch so run time changes
        // from the UI thread apply immediately.
        var feedback = 0.55f + 0.40f * roomSize;
        var filterCoefficient = 0.10f + 0.65f * damping;
        var bankScale = (1f - feedback) * 0.8f;
        var wetMix = wet;
        var dryMix = dry;
        var preDelayFloats = 2 * (int)(sampleRateHz * preDelayMs / 1000f);
        foreach (var comb in combsLeft)
        {
            comb.Feedback = feedback;
            comb.Damping = filterCoefficient;
        }

        foreach (var comb in combsRight)
        {
            comb.Feedback = feedback;
            comb.Damping = filterCoefficient;
        }

        for (var i = 0; i < sampleCount; i++)
        {
            // Pre-delay: both channels share one ring buffer, the sharp dry
            // attack is reproduced before the tail starts.
            preDelayBuffer[preDelayPosition] = buffer[2 * i];
            preDelayBuffer[preDelayPosition + 1] = buffer[2 * i + 1];
            var readPosition = preDelayPosition - preDelayFloats;
            if (readPosition < 0)
            {
                readPosition += preDelayBufferLength;
            }

            var delayedLeft = preDelayBuffer[readPosition];
            var delayedRight = preDelayBuffer[readPosition + 1];
            preDelayPosition += 2;
            if (preDelayPosition >= preDelayBufferLength)
            {
                preDelayPosition = 0;
            }

            buffer[2 * i] = dryMix * buffer[2 * i] + wetMix * RenderTail(delayedLeft, bankScale, combsLeft, allPassesLeft);
            buffer[2 * i + 1] = dryMix * buffer[2 * i + 1]
                + wetMix * RenderTail(delayedRight, bankScale, combsRight, allPassesRight);
        }
    }

    private static float RenderTail(
        float input,
        float bankScale,
        List<CombFilter> combs,
        List<AllPassFilter> allPasses)
    {
        var tail = 0f;
        foreach (var comb in combs)
        {
            tail += comb.Process(input);
        }

        tail *= bankScale;
        foreach (var allPass in allPasses)
        {
            tail = allPass.Process(tail);
        }

        return tail;
    }

    /// <summary>Comb filter with a one-pole low-pass in the feedback loop.</summary>
    private sealed class CombFilter(int delaySamples)
    {
        private readonly float[] buffer = new float[Math.Max(1, delaySamples)];
        private int index;
        private float filterStore;

        public float Feedback { get; set; }
        public float Damping { get; set; }

        public float Process(float input)
        {
            var output = buffer[index];
            filterStore = output * (1f - Damping) + filterStore * Damping;
            buffer[index] = input + filterStore * Feedback;
            index = index + 1 == buffer.Length ? 0 : index + 1;
            return output;
        }

        public void Reset()
        {
            Array.Clear(buffer);
            index = 0;
            filterStore = 0f;
        }
    }

    /// <summary>Diffusing all-pass filter (fixed 0.5 coefficient).</summary>
    private sealed class AllPassFilter(int delaySamples)
    {
        private readonly float[] buffer = new float[Math.Max(1, delaySamples)];
        private int index;

        public float Process(float input)
        {
            var bufferOutput = buffer[index];
            var output = bufferOutput - input;
            buffer[index] = input + bufferOutput * AllPassGain;
            index = index + 1 == buffer.Length ? 0 : index + 1;
            return output;
        }

        public void Reset()
        {
            Array.Clear(buffer);
            index = 0;
        }
    }
}
