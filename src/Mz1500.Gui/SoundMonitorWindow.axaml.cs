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
/// Sound monitor window: per channel Solo / ON / Mute switches and peak level
/// bars for the eight DCSG channels (both SN76489AN chips), for sound debugging.
/// </summary>
public partial class SoundMonitorWindow : Window
{
    private static readonly string[] channelNames = ["T1", "T2", "T3", "Noise"];
    private static readonly IBrush switchOnBrush = new SolidColorBrush(Color.FromRgb(0x2D, 0x60, 0x2D));
    private static readonly IBrush switchSoloBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0x86, 0x00));
    private static readonly IBrush switchMuteBrush = new SolidColorBrush(Color.FromRgb(0x8B, 0x2A, 0x2A));
    private const float meterDecayPerTick = 0.03f; // a full bar decays in about one second

    private readonly EmulatorSettings settings;
    private readonly EmulatorRunner runner;
    private readonly Mz1500Machine machine;
    private readonly DispatcherTimer meterTimer;
    private readonly List<ChannelRow> rows = [];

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
        for (var index = 0; index < rows.Count; index++)
        {
            UpdateSwitchVisual(index);
            var chip = index / 4;
            var channel = index % 4;
            var value = (DcsgChannelSwitch)settings.DcsgSwitches[index];
            runner.Invoke(() => machine.SetDcsgChannelSwitch(chip, channel, value));
        }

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

    /// <summary>Builds the eight channel rows (label / level bar / switch button).</summary>
    private void BuildRows()
    {
        for (var chip = 0; chip < 2; chip++)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                var index = rows.Count;
                var label = new TextBlock
                {
                    Text = $"DCSG{chip + 1} {channelNames[channel]}",
                    Width = 92,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var bar = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 1,
                    Height = 10,
                    Margin = new Thickness(0, 4, 12, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43)),
                };
                var switchButton = new Button
                {
                    MinWidth = 64,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Brushes.White,
                    Margin = new Thickness(0, 2, 0, 2),
                };
                switchButton.Click += (_, _) => CycleSwitch(index);
                Grid.SetColumn(bar, 1);
                Grid.SetColumn(switchButton, 2);
                Rows.Children.Add(new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    Children = { label, bar, switchButton },
                });
                rows.Add(new ChannelRow { Bar = bar, Switch = switchButton });
            }
        }
    }

    private sealed class ChannelRow
    {
        public ProgressBar Bar = null!;
        public Button Switch = null!;
        public float Displayed;
    }

    /// <summary>Cycles a channel switch: ON → SOLO → MUTE → ON.</summary>
    private void CycleSwitch(int index) =>
        SetSwitch(index, (DcsgChannelSwitch)(((int)(DcsgChannelSwitch)settings.DcsgSwitches[index] + 1) % 3));

    private void SetSwitch(int index, DcsgChannelSwitch value)
    {
        settings.DcsgSwitches[index] = (int)value;
        UpdateSwitchVisual(index);
        settings.Save();
        runner.Invoke(() => machine.SetDcsgChannelSwitch(index / 4, index % 4, value));
    }

    private void UpdateSwitchVisual(int index)
    {
        var value = (DcsgChannelSwitch)settings.DcsgSwitches[index];
        rows[index].Switch.Content = value switch
        {
            DcsgChannelSwitch.On => "ON",
            DcsgChannelSwitch.Solo => "SOLO",
            _ => "MUTE",
        };
        rows[index].Switch.Background = value switch
        {
            DcsgChannelSwitch.On => switchOnBrush,
            DcsgChannelSwitch.Solo => switchSoloBrush,
            _ => switchMuteBrush,
        };
        ToolTip.SetTip(rows[index].Switch, "Click to cycle ON → SOLO → MUTE (solo mutes every other channel)");
    }

    /// <summary>Updates the level bars: jump to the measured peak, then decay.</summary>
    private void UpdateMeters()
    {
        var levels = machine.GetDcsgChannelLevels();
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Displayed = Math.Max(levels[i], rows[i].Displayed - meterDecayPerTick);
            rows[i].Bar.Value = rows[i].Displayed;
        }
    }

    private void OnAllOnClick(object? sender, RoutedEventArgs args)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            SetSwitch(index, DcsgChannelSwitch.On);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs args) => Close();
}