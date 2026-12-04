using Konamiman.Z80dotNet;

namespace Mz1500.Core.Io;

/// <summary>
/// Exposes the Z80 PIO interrupt request to the Z80dotNet CPU core as an IM2
/// interrupt source. Reading the vector acknowledges the request and clears it;
/// the request is raised again when a monitored port line changes next.
/// </summary>
public sealed class PioInterruptSource(Z80Pio pio) : IZ80InterruptSource
{
    /// <summary>Never pulsed: the PIO only issues maskable interrupts.</summary>
#pragma warning disable CS0067 // required by the interface, never raised
    public event EventHandler? NmiInterruptPulse;
#pragma warning restore CS0067

    public bool IntLineIsActive => pio.InterruptRequested;

    public byte? ValueOnDataBus => pio.AcknowledgeInterrupt();
}
