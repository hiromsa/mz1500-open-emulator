using Mz1500.Core.Cpu;
using Mz1500.Core.Input;
using Mz1500.Core.Io;
using Mz1500.Core.Memory;
using Mz1500.Core.Sound;
using Mz1500.Core.Sound.Reverb;
using Mz1500.Core.State;
using Mz1500.Core.Storage;
using Mz1500.Core.Video;

namespace Mz1500.Core.Machine;

/// <summary>
/// The complete MZ-1500 virtual machine: connects all devices and drives them
/// at scanline granularity (262 scanlines per frame, 228 CPU T states per scanline).
/// </summary>
public sealed class Mz1500Machine
{
    private readonly IoPortBus ioBus;
    private readonly Z80MemoryBus memoryBus;
    private readonly VideoStatusPort videoStatus = new();

    private int currentScanline;
    private int scanlinePhase;
    private long frameStartTStates;
    private long nextTempoToggle = HardwareConstants.TempoToggleTStates;
    private long nextBlinkToggle = HardwareConstants.BlinkToggleTStates;
    private bool blink;
    private bool soundGateEnabled;
    private bool pitOut2;
    private bool pc2Gate;

    // Both DCSG variants exist side by side; the active pair is what the mixer,
    // the PSG ports and the public properties see. The stock sound is the retro
    // pair (flip-flop square waves), the wavetable pair is opt-in.
    private readonly Sn76489An psgLeftRetro;
    private readonly Sn76489An psgRightRetro;
    private readonly WavetableDcsg psgLeftWavetable;
    private readonly WavetableDcsg psgRightWavetable;
    private DcsgChipBase psgLeftActive;
    private DcsgChipBase psgRightActive;
    private DcsgWaveform dcsgWaveform = DcsgWaveform.RoundedSaw;
    private bool dcsgWavetableEnabled;

    /// <summary>Memory system (RAM, ROM images, VRAM, PCG RAM, bank switching).</summary>
    public Mz1500Memory Memory { get; } = new();

    /// <summary>8255 PPI at E000h-E003h.</summary>
    public I8255 Ppi { get; } = new();

    /// <summary>8253 PIT at E004h-E007h (channel 0 drives the BEEP).</summary>
    public I8253 Pit { get; } = new(HardwareConstants.PitChannel0ClockHz, HardwareConstants.CpuClockHz);

    /// <summary>Keyboard matrix read through the 8255.</summary>
    public KeyboardMatrix Keyboard { get; } = new();

    /// <summary>Optional AM7J ATARI joystick adapter connected to E008h.</summary>
    public Am7jAdapter Am7j { get; } = new();

    /// <summary>Automated key typing (types a key sequence after a media insert).</summary>
    public KeyboardAutoTyper AutoKey { get; private set; } = null!;

    /// <summary>Charges CPU wait states for video memory / monitor ROM accesses.</summary>
    public Video.VideoWaitController VideoWait { get; }

    /// <summary>Z80 PIO at ports FCh-FFh (8253 status inputs, printer).</summary>
    public Z80Pio Pio { get; } = new();

    /// <summary>Text screen state (priority and palette).</summary>
    public TextScreen Screen { get; }

    /// <summary>Text/PCG screen renderer.</summary>
    public TextScreenRenderer Renderer { get; }

    /// <summary>Z80 CPU.</summary>
    public Z80Cpu Cpu { get; }

    /// <summary>Left channel PSG (port F2h / E9h). The machine switches between
    /// the retro chip (stock square wave) and the wavetable chip by sound style.</summary>
    public DcsgChipBase PsgLeft => psgLeftActive;

    /// <summary>Right channel PSG (port F3h / E9h).</summary>
    public DcsgChipBase PsgRight => psgRightActive;

    /// <summary>BEEP source: 8253 channel 0 output gated by 8255 port C bit 0.</summary>
    public Pcm1Bit Beep { get; }

    /// <summary>CMT (data recorder EAR) audio monitor source, mixed at modest volume.</summary>
    public Pcm1Bit TapeAudio { get; }

    /// <summary>Optional YM2151 (OPM) FM sound board (I/O ports 0708h/0709h).</summary>
    public Ym2151 Opm { get; }

    /// <summary>All sound chips of the machine.</summary>
    public SoundMixer Mixer { get; }

    /// <summary>Sound sample generation and output buffer.</summary>
    public SoundSystem Sound { get; }

    /// <summary>Z80 SIO serving the quick disk (ports F4h-F7h).</summary>
    public Z80Sio QdSio { get; }

    /// <summary>Quick Disk drive connected to the quick disk SIO.</summary>
    public QuickDisk QuickDisk { get; }

    /// <summary>MB8876 floppy disk controller (4 drives max, 2 exposed in UI).</summary>
    public Mb8876Fdc FloppyController { get; }

    /// <summary>MZ-1E05 floppy disk I/O interface (ports D8h-DFh).</summary>
    public FloppyDiskInterface FloppyInterface { get; }

    /// <summary>Enables or disables the optional MZ-1E05 floppy disk interface.</summary>
    public bool FloppyEnabled
    {
        get => FloppyInterface.Enabled;
        set
        {
            FloppyInterface.Enabled = value;
            if (!value)
            {
                FloppyInterface.Reset();
            }
        }
    }

    /// <summary>Cassette tape (CMT) data recorder on 8255 port C.</summary>
    public DataRecorder DataRecorder { get; }

    /// <summary>MZ-1R18 64 KB RAM file expansion board (ports EAh/EBh).</summary>
    public RamFileBoard RamFile { get; }

