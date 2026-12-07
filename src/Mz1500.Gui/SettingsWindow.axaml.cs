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
using Mz1500.Audio;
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
    private readonly SoundPreviewPlayer soundPreviewPlayer = new();
    private bool loading;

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

        LoadFromSettings();

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnClosed(EventArgs e)
    {
        soundPreviewPlayer.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Switches the visible tab (0=System, 1=Sound, 2=Media, 3=Input, 4=Capture, 5=State).</summary>
    public void SelectTab(int tabIndex)
    {
        LoadFromSettings();
        SettingsTabControl.SelectedIndex = Math.Clamp(tabIndex, 0, 5);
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
        TapeVolumeSlider.Value = settings.TapeVolume * 100;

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

        // Input summaries & quick toggles
        settings.EnsureGamepadProfilesPopulated();
        GamepadEnabledCheckBox.IsChecked = settings.GamepadEnabled;
        Am7jEnabledCheckBox.IsChecked = settings.Am7jEnabled;
        UpdateKeyboardOverridesSummary();
        UpdateGamepadSummary();
        UpdateAm7jSummary();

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
        if (args.Key == Key.Escape)
        {
            Close();
            args.Handled = true;
        }
    }

    private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (args.Source != SettingsTabControl || loading)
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
        var tape = TapeVolumeSlider.Value / 100;

        runner.Invoke(() =>
        {
            machine.SetMasterVolume(master);
            machine.SetDcsgVolume(0, dcsg1);
            machine.SetDcsgVolume(1, dcsg2);
            machine.SetBeepVolume(beep);
            machine.SetYm2151Volume(opm);
            machine.SetTapeVolume(tape);
        });

        settings.MasterVolume = master;
        settings.Dcsg1Volume = dcsg1;
        settings.Dcsg2Volume = dcsg2;
        settings.BeepVolume = beep;
        settings.Ym2151Volume = opm;
        settings.TapeVolume = tape;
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

    private void OnPreviewDcsgStyleClick(object? sender, RoutedEventArgs args)
    {
        var enabled = DcsgWavetableCheckBox.IsChecked == true;
        var waveform = (DcsgWaveform)Math.Clamp(DcsgWaveformComboBox.SelectedIndex, 0, 3);
        var previewVolume = GetPreviewVolume();
        var samples = SoundPreviewSynthesizer.RenderDcsgStylePreview(
            enabled,
            waveform,
            masterVolume: previewVolume);
        soundPreviewPlayer.Play(samples, SoundSystem.DefaultSampleRate);
    }

    private void OnPreviewReverbClick(object? sender, RoutedEventArgs args)
    {
        var reverbEnabled = ReverbEnabledCheckBox.IsChecked == true;
        var wet = ReverbWetSlider.Value / 100.0;
        var room = ReverbRoomSlider.Value / 100.0;
        var damping = ReverbDampingSlider.Value / 100.0;
        var wavetableEnabled = DcsgWavetableCheckBox.IsChecked == true;
        var waveform = (DcsgWaveform)Math.Clamp(DcsgWaveformComboBox.SelectedIndex, 0, 3);
        var previewVolume = GetPreviewVolume();
        var samples = SoundPreviewSynthesizer.RenderReverbPreview(
            reverbEnabled,
            wet,
            room,
            damping,
            wavetableEnabled,
            waveform,
            masterVolume: previewVolume);
        soundPreviewPlayer.Play(samples, SoundSystem.DefaultSampleRate);
    }

    private double GetPreviewVolume()
    {
        var master = MasterSlider.Value / 100.0;
        return master <= 0.01 ? 0.6 : master;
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
        TapeVolumeValue.Text = $"{TapeVolumeSlider.Value:F0}%";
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

    private void UpdateKeyboardOverridesSummary()
    {
        var customCount = settings.SpecialKeyOverrides.Count;
        KeyboardOverridesSummaryText.Text = customCount == 0
            ? "GRAPH・カナ・英数・BREAK 等はすべて既定値です（文字・記号は印字通り自動入力）"
            : $"カスタム割り当て中: {customCount} 個の特殊キー（文字・記号は印字通り自動入力）";
    }

    private void UpdateGamepadSummary()
    {
        var state = settings.GamepadEnabled ? "有効" : "無効";
        var profile = settings.GetActiveGamepadProfile().Name;
        var dev = string.Equals(settings.GamepadDeviceId, WindowsGamepadReader.AutoDeviceId, StringComparison.OrdinalIgnoreCase)
            ? "自動"
            : settings.GamepadDeviceId;
        GamepadSummaryText.Text = $"状態: {state}  |  コントローラー: {dev}  |  プロファイル: {profile}";
    }

    private void UpdateAm7jSummary()
    {
        if (!settings.Am7jEnabled)
        {
            Am7jSummaryText.Text = "状態: 無効（通常 E008h 未接続）";
            return;
        }

        static string FormatSrc(string src) => src switch
        {
            var s when string.Equals(s, GamepadInputEngine.Am7jDisabledSource, StringComparison.OrdinalIgnoreCase) => "未使用",
            var s when string.Equals(s, GamepadInputEngine.Am7jKeyboardSource, StringComparison.OrdinalIgnoreCase) => "キーボード",
            var s when string.Equals(s, WindowsGamepadReader.AutoDeviceId, StringComparison.OrdinalIgnoreCase) => "自動",
            _ => src,
        };
        var rapid = settings.Am7jRapidFire ? "  |  一括連射: ON" : string.Empty;
        Am7jSummaryText.Text = $"状態: 有効  |  1P: {FormatSrc(settings.Am7jPort1Source)}  |  2P: {FormatSrc(settings.Am7jPort2Source)}{rapid}";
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

    private void OnOpenGamepadSettingsClick(object? sender, RoutedEventArgs args)
    {
        if (Owner is MainWindow main)
        {
            main.OpenGamepadSettingsWindow(this);
            return;
        }

        var window = new GamepadSettingsWindow(settings, gamepadEngine, () =>
        {
            UpdateGamepadSummary();
            onGamepadSettingsChanged?.Invoke();
        });
        window.Show(this);
    }

    private void OnOpenAm7jSettingsClick(object? sender, RoutedEventArgs args)
    {
        if (Owner is MainWindow main)
        {
            main.OpenAm7jSettingsWindow(this);
            return;
        }

        var window = new Am7jSettingsWindow(settings, gamepadEngine, () =>
        {
            UpdateAm7jSummary();
            onGamepadSettingsChanged?.Invoke();
        });
        window.Show(this);
    }

    private void OnGamepadEnabledChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        settings.GamepadEnabled = GamepadEnabledCheckBox.IsChecked == true;
        UpdateGamepadSummary();
        settings.Save();
        onGamepadSettingsChanged?.Invoke();
    }

    private void OnAm7jEnabledChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        settings.Am7jEnabled = Am7jEnabledCheckBox.IsChecked == true;
        UpdateAm7jSummary();
        settings.Save();
        onGamepadSettingsChanged?.Invoke();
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
