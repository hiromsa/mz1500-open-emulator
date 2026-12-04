namespace Mz1500.Core.Sound.Reverb;

/// <summary>
/// A master audio effect operating on the shared stereo sample stream
/// (interleaved left/right floats, roughly -1..1). Effects are processed in
/// place after all sound chips have been mixed, before the samples are stored
/// in the output ring buffer.
/// </summary>
public interface ISoundEffect
{
    /// <summary>Human readable effect name, used by diagnostics.</summary>
    string Name { get; }

    /// <summary>Whether the effect is active. A disabled effect is bypassed
    /// entirely (it must not touch the buffer). Thread safe: the UI thread
    /// sets it while the emulation thread reads it.</summary>
    bool Enabled { get; set; }

    /// <summary>Prepares the effect for the given output sample rate in Hz.</summary>
    void Initialize(int sampleRateHz);

    /// <summary>Clears the effect state (delay buffers and filters).</summary>
    void Reset();

    /// <summary>Processes sampleCount stereo interleaved samples in place.</summary>
    void Process(Span<float> buffer, int sampleCount);
}