    /// <summary>Enables or disables the optional MZ-1R18 64 KB RAM file board.</summary>
    public bool RamFileEnabled
    {
        get => RamFile.Enabled;
        set => RamFile.Enabled = value;
    }

    /// <summary>MZ-1R12 32 KB CMOS RAM expansion board (ports F8h-FAh).</summary>
    public CmosRamBoard CmosRam { get; } = new();

    /// <summary>Enables or disables the optional MZ-1R12 CMOS RAM board.</summary>
    public bool CmosRamEnabled
    {
        get => CmosRam.Enabled;
        set => CmosRam.Enabled = value;
    }

    /// <summary>Current frame buffer: 320x200 bytes of color numbers (0-7),
    /// before the F1h palette (applied at display time).</summary>
    public byte[] FrameBuffer { get; } = new byte[HardwareConstants.ScreenWidth * HardwareConstants.ScreenHeight];

    /// <summary>Number of executed frames since the last reset.</summary>
    public long FrameCount { get; private set; }

    /// <summary>Current scanline within the active frame (0-261).</summary>
    public int CurrentScanline => currentScanline;

    /// <summary>Attached CPU/memory/sound debugger state and trace log.</summary>
    public Debugger.MachineDebugger Debugger { get; } = new();

    /// <summary>Side-effect-free memory read for debugger disassembly and hex dumps.</summary>
    public byte PeekMemory(int address) => Memory.Read(address);

    /// <summary>Direct memory write from debugger hex/memory editor.</summary>
    public void PokeMemory(int address, byte value) => Memory.Write(address, value);

    public Mz1500Machine()
    {
        AutoKey = new KeyboardAutoTyper(Keyboard);
        Screen = new TextScreen(Memory);
        Renderer = new TextScreenRenderer(Memory, Screen);

        // Sound devices: the two DCSGs feed opposite channels of the stereo
        // output, the BEEP (internal speaker) feeds both channels. The stock
        // machine uses the retro chips (flip-flop square waves); the wavetable
        // variants can be enabled at run time without interrupting playback.
        psgLeftRetro = new Sn76489An(HardwareConstants.CpuClockHz, leftGain: 1.0, rightGain: 0.0);
        psgRightRetro = new Sn76489An(HardwareConstants.CpuClockHz, leftGain: 0.0, rightGain: 1.0);
        psgLeftWavetable = new WavetableDcsg(HardwareConstants.CpuClockHz, leftGain: 1.0, rightGain: 0.0);
        psgRightWavetable = new WavetableDcsg(HardwareConstants.CpuClockHz, leftGain: 0.0, rightGain: 1.0);
        psgLeftWavetable.SetWaveform(dcsgWaveform);
        psgRightWavetable.SetWaveform(dcsgWaveform);
        psgLeftActive = psgLeftRetro;
        psgRightActive = psgRightRetro;
        Beep = new Pcm1Bit(
            HardwareConstants.CpuClockHz,
            staticThresholdTStates: 2 * HardwareConstants.TStatesPerFrame);
        TapeAudio = new Pcm1Bit(
            HardwareConstants.CpuClockHz,
            peakAmplitude: 4000,
            staticThresholdTStates: 2 * HardwareConstants.TStatesPerFrame);
        TapeAudio.LeftGain = 0.40;
        TapeAudio.RightGain = 0.40;
        Opm = new Ym2151(HardwareConstants.CpuClockHz);
        Mixer = new SoundMixer();
        Mixer.Add(PsgLeft);
        Mixer.Add(PsgRight);
        Mixer.Add(Beep);
        Mixer.Add(TapeAudio);
        Mixer.Add(Opm);
        Sound = new SoundSystem(Mixer, HardwareConstants.CpuClockHz);

        // Master reverb over the whole mixed stream (bypassed by default, so
        // the stock machine sound is unchanged until it is switched on).
        Reverb = new AlgorithmicReverb();
        Sound.AddEffect(Reverb);

        // Quick disk: the SIO occupies F4h-F7h, the drive is wired to its
        // channel A (data) and channel B DTR (motor) lines.
        QdSio = new Z80Sio(HardwareConstants.CpuClockHz, basePort: 0xF4);
        QuickDisk = new QuickDisk(QdSio, HardwareConstants.CpuClockHz);
        QdSio.SetTxClock(0, HardwareConstants.QuickDiskSioClockHz);
        QdSio.SetRxClock(0, HardwareConstants.QuickDiskSioClockHz);
        QdSio.SetTxClock(1, HardwareConstants.QuickDiskSioClockHz);
        QdSio.SetRxClock(1, HardwareConstants.QuickDiskSioClockHz);

        // Floppy disk controller (MB8876) + MZ-1E05 interface (ports D8h-DFh).
        FloppyController = new Mb8876Fdc(HardwareConstants.CpuClockHz);
        for (var drive = 0; drive < Mb8876Fdc.MaxDrive; drive++)
        {
            FloppyController.SetDriveType(drive, FloppyMediaType.Media2DD);
        }

        FloppyInterface = new FloppyDiskInterface(FloppyController, HardwareConstants.CpuClockHz);

        // Data recorder: port C bit 3 (TRIG) toggles the motor remote signal,
        // which is reported on bit 4; the played back EAR signal drives bit 5.
        DataRecorder = new DataRecorder(HardwareConstants.CpuClockHz);
        DataRecorder.RemoteChanged += Ppi.SetMotorRemote;
        DataRecorder.EarChanged += ear =>
        {
            Ppi.SetEar(ear);
            if (!Sound.SuppressSynthesis)
            {
                TapeAudio.SetSignal(ear, Cpu?.TStatesElapsed ?? 0);
            }
        };

        RamFile = new RamFileBoard(() => (byte)Cpu!.Registers.B);

        memoryBus = new Z80MemoryBus(Memory, Ppi, Pit, videoStatus);
        videoStatus.SetJoystickAdapter(Am7j, () => Cpu!.TStatesElapsed);
        ioBus = CreateIoBus();
        Cpu = new Z80Cpu(memoryBus, ioBus);

        // Advance the data recorder to the exact CPU T-state whenever port C is
        // read or written so EAR pulse edges and TRIG edges have sample accuracy.
        Ppi.PortCReading = () => DataRecorder.AdvanceTo(Cpu.TStatesElapsed);
        Ppi.PortCWritten += value =>
        {
            DataRecorder.AdvanceTo(Cpu.TStatesElapsed);
            DataRecorder.WritePortC(value);
        };

        // Video memory bus arbitration: display period accesses to the text
        // VRAM / PCG RAM stall the CPU until H-BLANK, monitor ROM accesses
        // take one extra clock (memory.cpp WAIT line model).
        VideoWait = new VideoWaitController(Memory);
        memoryBus.MemoryAccessHook = VideoWait.OnMemoryAccess;
        VideoWait.AttachCpu(Cpu);
        Opm.SetClockProvider(() => Cpu.TStatesElapsed);
        FloppyController.SetClockProvider(() => Cpu.TStatesElapsed);
        FloppyInterface.SetClockProvider(() => Cpu.TStatesElapsed);

        // Interrupt sources: the PIO has the higher daisy chain priority, so it
        // must be registered before the quick disk SIO. The direct timer line
        // (8253 OUT#2 AND 8255 PC2, no vector) has the lowest priority.
        Cpu.RegisterInterruptSource(new PioInterruptSource(Pio));
        Cpu.RegisterInterruptSource(new SioInterruptSource(QdSio));
        Cpu.RegisterInterruptSource(new FloppyInterruptSource(FloppyInterface));
        Cpu.RegisterInterruptSource(new TimerInterruptSource(() => pitOut2 && pc2Gate));

        // Port A of the 8255 drives the keyboard scan column strobe, port B
        // returns the key matrix row data.
        Ppi.PortAWritten += data => Keyboard.SetColumn(data);
        Ppi.PortBDataSource = Keyboard.GetPortBData;

        // Port C bit 0 masks the BEEP output (sound gate).
        Ppi.PortCWritten += OnPortCWritten;

        // 8253 channel 0 output is ANDed with the sound gate before the speaker.
        Pit.OutputChanged += OnPitOutputChanged;

        // Writing E008h sets the gate of the 8253 channel 0 (BEEP) counter:
        // software stops the tone by gating the counter off (bit 0 = 0).
        videoStatus.Gate0Changed += on => Pit.SetGate(0, on);

        Opm.RegisterWritten += (reg, val) =>
            Debugger.RecordYm2151Write(FrameCount, currentScanline, Cpu.Registers.PC, reg, val);
        Debugger.StateChanged += SyncDebugHooks;
        SyncDebugHooks();
    }

