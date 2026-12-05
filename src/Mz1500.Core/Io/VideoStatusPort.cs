namespace Mz1500.Core.Io;

/// <summary>
/// Status port at E008h. Bit 7 reads the H-BLANK state (0 while blanking),
/// bit 0 reads the tempo signal, the remaining bits are connected to the
/// PWM joystick ports (no joystick connected: fixed 0111 1110b).
/// Writing the port sets the gate input of 8253 channel 0 (the BEEP timer):
/// bit 0 = 0 stops the counter with its output held high (silence),
/// bit 0 = 1 restarts it (reference memory.cpp: SIG_I8253_GATE_0). The upper
/// bits would address the optional YM2151 sound module (not implemented).
/// </summary>
public sealed class VideoStatusPort : IMemoryMappedDevice
{
    /// <summary>Raised when the gate of 8253 channel 0 is written (bit 0 of the value).</summary>
    public event Action<bool>? Gate0Changed;

    /// <summary>Current H-BLANK state; set by the machine on each scanline boundary.</summary>
    public bool HBlank { get; set; }

    /// <summary>Current tempo signal state (about 32 Hz square wave); set by the machine.</summary>
    public bool Tempo { get; set; }

    public bool HandlesAddress(int address) => address == 0xE008;

    public byte Read(int address)
    {
        // Bit 7: 0 during H-BLANK, 1 during display. Bit 0: tempo. Bits 1-6: joystick.
        return (byte)((HBlank ? 0 : 0x80) | (Tempo ? 1 : 0) | 0x7E);
    }

    public void Write(int address, byte value)
    {
        // Bit 0 gates the 8253 channel 0 counter (BEEP enable).
        Gate0Changed?.Invoke((value & 0x01) != 0);
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(HBlank);
        writer.Write(Tempo);
    }

    internal void LoadState(BinaryReader reader)
    {
        HBlank = reader.ReadBoolean();
        Tempo = reader.ReadBoolean();
    }
}
