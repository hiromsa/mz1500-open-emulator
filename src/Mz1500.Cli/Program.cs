using Mz1500.Core.Machine;
using Mz1500.Core.Sound;
using Mz1500.Core.Video;

namespace Mz1500.Cli;

/// <summary>
/// Headless runner: boots the machine with the IPL ROM, runs a number of frames
/// and dumps the text screen and/or a PPM image of the frame buffer.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var frames = 60;
        var romDirectory = "romsample";
        string? fontRomDirectory = null;
        var ppmPath = (string?)null;
        var wavPath = (string?)null;
        var qdPath = (string?)null;
        var tapePath = (string?)null;
        var qdSwaps = new List<(string Path, int Frame)>();
        var keySpecs = new List<string>();
        var watchWrites = new List<int>();
        var dumpAtSpecs = new List<(int Frame, int Start, int Length)>();
        var pcgDumpSpecs = new List<(int Frame, int Bank, int Code)>();
        var soundTest = false;
        var dumpText = true;
        var dumpRaw = false;
        var dumpSpec = (string?)null;
        var opmEnabled = true;
        var opmClock = 0;
        var reverbEnabled = false;
        var wavetable = (string?)null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--frames":
                    frames = int.Parse(args[++i]);
                    break;
                case "--roms":
                    romDirectory = args[++i];
                    break;
                case "--font-roms":
                    fontRomDirectory = args[++i];
                    break;
                case "--ppm":
                    ppmPath = args[++i];
                    break;
                case "--wav":
                    wavPath = args[++i];
                    break;
                case "--qd":
                    qdPath = args[++i];
                    break;
                case "--qd-swap":
                    qdSwaps.Add(ParseQdSwap(args[++i]));
                    break;
                case "--tape":
                    tapePath = args[++i];
                    break;
                case "--key":
                    keySpecs.Add(args[++i]);
                    break;
                case "--watch-write":
                    watchWrites.Add(Convert.ToInt32(args[++i], 16));
                    break;
                case "--soundtest":
                    soundTest = true;
                    break;
                case "--no-opm":
                    opmEnabled = false;
                    break;
                case "--opm-clock":
                    opmClock = int.Parse(args[++i]);
                    break;
                case "--reverb":
                    reverbEnabled = true;
                    break;
                case "--wavetable":
                    // Optional waveform name: square | saw | pulse (default saw).
                    wavetable = "saw";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                    {
                        wavetable = args[++i];
                    }

                    break;
                case "--no-text":
                    dumpText = false;
                    break;
                case "--raw":
                    dumpRaw = true;
                    break;
                case "--dump":
                    dumpSpec = args[++i];
                    break;
                case "--dump-at":
                {
                    // FRAME@ADDR,LEN: dump memory when the given frame is reached.
                    var spec = args[++i];
                    var at = spec.IndexOf('@');
                    var comma = spec.IndexOf(',');
                    var f = int.Parse(spec[..at]);
                    var s = Convert.ToInt32(spec[(at + 1)..comma], 16);
                    var l = Convert.ToInt32(spec[(comma + 1)..], 16);
                    dumpAtSpecs.Add((f, s, l));
                    break;
                }
                case "--dump-pcg":
                {
                    // FRAME@BANK,CODE: dump 24 bytes (B/R/G x 8 rows) of one PCG char.
                    var spec = args[++i];
                    var at = spec.IndexOf('@');
                    var comma = spec.IndexOf(',');
                    var f = int.Parse(spec[..at]);
                    var bank = int.Parse(spec[(at + 1)..comma]);
                    var code = Convert.ToInt32(spec[(comma + 1)..], 16);
                    pcgDumpSpecs.Add((f, bank, code));
                    break;
                }
                default:
                    if (args[i].StartsWith("--frames="))
                    {
                        frames = int.Parse(args[i]["--frames=".Length..]);
                    }
                    else if (args[i].StartsWith("--roms="))
                    {
                        romDirectory = args[i]["--roms=".Length..];
                    }
                    else if (args[i].StartsWith("--font-roms="))
                    {
                        fontRomDirectory = args[i]["--font-roms=".Length..];
                    }
                    else if (args[i].StartsWith("--ppm="))
                    {
                        ppmPath = args[i]["--ppm=".Length..];
                    }
                    else if (args[i].StartsWith("--wav="))
                    {
                        wavPath = args[i]["--wav=".Length..];
                    }
                    else if (args[i].StartsWith("--qd="))
                    {
                        qdPath = args[i]["--qd=".Length..];
                    }
                    else if (args[i].StartsWith("--qd-swap="))
                    {
                        qdSwaps.Add(ParseQdSwap(args[i]["--qd-swap=".Length..]));
                    }
                    else if (args[i].StartsWith("--tape="))
                    {
                        tapePath = args[i]["--tape=".Length..];
                    }
                    else if (args[i].StartsWith("--key="))
                    {
                        keySpecs.Add(args[i]["--key=".Length..]);
                    }
                    else if (args[i].StartsWith("--watch-write="))
                    {
                        watchWrites.Add(Convert.ToInt32(args[i]["--watch-write=".Length..], 16));
                    }
                    else if (args[i].StartsWith("--opm-clock="))
                    {
                        opmClock = int.Parse(args[i]["--opm-clock=".Length..]);
                    }
                    else
                    {
                        Console.Error.WriteLine($"Unknown argument: {args[i]}");
                        Console.Error.WriteLine("Usage: mz1500 [--frames N] [--roms DIR] [--font-roms DIR] [--ppm FILE] [--wav FILE] [--qd FILE] [--qd-swap FILE@frame] [--tape FILE] [--key KEY[@frame]]... [--soundtest] [--no-opm] [--opm-clock HZ] [--reverb] [--wavetable [square|saw|pulse|stack]] [--no-text] [--raw]");
                        return 1;
                    }

                    break;
            }
        }

        if (!soundTest && !File.Exists(Path.Combine(romDirectory, "IPL.ROM")))
        {
            Console.Error.WriteLine($"IPL.ROM not found in '{romDirectory}'. Use --roms to specify the ROM directory.");
            return 1;
        }

        if (qdPath is not null && !File.Exists(qdPath))
        {
            Console.Error.WriteLine($"Quick disk image not found: {qdPath}");
            return 1;
        }

        if (tapePath is not null && !File.Exists(tapePath))
        {
            Console.Error.WriteLine($"Tape image not found: {tapePath}");
            return 1;
        }

        // --key "Q@120" presses the key from frame 120 for 15 frames; a bare
        // key name is pressed from frame 60.
        var keys = new List<(int KeyCode, int Frame)>();
        foreach (var spec in keySpecs)
        {
            keys.Add(ParseKeySpec(spec));
        }

        var machine = new Mz1500Machine();
        machine.OpmEnabled = opmEnabled;

        var watchLog = new List<string>();
        var lastWatchByKey = new Dictionary<int, (int Pc, int Value)>();
        if (watchWrites.Count > 0)
        {
            var set = watchWrites.ToHashSet();
            machine.Memory.WriteWatch = (address, value) =>
            {
                var pc = machine.Cpu.Registers.PC;
                // Collapse only identical (PC, value) writes per watched address
                // so that every value change (e.g. W_KEYS flipping between 00h
                // and 04h) is logged, while the per-frame steady state is not.
                var key = (pc, value);
                lastWatchByKey.TryGetValue(address, out var prev);
                if (set.Contains(address) && key != prev)
                {
                    lastWatchByKey[address] = key;
                    if (watchLog.Count < 200)
                    {
                        var regs = machine.Cpu.Registers;
                        watchLog.Add(
                            $"frame {machine.FrameCount}: write {address:X4}h={value:X2}h from PC {pc:X4}h " +
                            $"HL={(ushort)regs.HL:X4}h BC={(ushort)regs.BC:X4}h DE={(ushort)regs.DE:X4}h " +
                            $"SP={(ushort)regs.SP:X4}h");
                    }
                }
            };
        }
        if (opmClock > 0)
        {
            machine.SetOpmChipClock(opmClock);
        }

        // Opt-in sound enhancements (both off by default = stock machine sound).
        if (reverbEnabled)
        {
            machine.ReverbEnabled = true;
            machine.SetReverbMix(0.35);
            machine.SetReverbRoomSize(0.7);
            machine.SetReverbDamping(0.2);
        }

        if (wavetable is not null)
        {
            machine.DcsgWaveform = wavetable switch
            {
                "square" => DcsgWaveform.Square,
                "pulse" => DcsgWaveform.PulseTriangle,
                "saw" => DcsgWaveform.RoundedSaw,
                "stack" => DcsgWaveform.PulseStack,
                _ => throw new ArgumentException($"Unknown waveform '{wavetable}'. Use square, saw, pulse or stack."),
            };
            machine.DcsgWavetableEnabled = true;
        }

        machine.LoadRoms(romDirectory, fontRomDirectory);
        if (qdPath is not null)
        {
            machine.QuickDisk.OpenDisk(qdPath);
            Console.WriteLine($"Quick disk image inserted: {qdPath}");
        }
        foreach (var (swapPath, swapFrame) in qdSwaps)
        {
            if (!File.Exists(swapPath))
            {
                Console.Error.WriteLine($"Quick disk swap image not found: {swapPath}");
                return 1;
            }

            Console.WriteLine($"Quick disk swap scheduled: {swapPath} @ frame {swapFrame}");
        }

        if (tapePath is not null)
        {
            machine.DataRecorder.OpenTape(tapePath);
            Console.WriteLine($"Tape image inserted: {tapePath}");
        }

        machine.Reset();
        if (soundTest)
        {
            LoadSoundTestProgram(machine);
        }

        Console.WriteLine($"Running {frames} frames ({frames / HardwareConstants.FramesPerSecond:F2} s)...");
        var samples = wavPath is null ? null : new List<float>(machine.Sound.SampleRate * 4);
        for (var frame = 0; frame < frames; frame++)
        {
            foreach (var (swapPath, swapFrame) in qdSwaps)
            {
                if (frame == swapFrame)
                {
                    machine.QuickDisk.OpenDisk(swapPath);
                    Console.WriteLine($"Frame {frame}: quick disk swapped -> {swapPath}");
                }
            }


            foreach (var (kCode, kFrame) in keys)
            {
                machine.Keyboard.SetKey(kCode, frame >= kFrame && frame < kFrame + 15);
            }

            machine.RunFrame();
            foreach (var (atFrame, atStart, atLength) in dumpAtSpecs)
            {
                if (frame == atFrame)
                {
                    Console.WriteLine($"--- dump at frame {atFrame} ---");
                    DumpMemory(machine, atStart, atLength);
                }
            }
            foreach (var (pcgFrame, bank, code) in pcgDumpSpecs)
            {
                if (frame == pcgFrame)
                {
                    Console.WriteLine($"--- pcg dump at frame {pcgFrame} (bank {bank} code {code:X2}h) ---");
                    var baseOff = bank * 0x800 + code * 8;
                    for (var plane = 0; plane < 3; plane++)
                    {
                        var vals = new byte[8];
                        for (var r = 0; r < 8; r++)
                        {
                            vals[r] = machine.Memory.PcgRam[baseOff + plane * 0x2000 + r];
                        }
                        Console.WriteLine($"  plane {"BRG"[plane]}: {Convert.ToHexString(vals)}");
                    }
                }
            }
            if (samples is not null)
            {
                DrainSound(machine, samples);
            }
        }

        Console.WriteLine($"Executed T states: {machine.Cpu.TStatesElapsed}, PC: {machine.Cpu.Registers.PC:X4}h");
        Console.WriteLine(
            $"Sound: {machine.Sound.AvailableSamples + (samples?.Count ?? 0) / 2} samples buffered, {machine.Sound.DroppedSamples} dropped");

        if (dumpText)
        {
            DumpTextScreen(machine);
        }

        if (dumpRaw)
        {
            DumpRawScreen(machine);
        }

        if (dumpSpec is not null)
        {
            var comma = dumpSpec.IndexOf(',');
            var start = Convert.ToInt32(dumpSpec[..comma], 16);
            var length = Convert.ToInt32(dumpSpec[(comma + 1)..], 16);
            DumpMemory(machine, start, length);
        }

        foreach (var line in watchLog)
        {
            Console.WriteLine(line);
        }

        if (ppmPath is not null)
        {
            WritePpm(ppmPath, machine.FrameBuffer, machine.Screen.Palette);
            Console.WriteLine($"Frame buffer written to {ppmPath}");
        }

        if (wavPath is not null && samples is not null)
        {
            WriteWav(wavPath, samples.ToArray(), machine.Sound.SampleRate);
            var peak = samples.Select(Math.Abs).DefaultIfEmpty().Max();
            Console.WriteLine($"Sound written to {wavPath} ({samples.Count / 2.0 / machine.Sound.SampleRate:F2} s, peak {peak:F3})");
        }

        return 0;
    }

    /// <summary>Dumps a memory range as hex + ASCII (debug aid).</summary>
    private static void DumpMemory(Mz1500Machine machine, int start, int length)
    {
        var ram = machine.Memory.Ram;
        Console.WriteLine($"Memory dump {start:X4}h-{start + length - 1:X4}h:");
        for (var offset = 0; offset < length; offset += 16)
        {
            var address = start + offset;
            var bytes = ram.AsSpan(address, Math.Min(16, length - offset));
            var hex = string.Join(" ", bytes.ToArray().Select(b => b.ToString("X2")));
            var ascii = new string(bytes.ToArray().Select(b => b is >= 0x20 and < 0x7F ? (char)b : '.').ToArray());
            Console.WriteLine($"{address:X4}: {hex,-47} {ascii}");
        }
    }

    private static int CpuPc(Mz1500Machine machine) => machine.Cpu.Registers.PC;

    /// <summary>Parses a --qd-swap argument: "FILE@frame" (the frame is mandatory).</summary>
    private static (string Path, int Frame) ParseQdSwap(string spec)
    {
        var atIndex = spec.IndexOf('@');
        if (atIndex <= 0)
        {
            throw new ArgumentException($"--qd-swap requires FILE@frame: {spec}");
        }

        var path = spec[..atIndex];
        var frame = int.Parse(spec[(atIndex + 1)..]);
        return (path, frame);
    }

    /// <summary>Parses a --key argument: "Q", "Q@120" or a hex virtual key code.
    /// Multiple --key options are allowed (all keys are pressed simultaneously).</summary>
    private static (int KeyCode, int Frame) ParseKeySpec(string? keySpec)
    {
        if (string.IsNullOrEmpty(keySpec))
        {
            return (0, 0);
        }

        var frame = 60;
        var specifier = keySpec;
        var atIndex = keySpec.IndexOf('@');
        if (atIndex > 0)
        {
            specifier = keySpec[..atIndex];
            frame = int.Parse(keySpec[(atIndex + 1)..]);
        }

        var keyCode = specifier.Length == 1
            ? char.ToUpperInvariant(specifier[0])
            : Convert.ToInt32(specifier, 16);
        return (keyCode, frame);
    }

    /// <summary>Drains all generated sound samples into the WAV collection.</summary>
    private static void DrainSound(Mz1500Machine machine, List<float> samples)
    {
        var buffer = new float[4096];
        int read;
        while ((read = machine.Sound.Read(buffer)) > 0)
        {
            samples.AddRange(buffer.AsSpan(0, read).ToArray());
        }
    }

    /// <summary>Dumps the text VRAM as 40x25 characters, converting MZ display codes to ASCII
    /// (01h-1Ah = A-Z, 20h-29h = 0-9; unverified codes are shown as '.').</summary>
    private static void DumpTextScreen(Mz1500Machine machine)
    {
        Console.WriteLine("+----------------------------------------+");
        for (var row = 0; row < HardwareConstants.TextRows; row++)
        {
            Console.Write('|');
            for (var column = 0; column < HardwareConstants.TextColumns; column++)
            {
                Console.Write(ToAscii(machine.Memory.Vram[row * HardwareConstants.TextColumns + column]));
            }

            Console.WriteLine('|');
        }

        Console.WriteLine("+----------------------------------------+");
    }

    /// <summary>Converts an MZ-1500 display code to a printable ASCII character.</summary>
    private static char ToAscii(byte code) => code switch
    {
        0x00 => ' ',
        >= 0x01 and <= 0x1A => (char)('A' + code - 1),
        >= 0x20 and <= 0x29 => (char)('0' + code - 0x20),
        0x4F => ':',
        0x61 => '!',
        _ => '.',
    };

    /// <summary>Dumps the raw text VRAM codes (D000h area) and color attributes (D800h area).</summary>
    private static void DumpRawScreen(Mz1500Machine machine)
    {
        var vram = machine.Memory.Vram;
        Console.WriteLine("Text codes (D000h):");
        for (var row = 0; row < HardwareConstants.TextRows; row++)
        {
            var codes = new int[HardwareConstants.TextColumns];
            for (var column = 0; column < HardwareConstants.TextColumns; column++)
            {
                codes[column] = vram[row * HardwareConstants.TextColumns + column];
            }

            Console.WriteLine($"{row:D2}: {string.Join(' ', codes.Select(c => c.ToString("X2")))}");
        }

        Console.WriteLine("Color attributes (D800h):");
        for (var row = 0; row < HardwareConstants.TextRows; row++)
        {
            var codes = new int[HardwareConstants.TextColumns];
            for (var column = 0; column < HardwareConstants.TextColumns; column++)
            {
                codes[column] = vram[0x800 + row * HardwareConstants.TextColumns + column];
            }

            Console.WriteLine($"{row:D2}: {string.Join(' ', codes.Select(c => c.ToString("X2")))}");
        }
    }

    /// <summary>Writes the frame buffer as a binary PPM (P6) image applying the palette.</summary>
    private static void WritePpm(string path, byte[] frameBuffer, byte[] palette)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("P6\n320 200\n255\n"u8);
        for (var i = 0; i < frameBuffer.Length; i++)
        {
            var rgb = TextScreen.RgbColors[palette[frameBuffer[i]]];
            writer.Write((byte)(rgb >> 16 & 0xFF));
            writer.Write((byte)(rgb >> 8 & 0xFF));
            writer.Write((byte)(rgb & 0xFF));
        }
    }

    /// <summary>
    /// Pokes a small Z80 test program at 1200h that plays tones on both PSGs
    /// (different pitch per channel), a 1 kHz BEEP through the 8253, and a short
    /// white noise burst, then mutes everything.
    /// </summary>
    private static void LoadSoundTestProgram(Mz1500Machine machine)
    {
        byte[] program =
        [
            0x3E, 0x9F, 0xD3, 0xE9,       // ld a,9Fh / out (E9h),a  : mute PSG ch0 (both)
            0x3E, 0xBF, 0xD3, 0xE9,       // ld a,BFh / out (E9h),a  : mute PSG ch1
            0x3E, 0xDF, 0xD3, 0xE9,       // ld a,DFh / out (E9h),a  : mute PSG ch2
            0x3E, 0xFF, 0xD3, 0xE9,       // ld a,FFh / out (E9h),a  : mute PSG ch3
            0x3E, 0x8E, 0xD3, 0xF2,       // ld a,8Eh / out (F2h),a  : L ch0 tone, n low = E
            0x3E, 0x0F, 0xD3, 0xF2,       // ld a,0Fh / out (F2h),a  : n high -> n = 254 (A4)
            0x3E, 0x90, 0xD3, 0xF2,       // ld a,90h / out (F2h),a  : L ch0 attenuation 0
            0x3E, 0x86, 0xD3, 0xF3,       // ld a,86h / out (F3h),a  : R ch0 tone, n low = 6
            0x3E, 0x0D, 0xD3, 0xF3,       // ld a,0Dh / out (F3h),a  : n high -> n = 214 (C5)
            0x3E, 0x90, 0xD3, 0xF3,       // ld a,90h / out (F3h),a  : R ch0 attenuation 0
            0x3E, 0x36, 0x32, 0x07, 0xE0, // ld a,36h / ld (E007h),a : 8253 ch0 mode 3
            0x3E, 0x7F, 0x32, 0x04, 0xE0, // ld a,7Fh / ld (E004h),a : count LSB
            0x3E, 0x03, 0x32, 0x04, 0xE0, // ld a,03h / ld (E004h),a : count MSB -> 895 (1 kHz BEEP)
            0x3E, 0x01, 0x32, 0x03, 0xE0, // ld a,01h / ld (E003h),a : 8255 BSR: set PC0 (sound gate on)
            0x01, 0x00, 0xC0,             // ld bc,0C000h           : delay ~0.36 s
            0x0B, 0x78, 0xB1, 0x20, 0xFB, // dec bc / ld a,b / or c / jr nz,-5
            0x3E, 0x00, 0x32, 0x03, 0xE0, // ld a,00h / ld (E003h),a : reset PC0 (BEEP off)
            0x3E, 0xE4, 0xD3, 0xF3,       // ld a,E4h / out (F3h),a  : R noise: white, rate 0
            0x3E, 0xF0, 0xD3, 0xF3,       // ld a,F0h / out (F3h),a  : R noise attenuation 0
            0x01, 0x00, 0x40,             // ld bc,04000h           : delay ~0.12 s
            0x0B, 0x78, 0xB1, 0x20, 0xFB, // dec bc / ld a,b / or c / jr nz,-5
            0x3E, 0x9F, 0xD3, 0xE9,       // ld a,9Fh / out (E9h),a  : mute PSG ch0
            0x3E, 0xBF, 0xD3, 0xE9,       // ld a,BFh / out (E9h),a  : mute PSG ch1
            0x3E, 0xDF, 0xD3, 0xE9,       // ld a,DFh / out (E9h),a  : mute PSG ch2
            0x3E, 0xFF, 0xD3, 0xE9,       // ld a,FFh / out (E9h),a  : mute PSG ch3
            // YM2151 (OPM): a single operator voice on channel 0 (~537 Hz at 4 MHz).
            // Address port 0708h (low byte 08h), data port 0709h (low byte 09h).
            0x3E, 0x08, 0xD3, 0x08,       // ld a,08h / out (08h),a  : select reg 08h (key on/off)
            0x3E, 0x00, 0xD3, 0x09,       // ld a,00h / out (09h),a  : key off channel 0
            0x3E, 0x20, 0xD3, 0x08,
            0x3E, 0xC7, 0xD3, 0x09,       // RL = L+R, FB = 0, ALG = 7 (all carriers)
            0x3E, 0x28, 0xD3, 0x08,
            0x3E, 0x4C, 0xD3, 0x09,       // KC (channel 0 key code)
            0x3E, 0x30, 0xD3, 0x08,
            0x3E, 0x80, 0xD3, 0x09,       // KF (channel 0 key fraction)
            0x3E, 0x40, 0xD3, 0x08,
            0x3E, 0x01, 0xD3, 0x09,       // op0: DT1 = 0, MUL = 1
            0x3E, 0x60, 0xD3, 0x08,
            0x3E, 0x00, 0xD3, 0x09,       // op0: TL = 0
            0x3E, 0x80, 0xD3, 0x08,
            0x3E, 0x1F, 0xD3, 0x09,       // op0: KS = 0, AR = 31 (fast attack)
            0x3E, 0xA0, 0xD3, 0x08,
            0x3E, 0x1F, 0xD3, 0x09,       // op0: AME = 0, D1R = 31 (fast decay)
            0x3E, 0xC0, 0xD3, 0x08,
            0x3E, 0x05, 0xD3, 0x09,       // op0: DT2 = 0, D2R = 5
            0x3E, 0xE0, 0xD3, 0x08,
            0x3E, 0x0F, 0xD3, 0x09,       // op0: D1L = 0 (full sustain), RR = 15
            0x3E, 0x08, 0xD3, 0x08,
            0x3E, 0x08, 0xD3, 0x09,       // key on: channel 0, operator 0
            0x01, 0xFF, 0xFF,             // ld bc,0FFFFh           : delay ~0.3 s
            0x0B, 0x78, 0xB1, 0x20, 0xFB, // dec bc / ld a,b / or c / jr nz,-5
            0x3E, 0x08, 0xD3, 0x08,
            0x3E, 0x00, 0xD3, 0x09,       // key off channel 0
            0x18, 0xFE,                   // jr $                    : done
        ];

        program.CopyTo(machine.Memory.Ram, 0x1200);
        machine.Cpu.Registers.PC = 0x1200;
        machine.Cpu.Registers.SP = unchecked((short)0xFF00);
    }

    /// <summary>Writes the collected samples as a 16-bit stereo PCM WAV file.</summary>
    private static void WriteWav(string path, float[] samples, int sampleRate)
    {
        using var writer = new BinaryWriter(File.Create(path));
        var dataLength = samples.Length * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)2); // stereo
        writer.Write(sampleRate);
        writer.Write(sampleRate * 4); // byte rate
        writer.Write((short)4); // block align
        writer.Write((short)16); // bits per sample
        writer.Write("data"u8);
        writer.Write(dataLength);
        foreach (var sample in samples)
        {
            writer.Write((short)Math.Clamp((int)(sample * 32767f), short.MinValue, short.MaxValue));
        }
    }
}
