// BSD 3-Clause License
//
// Copyright (c) 2021, Aaron Giles
// All rights reserved.
//
// Ported to C# for Mz1500.Core from ymfm (ymfm_opm.h / ymfm_opm.cpp).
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

using System.Runtime.CompilerServices;
using Mz1500.Core.State;

namespace Mz1500.Core.Sound.Fm;

/// <summary>
/// OPM (YM2151) register state, LFO waveforms, noise LFSR, and phase-step
/// calculations ported from opm_registers in ymfm_opm.
/// </summary>
internal sealed class OpmRegisters
{
    public const int Outputs = 2;
    public const int Channels = 8;
    public const uint AllChannels = (1u << Channels) - 1u;
    public const int Operators = Channels * 4;
    public const int Registers = 0x100;
    public const int WaveformLength = 0x400;
    public const int LfoWaveformLength = 256;
    public const int DefaultPrescale = 2;
    public const int EgClockDivider = 3;
    public const int RegMode = 0x14;
    public const byte StatusTimerA = 0x01;
    public const byte StatusTimerB = 0x02;
    public const byte StatusBusy = 0x80;

    private static readonly short[] Detune2Delta =
        [0, (600 * 64 + 50) / 100, (781 * 64 + 50) / 100, (950 * 64 + 50) / 100];

    // Channel operator indices: carrier 1, carrier 2, modulator 1, modulator 2
    // mapped into natural connection order (carrier 1, modulator 1, carrier 2, modulator 2).
    private static readonly int[][] FixedOperatorMap =
    [
        [0, 16, 8, 24],
        [1, 17, 9, 25],
        [2, 18, 10, 26],
        [3, 19, 11, 27],
        [4, 20, 12, 28],
        [5, 21, 13, 29],
        [6, 22, 14, 30],
        [7, 23, 15, 31],
    ];

    private readonly byte[] regData = new byte[Registers];
    private readonly short[,] lfoWaveform = new short[4, LfoWaveformLength];
    private readonly ushort[] waveform = new ushort[WaveformLength];

    private uint lfoCounter;
    private uint noiseLfsr = 1;
    private byte noiseCounter;
    private byte noiseState;
    private byte lfoAm;

    public OpmRegisters()
    {
        for (uint i = 0; i < WaveformLength; i++)
        {
            waveform[i] = (ushort)(FmTables.AbsSinAttenuation(i) | (YmfmHelpers.Bitfield(i, 9) << 15));
        }

        // LFO waveforms: AM in low 8 bits, PM (signed) in upper 8 bits.
        for (uint i = 0; i < LfoWaveformLength; i++)
        {
            // 0: sawtooth
            var am = (byte)(i ^ 0xff);
            var pm = (byte)i;
            lfoWaveform[0, i] = (short)(am | (pm << 8));

            // 1: square wave
            am = YmfmHelpers.Bitfield(i, 7) != 0 ? (byte)0 : (byte)0xff;
            pm = (byte)(am ^ 0x80);
            lfoWaveform[1, i] = (short)(am | (pm << 8));

            // 2: triangle wave
            am = YmfmHelpers.Bitfield(i, 7) != 0 ? (byte)(i << 1) : (byte)((i ^ 0xff) << 1);
            pm = YmfmHelpers.Bitfield(i, 6) != 0 ? am : (byte)~am;
            lfoWaveform[2, i] = (short)(am | (pm << 8));

            // 3: noise (populated dynamically)
            lfoWaveform[3, i] = 0;
        }
    }

    public uint NoiseState => noiseState;

    public void Reset()
    {
        Array.Clear(regData);
        // Enable output on both channels by default.
        for (var ch = 0; ch < Channels; ch++)
        {
            regData[0x20 + ch] = 0xc0;
        }
    }

    public int[] GetOperatorsForChannel(int channel) => FixedOperatorMap[channel];

    public bool Write(int index, byte data, out uint channel, out uint opmask)
    {
        // LFO AM/PM depth share 0x19; redirect PM depth (bit 7 = 1) to unused 0x1A.
        if (index == 0x19)
        {
            regData[index + (int)YmfmHelpers.Bitfield(data, 7)] = data;
        }
        else if (index != 0x1a)
        {
            regData[index] = data;
        }

        if (index == 0x08)
        {
            channel = YmfmHelpers.Bitfield(data, 0, 3);
            opmask = YmfmHelpers.Bitfield(data, 3, 4);
            return true;
        }

        channel = 0;
        opmask = 0;
        return false;
    }

