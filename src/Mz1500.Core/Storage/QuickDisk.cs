using Mz1500.Core.Io;

namespace Mz1500.Core.Storage;

/// <summary>
/// Quick Disk drive (MZ-1E14) connected to channel A/B of the quick disk SIO.
/// Implements the motor / home / write gate state machine of the reference
/// implementation (quickdisk.cpp): DTRB (channel B DTR, low) starts the motor,
/// after a 100 us restore the drive streams the block buffer to the SIO, and
/// RTSA (channel A RTS, low) gates writing of transmitted bytes back into the
/// buffer. The storage itself is delegated to <see cref="QuickDiskImage"/>.
/// Seek noise playback of the reference is not implemented.
/// </summary>
public sealed class QuickDisk
{
    private const double RestorePeriodSeconds = 100e-6;
    private const double EndPeriodSeconds = 1.0;

    private readonly Z80Sio sio;
    private readonly double cpuClockHz;

    private double currentT;
    private double restoreEventT = -1;
    private double endEventT = -1;

    private int bufferPtr;
    private int writePtr;
    private bool firstData = true;
    private bool sendBreak = true;

    // RTSA level (high = read, low = write) and DTRB level (H->L starts the motor)
    private bool wrga = true;
    private bool mton = true;
    private bool sync;

    private bool motorOn;
    private bool accessed;

    /// <summary>Block structured cartridge image held by the drive.</summary>
    public QuickDiskImage Image { get; } = new();

    /// <summary>True while a cartridge is inserted.</summary>
    public bool IsInserted { get; private set; }

    /// <summary>True while the inserted cartridge is write protected.</summary>
    public bool IsProtected { get; private set; }

    /// <summary>Sets or clears write protection on the Quick Disk drive.</summary>
    public void SetProtected(bool value) => SetProtect(value);

    /// <summary>True while the head is at the home position (DCDB high).</summary>
    public bool IsHome { get; private set; } = true;

    /// <summary>True while the motor is spinning.</summary>
    public bool IsMotorOn => motorOn;

    /// <summary>True while the computer is actively driving the Quick Disk motor (DTRB low).</summary>
    public bool IsActiveIo => motorOn && !mton;

    /// <summary>File path of the currently inserted image (for write back).</summary>
    public string? FilePath { get; private set; }

    /// <summary>True while the drive is currently reading (RTSA high, motor on).</summary>
    public bool IsReading => motorOn && wrga;

    /// <summary>True while the drive is currently writing (RTSA low, motor on).</summary>
    public bool IsWriting => motorOn && !wrga;

    public QuickDisk(Z80Sio sio, double cpuClockHz)
    {
        this.sio = sio;
        this.cpuClockHz = cpuClockHz;
        Image.Clear();

        // SIO channel A: RTS = write gate, SYNC/HUNT output, receive requests
        // and the transmitted data/break; channel B: DTR = motor.
        sio.RtsChanged += (channel, isHigh) =>
        {
            if (channel == 0)
            {
                WriteRtsa(isHigh);
            }
        };
        sio.DtrChanged += (channel, isHigh) =>
        {
            if (channel == 1)
            {
                WriteMton(isHigh);
            }
        };
        sio.SyncOutputChanged += (channel, isHigh) =>
        {
            if (channel == 0)
            {
                WriteSync(isHigh);
            }
        };
        sio.ReceiveDrained += channel =>
        {
            if (channel == 0)
            {
                SendData();
            }
        };
        sio.DataSent += (channel, data) =>
        {
            if (channel == 0)
            {
                WriteReceivedData(data);
            }
        };
        sio.BreakOutputChanged += (channel, on) =>
        {
            if (channel == 0)
            {
                WriteReceivedBreak(on);
            }
        };
    }

    /// <summary>Resets the drive interface (the inserted cartridge is kept).</summary>
    public void Reset()
    {
        wrga = true;
        mton = true;
        sync = false;
        motorOn = false;
        accessed = false;
        restoreEventT = -1;
        endEventT = -1;

        SetInsert(IsInserted);
        SetProtect(IsProtected);
        SetHome(true);
    }

    /// <summary>Processes scheduled restore / end of disk events before the given T state.</summary>
    public void AdvanceTo(double tState)
    {
        while (true)
        {
            var earliest = double.PositiveInfinity;
            var isRestore = false;
            if (restoreEventT >= 0 && restoreEventT < earliest)
            {
                earliest = restoreEventT;
                isRestore = true;
            }

            if (endEventT >= 0 && endEventT < earliest)
            {
                earliest = endEventT;
                isRestore = false;
            }

            if (earliest > tState)
            {
                break;
            }

            currentT = earliest;
            if (isRestore)
            {
                restoreEventT = -1;
                Restore();
            }
            else
            {
                endEventT = -1;
                EndOfDisk();
            }
        }

        currentT = tState;
    }

