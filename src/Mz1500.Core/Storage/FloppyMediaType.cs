namespace Mz1500.Core.Storage;

/// <summary>
/// Media / drive type codes matching the D88 header byte at offset 0x1B.
/// </summary>
public enum FloppyMediaType : byte
{
    Media2D = 0x00,
    Media2DD = 0x10,
    Media2HD = 0x20,
    Media144 = 0x30,
    Unknown = 0xFF,
}

/// <summary>
/// Metadata describing one disk bank inside a D88-family container file.
/// </summary>
public sealed record FloppyBankInfo(
    int Index,
    string Name,
    FloppyMediaType MediaType,
    bool WriteProtected,
    long Offset,
    int Size);
