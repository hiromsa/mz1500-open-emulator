// BSD 3-Clause License
//
// Copyright (c) 2021, Aaron Giles
// All rights reserved.
//
// Ported to C# for Mz1500.Core from ymfm (ymfm_fm.ipp / ymfm_opm.cpp).
//
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions are met:
//
// 1. Redistributions of source code must retain the above copyright notice, this
//    list of conditions and the following disclaimer.
//
// 2. Redistributions in binary form must reproduce the above copyright notice,
//    this list of conditions and the following disclaimer in the documentation
//    and/or other materials provided with the distribution.
//
// 3. Neither the name of the copyright holder nor the names of its
//    contributors may be used to endorse or promote products derived from
//    this software without specific prior written permission.
//
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
// AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
// IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
// DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
// FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
// DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
// SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
// CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
// OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
// OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

namespace Mz1500.Core.Sound.Fm;

/// <summary>
/// YM2151 (OPM) synthesis engine, timers, and status controller ported from
/// fm_engine_base&lt;opm_registers&gt; and ym2151 in ymfm.
/// </summary>
internal sealed class OpmEngine
{
    public const int ChipClocksPerSample = OpmRegisters.Operators * OpmRegisters.DefaultPrescale; // 64
    private const float ChannelMeterFullScale = 16384f;

    private readonly OpmRegisters regs = new();
    private readonly FmChannel[] channels = new FmChannel[OpmRegisters.Channels];
    private readonly FmOperator[] operators = new FmOperator[OpmRegisters.Operators];
    private readonly bool[] timerRunning = new bool[2];
    private readonly long[] timerRemainingClocks = [-1, -1];
    private readonly bool[] mutedChannels = new bool[OpmRegisters.Channels];
    private readonly int[] batchPeaks = new int[OpmRegisters.Channels];
    private readonly float[] channelLevels = new float[OpmRegisters.Channels];

    private uint envCounter;
    private byte status;
    private byte irqMask = OpmRegisters.StatusTimerA | OpmRegisters.StatusTimerB;
    private bool irqState;
    private byte totalClocks;
    private uint activeChannels = OpmRegisters.AllChannels;
    private uint modifiedChannels = OpmRegisters.AllChannels;
    private uint prepareCount;

    public OpmEngine()
    {
        for (var ch = 0; ch < OpmRegisters.Channels; ch++)
        {
            channels[ch] = new FmChannel(regs, ch);
        }

        for (var op = 0; op < OpmRegisters.Operators; op++)
        {
            operators[op] = new FmOperator(regs, op);
        }

        for (var ch = 0; ch < OpmRegisters.Channels; ch++)
        {
            var map = regs.GetOperatorsForChannel(ch);
            for (var index = 0; index < 4; index++)
            {
                channels[ch].Assign(index, operators[map[index]]);
            }
        }
    }

    public bool IrqRequested => irqState;

    public byte Status => (byte)(status & ~OpmRegisters.StatusBusy);

    public void Reset()
    {
        SetResetStatus(0, 0xff);
        regs.Reset();
        Write(OpmRegisters.RegMode, 0);

        for (var ch = 0; ch < OpmRegisters.Channels; ch++)
        {
            channels[ch].Reset();
        }

        for (var op = 0; op < OpmRegisters.Operators; op++)
        {
            operators[op].Reset();
        }

        envCounter = 0;
        totalClocks = 0;
        activeChannels = OpmRegisters.AllChannels;
        modifiedChannels = OpmRegisters.AllChannels;
        prepareCount = 0;
        Array.Clear(batchPeaks);
        Array.Clear(channelLevels); // the monitor mutes survive a machine reset
    }

    public void SetChannelMuted(int channel, bool muted) => mutedChannels[channel & 7] = muted;

    public bool IsChannelMuted(int channel) => mutedChannels[channel & 7];

    public float GetChannelLevel(int channel) => channelLevels[channel & 7];

    public void ClearBatchPeaks() => Array.Clear(batchPeaks);

    public void UpdateChannelLevels()
    {
        for (var ch = 0; ch < OpmRegisters.Channels; ch++)
        {
            channelLevels[ch] = mutedChannels[ch]
                ? 0f
                : Math.Clamp(batchPeaks[ch] / ChannelMeterFullScale, 0f, 1f);
        }
    }

    public void Write(int regnum, byte data)
    {
        if (regnum == OpmRegisters.RegMode)
        {
            HandleModeWrite(data);
            return;
        }

        modifiedChannels = OpmRegisters.AllChannels;
        if (regs.Write(regnum, data, out var keyonChannel, out var keyonOpmask))
        {
            if (keyonChannel < OpmRegisters.Channels)
            {
                channels[keyonChannel].KeyOnOff(keyonOpmask, KeyOnType.Normal);
            }
        }
    }

    public void AdvanceTimers(int clocks)
    {
        while (clocks > 0)
        {
            var step = clocks;
            if (timerRemainingClocks[0] > 0 && timerRemainingClocks[0] < step)
            {
                step = (int)timerRemainingClocks[0];
            }

            if (timerRemainingClocks[1] > 0 && timerRemainingClocks[1] < step)
            {
                step = (int)timerRemainingClocks[1];
            }

            clocks -= step;
            for (var t = 0; t < 2; t++)
            {
                if (timerRemainingClocks[t] > 0)
                {
                    timerRemainingClocks[t] -= step;
                    if (timerRemainingClocks[t] <= 0)
                    {
                        EngineTimerExpired(t);
                    }
                }
            }
        }
    }

