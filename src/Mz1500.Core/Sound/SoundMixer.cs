namespace Mz1500.Core.Sound;

/// <summary>
/// Mixes the outputs of all registered sound chips into one stereo stream.
/// Mirrors the sound mixing of the Common Source Code Project: every chip adds
/// its samples into a shared integer buffer which is clipped when converted.
/// </summary>
public sealed class SoundMixer
{
    private readonly List<ISoundChip> chips = [];

    /// <summary>Registered chips, in mixing order.</summary>
    public IReadOnlyList<ISoundChip> Chips => chips;

    public void Add(ISoundChip chip) => chips.Add(chip);

    /// <summary>Unregisters a chip (used when optional boards are removed).</summary>
    public bool Remove(ISoundChip chip) => chips.Remove(chip);

    public void Initialize(int sampleRateHz)
    {
        foreach (var chip in chips)
        {
            chip.Initialize(sampleRateHz);
        }
    }

    public void Reset()
    {
        foreach (var chip in chips)
        {
            chip.Reset();
        }
    }

    /// <summary>Resyncs time-indexed chips (such as 1-bit PCM) after skipping synthesis.</summary>
    public void ResyncToTime(double tState)
    {
        foreach (var chip in chips)
        {
            if (chip is Pcm1Bit pcm)
            {
                pcm.SkipTo(tState);
            }
        }
    }

    /// <summary>Clears the buffer and renders sampleCount stereo samples of all chips into it.</summary>
    public void Mix(Span<int> buffer, int sampleCount)
    {
        buffer[..(sampleCount * 2)].Clear();
        foreach (var chip in chips)
        {
            chip.Mix(buffer, sampleCount);
        }
    }
}
