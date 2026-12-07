using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Mz1500.Core.Capture;
using Mz1500.Core.Input;
using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Gui;

/// <summary>
/// Settings dialog: Tabbed layout organizing System, Sound, Media, Input and Capture settings.
/// Audio and hardware settings apply to the running machine immediately, and all settings
/// are persisted to settings.json at once.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly EmulatorSettings settings;
    private readonly EmulatorRunner runner;
    private readonly Mz1500Machine machine;
    private readonly Func<Task>? onRomDirectoryChanged;
    private readonly GamepadInputEngine gamepadEngine;
    private readonly Action? onGamepadSettingsChanged;
    private readonly Dictionary<GamepadControl, GamepadBindingRowUi> gamepadRows = new();
    private readonly List<GamepadDeviceChoice> gamepadDeviceChoices = [];
    private readonly DispatcherTimer gamepadPreviewTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private GamepadControl? capturingControl;
    private Key suppressNextKeyUp = Key.None;
    private bool controlsInitialized;
    private bool loading;

    private static readonly IBrush LiveConnectedBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly IBrush LiveDisconnectedBrush = new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77));
    private static readonly IBrush LiveRowHighlightBrush = new SolidColorBrush(Color.FromArgb(0x28, 0x4C, 0xAF, 0x50));

    // parameterless constructor required by the XAML runtime loader (AVLN3001)
    public SettingsWindow()
        : this(new EmulatorSettings(), new EmulatorRunner(new Mz1500Machine()), new Mz1500Machine(), null)
    {
    }

    public SettingsWindow(
        EmulatorSettings settings,
        EmulatorRunner runner,
        Mz1500Machine machine,
        Func<Task>? onRomDirectoryChanged = null,
        GamepadInputEngine? gamepadEngine = null,
        Action? onGamepadSettingsChanged = null)
    {
        loading = true;
        InitializeComponent();
        this.settings = settings;
        this.runner = runner;
        this.machine = machine;
        this.onRomDirectoryChanged = onRomDirectoryChanged;
        this.gamepadEngine = gamepadEngine ?? new GamepadInputEngine();
        this.onGamepadSettingsChanged = onGamepadSettingsChanged;
        controlsInitialized = true;

        BuildGamepadBindingRows();
        gamepadPreviewTimer.Tick += (_, _) => UpdateGamepadLiveMonitor();
        Opened += (_, _) => UpdateGamepadPreviewTimerState();
        Closed += (_, _) =>
        {
            StopKeyCapture();
            gamepadPreviewTimer.Stop();
        };

        LoadFromSettings();
        UpdateGamepadPreviewTimerState();

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel);
    }

    /// <summary>Switches the visible tab (0=System, 1=Sound, 2=Media, 3=Input, 4=Capture, 5=State).</summary>
    public void SelectTab(int tabIndex)
    {
        LoadFromSettings();
        SettingsTabControl.SelectedIndex = Math.Clamp(tabIndex, 0, 5);
        UpdateGamepadPreviewTimerState();
    }

    /// <summary>Refreshes all UI controls from the current <see cref="EmulatorSettings"/>.</summary>
    public void LoadFromSettings()
    {
        loading = true;

        // Restore tab position
        SettingsTabControl.SelectedIndex = Math.Clamp(settings.SettingsSelectedTab, 0, 5);

        // System
        RomPathTextBox.Text = settings.RomDirectory ?? string.Empty;
        FontRomPathTextBox.Text = settings.FontRomDirectory ?? string.Empty;
        UpdateRomStatusDisplays();
        OpmEnabledCheckBox.IsChecked = settings.OpmEnabled;
        OpmClockReferenceRadio.IsChecked = settings.OpmClockReference;
        OpmClockStandardRadio.IsChecked = !settings.OpmClockReference;
        FloppyEnabledCheckBox.IsChecked = settings.FloppyInterfaceEnabled;
        CmosRamEnabledCheckBox.IsChecked = settings.CmosRamEnabled;
        RamFileEnabledCheckBox.IsChecked = settings.RamFileEnabled;
        ThemeComboBox.SelectedIndex = settings.ThemeVariant switch
        {
            "Light" => 1,
            "Default" => 2,
            _ => 0, // Dark
        };

        // Sound - Volume & Pan
        MasterSlider.Value = settings.MasterVolume * 100;
        Dcsg1Slider.Value = settings.Dcsg1Volume * 100;
        Dcsg2Slider.Value = settings.Dcsg2Volume * 100;
        Dcsg1PanSlider.Value = settings.Dcsg1Pan - 2;
        Dcsg2PanSlider.Value = settings.Dcsg2Pan - 2;
        BeepSlider.Value = settings.BeepVolume * 100;
        Ym2151Slider.Value = settings.Ym2151Volume * 100;

        // Sound - Style & Reverb
        DcsgWavetableCheckBox.IsChecked = settings.DcsgWavetableEnabled;
        DcsgWaveformComboBox.SelectedIndex = (int)settings.DcsgWaveform;
        ReverbEnabledCheckBox.IsChecked = settings.ReverbEnabled;
        ReverbWetSlider.Value = settings.ReverbWet * 100;
        ReverbRoomSlider.Value = settings.ReverbRoomSize * 100;
        ReverbDampingSlider.Value = settings.ReverbDamping * 100;

        // Media - QD
        QdAutoKeyEnabledCheckBox.IsChecked = settings.QdAutoKeyEnabled;
        QdAutoKeyTextBox.Text = settings.QdAutoKeyText;
        QdAutoKeySpaceCheckBox.IsChecked = settings.QdAutoKeySpace;
        QdAutoKeyEnterCheckBox.IsChecked = settings.QdAutoKeyEnter;
        QdFastLoadCheckBox.IsChecked = settings.QdFastLoad;

        // Media - Tape
        TapeAutoKeyCheckBox.IsChecked = settings.TapeAutoKeyEnabled;
        TapeFastLoadCheckBox.IsChecked = settings.TapeFastLoad;
        MztDropToTapeCheckBox.IsChecked = settings.MztDropToTape;

        // Input - Special Key overrides summary
        UpdateKeyboardOverridesSummary();

        // Input - Gamepad to Keyboard
        settings.EnsureGamepadProfilesPopulated();
        GamepadEnabledCheckBox.IsChecked = settings.GamepadEnabled;
        GamepadAllowBackgroundCheckBox.IsChecked = settings.GamepadAllowBackgroundInput;
        GamepadDeadzoneSlider.Value = Math.Clamp(settings.GamepadDeadzonePercent, 10, 70);
        GamepadRapidFireSlider.Value = Math.Clamp(settings.GamepadRapidFireHz, 5, 30);
        RefreshGamepadDeviceComboBox();
        RefreshGamepadProfileComboBox();
        LoadActiveGamepadProfileToRows();
        UpdateGamepadLabelsAndStates();

        // Input - AM7J Joystick Adapter
        Am7jEnabledCheckBox.IsChecked = settings.Am7jEnabled;
        Am7jRapidFireCheckBox.IsChecked = settings.Am7jRapidFire;
        RefreshAm7jSourceComboBoxes();
        UpdateAm7jControls();

        // Capture - Hybrid MP4
        RecordingBackendComboBox.SelectedIndex = settings.RecordingBackend == VideoRecordingBackend.Ffmpeg ? 1 : 0;
        FfmpegPathTextBox.Text = settings.FfmpegPath;
        FfmpegFpsComboBox.SelectedIndex = settings.FfmpegFramerate == 30 ? 1 : 0;
        FfmpegScaleComboBox.SelectedIndex = Math.Clamp(settings.FfmpegScalePercent / 50 - 2, 0, 6);
        FfmpegRecordCrtCheckBox.IsChecked = settings.FfmpegRecordCrtFilter;
        UpdateCaptureControls();

        // State & Rewind
        RewindEnabledCheckBox.IsChecked = settings.RewindEnabled;
        RewindIntervalComboBox.SelectedIndex = settings.RewindIntervalFrames switch
        {
            1 => 0,
            3 => 1,
            10 => 3,
            15 => 4,
            _ => 2,
        };
        RewindDurationComboBox.SelectedIndex = settings.RewindMaxSeconds switch
        {
            15 => 0,
            30 => 1,
            120 => 3,
            _ => 2,
        };
        RewindResumeOnReleaseRadio.IsChecked = settings.RewindAutoResumeOnRelease;
        RewindStayPausedRadio.IsChecked = !settings.RewindAutoResumeOnRelease;
        UpdateRewindControls();

        UpdateVolumeLabels();
        UpdateDcsgStyleControls();
        UpdateReverbLabels();
        UpdateQdAutoKeyControlsEnabled();

        loading = false;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (capturingControl is { } targetControl)
        {
            args.Handled = true;
            suppressNextKeyUp = args.Key;
            if (args.Key == Key.Escape)
            {
                StopKeyCapture();
                return;
            }

            var resolvedVk = KeyMap.ToVirtualKey(args.Key, args.KeySymbol)
                ?? PhysicalKeyToVirtualKey(args.PhysicalKey);
            if (resolvedVk is null && args.KeySymbol == " ")
            {
                resolvedVk = 0x20;
            }
            if (resolvedVk is { } vk && MzKeyCatalog.IsSupportedVirtualKey(vk))
            {
                ApplyCapturedKey(targetControl, vk);
                StopKeyCapture();
                GamepadLiveStatusText.Text =
                    $"{GamepadControlCatalog.GetDisplayName(targetControl)} に「{MzKeyCatalog.GetDisplayName(vk)}」を割り当てました";
            }
            else
            {
                GamepadLiveStatusText.Text = "このキーは MZ-1500 に存在しません（Esc でキャンセル）";
            }

            return;
        }

        if (args.Key == Key.Escape)
        {
            Close();
            args.Handled = true;
        }
    }

    private static int? PhysicalKeyToVirtualKey(PhysicalKey physicalKey) => physicalKey switch
    {
        PhysicalKey.Space => 0x20,
        PhysicalKey.Enter => 0x0D,
        PhysicalKey.Backspace => 0x08,
        PhysicalKey.Tab => 0x09,
        PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight => 0x10,
        PhysicalKey.ControlLeft or PhysicalKey.ControlRight => 0x11,
        PhysicalKey.ArrowUp => 0x26,
        PhysicalKey.ArrowDown => 0x28,
        PhysicalKey.ArrowLeft => 0x25,
        PhysicalKey.ArrowRight => 0x27,
        PhysicalKey.Insert => 0x2D,
        PhysicalKey.Delete => 0x2E,
        PhysicalKey.PageUp => 0x21,
        PhysicalKey.PageDown => 0x22,
        PhysicalKey.F1 => 0x70,
        PhysicalKey.F2 => 0x71,
        PhysicalKey.F3 => 0x72,
        PhysicalKey.F4 => 0x73,
        PhysicalKey.F5 => 0x74,
        PhysicalKey.F9 => 0x78,
        >= PhysicalKey.A and <= PhysicalKey.Z => 'A' + ((int)physicalKey - (int)PhysicalKey.A),
        >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9 => '0' + ((int)physicalKey - (int)PhysicalKey.Digit0),
        _ => null,
    };

    private void OnWindowKeyUp(object? sender, KeyEventArgs args)
    {
        if (capturingControl is not null)
        {
            args.Handled = true;
            return;
        }

        if (suppressNextKeyUp != Key.None && args.Key == suppressNextKeyUp)
        {
            suppressNextKeyUp = Key.None;
            args.Handled = true;
        }
    }

    private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (args.Source != SettingsTabControl)
        {
            return;
        }

        UpdateGamepadPreviewTimerState();
        if (loading)
        {
            return;
        }

        settings.SettingsSelectedTab = SettingsTabControl.SelectedIndex;
        settings.Save();
    }

    // --- System tab handlers -------------------------------------------------

    private async void OnBrowseRomClick(object? sender, RoutedEventArgs args)
    {
        var romDirectory = await PickFolderAsync("モニタ ROM フォルダを選択 (IPL.ROM / EXT.ROM)");
        if (romDirectory is not null)
        {
            await ApplyRomSettingAsync(romDirectory, v => settings.RomDirectory = v, RomPathTextBox);
        }
    }

    private async void OnClearRomClick(object? sender, RoutedEventArgs args) =>
        await ApplyRomSettingAsync(null, v => settings.RomDirectory = v, RomPathTextBox);

    private async void OnBrowseFontRomClick(object? sender, RoutedEventArgs args)
    {
        var fontDirectory = await PickFolderAsync("フォント ROM フォルダを選択 (FONT.ROM)");
        if (fontDirectory is not null)
        {
            await ApplyRomSettingAsync(fontDirectory, v => settings.FontRomDirectory = v, FontRomPathTextBox);
        }
    }

    private async void OnClearFontRomClick(object? sender, RoutedEventArgs args) =>
        await ApplyRomSettingAsync(null, v => settings.FontRomDirectory = v, FontRomPathTextBox);

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });

        if (folders.Count == 0)
        {
            return null;
        }

        var path = folders[0].TryGetLocalPath();
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    private async Task ApplyRomSettingAsync(string? directory, Action<string?> setter, TextBox pathTextBox)
    {
        setter(directory);
        settings.Save();
        pathTextBox.Text = directory ?? string.Empty;
        UpdateRomStatusDisplays();

        if (onRomDirectoryChanged is not null)
        {
            await onRomDirectoryChanged();
        }
    }

    private void UpdateRomStatusDisplays()
    {
        ClearRomButton.IsEnabled = !string.IsNullOrWhiteSpace(settings.RomDirectory);
        ClearFontRomButton.IsEnabled = !string.IsNullOrWhiteSpace(settings.FontRomDirectory);

        var effectiveMonitor = RomLocator.FindMonitor(settings.RomDirectory);
        if (effectiveMonitor is null)
        {
            MonitorRomStatusText.Text = "IPL.ROM / EXT.ROM 未検出";
        }
        else
        {
            var iplStatus = RomLocator.HasBootRom(effectiveMonitor) ? "IPL.ROM OK" : "IPL.ROM 未検出";
            var extStatus = RomLocator.HasExtRom(effectiveMonitor) ? "EXT.ROM OK" : "EXT.ROM 未検出";
            MonitorRomStatusText.Text = string.IsNullOrWhiteSpace(settings.RomDirectory)
                ? $"{iplStatus} / {extStatus}（自動検出）"
                : $"{iplStatus} / {extStatus}";
        }

        var effectiveFont = RomLocator.FindFont(settings.FontRomDirectory, effectiveMonitor);
        if (effectiveFont is null)
        {
            FontRomStatusText.Text = "FONT.ROM 未検出";
        }
        else
        {
            var fontStatus = RomLocator.HasFontRom(effectiveFont) ? "FONT.ROM OK" : "FONT.ROM 未検出";
            FontRomStatusText.Text = string.IsNullOrWhiteSpace(settings.FontRomDirectory)
                ? $"{fontStatus}（自動: {RomLocator.GetFolderDisplayName(effectiveFont)}）"
                : fontStatus;
        }
    }

    private void OnOpmSettingsChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        var enabled = OpmEnabledCheckBox.IsChecked == true;
        var clockRef = OpmClockReferenceRadio.IsChecked == true;

        settings.OpmEnabled = enabled;
        settings.OpmClockReference = clockRef;
        settings.Save();

        runner.Invoke(() =>
        {
            machine.OpmEnabled = enabled;
            machine.SetOpmChipClock(clockRef ? Ym2151.ReferenceClockHz : Ym2151.StandardClockHz);
        });
    }

    private void OnFloppySettingsChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        var enabled = FloppyEnabledCheckBox.IsChecked == true;
        settings.FloppyInterfaceEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.FloppyEnabled = enabled);
    }

    private void OnCmosSettingsChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        var enabled = CmosRamEnabledCheckBox.IsChecked == true;
        settings.CmosRamEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.CmosRamEnabled = enabled);
    }

    private void OnClearCmosClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(machine.CmosRam.Clear);
        var cmosPath = EmulatorSettings.GetCmosRamFilePath();
        try
        {
            if (File.Exists(cmosPath))
            {
                File.Delete(cmosPath);
            }
        }
        catch (Exception)
        {
        }
    }

    private void OnRamFileSettingsChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        var enabled = RamFileEnabledCheckBox.IsChecked == true;
        settings.RamFileEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.RamFileEnabled = enabled);
    }

    private void OnClearRamFileClick(object? sender, RoutedEventArgs args) =>
        runner.Invoke(machine.RamFile.Clear);

    private void OnThemeChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        var themeVariant = ThemeComboBox.SelectedIndex switch
        {
            1 => "Light",
            2 => "Default",
            _ => "Dark",
        };

        settings.ThemeVariant = themeVariant;
        settings.Save();

        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = themeVariant switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    // --- Sound tab handlers --------------------------------------------------

    private void OnVolumeChanged(object? sender, RoutedEventArgs args)
    {
        UpdateVolumeLabels();
        if (loading)
        {
            return;
        }

        var master = MasterSlider.Value / 100;
        var dcsg1 = Dcsg1Slider.Value / 100;
        var dcsg2 = Dcsg2Slider.Value / 100;
        var beep = BeepSlider.Value / 100;
        var opm = Ym2151Slider.Value / 100;

        runner.Invoke(() =>
        {
            machine.SetMasterVolume(master);
            machine.SetDcsgVolume(0, dcsg1);
            machine.SetDcsgVolume(1, dcsg2);
            machine.SetBeepVolume(beep);
            machine.SetYm2151Volume(opm);
        });

        settings.MasterVolume = master;
        settings.Dcsg1Volume = dcsg1;
        settings.Dcsg2Volume = dcsg2;
        settings.BeepVolume = beep;
        settings.Ym2151Volume = opm;
        settings.Save();
    }

    private void OnPanChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        if (sender == Dcsg1PanSlider)
        {
            ApplyPan(0, Dcsg1PanSlider);
        }
        else if (sender == Dcsg2PanSlider)
        {
            ApplyPan(1, Dcsg2PanSlider);
        }
    }

    private void ApplyPan(int chipIndex, Slider slider)
    {
        var pan = Math.Clamp((int)Math.Round(slider.Value) + 2, 0, 4);
        runner.Invoke(() => machine.SetDcsgPan(chipIndex, (AudioPan)pan));
        if (chipIndex == 0)
        {
            settings.Dcsg1Pan = pan;
        }
        else
        {
            settings.Dcsg2Pan = pan;
        }

        settings.Save();
    }

    private void OnReverbChanged(object? sender, RoutedEventArgs args)
    {
        UpdateReverbLabels();
        if (loading)
        {
            return;
        }

        var enabled = ReverbEnabledCheckBox.IsChecked == true;
        var wet = ReverbWetSlider.Value / 100;
        var room = ReverbRoomSlider.Value / 100;
        var damping = ReverbDampingSlider.Value / 100;
        runner.Invoke(() =>
        {
            machine.SetReverbMix(wet);
            machine.SetReverbRoomSize(room);
            machine.SetReverbDamping(damping);
            machine.ReverbEnabled = enabled;
        });

        settings.ReverbEnabled = enabled;
        settings.ReverbWet = wet;
        settings.ReverbRoomSize = room;
        settings.ReverbDamping = damping;
        settings.Save();
    }

    private void OnDcsgStyleChanged(object? sender, RoutedEventArgs args)
    {
        UpdateDcsgStyleControls();
        if (loading)
        {
            return;
        }

        var enabled = DcsgWavetableCheckBox.IsChecked == true;
        var waveform = (DcsgWaveform)Math.Clamp(DcsgWaveformComboBox.SelectedIndex, 0, 3);
        runner.Invoke(() =>
        {
            machine.DcsgWaveform = waveform;
            machine.DcsgWavetableEnabled = enabled;
        });

        settings.DcsgWavetableEnabled = enabled;
        settings.DcsgWaveform = waveform;
        settings.Save();
    }

    private void UpdateDcsgStyleControls() =>
        DcsgWaveformComboBox.IsEnabled = DcsgWavetableCheckBox.IsChecked == true;

    private void UpdateReverbLabels()
    {
        ReverbWetValue.Text = $"{ReverbWetSlider.Value:F0}%";
        ReverbRoomValue.Text = $"{ReverbRoomSlider.Value:F0}%";
        ReverbDampingValue.Text = $"{ReverbDampingSlider.Value:F0}%";
    }

    private void UpdateVolumeLabels()
    {
        MasterValue.Text = $"{MasterSlider.Value:F0}%";
        Dcsg1Value.Text = $"{Dcsg1Slider.Value:F0}%";
        Dcsg2Value.Text = $"{Dcsg2Slider.Value:F0}%";
        BeepValue.Text = $"{BeepSlider.Value:F0}%";
        Ym2151Value.Text = $"{Ym2151Slider.Value:F0}%";
    }

    // --- Media tab handlers --------------------------------------------------

    private void OnQdAutoKeyChanged(object? sender, RoutedEventArgs args)
    {
        UpdateQdAutoKeyControlsEnabled();
        if (loading)
        {
            return;
        }

        settings.QdAutoKeyEnabled = QdAutoKeyEnabledCheckBox.IsChecked == true;
        settings.QdAutoKeyText = QdAutoKeyTextBox.Text ?? string.Empty;
        settings.QdAutoKeySpace = QdAutoKeySpaceCheckBox.IsChecked == true;
        settings.QdAutoKeyEnter = QdAutoKeyEnterCheckBox.IsChecked == true;
        settings.Save();
    }

    private void OnQdFastLoadChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        settings.QdFastLoad = QdFastLoadCheckBox.IsChecked == true;
        settings.Save();
    }

    private void UpdateQdAutoKeyControlsEnabled()
    {
        var enabled = QdAutoKeyEnabledCheckBox.IsChecked == true;
        QdAutoKeyTextBox.IsEnabled = enabled;
        QdAutoKeySpaceCheckBox.IsEnabled = enabled;
        QdAutoKeyEnterCheckBox.IsEnabled = enabled;
    }

    private void OnTapeOptionsChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        settings.TapeAutoKeyEnabled = TapeAutoKeyCheckBox.IsChecked == true;
        settings.TapeFastLoad = TapeFastLoadCheckBox.IsChecked == true;
        settings.MztDropToTape = MztDropToTapeCheckBox.IsChecked == true;
        settings.Save();
    }

    // --- Input tab handlers --------------------------------------------------

    private sealed record GamepadDeviceChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class GamepadBindingRowUi
    {
        public required GamepadControlDescriptor Descriptor { get; init; }
        public required Border RowBorder { get; init; }
        public required Ellipse IndicatorDot { get; init; }
        public required ComboBox KeyComboBox { get; init; }
        public required Button CaptureButton { get; init; }
        public required CheckBox ShiftCheckBox { get; init; }
        public required CheckBox RapidFireCheckBox { get; init; }
    }

    private void BuildGamepadBindingRows()
    {
        GamepadPrimaryBindingsPanel.Children.Clear();
        GamepadAdvancedBindingsPanel.Children.Clear();
        gamepadRows.Clear();

        foreach (var descriptor in GamepadControlCatalog.All)
        {
            var isPrimary = descriptor.Control is
                GamepadControl.DPadUp or GamepadControl.DPadDown or GamepadControl.DPadLeft or GamepadControl.DPadRight or
                GamepadControl.ButtonA or GamepadControl.ButtonB or GamepadControl.ButtonX or GamepadControl.ButtonY or
                GamepadControl.LeftShoulder or GamepadControl.RightShoulder or
                GamepadControl.LeftTrigger or GamepadControl.RightTrigger or
                GamepadControl.Back or GamepadControl.Start or
                GamepadControl.LeftStickClick or GamepadControl.RightStickClick;

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("190,*,64,54,50"),
                ColumnSpacing = 6,
            };

            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = LiveDisconnectedBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = new TextBlock
            {
                Text = descriptor.DisplayName,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var namePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { dot, label },
            };
            Grid.SetColumn(namePanel, 0);

            var keyCombo = new ComboBox
            {
                ItemsSource = MzKeyCatalog.All,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MaxDropDownHeight = 280,
                FontSize = 12,
            };
            keyCombo.SelectionChanged += (_, _) => OnBindingRowEdited(descriptor.Control);
            Grid.SetColumn(keyCombo, 1);

            var captureBtn = new Button
            {
                Content = "取得",
                FontSize = 11,
                Padding = new Thickness(4, 2),
                Focusable = false,
                IsTabStop = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            captureBtn.Click += (_, _) => ToggleKeyCapture(descriptor.Control);
            Grid.SetColumn(captureBtn, 2);

            var shiftCheck = new CheckBox
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(shiftCheck, "Shift キーを同時に押します");
            shiftCheck.IsCheckedChanged += (_, _) => OnBindingRowEdited(descriptor.Control);
            Grid.SetColumn(shiftCheck, 3);

            var rapidCheck = new CheckBox
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(rapidCheck, "押し続けている間、設定速度で連射します");
            rapidCheck.IsCheckedChanged += (_, _) => OnBindingRowEdited(descriptor.Control);
            Grid.SetColumn(rapidCheck, 4);

            rowGrid.Children.Add(namePanel);
            rowGrid.Children.Add(keyCombo);
            rowGrid.Children.Add(captureBtn);
            rowGrid.Children.Add(shiftCheck);
            rowGrid.Children.Add(rapidCheck);

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 3),
                Background = Brushes.Transparent,
                Child = rowGrid,
            };

            gamepadRows[descriptor.Control] = new GamepadBindingRowUi
            {
                Descriptor = descriptor,
                RowBorder = rowBorder,
                IndicatorDot = dot,
                KeyComboBox = keyCombo,
                CaptureButton = captureBtn,
                ShiftCheckBox = shiftCheck,
                RapidFireCheckBox = rapidCheck,
            };

            if (isPrimary)
            {
                GamepadPrimaryBindingsPanel.Children.Add(rowBorder);
            }
            else
            {
                GamepadAdvancedBindingsPanel.Children.Add(rowBorder);
            }
        }
    }

    private void RefreshGamepadDeviceComboBox()
    {
        var previousLoading = loading;
        loading = true;
        try
        {
            gamepadDeviceChoices.Clear();
            gamepadDeviceChoices.Add(new GamepadDeviceChoice(
                WindowsGamepadReader.AutoDeviceId,
                "自動 (接続中のコントローラーを優先選択)"));

            var connected = gamepadEngine.EnumerateConnectedDevices();
            foreach (var device in connected)
            {
                gamepadDeviceChoices.Add(new GamepadDeviceChoice(device.Id, device.DisplayName));
            }

            var targetId = string.IsNullOrWhiteSpace(settings.GamepadDeviceId)
                ? WindowsGamepadReader.AutoDeviceId
                : settings.GamepadDeviceId;
            var selectedIndex = gamepadDeviceChoices.FindIndex(
                c => string.Equals(c.Id, targetId, StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0)
            {
                gamepadDeviceChoices.Add(new GamepadDeviceChoice(targetId, $"{targetId} (未接続)"));
                selectedIndex = gamepadDeviceChoices.Count - 1;
            }

            GamepadDeviceComboBox.ItemsSource = null;
            GamepadDeviceComboBox.ItemsSource = gamepadDeviceChoices;
            GamepadDeviceComboBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            loading = previousLoading;
        }
    }

    private void RefreshGamepadProfileComboBox()
    {
        var previousLoading = loading;
        loading = true;
        try
        {
            settings.EnsureGamepadProfilesPopulated();
            var names = settings.GamepadProfiles.Select(p => p.Name).ToList();
            var activeName = settings.GetActiveGamepadProfile().Name;
            var index = names.FindIndex(n => string.Equals(n, activeName, StringComparison.Ordinal));
            if (index < 0)
            {
                index = 0;
            }

            GamepadProfileComboBox.ItemsSource = null;
            GamepadProfileComboBox.ItemsSource = names;
            GamepadProfileComboBox.SelectedIndex = index;
            DeleteProfileButton.IsEnabled = settings.GamepadProfiles.Count > 1;
        }
        finally
        {
            loading = previousLoading;
        }
    }

    private void LoadActiveGamepadProfileToRows()
    {
        var previousLoading = loading;
        loading = true;
        try
        {
            var profile = settings.GetActiveGamepadProfile();
            LinkLeftStickCheckBox.IsChecked = profile.LinkLeftStickToDpad;

            foreach (var (control, row) in gamepadRows)
            {
                var binding = profile.FindBinding(control);
                row.KeyComboBox.SelectedIndex = MzKeyCatalog.IndexOfBinding(binding);
                row.ShiftCheckBox.IsChecked = binding?.WithShift == true;
                row.RapidFireCheckBox.IsChecked = binding?.RapidFire == true;
            }
        }
        finally
        {
            loading = previousLoading;
        }
    }

    private void UpdateGamepadLabelsAndStates()
    {
        if (!controlsInitialized)
        {
            return;
        }

        GamepadDeadzoneValue.Text = $"{GamepadDeadzoneSlider.Value:F0}%";
        GamepadRapidFireValue.Text = $"{GamepadRapidFireSlider.Value:F0}Hz";

        var enabled = GamepadEnabledCheckBox.IsChecked == true;
        var linkLeftStick = LinkLeftStickCheckBox.IsChecked == true;

        GamepadDeviceComboBox.IsEnabled = enabled;
        RefreshGamepadsButton.IsEnabled = enabled;
        GamepadProfileComboBox.IsEnabled = enabled;
        DuplicateProfileButton.IsEnabled = enabled;
        RenameProfileButton.IsEnabled = enabled;
        DeleteProfileButton.IsEnabled = enabled && settings.GamepadProfiles.Count > 1;
        RestoreDefaultProfilesButton.IsEnabled = enabled;
        GamepadDeadzoneSlider.IsEnabled = enabled;
        GamepadRapidFireSlider.IsEnabled = enabled;
        LinkLeftStickCheckBox.IsEnabled = enabled;
        GamepadAllowBackgroundCheckBox.IsEnabled = enabled;

        foreach (var (_, row) in gamepadRows)
        {
            var rowEnabled = enabled && !(linkLeftStick && row.Descriptor.IsLeftStickDirection);
            var isEmulatorAction = row.KeyComboBox.SelectedItem is MzKeyOption { IsEmulatorAction: true };
            row.RowBorder.IsEnabled = rowEnabled;
            row.RowBorder.Opacity = rowEnabled ? 1.0 : 0.45;
            row.ShiftCheckBox.IsEnabled = rowEnabled && !isEmulatorAction;
            row.RapidFireCheckBox.IsEnabled = rowEnabled && !isEmulatorAction;
        }
    }

    private void UpdateKeyboardOverridesSummary()
    {
        var customCount = settings.SpecialKeyOverrides.Count;
        KeyboardOverridesSummaryText.Text = customCount == 0
            ? "GRAPH・カナ・英数・BREAK 等はすべて既定値です（文字・記号は印字通り自動入力）"
            : $"カスタム割り当て中: {customCount} 個の特殊キー（文字・記号は印字通り自動入力）";
    }

    private void OnOpenKeyboardMappingClick(object? sender, RoutedEventArgs args)
    {
        if (Owner is MainWindow main)
        {
            main.OpenKeyboardMappingWindow(this);
            return;
        }

        var window = new KeyboardMappingWindow(settings, UpdateKeyboardOverridesSummary);
        window.Show(this);
    }

    private void OnGamepadGlobalOptionsChanged(object? sender, RoutedEventArgs args)
    {
        if (!controlsInitialized)
        {
            return;
        }

        UpdateGamepadLabelsAndStates();
        if (loading)
        {
            return;
        }

        settings.GamepadEnabled = GamepadEnabledCheckBox.IsChecked == true;
        settings.GamepadAllowBackgroundInput = GamepadAllowBackgroundCheckBox.IsChecked == true;
        settings.GamepadDeadzonePercent = Math.Clamp((int)Math.Round(GamepadDeadzoneSlider.Value), 10, 70);
        settings.GamepadRapidFireHz = Math.Clamp((int)Math.Round(GamepadRapidFireSlider.Value), 5, 30);
        SaveAndApplyGamepadSettings();
    }

    private void OnGamepadDeviceSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (loading || GamepadDeviceComboBox.SelectedItem is not GamepadDeviceChoice choice)
        {
            return;
        }

        settings.GamepadDeviceId = choice.Id;
        SaveAndApplyGamepadSettings();
        UpdateGamepadLiveMonitor();
    }

    private void OnRefreshGamepadsClick(object? sender, RoutedEventArgs args)
    {
        RefreshGamepadDeviceComboBox();
        RefreshAm7jSourceComboBoxes();
        UpdateGamepadLiveMonitor();
    }

    private void OnGamepadProfileSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (loading || GamepadProfileComboBox.SelectedItem is not string profileName)
        {
            return;
        }

        StopKeyCapture();
        settings.ActiveGamepadProfileName = profileName;
        LoadActiveGamepadProfileToRows();
        UpdateGamepadLabelsAndStates();
        SaveAndApplyGamepadSettings();
    }

    private void OnLinkLeftStickChanged(object? sender, RoutedEventArgs args)
    {
        if (!controlsInitialized)
        {
            return;
        }

        UpdateGamepadLabelsAndStates();
        if (loading)
        {
            return;
        }

        settings.GetActiveGamepadProfile().LinkLeftStickToDpad = LinkLeftStickCheckBox.IsChecked == true;
        SaveAndApplyGamepadSettings();
    }

    private void OnBindingRowEdited(GamepadControl control)
    {
        if (loading || !gamepadRows.TryGetValue(control, out var row))
        {
            return;
        }

        var profile = settings.GetActiveGamepadProfile();
        var option = row.KeyComboBox.SelectedItem as MzKeyOption;
        var isEmulatorAction = option?.IsEmulatorAction == true;
        var withShift = !isEmulatorAction && row.ShiftCheckBox.IsChecked == true;
        var rapid = !isEmulatorAction && row.RapidFireCheckBox.IsChecked == true;

        var binding = profile.GetOrCreateBinding(control);
        binding.EmulatorAction = option?.EmulatorAction ?? GamepadEmulatorAction.None;
        binding.VirtualKeyCode = isEmulatorAction ? 0 : (option?.VirtualKeyCode ?? 0);
        binding.WithShift = withShift;
        binding.RapidFire = rapid;

        UpdateGamepadLabelsAndStates();
        SaveAndApplyGamepadSettings();
    }

    private void ToggleKeyCapture(GamepadControl control)
    {
        if (capturingControl == control)
        {
            StopKeyCapture();
            return;
        }

        StopKeyCapture();
        suppressNextKeyUp = Key.None;
        capturingControl = control;
        if (gamepadRows.TryGetValue(control, out var row))
        {
            row.CaptureButton.Content = "入力待ち...";
        }

        Focusable = true;
        InputMethod.SetIsInputMethodEnabled(this, false);
        Focus();
        GamepadLiveStatusText.Text =
            $"{GamepadControlCatalog.GetDisplayName(control)} に割り当てるキーをキーボードで押してください（Esc でキャンセル）";
    }

    private void StopKeyCapture()
    {
        if (capturingControl is { } prev && gamepadRows.TryGetValue(prev, out var row))
        {
            row.CaptureButton.Content = "取得";
        }

        capturingControl = null;
        InputMethod.SetIsInputMethodEnabled(this, true);
    }

    internal bool IsCapturingKey => capturingControl.HasValue;
    internal Button GetCaptureButtonForTest(GamepadControl control) => gamepadRows[control].CaptureButton;
    internal ComboBox GetKeyComboBoxForTest(GamepadControl control) => gamepadRows[control].KeyComboBox;

    private void ApplyCapturedKey(GamepadControl control, int virtualKeyCode)
    {
        var profile = settings.GetActiveGamepadProfile();
        var binding = profile.GetOrCreateBinding(control);
        binding.EmulatorAction = GamepadEmulatorAction.None;
        binding.VirtualKeyCode = virtualKeyCode;

        if (gamepadRows.TryGetValue(control, out var row))
        {
            var previousLoading = loading;
            loading = true;
            try
            {
                row.KeyComboBox.SelectedIndex = MzKeyCatalog.IndexOfVirtualKey(virtualKeyCode);
            }
            finally
            {
                loading = previousLoading;
            }
        }

        UpdateGamepadLabelsAndStates();
        SaveAndApplyGamepadSettings();
    }

    private async void OnDuplicateProfileClick(object? sender, RoutedEventArgs args)
    {
        var source = settings.GetActiveGamepadProfile();
        var defaultName = MakeUniqueProfileName($"{source.Name} (コピー)");
        var entered = await PromptProfileNameAsync("プロファイルの複製", "新しいプロファイル名:", defaultName);
        if (string.IsNullOrWhiteSpace(entered))
        {
            return;
        }

        var finalName = MakeUniqueProfileName(entered.Trim());
        var copy = source.Clone(finalName);
        settings.GamepadProfiles.Add(copy);
        settings.ActiveGamepadProfileName = copy.Name;
        RefreshGamepadProfileComboBox();
        LoadActiveGamepadProfileToRows();
        UpdateGamepadLabelsAndStates();
        SaveAndApplyGamepadSettings();
    }

    private async void OnRenameProfileClick(object? sender, RoutedEventArgs args)
    {
        var current = settings.GetActiveGamepadProfile();
        var entered = await PromptProfileNameAsync("プロファイル名の変更", "プロファイル名:", current.Name);
        if (string.IsNullOrWhiteSpace(entered))
        {
            return;
        }

        var trimmed = entered.Trim();
        if (string.Equals(trimmed, current.Name, StringComparison.Ordinal))
        {
            return;
        }

        current.Name = MakeUniqueProfileName(trimmed, excluding: current);
        settings.ActiveGamepadProfileName = current.Name;
        RefreshGamepadProfileComboBox();
        SaveAndApplyGamepadSettings();
    }

    private void OnDeleteProfileClick(object? sender, RoutedEventArgs args)
    {
        if (settings.GamepadProfiles.Count <= 1)
        {
            return;
        }

        var current = settings.GetActiveGamepadProfile();
        var index = settings.GamepadProfiles.IndexOf(current);
        settings.GamepadProfiles.Remove(current);
        var nextIndex = Math.Clamp(index, 0, settings.GamepadProfiles.Count - 1);
        settings.ActiveGamepadProfileName = settings.GamepadProfiles[nextIndex].Name;
        RefreshGamepadProfileComboBox();
        LoadActiveGamepadProfileToRows();
        UpdateGamepadLabelsAndStates();
        SaveAndApplyGamepadSettings();
    }

    private void OnRestoreDefaultProfilesClick(object? sender, RoutedEventArgs args)
    {
        StopKeyCapture();
        settings.GamepadProfiles = GamepadProfile.CreateDefaultProfiles();
        settings.ActiveGamepadProfileName = settings.GamepadProfiles[0].Name;
        RefreshGamepadProfileComboBox();
        LoadActiveGamepadProfileToRows();
        UpdateGamepadLabelsAndStates();
        SaveAndApplyGamepadSettings();
    }

    private string MakeUniqueProfileName(string baseName, GamepadProfile? excluding = null)
    {
        bool Exists(string candidate) => settings.GamepadProfiles.Any(
            p => !ReferenceEquals(p, excluding) && string.Equals(p.Name, candidate, StringComparison.Ordinal));

        if (!Exists(baseName))
        {
            return baseName;
        }

        var suffix = 2;
        while (Exists($"{baseName} ({suffix})"))
        {
            suffix++;
        }

        return $"{baseName} ({suffix})";
    }

    private async Task<string?> PromptProfileNameAsync(string title, string label, string initialValue)
    {
        var textBox = new TextBox
        {
            Text = initialValue,
            MaxLength = 48,
        };
        var okButton = new Button
        {
            Content = "OK",
            IsDefault = true,
            MinWidth = 76,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        var cancelButton = new Button
        {
            Content = "キャンセル",
            IsCancel = true,
            MinWidth = 76,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };

        var dialog = new Window
        {
            Title = title,
            Width = 380,
            Height = 160,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = label },
                    textBox,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancelButton, okButton },
                    },
                },
            },
        };

        okButton.Click += (_, _) => dialog.Close(textBox.Text);
        cancelButton.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) =>
        {
            textBox.Focus();
            textBox.SelectAll();
        };

        return await dialog.ShowDialog<string?>(this);
    }

    private void SaveAndApplyGamepadSettings()
    {
        settings.Save();
        onGamepadSettingsChanged?.Invoke();
    }

    private void UpdateGamepadPreviewTimerState()
    {
        var shouldRun = IsVisible && SettingsTabControl.SelectedIndex == 3;
        if (shouldRun && !gamepadPreviewTimer.IsEnabled)
        {
            UpdateGamepadLiveMonitor();
            gamepadPreviewTimer.Start();
        }
        else if (!shouldRun && gamepadPreviewTimer.IsEnabled)
        {
            gamepadPreviewTimer.Stop();
        }
    }

    private void UpdateGamepadLiveMonitor()
    {
        var deadzone = Math.Clamp(settings.GamepadDeadzonePercent, 10, 70) / 100.0;
        var snapshot = gamepadEngine.ReadPreviewSnapshot(settings.GamepadDeviceId, deadzone);

        var pressedLabels = new List<string>();
        foreach (var (control, row) in gamepadRows)
        {
            var pressed = snapshot.IsConnected && snapshot.IsPressed(control);
            row.IndicatorDot.Fill = pressed ? LiveConnectedBrush : LiveDisconnectedBrush;
            row.RowBorder.Background = pressed ? LiveRowHighlightBrush : Brushes.Transparent;
            if (pressed)
            {
                pressedLabels.Add(row.Descriptor.DisplayName);
            }
        }

        if (capturingControl is not null)
        {
            return;
        }

        if (!snapshot.IsConnected)
        {
            GamepadLiveDot.Fill = LiveDisconnectedBrush;
            GamepadLiveStatusText.Text = "未接続（Windows にゲームコントローラーを接続するとここで入力テストできます）";
            return;
        }

        GamepadLiveDot.Fill = LiveConnectedBrush;
        GamepadLiveStatusText.Text = pressedLabels.Count > 0
            ? $"接続中: {snapshot.DeviceName}  |  押下中: {string.Join(", ", pressedLabels)}"
            : $"接続中: {snapshot.DeviceName}  |  ボタンや十字キーを押してテストできます";
    }

    private void RefreshAm7jSourceComboBoxes()
    {
        var connected = gamepadEngine.EnumerateConnectedDevices();
        PopulateAm7jComboBox(
            Am7jPort1ComboBox,
            settings.Am7jPort1Source,
            WindowsGamepadReader.AutoDeviceId,
            connected);
        PopulateAm7jComboBox(
            Am7jPort2ComboBox,
            settings.Am7jPort2Source,
            GamepadInputEngine.Am7jDisabledSource,
            connected);
    }

    private void PopulateAm7jComboBox(
        ComboBox comboBox,
        string storedSource,
        string fallbackSource,
        IReadOnlyList<GamepadDeviceDescriptor> connectedDevices)
    {
        var previousLoading = loading;
        loading = true;
        try
        {
            var items = new List<GamepadDeviceChoice>
            {
                new(GamepadInputEngine.Am7jDisabledSource, "使用しない (未接続)"),
                new(WindowsGamepadReader.AutoDeviceId, "自動 (接続中のコントローラー)"),
                new(GamepadInputEngine.Am7jKeyboardSource, "キーボード (矢印 + Z/X, A/S)"),
            };

            foreach (var device in connectedDevices)
            {
                items.Add(new GamepadDeviceChoice(device.Id, device.DisplayName));
            }

            var targetId = GamepadInputEngine.NormalizeAm7jSource(storedSource, fallbackSource);
            var selectedIndex = items.FindIndex(
                c => string.Equals(c.Id, targetId, StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0)
            {
                items.Add(new GamepadDeviceChoice(targetId, $"{targetId} (未接続)"));
                selectedIndex = items.Count - 1;
            }

            comboBox.ItemsSource = null;
            comboBox.ItemsSource = items;
            comboBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            loading = previousLoading;
        }
    }

    private void UpdateAm7jControls()
    {
        Am7jOptionsPanel.IsEnabled = Am7jEnabledCheckBox.IsChecked == true;
    }

    private void OnAm7jOptionsChanged(object? sender, RoutedEventArgs args)
    {
        UpdateAm7jControls();
        if (loading)
        {
            return;
        }

        settings.Am7jEnabled = Am7jEnabledCheckBox.IsChecked == true;
        if (Am7jPort1ComboBox.SelectedItem is GamepadDeviceChoice p1)
        {
            settings.Am7jPort1Source = p1.Id;
        }

        if (Am7jPort2ComboBox.SelectedItem is GamepadDeviceChoice p2)
        {
            settings.Am7jPort2Source = p2.Id;
        }

        settings.Am7jRapidFire = Am7jRapidFireCheckBox.IsChecked == true;
        SaveAndApplyGamepadSettings();
    }

    private void OnOpenAm7jReferenceClick(object? sender, RoutedEventArgs args)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "http://www.maroon.dti.ne.jp/youkan/mz700/joy_am7j.html")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
        }
    }

    // --- Capture tab handlers ------------------------------------------------

    private void OnCaptureOptionsChanged(object? sender, RoutedEventArgs args)
    {
        UpdateCaptureControls();
        if (loading)
        {
            return;
        }

        settings.RecordingBackend = RecordingBackendComboBox.SelectedIndex == 1
            ? VideoRecordingBackend.Ffmpeg
            : VideoRecordingBackend.BuiltIn;
        settings.FfmpegPath = FfmpegPathTextBox.Text ?? string.Empty;
        settings.FfmpegFramerate = FfmpegFpsComboBox.SelectedIndex == 1 ? 30 : 60;
        settings.FfmpegScalePercent = (Math.Max(FfmpegScaleComboBox.SelectedIndex, 0) + 2) * 50;
        settings.FfmpegRecordCrtFilter = FfmpegRecordCrtCheckBox.IsChecked == true;
        settings.Save();
    }

    private void UpdateCaptureControls()
    {
        var useFfmpeg = RecordingBackendComboBox.SelectedIndex == 1;
        FfmpegPathPanel.IsEnabled = useFfmpeg;
        FfmpegPathPanel.Opacity = useFfmpeg ? 1.0 : 0.45;
    }

    private async void OnBrowseFfmpegClick(object? sender, RoutedEventArgs args)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "ffmpeg 実行ファイルを選択",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("実行ファイル") { Patterns = ["*.exe"] },
                new FilePickerFileType("すべてのファイル") { Patterns = ["*"] },
            ],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            FfmpegPathTextBox.Text = path;
            settings.FfmpegPath = path;
            settings.Save();
        }
    }

    // --- State & Rewind tab handlers -----------------------------------------

    private void OnRewindOptionsChanged(object? sender, RoutedEventArgs args)
    {
        UpdateRewindControls();
        if (loading)
        {
            return;
        }

        var enabled = RewindEnabledCheckBox.IsChecked == true;
        var interval = RewindIntervalComboBox.SelectedIndex switch
        {
            0 => 1,
            1 => 3,
            3 => 10,
            4 => 15,
            _ => 5,
        };
        var duration = RewindDurationComboBox.SelectedIndex switch
        {
            0 => 15,
            1 => 30,
            3 => 120,
            _ => 60,
        };
        var autoResume = RewindResumeOnReleaseRadio.IsChecked == true;

        settings.RewindEnabled = enabled;
        settings.RewindIntervalFrames = interval;
        settings.RewindMaxSeconds = duration;
        settings.RewindAutoResumeOnRelease = autoResume;
        settings.Save();

        runner.Invoke(() =>
        {
            runner.Rewind.Enabled = enabled;
            runner.Rewind.IntervalFrames = interval;
            runner.Rewind.MaxDurationSeconds = duration;
        });

        UpdateRewindControls();
    }

    private void OnClearRewindHistoryClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(() => runner.Rewind.ResetToCurrent(machine));
        UpdateRewindControls();
    }

    private void UpdateRewindControls()
    {
        var enabled = RewindEnabledCheckBox.IsChecked == true;
        RewindIntervalComboBox.IsEnabled = enabled;
        RewindDurationComboBox.IsEnabled = enabled;
        RewindResumeOnReleaseRadio.IsEnabled = enabled;
        RewindStayPausedRadio.IsEnabled = enabled;
        ClearRewindButton.IsEnabled = enabled;

        var mb = runner.Rewind.EstimatedMemoryBytes / (1024.0 * 1024.0);
        RewindStatsText.Text = enabled
            ? $"記録済み: {runner.Rewind.Count} / {runner.Rewind.MaxEntries} スナップショット ({mb:F1} MB)"
            : "巻き戻し履歴は無効です";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs args) => Close();
}
