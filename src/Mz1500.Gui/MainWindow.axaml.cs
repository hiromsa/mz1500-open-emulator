using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Mz1500.Audio;
using Mz1500.Core.Capture;
using Mz1500.Core.Input;
using Mz1500.Core.Machine;
using Mz1500.Core.Sound;
using Mz1500.Core.Storage;
using Mz1500.Core.Video;

namespace Mz1500.Gui;

/// <summary>
/// Main window: hosts the emulator screen (320x200 frame buffer scaled to a
/// WriteableBitmap), forwards keyboard input to the machine and offers media
/// insertion and reset through the menu.
/// </summary>
public partial class MainWindow : Window
{
    private readonly Mz1500Machine machine = new();
    private readonly EmulatorRunner runner;
    private readonly MachineAudioOutput? audio;
    private readonly RecentFileHistory qdHistory = new();
    private readonly RecentFileHistory tapeHistory = RecentFileHistory.ForTape();
    private readonly RecentFileHistory[] fdHistories =
    [
        RecentFileHistory.ForFloppyDrive(0),
        RecentFileHistory.ForFloppyDrive(1),
    ];
    private readonly EmulatorSettings settings = new();
    private readonly MediaLibraryService mediaLibrary = new();
    private readonly HostKeyboardSession hostKeyboard = new();
    private string? activeLibraryQdKey;
    private string? activeLibraryTapeKey;
    private string? activeLibraryQdGroupId;

    // dynamic group items and recent file items of the QD / Tape menus (tracked for removal on rebuild)
    private readonly List<Control> qdGroupMenuItems = [];
    private readonly List<Control> qdHistoryMenuItems = [];
    private readonly List<Control> tapeHistoryMenuItems = [];
    private string? lastTapeStatusTip;
    private string? lastQdStatusTip;
    private string? lastFd1StatusTip;
    private string? lastFd2StatusTip;
    private static readonly string[] FloppyExtensions =
    [
        "d88", "d77", "d8e", "1dd", "2d", "hdm", "hd5", "hd4", "hdb", "dd9", "dd6", "xdf", "sf7", "img", "fdi",
    ];

    private readonly uint[] argbColors = new uint[8];
    private readonly uint[] composedPalette = new uint[8];

    // media image given on the command line (inserted and booted at start-up)
    private readonly string? initialMediaPath;

    private readonly DispatcherTimer displayTimer = new() { Interval = TimeSpan.FromMilliseconds(8) };
    private long displayedFrameVersion;
    private long paletteFrame;
    private WindowState windowStateBeforeFullscreen = WindowState.Normal;

