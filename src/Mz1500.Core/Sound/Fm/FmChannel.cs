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

namespace Mz1500.Core.Sound.Fm;

/// <summary>4-operator OPM channel ported from fm_channel in ymfm_fm.ipp.</summary>
internal sealed class FmChannel(OpmRegisters regs, int choffs)
{
    private readonly OpmRegisters regs = regs;
    private readonly int choffs = choffs;
    private readonly FmOperator[] operators = new FmOperator[4];
    private short feedback0;
    private short feedback1;
    private short feedbackIn;

    public void Assign(int index, FmOperator op)
    {
        operators[index] = op;
        op.SetChoffs(choffs);
    }

    public void Reset()
    {
        feedback0 = 0;
        feedback1 = 0;
        feedbackIn = 0;
    }

    public void KeyOnOff(uint states, KeyOnType type)
    {
        for (var opnum = 0; opnum < 4; opnum++)
        {
            operators[opnum].KeyOnOff(YmfmHelpers.Bitfield(states, opnum), type);
        }
    }

    public bool Prepare()
    {
        var activeMask = 0;
        for (var opnum = 0; opnum < 4; opnum++)
        {
            if (operators[opnum].Prepare())
            {
                activeMask |= 1 << opnum;
            }
        }

        return activeMask != 0;
    }

    public void Clock(uint envCounter, int lfoRawPm)
    {
        feedback0 = feedback1;
        feedback1 = feedbackIn;

        for (var opnum = 0; opnum < 4; opnum++)
        {
            operators[opnum].Clock(envCounter, lfoRawPm);
        }
    }

    public void Output4Op(ref int outputLeft, ref int outputRight)
    {
        var amOffset = regs.LfoAmOffset(choffs);

        var opmod = 0;
        var feedback = regs.ChFeedback(choffs);
        if (feedback != 0)
        {
            opmod = (feedback0 + feedback1) >> (int)(10 - feedback);
        }

        var op1Value = feedbackIn = (short)operators[0].ComputeVolume((uint)((int)operators[0].Phase() + opmod), amOffset);

        if (regs.ChOutputAny(choffs) == 0)
        {
            return;
        }

        uint algorithmOps = FmTables.AlgorithmOps[regs.ChAlgorithm(choffs)];

        Span<short> opout = stackalloc short[8];
        opout[0] = 0;
        opout[1] = op1Value;

        opmod = opout[(int)YmfmHelpers.Bitfield(algorithmOps, 0, 1)] >> 1;
        opout[2] = (short)operators[1].ComputeVolume((uint)((int)operators[1].Phase() + opmod), amOffset);
        opout[5] = (short)(opout[1] + opout[2]);

        opmod = opout[(int)YmfmHelpers.Bitfield(algorithmOps, 1, 3)] >> 1;
        opout[3] = (short)operators[2].ComputeVolume((uint)((int)operators[2].Phase() + opmod), amOffset);
        opout[6] = (short)(opout[1] + opout[3]);
        opout[7] = (short)(opout[2] + opout[3]);

        int result;
        if (regs.NoiseEnable() != 0 && choffs == 7)
        {
            result = operators[3].ComputeNoiseVolume(amOffset);
        }
        else
        {
            opmod = opout[(int)YmfmHelpers.Bitfield(algorithmOps, 4, 3)] >> 1;
            result = operators[3].ComputeVolume((uint)((int)operators[3].Phase() + opmod), amOffset);
        }

        const int clipMax = 32767;
        const int clipMin = -clipMax - 1;
        if (YmfmHelpers.Bitfield(algorithmOps, 7) != 0)
        {
            result = YmfmHelpers.Clamp(result + opout[1], clipMin, clipMax);
        }

        if (YmfmHelpers.Bitfield(algorithmOps, 8) != 0)
        {
            result = YmfmHelpers.Clamp(result + opout[2], clipMin, clipMax);
        }

        if (YmfmHelpers.Bitfield(algorithmOps, 9) != 0)
        {
            result = YmfmHelpers.Clamp(result + opout[3], clipMin, clipMax);
        }

        if (regs.ChOutputLeft(choffs) != 0)
        {
            outputLeft += result;
        }

        if (regs.ChOutputRight(choffs) != 0)
        {
            outputRight += result;
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(feedback0);
        writer.Write(feedback1);
        writer.Write(feedbackIn);
    }

    internal void LoadState(BinaryReader reader)
    {
        feedback0 = reader.ReadInt16();
        feedback1 = reader.ReadInt16();
        feedbackIn = reader.ReadInt16();
    }
}
