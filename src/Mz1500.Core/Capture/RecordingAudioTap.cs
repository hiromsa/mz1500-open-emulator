namespace Mz1500.Core.Capture;

/// <summary>
/// Ring buffer collecting the sound stream while a video recording runs: the
/// emulation thread writes every mixed stereo sample through
/// <c>SoundSystem.SetRecordingTap</c> and the recording sender thread drains it
/// into the ffmpeg audio pipe. Overflow (a sender that fell behind) drops the
/// oldest samples to keep the real-time stream alive.
/// </summary>
public sealed class RecordingAudioTap
{
    private readonly object gate = new();
    private readonly float[] ring; // stereo interleaved floats
    private int head;              // index of the oldest stored float
    private int storedFloats;
    private long droppedFloats;
    private bool closed;

    /// <summary>Creates the tap; the capacity is given in floats (2 per stereo pair).</summary>
    public RecordingAudioTap(int capacityFloats = 96000) // 1 second at 48 kHz stereo
    {
        ring = new float[capacityFloats];
    }

    /// <summary>Samples dropped because the sender thread fell behind.</summary>
    public long DroppedFloats => Volatile.Read(ref droppedFloats);

    /// <summary>Number of stereo pairs currently stored (thread safe).</summary>
    public long AvailablePairs
    {
        get
        {
            lock (gate)
            {
                return storedFloats / 2;
            }
        }
    }

    /// <summary>True once the recording stopped writing (the sender can drain the rest and finish).</summary>
    public bool IsClosed
    {
        get
        {
            lock (gate)
            {
                return closed;
            }
        }
    }

    /// <summary>Appends samples (stereo interleaved); writes after <see cref="Close"/> are ignored.</summary>
    public void Write(ReadOnlySpan<float> samples)
    {
        lock (gate)
        {
            if (closed || samples.IsEmpty)
            {
                return;
            }

            var source = samples;
            if (source.Length > ring.Length)
            {
                // keep only the newest samples that fit the ring
                source = source[^ring.Length..];
            }

            var overflow = storedFloats + source.Length - ring.Length;
            if (overflow > 0)
            {
                var remove = Math.Min(overflow, storedFloats);
                head = (head + remove) % ring.Length;
                storedFloats -= remove;
                droppedFloats += remove;
            }

            CopyIntoRing(source);
            storedFloats += source.Length;
        }
    }

    /// <summary>
    /// Copies up to destination.Length stored samples out (stereo interleaved)
    /// and frees them; returns the number of floats copied.
    /// </summary>
    public int Drain(Span<float> destination)
    {
        lock (gate)
        {
            var count = Math.Min(destination.Length, storedFloats);
            if (count == 0)
            {
                return 0;
            }

            var first = Math.Min(count, ring.Length - head);
            ring.AsSpan(head, first).CopyTo(destination);
            if (count > first)
            {
                ring.AsSpan(0, count - first).CopyTo(destination[first..]);
            }

            head = (head + count) % ring.Length;
            storedFloats -= count;
            return count;
        }
    }

    /// <summary>Closes the tap: further writes are ignored so the sender can finish.</summary>
    public void Close()
    {
        lock (gate)
        {
            closed = true;
        }
    }

    private void CopyIntoRing(ReadOnlySpan<float> source)
    {
        var tail = (head + storedFloats) % ring.Length;
        var first = Math.Min(source.Length, ring.Length - tail);
        source[..first].CopyTo(ring.AsSpan(tail));
        if (source.Length > first)
        {
            source[first..].CopyTo(ring.AsSpan(0));
        }
    }
}
