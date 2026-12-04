using Mz1500.Core.Sound;
using NAudio.Wave;

namespace Mz1500.Audio;

/// <summary>
/// Bridges the machine sound system to NAudio: pulls normalized stereo samples
/// from the <see cref="SoundSystem"/> ring buffer whenever the audio device
/// asks for more data.
/// </summary>
public sealed class SoundSystemSampleProvider(SoundSystem sound) : ISampleProvider
{
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sound.SampleRate, 2);

    public int Read(Span<float> buffer)
    {
        var read = sound.Read(buffer);
        for (var i = read; i < buffer.Length; i++)
        {
            buffer[i] = 0; // underrun: output silence
        }

        return buffer.Length;
    }
}

/// <summary>
/// Real-time audio output of the machine using NAudio's WaveOut.
/// The emulation thread produces samples through <see cref="SoundSystem.AdvanceTo"/>;
/// the audio thread drains them through the wave out callback.
/// </summary>
public sealed class MachineAudioOutput : IDisposable
{
    private readonly WaveOut waveOut;
    private readonly SoundSystemSampleProvider provider;

    public MachineAudioOutput(SoundSystem sound, int latencyMs = 120, int bufferCount = 3)
    {
        provider = new SoundSystemSampleProvider(sound);
        waveOut = new WaveOut
        {
            NumberOfBuffers = bufferCount,
            BufferMilliseconds = latencyMs,
        };
        waveOut.Init(provider);
    }

    public void Start() => waveOut.Play();

    public void Stop() => waveOut.Stop();

    public void Dispose() => waveOut.Dispose();
}
