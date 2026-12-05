using Mz1500.Core.Io;

namespace Mz1500.Core.Storage;

/// <summary>
/// MZ-1E05 floppy disk interface board (I/O ports D8h-DFh) bridging the Z80 bus
/// and the <see cref="Mb8876Fdc"/> controller:
/// D8h-DBh forward to the FDC; DCh selects drive &amp; motor spin-up/down timers;
/// DDh selects side (passes bit0 directly to match standard MZ-1500 D88 images,
/// CSP mz700/floppy.cpp, and MZDiskExplorer: EXT.ROM FFh -> H=1, FEh -> H=0);
/// DEh switches MFM/FM density; DFh enables DRQ interrupts.
/// </summary>
public sealed class FloppyDiskInterface : IIoPortDevice
{
    private const double MotorOnDelaySeconds = 0.56;
    private const double MotorOffDelaySeconds = 1.50;

    private readonly Mb8876Fdc fdc;
    private readonly double cpuClockHz;

    private Func<double>? clockProvider;
    private double currentT;
    private double motorEventT = -1.0;
    private bool pendingMotorOn;

    private byte prevDc;
    private bool motorOn;
    private bool irqEnabled;
    private bool interruptRequested;

    /// <summary>When false, ports D8h-DFh behave as unpopulated open bus (FFh).</summary>
    public bool Enabled { get; set; } = true;

    public FloppyDiskInterface(Mb8876Fdc fdc, double cpuClockHz)
    {
        this.fdc = fdc;
        this.cpuClockHz = cpuClockHz;
        this.fdc.DrqChanged += active =>
        {
            if (active && irqEnabled)
            {
                interruptRequested = true;
            }
        };
    }

    /// <summary>True while a DRQ-triggered CPU interrupt is pending.</summary>
    public bool InterruptRequested => interruptRequested;

    /// <summary>True while the interface motor latch is on.</summary>
    public bool IsMotorOn => motorOn;

    /// <summary>True while DRQ interrupts are enabled via port DFh.</summary>
    public bool IsIrqEnabled => irqEnabled;

    /// <summary>Provides the live CPU T-state counter for scheduling motor timers accurately.</summary>
    public void SetClockProvider(Func<double> provider) => clockProvider = provider;

    /// <summary>Clears the pending interrupt latch when acknowledged by the CPU.</summary>
    public void AcknowledgeInterrupt() => interruptRequested = false;

    /// <summary>Resets interface latches and timers (inserted disk images are kept).</summary>
    public void Reset()
    {
        prevDc = 0;
        motorOn = false;
        irqEnabled = false;
        interruptRequested = false;
        motorEventT = -1.0;
        pendingMotorOn = false;
        currentT = 0;
        fdc.SetMotor(false);
        fdc.Reset();
    }

    /// <summary>Processes pending motor spin-up/down timer events up to the given T state.</summary>
    public void AdvanceTo(double tState)
    {
        if (!Enabled)
        {
            motorEventT = -1.0;
            currentT = tState;
            return;
        }

        if (motorEventT >= 0 && motorEventT <= tState)
        {
            currentT = motorEventT;
            motorEventT = -1.0;
            motorOn = pendingMotorOn;
            fdc.SetMotor(motorOn);
        }

        currentT = tState;
    }

    public bool HandlesPort(int address) => Enabled && address is >= 0xD8 and <= 0xDF;

    public byte ReadPort(int address)
    {
        if (!Enabled)
        {
            return 0xFF;
        }

        if (address is >= 0xD8 and <= 0xDB)
        {
            return fdc.ReadRegister(address & 3);
        }

        return 0xFF;
    }

    public void WritePort(int address, byte value)
    {
        if (!Enabled)
        {
            return;
        }

        switch (address)
        {
            case >= 0xD8 and <= 0xDB:
                fdc.WriteRegister(address & 3, value);
                break;

            case 0xDC:
                if ((value & 0x04) != 0)
                {
                    fdc.SelectDrive(value & 0x03);
                }

                var wasMotorBit = (prevDc & 0x80) != 0;
                var isMotorBit = (value & 0x80) != 0;
                if (!wasMotorBit && isMotorBit)
                {
                    motorEventT = -1.0;
                    if (!motorOn)
                    {
                        pendingMotorOn = true;
                        motorEventT = GetNowT() + MotorOnDelaySeconds * cpuClockHz;
                    }
                }
                else if (wasMotorBit && !isMotorBit)
                {
                    motorEventT = -1.0;
                    if (motorOn)
                    {
                        pendingMotorOn = false;
                        motorEventT = GetNowT() + MotorOffDelaySeconds * cpuClockHz;
                    }
                }

                prevDc = value;
                break;

            case 0xDD:
                // Standard MZ-1500 .d88 images (CSP mz1500.exe & MZDiskExplorer) store logical Side 0 at H=1
                // and logical Side 1 at H=0, so pass bit0 directly (EXT.ROM outputs FFh for Side 0 -> H=1).
                fdc.SelectSide(value & 0x01);
                break;

            case 0xDE:
            {
                var mfm = (value & 0x01) == 0;
                for (var drive = 0; drive < Mb8876Fdc.MaxDrive; drive++)
                {
                    fdc.SetDriveMfm(drive, mfm);
                }

                break;
            }

            case 0xDF:
                irqEnabled = (value & 0x01) != 0;
                if (!irqEnabled)
                {
                    interruptRequested = false;
                }

                break;
        }
    }

    private double GetNowT() => clockProvider is not null ? Math.Max(currentT, clockProvider()) : currentT;

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(Enabled);
        writer.Write(currentT);
        writer.Write(motorEventT);
        writer.Write(pendingMotorOn);
        writer.Write(prevDc);
        writer.Write(motorOn);
        writer.Write(irqEnabled);
        writer.Write(interruptRequested);
    }

    internal void LoadState(BinaryReader reader)
    {
        Enabled = reader.ReadBoolean();
        currentT = reader.ReadDouble();
        motorEventT = reader.ReadDouble();
        pendingMotorOn = reader.ReadBoolean();
        prevDc = reader.ReadByte();
        motorOn = reader.ReadBoolean();
        irqEnabled = reader.ReadBoolean();
        interruptRequested = reader.ReadBoolean();
    }
}
