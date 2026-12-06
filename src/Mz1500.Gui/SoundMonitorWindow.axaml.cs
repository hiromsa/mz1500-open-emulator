using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mz1500.Core.Machine;
using Mz1500.Core.Sound;

namespace Mz1500.Gui;

/// <summary>
/// Sound monitor window: per-channel Solo / ON / Mute switches and peak level
/// bars for DCSG (8ch), BEEP (1ch), and YM2151 FM (8ch), for sound debugging.
/// </summary>
public partial class SoundMonitorWindow : Window
{
    private static readonly string[] dcsgChannelNames = ["T1", "T2", "T3", "Noise"];
    private static readonly IBrush activeBarBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    private static readonly IBrush disabledBarBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x5F, 0x66));
    private static readonly IBrush switchOnBrush = new SolidColorBrush(Color.FromRgb(0x2D, 0x60, 0x2D));
    private static readonly IBrush switchSoloBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0x86, 0x00));
    private static readonly IBrush switchMuteBrush = new SolidColorBrush(Color.FromRgb(0x8B, 0x2A, 0x2A));
    private static readonly IBrush switchDisabledBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3D, 0x42));
    private const float meterDecayPerTick = 0.03f; // a full bar decays in about one second

    private readonly EmulatorSettings settings;
    private readonly EmulatorRunner runner;
    private readonly Mz1500Machine machine;
    private readonly DispatcherTimer meterTimer;
    private readonly List<ChannelRow> rows = [];
    private bool? lastOpmEnabled;

    // parameterless constructor required by the XAML runtime loader (AVLN3001)
    public SoundMonitorWindow()
        : this(new EmulatorSettings(), new EmulatorRunner(new Mz1500Machine()), new Mz1500Machine())
    {
    }

    public SoundMonitorWindow(EmulatorSettings settings, EmulatorRunner runner, Mz1500Machine machine)
    {
        InitializeComponent();
        this.settings = settings;
        this.runner = runner;
        this.machine = machine;

        BuildRows();
        ApplyAllInitialSwitches();
        UpdateOpmAvailability(force: true);

        meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        meterTimer.Tick += (_, _) => UpdateMeters();
        Closed += (_, _) => meterTimer.Stop();
        meterTimer.Start();

        AddHandler(KeyDownEvent, (sender, args) =>
        {
            if (args.Key == Key.Escape)
            {
                Close();
                args.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private enum ChannelSourceKind
    {
        Dcsg,
        Beep,
        Opm,
    }

    private sealed class ChannelRow
    {
        public ChannelSourceKind Kind;
        public int ChipIndex;
        public int ChannelIndex;
        public Grid RowGrid = null!;
        public ProgressBar Bar = null!;
        public Button Switch = null!;
        public float Displayed;
    }

    /// <summary>Builds all channel rows for DCSG (8ch), BEEP (1ch), and YM2151 FM (8ch).</summary>
    private void BuildRows()
    {
        for (var chip = 0; chip < 2; chip++)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                AddRow(
                    DcsgRows,
                    ChannelSourceKind.Dcsg,
                    chip,
                    channel,
                    $"DCSG{chip + 1} {dcsgChannelNames[channel]}");
            }
        }

        AddRow(BeepRows, ChannelSourceKind.Beep, 0, 0, "BEEP");

        for (var channel = 0; channel < 8; channel++)
        {
            AddRow(OpmRows, ChannelSourceKind.Opm, 0, channel, $"FM ch{channel + 1}");
        }
    }

    private void AddRow(Panel targetContainer, ChannelSourceKind kind, int chipIndex, int channelIndex, string caption)
    {
        var index = rows.Count;
        var label = new TextBlock
        {
            Text = caption,
            Width = 96,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Height = 8,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = activeBarBrush,
        };
        var switchButton = new Button
        {
            MinWidth = 60,
            MinHeight = 0,
            Height = 22,
            FontSize = 10.5,
            Padding = new Thickness(6, 1),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        switchButton.Click += (_, _) => CycleSwitch(index);
        Grid.SetColumn(bar, 1);
        Grid.SetColumn(switchButton, 2);

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children = { label, bar, switchButton },
        };
        targetContainer.Children.Add(rowGrid);
        rows.Add(new ChannelRow
        {
            Kind = kind,
            ChipIndex = chipIndex,
            ChannelIndex = channelIndex,
            RowGrid = rowGrid,
            Bar = bar,
            Switch = switchButton,
        });
    }

    private void ApplyAllInitialSwitches()
    {
        for (var index = 0; index < rows.Count; index++)
        {
            UpdateSwitchVisual(index);
        }

        ApplyAllSwitchesToMachine();
    }

    private void ApplyAllSwitchesToMachine()
    {
        var dcsgCopy = settings.DcsgSwitches.ToArray();
        var beepSwitch = (DcsgChannelSwitch)settings.BeepSwitch;
        var opmCopy = settings.Ym2151Switches.ToArray();
        runner.Invoke(() =>
        {
            for (var i = 0; i < 8; i++)
            {
                machine.SetDcsgChannelSwitch(i / 4, i % 4, (DcsgChannelSwitch)dcsgCopy[i]);
                machine.SetOpmChannelSwitch(i, (DcsgChannelSwitch)opmCopy[i]);
            }

            machine.SetBeepSwitch(beepSwitch);
        });
    }

    private DcsgChannelSwitch GetSwitchSetting(ChannelRow row) => row.Kind switch
    {
        ChannelSourceKind.Dcsg => (DcsgChannelSwitch)settings.DcsgSwitches[row.ChipIndex * 4 + row.ChannelIndex],
        ChannelSourceKind.Beep => (DcsgChannelSwitch)settings.BeepSwitch,
        _ => (DcsgChannelSwitch)settings.Ym2151Switches[row.ChannelIndex],
    };

    private void SetSwitchSetting(ChannelRow row, DcsgChannelSwitch value)
    {
        switch (row.Kind)
        {
            case ChannelSourceKind.Dcsg:
                settings.DcsgSwitches[row.ChipIndex * 4 + row.ChannelIndex] = (int)value;
                break;
            case ChannelSourceKind.Beep:
                settings.BeepSwitch = (int)value;
                break;
            case ChannelSourceKind.Opm:
                settings.Ym2151Switches[row.ChannelIndex] = (int)value;
                break;
        }
    }

    private void ApplySwitchToMachine(ChannelRow row, DcsgChannelSwitch value)
    {
        switch (row.Kind)
        {
            case ChannelSourceKind.Dcsg:
                var chip = row.ChipIndex;
                var dcsgCh = row.ChannelIndex;
                runner.Invoke(() => machine.SetDcsgChannelSwitch(chip, dcsgCh, value));
                break;
            case ChannelSourceKind.Beep:
                runner.Invoke(() => machine.SetBeepSwitch(value));
                break;
            case ChannelSourceKind.Opm:
                var fmCh = row.ChannelIndex;
                runner.Invoke(() => machine.SetOpmChannelSwitch(fmCh, value));
                break;
        }
    }

    /// <summary>Cycles a channel switch: ON → SOLO → MUTE → ON.</summary>
    private void CycleSwitch(int index)
    {
        var row = rows[index];
        var next = (DcsgChannelSwitch)(((int)GetSwitchSetting(row) + 1) % 3);
        SetSwitch(index, next);
    }

    private void SetSwitch(int index, DcsgChannelSwitch value)
    {
        var row = rows[index];
        SetSwitchSetting(row, value);
        UpdateSwitchVisual(index);
        settings.Save();
        ApplySwitchToMachine(row, value);
    }

    private void UpdateSwitchVisual(int index)
    {
        var row = rows[index];
        if (row.Kind == ChannelSourceKind.Opm && !machine.OpmEnabled)
        {
            ApplyOpmDisabledVisual(row);
            return;
        }

        var value = GetSwitchSetting(row);
        row.Switch.IsEnabled = true;
        row.Switch.Content = value switch
        {
            DcsgChannelSwitch.On => "ON",
            DcsgChannelSwitch.Solo => "SOLO",
            _ => "MUTE",
        };
        row.Switch.Background = value switch
        {
            DcsgChannelSwitch.On => switchOnBrush,
            DcsgChannelSwitch.Solo => switchSoloBrush,
            _ => switchMuteBrush,
        };
        row.Switch.Foreground = Brushes.White;
        ToolTip.SetTip(row.RowGrid, null);
        ToolTip.SetTip(row.Switch, "Click to cycle ON → SOLO → MUTE (solo mutes every other channel)");
    }

    private void ApplyOpmDisabledVisual(ChannelRow row)
    {
        row.RowGrid.Opacity = 0.42;
        row.Bar.Foreground = disabledBarBrush;
        row.Bar.Value = 0;
        row.Displayed = 0f;
        row.Switch.IsEnabled = false;
        row.Switch.Content = "無効";
        row.Switch.Background = switchDisabledBrush;
        row.Switch.Foreground = Brushes.Silver;
        ToolTip.SetTip(row.RowGrid, "FM音源ボード (ACZ-8BS1MZ) が無効です。Device メニューまたは設定画面で有効化できます。");
    }

    private void UpdateOpmAvailability(bool force = false)
    {
        var opmEnabled = machine.OpmEnabled;
        if (!force && lastOpmEnabled == opmEnabled)
        {
            return;
        }

        lastOpmEnabled = opmEnabled;
        OpmDisabledBadge.IsVisible = !opmEnabled;
        OpmHeaderLabel.Opacity = opmEnabled ? 0.88 : 0.5;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Kind != ChannelSourceKind.Opm)
            {
                continue;
            }

            if (opmEnabled)
            {
                row.RowGrid.Opacity = 1.0;
                row.Bar.Foreground = activeBarBrush;
                UpdateSwitchVisual(i);
            }
            else
            {
                ApplyOpmDisabledVisual(row);
            }
        }
    }

    /// <summary>Updates the level bars: jump to the measured peak, then decay.</summary>
    private void UpdateMeters()
    {
        UpdateOpmAvailability();

        var dcsgLevels = machine.GetDcsgChannelLevels();
        var beepLevel = machine.GetBeepLevel();
        var opmLevels = machine.GetOpmChannelLevels();
        var opmEnabled = machine.OpmEnabled;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Kind == ChannelSourceKind.Opm && !opmEnabled)
            {
                continue;
            }

            var level = row.Kind switch
            {
                ChannelSourceKind.Dcsg => dcsgLevels[row.ChipIndex * 4 + row.ChannelIndex],
                ChannelSourceKind.Beep => beepLevel,
                _ => opmLevels[row.ChannelIndex],
            };
            row.Displayed = Math.Max(level, row.Displayed - meterDecayPerTick);
            row.Bar.Value = row.Displayed;
        }
    }

    private void OnAllOnClick(object? sender, RoutedEventArgs args)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            SetSwitchSetting(rows[index], DcsgChannelSwitch.On);
            UpdateSwitchVisual(index);
        }

        settings.Save();
        ApplyAllSwitchesToMachine();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs args) => Close();
}