    /// <summary>Rebinds CPU and memory debug hooks only when breakpoints, watchpoints, or sound breaks are active.</summary>
    public void SyncDebugHooks()
    {
        var needCpuHook = Debugger.HasActiveCpuHooks
            || Debugger.HasActiveMemoryHooks
            || Debugger.SoundBreakChip.HasValue;
        Cpu.BreakBeforeInstruction = needCpuHook ? CheckBreakBeforeInstruction : null;
        memoryBus.DebugAccessHook = Debugger.HasActiveMemoryHooks ? Debugger.OnMemoryAccess : null;
    }

    private bool CheckBreakBeforeInstruction(ushort pc)
    {
        if (Debugger.DidBreak)
        {
            return true;
        }

        var len = 1;
        if (Debugger.HasActiveMemoryHooks)
        {
            len = Mz1500.Core.Debugger.Z80Disassembler.DisassembleAt(PeekMemory, pc).Length;
        }

        return Debugger.ShouldBreakBeforeInstruction(pc, len);
    }

    private void OnPortCWritten(byte value)
    {
        soundGateEnabled = (value & 0x01) != 0;
        UpdateBeepSignal(Pit.GetOutput(0), Cpu.TStatesElapsed);

        // Port C bit 2 gates the 8253 OUT#2 onto the Z80 interrupt line.
        pc2Gate = (value & 0x04) != 0;
    }

    private void OnPitOutputChanged(int channel, bool level, double tState)
    {
        switch (channel)
        {
            case 0:
                // OUT0 drives the speaker (gated by port C bit 0) and the PIO
                // port A bit 4 input.
                UpdateBeepSignal(level, tState);
                Pio.SetPortAInput(0x10, level ? (byte)0x10 : (byte)0x00);
                break;
            case 1:
                // OUT1 drives the channel 2 clock line directly; its falling
                // edges clock the channel 2 counter (divide chain).
                Pit.WriteClockLine(2, level, tState);

                break;
            case 2:
                // OUT2 drives the PIO port A bit 5 input and (ANDed with the
                // 8255 port C bit 2 gate) the Z80 interrupt line directly.
                pitOut2 = level;
                Pio.SetPortAInput(0x20, level ? (byte)0x20 : (byte)0x00);
                break;
        }
    }

    private void UpdateBeepSignal(bool pitOutput, double tState) =>
        Beep.SetSignal(pitOutput && soundGateEnabled, tState);

