namespace Mz1500.Core.Storage;

/// <summary>
/// MB8876 floppy disk controller (WD177x / MB8877 family with inverted data bus),
/// ported from the Common Source Code Project (mb8877.cpp with HAS_MB8876).
/// Scheduled seek, sector search, DRQ byte transfer and data-lost events are
/// driven in T states via <see cref="AdvanceTo"/>.
/// </summary>
public sealed class Mb8876Fdc
{
    public const int MaxDrive = 4;

    private const byte StBusy = 0x01;
    private const byte StIndex = 0x02;
    private const byte StDrq = 0x02;
    private const byte StTrack00 = 0x04;
    private const byte StLostData = 0x04;
    private const byte StCrcErr = 0x08;
    private const byte StSeekErr = 0x10;
    private const byte StRecNfnd = 0x10;
    private const byte StHeadEng = 0x20;
    private const byte StRecType = 0x20;
    private const byte StWriteFault = 0x20;
    private const byte StWriteP = 0x40;
    private const byte StNotReady = 0x80;

    private const byte CmdType1 = 1;
    private const byte CmdRdSec = 2;
    private const byte CmdRdMsec = 3;
    private const byte CmdWrSec = 4;
    private const byte CmdWrMsec = 5;
    private const byte CmdRdAddr = 6;
    private const byte CmdRdTrk = 7;
    private const byte CmdWrTrk = 8;

    private const int EventSeek = 0;
    private const int EventSeekEnd = 1;
    private const int EventSearch = 2;
    private const int EventDrq = 3;
    private const int EventMulti1 = 4;
    private const int EventMulti2 = 5;
    private const int EventLost = 6;
    private const int EventCount = 7;

    private static readonly int[] SeekWaitHi = [3000, 6000, 10000, 16000];
    private static readonly int[] SeekWaitLo = [6000, 12000, 20000, 30000];

    private sealed class DriveState
    {
        public int Track;
        public int Index;
        public bool Access;
        public bool HeadLoad;
        public bool IdWritten;
        public bool SectorFound;
        public int SectorLength;
        public int SectorIndex;
        public int Side;
        public bool SideChanged;
        public int CurPosition;
        public int NextTransPosition;
        public int BytesBefore2ndDrq;
        public int NextAm1Position;
        public double PrevClockT;

        public void Reset()
        {
            Track = 0;
            Index = 0;
            Access = false;
            HeadLoad = false;
            IdWritten = false;
            SectorFound = false;
            SectorLength = 0;
            SectorIndex = 0;
            Side = 0;
            SideChanged = false;
            CurPosition = 0;
            NextTransPosition = 0;
            BytesBefore2ndDrq = 0;
            NextAm1Position = 0;
            PrevClockT = 0;
        }
    }

    private readonly double cpuClockHz;
    private readonly DriveState[] drives = [new(), new(), new(), new()];
    private readonly FloppyDiskImage[] disks = [new(0), new(1), new(2), new(3)];
    private readonly double[] eventT = new double[EventCount];
    private readonly int[] eventCmd = new int[EventCount];
    private readonly Random random = new();

    private Func<double>? clockProvider;
    private double currentT;

    private byte status;
    private byte statusTmp;
    private byte cmdreg;
    private byte cmdregTmp;
    private byte trkreg;
    private byte secreg;
    private byte datareg;
    private int drvreg;
    private int sidereg;
    private byte cmdtype;

    private bool nowSearch;
    private bool nowSeek;
    private bool sectorChanged;
    private int noCommand;
    private int seekTrack;
    private bool seekDirectionOut;
    private bool motorOn;
    private bool irqActive;
    private bool drqActive;
    private double prevDrqClockT;

    public Mb8876Fdc(double cpuClockHz)
    {
        this.cpuClockHz = cpuClockHz;
        Array.Fill(eventT, -1.0);
    }

    /// <summary>Raised when the FDC IRQ line changes state.</summary>
    public event Action<bool>? IrqChanged;

    /// <summary>Raised when the FDC DRQ line changes state.</summary>
    public event Action<bool>? DrqChanged;

    /// <summary>True while the FDC IRQ output is asserted.</summary>
    public bool IrqActive => irqActive;

    /// <summary>True while the FDC DRQ output is asserted.</summary>
    public bool DrqActive => drqActive;

    /// <summary>True while the drive spindle motor signal is on.</summary>
    public bool IsMotorOn => motorOn;

    /// <summary>Currently selected drive index (0-3).</summary>
    public int SelectedDrive => drvreg;

    /// <summary>Currently selected side (0 or 1).</summary>
    public int SelectedSide => sidereg;

    /// <summary>Provides the live CPU T-state counter so in-line I/O reads use exact timestamps.</summary>
    public void SetClockProvider(Func<double> provider) => clockProvider = provider;

    /// <summary>Returns the disk handler for the specified drive (0-3).</summary>
    public FloppyDiskImage GetDisk(int drive) => disks[drive];

    /// <summary>Resets the controller registers and pending events while keeping inserted disks.</summary>
    public void Reset()
    {
        if (cmdtype is CmdWrSec or CmdWrMsec)
        {
            if (sectorChanged)
            {
                disks[drvreg].SetDataCrcError(false);
            }
        }
        else if (cmdtype == CmdWrTrk)
        {
            var disk = disks[drvreg];
            if (!disk.WriteProtected)
            {
                if (drives[drvreg].IdWritten && !drives[drvreg].SectorFound)
                {
                    disk.SetDataMarkMissing();
                }

                disk.SyncBuffer();
            }
        }

        Array.Fill(eventT, -1.0);
        Array.Clear(eventCmd);
        foreach (var d in drives)
        {
            d.Reset();
        }

        status = statusTmp = cmdreg = cmdregTmp = trkreg = secreg = datareg = cmdtype = 0;
        nowSearch = nowSeek = sectorChanged = false;
        noCommand = seekTrack = 0;
        seekDirectionOut = false;
        prevDrqClockT = 0;
        currentT = 0;
        SetIrq(false);
        SetDrq(false);
    }

