using Mz1500.Core.Cpu;
using Mz1500.Core.Memory;

namespace Mz1500.Core.Video;

/// <summary>
/// Emulates the CPU wait states caused by the video memory bus arbitration:
/// while the CRTC reads the text VRAM or PCG RAM during the display part of
/// a scanline, a CPU access to the same memory stalls the CPU until the
/// horizontal blanking period releases the bus (reference implementation
/// memory.cpp: the WAIT line is asserted on the access and released by the
/// EVENT_BLANK_S / EVENT_BLANK_PCG line events). Accesses to the monitor
/// ROM at 0000h-0FFFh always consume one extra clock (read_data8w).
/// </summary>
public sealed class VideoWaitController(Mz1500Memory memory)
{
    private Z80Cpu? cpu;
    private long vramReleaseTStates;
    private long pcgReleaseTStates;

    /// <summary>Clock within a scanline at which the text VRAM bus is released (H-BLANK start).</summary>
    public const int VramReleaseClock = 160;

    /// <summary>Clock at which the PCG bus is released (five clocks after the H-BLANK start).</summary>
    public const int PcgReleaseClock = VramReleaseClock + 5;

    /// <summary>Attaches the CPU whose T state counter receives the waits.</summary>
    public void AttachCpu(Z80Cpu cpu) => this.cpu = cpu;

    /// <summary>Sets the wait release targets for the scanline starting at the given T state.</summary>
    public void BeginScanline(long lineStartTStates)
    {
        vramReleaseTStates = lineStartTStates + VramReleaseClock;
        pcgReleaseTStates = lineStartTStates + PcgReleaseClock;
    }

    /// <summary>Charges the bus arbitration waits for a CPU access to the given address.</summary>
    public void OnMemoryAccess(int address)
    {
        if (cpu is null)
        {
            return;
        }

        // Text VRAM (monitor high bank) and PCG RAM stall the CPU until the
        // horizontal blanking period releases the video bus. The release
        // targets are in the past while blanking, so the access is free then.
        var banks = memory.Banks;
        if ((banks & MemoryBankFlags.Pcg) != 0)
        {
            if (address is >= 0xD000 and <= 0xEFFF)
            {
                StallUntil(pcgReleaseTStates);
            }
        }
        else if ((banks & MemoryBankFlags.MonitorHigh) != 0 && address is >= 0xD000 and <= 0xDFFF)
        {
            StallUntil(vramReleaseTStates);
        }

        // Monitor ROM at 0000h-0FFFh: one wait clock on every access.
        if (address < 0x1000 && (banks & MemoryBankFlags.MonitorLow) != 0)
        {
            cpu.AddTStates(1);
        }
    }

    private void StallUntil(long target)
    {
        var elapsed = cpu!.TStatesElapsed;
        if (elapsed < target)
        {
            cpu.AddTStates(target - elapsed);
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(vramReleaseTStates);
        writer.Write(pcgReleaseTStates);
    }

    internal void LoadState(BinaryReader writer)
    {
        vramReleaseTStates = writer.ReadInt64();
        pcgReleaseTStates = writer.ReadInt64();
    }
}
