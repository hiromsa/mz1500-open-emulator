using Konamiman.Z80dotNet;

namespace Mz1500.Core.Io;

/// <summary>
/// The direct Z80 interrupt line of the MZ-1500: the 8253 channel 2 output
/// ANDed with the 8255 port C bit 2 gate (reference implementation:
/// "8253:OUT#2 (N)AND 8255:PC2 -&gt; Z80:INT"). The line carries no vector;
/// software that keeps the monitor's IM1 setting (e.g. PACMAN) is serviced
/// through RST 38h, which jumps to the RAM hook at 1038h.
/// </summary>
public sealed class TimerInterruptSource(Func<bool> intLineActive) : IZ80InterruptSource
{
    /// <summary>Never pulsed: the timer line only issues maskable interrupts.</summary>
    #pragma warning disable CS0067 // required by the interface, never raised
    public event EventHandler? NmiInterruptPulse;
    #pragma warning restore CS0067

    public bool IntLineIsActive => intLineActive();

    /// <summary>No vector is driven onto the bus: the gate output feeds /INT directly.</summary>
    public byte? ValueOnDataBus => null;
}