    /// <summary>Processes scheduled events up to the given machine T state.</summary>
    public void AdvanceTo(double tState)
    {
        while (true)
        {
            var earliest = double.PositiveInfinity;
            var earliestEvent = -1;
            for (var i = 0; i < EventCount; i++)
            {
                if (eventT[i] >= 0 && eventT[i] < earliest)
                {
                    earliest = eventT[i];
                    earliestEvent = i;
                }
            }

            if (earliestEvent < 0 || earliest > tState)
            {
                break;
            }

            currentT = earliest;
            eventT[earliestEvent] = -1.0;
            OnEvent(earliestEvent, eventCmd[earliestEvent]);
        }

        currentT = tState;
    }

    // --- I/O register interface (MB8876 inverted data bus) ----------------

    public byte ReadRegister(int register)
    {
        switch (register & 3)
        {
            case 0:
            {
                byte val;
                if (nowSearch)
                {
                    val = StBusy;
                }
                else
                {
                    var disk = disks[drvreg];
                    var notReady = !disk.Inserted || !motorOn;
                    if (notReady)
                    {
                        status |= StNotReady;
                    }
                    else
                    {
                        status &= unchecked((byte)~StNotReady);
                    }

                    if (cmdtype is CmdType1 or CmdWrSec or CmdWrMsec or CmdWrTrk)
                    {
                        if (disk.Inserted && disk.WriteProtected)
                        {
                            status |= StWriteP;
                        }
                        else
                        {
                            status &= unchecked((byte)~StWriteP);
                        }
                    }
                    else
                    {
                        status &= unchecked((byte)~StWriteP);
                    }

                    if (cmdtype == CmdType1)
                    {
                        if (drives[drvreg].Track == 0)
                        {
                            status |= StTrack00;
                        }
                        else
                        {
                            status &= unchecked((byte)~StTrack00);
                        }

                        if ((status & StNotReady) == 0 && GetCurrentPosition() < disk.GetBytesPerUsec(5000))
                        {
                            status |= StIndex;
                        }
                        else
                        {
                            status &= unchecked((byte)~StIndex);
                        }
                    }

                    val = status;
                    if (cmdtype == CmdType1 && !nowSeek)
                    {
                        status &= unchecked((byte)~StBusy);
                    }
                }

                if (cmdtype == 0 && (status & StNotReady) == 0)
                {
                    if (++noCommand == 16)
                    {
                        val |= StNotReady;
                    }
                }
                else
                {
                    noCommand = 0;
                }

                if ((status & StDrq) == 0)
                {
                    SetDrq(false);
                }

                if ((status & StBusy) == 0)
                {
                    SetIrq(false);
                }

                return (byte)(~val);
            }
            case 1:
                return (byte)(~trkreg);
            case 2:
                return (byte)(~secreg);
            case 3:
            {
                var disk = disks[drvreg];
                var drive = drives[drvreg];
                var ready = (status & StDrq) != 0 && !nowSearch && motorOn;
                if (ready)
                {
                    if (cmdtype is CmdRdSec or CmdRdMsec)
                    {
                        if (drive.Index < disk.SectorSize)
                        {
                            datareg = disk.ReadSectorByte(drive.Index);
                        }

                        if (drive.Index + 1 >= disk.SectorSize)
                        {
                            if (disk.DataCrcError && !disk.IgnoreCrc)
                            {
                                status |= StCrcErr;
                                status &= unchecked((byte)~StBusy);
                                cmdtype = 0;
                                SetIrq(true);
                            }
                            else if (cmdtype == CmdRdSec)
                            {
                                status &= unchecked((byte)~StBusy);
                                cmdtype = 0;
                                SetIrq(true);
                            }
                            else
                            {
                                RegisterEvent(EventMulti1, 30);
                                RegisterEvent(EventMulti2, 60);
                            }
                        }
                        else
                        {
                            RegisterDrqEvent(1);
                        }

                        status &= unchecked((byte)~StDrq);
                    }
                    else if (cmdtype == CmdRdAddr)
                    {
                        if (drive.Index < 6)
                        {
                            datareg = disk.Id[drive.Index];
                        }

                        if (drive.Index + 1 >= 6)
                        {
                            if (disk.AddrCrcError && !disk.IgnoreCrc)
                            {
                                status |= StCrcErr;
                            }

                            status &= unchecked((byte)~StBusy);
                            cmdtype = 0;
                            SetIrq(true);
                        }
                        else
                        {
                            RegisterDrqEvent(1);
                        }

                        status &= unchecked((byte)~StDrq);
                    }
                    else if (cmdtype == CmdRdTrk)
                    {
                        var trackSize = disk.GetTrackSize();
                        if (drive.Index < trackSize)
                        {
                            datareg = disk.Track[drive.Index];
                        }

                        if (drive.Index + 1 >= trackSize)
                        {
                            status &= unchecked((byte)~StBusy);
                            status |= StLostData;
                            cmdtype = 0;
                            SetIrq(true);
                        }
                        else
                        {
                            RegisterDrqEvent(1);
                        }

                        status &= unchecked((byte)~StDrq);
                    }

                    if ((status & StDrq) == 0)
                    {
                        CancelEvent(EventLost);
                        SetDrq(false);
                        drive.Access = true;
                    }
                }

                return (byte)(~datareg);
            }
            default:
                return 0xFF;
        }
    }

