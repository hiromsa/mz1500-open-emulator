using Mz1500.Core.Sound.Fm;

namespace Mz1500.Core.Sound;

/// <summary>
/// The optional YM2151 (OPM) FM sound board of the MZ-1500 (ACZ-8BS1MZ).
/// The CPU accesses the chip through I/O ports 0708h (address) and 0709h
/// (data/status), like the Common Source Code Project MZ-1500 build this
/// emulator follows; the board is driven with a 4 MHz chip clock by default.
/// Synthesis uses the BSD-3-Clause ymfm OPM core (Copyright Aaron Giles).
/// Timers are advanced with sample granularity; a register write makes the
/// chip report the busy flag for 8 microseconds, exactly like the reference.
/// The IRQ output is raised as an event but is NOT wired to the CPU INT line
/// (the reference build leaves it unconnected as well).
/// </summary>
public sealed partial class Ym2151 : ISoundChip
{
    /// <summary>Reference chip clock of the CSP MZ-1500 build (X1 equivalent).</summary>
    public const int ReferenceClockHz = 4000000;

    /// <summary>Standard NTSC 3.58 MHz chip clock.</summary>
    public const int StandardClockHz = 3579545;

    private const int ChipClockFixedBits = 20;
    private const int VolumeFixedBits = 14;
    private const int VolumeUnity = 1 << VolumeFixedBits;

    private readonly OpmEngine opm = new();
    private readonly double cpuClockHz;
    private readonly long busyTStates;
    private readonly bool[] registerWritten = new bool[0x100];
    private readonly byte[] registerData = new byte[0x100];
    private readonly byte[] keyOnMasks = new byte[8];
    private byte address;
    private Func<long>? clockProvider;
    private int chipClockHz = ReferenceClockHz;
    private int sampleRateHz;
    private long chipClockAccum; // chip clocks in 1<<20 fixed point
    private long chipClocksPerSample; // ditto, per output sample
    private int nativeClockAccum; // remainder clocks within one 64-clock OPM sample
    private int prevLeft;
    private int prevRight;
    private int currLeft;
    private int currRight;
    private int volumeFixed = VolumeUnity;
    private long busyStartTState;
    private bool busy;
    private bool irq;

    /// <summary>Raised on every rising/falling edge of the chip IRQ output.</summary>
    public event Action<bool>? IrqChanged;

    /// <summary>Optional debug event raised when a YM2151 register is written (register, value).</summary>
    public event Action<byte, byte>? RegisterWritten;

    /// <summary>Whether the board is installed (ports respond, chip is mixed).</summary>
    public bool Enabled { get; set; } = true;

    public string Name => "YM2151 (OPM)";

    /// <summary>Current chip clock in Hz.</summary>
    public int ChipClockHz => chipClockHz;

    /// <summary>Busy period after a register write, in CPU T states (8 microseconds).</summary>
    public long BusyPeriodTStates => busyTStates;

    /// <summary>
    /// Sets the linear output volume (1.0 = full level, 0 = silent).
    /// </summary>
    public void SetOutputVolume(double gain) =>
        volumeFixed = (int)Math.Round(Math.Clamp(gain, 0.0, 1.0) * VolumeUnity);

    public Ym2151(double cpuClockHz)
    {
        this.cpuClockHz = cpuClockHz;
        busyTStates = (long)Math.Ceiling(cpuClockHz * 8.0 / 1_000_000.0); // reference: 8 microseconds
    }

    /// <summary>
    /// Provides the current CPU T state counter (used for the busy flag).
    /// The machine wires this after CPU construction.
    /// </summary>
    public void SetClockProvider(Func<long> provider) => clockProvider = provider;

    /// <summary>
    /// Changes the chip clock (e.g. 4 MHz reference vs 3.58 MHz standard).
    /// Pitch and timer rates change accordingly; running drivers must
    /// reprogram the sound (like changing the crystal on real hardware).
    /// </summary>
    public bool SetChipClock(int clockHz)
    {
        if (clockHz <= 0)
        {
            return false;
        }

        chipClockHz = clockHz;
        if (sampleRateHz > 0)
        {
            chipClocksPerSample = ComputeChipClocksPerSample(clockHz, sampleRateHz);
        }

        return true;
    }
}