    private IoPortBus CreateIoBus()
    {
        var bus = new IoPortBus();
        bus.Register(new MemoryBankPorts(Memory)); // E0h-E6h
        bus.Register(Screen); // F0h/F1h
        bus.Register(FloppyInterface); // D8h-DFh: MZ-1E05 + MB8876 FDC
        var psgPorts = new PsgPorts(() => PsgLeft, () => PsgRight); // E9h/F2h/F3h
        psgPorts.PortWritten += (port, val) =>
            Debugger.RecordDcsgWrite(FrameCount, currentScanline, Cpu.Registers.PC, port, val);
        bus.Register(psgPorts);
        bus.Register(RamFile); // EAh/EBh: MZ-1R18 64 KB RAM file
        bus.Register(CmosRam); // F8h-FAh: MZ-1R12 32 KB CMOS RAM board
        bus.Register(new Ym2151Ports(Opm)); // 0708h/0709h: optional OPM board (low byte 08h/09h)
        bus.Register(QdSio); // F4h-F7h: quick disk Z80 SIO
        bus.Register(Pio); // FCh-FFh: Z80 PIO
        return bus;
    }

    /// <summary>
    /// Loads the ROM images (IPL.ROM, FONT.ROM, EXT.ROM) from the given directory.
    /// Missing files reset the corresponding ROM area to its empty fill pattern.
    /// </summary>
    public void LoadRoms(string romDirectory) => LoadRoms(romDirectory, romDirectory);

    /// <summary>
    /// Loads the monitor ROMs (IPL.ROM, EXT.ROM) from <paramref name="monitorRomDirectory"/>
    /// and the character generator ROM (FONT.ROM) from <paramref name="fontRomDirectory"/>.
    /// When <paramref name="fontRomDirectory"/> is null or whitespace, <paramref name="monitorRomDirectory"/> is used.
    /// Missing files reset the corresponding ROM area to its empty fill pattern.
    /// </summary>
    public void LoadRoms(string? monitorRomDirectory, string? fontRomDirectory)
    {
        LoadRomImage(monitorRomDirectory, "IPL.ROM", Memory.LoadIplRom);
        LoadRomImage(monitorRomDirectory, "EXT.ROM", Memory.LoadExtRom);

        var resolvedFontDirectory = string.IsNullOrWhiteSpace(fontRomDirectory)
            ? monitorRomDirectory
            : fontRomDirectory;
        LoadRomImage(resolvedFontDirectory, "FONT.ROM", Memory.LoadFontRom);
    }