    public void WriteRegister(int register, byte rawValue)
    {
        var data = (byte)(~rawValue);
        switch (register & 3)
        {
            case 0:
                cmdregTmp = cmdreg;
                cmdreg = data;
                ProcessCommand();
                noCommand = 0;
                break;
            case 1:
                trkreg = data;
                if ((status & StBusy) != 0 && drives[drvreg].Index == 0 &&
                    cmdtype is CmdRdSec or CmdRdMsec or CmdWrSec or CmdWrMsec)
                {
                    ProcessCommand();
                }

                break;
            case 2:
                secreg = data;
                if ((status & StBusy) != 0 && drives[drvreg].Index == 0 &&
                    cmdtype is CmdRdSec or CmdRdMsec or CmdWrSec or CmdWrMsec)
                {
                    ProcessCommand();
                }

                break;
            case 3:
                datareg = data;
                var ready = (status & StDrq) != 0 && !nowSearch && motorOn;
                if (ready)
                {
                    var disk = disks[drvreg];
                    var drive = drives[drvreg];
                    if (cmdtype is CmdWrSec or CmdWrMsec)
                    {
                        if (drive.Index < disk.SectorSize)
                        {
                            if (!disk.WriteProtected)
                            {
                                if (disk.WriteSectorByte(drive.Index, datareg))
                                {
                                    sectorChanged = true;
                                }

                                disk.SetDeleted((cmdreg & 1) != 0);
                            }
                            else
                            {
                                status |= StWriteFault;
                                status &= unchecked((byte)~StBusy);
                                cmdtype = 0;
                                SetIrq(true);
                            }
                        }

                        if (drive.Index + 1 >= disk.SectorSize)
                        {
                            if (cmdtype == CmdWrSec)
                            {
                                status &= unchecked((byte)~StBusy);
                                cmdtype = 0;
                                SetIrq(true);
                            }
                            else
                            {
                                RegisterEvent(EventMulti1, 30);
                                RegisterEvent(EventMulti2, 60);
                            }

                            sectorChanged = false;
                        }
                        else if ((status & StDrq) != 0)
                        {
                            RegisterDrqEvent(drive.Index == 0 ? drive.BytesBefore2ndDrq : 1);
                        }

                        status &= unchecked((byte)~StDrq);
                    }
                    else if (cmdtype == CmdWrTrk)
                    {
                        var trackSize = disk.GetTrackSize();
                        if (drive.Index < trackSize)
                        {
                            if (!disk.WriteProtected)
                            {
                                if (drive.Index == 0)
                                {
                                    disk.FormatTrack(drive.Track, sidereg);
                                    drive.IdWritten = false;
                                    drive.Side = sidereg;
                                    drive.SideChanged = false;
                                }

                                if (drive.Side != sidereg)
                                {
                                    drive.SideChanged = true;
                                }

                                if (!drive.SideChanged)
                                {
                                    ProcessWriteTrackByte(disk, drive, datareg);
                                }

                                disk.Track[drive.Index] = datareg;
                            }
                            else
                            {
                                status |= StWriteFault;
                                status &= unchecked((byte)~(StBusy | StDrq));
                                cmdtype = 0;
                                SetIrq(true);
                            }
                        }

                        if (drive.Index + 1 >= trackSize)
                        {
                            if (!disk.WriteProtected)
                            {
                                if (drive.IdWritten && !drive.SectorFound)
                                {
                                    disk.SetDataMarkMissing();
                                }

                                disk.SyncBuffer();
                            }

                            status &= unchecked((byte)~StBusy);
                            cmdtype = 0;
                            SetIrq(true);
                        }
                        else if ((status & StDrq) != 0)
                        {
                            RegisterDrqEvent(drive.Index == 0 ? drive.BytesBefore2ndDrq : 1);
                        }

                        status &= unchecked((byte)~StDrq);
                    }

                    if ((status & StDrq) == 0)
                    {
                        CancelEvent(EventLost);
                        SetDrq(false);
                        drive.Access = true;
                    }
                }

                break;
        }
    }

    private static void ProcessWriteTrackByte(FloppyDiskImage disk, DriveState drive, byte data)
    {
        if (data is 0xF5 or 0xF6)
        {
            return;
        }

        if (data == 0xF7)
        {
            if (!drive.IdWritten)
            {
                InsertFormattedSector(disk, drive);
            }
            else if (drive.SectorFound)
            {
                if (drive.SectorIndex == drive.SectorLength)
                {
                    disk.SetDataCrcError(false);
                }

                drive.IdWritten = false;
            }
            else
            {
                disk.SetDataMarkMissing();
                InsertFormattedSector(disk, drive);
            }
        }
        else if (drive.IdWritten)
        {
            if (drive.SectorFound)
            {
                if (drive.SectorIndex < drive.SectorLength)
                {
                    disk.WriteSectorByte(drive.SectorIndex, data);
                }

                drive.SectorIndex++;
            }
            else if (data is 0xF8 or 0xFB)
            {
                disk.SetDeleted(data == 0xF8);
                drive.SectorFound = true;
            }
        }
    }

    private static void InsertFormattedSector(FloppyDiskImage disk, DriveState drive)
    {
        byte c = 0, h = 0, r = 0, n = 0;
        drive.IdWritten = true;
        drive.SectorFound = false;
        if (drive.Index >= 4)
        {
            c = disk.Track[drive.Index - 4];
            h = disk.Track[drive.Index - 3];
            r = disk.Track[drive.Index - 2];
            n = disk.Track[drive.Index - 1];
        }

        drive.SectorLength = 0x80 << (n & 3);
        drive.SectorIndex = 0;
        disk.InsertSector(c, h, r, n, deleted: false, dataCrcError: true, fillData: 0xE5, length: drive.SectorLength);
    }

    // --- control signals & media management ---------------------------------

    public void SelectDrive(int drive) => drvreg = drive & (MaxDrive - 1);

    public void SelectSide(int side) => sidereg = side & 1;

    public void SetMotor(bool on) => motorOn = on;

    public void SetDriveType(int drive, FloppyMediaType type)
    {
        if (drive is >= 0 and < MaxDrive)
        {
            disks[drive].DriveType = type;
        }
    }

    public FloppyMediaType GetDriveType(int drive) =>
        drive is >= 0 and < MaxDrive ? disks[drive].DriveType : FloppyMediaType.Unknown;

