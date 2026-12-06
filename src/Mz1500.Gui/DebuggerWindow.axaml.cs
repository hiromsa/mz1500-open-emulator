using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Mz1500.Core.Debugger;
using Mz1500.Core.Machine;
using Mz1500.Core.Memory;
using Mz1500.Core.Video;

namespace Mz1500.Gui;

/// <summary>
/// Integrated developer debugger for MZ-1500: Z80 disassembly/registers/memory,
/// DCSG + YM2151 register monitor and write trace, and CG-ROM/PCG/VRAM/palette inspector.
/// </summary>
public partial class DebuggerWindow : Window
{
    private const int DisassemblyLineCount = 48;

    private static readonly string[] NoteNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
    private static readonly byte[] YmKcNoteTable = [0, 1, 2, 255, 3, 4, 5, 255, 6, 7, 8, 255, 9, 10, 11, 255];

    private readonly EmulatorRunner runner;
    private readonly Mz1500Machine machine;
    private readonly Action? onOpenSoundMonitor;
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(55) };

    private WriteableBitmap? pcgAtlasBitmap;
    private WriteableBitmap? selectedTileBitmap;
    private WriteableBitmap? vramPreviewBitmap;

    private ushort disasmBaseAddress;
    private ushort memoryBaseAddress = 0x1200;
    private int selectedTileIndex;
    private int selectedVramCol;
    private int selectedVramRow;
    private long lastRenderedFrameVersion = -1;
    private ushort? lastRenderedPc;
    private bool lastRenderedPaused;
    private bool controlsInitialized;
    private IReadOnlyList<DisassemblyLine> currentDisasmLines = [];

    // parameterless constructor required by XAML runtime loader (AVLN3001)
    public DebuggerWindow()
        : this(new EmulatorRunner(new Mz1500Machine()), new Mz1500Machine(), null)
    {
    }

    public DebuggerWindow(
        EmulatorRunner runner,
        Mz1500Machine machine,
        Action? onOpenSoundMonitor = null)
    {
        InitializeComponent();
        this.runner = runner;
        this.machine = machine;
        this.onOpenSoundMonitor = onOpenSoundMonitor;
        controlsInitialized = true;

        InitializePaletteSwatches();
        refreshTimer.Tick += (_, _) => RefreshView(force: false);

        Opened += (_, _) =>
        {
            RefreshView(force: true);
            refreshTimer.Start();
        };
        Closed += (_, _) =>
        {
            refreshTimer.Stop();
            runner.Post(() => machine.Debugger.SoundTraceEnabled = false);
        };

        AddHandler(KeyDownEvent, OnDebuggerKeyDown, RoutingStrategies.Tunnel);
    }

    private void InitializePaletteSwatches()
    {
        PaletteSwatchesPanel.Children.Clear();
        for (var i = 0; i < 8; i++)
        {
            var swatchBox = new Border
            {
                Width = 22,
                Height = 18,
                CornerRadius = new CornerRadius(3),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x66, 0x70, 0x80)),
                BorderThickness = new Thickness(1),
            };
            var label = new TextBlock
            {
                Text = $"{i}→{i}",
                FontFamily = new FontFamily("Consolas, monospace"),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            PaletteSwatchesPanel.Children.Add(new StackPanel
            {
                Spacing = 2,
                Tag = swatchBox,
                Children = { swatchBox, label },
            });
        }
    }

    private void OnDebuggerKeyDown(object? sender, KeyEventArgs args)
    {
        if (FocusManager?.GetFocusedElement() is TextBox)
        {
            return;
        }

        switch (args.Key)
        {
            case Key.F5:
                OnRunPauseClick(null, new RoutedEventArgs());
                args.Handled = true;
                break;
            case Key.F7:
                OnStepIntoClick(null, new RoutedEventArgs());
                args.Handled = true;
                break;
            case Key.F8:
                OnStepOverClick(null, new RoutedEventArgs());
                args.Handled = true;
                break;
            case Key.F9:
                OnToggleSelectedDisasmBpClick(null, new RoutedEventArgs());
                args.Handled = true;
                break;
        }
    }

    private void OnRunPauseClick(object? sender, RoutedEventArgs args)
    {
        if (runner.Paused)
        {
            runner.Invoke(() => machine.Debugger.PrepareResume(machine.Cpu.Registers.PC));
            runner.Paused = false;
            DebuggerStatusText.Text = "実行を再開しました";
        }
        else
        {
            runner.Paused = true;
            DebuggerStatusText.Text = "一時停止しました";
        }

        RefreshView(force: true);
    }

    private void OnStepIntoClick(object? sender, RoutedEventArgs args)
    {
        runner.StepInstruction();
        FollowPcIfEnabled();
        RefreshView(force: true);
    }

    private void OnStepOverClick(object? sender, RoutedEventArgs args)
    {
        DisassemblyLine? currentLine = null;
        runner.Invoke(() =>
        {
            var pc = machine.Cpu.Registers.PC;
            currentLine = Z80Disassembler.DisassembleAt(machine.PeekMemory, pc);
            if (currentLine.IsCallOrBlockRepeat)
            {
                var target = (ushort)((pc + currentLine.Length) & 0xFFFF);
                machine.Debugger.PrepareResume(pc);
                machine.Debugger.ArmStepOver(target);
                machine.SyncDebugHooks();
            }
        });

        if (currentLine is { IsCallOrBlockRepeat: true })
        {
            runner.Paused = false;
            DebuggerStatusText.Text = $"Step Over 待機中 -> {((currentLine.Address + currentLine.Length) & 0xFFFF):X4}h";
        }
        else
        {
            runner.StepInstruction();
            FollowPcIfEnabled();
        }

        RefreshView(force: true);
    }

    private void OnStepScanlineClick(object? sender, RoutedEventArgs args)
    {
        runner.StepScanline();
        FollowPcIfEnabled();
        RefreshView(force: true);
    }

    private void OnStepFrameClick(object? sender, RoutedEventArgs args)
    {
        runner.StepFrame();
        FollowPcIfEnabled();
        RefreshView(force: true);
    }

    private void OnRewindStepClick(object? sender, RoutedEventArgs args)
    {
        runner.Paused = true;
        if (runner.RewindStepBackward())
        {
            DebuggerStatusText.Text = $"Rewind: Frame {machine.FrameCount}";
            FollowPcIfEnabled();
        }
        else
        {
            DebuggerStatusText.Text = "巻き戻し履歴がありません";
        }

        RefreshView(force: true);
    }

    private void FollowPcIfEnabled()
    {
        if (FollowPcCheckBox.IsChecked != true) return;
        var pc = machine.Cpu.Registers.PC;
        if (!currentDisasmLines.Any(l => l.Address == pc))
        {
            disasmBaseAddress = pc;
        }
    }

    private void RefreshView(bool force)
    {
        var paused = runner.Paused;
        var version = runner.FrameVersion;
        var pc = machine.Cpu.Registers.PC;

        if (!force && version == lastRenderedFrameVersion && pc == lastRenderedPc && paused == lastRenderedPaused)
        {
            return;
        }

        lastRenderedFrameVersion = version;
        lastRenderedPc = pc;
        lastRenderedPaused = paused;

        if (FollowPcCheckBox.IsChecked == true && paused)
        {
            FollowPcIfEnabled();
        }

        UpdateHeaderBar(paused);

        var selectedTab = MainTabs.SelectedIndex;
        if (selectedTab == 0 || force)
        {
            RefreshCpuAndMemoryTab();
        }

        if (selectedTab == 1 || force)
        {
            RefreshSoundTab();
        }

        if (selectedTab == 2 || force)
        {
            RefreshGraphicsTab();
        }
    }

    private void UpdateHeaderBar(bool paused)
    {
        var r = machine.Cpu.Registers;
        var banks = machine.Memory.Banks;
        var lowBank = (banks & MemoryBankFlags.MonitorLow) != 0 ? "IPL" : "RAM";
        var highBank = (banks & MemoryBankFlags.Pcg) != 0
            ? $"PCG{machine.Memory.PcgBank}"
            : (banks & MemoryBankFlags.MonitorHigh) != 0 ? "VRAM/EXT" : "RAM";

        RunPauseButton.Content = paused ? "▶ 実行" : "⏸ 一時停止";
        StepIntoButton.IsEnabled = paused;
        StepOverButton.IsEnabled = paused;
        StepScanlineButton.IsEnabled = paused;
        StepFrameButton.IsEnabled = paused;

        HeaderFrameText.Text = $"Frame: {machine.FrameCount}";
        HeaderLineText.Text = $"Line: {machine.CurrentScanline:D3}/262";
        HeaderPcText.Text = $"PC={r.PC:X4}h";
        HeaderSpText.Text = $"SP={r.SP:X4}h";
        HeaderBankText.Text = $"{lowBank} | {highBank}";

        if (machine.Debugger.DidBreak && !string.IsNullOrEmpty(machine.Debugger.BreakReason))
        {
            HeaderStateBadge.Text = "BREAK";
            HeaderStateBadge.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            DebuggerStatusText.Text = $"停止: {machine.Debugger.BreakReason}";
        }
        else if (paused)
        {
            HeaderStateBadge.Text = "PAUSED";
            HeaderStateBadge.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
        }
        else
        {
            HeaderStateBadge.Text = "RUNNING";
            HeaderStateBadge.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
        }
    }

    private void RefreshCpuAndMemoryTab()
    {
        var r = machine.Cpu.Registers;
        var pc = r.PC;
        var alt = r.Alternate;
        RegistersText.Text =
            $"AF ={r.AF:X4}h   AF'={alt.AF:X4}h   IX={r.IX:X4}h\n" +
            $"BC ={r.BC:X4}h   BC'={alt.BC:X4}h   IY={r.IY:X4}h\n" +
            $"DE ={r.DE:X4}h   DE'={alt.DE:X4}h   PC={r.PC:X4}h\n" +
            $"HL ={r.HL:X4}h   HL'={alt.HL:X4}h   SP={r.SP:X4}h\n" +
            $"I={r.I:X2}h  R={r.R:X2}h  IM={machine.Cpu.InterruptMode}  IFF1/2={r.IFF1}/{r.IFF2}  {(machine.Cpu.IsHalted ? "HALT" : "")}";

        UpdateFlagButtons((byte)(r.AF & 0xFF));

        var start = FollowPcCheckBox.IsChecked == true && !runner.Paused ? pc : disasmBaseAddress;
        currentDisasmLines = Z80Disassembler.DisassembleRange(machine.PeekMemory, start, DisassemblyLineCount);

        var prevSelected = DisasmListBox.SelectedIndex;
        var items = new List<string>(currentDisasmLines.Count);
        var pcRowIndex = -1;
        for (var i = 0; i < currentDisasmLines.Count; i++)
        {
            var line = currentDisasmLines[i];
            var isPc = line.Address == pc;
            if (isPc) pcRowIndex = i;
            var bpMark = machine.Debugger.Breakpoints.Contains(line.Address) ? "●" : " ";
            var pcMark = isPc ? ">" : " ";
            var symText = string.Empty;
            if (machine.Debugger.TryGetSymbol(line.Address, out var symHere))
            {
                symText = $" ; {symHere}";
            }
            else if (line.BranchTarget is { } target && machine.Debugger.TryGetSymbol(target, out var symTarget))
            {
                symText = $" ; -> {symTarget}";
            }

            items.Add($"{bpMark}{pcMark} {line.Address:X4}  {line.BytesHex,-11}  {line.FullInstruction,-18}{symText}");
        }

        DisasmListBox.ItemsSource = items;
        if (pcRowIndex >= 0 && FollowPcCheckBox.IsChecked == true)
        {
            DisasmListBox.SelectedIndex = pcRowIndex;
        }
        else if (prevSelected >= 0 && prevSelected < items.Count)
        {
            DisasmListBox.SelectedIndex = prevSelected;
        }

        // Memory dump (16 rows x 16 bytes = 256 bytes)
        var memSb = new StringBuilder();
        for (var row = 0; row < 16; row++)
        {
            var rowAddr = (memoryBaseAddress + row * 16) & 0xFFFF;
            memSb.Append($"{rowAddr:X4}: ");
            var ascii = new char[16];
            for (var col = 0; col < 16; col++)
            {
                var b = machine.PeekMemory((rowAddr + col) & 0xFFFF);
                memSb.Append($"{b:X2} ");
                ascii[col] = b is >= 0x20 and <= 0x7E ? (char)b : '.';
            }

            memSb.Append(' ');
            memSb.AppendLine(new string(ascii));
        }

        MemoryDumpText.Text = memSb.ToString().TrimEnd();

        // Stack dump
        var stackSb = new StringBuilder();
        for (var i = 0; i < 14; i++)
        {
            var addr = (r.SP + i * 2) & 0xFFFF;
            var word = machine.PeekMemory(addr) | (machine.PeekMemory((addr + 1) & 0xFFFF) << 8);
            stackSb.AppendLine($"SP+{i * 2:X2} ({addr:X4}h): {word:X4}h");
        }

        StackDumpText.Text = stackSb.ToString().TrimEnd();

        RefreshBreakpointsList();
    }

    private void UpdateFlagButtons(byte f)
    {
        UpdateSingleFlagButton(FlagSButton, (f & 0x80) != 0);
        UpdateSingleFlagButton(FlagZButton, (f & 0x40) != 0);
        UpdateSingleFlagButton(FlagHButton, (f & 0x10) != 0);
        UpdateSingleFlagButton(FlagPButton, (f & 0x04) != 0);
        UpdateSingleFlagButton(FlagNButton, (f & 0x02) != 0);
        UpdateSingleFlagButton(FlagCButton, (f & 0x01) != 0);
    }

    private static void UpdateSingleFlagButton(Button btn, bool active) =>
        btn.FontWeight = active ? FontWeight.Bold : FontWeight.Normal;

    private void RefreshBreakpointsList()
    {
        var list = new List<string>();
        foreach (var bp in machine.Debugger.Breakpoints.OrderBy(a => a))
        {
            var sym = machine.Debugger.TryGetSymbol(bp, out var s) ? $" ({s})" : "";
            list.Add($"BP  {bp:X4}h{sym}");
        }

        foreach (var wp in machine.Debugger.Watchpoints.OrderBy(kv => kv.Key))
        {
            list.Add($"WP  {wp.Key:X4}h [{wp.Value}]");
        }

        BreakpointsListBox.ItemsSource = list;
    }

    private void RefreshSoundTab()
    {
        var dcsgSb = new StringBuilder();
        for (var chipIdx = 0; chipIdx < 2; chipIdx++)
        {
            var chip = chipIdx == 0 ? machine.PsgLeft : machine.PsgRight;
            dcsgSb.AppendLine(chipIdx == 0 ? "[DCSG 1 (L)]" : "[DCSG 2 (R)]");
            for (var ch = 0; ch < 3; ch++)
            {
                var div = chip.GetRegisterValue(ch * 2);
                var att = chip.GetAttenuation(ch);
                var hz = div > 0 ? HardwareConstants.CpuClockHz / (32.0 * div) : 0.0;
                var note = hz > 20.0 ? FormatFrequencyNote(hz) : "---";
                dcsgSb.AppendLine($"  T{ch}: Div={div:X3}h ({hz,6:F1}Hz {note,-4}) Vol={15 - att,2}/15");
            }

            var noiseReg = chip.GetRegisterValue(6);
            var nAtt = chip.GetAttenuation(3);
            var nType = (noiseReg & 4) != 0 ? "White" : "Period";
            var nRate = (noiseReg & 3) switch { 0 => "512", 1 => "1024", 2 => "2048", _ => "T2" };
            dcsgSb.AppendLine($"  NS: {nType,-6} Rate={nRate,-4}      Vol={15 - nAtt,2}/15");
        }

        DcsgRegistersText.Text = dcsgSb.ToString().TrimEnd();

        var opm = machine.Opm;
        var opmSb = new StringBuilder();
        var status = opm.PeekStatus();
        opm.TryGetRegister(0x14, out var r14);
        opm.TryGetRegister(0x10, out var r10);
        opm.TryGetRegister(0x11, out var r11);
        opm.TryGetRegister(0x12, out var r12);
        var ta = (r10 << 2) | (r11 & 3);
        opmSb.AppendLine($"Enabled={opm.Enabled}  Clk={opm.ChipClockHz / 1e6:F2}MHz  Stat={status:X2}h  TA={ta:X3}h TB={r12:X2}h Ctrl={r14:X2}h");
        for (var ch = 0; ch < 8; ch++)
        {
            opm.TryGetRegister(0x20 + ch, out var panAlg);
            opm.TryGetRegister(0x28 + ch, out var kc);
            opm.TryGetRegister(0x60 + ch, out var tl0);
            var keyMask = opm.GetKeyOnMask(ch);
            var keyDot = keyMask != 0 ? "*" : ".";
            var noteStr = DecodeYmKc(kc);
            opmSb.AppendLine($"  Ch{ch} [{keyDot}] KC={kc:X2}h({noteStr,-3}) ALG={panAlg & 7} FB={(panAlg >> 3) & 7} M1.TL={tl0 & 0x7F,3}");
        }

        Ym2151RegistersText.Text = opmSb.ToString().TrimEnd();

        RefreshSoundLogList();
    }

    private void RefreshSoundLogList()
    {
        var entries = machine.Debugger.SnapshotSoundLogs();
        var filterIdx = SoundFilterComboBox.SelectedIndex;
        var filtered = new List<string>(entries.Count);
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            if ((filterIdx == 1 && e.Chip != SoundLogChip.Dcsg1)
                || (filterIdx == 2 && e.Chip != SoundLogChip.Dcsg2)
                || (filterIdx == 3 && e.Chip != SoundLogChip.Ym2151))
            {
                continue;
            }

            filtered.Add($"{e.Frame,5}:{e.Scanline:D3} | {e.Pc:X4} | {e.Chip,-6} | {e.RegisterOrPort:X2}h | {e.Value:X2}h | {e.Summary}");
        }

        SoundLogListBox.ItemsSource = filtered;
    }

    private void RefreshGraphicsTab()
    {
        RenderPcgAtlasBitmap();
        RenderSelectedTileBitmap();
        RenderVramPreviewBitmap();
        UpdateVramCellInfo();
        UpdatePaletteSwatches();
    }

    private void RenderPcgAtlasBitmap()
    {
        pcgAtlasBitmap ??= new WriteableBitmap(
            new PixelSize(128, 128),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        var sourceIndex = PcgBankComboBox.SelectedIndex;
        var planeMode = PcgPlaneComboBox.SelectedIndex; // 0=composite, 1=B, 2=R, 3=G
        var palette = machine.Screen.Palette;
        var pcg = machine.Memory.PcgRam;
        var font = machine.Memory.FontRom;
        var pixels = new int[128 * 128];

        for (var tile = 0; tile < 256; tile++)
        {
            var tx = (tile & 15) * 8;
            var ty = (tile >> 4) * 8;
            for (var py = 0; py < 8; py++)
            {
                byte b = 0, r = 0, g = 0;
                if (sourceIndex <= 1)
                {
                    var offset = ((sourceIndex * 256 + tile) << 3) | py;
                    var bits = font[offset & 0xFFF];
                    b = bits;
                    r = bits;
                    g = bits;
                }
                else
                {
                    var bank = sourceIndex - 2;
                    var offset = ((bank * 256 + tile) << 3) | py;
                    b = pcg[offset];
                    r = pcg[offset | 0x2000];
                    g = pcg[offset | 0x4000];
                }

                for (var px = 0; px < 8; px++)
                {
                    var mask = 0x80 >> px;
                    var colorIndex = planeMode switch
                    {
                        1 => (b & mask) != 0 ? 1 : 0,
                        2 => (r & mask) != 0 ? 2 : 0,
                        3 => (g & mask) != 0 ? 4 : 0,
                        _ => ((b & mask) != 0 ? 1 : 0) | ((r & mask) != 0 ? 2 : 0) | ((g & mask) != 0 ? 4 : 0),
                    };

                    var displayIdx = sourceIndex <= 1 ? (colorIndex != 0 ? 7 : 0) : palette[colorIndex];
                    var rgb = TextScreen.RgbColors[displayIdx & 7];
                    var argb = unchecked((int)(0xFF000000u | (uint)rgb));
                    if (tile == selectedTileIndex && ((px == 0 && py < 2) || (py == 0 && px < 2)))
                    {
                        argb = unchecked((int)0xFF38BDF8u);
                    }

                    pixels[(ty + py) * 128 + tx + px] = argb;
                }
            }
        }

        using var fb = pcgAtlasBitmap.Lock();
        Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        PcgAtlasImage.Source = null;
        PcgAtlasImage.Source = pcgAtlasBitmap;
    }

    private void RenderSelectedTileBitmap()
    {
        selectedTileBitmap ??= new WriteableBitmap(
            new PixelSize(8, 8),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        var sourceIndex = PcgBankComboBox.SelectedIndex;
        var planeMode = PcgPlaneComboBox.SelectedIndex;
        var palette = machine.Screen.Palette;
        var pcg = machine.Memory.PcgRam;
        var font = machine.Memory.FontRom;
        var rowBytes = new byte[8];
        var pixels = new int[8 * 8];

        for (var py = 0; py < 8; py++)
        {
            byte b = 0, r = 0, g = 0;
            if (sourceIndex <= 1)
            {
                var offset = ((sourceIndex * 256 + selectedTileIndex) << 3) | py;
                var bits = font[offset & 0xFFF];
                b = r = g = bits;
                rowBytes[py] = bits;
            }
            else
            {
                var bank = sourceIndex - 2;
                var offset = ((bank * 256 + selectedTileIndex) << 3) | py;
                b = pcg[offset];
                r = pcg[offset | 0x2000];
                g = pcg[offset | 0x4000];
                rowBytes[py] = planeMode switch
                {
                    1 => b,
                    2 => r,
                    3 => g,
                    _ => (byte)(b | r | g),
                };
            }

            for (var px = 0; px < 8; px++)
            {
                var mask = 0x80 >> px;
                var colorIndex = planeMode switch
                {
                    1 => (b & mask) != 0 ? 1 : 0,
                    2 => (r & mask) != 0 ? 2 : 0,
                    3 => (g & mask) != 0 ? 4 : 0,
                    _ => ((b & mask) != 0 ? 1 : 0) | ((r & mask) != 0 ? 2 : 0) | ((g & mask) != 0 ? 4 : 0),
                };
                var displayIdx = sourceIndex <= 1 ? (colorIndex != 0 ? 7 : 0) : palette[colorIndex];
                pixels[py * 8 + px] = unchecked((int)(0xFF000000u | (uint)TextScreen.RgbColors[displayIdx & 7]));
            }
        }

        using var fb = selectedTileBitmap.Lock();
        Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        SelectedTileImage.Source = null;
        SelectedTileImage.Source = selectedTileBitmap;

        var label = sourceIndex <= 1
            ? $"CG-ROM Page {sourceIndex}  Code=${selectedTileIndex:X2}"
            : $"PCG Bank {sourceIndex - 2}  Index=${selectedTileIndex:X2} (#{(sourceIndex - 2) * 256 + selectedTileIndex})";
        var bytesStr = string.Join(",", rowBytes.Select(x => $"${x:X2}"));
        SelectedTileInfoText.Text = $"{label}\nDEFB {bytesStr}";
    }

    private void RenderVramPreviewBitmap()
    {
        vramPreviewBitmap ??= new WriteableBitmap(
            new PixelSize(HardwareConstants.ScreenWidth, HardwareConstants.ScreenHeight),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        var fbData = machine.FrameBuffer;
        var palette = machine.Screen.Palette;
        var pixels = new int[HardwareConstants.ScreenWidth * HardwareConstants.ScreenHeight];

        for (var i = 0; i < pixels.Length; i++)
        {
            var color = palette[fbData[i] & 7];
            pixels[i] = unchecked((int)(0xFF000000u | (uint)TextScreen.RgbColors[color & 7]));
        }

        using var fb = vramPreviewBitmap.Lock();
        Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        VramPreviewImage.Source = null;
        VramPreviewImage.Source = vramPreviewBitmap;
        PriorityRegisterText.Text = $"Port F0h={machine.Screen.Priority:X2}h (PCG表示={machine.Screen.PcgVisible}, PCG前面={machine.Screen.PcgInFront})";
    }

    private void UpdateVramCellInfo()
    {
        var cell = selectedVramRow * HardwareConstants.TextColumns + selectedVramCol;
        if ((uint)cell >= 1000) return;

        var ch = machine.Screen.GetCharacterCode(cell);
        var attr = machine.Screen.GetColorAttribute(cell);
        var pcg = machine.Screen.GetPcgCode(cell);
        var pcgAttr = machine.Screen.GetPcgAttribute(cell);
        var fg = (attr >> 4) & 7;
        var bg = attr & 7;
        var page = (attr >> 7) & 1;
        var pcgEnabled = (pcgAttr & 8) != 0;
        var pcgBank = (pcgAttr >> 6) & 3;
        var pcgId = pcgBank * 256 + pcg;

        VramCellInfoText.Text =
            $"Cell ({selectedVramCol},{selectedVramRow})  VRAM=${0xD000 + cell:X4}\n" +
            $"Char=${ch:X2} (Page {page})  ColorAttr=${attr:X2} (FG={fg}, BG={bg})\n" +
            $"PCG={(pcgEnabled ? "ON" : "OFF")}  Bank={pcgBank} Code=${pcg:X2} (#{pcgId})  PCGAttr=${pcgAttr:X2}";
    }

    private void UpdatePaletteSwatches()
    {
        var palette = machine.Screen.Palette;
        for (var i = 0; i < 8 && i < PaletteSwatchesPanel.Children.Count; i++)
        {
            if (PaletteSwatchesPanel.Children[i] is StackPanel sp && sp.Tag is Border box)
            {
                var disp = palette[i] & 7;
                var rgb = TextScreen.RgbColors[disp];
                box.Background = new SolidColorBrush(Color.FromRgb(
                    (byte)((rgb >> 16) & 0xFF),
                    (byte)((rgb >> 8) & 0xFF),
                    (byte)(rgb & 0xFF)));
                if (sp.Children[1] is TextBlock lbl)
                {
                    lbl.Text = $"{i}→{disp}";
                }
            }
        }
    }

    // --- Event handlers -----------------------------------------------------

    private void OnJumpDisasmClick(object? sender, RoutedEventArgs args)
    {
        if (MachineDebugger.TryParseHexAddress(DisasmAddrTextBox.Text ?? "", out var addr))
        {
            FollowPcCheckBox.IsChecked = false;
            disasmBaseAddress = addr;
            RefreshCpuAndMemoryTab();
        }
    }

    private void OnJumpDisasmPcClick(object? sender, RoutedEventArgs args)
    {
        FollowPcCheckBox.IsChecked = true;
        disasmBaseAddress = machine.Cpu.Registers.PC;
        RefreshCpuAndMemoryTab();
    }

    private void OnQuickJumpDisasmClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string hex } && MachineDebugger.TryParseHexAddress(hex, out var addr))
        {
            FollowPcCheckBox.IsChecked = false;
            disasmBaseAddress = addr;
            DisasmAddrTextBox.Text = hex;
            RefreshCpuAndMemoryTab();
        }
    }

    private void OnDisasmDoubleTapped(object? sender, TappedEventArgs args) =>
        OnToggleSelectedDisasmBpClick(null, new RoutedEventArgs());

    private void OnToggleSelectedDisasmBpClick(object? sender, RoutedEventArgs args)
    {
        var idx = DisasmListBox.SelectedIndex;
        if ((uint)idx >= currentDisasmLines.Count) return;

        var addr = currentDisasmLines[idx].Address;
        var added = false;
        runner.Invoke(() => added = machine.Debugger.ToggleBreakpoint(addr));
        DebuggerStatusText.Text = added ? $"ブレークポイント設定: {addr:X4}h" : $"ブレークポイント解除: {addr:X4}h";
        RefreshCpuAndMemoryTab();
    }

    private async void OnLoadSymbolsClick(object? sender, RoutedEventArgs args)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "シンボルファイル (.sym / .map / .lst / .txt) を選択",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("シンボルファイル") { Patterns = ["*.sym", "*.map", "*.lst", "*.txt", "*.*"] },
            ],
        });

        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        var text = await File.ReadAllTextAsync(path);
        var count = 0;
        runner.Invoke(() => count = machine.Debugger.LoadSymbolsFromText(text));
        DebuggerStatusText.Text = $"シンボル {count} 件を読み込みました ({Path.GetFileName(path)})";
        RefreshCpuAndMemoryTab();
    }

    private void OnToggleFlagClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string bitStr } || !int.TryParse(bitStr, out var bit)) return;
        runner.Invoke(() =>
        {
            var af = (ushort)machine.Cpu.Registers.AF;
            machine.Cpu.Registers.AF = (short)(af ^ (1 << bit));
        });
        RefreshCpuAndMemoryTab();
    }

    private void OnSetRegisterValueClick(object? sender, RoutedEventArgs args)
    {
        if (!MachineDebugger.TryParseHexAddress(EditRegValueTextBox.Text ?? "", out var val))
        {
            DebuggerStatusText.Text = "レジスタ値には 16進数 (0000〜FFFF) を入力してください";
            return;
        }

        var regIndex = EditRegComboBox.SelectedIndex;
        runner.Invoke(() =>
        {
            var r = machine.Cpu.Registers;
            switch (regIndex)
            {
                case 0: r.PC = val; break;
                case 1: r.SP = (short)val; break;
                case 2: r.AF = (short)val; break;
                case 3: r.BC = (short)val; break;
                case 4: r.DE = (short)val; break;
                case 5: r.HL = (short)val; break;
                case 6: r.IX = (short)val; break;
                case 7: r.IY = (short)val; break;
            }
        });
        RefreshView(force: true);
    }

    private void OnJumpMemClick(object? sender, RoutedEventArgs args)
    {
        if (MachineDebugger.TryParseHexAddress(MemAddrTextBox.Text ?? "", out var addr))
        {
            memoryBaseAddress = (ushort)(addr & 0xFFF0);
            RefreshCpuAndMemoryTab();
        }
    }

    private void OnQuickJumpMemClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string hex } && MachineDebugger.TryParseHexAddress(hex, out var addr))
        {
            memoryBaseAddress = (ushort)(addr & 0xFFF0);
            MemAddrTextBox.Text = hex;
            RefreshCpuAndMemoryTab();
        }
    }

    private void OnPokeMemoryClick(object? sender, RoutedEventArgs args)
    {
        if (!MachineDebugger.TryParseHexAddress(PokeAddrTextBox.Text ?? "", out var addr)
            || !MachineDebugger.TryParseHexAddress(PokeValTextBox.Text ?? "", out var val)
            || val > 0xFF)
        {
            DebuggerStatusText.Text = "書込アドレス (0000〜FFFF) と値 (00〜FF) を 16進数で入力してください";
            return;
        }

        runner.Invoke(() => machine.PokeMemory(addr, (byte)val));
        DebuggerStatusText.Text = $"メモリ書込: {addr:X4}h <= {val:X2}h";
        RefreshCpuAndMemoryTab();
    }

    private void OnAddBreakpointClick(object? sender, RoutedEventArgs args)
    {
        if (!MachineDebugger.TryParseHexAddress(BpAddrTextBox.Text ?? "", out var addr)) return;
        runner.Invoke(() => machine.Debugger.AddBreakpoint(addr));
        BpAddrTextBox.Text = string.Empty;
        RefreshCpuAndMemoryTab();
    }

    private void OnClearBreakpointsClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(() => machine.Debugger.ClearBreakpoints());
        RefreshCpuAndMemoryTab();
    }

    private void OnAddWatchpointClick(object? sender, RoutedEventArgs args)
    {
        if (!MachineDebugger.TryParseHexAddress(WatchAddrTextBox.Text ?? "", out var addr)) return;
        var mode = WatchModeComboBox.SelectedIndex switch
        {
            0 => MemoryWatchMode.Read,
            2 => MemoryWatchMode.ReadWrite,
            _ => MemoryWatchMode.Write,
        };
        runner.Invoke(() => machine.Debugger.SetWatchpoint(addr, mode));
        WatchAddrTextBox.Text = string.Empty;
        RefreshCpuAndMemoryTab();
    }

    private void OnClearWatchpointsClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(() => machine.Debugger.ClearWatchpoints());
        RefreshCpuAndMemoryTab();
    }

    private void OnRemoveSelectedBpDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (BreakpointsListBox.SelectedItem is not string text) return;
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2 || !MachineDebugger.TryParseHexAddress(tokens[1], out var addr)) return;

        runner.Invoke(() =>
        {
            if (tokens[0] == "BP") machine.Debugger.RemoveBreakpoint(addr);
            else machine.Debugger.SetWatchpoint(addr, MemoryWatchMode.None);
        });
        RefreshCpuAndMemoryTab();
    }

    private void OnOpenSoundMonitorFromDebugClick(object? sender, RoutedEventArgs args) =>
        onOpenSoundMonitor?.Invoke();

    private void OnSoundTraceChanged(object? sender, RoutedEventArgs args)
    {
        if (!controlsInitialized) return;
        var enabled = SoundTraceCheckBox.IsChecked == true;
        runner.Post(() => machine.Debugger.SoundTraceEnabled = enabled);
    }

    private void OnSoundFilterChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!controlsInitialized) return;
        RefreshSoundLogList();
    }

    private void OnSetSoundBreakClick(object? sender, RoutedEventArgs args)
    {
        var chip = SoundBreakChipComboBox.SelectedIndex switch
        {
            1 => SoundLogChip.Dcsg1,
            2 => SoundLogChip.Dcsg2,
            3 => SoundLogChip.Ym2151,
            _ => (SoundLogChip?)null,
        };

        byte? reg = null;
        if (chip.HasValue)
        {
            if (!MachineDebugger.TryParseHexAddress(SoundBreakRegTextBox.Text ?? "", out var regVal) || regVal > 0xFF)
            {
                DebuggerStatusText.Text = "停止条件レジスタには 00〜FF の16進数を指定してください";
                return;
            }

            reg = (byte)regVal;
        }

        runner.Invoke(() =>
        {
            machine.Debugger.SoundBreakChip = chip;
            machine.Debugger.SoundBreakRegister = reg;
            machine.SyncDebugHooks();
        });
        DebuggerStatusText.Text = chip.HasValue ? $"サウンド条件停止設定: {chip} Reg {reg:X2}h" : "サウンド条件停止を解除しました";
    }

    private void OnClearSoundLogClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(() => machine.Debugger.ClearSoundLogs());
        RefreshSoundLogList();
    }

    private async void OnExportSoundLogClick(object? sender, RoutedEventArgs args)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "サウンドトレースログを保存",
            SuggestedFileName = "sound_trace.csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;

        var entries = machine.Debugger.SnapshotSoundLogs();
        var sb = new StringBuilder();
        sb.AppendLine("Frame,Scanline,PC,Chip,Register,Value,Summary");
        foreach (var e in entries)
        {
            sb.AppendLine($"{e.Frame},{e.Scanline},{e.Pc:X4},{e.Chip},{e.RegisterOrPort:X2},{e.Value:X2},\"{e.Summary.Replace("\"", "\"\"")}\"");
        }

        await File.WriteAllTextAsync(path, sb.ToString(), Encoding.UTF8);
        DebuggerStatusText.Text = $"トレースログ {entries.Count} 件を保存しました";
    }

    private void OnPcgViewOptionsChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!controlsInitialized) return;
        RefreshGraphicsTab();
    }

    internal string HeaderPcTextForTest => HeaderPcText.Text ?? string.Empty;
    internal string HeaderFrameTextForTest => HeaderFrameText.Text ?? string.Empty;
    internal int DisasmCountForTest => currentDisasmLines.Count;

    private void OnPcgAtlasPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        var pos = args.GetPosition(PcgAtlasImage);
        var tx = Math.Clamp((int)(pos.X / (PcgAtlasImage.Bounds.Width / 16.0)), 0, 15);
        var ty = Math.Clamp((int)(pos.Y / (PcgAtlasImage.Bounds.Height / 16.0)), 0, 15);
        selectedTileIndex = ty * 16 + tx;
        RenderPcgAtlasBitmap();
        RenderSelectedTileBitmap();
    }

    private void OnVramPreviewPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        var pos = args.GetPosition(VramPreviewImage);
        selectedVramCol = Math.Clamp((int)(pos.X / (VramPreviewImage.Bounds.Width / HardwareConstants.TextColumns)), 0, 39);
        selectedVramRow = Math.Clamp((int)(pos.Y / (VramPreviewImage.Bounds.Height / HardwareConstants.TextRows)), 0, 24);
        UpdateVramCellInfo();
    }

    private static string FormatFrequencyNote(double hz)
    {
        var midi = (int)Math.Round(69 + 12 * Math.Log2(hz / 440.0));
        if (midi < 0 || midi > 127) return "---";
        var name = NoteNames[midi % 12];
        var octave = (midi / 12) - 1;
        return $"{name}{octave}";
    }

    private static string DecodeYmKc(byte kc)
    {
        var oct = (kc >> 4) & 7;
        var note = YmKcNoteTable[kc & 0x0F];
        return note == 255 ? "---" : $"{NoteNames[note]}{oct}";
    }
}