    public int ClockNoiseAndLfo()
    {
        var freq = NoiseFrequency();
        for (var rep = 0; rep < 2; rep++)
        {
            noiseLfsr <<= 1;
            noiseLfsr |= YmfmHelpers.Bitfield(noiseLfsr, 17) ^ YmfmHelpers.Bitfield(noiseLfsr, 14) ^ 1;

            if (noiseCounter++ >= freq)
            {
                noiseCounter = 0;
                noiseState = (byte)YmfmHelpers.Bitfield(noiseLfsr, 17);
            }
        }

        var rate = LfoRate();
        lfoCounter += (0x10u | YmfmHelpers.Bitfield(rate, 0, 4)) << (int)YmfmHelpers.Bitfield(rate, 4, 4);

        if (LfoReset() != 0)
        {
            lfoCounter = 0;
        }

        var lfo = YmfmHelpers.Bitfield(lfoCounter, 22, 8);
        var lfoNoise = YmfmHelpers.Bitfield(noiseLfsr, 17, 8);
        lfoWaveform[3, (lfo + 1) & 0xff] = (short)(lfoNoise | (lfoNoise << 8));

        int ampm = lfoWaveform[LfoWaveform(), lfo];
        lfoAm = (byte)(((ampm & 0xff) * (int)LfoAmDepth()) >> 7);
        return ((ampm >> 8) * (int)LfoPmDepth()) >> 7;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint LfoAmOffset(int choffs)
    {
        var amSensitivity = ChLfoAmSens(choffs);
        return amSensitivity == 0 ? 0u : (uint)lfoAm << (int)(amSensitivity - 1);
    }

    public void CacheOperatorData(int choffs, int opoffs, ref OpDataCache cache)
    {
        cache.Waveform = waveform;

        var blockFreq = cache.BlockFreq = ChBlockFreq(choffs);
        var keycode = YmfmHelpers.Bitfield(blockFreq, 8, 5);

        cache.Detune = FmTables.DetuneAdjustment(OpDetune(opoffs), keycode);
        cache.Multiple = OpMultiple(opoffs) * 2;
        if (cache.Multiple == 0)
        {
            cache.Multiple = 1;
        }

        cache.PhaseStep = LfoPmDepth() == 0 || ChLfoPmSens(choffs) == 0
            ? ComputePhaseStep(choffs, opoffs, in cache, 0)
            : OpDataCache.PhaseStepDynamic;

        cache.TotalLevel = OpTotalLevel(opoffs) << 3;

        cache.EgSustain = OpSustainLevel(opoffs);
        cache.EgSustain |= (cache.EgSustain + 1) & 0x10;
        cache.EgSustain <<= 5;

        var ksrVal = keycode >> (int)(OpKsr(opoffs) ^ 3);
        cache.EgRateAttack = EffectiveRate(OpAttackRate(opoffs) * 2, ksrVal);
        cache.EgRateDecay = EffectiveRate(OpDecayRate(opoffs) * 2, ksrVal);
        cache.EgRateSustain = EffectiveRate(OpSustainRate(opoffs) * 2, ksrVal);
        cache.EgRateRelease = EffectiveRate(OpReleaseRate(opoffs) * 4 + 2, ksrVal);
    }

    public uint ComputePhaseStep(int choffs, int opoffs, in OpDataCache cache, int lfoRawPm)
    {
        int delta = Detune2Delta[OpDetune2(opoffs)];

        var pmSensitivity = ChLfoPmSens(choffs);
        if (pmSensitivity != 0)
        {
            if (pmSensitivity < 6)
            {
                delta += lfoRawPm >> (int)(6 - pmSensitivity);
            }
            else
            {
                delta += lfoRawPm << (int)(pmSensitivity - 5);
            }
        }

        var phaseStep = FmTables.OpmKeyCodeToPhaseStep(cache.BlockFreq, delta);
        phaseStep = (uint)((int)phaseStep + cache.Detune);
        return (phaseStep * cache.Multiple) >> 1;
    }

    private static uint EffectiveRate(uint rawRate, uint ksr) =>
        rawRate == 0 ? 0u : Math.Min(rawRate + ksr, 63u);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint Byte(int offset, int start, int count, int extraOffset = 0) =>
        YmfmHelpers.Bitfield(regData[offset + extraOffset], start, count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint Word(int offset1, int start1, int count1, int offset2, int start2, int count2, int extraOffset = 0) =>
        (Byte(offset1, start1, count1, extraOffset) << count2) | Byte(offset2, start2, count2, extraOffset);

    // System-wide registers
    public uint LfoReset() => Byte(0x01, 1, 1);
    public uint NoiseFrequency() => Byte(0x0f, 0, 5) ^ 0x1f;
    public uint NoiseEnable() => Byte(0x0f, 7, 1);
    public uint TimerAValue() => Word(0x10, 0, 8, 0x11, 0, 2);
    public uint TimerBValue() => Byte(0x12, 0, 8);
    public uint Csm() => Byte(0x14, 7, 1);
    public uint ResetTimerB() => Byte(0x14, 5, 1);
    public uint ResetTimerA() => Byte(0x14, 4, 1);
    public uint EnableTimerB() => Byte(0x14, 3, 1);
    public uint EnableTimerA() => Byte(0x14, 2, 1);
    public uint LoadTimerB() => Byte(0x14, 1, 1);
    public uint LoadTimerA() => Byte(0x14, 0, 1);
    public uint LfoRate() => Byte(0x18, 0, 8);
    public uint LfoAmDepth() => Byte(0x19, 0, 7);
    public uint LfoPmDepth() => Byte(0x1a, 0, 7);
    public uint LfoWaveform() => Byte(0x1b, 0, 2);

    // Per-channel registers
    public uint ChOutputAny(int choffs) => Byte(0x20, 6, 2, choffs);
    public uint ChOutputLeft(int choffs) => Byte(0x20, 6, 1, choffs);
    public uint ChOutputRight(int choffs) => Byte(0x20, 7, 1, choffs);
    public uint ChFeedback(int choffs) => Byte(0x20, 3, 3, choffs);
    public uint ChAlgorithm(int choffs) => Byte(0x20, 0, 3, choffs);
    public uint ChBlockFreq(int choffs) => Word(0x28, 0, 7, 0x30, 2, 6, choffs);
    public uint ChLfoPmSens(int choffs) => Byte(0x38, 4, 3, choffs);
    public uint ChLfoAmSens(int choffs) => Byte(0x38, 0, 2, choffs);

    // Per-operator registers
    public uint OpDetune(int opoffs) => Byte(0x40, 4, 3, opoffs);
    public uint OpMultiple(int opoffs) => Byte(0x40, 0, 4, opoffs);
    public uint OpTotalLevel(int opoffs) => Byte(0x60, 0, 7, opoffs);
    public uint OpKsr(int opoffs) => Byte(0x80, 6, 2, opoffs);
    public uint OpAttackRate(int opoffs) => Byte(0x80, 0, 5, opoffs);
    public uint OpLfoAmEnable(int opoffs) => Byte(0xa0, 7, 1, opoffs);
    public uint OpDecayRate(int opoffs) => Byte(0xa0, 0, 5, opoffs);
    public uint OpDetune2(int opoffs) => Byte(0xc0, 6, 2, opoffs);
    public uint OpSustainRate(int opoffs) => Byte(0xc0, 0, 5, opoffs);
    public uint OpSustainLevel(int opoffs) => Byte(0xe0, 4, 4, opoffs);
    public uint OpReleaseRate(int opoffs) => Byte(0xe0, 0, 4, opoffs);

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(regData);
        for (var i = 0; i < LfoWaveformLength; i++)
        {
            writer.Write(lfoWaveform[3, i]);
        }

        writer.Write(lfoCounter);
        writer.Write(noiseLfsr);
        writer.Write(noiseCounter);
        writer.Write(noiseState);
        writer.Write(lfoAm);
    }

    internal void LoadState(BinaryReader reader)
    {
        reader.ReadExactly(regData);
        for (var i = 0; i < LfoWaveformLength; i++)
        {
            lfoWaveform[3, i] = reader.ReadInt16();
        }

        lfoCounter = reader.ReadUInt32();
        noiseLfsr = reader.ReadUInt32();
        noiseCounter = reader.ReadByte();
        noiseState = reader.ReadByte();
        lfoAm = reader.ReadByte();
    }
}