    public void SetDriveMfm(int drive, bool mfm)
    {
        if (drive is >= 0 and < MaxDrive)
        {
            disks[drive].DriveMfm = mfm;
        }
    }

    public void SetDriveRpm(int drive, int rpm)
    {
        if (drive is >= 0 and < MaxDrive)
        {
            disks[drive].DriveRpm = rpm;
        }
    }

    public bool OpenDisk(int drive, string filePath, int bank = 0)
    {
        if (drive is < 0 or >= MaxDrive)
        {
            return false;
        }

        var opened = disks[drive].Open(filePath, bank);
        if (opened)
        {
            AdjustDriveTypeForInsertedMedia(drive);
        }

        return opened;
    }

    public bool OpenDisk(int drive, byte[] data, string extension, int bank = 0, string? filePath = null)
    {
        if (drive is < 0 or >= MaxDrive)
        {
            return false;
        }

        var opened = disks[drive].Open(data, extension, bank, filePath);
        if (opened)
        {
            AdjustDriveTypeForInsertedMedia(drive);
        }

        return opened;
    }

    public void CloseDisk(int drive)
    {
        if (drive is < 0 or >= MaxDrive)
        {
            return;
        }

        disks[drive].Close();
        if (drive == drvreg)
        {
            cmdtype = 0;
        }

        drives[drive].HeadLoad = false;
    }

    public bool IsDiskInserted(int drive) =>
        drive is >= 0 and < MaxDrive && disks[drive].Inserted;

    public bool IsDiskProtected(int drive) =>
        drive is >= 0 and < MaxDrive && disks[drive].WriteProtected;

    public void SetDiskProtected(int drive, bool value)
    {
        if (drive is >= 0 and < MaxDrive)
        {
            disks[drive].WriteProtected = value;
        }
    }

    public bool IsDriveReady(int drive) =>
        drive is >= 0 and < MaxDrive && disks[drive].Inserted && motorOn;

    /// <summary>Reads and clears the access flag for a drive (also true while searching).</summary>
    public bool ReadAccessLamp(int drive)
    {
        if (drive is < 0 or >= MaxDrive)
        {
            return false;
        }

        var wasAccessed = drives[drive].Access || (nowSearch && drvreg == drive);
        drives[drive].Access = false;
        return wasAccessed;
    }

    private void AdjustDriveTypeForInsertedMedia(int drive)
    {
        var disk = disks[drive];
        if (disk.MediaType == FloppyMediaType.Media2DD && disk.DriveType == FloppyMediaType.Media2D)
        {
            disk.DriveType = FloppyMediaType.Media2DD;
        }
        else if (disk.MediaType == FloppyMediaType.Media2D && disk.DriveType == FloppyMediaType.Media2DD)
        {
            disk.DriveType = FloppyMediaType.Media2D;
        }
    }

    // --- command execution --------------------------------------------------

    private void ProcessCommand()
    {
        SetIrq(false);
        SetDrq(false);

        switch (cmdreg & 0xF8)
        {
            case 0x00:
            case 0x08:
                ExecuteRestore();
                drives[drvreg].HeadLoad = (cmdreg & 8) != 0;
                break;
            case 0x10:
            case 0x18:
                ExecuteSeek();
                drives[drvreg].HeadLoad = (cmdreg & 8) != 0;
                break;
            case 0x20:
            case 0x28:
            case 0x30:
            case 0x38:
                ExecuteStep();
                drives[drvreg].HeadLoad = (cmdreg & 8) != 0;
                break;
            case 0x40:
            case 0x48:
            case 0x50:
            case 0x58:
                ExecuteStepIn();
                drives[drvreg].HeadLoad = (cmdreg & 8) != 0;
                break;
            case 0x60:
            case 0x68:
            case 0x70:
            case 0x78:
                ExecuteStepOut();
                drives[drvreg].HeadLoad = (cmdreg & 8) != 0;
                break;
            case 0x80:
            case 0x88:
            case 0x90:
            case 0x98:
                ExecuteReadData(firstSector: true);
                drives[drvreg].HeadLoad = true;
                break;
            case 0xA0:
            case 0xA8:
            case 0xB0:
            case 0xB8:
                ExecuteWriteData(firstSector: true);
                drives[drvreg].HeadLoad = true;
                break;
            case 0xC0:
                ExecuteReadAddress();
                drives[drvreg].HeadLoad = true;
                break;
            case 0xE0:
                ExecuteReadTrack();
                drives[drvreg].HeadLoad = true;
                break;
            case 0xF0:
                ExecuteWriteTrack();
                drives[drvreg].HeadLoad = true;
                break;
            case 0xD0:
            case 0xD8:
                ExecuteForceInterrupt();
                break;
        }
    }

    private void ExecuteRestore()
    {
        cmdtype = CmdType1;
        status = StHeadEng | StBusy;
        trkreg = 0xFF;
        datareg = 0;
        seekTrack = 0;
        seekDirectionOut = true;
        RegisterSeekEvent(first: true);
    }

    private void ExecuteSeek()
    {
        cmdtype = CmdType1;
        status = StHeadEng | StBusy;

        seekTrack = Math.Clamp((int)datareg, 0, disks[drvreg].GetMaxTracks() - 1);
        seekDirectionOut = seekTrack <= drives[drvreg].Track;

        if ((cmdreg & 4) != 0 && trkreg != drives[drvreg].Track)
        {
            status |= StSeekErr;
            trkreg = (byte)drives[drvreg].Track;
        }

        RegisterSeekEvent(first: true);
    }

    private void ExecuteStep()
    {
        if (seekDirectionOut)
        {
            ExecuteStepOut();
        }
        else
        {
            ExecuteStepIn();
        }
    }

