namespace Mz1500.Core.Memory;

/// <summary>
/// Memory bank mapping flags of the MZ-1500, controlled by OUT to ports E0h-E6h.
/// </summary>
[Flags]
public enum MemoryBankFlags
{
    /// <summary>No bank mapped.</summary>
    None = 0,

    /// <summary>0000h-0FFFh is mapped to the monitor (IPL) ROM. Set by OUT E2h, cleared by OUT E0h.</summary>
    MonitorLow = 0x01,

    /// <summary>D000h-FFFFh is mapped to VRAM / memory mapped I/O / EXT ROM. Set by OUT E3h, cleared by OUT E1h.</summary>
    MonitorHigh = 0x02,

    /// <summary>PCG RAM (or CG ROM) is mapped at D000h-EFFFh. Set by OUT E5h, cleared by OUT E6h.</summary>
    Pcg = 0x20,
}