    /// <summary>Inserts a disk image (qdf or mzt bytes) into the drive.</summary>
    public void OpenDisk(byte[] imageData, bool isTapeImage, string? filePath = null)
    {
        CloseDisk();

        if (isTapeImage)
        {
            Image.LoadMzt(imageData);
        }
        else
        {
            Image.LoadQdf(imageData);
        }

        FilePath = filePath;
        bufferPtr = 0;
        SetInsert(true);
        SetHome(true);
    }

    /// <summary>Loads a disk image file (.qdf / .q20 / .mzt) into the drive.</summary>
    public void OpenDisk(string path)
    {
        var data = File.ReadAllBytes(path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        OpenDisk(data, extension is ".mzt" or ".q20", path);
    }

    /// <summary>Removes the disk, writing modifications back to the image file.</summary>
    public void CloseDisk()
    {
        if (IsInserted && !IsProtected && Image.Modified && FilePath is not null)
        {
            var extension = Path.GetExtension(FilePath).ToLowerInvariant();
            var target = extension is ".mzt" or ".q20" or ".qdf"
                ? FilePath
                : FilePath + ".mzt";
            if (extension == ".qdf")
            {
                File.WriteAllBytes(target, Image.SaveQdf());
            }
            else
            {
                File.WriteAllBytes(target, Image.SaveMzt());
            }
        }

        ReleaseDisk();
        SetInsert(false);
        SetProtect(false);
        SetHome(true);
        restoreEventT = -1;
        endEventT = -1;
    }

    /// <summary>Discards the image without writing it back.</summary>
    public void ReleaseDisk()
    {
        Image.Clear();
        FilePath = null;
        bufferPtr = 0;
        writePtr = 0;
        firstData = sendBreak = true;
    }

    /// <summary>Reads and clears the access lamp flag (read_signal of the reference).</summary>
    public bool ReadAccessLamp()
    {
        var wasAccessed = accessed;
        accessed = false;
        return wasAccessed;
    }

    // --- SIO input signals -------------------------------------------------

    private void WriteRtsa(bool next)
    {
        if (wrga && !next)
        {
            // start to write
            firstData = true;
            writePtr = 0;
        }
        else if (!wrga && next)
        {
            // end to write
            WriteCrc();
        }

        wrga = next;
    }

    private void WriteMton(bool next)
    {
        if (mton && !next)
        {
            // H->L: start motor
            if (motorOn && wrga)
            {
                // restart to send
                SendData();
                RegisterEndEvent();
            }
            else
            {
                // start motor and restore to home position
                motorOn = true;
                RegisterRestoreEvent();
                CancelEndEvent();
            }
        }
        else if (!mton && next)
        {
            // L->H: home signal goes high
            SetHome(true);
        }

        mton = next;
    }

    private void WriteSync(bool next)
    {
        // SIO entered hunt/sync phase
        sync = next;
        if (sync)
        {
            // finish a pending write and start to send for verify
            if (!wrga)
            {
                WriteCrc();
                wrga = true;
            }

            SendData();
        }
    }

    private void WriteReceivedData(int data)
    {
        if (!IsWriting)
        {
            return;
        }

        if (firstData)
        {
            // write sync chars at the top of message
            bufferPtr = Image.WriteEntry(bufferPtr, QuickDiskImage.DataSync);
            bufferPtr = Image.WriteEntry(bufferPtr, QuickDiskImage.DataSync);
            firstData = false;
        }

        bufferPtr = Image.WriteEntry(bufferPtr, (ushort)data);
        writePtr = bufferPtr;
        accessed = true;
        UpdateEndEvent();
    }

    private void WriteReceivedBreak(bool on)
    {
        if (!on || !IsWriting)
        {
            return;
        }

        WriteCrc();
        bufferPtr = Image.WriteEntry(bufferPtr, QuickDiskImage.DataBreak);
        firstData = true;
        writePtr = 0;
        accessed = true;
        UpdateEndEvent();
    }

    private void UpdateEndEvent()
    {
        if (bufferPtr < QuickDiskImage.BufferSize)
        {
            RegisterEndEvent();
        }
        else
        {
            CancelEndEvent();
            EndOfDisk();
        }
    }

    /// <summary>
    /// Streams buffer entries into the SIO. Sends at most one data byte per
    /// call (the receiver paces the stream through RXDONE requests); only
    /// block break markers are skipped in a loop.
    /// </summary>
    private void SendData()
    {
        if (!IsReading || restoreEventT >= 0)
        {
            return;
        }

        while (true)
        {
            if (bufferPtr < QuickDiskImage.BufferSize && Image.Buffer[bufferPtr] != QuickDiskImage.DataEmpty)
            {
                if (Image.Buffer[bufferPtr] == QuickDiskImage.DataBreak)
                {
                    // send break signal
                    if (sendBreak)
                    {
                        sio.WriteSignal(SioSignal.Break, 0, 1, 1);
                        sendBreak = false;
                    }

                    // wait until the SIO enters hunt/sync phase
                    if (!sync)
                    {
                        return;
                    }

                    bufferPtr++;
                    continue;
                }

                // send data
                sio.ReceiveByte(0, Image.Buffer[bufferPtr++] & 0xFF);
                sendBreak = true;
                accessed = true;
                RegisterEndEvent();
                return;
            }
            else
            {
                // reached to end of disk
                CancelEndEvent();
                EndOfDisk();
                return;
            }
        }
    }

    /// <summary>Appends the CRC and trailing sync/break entries after written data.</summary>
    private void WriteCrc()
    {
        if (!wrga && writePtr != 0)
        {
            bufferPtr = writePtr;
            bufferPtr = Image.WriteEntry(bufferPtr, QuickDiskImage.DataCrc);
            bufferPtr = Image.WriteEntry(bufferPtr, QuickDiskImage.DataCrc);
            bufferPtr = Image.WriteEntry(bufferPtr, QuickDiskImage.DataSync);
            bufferPtr = Image.WriteEntry(bufferPtr, QuickDiskImage.DataSync);
            bufferPtr = Image.WriteEntry(bufferPtr, QuickDiskImage.DataBreak);
            bufferPtr--; // keep the break marker pending for the next message
        }

        writePtr = 0;
    }

    /// <summary>The head reached the home position: rewind and start sending.</summary>
    private void Restore()
    {
        SetHome(false);
        bufferPtr = 0;
        firstData = sendBreak = true;

        // start to send
        SendData();
    }

    /// <summary>The head reached the end of the disk.</summary>
    private void EndOfDisk()
    {
        // write crc
        WriteCrc();

        if (mton || !wrga)
        {
            // motor not requested by the computer, or writing: stop the motor
            motorOn = false;
        }
        else
        {
            // keep spinning: rewind to the home position
            RegisterRestoreEvent();
        }

        SetHome(true);
    }

    private void SetInsert(bool value)
    {
        // DCD-A: low = inserted
        sio.WriteSignal(SioSignal.Dcd, 0, value ? 0u : 1u, 1);
        IsInserted = value;
    }

    private void SetProtect(bool value)
    {
        // CTS-A: high = protected
        sio.WriteSignal(SioSignal.Cts, 0, value ? 1u : 0u, 1);
        IsProtected = value;
    }

    private void SetHome(bool value)
    {
        if (IsHome != value)
        {
            // DCD-B: low = at the home position
            sio.WriteSignal(SioSignal.Dcd, 1, value ? 1u : 0u, 1);
            IsHome = value;
        }
    }

    private void RegisterRestoreEvent()
    {
        if (restoreEventT < 0)
        {
            restoreEventT = currentT + RestorePeriodSeconds * cpuClockHz;
        }
    }

    private void RegisterEndEvent() => endEventT = currentT + EndPeriodSeconds * cpuClockHz;

    private void CancelEndEvent() => endEventT = -1;

    internal State.QuickDiskMediaSnapshot CaptureMediaSnapshot(State.QuickDiskMediaSnapshot? previous)
    {
        if (!IsInserted)
        {
            return State.QuickDiskMediaSnapshot.Empty;
        }

        if (previous is not null &&
            previous.IsInserted &&
            previous.BufferVersion == Image.BufferVersion &&
            previous.IsProtected == IsProtected &&
            string.Equals(previous.FilePath, FilePath, StringComparison.Ordinal))
        {
            return previous;
        }

        return Image.CaptureSnapshot(FilePath, IsInserted, IsProtected);
    }

    internal void RestoreMediaSnapshot(State.QuickDiskMediaSnapshot snapshot)
    {
        // Note: Do not call CloseDisk() here; restoring state must not overwrite files on disk
        // or re-trigger SIO DCD/CTS interrupt edges (Z80Sio state is restored directly).
        Image.RestoreSnapshot(snapshot);
        FilePath = snapshot.FilePath;
        IsInserted = snapshot.IsInserted;
        IsProtected = snapshot.IsProtected;
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(currentT);
        writer.Write(restoreEventT);
        writer.Write(endEventT);
        writer.Write(bufferPtr);
        writer.Write(writePtr);
        writer.Write(firstData);
        writer.Write(sendBreak);
        writer.Write(wrga);
        writer.Write(mton);
        writer.Write(sync);
        writer.Write(motorOn);
        writer.Write(accessed);
        writer.Write(IsInserted);
        writer.Write(IsProtected);
        writer.Write(IsHome);
    }

    internal void LoadState(BinaryReader reader)
    {
        currentT = reader.ReadDouble();
        restoreEventT = reader.ReadDouble();
        endEventT = reader.ReadDouble();
        bufferPtr = reader.ReadInt32();
        writePtr = reader.ReadInt32();
        firstData = reader.ReadBoolean();
        sendBreak = reader.ReadBoolean();
        wrga = reader.ReadBoolean();
        mton = reader.ReadBoolean();
        sync = reader.ReadBoolean();
        motorOn = reader.ReadBoolean();
        accessed = reader.ReadBoolean();
        IsInserted = reader.ReadBoolean();
        IsProtected = reader.ReadBoolean();
        IsHome = reader.ReadBoolean();
    }
}