    private void ExecuteStepIn()
    {
        cmdtype = CmdType1;
        status = StHeadEng | StBusy;

        seekTrack = Math.Clamp(drives[drvreg].Track + 1, 0, disks[drvreg].GetMaxTracks() - 1);
        seekDirectionOut = false;

        if ((cmdreg & 4) != 0 && trkreg != drives[drvreg].Track)
        {
            status |= StSeekErr;
        }

        RegisterSeekEvent(first: true);
    }

    private void ExecuteStepOut()
    {
        cmdtype = CmdType1;
        status = StHeadEng | StBusy;

        seekTrack = Math.Clamp(drives[drvreg].Track - 1, 0, disks[drvreg].GetMaxTracks() - 1);
        seekDirectionOut = true;

        if ((cmdreg & 4) != 0 && trkreg != drives[drvreg].Track)
        {
            status |= StSeekErr;
        }

        RegisterSeekEvent(first: true);
    }

    private void ExecuteReadData(bool firstSector)
    {
        cmdtype = (cmdreg & 0x10) != 0 ? CmdRdMsec : CmdRdSec;
        status = StBusy;
        statusTmp = SearchSector();
        nowSearch = true;

        var time = (statusTmp & StRecNfnd) != 0
            ? GetUsecToDetectIndexHole(5, firstSector && (cmdreg & 4) != 0)
            : GetUsecToStartTransfer(firstSector);
        RegisterEvent(EventSearch, time);
        CancelEvent(EventLost);
    }

    private void ExecuteWriteData(bool firstSector)
    {
        cmdtype = (cmdreg & 0x10) != 0 ? CmdWrMsec : CmdWrSec;
        status = StBusy;
        statusTmp = (byte)(SearchSector() & ~StRecType);
        nowSearch = true;
        sectorChanged = false;

        double time;
        if ((statusTmp & StRecNfnd) != 0)
        {
            time = GetUsecToDetectIndexHole(5, firstSector && (cmdreg & 4) != 0);
        }
        else if ((status & StWriteFault) != 0)
        {
            time = (cmdreg & 4) != 0 ? GetDelayAfterHld() : 1;
        }
        else
        {
            time = GetUsecToStartTransfer(firstSector);
        }

        RegisterEvent(EventSearch, time);
        CancelEvent(EventLost);
    }

    private void ExecuteReadAddress()
    {
        cmdtype = CmdRdAddr;
        status = StBusy;
        statusTmp = SearchAddress();
        nowSearch = true;

        var time = (statusTmp & StRecNfnd) != 0
            ? GetUsecToDetectIndexHole(5, (cmdreg & 4) != 0)
            : GetUsecToStartTransfer(firstSector: true);
        RegisterEvent(EventSearch, time);
        CancelEvent(EventLost);
    }

    private void ExecuteReadTrack()
    {
        cmdtype = CmdRdTrk;
        status = StBusy;
        statusTmp = 0;

        disks[drvreg].MakeTrack(drives[drvreg].Track, sidereg);
        drives[drvreg].Index = 0;
        nowSearch = true;
        drives[drvreg].NextTransPosition = 1;

        var time = GetUsecToDetectIndexHole(1, (cmdreg & 4) != 0);
        RegisterEvent(EventSearch, time);
        CancelEvent(EventLost);
    }

    private void ExecuteWriteTrack()
    {
        cmdtype = CmdWrTrk;
        status = StBusy;
        statusTmp = 0;

        var disk = disks[drvreg];
        var drive = drives[drvreg];
        drive.Index = 0;
        drive.IdWritten = false;
        nowSearch = true;

        double time;
        if (disk.WriteProtected)
        {
            statusTmp = StWriteFault;
            time = (cmdreg & 4) != 0 ? GetDelayAfterHld() : 1;
        }
        else
        {
            var trackSize = disk.GetTrackSize();
            if ((cmdreg & 4) != 0)
            {
                var hldDelay = GetDelayAfterHld();
                drive.NextTransPosition = (GetCurrentPosition() + disk.GetBytesPerUsec(hldDelay)) % trackSize;
                time = hldDelay;
            }
            else
            {
                drive.NextTransPosition = (GetCurrentPosition() + 1) % trackSize;
                time = disk.GetUsecPerBytes(1);
            }

            drive.BytesBefore2ndDrq = trackSize - drive.NextTransPosition;
            if (drive.BytesBefore2ndDrq < 3)
            {
                drive.BytesBefore2ndDrq += trackSize;
            }
        }

        RegisterEvent(EventSearch, time);
        CancelEvent(EventLost);
    }

    private void ExecuteForceInterrupt()
    {
        if (cmdtype == CmdType1)
        {
            if (nowSeek)
            {
                if (seekTrack > drives[drvreg].Track)
                {
                    drives[drvreg].Track++;
                }
                else if (seekTrack < drives[drvreg].Track)
                {
                    drives[drvreg].Track--;
                }

                if ((cmdregTmp & 0x10) != 0 || (cmdregTmp & 0xF0) == 0)
                {
                    trkreg = (byte)drives[drvreg].Track;
                }
            }
        }
        else if (cmdtype is CmdWrSec or CmdWrMsec)
        {
            if (sectorChanged)
            {
                disks[drvreg].SetDataCrcError(false);
            }
        }
        else if (cmdtype == CmdWrTrk)
        {
            var disk = disks[drvreg];
            if (!disk.WriteProtected)
            {
                if (drives[drvreg].IdWritten && !drives[drvreg].SectorFound)
                {
                    disk.SetDataMarkMissing();
                }

                disk.SyncBuffer();
            }
        }

        nowSearch = nowSeek = sectorChanged = false;
        if (cmdtype == 0 || (status & StBusy) == 0)
        {
            cmdtype = CmdType1;
            status = StHeadEng;
        }

        status &= unchecked((byte)~StBusy);
        if ((cmdreg & 0x0F) != 0)
        {
            SetIrq(true);
        }

        for (var i = 0; i < EventCount; i++)
        {
            CancelEvent(i);
        }
    }

    // --- scheduled events ---------------------------------------------------

