namespace Mz1500.Core.Sound;

/// <summary>
/// A sound chip that renders itself into the shared stereo sample stream.
/// Chips always render in lockstep with the machine timeline: every <see cref="Mix"/>
/// call renders exactly <c>sampleCount</c> new stereo samples (interleaved left/right)
/// and adds them to the given buffer without clearing it.
/// </summary>
public interface ISoundChip
{
    /// <summary>Human readable chip name, used by diagnostics and the future debugger.</summary>
    string Name { get; }

    /// <summary>Resets the chip to its power-on state (registers and internal timing).</summary>
    void Reset();

    /// <summary>Prepares sample generation for the given output sample rate in Hz.</summary>
    void Initialize(int sampleRateHz);

    /// <summary>Adds <c>sampleCount</c> stereo interleaved (left, right) samples to the buffer.</summary>
    void Mix(Span<int> buffer, int sampleCount);
}
