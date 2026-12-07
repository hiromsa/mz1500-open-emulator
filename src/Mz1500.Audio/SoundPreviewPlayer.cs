using NAudio.Wave;

namespace Mz1500.Audio;

/// <summary>
/// One-shot stereo preview player using NAudio's <see cref="WaveOut"/>.
/// Re-triggering stops the previous clip immediately so settings controls can
/// be auditioned rapidly without overlapping audio or leaking device handles.
/// </summary>
public sealed class SoundPreviewPlayer : IDisposable
{
    private readonly object gate = new();
    private WaveOut? currentOutput;

    public void Play(float[] stereoSamples, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(stereoSamples);
        if (stereoSamples.Length == 0)
        {
            return;
        }

        WaveOut? output = null;
        try
        {
            var provider = new FloatArraySampleProvider(stereoSamples, sampleRate);
            output = new WaveOut
            {
                NumberOfBuffers = 2,
                BufferMilliseconds = 80,
            };
            output.Init(provider);
            output.PlaybackStopped += (_, _) =>
            {
                lock (gate)
                {
                    if (ReferenceEquals(currentOutput, output))
                    {
                        currentOutput = null;
                    }
                }

                output.Dispose();
            };

            lock (gate)
            {
                DisposeCurrentLocked();
                currentOutput = output;
            }

            output.Play();
        }
        catch
        {
            output?.Dispose();
            lock (gate)
            {
                if (ReferenceEquals(currentOutput, output))
                {
                    currentOutput = null;
                }
            }
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            DisposeCurrentLocked();
        }
    }

    public void Dispose() => Stop();

    private void DisposeCurrentLocked()
    {
        if (currentOutput is null)
        {
            return;
        }

        var previous = currentOutput;
        currentOutput = null;
        try
        {
            previous.Stop();
        }
        catch
        {
            // Best-effort shutdown when audio device state changes.
        }

        previous.Dispose();
    }

    private sealed class FloatArraySampleProvider(float[] samples, int sampleRate) : ISampleProvider
    {
        private int position;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);

        public int Read(Span<float> buffer)
        {
            var remaining = samples.Length - position;
            if (remaining <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(buffer.Length, remaining);
            samples.AsSpan(position, toCopy).CopyTo(buffer);
            position += toCopy;
            return toCopy;
        }
    }
}