    private void OnEvent(int eventId, int commandType)
    {
        if (commandType != cmdtype)
        {
            if (eventId is EventSeek or EventSeekEnd)
            {
                nowSeek = false;
            }
            else if (eventId == EventSearch)
            {
                nowSearch = false;
            }

            return;
        }

        var disk = disks[drvreg];
        var drive = drives[drvreg];

        switch (eventId)
        {
            case EventSeek:
                if (seekTrack > drive.Track)
                {
                    drive.Track++;
                }
                else if (seekTrack < drive.Track)
                {
                    drive.Track--;
                }

                if ((cmdreg & 0x10) != 0 || (cmdreg & 0xF0) == 0)
                {
                    trkreg = (byte)drive.Track;
                }

                if (seekTrack != drive.Track)
                {
                    RegisterSeekEvent(first: false);
                    break;
                }

                statusTmp = status;
                if ((cmdreg & 4) != 0)
                {
                    statusTmp |= SearchTrack();
                    var time = (statusTmp & StSeekErr) != 0
                        ? GetUsecToDetectIndexHole(5, delay: true)
                        : GetUsecToNextTransPos(delay: true);
                    RegisterEvent(EventSeekEnd, time);
                    break;
                }

                goto case EventSeekEnd;

            case EventSeekEnd:
                nowSeek = false;
                status = statusTmp;
                SetIrq(true);
                break;

            case EventSearch:
                nowSearch = false;
                if ((statusTmp & StRecNfnd) != 0 || (statusTmp & StWriteFault) != 0)
                {
                    status = (byte)(statusTmp & ~(StBusy | StDrq));
                    cmdtype = 0;
                    SetIrq(true);
                }
                else
                {
                    status = (byte)(statusTmp | StBusy | StDrq);
                    RegisterLostEvent(cmdtype switch
                    {
                        CmdWrSec or CmdWrMsec => 8,
                        CmdWrTrk => 3,
                        _ => 1,
                    });
                    drive.CurPosition = drive.NextTransPosition;
                    drive.PrevClockT = prevDrqClockT = GetNowT();
                    SetDrq(true);
                }

                break;

            case EventDrq:
                if ((status & StBusy) != 0)
                {
                    status |= StDrq;
                    RegisterLostEvent(1);
                    var trackSize = disk.GetTrackSize();
                    if (cmdtype is CmdWrSec or CmdWrMsec or CmdWrTrk && drive.Index == 0)
                    {
                        drive.CurPosition = (drive.CurPosition + drive.BytesBefore2ndDrq) % trackSize;
                    }
                    else
                    {
                        drive.CurPosition = (drive.CurPosition + 1) % trackSize;
                    }

                    if (cmdtype is CmdRdSec or CmdRdMsec or CmdWrSec or CmdWrMsec or CmdRdTrk or CmdWrTrk or CmdRdAddr)
                    {
                        drive.Index++;
                    }

                    drive.PrevClockT = prevDrqClockT = GetNowT();
                    SetDrq(true);
                }

                break;

            case EventMulti1:
                secreg++;
                break;

            case EventMulti2:
                if (cmdtype == CmdRdMsec)
                {
                    ExecuteReadData(firstSector: false);
                }
                else if (cmdtype == CmdWrMsec)
                {
                    ExecuteWriteData(firstSector: false);
                }

                break;

            case EventLost:
                if ((status & StBusy) != 0)
                {
                    if (cmdtype is CmdWrSec or CmdWrMsec or CmdWrTrk)
                    {
                        if (drive.Index == 0)
                        {
                            status &= unchecked((byte)~StBusy);
                            cmdtype = 0;
                            SetIrq(true);
                        }
                        else
                        {
                            WriteRegister(3, 0xFF); // inverted 0x00
                        }
                    }
                    else
                    {
                        ReadRegister(3);
                    }

                    status |= StLostData;
                }

                break;
        }
    }

    // --- media search & timing ----------------------------------------------

    private byte SearchTrack()
    {
        var disk = disks[drvreg];
        var drive = drives[drvreg];
        if (!disk.GetTrack(drive.Track, sidereg))
        {
            return StSeekErr;
        }

        if (disk.IgnoreCrc)
        {
            for (var i = 0; i < disk.SectorCount; i++)
            {
                if (!disk.GetSector(-1, -1, i) || disk.DriveMfm != disk.SectorMfm)
                {
                    continue;
                }

                if (disk.Id[0] == trkreg)
                {
                    drive.NextTransPosition = disk.IdPositions[i] + 4 + 2;
                    drive.NextAm1Position = disk.Am1Positions[i];
                    return 0;
                }
            }

            return StSeekErr;
        }

        for (var i = 0; i < disk.SectorCount; i++)
        {
            if (!disk.GetSector(-1, -1, i) || disk.DriveMfm != disk.SectorMfm)
            {
                continue;
            }

            if (disk.Id[0] == trkreg && !disk.AddrCrcError)
            {
                drive.NextTransPosition = disk.IdPositions[i] + 4 + 2;
                drive.NextAm1Position = disk.Am1Positions[i];
                return 0;
            }
        }

        for (var i = 0; i < disk.SectorCount; i++)
        {
            if (!disk.GetSector(-1, -1, i) || disk.DriveMfm != disk.SectorMfm)
            {
                continue;
            }

            if (disk.Id[0] == trkreg)
            {
                return StSeekErr | StCrcErr;
            }
        }

        return StSeekErr;
    }

