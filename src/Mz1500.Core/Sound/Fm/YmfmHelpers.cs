// BSD 3-Clause License
//
// Copyright (c) 2021, Aaron Giles
// All rights reserved.
//
// Ported to C# for Mz1500.Core from ymfm (ymfm.h / ymfm_fm.h).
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

using System.Numerics;
using System.Runtime.CompilerServices;

namespace Mz1500.Core.Sound.Fm;

/// <summary>Envelope generator states (OPM uses Attack..Release).</summary>
internal enum EnvelopeState : uint
{
    Attack = 1,
    Decay = 2,
    Sustain = 3,
    Release = 4,
}

/// <summary>Key-on source flags; effective key-on is the OR of all sources.</summary>
internal enum KeyOnType
{
    Normal = 0,
    Csm = 2,
}

/// <summary>Cached per-operator data computed at prepare time.</summary>
internal struct OpDataCache
{
    /// <summary>Sentinel indicating phase step must be recomputed every sample for PM LFO.</summary>
    public const uint PhaseStepDynamic = 1;

    public ushort[] Waveform;
    public uint PhaseStep;
    public uint TotalLevel;
    public uint BlockFreq;
    public int Detune;
    public uint Multiple;
    public uint EgSustain;
    public uint EgRateAttack;
    public uint EgRateDecay;
    public uint EgRateSustain;
    public uint EgRateRelease;

    public readonly uint GetEgRate(EnvelopeState state) => state switch
    {
        EnvelopeState.Attack => EgRateAttack,
        EnvelopeState.Decay => EgRateDecay,
        EnvelopeState.Sustain => EgRateSustain,
        _ => EgRateRelease,
    };
}

/// <summary>Global bitfield, clamping and YM3012 DAC floating-point helpers from ymfm.h.</summary>
internal static class YmfmHelpers
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Bitfield(uint value, int start, int length = 1) =>
        (value >> start) & ((1u << length) - 1u);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Clamp(int value, int minVal, int maxVal)
    {
        if (value < minVal)
        {
            return minVal;
        }

        if (value > maxVal)
        {
            return maxVal;
        }

        return value;
    }

    /// <summary>
    /// Simulates truncation through the YM3012 external DAC 3.10 floating-point
    /// representation (roundtrip_fp in ymfm.h).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int RoundtripFp(int value)
    {
        if (value < -32768)
        {
            return -32768;
        }

        if (value > 32767)
        {
            return 32767;
        }

        var scanValue = value ^ (value >> 31);
        var leadingZeros = BitOperations.LeadingZeroCount((uint)(scanValue << 17));
        var exponent = Math.Max(7 - leadingZeros, 1);
        var mask = (1 << (exponent - 1)) - 1;
        return value & ~mask;
    }
}
