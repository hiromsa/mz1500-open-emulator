// BSD 3-Clause License
//
// Copyright (c) 2021, Aaron Giles
// All rights reserved.
//
// Ported to C# for Mz1500.Core from ymfm (ymfm_fm.h / ymfm_fm.ipp).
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

namespace Mz1500.Core.Sound.Fm;

/// <summary>OPM FM operator (slot) ported from fm_operator in ymfm_fm.ipp.</summary>
internal sealed class FmOperator(OpmRegisters regs, int opoffs)
{
    private const uint EgQuiet = 0x380;

    private readonly OpmRegisters regs = regs;
    private readonly int opoffs = opoffs;

    private int choffs;
    private uint phase;
    private ushort envAttenuation = 0x3ff;
    private EnvelopeState envState = EnvelopeState.Release;
    private byte keyState;
    private byte keyOnLive;
    private OpDataCache cache;

    public void SetChoffs(int value) => choffs = value;

    public void Reset()
    {
        phase = 0;
        envAttenuation = 0x3ff;
        envState = EnvelopeState.Release;
        keyState = 0;
        keyOnLive = 0;
    }

    public bool Prepare()
    {
        regs.CacheOperatorData(choffs, opoffs, ref cache);

        ClockKeyState(keyOnLive != 0 ? 1u : 0u);
        keyOnLive &= unchecked((byte)~(1 << (int)KeyOnType.Csm));

        return envState != EnvelopeState.Release || envAttenuation < EgQuiet;
    }

    public void Clock(uint envCounter, int lfoRawPm)
    {
        if (YmfmHelpers.Bitfield(envCounter, 0, 2) == 0)
        {
            ClockEnvelope(envCounter >> 2);
        }

        ClockPhase(lfoRawPm);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Phase() => phase >> 10;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ComputeVolume(uint modPhase, uint amOffset)
    {
        if (envAttenuation > EgQuiet)
        {
            return 0;
        }

        uint sinAttenuation = cache.Waveform[modPhase & (OpmRegisters.WaveformLength - 1)];
        var envAtten = EnvelopeAttenuation(amOffset) << 2;
        var result = (int)FmTables.AttenuationToVolume((sinAttenuation & 0x7fffu) + envAtten);
        return YmfmHelpers.Bitfield(sinAttenuation, 15) != 0 ? -result : result;
    }

    public int ComputeNoiseVolume(uint amOffset)
    {
        var result = (int)((EnvelopeAttenuation(amOffset) ^ 0x3ffu) << 1);
        return YmfmHelpers.Bitfield(regs.NoiseState, 0) != 0 ? -result : result;
    }

    public void KeyOnOff(uint on, KeyOnType type)
    {
        var bit = 1 << (int)type;
        keyOnLive = (byte)((keyOnLive & ~bit) | ((int)YmfmHelpers.Bitfield(on, 0) << (int)type));
    }

    private void StartAttack()
    {
        if (envState == EnvelopeState.Attack)
        {
            return;
        }

        envState = EnvelopeState.Attack;
        phase = 0;

        if (cache.EgRateAttack >= 62)
        {
            envAttenuation = 0;
        }
    }

    private void StartRelease()
    {
        if (envState >= EnvelopeState.Release)
        {
            return;
        }

        envState = EnvelopeState.Release;
    }

    private void ClockKeyState(uint nextKeyState)
    {
        if ((nextKeyState ^ keyState) != 0)
        {
            keyState = (byte)nextKeyState;
            if (nextKeyState != 0)
            {
                StartAttack();
            }
            else
            {
                StartRelease();
            }
        }
    }

    private void ClockEnvelope(uint envCounter)
    {
        if (envState == EnvelopeState.Attack && envAttenuation == 0)
        {
            envState = EnvelopeState.Decay;
        }

        if (envState == EnvelopeState.Decay && envAttenuation >= cache.EgSustain)
        {
            envState = EnvelopeState.Sustain;
        }

        var rate = cache.GetEgRate(envState);
        var rateShift = (int)(rate >> 2);
        envCounter <<= rateShift;

        if (YmfmHelpers.Bitfield(envCounter, 0, 11) != 0)
        {
            return;
        }

        var relevantBits = YmfmHelpers.Bitfield(envCounter, rateShift <= 11 ? 11 : rateShift, 3);
        var increment = FmTables.AttenuationIncrement(rate, relevantBits);

        if (envState == EnvelopeState.Attack)
        {
            if (rate < 62)
            {
                envAttenuation = (ushort)(envAttenuation + ((~envAttenuation * (int)increment) >> 4));
            }
        }
        else
        {
            envAttenuation = (ushort)(envAttenuation + increment);
            if (envAttenuation >= 0x400)
            {
                envAttenuation = 0x3ff;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ClockPhase(int lfoRawPm)
    {
        var phaseStep = cache.PhaseStep;
        if (phaseStep == OpDataCache.PhaseStepDynamic)
        {
            phaseStep = regs.ComputePhaseStep(choffs, opoffs, in cache, lfoRawPm);
        }

        phase += phaseStep;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint EnvelopeAttenuation(uint amOffset)
    {
        uint result = envAttenuation;
        if (regs.OpLfoAmEnable(opoffs) != 0)
        {
            result += amOffset;
        }

        result += cache.TotalLevel;
        return Math.Min(result, 0x3ffu);
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(choffs);
        writer.Write(phase);
        writer.Write(envAttenuation);
        writer.Write((byte)envState);
        writer.Write(keyState);
        writer.Write(keyOnLive);
    }

    internal void LoadState(BinaryReader reader)
    {
        choffs = reader.ReadInt32();
        phase = reader.ReadUInt32();
        envAttenuation = reader.ReadUInt16();
        envState = (EnvelopeState)reader.ReadByte();
        keyState = reader.ReadByte();
        keyOnLive = reader.ReadByte();
        regs.CacheOperatorData(choffs, opoffs, ref cache);
    }
}
