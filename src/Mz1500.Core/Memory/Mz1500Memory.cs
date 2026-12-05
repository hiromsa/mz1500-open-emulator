using Mz1500.Core.State;

namespace Mz1500.Core.Memory;

/// <summary>
/// The complete memory system of the MZ-1500: main RAM, ROM images, VRAM and PCG RAM,
/// including the bank switching logic performed by OUT to ports E0h-E6h.
/// </summary>
public sealed class Mz1500Memory
{
    public const int RamSize = 0x10000;
    public const int IplRomSize = 0x1000;
    public const int ExtRomSize = 0x2000;
    public const int FontRomSize = 0x1000;
    public const int VramSize = 0x1000;
    public const int PcgRamSize = 0x6000; // 8 KB per color plane (B, R, G)

    /// <summary>Size of one PCG color plane.</summary>
    public const int PcgPlaneSize = 0x2000;

    private readonly byte[] ram = new byte[RamSize];
    private readonly byte[] iplRom = new byte[IplRomSize];
    private readonly byte[] extRom = new byte[ExtRomSize];
    private readonly byte[] fontRom = new byte[FontRomSize];
    private readonly byte[] vram = new byte[VramSize];
    private readonly byte[] pcgRam = new byte[PcgRamSize];

    /// <summary>Current bank mapping flags.</summary>
    public MemoryBankFlags Banks { get; private set; }

    /// <summary>PCG plane selection written to port E5h (bits 0-1: 1=B, 2=R, 3=G).</summary>
    public int PcgBank { get; private set; }

    /// <summary>Text VRAM (4 KB) mapped at D000h-DFFFh.</summary>
    public byte[] Vram => vram;

    /// <summary>Character generator ROM (4 KB, 512 characters).</summary>
    public byte[] FontRom => fontRom;

    /// <summary>PCG RAM (24 KB, 3 color planes of 8 KB).</summary>
    public byte[] PcgRam => pcgRam;

    /// <summary>Main RAM (64 KB).</summary>
    public byte[] Ram => ram;

    /// <summary>
    /// Resets the memory system. After reset the monitor ROM is mapped at 0000h-0FFFh and
    /// VRAM / EXT ROM are mapped at D000h-FFFFh (same state as OUT to E2h + E3h).
    /// </summary>
    public void Reset()
    {
        Banks = MemoryBankFlags.MonitorLow | MemoryBankFlags.MonitorHigh;
        PcgBank = 0;
        Array.Clear(ram, 0, ram.Length);
        Array.Clear(vram, 0, vram.Length);
        Array.Clear(pcgRam, 0, pcgRam.Length);

        // Initial color attribute of the text screen (white on blue).
        Array.Fill(vram, (byte)0x71, 0x800, 0x400);
    }

    /// <summary>Loads the IPL (monitor) ROM image (4 KB expected).</summary>
    public void LoadIplRom(byte[] data) => LoadImage(iplRom, data, fillValue: 0xFF);

    /// <summary>Loads the character generator (font) ROM image (4 KB expected).</summary>
    public void LoadFontRom(byte[] data) => LoadImage(fontRom, data, fillValue: 0x00);

    /// <summary>
    /// Loads the EXT ROM image. A 6 KB image is mapped at E800h (loaded into the upper
    /// part of the 8 KB area), an 8 KB image is mapped at E000h.
    /// </summary>
    public void LoadExtRom(byte[] data)
    {
        Array.Fill(extRom, (byte)0xFF);
        if (data.Length == 0x1800)
        {
            Array.Copy(data, 0, extRom, 0x800, 0x1800);
        }
        else if (data.Length > 0)
        {
            Array.Copy(data, 0, extRom, 0, Math.Min(data.Length, ExtRomSize));
        }
    }

    private static void LoadImage(byte[] destination, byte[] data, byte fillValue)
    {
        Array.Fill(destination, fillValue);
        if (data.Length > 0)
        {
            Array.Copy(data, 0, destination, 0, Math.Min(data.Length, destination.Length));
        }
    }

    /// <summary>Reads a byte from the currently mapped memory at the given 16 bit address.</summary>
    public byte Read(int address)
    {
        address &= 0xFFFF;
        return address switch
        {
            < 0x1000 => (Banks & MemoryBankFlags.MonitorLow) != 0
                ? iplRom[address]
                : ram[address],
            < 0xD000 => ram[address],
            < 0xF000 => ReadHighArea(address),
            _ => (Banks & MemoryBankFlags.Pcg) != 0
                ? (byte)0xFF
                : (Banks & MemoryBankFlags.MonitorHigh) != 0
                    ? extRom[address - 0xE000]
                    : ram[address],
        };
    }