    // access lamps
    private const int QdLampOnMilliseconds = 300;
    private static readonly IBrush qdLampOnBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xA5, 0x00));
    private static readonly IBrush tapeLampOnBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly IBrush lampOffBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
    private static readonly IBrush recLampOnBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0x3A, 0x3A));
    private long qdLampOffTick;
    private readonly long[] fdLampOffTicks = new long[2];

    // video recording: an external ffmpeg process fed by the emulation thread.
    // The recording palette is a snapshot reference swapped on the UI thread
    // and read on the emulation thread, so it must be replaced (not mutated).
    private IVideoRecorder? recorder;
    private volatile uint[] recordingPalette = new uint[8];
    private RecordingFrameRenderer? recordingFrameRenderer;
    private byte[]? recordingFrameBuffer;

    // settings / sound monitor dialogs (non-modal, only one instance at a time)
    private SettingsWindow? settingsWindow;
    private SoundMonitorWindow? soundMonitorWindow;
    private SoftwareKeyboardWindow? softwareKeyboardWindow;
    private KeyboardMappingWindow? keyboardMappingWindow;
    private GamepadSettingsWindow? gamepadSettingsWindow;
    private Am7jSettingsWindow? am7jSettingsWindow;
    private DebuggerWindow? debuggerWindow;
    private MediaLibraryWindow? mediaLibraryWindow;
    private LibraryManagerWindow? libraryManagerWindow;
    private bool? lastDisplayedPaused;

    // game controller to keyboard mapper
    private readonly GamepadInputEngine gamepadEngine = new();
    private readonly GamepadHostActionTracker gamepadHostActions = new();
    private volatile bool isHostWindowActive;

    // parameterless constructor required by the XAML runtime loader (AVLN3001)
    public MainWindow()
        : this(initialMediaPath: null)
    {
    }

    public MainWindow(string? initialMediaPath)
    {
        this.initialMediaPath = initialMediaPath;
        InitializeComponent();
        Title = AppVersion.WindowTitle();

        runner = new EmulatorRunner(machine)
        {
            FastForwardCondition = () =>
                (settings.TapeFastLoad && machine.DataRecorder.IsRemote && machine.DataRecorder.IsPlaying)
                || (settings.QdFastLoad && machine.QuickDisk.IsActiveIo),
            BeforeFrame = frame => gamepadEngine.UpdateFrame(machine.Keyboard, machine.Am7j, frame, isHostWindowActive),
        };

        // the audio output may be unavailable (no sound device): run silent then
        try
        {
            audio = new MachineAudioOutput(machine.Sound);
        }
        catch (Exception)
        {
            audio = null;
        }

        settings.Load();
        ApplyStoredTheme();
        ApplyStoredHardwareSettings();
        ApplyGamepadSettings();
        Activated += (_, _) => isHostWindowActive = true;
        Deactivated += (_, _) =>
        {
            isHostWindowActive = false;
            runner.Post(() => hostKeyboard.ClearAll(machine.Keyboard));
        };
        isHostWindowActive = IsActive;
        qdHistory.Load();
        tapeHistory.Load();
        fdHistories[0].Load();
        fdHistories[1].Load();
        mediaLibrary.Load(settings.LibraryDirectory);
        mediaLibrary.LibraryChanged += () => Dispatcher.UIThread.Post(RefreshQdDynamicMenus);
        ApplyStoredVolumes();
        RefreshQdDynamicMenus();
        RebuildTapeHistoryMenu();
        RefreshFloppyMenus(0);
        RefreshFloppyMenus(1);
        UpdateMediaIndicators();

        LoadColorPalette();
        ComposePaletteLookup();
        ApplyStoredScreenStyle();

        displayTimer.Tick += (_, _) => UpdateDisplay();
        displayTimer.Start();

        // the video recording captures every frame right after it was rendered
        runner.FrameExecuted += OnFrameExecuted;

        AddHandler(KeyDownEvent, OnHostKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnHostKeyUp, RoutingStrategies.Tunnel);

        // dropping a quick disk / tape image on the window swaps the disk without
        // resetting (a PCG loaded from another disk must stay resident)
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);

        InitializeResponsiveMenu();
        InitializeStateAndRewind();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, RoutedEventArgs args)
    {
        var monitorDirectory = RomLocator.FindMonitor(settings.RomDirectory);
        if (monitorDirectory is null)
        {
            // released build without ROM images yet: let the user pick the monitor ROM folder
            StatusText.Text = "Select the monitor ROM folder containing IPL.ROM / EXT.ROM ...";
            monitorDirectory = await PickFolderAsync("モニタ ROM フォルダを選択 (IPL.ROM / EXT.ROM)");
            if (monitorDirectory is null)
            {
                StatusText.Text = "ROM images not set: use PC > モニタ ROM フォルダを選択...";
                return;
            }

            settings.RomDirectory = monitorDirectory;
            settings.Save();
        }

        var fontDirectory = RomLocator.FindFont(settings.FontRomDirectory, monitorDirectory);
        StartWithRoms(monitorDirectory, fontDirectory);

        // a media image passed on the command line is inserted and booted at once
        if (initialMediaPath is not null)
        {
            BootMedia(initialMediaPath);
        }

        await Task.Yield();
    }

    /// <summary>Resolves the active monitor and font ROM folders from settings and starts the emulation.</summary>
    private void StartWithCurrentRoms()
    {
        var monitorDirectory = RomLocator.FindMonitor(settings.RomDirectory);
        var fontDirectory = RomLocator.FindFont(settings.FontRomDirectory, monitorDirectory);
        if (monitorDirectory is null && fontDirectory is null)
        {
            return;
        }

        StartWithRoms(monitorDirectory, fontDirectory);
    }

    /// <summary>Loads the monitor and font ROM images and starts the emulation (also used when
    /// a ROM folder is reselected from the PC menu or Settings window).</summary>
    private void StartWithRoms(string? monitorRomDirectory, string? fontRomDirectory)
    {
        audio?.Stop();
        runner.Invoke(() =>
        {
            machine.LoadRoms(monitorRomDirectory, fontRomDirectory);
            machine.Reset();
            runner.ResetAudioLead();
            runner.Rewind.ResetToCurrent(machine);
        });
        softwareKeyboardWindow?.RefreshFontRom();
        if (!runner.Paused)
        {
            audio?.Start();
        }

        runner.Start();
        StatusText.Text = FormatRomStatusText(monitorRomDirectory, fontRomDirectory);
    }

    private static string FormatRomStatusText(string? monitorDirectory, string? fontDirectory)
    {
        var hasIpl = !string.IsNullOrWhiteSpace(monitorDirectory) && RomLocator.HasBootRom(monitorDirectory);
        if (!hasIpl)
        {
            return "Started without IPL.ROM: the machine cannot boot from this folder.";
        }

        var effectiveFontDir = !string.IsNullOrWhiteSpace(fontDirectory) ? fontDirectory : monitorDirectory;
        var hasFont = !string.IsNullOrWhiteSpace(effectiveFontDir) && RomLocator.HasFontRom(effectiveFontDir);
        var monitorName = RomLocator.GetFolderDisplayName(monitorDirectory);
        var fontName = RomLocator.GetFolderDisplayName(effectiveFontDir);

        if (string.Equals(monitorDirectory, effectiveFontDir, StringComparison.OrdinalIgnoreCase))
        {
            return hasFont
                ? $"Started (ROMs: {monitorName})"
                : $"Started (Monitor: {monitorName}, FONT.ROM missing)";
        }

        return hasFont
            ? $"Started (Monitor: {monitorName}, Font: {fontName})"
            : $"Started (Monitor: {monitorName}, FONT.ROM missing in {fontName})";
    }

    /// <summary>Asks the user to pick a folder with the given dialog title.</summary>
    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    // --- keyboard -----------------------------------------------------------

    private void OnHostKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.F12)
        {
            ResetMachine();
            args.Handled = true;
            return;
        }

        if (args.KeyModifiers == KeyModifiers.None)
        {
            switch (args.Key)
            {
                case Key.F6:
                    QuickSaveState();
                    args.Handled = true;
                    return;
                case Key.F7:
                    QuickLoadState();
                    args.Handled = true;
                    return;
                case Key.F8:
                    HandleRewindKeyDown();
                    args.Handled = true;
                    return;
                case Key.F10:
                    HandleForwardKeyDown();
                    args.Handled = true;
                    return;
            }
        }

        // host level window shortcuts (not forwarded to the machine)
        if (args.Key == Key.F11 || (args.Key == Key.Enter && args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Alt))
        {
            ToggleFullscreen();
            args.Handled = true;
            return;
        }

        if (args.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var preset = args.Key switch
            {
                >= Key.D1 and <= Key.D8 => (int)args.Key - (int)Key.D1 + 1,
                >= Key.NumPad1 and <= Key.NumPad8 => (int)args.Key - (int)Key.NumPad1 + 1,
                _ => 0,
            };
            if (preset > 0)
            {
                ApplyScalePreset(preset);
                args.Handled = true;
                return;
            }

            if (args.Key == Key.P)
            {
                TogglePause();
                args.Handled = true;
                return;
            }

            if (args.Key is Key.OemComma or Key.OemPeriod && args.Key == Key.OemComma)
            {
                OpenSettings();
                args.Handled = true;
                return;
            }

            if (args.Key == Key.F2)
            {
                _ = SaveScreenshotAsync();
                args.Handled = true;
                return;
            }

            if (args.Key == Key.F3)
            {
                CopyScreenshotToClipboard();
                args.Handled = true;
                return;
            }

            if (args.Key == Key.R)
            {
                _ = ToggleRecordingAsync();
                args.Handled = true;
                return;
            }

            if (args.Key == Key.K)
            {
                OpenSoftwareKeyboard();
                args.Handled = true;
                return;
            }

            if (args.Key == Key.L)
            {
                OpenMediaLibraryWindow();
                args.Handled = true;
                return;
            }

            if (args.Key == Key.D && args.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                OpenDebugger();
                args.Handled = true;
                return;
            }
        }

        var overrides = settings.SpecialKeyOverrides;
        var key = args.Key;
        var physicalKey = args.PhysicalKey;
        var keySymbol = args.KeySymbol;
        if (KeyMap.Resolve(overrides, key, physicalKey, keySymbol) is not null)
        {
            runner.Post(() => hostKeyboard.HandleKeyDown(machine.Keyboard, overrides, key, physicalKey, keySymbol));
            args.Handled = true;
        }
    }

    private void OnHostKeyUp(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.F8)
        {
            HandleRewindKeyUp();
            args.Handled = true;
            return;
        }

        if (args.Key == Key.F10)
        {
            HandleForwardKeyUp();
            args.Handled = true;
            return;
        }

        var key = args.Key;
        var physicalKey = args.PhysicalKey;
        runner.Post(() => hostKeyboard.HandleKeyUp(machine.Keyboard, key, physicalKey));
        if (KeyMap.Resolve(settings.SpecialKeyOverrides, key, physicalKey, args.KeySymbol) is not null)
        {
            args.Handled = true;
        }
    }

    // --- display ------------------------------------------------------------

    /// <summary>Loads the 8 display colors of the selected color profile as
    /// 0xAARRGGBB values (the palette lookup composes them afterwards).</summary>
    private void LoadColorPalette()
    {
        var colors = ScreenColorPalette.GetArgbColors(settings.ColorProfile);
        for (var i = 0; i < 8; i++)
        {
            argbColors[i] = colors[i];
        }
    }

    /// <summary>Composes frame buffer color number to displayed color (port F1h).</summary>
    private void ComposePaletteLookup()
    {
        var palette = machine.Screen.Palette;
        for (var i = 0; i < 8; i++)
        {
            composedPalette[i] = argbColors[palette[i] & 7];
        }

        paletteFrame = machine.FrameCount;
        recordingPalette = (uint[])composedPalette.Clone();
    }

    private void UpdateDisplay()
    {
        UpdateGamepadHostActions();

        if (runner.FrameVersion != displayedFrameVersion)
        {
            displayedFrameVersion = runner.FrameVersion;

            // rebuild the composed palette when a frame has passed (port F1h writes)
            if (machine.FrameCount != paletteFrame)
            {
                ComposePaletteLookup();
            }

            Screen.Present(machine.FrameBuffer, composedPalette);
        }

        var paused = runner.Paused;
        if (lastDisplayedPaused != paused)
        {
            lastDisplayedPaused = paused;
            PauseMenuItem.IsChecked = paused;
            Title = AppVersion.WindowTitle(paused);
        }

        var pauseMark = paused ? "PAUSED  " : "";
        StatsText.Text = $"{pauseMark}{Screen.EffectiveScalePercent,3:F0}%  {runner.FramesPerSecond,5:F1} fps";

        // light the quick disk access lamp for a moment after every drive access
        if (machine.QuickDisk.ReadAccessLamp())
        {
            qdLampOffTick = Environment.TickCount64 + QdLampOnMilliseconds;
        }

        QdAccessLamp.Fill = Environment.TickCount64 < qdLampOffTick ? qdLampOnBrush : lampOffBrush;
        for (var drive = 0; drive < 2; drive++)
        {
            if (machine.FloppyController.ReadAccessLamp(drive))
            {
                fdLampOffTicks[drive] = Environment.TickCount64 + QdLampOnMilliseconds;
            }
        }

        var nowTick = Environment.TickCount64;
        Fd1AccessLamp.Fill = nowTick < fdLampOffTicks[0] ? qdLampOnBrush : lampOffBrush;
        Fd2AccessLamp.Fill = nowTick < fdLampOffTicks[1] ? qdLampOnBrush : lampOffBrush;
        var tapeActive = machine.DataRecorder.IsRemote && machine.DataRecorder.IsPlaying;
        TapeLamp.Fill = tapeActive && (nowTick / 250) % 2 == 0
            ? tapeLampOnBrush
            : lampOffBrush;
        UpdateTapeAndQdMenuStatus();
        UpdateMediaIndicators();
        UpdateRecordingIndicator();
    }

    // --- view / window -------------------------------------------------------

    private void OnScalePresetClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: string raw } && int.TryParse(raw, out var scale) && scale is >= 1 and <= 8)
        {
            ApplyScalePreset(scale);
        }
    }

    /// <summary>Resizes the window so the screen matches scale x 320x200 in physical pixels.</summary>
    private void ApplyScalePreset(int scale)
    {
        ExitFullscreen();
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
        }

        var renderScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var targetWidthPx = HardwareConstants.ScreenWidth * scale;
        var targetHeightPx = HardwareConstants.ScreenHeight * scale;
        if (scale == 1 && Screen.AspectMode == ScreenAspectMode.Crt43)
        {
            // Keep at least 320 physical pixels horizontally in 4:3 so columns are never dropped
            targetHeightPx = 240;
        }

        // the difference between the outer window size and the client area is
        // the OS chrome; add the menu and status bar to get the client size
        var chromeWidth = Width - ClientSize.Width;
        var chromeHeight = Height - ClientSize.Height;
        Width = targetWidthPx / renderScale + chromeWidth;
        Height = targetHeightPx / renderScale + MainMenu.Bounds.Height + StatusBar.Bounds.Height + chromeHeight;
        StatusText.Text = targetHeightPx != HardwareConstants.ScreenHeight * scale
            ? $"Scale: {targetWidthPx}x{targetHeightPx} px (CRT 4:3 min)"
            : $"Scale: {scale * 100}% ({targetWidthPx}x{targetHeightPx} px)";
    }

    private void OnFullscreenClick(object? sender, RoutedEventArgs args) => ToggleFullscreen();

    /// <summary>Double click on the screen area toggles fullscreen.</summary>
    private void OnScreenDoubleTapped(object? sender, TappedEventArgs args)
    {
        ToggleFullscreen();
        args.Handled = true;
    }

    private void ToggleFullscreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            ExitFullscreen();
        }
        else
        {
            EnterFullscreen();
        }
    }

    private void EnterFullscreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            return;
        }

        windowStateBeforeFullscreen = WindowState;
        StatusBar.IsVisible = false;
        WindowState = WindowState.FullScreen;
        OnEnteredFullscreenOverlay();
    }

    private void ExitFullscreen()
    {
        if (WindowState != WindowState.FullScreen)
        {
            return;
        }

        WindowState = windowStateBeforeFullscreen;
        OnExitedFullscreenOverlay();
        StatusBar.IsVisible = true;
    }

    private void OnAspectSquareClick(object? sender, RoutedEventArgs args) => SetAspect(ScreenAspectMode.SquarePixels);

    private void OnAspectCrtClick(object? sender, RoutedEventArgs args) => SetAspect(ScreenAspectMode.Crt43);

    private void OnAspectFreeClick(object? sender, RoutedEventArgs args) => SetAspect(ScreenAspectMode.Free);

    private void SetAspect(ScreenAspectMode mode)
    {
        Screen.AspectMode = mode;
        AspectSquareMenuItem.IsChecked = mode == ScreenAspectMode.SquarePixels;
        AspectCrtMenuItem.IsChecked = mode == ScreenAspectMode.Crt43;
        AspectFreeMenuItem.IsChecked = mode == ScreenAspectMode.Free;
        settings.ScreenAspect = mode;
        settings.Save();
        StatusText.Text = $"Aspect: {mode}";
    }

    private void OnSnapClick(object? sender, RoutedEventArgs args)
    {
        var snap = SnapMenuItem.IsChecked == true;
        Screen.SnapToIntegerScale = snap;
        settings.SnapToIntegerScale = snap;
        settings.Save();
    }

    // --- screen style / color profile ---------------------------------------

    /// <summary>Restores the screen style and color profile from the settings
    /// at start-up (the actual filter may have fallen back from CRT Royale).</summary>
    private void ApplyStoredScreenStyle()
    {
        SetAspect(settings.ScreenAspect);
        SnapMenuItem.IsChecked = settings.SnapToIntegerScale;
        Screen.SnapToIntegerScale = settings.SnapToIntegerScale;
        Screen.FilterMode = settings.ScreenFilter;
        SetFilterModeMenuChecks(Screen.FilterMode);
        SetColorProfileMenuChecks(settings.ColorProfile);
    }

    private void OnFilterNoneClick(object? sender, RoutedEventArgs args) => SetFilterMode(ScreenFilterMode.None);

    private void OnFilterSmoothClick(object? sender, RoutedEventArgs args) => SetFilterMode(ScreenFilterMode.SmoothPixel);

    private void OnFilterCrtClick(object? sender, RoutedEventArgs args) => SetFilterMode(ScreenFilterMode.CrtRoyale);

    private static readonly Dictionary<ScreenFilterMode, string> filterLabels = new()
    {
        [ScreenFilterMode.None] = "None (dot by dot)",
        [ScreenFilterMode.SmoothPixel] = "Smooth Pixel (rounded corners)",
        [ScreenFilterMode.CrtRoyale] = "CRT Royale",
    };

    private void SetFilterMode(ScreenFilterMode mode)
    {
        Screen.FilterMode = mode;
        var actual = Screen.FilterMode;
        SetFilterModeMenuChecks(actual);
        settings.ScreenFilter = actual;
        settings.Save();
        StatusText.Text = actual == mode
            ? $"Screen style: {filterLabels[actual]}"
            : "Screen style: CRT Royale unavailable on this system, using None";
    }

    private void SetFilterModeMenuChecks(ScreenFilterMode mode)
    {
        FilterNoneMenuItem.IsChecked = mode == ScreenFilterMode.None;
        FilterSmoothMenuItem.IsChecked = mode == ScreenFilterMode.SmoothPixel;
        FilterCrtMenuItem.IsChecked = mode == ScreenFilterMode.CrtRoyale;
    }

    private void OnProfileRawClick(object? sender, RoutedEventArgs args) => SetColorProfile(ColorProfileMode.RawDigital);

    private void OnProfilePhosphorClick(object? sender, RoutedEventArgs args) => SetColorProfile(ColorProfileMode.CrtPhosphor);

    private static readonly Dictionary<ColorProfileMode, string> colorProfileLabels = new()
    {
        [ColorProfileMode.RawDigital] = "Raw Digital RGB",
        [ColorProfileMode.CrtPhosphor] = "CRT Phosphor",
    };

    /// <summary>Switches the palette table and refreshes the current frame at once.</summary>
    private void SetColorProfile(ColorProfileMode mode)
    {
        settings.ColorProfile = mode;
        settings.Save();
        LoadColorPalette();
        ComposePaletteLookup();
        SetColorProfileMenuChecks(mode);
        Screen.Present(machine.FrameBuffer, composedPalette);
        StatusText.Text = $"Color profile: {colorProfileLabels[mode]}";
    }

    private void SetColorProfileMenuChecks(ColorProfileMode mode)
    {
        ProfileRawMenuItem.IsChecked = mode == ColorProfileMode.RawDigital;
        ProfilePhosphorMenuItem.IsChecked = mode == ColorProfileMode.CrtPhosphor;
    }

    // --- pause / screenshot --------------------------------------------------

    private void OnPauseClick(object? sender, RoutedEventArgs args) => SetPaused(PauseMenuItem.IsChecked == true);

    private void OnTogglePauseFromDebugClick(object? sender, RoutedEventArgs args) => TogglePause();

    private void TogglePause() => SetPaused(!runner.Paused);

    private void SetPaused(bool paused)
    {
        rewindHoldTimer.Stop();
        rewindHoldDirection = 0;
        isRewindKeyDown = false;
        isForwardKeyDown = false;
        isRewindSessionActive = false;

        if (!paused)
        {
            runner.Invoke(() => machine.Debugger.PrepareResume(machine.Cpu.Registers.PC));
        }

        runner.Paused = paused;
        PauseMenuItem.IsChecked = paused;
        if (paused)
        {
            audio?.Stop();
            StatusText.Text = "Paused";
        }
        else
        {
            audio?.Start();
            StatusText.Text = "Resumed";
        }
    }

    private async void OnSaveScreenshotClick(object? sender, RoutedEventArgs args) => await SaveScreenshotAsync();

    private async Task SaveScreenshotAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = $"mz1500_frame{runner.FrameVersion:D6}",
            FileTypeChoices = [new FilePickerFileType("PNG image") { Patterns = ["*.png"] }],
        });
        var path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        await using var stream = File.Create(path);
        Screen.SaveFrame(stream);
        StatusText.Text = $"Screenshot saved: {Path.GetFileName(path)}";
    }

    private void OnCopyScreenshotClick(object? sender, RoutedEventArgs args) => CopyScreenshotToClipboard();

    private void CopyScreenshotToClipboard()
    {
        if (!Screen.TryCaptureRenderedFrame(out var bgra, out var width, out var height))
        {
            StatusText.Text = "No frame available to copy";
            return;
        }

        StatusText.Text = ClipboardImageHelper.TrySetImage(bgra, width, height)
            ? $"Screenshot copied to clipboard ({width}x{height})"
            : "Failed to copy screenshot to clipboard";
    }

    // --- video recording (Media Foundation / FFmpeg hybrid) -------------------

    private void OnToggleRecordingClick(object? sender, RoutedEventArgs args) => _ = ToggleRecordingAsync();

    /// <summary>Starts a recording when none runs, stops the running one otherwise.</summary>
    private async Task ToggleRecordingAsync()
    {
        if (recorder is { State: VideoRecordingState.Recording })
        {
            await StopRecordingAsync();
        }
        else
        {
            await StartRecordingAsync();
        }
    }

    private async Task StartRecordingAsync()
    {
        if (recorder is { State: VideoRecordingState.Recording })
        {
            return;
        }

        string? ffmpegExecutable = null;
        if (settings.RecordingBackend == VideoRecordingBackend.Ffmpeg)
        {
            try
            {
                ffmpegExecutable = FfmpegLocator.Resolve(settings.FfmpegPath);
            }
            catch (Exception exception)
            {
                StatusText.Text = exception.Message;
                return;
            }
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = $"mz1500_{DateTime.Now:yyyyMMdd_HHmmss}",
            DefaultExtension = "mp4",
            FileTypeChoices = [new FilePickerFileType("MP4 video") { Patterns = ["*.mp4"] }],
        });
        var outputPath = file?.TryGetLocalPath();
        if (outputPath is null)
        {
            return;
        }

        // audio and video must begin at the same point in time: stop the audio
        // playback and clear the samples the sound system already produced, so
        // the recorded streams both start with the next executed frame
        audio?.Stop();

        // the recording resolution and screen style are captured when the
        // recording starts; changing the settings applies to the next one
        var scalePercent = Math.Clamp(settings.FfmpegScalePercent / 50 * 50, 100, 400);
        var frameWidth = HardwareConstants.ScreenWidth * scalePercent / 100;
        var frameHeight = HardwareConstants.ScreenHeight * scalePercent / 100;
        IVideoRecorder newRecorder = ffmpegExecutable is not null
            ? new FfmpegVideoRecorder(
                ffmpegExecutable, HardwareConstants.FramesPerSecond, settings.FfmpegFramerate,
                frameWidth, frameHeight)
            : new MediaFoundationVideoRecorder(
                HardwareConstants.FramesPerSecond, settings.FfmpegFramerate,
                frameWidth, frameHeight);
        var newFrameRenderer = new RecordingFrameRenderer(
            settings.FfmpegRecordCrtFilter, settings.ScreenFilter, frameWidth, frameHeight);
        try
        {
            runner.Invoke(() =>
            {
                machine.Sound.ClearOutputBuffer();
                newRecorder.Start(outputPath);
                machine.Sound.SetRecordingTap(newRecorder.AudioTap);
            });
        }
        catch (Exception exception)
        {
            audio?.Start();
            newRecorder.Dispose();
            newFrameRenderer.Dispose();
            StatusText.Text = $"Recording failed: {exception.Message}";
            return;
        }

        audio?.Start();
        recordingFrameRenderer?.Dispose();
        recordingFrameRenderer = newFrameRenderer;
        recordingFrameBuffer = new byte[frameWidth * frameHeight * 4];
        recorder = newRecorder;
        UpdateRecordingMenu();
        var engineLabel = ffmpegExecutable is not null ? "FFmpeg" : "Windows標準";
        StatusText.Text = $"Recording started ({engineLabel}): {Path.GetFileName(outputPath)} ({frameWidth}x{frameHeight}" +
                          (settings.FfmpegRecordCrtFilter ? ", screen effects)" : ")");
    }

    private async Task StopRecordingAsync()
    {
        var current = recorder;
        if (current is null)
        {
            return;
        }

        recorder = null; // the frame hook stops feeding the recorder at once
        recordingFrameRenderer?.Dispose();
        recordingFrameRenderer = null;
        recordingFrameBuffer = null;
        try
        {
            runner.Invoke(() => machine.Sound.SetRecordingTap(null));
        }
        catch
        {
            // the emulation thread is not running: nothing to detach
        }

        UpdateRecordingMenu();
        try
        {
            await current.StopAsync();
            StatusText.Text = $"Recording saved: {Path.GetFileName(current.OutputPath)}" +
                (current.FramesDropped > 0 ? $" ({current.FramesDropped} frames dropped)" : string.Empty);
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Recording failed: {exception.Message}";
        }
        finally
        {
            current.Dispose();
            UpdateRecordingMenu();
        }
    }

    /// <summary>Feeds the freshly rendered frame to the running recorder:
    /// the frame renderer applies the configured screen style and recording
    /// resolution, then hands the BGRA pixels to the recorder. Called on the
    /// emulation thread right after the machine frame finished; must stay fast
    /// (one palette/screen pass, resample and a queue write).</summary>
    private void OnFrameExecuted()
    {
        var current = recorder;
        var buffer = recordingFrameBuffer;
        if (current is not { State: VideoRecordingState.Recording } || buffer is null)
        {
            return;
        }

        recordingFrameRenderer?.Render(machine.FrameBuffer, recordingPalette, buffer);
        current.SubmitFrame(buffer);
    }

    /// <summary>Refreshes the recording menu item texts and tooltip.</summary>
    private void UpdateRecordingMenu()
    {
        var isRecording = recorder is { State: VideoRecordingState.Recording };
        RecordingMenuLabel.Text = isRecording
            ? "MP4 動画録画を停止"
            : "MP4 動画録画を開始...";
        ToolTip.SetTip(
            RecordingMenuItem,
            isRecording && recorder is { } running
                ? $"Recording to {running.OutputPath}"
                : "外部 ffmpeg.exe を使って映像と音声を MP4 に録画 (Capture > 録画設定)");
    }

    /// <summary>Updates the REC lamp and elapsed time, and reports a recording
    /// that failed while running (ffmpeg died unexpectedly).</summary>
    private void UpdateRecordingIndicator()
    {
        var current = recorder;
        if (current is null)
        {
            RecLamp.Fill = lampOffBrush;
            RecTimeText.Text = string.Empty;
            return;
        }

        if (current.State == VideoRecordingState.Recording)
        {
            RecLamp.Fill = recLampOnBrush;
            RecTimeText.Text = current.Elapsed.ToString(@"hh\:mm\:ss");
            return;
        }

        RecLamp.Fill = lampOffBrush;
        RecTimeText.Text = string.Empty;
        if (current.State == VideoRecordingState.Failed && current.FailureMessage is { } message)
        {
            recorder = null;
            current.Dispose();
            UpdateRecordingMenu();
            StatusText.Text = $"Recording failed: {message}";
        }
    }

    // --- menu actions -------------------------------------------------------

    private async void OnInsertFd1Click(object? sender, RoutedEventArgs args) => await PickAndInsertFloppyDiskAsync(0);

    private async void OnInsertFd2Click(object? sender, RoutedEventArgs args) => await PickAndInsertFloppyDiskAsync(1);

    private void OnEjectFd1Click(object? sender, RoutedEventArgs args) => EjectFloppyDisk(0);

    private void OnEjectFd2Click(object? sender, RoutedEventArgs args) => EjectFloppyDisk(1);

    private void OnToggleProtectFd1Click(object? sender, RoutedEventArgs args) => ToggleFloppyProtect(0, Fd1ProtectMenuItem);

    private void OnToggleProtectFd2Click(object? sender, RoutedEventArgs args) => ToggleFloppyProtect(1, Fd2ProtectMenuItem);

    private async void OnCreateBlank2dClick(object? sender, RoutedEventArgs args) =>
        await CreateBlankFloppyDiskAsync(FloppyMediaType.Media2D, "2D");

    private async void OnCreateBlank2ddClick(object? sender, RoutedEventArgs args) =>
        await CreateBlankFloppyDiskAsync(FloppyMediaType.Media2DD, "2DD");

    private async void OnConvertToBootableD88Click(object? sender, RoutedEventArgs args) =>
        await ConvertToBootableD88Async();

    private async Task PickAndInsertFloppyDiskAsync(int drive)
    {
        var path = await PickFile($"Floppy disk image (FD{drive + 1})", FloppyExtensions);
        if (path is not null)
        {
            InsertFloppyDisk(drive, path);
        }
    }

    private void InsertFloppyDisk(int drive, string path, int bank = 0)
    {
        var opened = false;
        runner.Invoke(() =>
        {
            machine.FloppyController.CloseDisk(drive);
            opened = machine.FloppyController.OpenDisk(drive, path, bank);
            if (opened)
            {
                machine.FloppyEnabled = true;
            }
        });

        if (!opened)
        {
            StatusText.Text = $"FD{drive + 1}: failed to open {Path.GetFileName(path)}";
            RefreshFloppyMenus(drive);
            return;
        }

        if (!settings.FloppyInterfaceEnabled)
        {
            settings.FloppyInterfaceEnabled = true;
            settings.Save();
        }

        fdHistories[drive].Add(path);
        fdHistories[drive].Save();
        RefreshFloppyMenus(drive);
        sessionTracker.OnMediaInserted(path);
        RefreshStateMenus();

        var disk = machine.FloppyController.GetDisk(drive);
        var banks = FloppyDiskImage.GetBanks(path);
        var bankLabel = banks.Count > 1 && bank < banks.Count
            ? $" [Bank {bank + 1}: {banks[bank].Name}]"
            : string.Empty;
        StatusText.Text = $"FD{drive + 1} inserted: {Path.GetFileName(path)}{bankLabel} ({disk.MediaType})";
    }

    private void EjectFloppyDisk(int drive)
    {
        runner.Invoke(() => machine.FloppyController.CloseDisk(drive));
        RefreshFloppyMenus(drive);
        StatusText.Text = $"FD{drive + 1} ejected";
    }

    private void ToggleFloppyProtect(int drive, MenuItem item)
    {
        var isProtected = item.IsChecked == true;
        runner.Invoke(() => machine.FloppyController.SetDiskProtected(drive, isProtected));
        StatusText.Text = $"FD{drive + 1} write protect: {(isProtected ? "ON" : "OFF")}";
    }

    private async Task CreateBlankFloppyDiskAsync(FloppyMediaType mediaType, string label)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = $"blank_{label.ToLowerInvariant()}",
            DefaultExtension = "d88",
            FileTypeChoices = [new FilePickerFileType("D88 floppy disk image") { Patterns = ["*.d88"] }],
        });
        var path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        FloppyDiskImage.CreateBlankD88File(path, mediaType);
        StatusText.Text = $"Created blank {label} D88: {Path.GetFileName(path)}";
    }

    private async Task ConvertToBootableD88Async()
    {
        var sourcePath = await PickFile("Select MZT / QDF image to convert", "mzt", "qdf", "q20", "mzf", "m12");
        if (sourcePath is null)
        {
            return;
        }

        BootableD88ConversionResult result;
        try
        {
            var sourceBytes = await File.ReadAllBytesAsync(sourcePath);
            var ext = Path.GetExtension(sourcePath);
            var title = Path.GetFileNameWithoutExtension(sourcePath);
            result = BootableD88Converter.Convert(sourceBytes, ext, title);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Conversion failed: {ex.Message}";
            await ShowInfoDialogAsync("Conversion Failed", $"Could not read or convert the file.\n\n{ex.Message}");
            return;
        }

        if (!result.Success || result.D88Bytes is null)
        {
            StatusText.Text = $"Cannot convert {Path.GetFileName(sourcePath)}: unsupported format or layout";
            await ShowInfoDialogAsync("Cannot Convert to Bootable .D88", result.Message);
            return;
        }

        var saveFile = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(sourcePath),
            DefaultExtension = "d88",
            FileTypeChoices = [new FilePickerFileType("D88 floppy disk image") { Patterns = ["*.d88"] }],
        });
        var outputPath = saveFile?.TryGetLocalPath();
        if (outputPath is null)
        {
            return;
        }

        await File.WriteAllBytesAsync(outputPath, result.D88Bytes);
        StatusText.Text = $"Converted {Path.GetFileName(sourcePath)} -> {Path.GetFileName(outputPath)} " +
                          $"(Load {result.LoadAddress:X4}h, Exec {result.ExecAddress:X4}h, {result.PayloadSize} B)";
    }

    private Task ShowInfoDialogAsync(string title, string message) =>
        ShowInfoDialogAsync(this, title, message);

    internal static async Task ShowInfoDialogAsync(Window owner, string title, string message)
    {
        var okButton = new Button
        {
            Content = "OK",
            MinWidth = 80,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
        };
        var dialog = new Window
        {
            Title = title,
            Width = 560,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    new ScrollViewer
                    {
                        MaxHeight = 480,
                        Content = new TextBlock
                        {
                            Text = message,
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 12.5,
                        },
                    },
                    okButton,
                },
            },
        };
        okButton.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
    }

    private void RefreshFloppyMenus(int drive)
    {
        var protectItem = drive == 0 ? Fd1ProtectMenuItem : Fd2ProtectMenuItem;
        var bankMenu = drive == 0 ? Fd1BankMenu : Fd2BankMenu;
        var recentMenu = drive == 0 ? Fd1RecentMenu : Fd2RecentMenu;

        var disk = machine.FloppyController.GetDisk(drive);
        var insertedPath = disk.FilePath;
        var currentBank = disk.BankIndex;
        protectItem.IsEnabled = disk.Inserted;
        protectItem.IsChecked = disk.Inserted && disk.WriteProtected;

        bankMenu.Items.Clear();
        if (insertedPath is not null)
        {
            var banks = FloppyDiskImage.GetBanks(insertedPath);
            if (banks.Count > 1)
            {
                bankMenu.IsVisible = true;
                foreach (var bank in banks)
                {
                    var label = string.IsNullOrEmpty(bank.Name) ? $"Disk {bank.Index + 1}" : bank.Name;
                    var item = new MenuItem
                    {
                        Icon = MenuGlyphIcon.Create(MenuIcons.Floppy, MenuCategory.Expansion),
                        Header = $"{bank.Index + 1}. {EscapeMenuHeader(label)}",
                        ToggleType = MenuItemToggleType.Radio,
                        IsChecked = bank.Index == currentBank,
                    };
                    var targetBank = bank.Index;
                    item.StaysOpenOnClick = false;
                    item.Click += (_, _) =>
                    {
                        InsertFloppyDisk(drive, insertedPath, targetBank);
                        CloseTopMenus();
                    };
                    bankMenu.Items.Add(item);
                }
            }
            else
            {
                bankMenu.IsVisible = false;
            }
        }
        else
        {
            bankMenu.IsVisible = false;
        }

        recentMenu.Items.Clear();
        var history = fdHistories[drive];
        if (history.Paths.Count == 0)
        {
            recentMenu.Items.Add(new MenuItem { Header = "(No history)", IsEnabled = false });
            return;
        }

        for (var i = 0; i < history.Paths.Count; i++)
        {
            var path = history.Paths[i];
            var isAvailable = File.Exists(path);
            var item = new MenuItem
            {
                Icon = MenuGlyphIcon.Create(MenuIcons.Floppy, MenuCategory.Expansion),
                Header = $"_{(i + 1) % 10}. {EscapeMenuHeader(Path.GetFileName(path))}",
                IsEnabled = isAvailable,
                ToggleType = MenuItemToggleType.Radio,
                StaysOpenOnClick = false,
                IsChecked = isAvailable &&
                    string.Equals(path, insertedPath, StringComparison.OrdinalIgnoreCase),
            };
            ToolTip.SetTip(item, path);
            var targetDrive = drive;
            var targetPath = path;
            item.Click += (_, _) =>
            {
                InsertFloppyDisk(targetDrive, targetPath);
                CloseTopMenus();
            };
            recentMenu.Items.Add(item);
        }
    }

    private async void OnInsertQuickDiskClick(object? sender, RoutedEventArgs args)
    {
        var path = await PickFile("Quick disk image", "qdf", "mzt", "q20");
        if (path is not null)
        {
            InsertQuickDisk(path);
        }
    }

    private void OnEjectQuickDiskClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(machine.QuickDisk.CloseDisk);
        activeLibraryQdKey = null;
        mediaLibraryWindow?.RefreshActiveHighlights();
        RefreshQdDynamicMenus();
        RefreshQdMenuState();
        StatusText.Text = "Quick disk ejected";
    }

    private void OnToggleProtectQdClick(object? sender, RoutedEventArgs args)
    {
        var isProtected = QdProtectMenuItem.IsChecked == true;
        runner.Invoke(() => machine.QuickDisk.SetProtected(isProtected));
        StatusText.Text = $"QD write protect: {(isProtected ? "ON" : "OFF")}";
    }

    private async void OnCreateBlankQdfClick(object? sender, RoutedEventArgs args)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "blank_qd",
            DefaultExtension = "qdf",
            FileTypeChoices = [new FilePickerFileType("QDF quick disk image") { Patterns = ["*.qdf"] }],
        });
        var path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        File.WriteAllBytes(path, Mz1500.Core.Storage.QuickDiskImage.CreateBlankQdfBytes(formatted: true));
        StatusText.Text = $"Created blank QDF: {Path.GetFileName(path)}";
    }

    private void RefreshQdMenuState()
    {
        QdProtectMenuItem.IsEnabled = machine.QuickDisk.IsInserted;
        QdProtectMenuItem.IsChecked = machine.QuickDisk.IsInserted && machine.QuickDisk.IsProtected;
    }

    private void CloseTopMenus()
    {
        MainMenu.Close();
        QdMenu.IsSubMenuOpen = false;
        TapeMenu.IsSubMenuOpen = false;
        OverflowMenuItem.IsSubMenuOpen = false;
    }

    private void OnQdHistoryClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: string path })
        {
            InsertQuickDisk(path);
            CloseTopMenus();
        }
    }

    /// <summary>Inserts the image, records it in the history and refreshes the QD menu.</summary>
    private void InsertQuickDisk(string path) => InsertQuickDisk(path, sendAutoKey: true);

    private void InsertQuickDisk(string path, bool sendAutoKey)
    {
        runner.Invoke(() =>
        {
            machine.QuickDisk.CloseDisk();
            machine.QuickDisk.OpenDisk(path);
            if (sendAutoKey)
            {
                machine.AutoKey.TypeKeys(BuildQdAutoKeySequence());
            }
        });
        qdHistory.Add(path);
        qdHistory.Save();
        var matchedGroupItem = FindMatchingActiveGroupItem(path);
        if (matchedGroupItem is not null)
        {
            activeLibraryQdKey = matchedGroupItem.SessionKey;
        }
        else
        {
            activeLibraryQdKey = path;
            activeLibraryQdGroupId = null;
        }

        mediaLibraryWindow?.RefreshActiveHighlights();
        RefreshQdDynamicMenus();
        RefreshQdMenuState();
        sessionTracker.OnMediaInserted(path);
        RefreshStateMenus();
        StatusText.Text = $"Quick disk inserted: {Path.GetFileName(path)}";
    }

    /// <summary>
    /// Builds the virtual key sequence typed automatically when a quick disk
    /// is inserted: the configured text (converted through <see cref="KeyMap"/>)
    /// followed by the space / enter keys, when enabled in the settings.
    /// </summary>
    internal int[] BuildQdAutoKeySequence()
    {
        if (!settings.QdAutoKeyEnabled)
        {
            return [];
        }

        var keys = new List<int>();
        if (!string.IsNullOrEmpty(settings.QdAutoKeyText))
        {
            foreach (var character in settings.QdAutoKeyText)
            {
                if (KeyMap.CharToVirtualKey(character) is { } code)
                {
                    keys.Add(code);
                }
            }
        }

        if (settings.QdAutoKeySpace)
        {
            keys.Add(0x20);
        }

        if (settings.QdAutoKeyEnter)
        {
            keys.Add(0x0D);
        }

        return [.. keys];
    }

    private void ApplyStoredTheme()
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = settings.ThemeVariant switch
            {
                "Light" => Avalonia.Styling.ThemeVariant.Light,
                "Dark" => Avalonia.Styling.ThemeVariant.Dark,
                _ => Avalonia.Styling.ThemeVariant.Default,
            };
        }
    }

    private void ApplyStoredHardwareSettings()
    {
        var cmosPath = EmulatorSettings.GetCmosRamFilePath();
        byte[]? cmosBytes = null;
        try
        {
            if (settings.CmosRamEnabled && File.Exists(cmosPath))
            {
                cmosBytes = File.ReadAllBytes(cmosPath);
            }
        }
        catch (Exception)
        {
        }

        runner.Invoke(() =>
        {
            machine.OpmEnabled = settings.OpmEnabled;
            machine.SetOpmChipClock(settings.OpmClockReference ? Ym2151.ReferenceClockHz : Ym2151.StandardClockHz);
            machine.FloppyEnabled = settings.FloppyInterfaceEnabled;
            machine.CmosRamEnabled = settings.CmosRamEnabled;
            machine.RamFileEnabled = settings.RamFileEnabled;
            // Migrate legacy all-zero cmos_1r12.bin files as unprogrammed (FFh) so EXT.ROM does not boot-loop.
            if (cmosBytes is not null && Array.Exists(cmosBytes, static b => b != 0))
            {
                machine.CmosRam.LoadBytes(cmosBytes);
            }
        });
    }

    /// <summary>Applies the stored volume / pan / monitor switch and sound style
    /// settings (start-up). The wavetable mode and the reverb are opt-in, so
    /// their defaults (both off) keep the stock machine sound.</summary>
    private void ApplyStoredVolumes()
    {
        runner.Invoke(() =>
        {
            machine.SetMasterVolume(settings.MasterVolume);
            machine.SetDcsgVolume(0, settings.Dcsg1Volume);
            machine.SetDcsgVolume(1, settings.Dcsg2Volume);
            machine.SetDcsgPan(0, (AudioPan)settings.Dcsg1Pan);
            machine.SetDcsgPan(1, (AudioPan)settings.Dcsg2Pan);
            for (var chip = 0; chip < 2; chip++)
            {
                for (var channel = 0; channel < 4; channel++)
                {
                    machine.SetDcsgChannelSwitch(
                        chip, channel, (DcsgChannelSwitch)settings.DcsgSwitches[chip * 4 + channel]);
                }
            }

            machine.SetBeepVolume(settings.BeepVolume);
            machine.SetYm2151Volume(settings.Ym2151Volume);
            machine.SetTapeVolume(settings.TapeVolume);
            machine.DcsgWaveform = settings.DcsgWaveform;
            machine.DcsgWavetableEnabled = settings.DcsgWavetableEnabled;
            machine.SetReverbMix(settings.ReverbWet);
            machine.SetReverbRoomSize(settings.ReverbRoomSize);
            machine.SetReverbDamping(settings.ReverbDamping);
            machine.ReverbEnabled = settings.ReverbEnabled;
        });
    }

    private void UpdateGamepadHostActions()
    {
        var actionMask = gamepadEngine.ReadHostActionMask(isHostWindowActive);
        var transitions = gamepadHostActions.Update(actionMask);

        if (transitions.TogglePauseTriggered)
        {
            TogglePause();
        }
        else
        {
            if (transitions.PauseTriggered && !runner.Paused)
            {
                SetPaused(true);
            }
            else if (transitions.ResumeTriggered && runner.Paused)
            {
                SetPaused(false);
            }
        }

        if (transitions.QuickSaveTriggered)
        {
            QuickSaveState();
        }

        if (transitions.QuickLoadTriggered)
        {
            QuickLoadState();
        }

        if (transitions.RewindPressed)
        {
            HandleRewindKeyDown();
        }
        else if (transitions.RewindReleased)
        {
            HandleRewindKeyUp();
        }

        if (transitions.ForwardPressed)
        {
            HandleForwardKeyDown();
        }
        else if (transitions.ForwardReleased)
        {
            HandleForwardKeyUp();
        }
    }

    private void ApplyGamepadSettings()
    {
        gamepadEngine.UpdateConfiguration(
            settings.GamepadEnabled,
            settings.GamepadDeviceId,
            settings.GamepadDeadzonePercent,
            settings.GamepadRapidFireHz,
            settings.GamepadAllowBackgroundInput,
            settings.GetActiveGamepadProfile());
        gamepadEngine.UpdateAm7jConfiguration(
            settings.Am7jEnabled,
            settings.Am7jPort1Source,
            settings.Am7jPort2Source,
            settings.Am7jRapidFire,
            settings.Am7jLinkLeftStickToDirection,
            settings.Am7jPort1Bindings,
            settings.Am7jPort2Bindings);
        runner.Post(() => machine.Am7j.Enabled = settings.Am7jEnabled);
    }

    /// <summary>Opens (or focuses) the non-modal settings dialog.</summary>
    private void OnSettingsClick(object? sender, RoutedEventArgs args) => OpenSettings();

    private void OpenSettings(int? tabIndex = null)
    {
        if (settingsWindow is { IsVisible: true })
        {
            if (tabIndex.HasValue)
            {
                settingsWindow.SelectTab(tabIndex.Value);
            }

            settingsWindow.Activate();
            return;
        }

        settingsWindow = new SettingsWindow(
            settings,
            runner,
            machine,
            () =>
            {
                StartWithCurrentRoms();
                return Task.CompletedTask;
            },
            gamepadEngine,
            ApplyGamepadSettings);
        if (tabIndex.HasValue)
        {
            settingsWindow.SelectTab(tabIndex.Value);
        }

        settingsWindow.Show(this);
    }

    /// <summary>Opens (or focuses) the non-modal DCSG sound monitor window.</summary>
    private void OnSoundMonitorClick(object? sender, RoutedEventArgs args) => OpenSoundMonitor();

    private void OpenSoundMonitor()
    {
        if (soundMonitorWindow is { IsVisible: true })
        {
            soundMonitorWindow.Activate();
            return;
        }

        soundMonitorWindow = new SoundMonitorWindow(settings, runner, machine);
        soundMonitorWindow.Show(this);
    }

    private void OnOpenDebuggerClick(object? sender, RoutedEventArgs args) => OpenDebugger();

    private void OpenDebugger()
    {
        if (debuggerWindow is { IsVisible: true })
        {
            debuggerWindow.Activate();
            return;
        }

        debuggerWindow = new DebuggerWindow(runner, machine, OpenSoundMonitor);
        debuggerWindow.Show(this);
    }

    private void OnStepFrameClick(object? sender, RoutedEventArgs args) => runner.StepFrame();

    /// <summary>Opens (or focuses) the non-modal MZ-1500 software keyboard window.</summary>
    private void OnOpenSoftwareKeyboardClick(object? sender, RoutedEventArgs args) => OpenSoftwareKeyboard();

    private void OpenSoftwareKeyboard()
    {
        if (softwareKeyboardWindow is { IsVisible: true })
        {
            softwareKeyboardWindow.Activate();
            return;
        }

        softwareKeyboardWindow = new SoftwareKeyboardWindow(runner, machine, settings, hostKeyboard);
        softwareKeyboardWindow.Show(this);
    }

    internal void OpenKeyboardMappingWindow(Window? ownerWindow = null)
    {
        if (keyboardMappingWindow is { IsVisible: true })
        {
            keyboardMappingWindow.Activate();
            return;
        }

        keyboardMappingWindow = new KeyboardMappingWindow(settings, () =>
        {
            runner.Post(() => hostKeyboard.ClearAll(machine.Keyboard));
            RefreshSettingsWindowIfOpen();
        });
        keyboardMappingWindow.Show(ownerWindow ?? this);
    }

    internal void OpenGamepadSettingsWindow(Window? ownerWindow = null)
    {
        if (gamepadSettingsWindow is { IsVisible: true })
        {
            gamepadSettingsWindow.Activate();
            return;
        }

        gamepadSettingsWindow = new GamepadSettingsWindow(settings, gamepadEngine, () =>
        {
            ApplyGamepadSettings();
            RefreshSettingsWindowIfOpen();
        });
        gamepadSettingsWindow.Show(ownerWindow ?? this);
    }

    internal void OpenAm7jSettingsWindow(Window? ownerWindow = null)
    {
        if (am7jSettingsWindow is { IsVisible: true })
        {
            am7jSettingsWindow.Activate();
            return;
        }

        am7jSettingsWindow = new Am7jSettingsWindow(settings, gamepadEngine, () =>
        {
            ApplyGamepadSettings();
            RefreshSettingsWindowIfOpen();
        });
        am7jSettingsWindow.Show(ownerWindow ?? this);
    }

    private void OnOpenMediaLibraryFromQdClick(object? sender, RoutedEventArgs args) =>
        OpenMediaLibraryWindow(LibraryInsertTarget.QuickDisk);

    private void OnOpenMediaLibraryFromTapeClick(object? sender, RoutedEventArgs args) =>
        OpenMediaLibraryWindow(LibraryInsertTarget.Tape);

    private void OnOpenLibraryManagerClick(object? sender, RoutedEventArgs args) =>
        OpenLibraryManagerWindow();

    internal void OpenMediaLibraryWindow(LibraryInsertTarget defaultTarget = LibraryInsertTarget.QuickDisk)
    {
        if (mediaLibraryWindow is { IsVisible: true })
        {
            mediaLibraryWindow.SetTargetMode(defaultTarget);
            mediaLibraryWindow.Activate();
            return;
        }

        mediaLibraryWindow = new MediaLibraryWindow(
            mediaLibrary,
            defaultTarget,
            (group, item, target) => InsertFromLibrary(group, item, target),
            () => OpenLibraryManagerWindow(),
            () => (activeLibraryQdKey, activeLibraryTapeKey));
        mediaLibraryWindow.Show(this);
    }

    internal void OpenLibraryManagerWindow()
    {
        if (libraryManagerWindow is { IsVisible: true })
        {
            libraryManagerWindow.Activate();
            return;
        }

        libraryManagerWindow = new LibraryManagerWindow(
            mediaLibrary,
            dir =>
            {
                settings.LibraryDirectory = dir;
                settings.Save();
                mediaLibrary.SetLibraryDirectory(dir, rescan: true);
            },
            () => OpenMediaLibraryWindow());
        libraryManagerWindow.Show(this);
    }

    private void InsertFromLibrary(MediaLibraryGroup group, MediaLibraryItem item, LibraryInsertTarget targetMode)
    {
        var resolvedTarget = item.Kind switch
        {
            LibraryMediaKind.QuickDisk => LibraryInsertTarget.QuickDisk,
            LibraryMediaKind.Tape => LibraryInsertTarget.Tape,
            LibraryMediaKind.MztDual => targetMode == LibraryInsertTarget.Tape
                ? LibraryInsertTarget.Tape
                : LibraryInsertTarget.QuickDisk,
            _ => LibraryInsertTarget.QuickDisk,
        };

        try
        {
            var bytes = mediaLibrary.LoadItemBytes(item, resolvedTarget, out var writeBackPath);
            if (resolvedTarget == LibraryInsertTarget.QuickDisk)
            {
                var isTapeImage = item.Extension is ".mzt" or ".q20";
                runner.Invoke(() =>
                {
                    machine.QuickDisk.CloseDisk();
                    machine.QuickDisk.OpenDisk(bytes, isTapeImage, writeBackPath);
                    machine.AutoKey.TypeKeys(BuildQdAutoKeySequence());
                });
                activeLibraryQdKey = item.SessionKey;
                if (!item.IsFromArchive)
                {
                    qdHistory.Add(item.FilePath);
                    qdHistory.Save();
                }

                RefreshQdMenuState();
                sessionTracker.OnMediaInserted(item.SessionKey);
                RefreshStateMenus();
                StatusText.Text = $"Quick disk inserted: {group.Title} [{item.DisplayLabel}]";
            }
            else
            {
                var autoKey = settings.TapeAutoKeyEnabled;
                runner.Invoke(() =>
                {
                    machine.DataRecorder.OpenTape(bytes, writeBackPath);
                    if (autoKey && IsMonitorRomExecuting(machine))
                    {
                        if (KeyMap.CharToVirtualKey('C') is { } keyC)
                        {
                            var delayFrames = machine.FrameCount < 260 ? (int)(260 - machine.FrameCount) : 0;
                            Action? rewindAtMenu = delayFrames > 0 ? machine.DataRecorder.Rewind : null;
                            machine.AutoKey.TypeKeys([keyC], delayFrames: delayFrames, pressFrames: 8, onSequenceStart: rewindAtMenu);
                        }
                    }
                });
                activeLibraryTapeKey = item.SessionKey;
                if (!item.IsFromArchive)
                {
                    tapeHistory.Add(item.FilePath);
                    tapeHistory.Save();
                }

                RebuildTapeHistoryMenu();
                sessionTracker.OnMediaInserted(item.SessionKey);
                RefreshStateMenus();
                StatusText.Text = $"Tape inserted: {group.Title} [{item.DisplayLabel}]";
            }

            activeLibraryQdGroupId = group.Items.Count > 1 ? group.Id : null;
            var libraryWindowToClose = mediaLibraryWindow;
            mediaLibraryWindow = null;
            libraryWindowToClose?.Close();

            RefreshQdDynamicMenus();
            mediaLibrary.RecordPlayed(group.Id, item.Id);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"ライブラリ読込エラー: {ex.Message}";
        }
    }

    /// <summary>
    /// Picks the first command line argument naming an existing quick disk /
    /// tape image (.qdf / .mzt / .q20); any other argument is ignored.
    /// </summary>
    internal static string? FindMediaPathArgument(IEnumerable<string> args) =>
        args.FirstOrDefault(arg =>
            !arg.StartsWith('-') && File.Exists(arg) && IsMediaImagePath(arg));

    private static bool IsFloppyImagePath(string path)
    {
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return FloppyExtensions.Contains(ext);
    }

    private static bool IsTapeImagePath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mzf" or ".m12";

    private static bool IsMediaImagePath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".qdf" or ".mzt" or ".q20" || IsTapeImagePath(path) || IsFloppyImagePath(path);

    private void OnWindowDrop(object? sender, DragEventArgs args)
    {
        var localPath = args.DataTransfer.TryGetFiles()
            ?.Select(item => item.TryGetLocalPath())
            .FirstOrDefault(path => path is not null && IsMediaImagePath(path!));
        if (localPath is not { } mediaPath)
        {
            return;
        }

        var ext = Path.GetExtension(mediaPath).ToLowerInvariant();
        if (IsFloppyImagePath(mediaPath))
        {
            InsertFloppyDisk(0, mediaPath);
        }
        else if (IsTapeImagePath(mediaPath) || (ext == ".mzt" && (settings.MztDropToTape ^ args.KeyModifiers.HasFlag(KeyModifiers.Shift))))
        {
            InsertTapeFile(mediaPath);
        }
        else
        {
            InsertQuickDisk(mediaPath);
        }

        args.Handled = true;
    }

    /// <summary>
    /// Inserts the image and resets the machine: the IPL detects the inserted
    /// disk right after boot and starts loading without any key input. Used by
    /// the start-up argument only — drag &amp; drop inserts without resetting so
    /// that a PCG / program already loaded from another disk stays resident.
    /// </summary>
    private void BootMedia(string path)
    {
        if (!File.Exists(path))
        {
            StatusText.Text = $"File not found: {path}";
            return;
        }

        if (IsFloppyImagePath(path))
        {
            InsertFloppyDisk(0, path);
            if (runner.Paused)
            {
                SetPaused(false);
            }

            ResetMachine();
            sessionTracker.OnMediaBooted(path);
            RefreshStateMenus();
            StatusText.Text = $"FD1 inserted: {Path.GetFileName(path)} (auto boot)";
            return;
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (IsTapeImagePath(path) || (ext == ".mzt" && settings.MztDropToTape))
        {
            if (runner.Paused)
            {
                SetPaused(false);
            }

            ResetMachine();
            InsertTapeFile(path, sendAutoKey: settings.TapeAutoKeyEnabled);
            sessionTracker.OnMediaBooted(path);
            RefreshStateMenus();
            StatusText.Text = $"Tape inserted: {Path.GetFileName(path)} (CMT)";
            return;
        }

        InsertQuickDisk(path, sendAutoKey: false);
        if (runner.Paused)
        {
            SetPaused(false);
        }

        ResetMachine();
        sessionTracker.OnMediaBooted(path);
        RefreshStateMenus();
        StatusText.Text = $"Quick disk inserted: {Path.GetFileName(path)} (auto boot)";
    }

    private void RefreshQdDynamicMenus()
    {
        RebuildQdGroupMenu();
        RebuildQdHistoryMenu();
    }

    private MediaLibraryItem? FindMatchingActiveGroupItem(string path)
    {
        if (string.IsNullOrEmpty(activeLibraryQdGroupId))
        {
            return null;
        }

        var group = mediaLibrary.FindGroup(activeLibraryQdGroupId);
        return group?.Items.FirstOrDefault(item =>
            !item.IsFromArchive &&
            string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    private static LibraryInsertTarget ResolveQdMenuTarget(MediaLibraryItem item) =>
        item.PreferredTarget == LibraryInsertTarget.Auto
            ? LibraryInsertTarget.QuickDisk
            : item.PreferredTarget;

    private void RebuildQdGroupMenu()
    {
        foreach (var item in qdGroupMenuItems)
        {
            QdMenu.Items.Remove(item);
        }
        qdGroupMenuItems.Clear();

        if (string.IsNullOrEmpty(activeLibraryQdGroupId))
        {
            return;
        }

        var group = mediaLibrary.FindGroup(activeLibraryQdGroupId);
        if (group is null || group.Items.Count <= 1)
        {
            activeLibraryQdGroupId = null;
            return;
        }

        AddQdGroupItem(new Separator());
        AddQdGroupItem(new MenuItem
        {
            Icon = MenuGlyphIcon.Create(MenuIcons.Library, MenuCategory.Emulator),
            Header = $"グループ: {EscapeMenuHeader(group.Title)}",
            IsEnabled = false,
        });

        for (var i = 0; i < group.Items.Count; i++)
        {
            var groupItem = group.Items[i];
            var target = ResolveQdMenuTarget(groupItem);
            var isTapeTarget = groupItem.Kind == LibraryMediaKind.Tape ||
                (groupItem.Kind == LibraryMediaKind.MztDual && target == LibraryInsertTarget.Tape);
            var targetSuffix = isTapeTarget ? " [Tape]" : string.Empty;
            var isAvailable = !groupItem.IsMissingCached;
            var activeKey = isTapeTarget ? activeLibraryTapeKey : activeLibraryQdKey;

            var menuItem = new MenuItem
            {
                Icon = MenuGlyphIcon.Create(isTapeTarget ? MenuIcons.Tape : MenuIcons.QuickDisk, MenuCategory.Standard),
                Header = $"{i + 1}. {EscapeMenuHeader(groupItem.DisplayLabel)}{targetSuffix}",
                IsEnabled = isAvailable,
                ToggleType = MenuItemToggleType.Radio,
                StaysOpenOnClick = false,
                IsChecked = isAvailable &&
                    string.Equals(groupItem.SessionKey, activeKey, StringComparison.OrdinalIgnoreCase),
            };
            ToolTip.SetTip(menuItem, $"{group.Title} [{groupItem.DisplayLabel}] ({groupItem.FileName})");
            var selectedGroup = group;
            var selectedItem = groupItem;
            menuItem.Click += (_, _) =>
            {
                InsertFromLibrary(selectedGroup, selectedItem, target);
                CloseTopMenus();
            };
            AddQdGroupItem(menuItem);
        }
    }

    private void AddQdGroupItem(Control item)
    {
        QdMenu.Items.Add(item);
        qdGroupMenuItems.Add(item);
    }

    /// <summary>
    /// Rebuilds the recent file items below Insert/Eject: one entry per history
    /// path (access keys 1-9, 0 for the tenth) with a radio check mark on the
    /// currently inserted image. Entries whose file no longer exists stay
    /// visible but are disabled.
    /// </summary>
    private void RebuildQdHistoryMenu()
    {
        foreach (var item in qdHistoryMenuItems)
        {
            QdMenu.Items.Remove(item);
        }
        qdHistoryMenuItems.Clear();

        if (qdHistory.Paths.Count == 0)
        {
            AddQdHistoryItem(new MenuItem { Header = "(No history)", IsEnabled = false });
            return;
        }

        AddQdHistoryItem(new Separator());

        var insertedPath = machine.QuickDisk.FilePath;
        for (var i = 0; i < qdHistory.Paths.Count; i++)
        {
            var path = qdHistory.Paths[i];
            var isAvailable = File.Exists(path);
            var item = new MenuItem
            {
                Icon = MenuGlyphIcon.Create(MenuIcons.QuickDisk, MenuCategory.Standard),
                Header = $"_{(i + 1) % 10}. {EscapeMenuHeader(Path.GetFileName(path))}",
                IsEnabled = isAvailable,
                ToggleType = MenuItemToggleType.Radio,
                StaysOpenOnClick = false,
                IsChecked = isAvailable &&
                    string.Equals(path, insertedPath, StringComparison.OrdinalIgnoreCase),
                Tag = path,
            };
            ToolTip.SetTip(item, path);
            item.Click += OnQdHistoryClick;
            AddQdHistoryItem(item);
        }
    }

    private void AddQdHistoryItem(Control item)
    {
        QdMenu.Items.Add(item);
        qdHistoryMenuItems.Add(item);
    }

    private void RebuildTapeHistoryMenu()
    {
        foreach (var item in tapeHistoryMenuItems)
        {
            TapeMenu.Items.Remove(item);
        }
        tapeHistoryMenuItems.Clear();

        AddTapeHistoryItem(new Separator());

        if (tapeHistory.Paths.Count == 0)
        {
            AddTapeHistoryItem(new MenuItem { Header = "(No history)", IsEnabled = false });
            return;
        }

        var insertedPath = machine.DataRecorder.FilePath;
        for (var i = 0; i < tapeHistory.Paths.Count; i++)
        {
            var path = tapeHistory.Paths[i];
            var isAvailable = File.Exists(path);
            var item = new MenuItem
            {
                Icon = MenuGlyphIcon.Create(MenuIcons.Tape, MenuCategory.Standard),
                Header = $"_{(i + 1) % 10}. {EscapeMenuHeader(Path.GetFileName(path))}",
                IsEnabled = isAvailable,
                ToggleType = MenuItemToggleType.Radio,
                StaysOpenOnClick = false,
                IsChecked = isAvailable &&
                    machine.DataRecorder.IsPlaying &&
                    string.Equals(path, insertedPath, StringComparison.OrdinalIgnoreCase),
                Tag = path,
            };
            ToolTip.SetTip(item, path);
            item.Click += OnTapeHistoryClick;
            AddTapeHistoryItem(item);
        }
    }

    private void AddTapeHistoryItem(Control item)
    {
        TapeMenu.Items.Add(item);
        tapeHistoryMenuItems.Add(item);
    }

    private void OnTapeHistoryClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: string path })
        {
            InsertTapeFile(path);
            CloseTopMenus();
        }
    }

    /// <summary>Doubles underscores so file names do not introduce access keys.</summary>
    private static string EscapeMenuHeader(string text) => text.Replace("_", "__");

    private async void OnInsertTapeClick(object? sender, RoutedEventArgs args)
    {
        var path = await PickFile("Tape image", "mzt", "mzf", "m12");
        if (path is not null)
        {
            InsertTapeFile(path);
        }
    }

    private void InsertTapeFile(string path, bool? sendAutoKey = null)
    {
        var autoKey = sendAutoKey ?? settings.TapeAutoKeyEnabled;
        runner.Invoke(() =>
        {
            machine.DataRecorder.OpenTape(path);
            if (autoKey && IsMonitorRomExecuting(machine))
            {
                if (KeyMap.CharToVirtualKey('C') is { } keyC)
                {
                    var delayFrames = machine.FrameCount < 260 ? (int)(260 - machine.FrameCount) : 0;
                    Action? rewindAtMenu = delayFrames > 0 ? machine.DataRecorder.Rewind : null;
                    machine.AutoKey.TypeKeys([keyC], delayFrames: delayFrames, pressFrames: 8, onSequenceStart: rewindAtMenu);
                }
            }
        });
        tapeHistory.Add(path);
        tapeHistory.Save();
        sessionTracker.OnMediaInserted(path);
        activeLibraryTapeKey = path;
        mediaLibraryWindow?.RefreshActiveHighlights();
        RebuildTapeHistoryMenu();
        RefreshStateMenus();
        StatusText.Text = $"Tape inserted: {Path.GetFileName(path)}";
    }

    /// <summary>
    /// True while the CPU is executing inside either IPL ROM (0000h-0FFFh) or
    /// EXT ROM (E800h-FFFFh) — e.g. waiting on the boot menu regardless of which
    /// monitor ROM handles GETKY polling.
    /// </summary>
    internal static bool IsMonitorRomExecuting(Mz1500Machine machine)
    {
        var pc = (ushort)machine.Cpu.Registers.PC;
        var banks = machine.Memory.Banks;
        return (pc < 0x1000 && (banks & Mz1500.Core.Memory.MemoryBankFlags.MonitorLow) != 0)
            || (pc >= 0xE800 && (banks & Mz1500.Core.Memory.MemoryBankFlags.MonitorHigh) != 0);
    }

    private void OnEjectTapeClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(machine.DataRecorder.CloseTape);
        activeLibraryTapeKey = null;
        mediaLibraryWindow?.RefreshActiveHighlights();
        RebuildTapeHistoryMenu();
        StatusText.Text = "Tape ejected";
    }

    private void OnRewindTapeClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(machine.DataRecorder.Rewind);
        StatusText.Text = "Tape rewound to beginning";
    }

    private void OnToggleTapeMotorClick(object? sender, RoutedEventArgs args)
    {
        var next = false;
        runner.Invoke(() =>
        {
            next = !machine.DataRecorder.IsRemote;
            machine.DataRecorder.SetRemote(next);
        });
        StatusText.Text = $"Tape motor: {(next ? "ON" : "OFF")}";
    }

    private async void OnSaveRecordedTapeClick(object? sender, RoutedEventArgs args)
    {
        byte[] bytes = [];
        runner.Invoke(() => bytes = machine.DataRecorder.GetRecordedMztBytes());
        if (bytes.Length == 0)
        {
            StatusText.Text = "No recorded tape data to save";
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "recorded_tape",
            DefaultExtension = "mzt",
            FileTypeChoices = [new FilePickerFileType("MZT tape image") { Patterns = ["*.mzt"] }],
        });
        var path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        File.WriteAllBytes(path, bytes);
        StatusText.Text = $"Saved recorded tape ({bytes.Length} B): {Path.GetFileName(path)}";
    }

    private void OnClearRecordedTapeClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(machine.DataRecorder.ClearRecording);
        StatusText.Text = "Cleared recorded tape data";
    }

    private void UpdateTapeAndQdMenuStatus()
    {
        var rec = machine.DataRecorder;
        var hasRec = rec.HasRecordedData;
        TapeSaveMenuItem.IsEnabled = hasRec;
        TapeClearRecMenuItem.IsEnabled = hasRec;
        var playText = rec.IsPlaying && rec.TapeLength > 0
            ? $"{(int)(100.0 * rec.TapePosition / rec.TapeLength)}% ({rec.TapePosition}/{rec.TapeLength})"
            : "(Empty)";
        TapeStatusMenuItem.Header = $"Playback: {playText} | Rec: {rec.RecordedFileCount} file(s) ({rec.RecordedBytesCount} B)";
    }

    private void UpdateMediaIndicators()
    {
        var tapeInserted = machine.DataRecorder.IsPlaying;
        var tapePath = machine.DataRecorder.FilePath ?? activeLibraryTapeKey;
        ApplyMediaIndicator(
            TapeStatusPanel, TapeInsertedIcon, TapeStatusLabel,
            "Tape", tapeInserted, tapePath, ref lastTapeStatusTip);

        var qdInserted = machine.QuickDisk.IsInserted;
        var qdPath = machine.QuickDisk.FilePath ?? activeLibraryQdKey;
        ApplyMediaIndicator(
            QdStatusPanel, QdInsertedIcon, QdStatusLabel,
            "QD", qdInserted, qdPath, ref lastQdStatusTip);

        var fd1 = machine.FloppyController.GetDisk(0);
        ApplyMediaIndicator(
            Fd1StatusPanel, Fd1InsertedIcon, Fd1StatusLabel,
            "FD1", fd1.Inserted, fd1.FilePath, ref lastFd1StatusTip);

        var fd2 = machine.FloppyController.GetDisk(1);
        ApplyMediaIndicator(
            Fd2StatusPanel, Fd2InsertedIcon, Fd2StatusLabel,
            "FD2", fd2.Inserted, fd2.FilePath, ref lastFd2StatusTip);
    }

    private static void ApplyMediaIndicator(
        StackPanel panel,
        Control icon,
        TextBlock label,
        string driveName,
        bool inserted,
        string? mediaPath,
        ref string? lastTip)
    {
        string tip;
        if (inserted)
        {
            var fileName = !string.IsNullOrWhiteSpace(mediaPath)
                ? Path.GetFileName(mediaPath)
                : "(Loaded)";
            if (string.IsNullOrEmpty(fileName))
            {
                fileName = mediaPath!;
            }

            tip = !string.IsNullOrWhiteSpace(mediaPath) && !string.Equals(fileName, mediaPath, StringComparison.Ordinal)
                ? $"{driveName}: {fileName}\n{mediaPath}"
                : $"{driveName}: {fileName}";
        }
        else
        {
            tip = $"{driveName}: (Empty)";
        }

        if (string.Equals(lastTip, tip, StringComparison.Ordinal))
        {
            return;
        }

        lastTip = tip;
        icon.IsVisible = inserted;
        label.Opacity = inserted ? 1.0 : 0.6;
        ToolTip.SetTip(panel, tip);
    }

    private async Task<string?> PickFile(string title, params string[] extensions)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(title) { Patterns = extensions.Select(e => "*." + e).ToList() },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private void OnResetClick(object? sender, RoutedEventArgs args)
    {
        ResetMachine();
    }

    private void ResetMachine()
    {
        ReleaseRewindHoldKeys();
        isRewindSessionActive = false;
        audio?.Stop();
        runner.Invoke(() =>
        {
            machine.DataRecorder.CloseTape();
            machine.Reset();
            runner.ResetAudioLead();
            runner.Rewind.ResetToCurrent(machine);
        });
        activeLibraryTapeKey = null;
        mediaLibraryWindow?.RefreshActiveHighlights();
        RebuildTapeHistoryMenu();
        if (!runner.Paused)
        {
            audio?.Start();
        }
        sessionTracker.OnMachineReset(machine);
        RefreshStateMenus();
        StatusText.Text = "Reset";
    }

    private void OnExitClick(object? sender, RoutedEventArgs args)
    {
        ExitApplication();
    }

    private void ExitApplication()
    {
        Close();
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        displayTimer.Stop();
        softwareKeyboardWindow?.Close();
        mediaLibraryWindow?.Close();
        libraryManagerWindow?.Close();
        StopRecordingBeforeExit();
        runner.Dispose();
        if (settings.CmosRamEnabled)
        {
            try
            {
                var cmosPath = EmulatorSettings.GetCmosRamFilePath();
                var dir = Path.GetDirectoryName(cmosPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllBytes(cmosPath, machine.CmosRam.Memory);
            }
            catch (Exception)
            {
            }
        }
        machine.QuickDisk.CloseDisk();
        for (var drive = 0; drive < 2; drive++)
        {
            machine.FloppyController.CloseDisk(drive);
        }

        audio?.Dispose();
    }

    /// <summary>Finalizes a running recording synchronously (the window is closing).</summary>
    private void StopRecordingBeforeExit()
    {
        var current = recorder;
        recorder = null;
        if (current is null)
        {
            return;
        }

        try
        {
            runner.Invoke(() => machine.Sound.SetRecordingTap(null));
        }
        catch
        {
            // the emulation thread may already be gone
        }

        try
        {
            current.StopAsync().Wait(TimeSpan.FromSeconds(20));
        }
        catch
        {
            // keep closing the window even if ffmpeg does not finish in time
        }

        current.Dispose();
    }

    private async void OnAboutClick(object? sender, RoutedEventArgs args)
    {
        var isBeta = AppVersion.Current.Contains("beta", StringComparison.OrdinalIgnoreCase);
        var stageNote = isBeta ? " (ベータ版)" : string.Empty;
        var message =
            $"{AppVersion.ProductName} {AppVersion.Display}{stageNote}\n\n" +
            "Sharp MZ-1500 エミュレータ (.NET 9 / Avalonia)\n" +
            "ライセンス: GNU General Public License v2 or later\n" +
            "リポジトリ: https://github.com/hiromsa/mz1500-open-emulator";
        await ShowInfoDialogAsync("バージョン情報", message);
    }
}