    private byte SearchSector()
    {
        var disk = disks[drvreg];
        var drive = drives[drvreg];
        if (cmdtype is CmdWrSec or CmdWrMsec && disk.WriteProtected)
        {
            return StWriteFault;
        }

        if (!disk.GetTrack(drive.Track, sidereg))
        {
            return StRecNfnd;
        }

        var sectorNum = disk.SectorCount;
        if (sectorNum == 0)
        {
            disk.SectorSize = 0;
            return StRecNfnd;
        }

        var position = GetCurrentPosition();
        if (position > disk.Am1Positions[sectorNum - 1])
        {
            position -= disk.GetTrackSize();
        }

        var firstSector = 0;
        for (var i = 0; i < sectorNum; i++)
        {
            if (position < disk.Am1Positions[i])
            {
                firstSector = i;
                break;
            }
        }

        for (var i = 0; i < sectorNum; i++)
        {
            var index = (firstSector + i) % sectorNum;
            if (!disk.GetSector(-1, -1, index) || disk.DriveMfm != disk.SectorMfm)
            {
                continue;
            }

            if (disk.Id[0] != trkreg)
            {
                continue;
            }

            if ((cmdreg & 2) != 0 && (disk.Id[1] & 1) != ((cmdreg >> 3) & 1))
            {
                continue;
            }

            if (disk.Id[2] != secreg || disk.SectorSize == 0)
            {
                continue;
            }

            if (disk.AddrCrcError && !disk.IgnoreCrc)
            {
                disk.SectorSize = 0;
                return StRecNfnd | StCrcErr;
            }

            if (cmdtype is CmdWrSec or CmdWrMsec)
            {
                drive.NextTransPosition = disk.IdPositions[index] + 4 + 2;
                drive.BytesBefore2ndDrq = disk.DataPositions[index] - drive.NextTransPosition;
            }
            else
            {
                drive.NextTransPosition = disk.DataPositions[index] + 1;
            }

            drive.NextAm1Position = disk.Am1Positions[index];
            drive.Index = 0;
            return disk.Deleted ? StRecType : (byte)0;
        }

        disk.SectorSize = 0;
        return StRecNfnd;
    }

    private byte SearchAddress()
    {
        var disk = disks[drvreg];
        var drive = drives[drvreg];
        if (!disk.GetTrack(drive.Track, sidereg))
        {
            return StRecNfnd;
        }

        var sectorNum = disk.SectorCount;
        if (sectorNum == 0)
        {
            disk.SectorSize = 0;
            return StRecNfnd;
        }

        var position = GetCurrentPosition();
        if (position > disk.Am1Positions[sectorNum - 1])
        {
            position -= disk.GetTrackSize();
        }

        var firstSector = 0;
        for (var i = 0; i < sectorNum; i++)
        {
            if (position < disk.Am1Positions[i])
            {
                firstSector = i;
                break;
            }
        }

        for (var i = 0; i < sectorNum; i++)
        {
            var index = (firstSector + i) % sectorNum;
            if (!disk.GetSector(-1, -1, index) || disk.DriveMfm != disk.SectorMfm)
            {
                continue;
            }

            drive.NextTransPosition = disk.IdPositions[index] + 1;
            drive.NextAm1Position = disk.Am1Positions[index];
            drive.Index = 0;
            secreg = disk.Id[0];
            return 0;
        }

        disk.SectorSize = 0;
        return StRecNfnd;
    }

    private double GetNowT() => clockProvider is not null ? Math.Max(currentT, clockProvider()) : currentT;

    private double GetPassedUsec(double prevT) => Math.Max(0.0, GetNowT() - prevT) * 1_000_000.0 / cpuClockHz;

    private int GetCurrentPosition()
    {
        var disk = disks[drvreg];
        var drive = drives[drvreg];
        var trackSize = disk.GetTrackSize();
        return (drive.CurPosition + disk.GetBytesPerUsec(GetPassedUsec(drive.PrevClockT))) % trackSize;
    }

    private int GetDelayAfterHld() =>
        disks[drvreg].DriveType == FloppyMediaType.Media2HD ? 15000 : 30000;

    private double GetUsecToStartTransfer(bool firstSector) =>
        GetUsecToNextTransPos(firstSector && (cmdreg & 4) != 0);

    private double GetUsecToNextTransPos(bool delay)
    {
        var disk = disks[drvreg];
        var drive = drives[drvreg];
        var trackSize = disk.GetTrackSize();
        var position = GetCurrentPosition();

        if (disk.InvalidFormat)
        {
            return 50000;
        }

        if (!disk.CorrectTiming)
        {
            var sectorNum = disk.SectorCount;
            if (sectorNum > 0)
            {
                if (position > disk.Am1Positions[sectorNum - 1])
                {
                    position -= trackSize;
                }

                var bytes = -1;
                for (var i = 0; i < sectorNum; i++)
                {
                    if (position < disk.Am1Positions[i])
                    {
                        bytes = (cmdtype is CmdWrSec or CmdWrMsec
                            ? disk.IdPositions[i] + 4 + 2
                            : disk.DataPositions[i] + 1) - position;
                        if (bytes < 0)
                        {
                            bytes += trackSize;
                        }

                        break;
                    }
                }

                if (bytes > 0)
                {
                    return disk.GetUsecPerBytes(bytes);
                }
            }

            return 50000;
        }

        var hldDelay = GetDelayAfterHld();
        if (delay)
        {
            position = (position + disk.GetBytesPerUsec(hldDelay)) % trackSize;
        }

        var delta = drive.NextTransPosition - position;
        if (drive.NextAm1Position < position || delta < 0)
        {
            delta += trackSize;
        }

        var time = disk.GetUsecPerBytes(delta);
        if (delay)
        {
            time += hldDelay;
        }

        return time;
    }

    private double GetUsecToDetectIndexHole(int count, bool delay)
    {
        var disk = disks[drvreg];
        var trackSize = disk.GetTrackSize();
        var position = GetCurrentPosition();
        var hldDelay = GetDelayAfterHld();

        if (delay)
        {
            position = (position + disk.GetBytesPerUsec(hldDelay)) % trackSize;
        }

        var bytes = trackSize * count - position;
        if (bytes < 0)
        {
            bytes += trackSize;
        }

        var time = disk.GetUsecPerBytes(bytes);
        if (delay)
        {
            time += hldDelay;
        }

        return time;
    }

    private void CancelEvent(int eventId) => eventT[eventId] = -1.0;

