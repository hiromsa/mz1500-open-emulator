using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mz1500.Core.Input;

namespace Mz1500.Gui;

/// <summary>
/// Dedicated window for AM7J ATARI joystick adapter settings and per-button
/// controller mappings for Port 1 and Port 2.
/// </summary>
public partial class Am7jSettingsWindow : Window
{
    private readonly EmulatorSettings settings;
    private readonly GamepadInputEngine gamepadEngine;
    private readonly Action? onChanged;
    private readonly Am7jPortSection[] portSections = new Am7jPortSection[2];
    private readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };

    private (int portIndex, Am7jButtons target, string deviceId, uint baselineMask)? capturing;
    private bool loading;

    private sealed class Am7jBindingRowUi
    {
        public required Am7jButtonDescriptor Descriptor { get; init; }
        public required Border RowBorder { get; init; }
        public required Ellipse IndicatorDot { get; init; }
        public required ComboBox ControlComboBox { get; init; }
        public required Button CaptureButton { get; init; }
        public required CheckBox RapidCheckBox { get; init; }
    }

    private sealed class Am7jPortSection
    {
        public required int PortIndex { get; init; }
        public required ComboBox SourceComboBox { get; init; }
        public required Ellipse LiveDot { get; init; }
        public required TextBlock LiveStatusText { get; init; }
        public required Dictionary<Am7jButtons, Border> LivePills { get; init; }
        public required Dictionary<Am7jButtons, Am7jBindingRowUi> Rows { get; init; }
        public required Border BindingsPanel { get; init; }
    }

    // parameterless constructor required by the XAML runtime loader (AVLN3001)
    public Am7jSettingsWindow()
        : this(new EmulatorSettings(), new GamepadInputEngine(), null)
    {
    }

    public Am7jSettingsWindow(
        EmulatorSettings settings,
        GamepadInputEngine gamepadEngine,
        Action? onChanged = null)
    {
        loading = true;
        InitializeComponent();
        this.settings = settings;
        this.gamepadEngine = gamepadEngine;
        this.onChanged = onChanged;

        portSections[0] = BuildPortSection(0, Port1HostPanel);
        portSections[1] = BuildPortSection(1, Port2HostPanel);

        previewTimer.Tick += (_, _) => UpdateLivePreview();
        Opened += (_, _) => UpdatePreviewTimer(true);
        Closed += (_, _) =>
        {
            CancelCapture();
            UpdatePreviewTimer(false);
        };

        LoadFromSettings();

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    internal ComboBox GetSourceComboBoxForTest(int portIndex) => portSections[portIndex].SourceComboBox;
    internal ComboBox GetControlComboBoxForTest(int portIndex, Am7jButtons target) => portSections[portIndex].Rows[target].ControlComboBox;
    internal CheckBox GetRapidCheckBoxForTest(int portIndex, Am7jButtons target) => portSections[portIndex].Rows[target].RapidCheckBox;

    public void LoadFromSettings()
    {
        loading = true;
        try
        {
            settings.Am7jPort1Bindings = Am7jMappingCatalog.NormalizeBindings(settings.Am7jPort1Bindings);
            settings.Am7jPort2Bindings = Am7jMappingCatalog.NormalizeBindings(settings.Am7jPort2Bindings);

            Am7jEnabledCheckBox.IsChecked = settings.Am7jEnabled;
            Am7jLinkLeftStickCheckBox.IsChecked = settings.Am7jLinkLeftStickToDirection;
            Am7jRapidFireCheckBox.IsChecked = settings.Am7jRapidFire;

            RefreshAllSourceComboBoxes();
            LoadPortBindingsToUi(0, settings.Am7jPort1Bindings);
            LoadPortBindingsToUi(1, settings.Am7jPort2Bindings);
            UpdateControlEnableStates();
        }
        finally
        {
            loading = false;
        }
    }

    private Am7jPortSection BuildPortSection(int portIndex, StackPanel hostPanel)
    {
        hostPanel.Children.Clear();

        var sourceCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        sourceCombo.SelectionChanged += (_, _) => OnPortSourceChanged(portIndex);

        var refreshBtn = new Button
        {
            Content = new IconText { IconData = MenuIcons.Reset, Text = "再検索", IconSize = 13 },
        };
        refreshBtn.Click += (_, _) =>
        {
            RefreshAllSourceComboBoxes();
            UpdateLivePreview();
        };

        var sourceRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            Children =
            {
                new TextBlock { Text = "入力ソース:", Width = 86, VerticalAlignment = VerticalAlignment.Center },
                sourceCombo,
                refreshBtn,
            },
        };
        Grid.SetColumn(sourceRow.Children[0], 0);
        Grid.SetColumn(sourceCombo, 1);
        Grid.SetColumn(refreshBtn, 2);
        hostPanel.Children.Add(sourceRow);

        // Live Monitor Banner + 8-Button Pills
        var liveDot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = InputUiHelpers.LiveDisconnectedBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var liveStatusText = new TextBlock
        {
            Text = "入力状態を確認中...",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var liveHeaderGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Children = { liveDot, liveStatusText },
        };
        Grid.SetColumn(liveDot, 0);
        Grid.SetColumn(liveStatusText, 1);

        var pills = new Dictionary<Am7jButtons, Border>();
        var pillStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
        };
        (Am7jButtons btn, string label)[] pillDefs =
        [
            (Am7jButtons.Up, "↑"),
            (Am7jButtons.Down, "↓"),
            (Am7jButtons.Left, "←"),
            (Am7jButtons.Right, "→"),
            (Am7jButtons.TriggerA, "A"),
            (Am7jButtons.TriggerB, "B"),
            (Am7jButtons.Run, "RUN"),
            (Am7jButtons.Select, "SEL"),
        ];
        foreach (var (btn, label) in pillDefs)
        {
            var pill = new Border
            {
                Background = InputUiHelpers.LiveInactivePillBgBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3),
                Child = new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                },
            };
            pills[btn] = pill;
            pillStrip.Children.Add(pill);
        }

        hostPanel.Children.Add(new Border
        {
            Background = Application.Current?.FindResource("SemiColorFill1") as IBrush,
            BorderBrush = Application.Current?.FindResource("SemiColorBorder") as IBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Child = new StackPanel { Spacing = 6, Children = { liveHeaderGrid, pillStrip } },
        });

        // Per-Button Assignment Table (8 rows)
        var tableStack = new StackPanel { Spacing = 4 };
        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("116,*,76,52,64"),
            ColumnSpacing = 8,
            Margin = new Thickness(6, 0, 6, 2),
        };
        void AddHeader(int col, string text, TextAlignment align = TextAlignment.Left)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Opacity = 0.7,
                TextAlignment = align,
            };
            Grid.SetColumn(tb, col);
            headerGrid.Children.Add(tb);
        }
        AddHeader(0, "AM7J ボタン");
        AddHeader(1, "コントローラー入力（パッドボタン毎の割り当て）");
        AddHeader(2, "ボタン取得", TextAlignment.Center);
        AddHeader(3, "連射", TextAlignment.Center);
        AddHeader(4, "キーボード", TextAlignment.Center);
        tableStack.Children.Add(headerGrid);

        var rows = new Dictionary<Am7jButtons, Am7jBindingRowUi>();
        var controlChoices = InputUiHelpers.GetControllerControlChoices();

        foreach (var descriptor in Am7jMappingCatalog.AllButtons)
        {
            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("116,*,76,52,64"),
                ColumnSpacing = 8,
            };

            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = InputUiHelpers.LiveDisconnectedBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var nameText = new TextBlock
            {
                Text = descriptor.DisplayName,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var namePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { dot, nameText },
            };
            Grid.SetColumn(namePanel, 0);

            var controlCombo = new ComboBox
            {
                ItemsSource = controlChoices,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MaxDropDownHeight = 280,
                FontSize = 12,
            };
            controlCombo.SelectionChanged += (_, _) => OnBindingRowEdited(portIndex, descriptor.Target);
            Grid.SetColumn(controlCombo, 1);

            var captureBtn = new Button
            {
                Content = "取得",
                FontSize = 11,
                Padding = new Thickness(4, 2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            captureBtn.Click += (_, _) => ToggleControllerCapture(portIndex, descriptor.Target);
            Grid.SetColumn(captureBtn, 2);

            var rapidCheck = new CheckBox
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(rapidCheck, "押し続けている間、設定速度で連射します");
            rapidCheck.IsCheckedChanged += (_, _) => OnBindingRowEdited(portIndex, descriptor.Target);
            Grid.SetColumn(rapidCheck, 3);

            var kbHint = new TextBlock
            {
                Text = descriptor.KeyboardHint,
                FontSize = 11.5,
                Opacity = 0.7,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(kbHint, 4);

            rowGrid.Children.Add(namePanel);
            rowGrid.Children.Add(controlCombo);
            rowGrid.Children.Add(captureBtn);
            rowGrid.Children.Add(rapidCheck);
            rowGrid.Children.Add(kbHint);

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 3),
                Background = Brushes.Transparent,
                Child = rowGrid,
            };

            rows[descriptor.Target] = new Am7jBindingRowUi
            {
                Descriptor = descriptor,
                RowBorder = rowBorder,
                IndicatorDot = dot,
                ControlComboBox = controlCombo,
                CaptureButton = captureBtn,
                RapidCheckBox = rapidCheck,
            };
            tableStack.Children.Add(rowBorder);
        }

        var bindingsBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4),
            Child = tableStack,
        };
        hostPanel.Children.Add(bindingsBorder);

        var resetBtn = new Button
        {
            Content = new IconText { IconData = MenuIcons.Reset, Text = $"ポート {portIndex + 1} を既定割り当てに戻す", IconSize = 13 },
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        resetBtn.Click += (_, _) => ResetPortBindings(portIndex);
        hostPanel.Children.Add(resetBtn);

        return new Am7jPortSection
        {
            PortIndex = portIndex,
            SourceComboBox = sourceCombo,
            LiveDot = liveDot,
            LiveStatusText = liveStatusText,
            LivePills = pills,
            Rows = rows,
            BindingsPanel = bindingsBorder,
        };
    }

    private void RefreshAllSourceComboBoxes()
    {
        var previousLoading = loading;
        loading = true;
        try
        {
            var connected = gamepadEngine.EnumerateConnectedDevices();
            PopulatePortSourceComboBox(0, settings.Am7jPort1Source, WindowsGamepadReader.AutoDeviceId, connected);
            PopulatePortSourceComboBox(1, settings.Am7jPort2Source, GamepadInputEngine.Am7jDisabledSource, connected);
        }
        finally
        {
            loading = previousLoading;
        }
    }

    private void PopulatePortSourceComboBox(
        int portIndex,
        string storedSource,
        string fallbackSource,
        IReadOnlyList<GamepadDeviceDescriptor> connectedDevices)
    {
        var targetId = GamepadInputEngine.NormalizeAm7jSource(storedSource, fallbackSource);
        List<GamepadDeviceChoice> leading =
        [
            new(GamepadInputEngine.Am7jDisabledSource, "使用しない (未接続)"),
            new(WindowsGamepadReader.AutoDeviceId, "自動 (接続中のコントローラー)"),
            new(GamepadInputEngine.Am7jKeyboardSource, "キーボード (矢印 + Z/X, A=SEL, S=RUN)"),
        ];

        InputUiHelpers.PopulateDeviceComboBox(portSections[portIndex].SourceComboBox, leading, connectedDevices, targetId);
    }

    private void LoadPortBindingsToUi(int portIndex, List<Am7jButtonBinding> bindings)
    {
        var rows = portSections[portIndex].Rows;
        foreach (var binding in bindings)
        {
            if (rows.TryGetValue(binding.Target, out var row))
            {
                row.ControlComboBox.SelectedIndex = InputUiHelpers.IndexOfControllerControl(binding.Control);
                row.RapidCheckBox.IsChecked = binding.RapidFire;
            }
        }
    }

    private void UpdateControlEnableStates()
    {
        var enabled = Am7jEnabledCheckBox.IsChecked == true;
        Am7jCommonOptionsGrid.IsEnabled = enabled;
        PortTabControl.IsEnabled = enabled;

        for (var i = 0; i < portSections.Length; i++)
        {
            var sourceId = GetSelectedSourceId(i);
            var isControllerSource =
                !string.Equals(sourceId, GamepadInputEngine.Am7jDisabledSource, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(sourceId, GamepadInputEngine.Am7jKeyboardSource, StringComparison.OrdinalIgnoreCase);

            portSections[i].BindingsPanel.IsEnabled = enabled && isControllerSource;
            portSections[i].BindingsPanel.Opacity = (enabled && isControllerSource) ? 1.0 : 0.48;
        }
    }

    private string GetSelectedSourceId(int portIndex)
    {
        if (portSections[portIndex].SourceComboBox.SelectedItem is GamepadDeviceChoice choice)
        {
            return choice.Id;
        }

        return portIndex == 0 ? WindowsGamepadReader.AutoDeviceId : GamepadInputEngine.Am7jDisabledSource;
    }

    private List<Am7jButtonBinding> GetPortBindingsList(int portIndex) =>
        portIndex == 0 ? settings.Am7jPort1Bindings : settings.Am7jPort2Bindings;

    private void OnGlobalOptionsChanged(object? sender, RoutedEventArgs args)
    {
        UpdateControlEnableStates();
        if (loading)
        {
            return;
        }

        settings.Am7jEnabled = Am7jEnabledCheckBox.IsChecked == true;
        settings.Am7jLinkLeftStickToDirection = Am7jLinkLeftStickCheckBox.IsChecked == true;
        settings.Am7jRapidFire = Am7jRapidFireCheckBox.IsChecked == true;
        SaveAndApply();
    }

    private void OnPortSourceChanged(int portIndex)
    {
        UpdateControlEnableStates();
        if (loading)
        {
            return;
        }

        CancelCapture();
        var id = GetSelectedSourceId(portIndex);
        if (portIndex == 0)
        {
            settings.Am7jPort1Source = id;
        }
        else
        {
            settings.Am7jPort2Source = id;
        }

        SaveAndApply();
        UpdateLivePreview();
    }

    private void OnBindingRowEdited(int portIndex, Am7jButtons target)
    {
        if (loading || !portSections[portIndex].Rows.TryGetValue(target, out var row))
        {
            return;
        }

        var list = GetPortBindingsList(portIndex);
        var binding = list.FirstOrDefault(b => b.Target == target);
        if (binding is null)
        {
            binding = new Am7jButtonBinding { Target = target };
            list.Add(binding);
        }

        var choice = row.ControlComboBox.SelectedItem as ControllerControlChoice;
        binding.Control = choice?.Control;
        binding.RapidFire = row.RapidCheckBox.IsChecked == true;
        SaveAndApply();
    }

    private void ResetPortBindings(int portIndex)
    {
        CancelCapture();
        var defaults = Am7jMappingCatalog.CreateDefaultBindings();
        if (portIndex == 0)
        {
            settings.Am7jPort1Bindings = defaults;
        }
        else
        {
            settings.Am7jPort2Bindings = defaults;
        }

        var previousLoading = loading;
        loading = true;
        try
        {
            LoadPortBindingsToUi(portIndex, defaults);
        }
        finally
        {
            loading = previousLoading;
        }

        SaveAndApply();
    }

    private void ToggleControllerCapture(int portIndex, Am7jButtons target)
    {
        if (capturing is { } current && current.portIndex == portIndex && current.target == target)
        {
            CancelCapture();
            return;
        }

        CancelCapture();

        var sourceId = GetSelectedSourceId(portIndex);
        if (string.Equals(sourceId, GamepadInputEngine.Am7jDisabledSource, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(sourceId, GamepadInputEngine.Am7jKeyboardSource, StringComparison.OrdinalIgnoreCase))
        {
            sourceId = WindowsGamepadReader.AutoDeviceId;
        }

        var deadzone = Math.Clamp(settings.GamepadDeadzonePercent, 10, 70) / 100.0;
        var snap = gamepadEngine.ReadPreviewSnapshot(sourceId, deadzone);
        if (!snap.IsConnected)
        {
            portSections[portIndex].LiveStatusText.Text =
                "コントローラーが未接続のためボタン取得できません（ドロップダウンから選択できます）";
            return;
        }

        capturing = (portIndex, target, sourceId, snap.PressedMask);
        if (portSections[portIndex].Rows.TryGetValue(target, out var row))
        {
            row.CaptureButton.Content = "入力待ち...";
            portSections[portIndex].LiveStatusText.Text =
                $"「{row.Descriptor.DisplayName}」に割り当てるコントローラーのボタン／方向を押してください（Esc で中止）";
        }
    }

    private void CancelCapture()
    {
        if (capturing is { } prev && portSections[prev.portIndex].Rows.TryGetValue(prev.target, out var row))
        {
            row.CaptureButton.Content = "取得";
        }

        capturing = null;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            if (capturing.HasValue)
            {
                CancelCapture();
                args.Handled = true;
                return;
            }

            Close();
            args.Handled = true;
        }
    }

    private void OnPortTabChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (args.Source == PortTabControl && !loading)
        {
            CancelCapture();
            UpdateLivePreview();
        }
    }

    private void UpdatePreviewTimer(bool active)
    {
        if (active && !previewTimer.IsEnabled)
        {
            UpdateLivePreview();
            previewTimer.Start();
        }
        else if (!active && previewTimer.IsEnabled)
        {
            previewTimer.Stop();
        }
    }

    private void UpdateLivePreview()
    {
        var deadzone = Math.Clamp(settings.GamepadDeadzonePercent, 10, 70) / 100.0;
        var rapidHz = Math.Clamp(settings.GamepadRapidFireHz, 5, 30);

        if (capturing is { } cap)
        {
            var capSnap = gamepadEngine.ReadPreviewSnapshot(cap.deviceId, deadzone);
            if (capSnap.IsConnected)
            {
                var newlyPressed = capSnap.PressedMask & ~cap.baselineMask;
                if (newlyPressed != 0)
                {
                    var bitIndex = BitOperations.TrailingZeroCount(newlyPressed);
                    if (bitIndex < 28)
                    {
                        var detectedControl = (GamepadControl)bitIndex;
                        ApplyCapturedControl(cap.portIndex, cap.target, detectedControl);
                        CancelCapture();
                    }
                }
                else
                {
                    capturing = cap with { baselineMask = cap.baselineMask & capSnap.PressedMask };
                }
            }
        }

        var activePort = Math.Clamp(PortTabControl.SelectedIndex, 0, 1);
        var section = portSections[activePort];
        var sourceId = GetSelectedSourceId(activePort);

        Am7jButtons resolved = Am7jButtons.None;
        GamepadSnapshot previewSnap = GamepadSnapshot.Disconnected;

        if (string.Equals(sourceId, GamepadInputEngine.Am7jDisabledSource, StringComparison.OrdinalIgnoreCase))
        {
            section.LiveDot.Fill = InputUiHelpers.LiveDisconnectedBrush;
            section.LiveStatusText.Text = "このポートは「使用しない (未接続)」に設定されています";
        }
        else if (string.Equals(sourceId, GamepadInputEngine.Am7jKeyboardSource, StringComparison.OrdinalIgnoreCase))
        {
            section.LiveDot.Fill = InputUiHelpers.LiveConnectedBrush;
            section.LiveStatusText.Text = "キーボード入力モード（矢印キー / Z / X / A / S）— 実行画面側で操作できます";
        }
        else
        {
            previewSnap = gamepadEngine.ReadPreviewSnapshot(sourceId, deadzone);
            if (previewSnap.IsConnected)
            {
                var frame = Environment.TickCount64 / 16;
                resolved = gamepadEngine.PreviewAm7jFromSnapshot(
                    activePort,
                    previewSnap,
                    GetPortBindingsList(activePort),
                    frame,
                    rapidHz,
                    settings.Am7jRapidFire,
                    settings.Am7jLinkLeftStickToDirection);

                if (!capturing.HasValue)
                {
                    section.LiveDot.Fill = InputUiHelpers.LiveConnectedBrush;
                    section.LiveStatusText.Text = $"接続中: {previewSnap.DeviceName}  |  コントローラーを押して割り当て・テストできます";
                }
            }
            else
            {
                section.LiveDot.Fill = InputUiHelpers.LiveDisconnectedBrush;
                if (!capturing.HasValue)
                {
                    section.LiveStatusText.Text = "コントローラー未接続（Windows に接続すると入力テスト・ボタン取得ができます）";
                }
            }
        }

        foreach (var (btn, pill) in section.LivePills)
        {
            pill.Background = resolved.HasFlag(btn)
                ? InputUiHelpers.LiveActivePillBgBrush
                : InputUiHelpers.LiveInactivePillBgBrush;
        }

        foreach (var (target, row) in section.Rows)
        {
            var isTargetPressed = resolved.HasFlag(target);
            row.IndicatorDot.Fill = isTargetPressed ? InputUiHelpers.LiveConnectedBrush : InputUiHelpers.LiveDisconnectedBrush;
            row.RowBorder.Background = isTargetPressed ? InputUiHelpers.LiveRowHighlightBrush : Brushes.Transparent;
        }
    }

    private void ApplyCapturedControl(int portIndex, Am7jButtons target, GamepadControl control)
    {
        var list = GetPortBindingsList(portIndex);
        var binding = list.FirstOrDefault(b => b.Target == target);
        if (binding is null)
        {
            binding = new Am7jButtonBinding { Target = target };
            list.Add(binding);
        }

        binding.Control = control;

        if (portSections[portIndex].Rows.TryGetValue(target, out var row))
        {
            var previousLoading = loading;
            loading = true;
            try
            {
                row.ControlComboBox.SelectedIndex = InputUiHelpers.IndexOfControllerControl(control);
            }
            finally
            {
                loading = previousLoading;
            }
        }

        SaveAndApply();
    }

    private void SaveAndApply()
    {
        settings.Save();
        onChanged?.Invoke();
    }

    private void OnOpenReferenceClick(object? sender, RoutedEventArgs args) =>
        InputUiHelpers.OpenExternalUrl("http://www.maroon.dti.ne.jp/youkan/mz700/joy_am7j.html");

    private void OnCloseClick(object? sender, RoutedEventArgs args) => Close();
}
