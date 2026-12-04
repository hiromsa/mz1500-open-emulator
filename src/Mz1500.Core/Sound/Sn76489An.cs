namespace Mz1500.Core.Sound;

/// <summary>
/// Texas Instruments SN76489AN programmable sound generator (PSG): 3 square
/// tone channels plus 1 noise channel. This is the stock MZ-1500 sound: every
/// tone channel is a flip-flop that toggles every divider clocks. Ported from
/// the Common Source Code Project implementation (sn76489an.cpp); the shared
/// register / attenuator / noise logic lives in <see cref="DcsgChipBase"/>.
/// </summary>
public sealed class Sn76489An(
    double clockHz,
    int peakAmplitude = 8000,
    double leftGain = 1.0,
    double rightGain = 1.0) : DcsgChipBase(clockHz, peakAmplitude, leftGain, rightGain)
{
    public override string Name => "SN76489AN PSG";

    public override void Mix(Span<int> buffer, int sampleCount)
    {
        Array.Clear(BatchPeaks);
        for (var i = 0; i < sampleCount; i++)
        {
            var sumLeft = 0;
            var sumRight = 0;
            for (var j = 0; j < 4; j++)
            {
                var channel = Channels[j];
                if (MutedChannels[j] || channel.Volume == 0)
                {
                    continue;
                }

                var previousSignal = channel.Signal;
                var previousCount = channel.Count;
                channel.Count -= Diff;
                if (channel.Count < 0)
                {
                    channel.Count += channel.Period << 8;
                    if (j == 3)
                    {
                        AdvanceNoise();
                    }
                    else
                    {
                        channel.Signal = !channel.Signal;
                    }
                }

                // Linear interpolation of the edge sample for reduced aliasing.
                var sample = previousSignal != channel.Signal && previousCount < Diff
                    ? channel.Volume * (2 * previousCount - Diff) / Diff
                    : channel.Volume;
                if (sample > BatchPeaks[j])
                {
                    BatchPeaks[j] = sample;
                }

                var signed = previousSignal ? sample : -sample;
                sumLeft += (int)(signed * LeftGain);
                sumRight += (int)(signed * RightGain);
            }

            buffer[2 * i] += sumLeft;
            buffer[2 * i + 1] += sumRight;
        }

        UpdateChannelLevels();
    }
}