    private void RegisterEvent(int eventId, double usec)
    {
        eventT[eventId] = GetNowT() + Math.Max(0.0, usec) * cpuClockHz / 1_000_000.0;
        eventCmd[eventId] = cmdtype;
    }

    private void RegisterSeekEvent(bool first)
    {
        if (drives[drvreg].Track == seekTrack)
        {
            RegisterEvent(EventSeek, 1);
        }
        else if (disks[drvreg].DriveType == FloppyMediaType.Media2HD)
        {
            RegisterEvent(EventSeek, SeekWaitHi[cmdreg & 3] - (first ? 250 : 0));
        }
        else
        {
            RegisterEvent(EventSeek, SeekWaitLo[cmdreg & 3] - (first ? 500 : 0));
        }

        nowSeek = true;
    }

    private void RegisterDrqEvent(int bytes)
    {
        var usec = disks[drvreg].GetUsecPerBytes(bytes) - GetPassedUsec(prevDrqClockT);
        if (usec < 4)
        {
            usec = 4;
        }

        RegisterEvent(EventDrq, usec);
    }

    private void RegisterLostEvent(int bytes) =>
        RegisterEvent(EventLost, disks[drvreg].GetUsecPerBytes(bytes));

    private void SetIrq(bool value)
    {
        if (irqActive != value)
        {
            irqActive = value;
            IrqChanged?.Invoke(value);
        }
    }

    private void SetDrq(bool value)
    {
        if (drqActive != value)
        {
            drqActive = value;
            DrqChanged?.Invoke(value);
        }
    }

    internal State.FloppyMediaSnapshot[] CaptureMediaSnapshots(State.FloppyMediaSnapshot[]? previous)
    {
        var result = new State.FloppyMediaSnapshot[MaxDrive];
        for (var i = 0; i < MaxDrive; i++)
        {
            result[i] = disks[i].CaptureMediaSnapshot(previous is { Length: MaxDrive } ? previous[i] : null);
        }

        return result;
    }

    internal void RestoreMediaSnapshots(State.FloppyMediaSnapshot[] snapshots)
    {
        for (var i = 0; i < MaxDrive && i < snapshots.Length; i++)
        {
            disks[i].RestoreMediaSnapshot(snapshots[i]);
        }
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(currentT);
        for (var i = 0; i < EventCount; i++)
        {
            writer.Write(eventT[i]);
            writer.Write(eventCmd[i]);
        }

        writer.Write(status);
        writer.Write(statusTmp);
        writer.Write(cmdreg);
        writer.Write(cmdregTmp);
        writer.Write(trkreg);
        writer.Write(secreg);
        writer.Write(datareg);
        writer.Write(drvreg);
        writer.Write(sidereg);
        writer.Write(cmdtype);
        writer.Write(nowSearch);
        writer.Write(nowSeek);
        writer.Write(sectorChanged);
        writer.Write(noCommand);
        writer.Write(seekTrack);
        writer.Write(seekDirectionOut);
        writer.Write(motorOn);
        writer.Write(irqActive);
        writer.Write(drqActive);
        writer.Write(prevDrqClockT);

        foreach (var d in drives)
        {
            writer.Write(d.Track);
            writer.Write(d.Index);
            writer.Write(d.Access);
            writer.Write(d.HeadLoad);
            writer.Write(d.IdWritten);
            writer.Write(d.SectorFound);
            writer.Write(d.SectorLength);
            writer.Write(d.SectorIndex);
            writer.Write(d.Side);
            writer.Write(d.SideChanged);
            writer.Write(d.CurPosition);
            writer.Write(d.NextTransPosition);
            writer.Write(d.BytesBefore2ndDrq);
            writer.Write(d.NextAm1Position);
            writer.Write(d.PrevClockT);
        }

        foreach (var disk in disks)
        {
            disk.SaveDynamicState(writer);
        }
    }

    internal void LoadState(BinaryReader reader)
    {
        currentT = reader.ReadDouble();
        for (var i = 0; i < EventCount; i++)
        {
            eventT[i] = reader.ReadDouble();
            eventCmd[i] = reader.ReadInt32();
        }

        status = reader.ReadByte();
        statusTmp = reader.ReadByte();
        cmdreg = reader.ReadByte();
        cmdregTmp = reader.ReadByte();
        trkreg = reader.ReadByte();
        secreg = reader.ReadByte();
        datareg = reader.ReadByte();
        drvreg = reader.ReadInt32();
        sidereg = reader.ReadInt32();
        cmdtype = reader.ReadByte();
        nowSearch = reader.ReadBoolean();
        nowSeek = reader.ReadBoolean();
        sectorChanged = reader.ReadBoolean();
        noCommand = reader.ReadInt32();
        seekTrack = reader.ReadInt32();
        seekDirectionOut = reader.ReadBoolean();
        motorOn = reader.ReadBoolean();
        irqActive = reader.ReadBoolean();
        drqActive = reader.ReadBoolean();
        prevDrqClockT = reader.ReadDouble();

        foreach (var d in drives)
        {
            d.Track = reader.ReadInt32();
            d.Index = reader.ReadInt32();
            d.Access = reader.ReadBoolean();
            d.HeadLoad = reader.ReadBoolean();
            d.IdWritten = reader.ReadBoolean();
            d.SectorFound = reader.ReadBoolean();
            d.SectorLength = reader.ReadInt32();
            d.SectorIndex = reader.ReadInt32();
            d.Side = reader.ReadInt32();
            d.SideChanged = reader.ReadBoolean();
            d.CurPosition = reader.ReadInt32();
            d.NextTransPosition = reader.ReadInt32();
            d.BytesBefore2ndDrq = reader.ReadInt32();
            d.NextAm1Position = reader.ReadInt32();
            d.PrevClockT = reader.ReadDouble();
        }

        foreach (var disk in disks)
        {
            disk.LoadDynamicState(reader);
        }
    }
}