    public void GenerateSample(out int left, out int right)
    {
        totalClocks++;

        if (modifiedChannels != 0 || prepareCount++ >= 4096)
        {
            activeChannels = 0;
            for (var ch = 0; ch < OpmRegisters.Channels; ch++)
            {
                if (channels[ch].Prepare())
                {
                    activeChannels |= 1u << ch;
                }
            }

            modifiedChannels = 0;
            prepareCount = 0;
        }

        if (YmfmHelpers.Bitfield(++envCounter, 0, 2) == OpmRegisters.EgClockDivider)
        {
            envCounter += 4 - OpmRegisters.EgClockDivider;
        }

        var lfoRawPm = regs.ClockNoiseAndLfo();
        for (var ch = 0; ch < OpmRegisters.Channels; ch++)
        {
            channels[ch].Clock(envCounter, lfoRawPm);
        }

        var outLeft = 0;
        var outRight = 0;
        for (var ch = 0; ch < OpmRegisters.Channels; ch++)
        {
            if (YmfmHelpers.Bitfield(activeChannels, ch) != 0)
            {
                var chLeft = 0;
                var chRight = 0;
                channels[ch].Output4Op(ref chLeft, ref chRight);
                if (!mutedChannels[ch])
                {
                    outLeft += chLeft;
                    outRight += chRight;
                    var peak = Math.Max(Math.Abs(chLeft), Math.Abs(chRight));
                    if (peak > batchPeaks[ch])
                    {
                        batchPeaks[ch] = peak;
                    }
                }
            }
        }

        left = YmfmHelpers.RoundtripFp(outLeft);
        right = YmfmHelpers.RoundtripFp(outRight);
    }

    private void HandleModeWrite(byte data)
    {
        modifiedChannels = OpmRegisters.AllChannels;
        regs.Write(OpmRegisters.RegMode, data, out _, out _);

        byte resetMask = 0;
        if (regs.ResetTimerB() != 0)
        {
            resetMask |= OpmRegisters.StatusTimerB;
        }

        if (regs.ResetTimerA() != 0)
        {
            resetMask |= OpmRegisters.StatusTimerA;
        }

        SetResetStatus(0, resetMask);
        UpdateTimer(1, regs.LoadTimerB() != 0, -(totalClocks & 15));
        UpdateTimer(0, regs.LoadTimerA() != 0, 0);
    }

    private void UpdateTimer(int tnum, bool enable, int deltaClocks)
    {
        if (enable && !timerRunning[tnum])
        {
            var period = tnum == 0
                ? (int)(1024 - regs.TimerAValue())
                : 16 * (int)(256 - regs.TimerBValue());
            period += deltaClocks;
            timerRemainingClocks[tnum] = (long)period * ChipClocksPerSample;
            timerRunning[tnum] = true;
        }
        else if (!enable)
        {
            timerRemainingClocks[tnum] = -1;
            timerRunning[tnum] = false;
        }
    }

    private void EngineTimerExpired(int tnum)
    {
        if (tnum == 0 && regs.EnableTimerA() != 0)
        {
            SetResetStatus(OpmRegisters.StatusTimerA, 0);
        }
        else if (tnum == 1 && regs.EnableTimerB() != 0)
        {
            SetResetStatus(OpmRegisters.StatusTimerB, 0);
        }

        if (tnum == 0 && regs.Csm() != 0)
        {
            for (var ch = 0; ch < OpmRegisters.Channels; ch++)
            {
                channels[ch].KeyOnOff(0xf, KeyOnType.Csm);
                modifiedChannels |= 1u << ch;
            }
        }

        timerRunning[tnum] = false;
        UpdateTimer(tnum, true, 0);
    }

    private void SetResetStatus(byte set, byte reset)
    {
        status = (byte)((status | set) & ~(reset | OpmRegisters.StatusBusy));
        irqState = (status & irqMask) != 0;
    }

    internal void SaveState(BinaryWriter writer)
    {
        regs.SaveState(writer);
        for (var ch = 0; ch < OpmRegisters.Channels; ch++)
        {
            channels[ch].SaveState(writer);
        }

        for (var op = 0; op < OpmRegisters.Operators; op++)
        {
            operators[op].SaveState(writer);
        }

        writer.Write(timerRunning[0]);
        writer.Write(timerRunning[1]);
        writer.Write(timerRemainingClocks[0]);
        writer.Write(timerRemainingClocks[1]);
        writer.Write(envCounter);
        writer.Write(status);
        writer.Write(irqMask);
        writer.Write(irqState);
        writer.Write(totalClocks);
        writer.Write(activeChannels);
        writer.Write(modifiedChannels);
        writer.Write(prepareCount);
    }

    internal void LoadState(BinaryReader reader)
    {
        regs.LoadState(reader);
        for (var ch = 0; ch < OpmRegisters.Channels; ch++)
        {
            channels[ch].LoadState(reader);
        }

        for (var op = 0; op < OpmRegisters.Operators; op++)
        {
            operators[op].LoadState(reader);
        }

        timerRunning[0] = reader.ReadBoolean();
        timerRunning[1] = reader.ReadBoolean();
        timerRemainingClocks[0] = reader.ReadInt64();
        timerRemainingClocks[1] = reader.ReadInt64();
        envCounter = reader.ReadUInt32();
        status = reader.ReadByte();
        irqMask = reader.ReadByte();
        irqState = reader.ReadBoolean();
        totalClocks = reader.ReadByte();
        activeChannels = reader.ReadUInt32();
        modifiedChannels = reader.ReadUInt32();
        prepareCount = reader.ReadUInt32();
    }
}