    private static void LoadRomImage(string? directory, string fileName, Action<byte[]> loader)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            var path = Path.Combine(directory, fileName);
            if (File.Exists(path))
            {
                loader(File.ReadAllBytes(path));
                return;
            }
        }

        loader([]);
    }

    /// <summary>Resets the whole machine to its power-on state.</summary>
    public void Reset()
    {
        Memory.Reset();
        Ppi.Reset();
        Pit.Reset();
        Pio.Reset();
        Opm.Reset();
        Keyboard.Reset();
        Am7j.Reset();
        AutoKey.Cancel();
        Screen.Reset();
        Cpu.Reset();
        QdSio.Reset();
        QuickDisk.Reset();
        FloppyInterface.Reset();
        Array.Clear(FrameBuffer, 0, FrameBuffer.Length);

        // After a reset the external clock lines are high: OUT1 (channel 2's
        // clock) is high and the BLANK derived channel 1 clock starts inside
        // the blanking period, so the first WriteClockLine(1, false) at clock
        // 160 must be seen as a falling edge.
        Pit.WriteClockLine(1, true, 0);
        Pit.WriteClockLine(2, true, 0);

        DataRecorder.Reset(); // rewinds the tape and clears the motor/EAR lines
        DataRecorder.ResetClock(); // align recorder timeline with CPU TStatesElapsed = 0
        Ppi.SetVBlank(false);
        Ppi.SetBlink(false);
        videoStatus.HBlank = false;
        videoStatus.Tempo = false;
        blink = false;
        soundGateEnabled = false;
        pitOut2 = false;
        pc2Gate = false;

        Mixer.Reset();
        Sound.Reset();
        RamFile.ResetAddress();
        CmosRam.ResetAddress();

        FrameCount = 0;
        currentScanline = 0;
        scanlinePhase = 0;
        frameStartTStates = 0;
        nextTempoToggle = HardwareConstants.TempoToggleTStates;
        nextBlinkToggle = HardwareConstants.BlinkToggleTStates;
        Debugger.ResetRuntimeTrackers();
    }

    /// <summary>
    /// Installs or removes the optional YM2151 (OPM) board. Without the board
    /// the I/O ports do not respond (reads return FFh) and the chip is not mixed.
    /// Re-installing resets the chip, like powering it up.
    /// </summary>
    public bool OpmEnabled
    {
        get => Opm.Enabled;
        set
        {
            if (Opm.Enabled == value)
            {
                return;
            }

            Opm.Enabled = value;
            if (value)
            {
                Opm.Initialize(Sound.SampleRate);
                Mixer.Add(Opm);
            }
            else
            {
                Mixer.Remove(Opm);
                Opm.Reset();
            }

            ApplyMonitorSwitches();
        }
    }

    /// <summary>Sets the YM2151 chip clock in Hz (4000000 reference / 3579545 standard).</summary>
    public void SetOpmChipClock(int clockHz) => Opm.SetChipClock(clockHz);

    // DCSG sound style (wavetable mode) and the master reverb. Both are off by
    // default, so nothing changes for the stock machine sound.

    /// <summary>Switches the tone generators of both DCSGs to the wavetable
    /// mode (modern sound). Off = the original flip-flop square waves. The chip
    /// state is carried over, so a playing song keeps running.</summary>
    public bool DcsgWavetableEnabled
    {
        get => dcsgWavetableEnabled;
        set
        {
            if (dcsgWavetableEnabled == value)
            {
                return;
            }

            dcsgWavetableEnabled = value;
            SwitchDcsgChips();
        }
    }

    /// <summary>Wave table used by the wavetable tone generators (applied to
    /// all six tone channels of both chips).</summary>
    public DcsgWaveform DcsgWaveform
    {
        get => dcsgWaveform;
        set
        {
            dcsgWaveform = value;
            psgLeftWavetable.SetWaveform(value);
            psgRightWavetable.SetWaveform(value);
        }
    }

    /// <summary>Master algorithmic reverb applied to the mixed output
    /// (disabled by default; wet / room size / damping are adjustable).</summary>
    public AlgorithmicReverb Reverb { get; }

    /// <summary>Whether the master reverb is mixed into the output.</summary>
    public bool ReverbEnabled
    {
        get => Reverb.Enabled;
        set => Reverb.Enabled = value;
    }

    /// <summary>Sets the wet level of the reverb (0-1, level of the tail).</summary>
    public void SetReverbMix(double wet) => Reverb.Wet = (float)Math.Clamp(wet, 0.0, 1.0);

    /// <summary>Sets the room size of the reverb (0-1, scales the decay length).</summary>
    public void SetReverbRoomSize(double roomSize) => Reverb.RoomSize = (float)Math.Clamp(roomSize, 0.0, 1.0);

    /// <summary>Sets the damping of the reverb (0-1, absorption of high frequencies).</summary>
    public void SetReverbDamping(double damping) => Reverb.Damping = (float)Math.Clamp(damping, 0.0, 1.0);

    /// <summary>Sets the reverb pre-delay in milliseconds (0-100, the dry
    /// attack precedes the tail by this time).</summary>
    public void SetReverbPreDelay(double milliseconds) =>
        Reverb.PreDelayMs = (float)Math.Clamp(milliseconds, 0.0, 100.0);

    /// <summary>Swaps the active DCSG chips (retro &lt;-&gt; wavetable), carrying
    /// the chip state over so that a playing song is not interrupted.</summary>
    private void SwitchDcsgChips()
    {
        DcsgChipBase newLeft = dcsgWavetableEnabled ? psgLeftWavetable : psgLeftRetro;
        DcsgChipBase newRight = dcsgWavetableEnabled ? psgRightWavetable : psgRightRetro;
        if (newLeft == psgLeftActive)
        {
            return;
        }

        newLeft.CopyStateFrom(psgLeftActive);
        newRight.CopyStateFrom(psgRightActive);
        newLeft.Initialize(Sound.SampleRate);
        newRight.Initialize(Sound.SampleRate);
        Mixer.Remove(psgLeftActive);
        Mixer.Remove(psgRightActive);
        Mixer.Add(newLeft);
        Mixer.Add(newRight);
        psgLeftActive = newLeft;
        psgRightActive = newRight;
        ApplyDcsgGains(0);
        ApplyDcsgGains(1);
        ApplyMonitorSwitches();
    }

    // DCSG / BEEP / OPM volume, pan, and monitor switches (sound debugging),
    // applied immediately so the GUI can change them while a song plays.
    private readonly double[] dcsgVolumes = [1.0, 1.0];
    private readonly AudioPan[] dcsgPans = [AudioPan.Center, AudioPan.Center];
    private readonly DcsgChannelSwitch[,] dcsgSwitches = new DcsgChannelSwitch[2, 4];
    private DcsgChannelSwitch beepSwitch;
    private readonly DcsgChannelSwitch[] opmSwitches = new DcsgChannelSwitch[8];

    /// <summary>Sets the DCSG volume of one chip (0 = left PSG, 1 = right PSG)
    /// as a linear gain (1.0 = full level).</summary>
    public void SetDcsgVolume(int chipIndex, double volume)
    {
        dcsgVolumes[chipIndex] = Math.Clamp(volume, 0.0, 1.0);
        ApplyDcsgGains(chipIndex);
    }

    /// <summary>Sets the stereo pan of one DCSG chip (five steps, default center).</summary>
    public void SetDcsgPan(int chipIndex, AudioPan pan)
    {
        dcsgPans[chipIndex] = pan;
        ApplyDcsgGains(chipIndex);
    }

    /// <summary>Current stereo pan of one DCSG chip.</summary>
    public AudioPan GetDcsgPan(int chipIndex) => dcsgPans[chipIndex];

    private void ApplyDcsgGains(int chipIndex)
    {
        var chip = chipIndex == 0 ? PsgLeft : PsgRight;
        var (left, right) = AudioPanGains.GetGains(dcsgPans[chipIndex]);
        chip.LeftGain = dcsgVolumes[chipIndex] * left;
        chip.RightGain = dcsgVolumes[chipIndex] * right;
    }

    /// <summary>Sets the monitor switch (On / Solo / Mute) of one DCSG channel
    /// (chipIndex 0 = left PSG, 1 = right PSG; channel 0-2 = tone, 3 = noise).</summary>
    public void SetDcsgChannelSwitch(int chipIndex, int channel, DcsgChannelSwitch value)
    {
        dcsgSwitches[chipIndex, channel] = value;
        ApplyMonitorSwitches();
    }

    /// <summary>Current monitor switch of one DCSG channel.</summary>
    public DcsgChannelSwitch GetDcsgChannelSwitch(int chipIndex, int channel) =>
        dcsgSwitches[chipIndex, channel];

    /// <summary>Sets the monitor switch (On / Solo / Mute) of the BEEP speaker channel.</summary>
    public void SetBeepSwitch(DcsgChannelSwitch value)
    {
        beepSwitch = value;
        ApplyMonitorSwitches();
    }

    /// <summary>Current monitor switch of the BEEP speaker channel.</summary>
    public DcsgChannelSwitch GetBeepSwitch() => beepSwitch;

    /// <summary>Sets the monitor switch (On / Solo / Mute) of one YM2151 FM channel (0-7).</summary>
    public void SetOpmChannelSwitch(int channel, DcsgChannelSwitch value)
    {
        opmSwitches[channel & 7] = value;
        ApplyMonitorSwitches();
    }

    /// <summary>Current monitor switch of one YM2151 FM channel (0-7).</summary>
    public DcsgChannelSwitch GetOpmChannelSwitch(int channel) => opmSwitches[channel & 7];

    /// <summary>Whether the DCSG channel is audible under the current monitor switches.</summary>
    public bool IsDcsgChannelAudible(int chipIndex, int channel) =>
        IsSwitchAudible(dcsgSwitches[chipIndex, channel], IsAnySoloActive());

    /// <summary>Whether BEEP output is audible under the current monitor switches.</summary>
    public bool IsBeepAudible() => IsSwitchAudible(beepSwitch, IsAnySoloActive());

    /// <summary>Whether an enabled YM2151 FM channel (0-7) is audible under the current monitor switches.</summary>
    public bool IsOpmChannelAudible(int channel) =>
        OpmEnabled && IsSwitchAudible(opmSwitches[channel & 7], IsAnySoloActive());

    private static bool IsSwitchAudible(DcsgChannelSwitch value, bool anySolo) =>
        value != DcsgChannelSwitch.Mute && (!anySolo || value == DcsgChannelSwitch.Solo);

    private bool IsAnySoloActive()
    {
        for (var chip = 0; chip < 2; chip++)
        {
            for (var ch = 0; ch < 4; ch++)
            {
                if (dcsgSwitches[chip, ch] == DcsgChannelSwitch.Solo)
                {
                    return true;
                }
            }
        }

        if (beepSwitch == DcsgChannelSwitch.Solo)
        {
            return true;
        }

        if (OpmEnabled)
        {
            for (var ch = 0; ch < opmSwitches.Length; ch++)
            {
                if (opmSwitches[ch] == DcsgChannelSwitch.Solo)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void ApplyMonitorSwitches()
    {
        var anySolo = IsAnySoloActive();
        for (var chip = 0; chip < 2; chip++)
        {
            var psg = chip == 0 ? PsgLeft : PsgRight;
            for (var ch = 0; ch < 4; ch++)
            {
                psg.SetChannelMuted(ch, !IsSwitchAudible(dcsgSwitches[chip, ch], anySolo));
            }
        }

        Beep.SetMonitorMuted(!IsSwitchAudible(beepSwitch, anySolo));
        TapeAudio.SetMonitorMuted(anySolo);

        for (var ch = 0; ch < opmSwitches.Length; ch++)
        {
            Opm.SetChannelMuted(ch, !OpmEnabled || !IsSwitchAudible(opmSwitches[ch], anySolo));
        }
    }

    /// <summary>Snapshot of the DCSG channel meter levels (index = chipIndex * 4 +
    /// channel, 0-1). Read from the UI thread; values may lag one mixing batch.</summary>
    public float[] GetDcsgChannelLevels() =>
    [
        PsgLeft.GetChannelLevel(0), PsgLeft.GetChannelLevel(1),
        PsgLeft.GetChannelLevel(2), PsgLeft.GetChannelLevel(3),
        PsgRight.GetChannelLevel(0), PsgRight.GetChannelLevel(1),
        PsgRight.GetChannelLevel(2), PsgRight.GetChannelLevel(3),
    ];

    /// <summary>Snapshot of the BEEP output meter level (0-1).</summary>
    public float GetBeepLevel() => Beep.GetOutputLevel();

    /// <summary>Snapshot of the eight YM2151 FM channel meter levels (0-1).
    /// Returns all zeros when the OPM board is disabled.</summary>
    public float[] GetOpmChannelLevels() =>
    [
        Opm.GetChannelLevel(0), Opm.GetChannelLevel(1),
        Opm.GetChannelLevel(2), Opm.GetChannelLevel(3),
        Opm.GetChannelLevel(4), Opm.GetChannelLevel(5),
        Opm.GetChannelLevel(6), Opm.GetChannelLevel(7),
    ];

    /// <summary>Sets the BEEP output volume as a linear gain (1.0 = full level).</summary>
    public void SetBeepVolume(double volume)
    {
        Beep.LeftGain = volume;
        Beep.RightGain = volume;
    }

    /// <summary>Sets the cassette tape (CMT) audio monitor volume as a linear gain (1.0 = full level).</summary>
    public void SetTapeVolume(double volume)
    {
        var clamped = Math.Clamp(volume, 0.0, 1.0);
        TapeAudio.LeftGain = clamped;
        TapeAudio.RightGain = clamped;
    }

    /// <summary>Sets the YM2151 (OPM) output volume as a linear gain (1.0 = full level).</summary>
    public void SetYm2151Volume(double volume) => Opm.SetOutputVolume(volume);

    /// <summary>Sets the master volume of the mixed audio output as a linear gain (1.0 = full level).</summary>
    public void SetMasterVolume(double volume) => Sound.MasterVolume = (float)volume;

    /// <summary>
    /// Runs the machine until the end of the current video frame (scanline 261),
    /// or yields early if the attached <see cref="Debugger"/> hits a breakpoint/watchpoint.
    /// </summary>
    public void RunFrame()
    {
        var startFrame = FrameCount;
        while (FrameCount == startFrame)
        {
            if (scanlinePhase == 0)
            {
                StartCurrentScanline();
            }

            var lineStart = frameStartTStates + (long)currentScanline * HardwareConstants.ClocksPerScanline;
            var target = scanlinePhase switch
            {
                1 => lineStart + HardwareConstants.HBlankStartClock,
                2 => lineStart + HardwareConstants.BlankEndClock,
                _ => lineStart + HardwareConstants.ClocksPerScanline,
            };

            Cpu.RunUntilTState(target);
            AdvanceScanlinePhaseTransitions();

            if (Debugger.DidBreak)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Executes exactly one Z80 instruction (advancing scanlines/frames if the instruction crosses a timing boundary).
    /// </summary>
    public void StepInstruction()
    {
        Debugger.ClearBreakState();
        if (scanlinePhase == 0)
        {
            StartCurrentScanline();
        }

        var pc = Cpu.Registers.PC;
        if (Debugger.HasActiveMemoryHooks)
        {
            var len = Mz1500.Core.Debugger.Z80Disassembler.DisassembleAt(PeekMemory, pc).Length;
            Debugger.ShouldBreakBeforeInstruction(pc, len);
            Debugger.ClearBreakState();
        }

        Cpu.ExecuteNextInstruction();
        AdvanceScanlinePhaseTransitions();
    }

    /// <summary>
    /// Executes CPU instructions and video/sound timing until the current scanline completes.
    /// </summary>
    public void StepScanline()
    {
        var startLine = currentScanline;
        var startFrame = FrameCount;
        while (currentScanline == startLine && FrameCount == startFrame)
        {
            if (scanlinePhase == 0)
            {
                StartCurrentScanline();
            }

            var lineStart = frameStartTStates + (long)currentScanline * HardwareConstants.ClocksPerScanline;
            var target = scanlinePhase switch
            {
                1 => lineStart + HardwareConstants.HBlankStartClock,
                2 => lineStart + HardwareConstants.BlankEndClock,
                _ => lineStart + HardwareConstants.ClocksPerScanline,
            };

            Cpu.RunUntilTState(target);
            AdvanceScanlinePhaseTransitions();

            if (Debugger.DidBreak)
            {
                return;
            }
        }
    }

    private void StartCurrentScanline()
    {
        var lineStart = frameStartTStates + (long)currentScanline * HardwareConstants.ClocksPerScanline;
        VideoWait.BeginScanline(lineStart);
        videoStatus.HBlank = false;
        if (currentScanline < HardwareConstants.DisplayScanlines)
        {
            Renderer.RenderScanline(currentScanline, FrameBuffer);
        }

        scanlinePhase = 1;
    }

    private void AdvanceScanlinePhaseTransitions()
    {
        while (scanlinePhase > 0)
        {
            var lineStart = frameStartTStates + (long)currentScanline * HardwareConstants.ClocksPerScanline;
            if (scanlinePhase == 1)
            {
                var hblankClock = lineStart + HardwareConstants.HBlankStartClock;
                if (Cpu.TStatesElapsed < hblankClock)
                {
                    return;
                }

                videoStatus.HBlank = true;
                Pit.WriteClockLine(1, false, hblankClock);
                if (currentScanline == HardwareConstants.VBlankStartScanline)
                {
                    Ppi.SetVBlank(true);
                }
                else if (currentScanline == HardwareConstants.VBlankEndScanline)
                {
                    Ppi.SetVBlank(false);
                }

                scanlinePhase = 2;
            }
            else if (scanlinePhase == 2)
            {
                var blankEndClock = lineStart + HardwareConstants.BlankEndClock;
                if (Cpu.TStatesElapsed < blankEndClock)
                {
                    return;
                }

                Pit.WriteClockLine(1, true, blankEndClock);
                scanlinePhase = 3;
            }
            else
            {
                var lineEndClock = lineStart + HardwareConstants.ClocksPerScanline;
                if (Cpu.TStatesElapsed < lineEndClock)
                {
                    return;
                }

                var lineEndTStates = Cpu.TStatesElapsed;
                QuickDisk.AdvanceTo(lineEndTStates);
                QdSio.AdvanceTo(lineEndTStates);
                FloppyInterface.AdvanceTo(lineEndTStates);
                FloppyController.AdvanceTo(lineEndTStates);
                DataRecorder.AdvanceTo(lineEndTStates);
                Pit.AdvanceTo(lineEndTStates);
                Sound.AdvanceTo(lineEndTStates);

                UpdateTimingSignals();

                currentScanline++;
                scanlinePhase = 0;
                if (currentScanline >= HardwareConstants.ScanlinesPerFrame)
                {
                    currentScanline = 0;
                    FrameCount++;
                    AutoKey.AdvanceFrame();
                    frameStartTStates += HardwareConstants.TStatesPerFrame;
                    return;
                }

                // Do not pre-start the next scanline unless another phase/step wants it.
                return;
            }
        }
    }

    /// <summary>Advances the tempo (32 Hz) and blink (1.5 Hz) square waves.</summary>
    private void UpdateTimingSignals()
    {
        var elapsed = Cpu.TStatesElapsed;
        while (elapsed >= nextTempoToggle)
        {
            videoStatus.Tempo = !videoStatus.Tempo;
            nextTempoToggle += HardwareConstants.TempoToggleTStates;
        }

        while (elapsed >= nextBlinkToggle)
        {
            blink = !blink;
            Ppi.SetBlink(blink);
            nextBlinkToggle += HardwareConstants.BlinkToggleTStates;
        }
    }

    /// <summary>
    /// Adapter that connects the memory bank control ports (OUT E0h-E6h) to the I/O port bus.
    /// </summary>
    private sealed class MemoryBankPorts(Mz1500Memory memory) : IIoPortDevice
    {
        public bool HandlesPort(int address) => address is >= 0xE0 and <= 0xE6;

        public byte ReadPort(int address) => 0xFF; // bank control ports are write-only

        public void WritePort(int address, byte value) => memory.WriteControlPort(address, value);
    }

    internal State.MachineMediaSet CaptureMediaSnapshots(State.MachineMediaSet? previous)
    {
        var qd = QuickDisk.CaptureMediaSnapshot(previous?.QuickDisk);
        var fd = FloppyController.CaptureMediaSnapshots(previous?.Floppy);
        var tape = DataRecorder.CaptureMediaSnapshot(previous?.Tape);
        if (previous is not null &&
            ReferenceEquals(qd, previous.QuickDisk) &&
            ReferenceEquals(tape, previous.Tape) &&
            AreSameFloppyRefs(fd, previous.Floppy))
        {
            return previous;
        }

        return new State.MachineMediaSet(qd, fd, tape);
    }

    internal void RestoreMediaSnapshots(State.MachineMediaSet media)
    {
        QuickDisk.RestoreMediaSnapshot(media.QuickDisk);
        FloppyController.RestoreMediaSnapshots(media.Floppy);
        DataRecorder.RestoreMediaSnapshot(media.Tape);
    }

    private static bool AreSameFloppyRefs(State.FloppyMediaSnapshot[] a, State.FloppyMediaSnapshot[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (!ReferenceEquals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal void SaveCoreState(BinaryWriter writer)
    {
        writer.Write(FrameCount);
        writer.Write(frameStartTStates);
        writer.Write(nextTempoToggle);
        writer.Write(nextBlinkToggle);
        writer.Write(blink);
        writer.Write(soundGateEnabled);
        writer.Write(pitOut2);
        writer.Write(pc2Gate);
        writer.Write(FrameBuffer);
        videoStatus.SaveState(writer);
        Am7j.SaveState(writer);

        Memory.SaveState(writer);
        Cpu.SaveState(writer);
        Ppi.SaveState(writer);
        Pit.SaveState(writer);
        Pio.SaveState(writer);
        Screen.SaveState(writer);
        VideoWait.SaveState(writer);
        Keyboard.SaveState(writer);
        AutoKey.SaveState(writer);

        PsgLeft.SaveState(writer);
        psgLeftWavetable.SavePhases(writer);
        PsgRight.SaveState(writer);
        psgRightWavetable.SavePhases(writer);
        Beep.SaveState(writer);
        writer.Write(Opm.Enabled);
        Opm.SaveState(writer);
        Sound.SaveState(writer);

        RamFile.SaveState(writer);
        CmosRam.SaveState(writer);
        QdSio.SaveState(writer);
        QuickDisk.SaveState(writer);
        FloppyInterface.SaveState(writer);
        FloppyController.SaveState(writer);
        DataRecorder.SaveState(writer);
    }

    internal void LoadCoreState(BinaryReader reader)
    {
        FrameCount = reader.ReadInt64();
        frameStartTStates = reader.ReadInt64();
        nextTempoToggle = reader.ReadInt64();
        nextBlinkToggle = reader.ReadInt64();
        blink = reader.ReadBoolean();
        soundGateEnabled = reader.ReadBoolean();
        pitOut2 = reader.ReadBoolean();
        pc2Gate = reader.ReadBoolean();
        reader.ReadExactly(FrameBuffer);
        videoStatus.LoadState(reader);
        Am7j.LoadState(reader);

        Memory.LoadState(reader);
        Cpu.LoadState(reader);
        Ppi.LoadState(reader);
        Pit.LoadState(reader);
        Pio.LoadState(reader);
        Screen.LoadState(reader);
        VideoWait.LoadState(reader);
        Keyboard.LoadState(reader);
        AutoKey.LoadState(reader);

        PsgLeft.LoadState(reader);
        psgLeftWavetable.LoadPhases(reader);
        PsgRight.LoadState(reader);
        psgRightWavetable.LoadPhases(reader);
        Beep.LoadState(reader);

        var opmEnabled = reader.ReadBoolean();
        if (opmEnabled && !Opm.Enabled)
        {
            Opm.Initialize(Sound.SampleRate);
            Mixer.Add(Opm);
        }
        else if (!opmEnabled && Opm.Enabled)
        {
            Mixer.Remove(Opm);
        }

        Opm.LoadState(reader);
        Sound.LoadState(reader);

        RamFile.LoadState(reader);
        CmosRam.LoadState(reader);
        QdSio.LoadState(reader);
        QuickDisk.LoadState(reader);
        FloppyInterface.LoadState(reader);
        FloppyController.LoadState(reader);
        DataRecorder.LoadState(reader);
        currentScanline = 0;
        scanlinePhase = 0;
        Debugger.ClearBreakState();
    }
}
