using Konamiman.Z80dotNet;

namespace Mz1500.Core.Io;

/// <summary>
/// Exposes the quick disk SIO interrupt request to the Z80dotNet CPU core as
/// an IM2 interrupt source. The status affected vector is placed on the data
/// bus when the request is acknowledged.
/// </summary>
public sealed class SioInterruptSource(Z80Sio sio) : IZ80InterruptSource
{
    /// <summary>Never pulsed: the SIO only issues maskable interrupts.</summary>
#pragma warning disable CS0067 // required by the interface, never raised
    public event EventHandler? NmiInterruptPulse;
#pragma warning restore CS0067

    public bool IntLineIsActive => sio.InterruptRequested;

    public byte? ValueOnDataBus => sio.InterruptVector;
}
