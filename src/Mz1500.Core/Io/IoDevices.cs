namespace Mz1500.Core.Io;

/// <summary>
/// A device attached to the Z80 I/O port space (addresses 0-255, accessed by IN/OUT instructions).
/// </summary>
public interface IIoPortDevice
{
    /// <summary>Returns true if this device responds to the given port address.</summary>
    bool HandlesPort(int address);

    /// <summary>Reads from the given port address (IN instruction).</summary>
    byte ReadPort(int address);

    /// <summary>Writes to the given port address (OUT instruction).</summary>
    void WritePort(int address, byte value);
}

/// <summary>
/// A device attached to the memory mapped I/O area (E000h-E00Fh) of the MZ-1500.
/// </summary>
public interface IMemoryMappedDevice
{
    /// <summary>Returns true if this device responds to the given address.</summary>
    bool HandlesAddress(int address);

    /// <summary>Reads from the given address.</summary>
    byte Read(int address);

    /// <summary>Writes to the given address.</summary>
    void Write(int address, byte value);
}