    /// <summary>Optional debug hook: invoked on every CPU write with (address, value).</summary>
    public Action<int, byte>? WriteWatch;

    /// <summary>Writes a byte to the currently mapped memory at the given 16 bit address.</summary>
    public void Write(int address, byte value)
    {
        address &= 0xFFFF;
        WriteWatch?.Invoke(address, value);
        switch (address)
        {
            case < 0x1000:
                if ((Banks & MemoryBankFlags.MonitorLow) == 0)
                {
                    ram[address] = value;
                }

                break;
            case < 0xD000:
                ram[address] = value;
                break;
            case < 0xF000:
                WriteHighArea(address, value);
                break;
            default:
                if ((Banks & MemoryBankFlags.Pcg) == 0 && (Banks & MemoryBankFlags.MonitorHigh) == 0)
                {
                    ram[address] = value;
                }

                break;
        }
    }

    private byte ReadHighArea(int address)
    {
        if ((Banks & MemoryBankFlags.Pcg) != 0)
        {
            if (PcgBank != 0)
            {
                // One color plane of the PCG RAM is mapped at D000h-EFFFh.
                return pcgRam[((PcgBank & 3) - 1) * PcgPlaneSize + (address - 0xD000)];
            }

            // The CG ROM is readable (twice) through D000h-EFFFh.
            return fontRom[address & 0xFFF];
        }

        if ((Banks & MemoryBankFlags.MonitorHigh) != 0)
        {
            if (address < 0xE000)
            {
                return vram[address - 0xD000];
            }

            // E010h-EFFFh reads the EXT ROM; E000h-E00Fh is handled by the memory bus (MMIO).
            return extRom[address - 0xE000];
        }

        return ram[address];
    }

    private void WriteHighArea(int address, byte value)
    {
        WriteWatch?.Invoke(address, value);   // PCG 窓中の書込も --watch-write の対象にする
        if ((Banks & MemoryBankFlags.Pcg) != 0)
        {
            if (PcgBank != 0)
            {
                pcgRam[((PcgBank & 3) - 1) * PcgPlaneSize + (address - 0xD000)] = value;
            }

            return;
        }

        if ((Banks & MemoryBankFlags.MonitorHigh) != 0)
        {
            if (address < 0xE000)
            {
                vram[address - 0xD000] = value;
            }

            return;
        }

        ram[address] = value;
    }

    /// <summary>
    /// Handles an OUT instruction to the bank switching ports E0h-E6h.
    /// The written data is ignored except for port E5h (PCG plane selection).
    /// </summary>
    public void WriteControlPort(int port, byte value)
    {
        switch (port)
        {
            case 0xE0: // 0000h-0FFFh -> main RAM
                Banks &= ~MemoryBankFlags.MonitorLow;
                break;
            case 0xE1: // D000h-FFFFh -> main RAM
                Banks &= ~MemoryBankFlags.MonitorHigh;
                break;
            case 0xE2: // 0000h-0FFFh -> monitor ROM
                Banks |= MemoryBankFlags.MonitorLow;
                break;
            case 0xE3: // D000h-FFFFh -> VRAM & I/O area
                Banks |= MemoryBankFlags.MonitorHigh;
                break;
            case 0xE4: // dictionary ROM mode: same mapping as E2h + E3h, PCG off
                Banks |= MemoryBankFlags.MonitorLow | MemoryBankFlags.MonitorHigh;
                Banks &= ~MemoryBankFlags.Pcg;
                break;
            case 0xE5: // PCG RAM mapped at D000h-EFFFh
                Banks |= MemoryBankFlags.Pcg;
                PcgBank = value;
                break;
            case 0xE6: // PCG RAM unmapped
                Banks &= ~MemoryBankFlags.Pcg;
                break;
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write((int)Banks);
        writer.Write(PcgBank);
        writer.Write(ram);
        writer.Write(vram);
        writer.Write(pcgRam);
    }

    internal void LoadState(BinaryReader reader)
    {
        Banks = (MemoryBankFlags)reader.ReadInt32();
        PcgBank = reader.ReadInt32();
        reader.ReadExactly(ram);
        reader.ReadExactly(vram);
        reader.ReadExactly(pcgRam);
    }
}
