using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Mz1500.Core.Capture;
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
        Func<Task>? onRomDirectoryChanged = null)
    {
        InitializeComponent();
        this.settings = settings;
        this.runner = runner;
        this.machine = machine;
        this.onRomDirectoryChanged = onRomDirectoryChanged;

        LoadFromSettings();

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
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

        // Media - Tape
        TapeAutoKeyCheckBox.IsChecked = settings.TapeAutoKeyEnabled;
        TapeFastLoadCheckBox.IsChecked = settings.TapeFastLoad;
        MztDropToTapeCheckBox.IsChecked = settings.MztDropToTape;

        // Input - Joystick
        JoyPort1ComboBox.SelectedIndex = Math.Clamp(settings.JoystickPort1Device, 0, 2);
        JoyPort2ComboBox.SelectedIndex = Math.Clamp(settings.JoystickPort2Device, 0, 1);
        JoyRapidFireCheckBox.IsChecked = settings.JoystickRapidFire;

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
        if (loading || args.Source != SettingsTabControl)
        {
            return;
        }

        settings.SettingsSelectedTab = SettingsTabControl.SelectedIndex;
        settings.Save();
    }

    // --- System tab handlers -------------------------------------------------

    private async void OnBrowseRomClick(object? sender, RoutedEventArgs args)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "IPL.ROM / FONT.ROM / EXT.ROM が入ったフォルダを選択",
            AllowMultiple = false,
        });

        if (folders.Count == 0)
        {
            return;
        }

        var romDirectory = folders[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(romDirectory))
        {
            return;
        }

        settings.RomDirectory = romDirectory;
        settings.Save();
        RomPathTextBox.Text = romDirectory;

        if (onRomDirectoryChanged is not null)
        {
            await onRomDirectoryChanged();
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

    private void OnJoystickOptionsChanged(object? sender, RoutedEventArgs args)
    {
        if (loading)
        {
            return;
        }

        settings.JoystickPort1Device = Math.Clamp(JoyPort1ComboBox.SelectedIndex, 0, 2);
        settings.JoystickPort2Device = Math.Clamp(JoyPort2ComboBox.SelectedIndex, 0, 1);
        settings.JoystickRapidFire = JoyRapidFireCheckBox.IsChecked == true;
        settings.Save();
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
