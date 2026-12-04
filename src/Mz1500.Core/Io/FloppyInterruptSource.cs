using Konamiman.Z80dotNet;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Io;

/// <summary>
/// Exposes the MZ-1E05 floppy disk interface DRQ interrupt request to the Z80dotNet
/// CPU core when enabled via port DFh. Reading <see cref="ValueOnDataBus"/>
/// acknowledges and clears the latched request.
/// </summary>
public sealed class FloppyInterruptSource(FloppyDiskInterface floppyInterface) : IZ80InterruptSource
{
    /// <summary>Never pulsed: the floppy interface only issues maskable interrupts.</summary>
#pragma warning disable CS0067 // required by the interface, never raised
    public event EventHandler? NmiInterruptPulse;
#pragma warning restore CS0067

    public bool IntLineIsActive => floppyInterface.InterruptRequested;

    public byte? ValueOnDataBus
    {
        get
        {
            floppyInterface.AcknowledgeInterrupt();
            return null;
        }
    }
}
