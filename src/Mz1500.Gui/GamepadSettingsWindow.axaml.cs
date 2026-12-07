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
/// Dedicated window for controller-to-keyboard / host-action profile management.
/// </summary>
public partial class GamepadSettingsWindow : Window
{
    private readonly EmulatorSettings settings;
    private readonly GamepadInputEngine gamepadEngine;
    private readonly Action? onChanged;
    private readonly Dictionary<GamepadControl, GamepadBindingRowUi> gamepadRows = new();
    private readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private GamepadControl? capturingControl;
    private Key suppressNextKeyUp = Key.None;
    private bool controlsInitialized;
    private bool loading;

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

    // parameterless constructor required by the XAML runtime loader (AVLN3001)
    public GamepadSettingsWindow()
        : this(new EmulatorSettings(), new GamepadInputEngine(), null)
    {
    }

    public GamepadSettingsWindow(
        EmulatorSettings settings,
        GamepadInputEngine gamepadEngine,
        Action? onChanged = null)
    {
        loading = true;
        InitializeComponent();
        this.settings = settings;
        this.gamepadEngine = gamepadEngine;
        this.onChanged = onChanged;
        controlsInitialized = true;

        BuildGamepadBindingRows();
        previewTimer.Tick += (_, _) => UpdateGamepadLiveMonitor();
        Opened += (_, _) => UpdatePreviewTimer(true);
        Closed += (_, _) =>
        {
            StopKeyCapture();
            UpdatePreviewTimer(false);
        };

        LoadFromSettings();

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel);
    }

    internal bool IsCapturingKey => capturingControl.HasValue;
    internal Button GetCaptureButtonForTest(GamepadControl control) => gamepadRows[control].CaptureButton;
    internal ComboBox GetKeyComboBoxForTest(GamepadControl control) => gamepadRows[control].KeyComboBox;

    public void LoadFromSettings()
    {
        loading = true;
        try
        {
            settings.EnsureGamepadProfilesPopulated();
            GamepadEnabledCheckBox.IsChecked = settings.GamepadEnabled;
            GamepadAllowBackgroundCheckBox.IsChecked = settings.GamepadAllowBackgroundInput;
            GamepadDeadzoneSlider.Value = Math.Clamp(settings.GamepadDeadzonePercent, 10, 70);
            GamepadRapidFireSlider.Value = Math.Clamp(settings.GamepadRapidFireHz, 5, 30);
            RefreshGamepadDeviceComboBox();
            RefreshGamepadProfileComboBox();
            LoadActiveGamepadProfileToRows();
            UpdateGamepadLabelsAndStates();
        }
        finally
        {
            loading = false;
        }
    }

    private void UpdatePreviewTimer(bool active)
    {
        if (active && !previewTimer.IsEnabled)
        {
            UpdateGamepadLiveMonitor();
            previewTimer.Start();
        }
        else if (!active && previewTimer.IsEnabled)
        {
            previewTimer.Stop();
        }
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

            var resolvedVk = InputUiHelpers.ResolvePhysicalVirtualKey(args.Key, args.KeySymbol, args.PhysicalKey);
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
                ColumnDefinitions = new ColumnDefinitions("200,*,68,54,50"),
                ColumnSpacing = 6,
            };

            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = InputUiHelpers.LiveDisconnectedBrush,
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
            var connected = gamepadEngine.EnumerateConnectedDevices();
            var targetId = string.IsNullOrWhiteSpace(settings.GamepadDeviceId)
                ? WindowsGamepadReader.AutoDeviceId
                : settings.GamepadDeviceId;

            InputUiHelpers.PopulateDeviceComboBox(
                GamepadDeviceComboBox,
                [new GamepadDeviceChoice(WindowsGamepadReader.AutoDeviceId, "自動 (接続中のコントローラーを優先選択)")],
                connected,
                targetId);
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
        SaveAndApply();
    }

    private void OnGamepadDeviceSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (loading || GamepadDeviceComboBox.SelectedItem is not GamepadDeviceChoice choice)
        {
            return;
        }

        settings.GamepadDeviceId = choice.Id;
        SaveAndApply();
        UpdateGamepadLiveMonitor();
    }

    private void OnRefreshGamepadsClick(object? sender, RoutedEventArgs args)
    {
        RefreshGamepadDeviceComboBox();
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
        SaveAndApply();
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
        SaveAndApply();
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
        SaveAndApply();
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
        SaveAndApply();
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
        SaveAndApply();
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
        SaveAndApply();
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
        SaveAndApply();
    }

    private void OnRestoreDefaultProfilesClick(object? sender, RoutedEventArgs args)
    {
        StopKeyCapture();
        settings.GamepadProfiles = GamepadProfile.CreateDefaultProfiles();
        settings.ActiveGamepadProfileName = settings.GamepadProfiles[0].Name;
        RefreshGamepadProfileComboBox();
        LoadActiveGamepadProfileToRows();
        UpdateGamepadLabelsAndStates();
        SaveAndApply();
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

    private void SaveAndApply()
    {
        settings.Save();
        onChanged?.Invoke();
    }

    private void UpdateGamepadLiveMonitor()
    {
        var deadzone = Math.Clamp(settings.GamepadDeadzonePercent, 10, 70) / 100.0;
        var snapshot = gamepadEngine.ReadPreviewSnapshot(settings.GamepadDeviceId, deadzone);

        var pressedLabels = new List<string>();
        foreach (var (control, row) in gamepadRows)
        {
            var pressed = snapshot.IsConnected && snapshot.IsPressed(control);
            row.IndicatorDot.Fill = pressed ? InputUiHelpers.LiveConnectedBrush : InputUiHelpers.LiveDisconnectedBrush;
            row.RowBorder.Background = pressed ? InputUiHelpers.LiveRowHighlightBrush : Brushes.Transparent;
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
            GamepadLiveDot.Fill = InputUiHelpers.LiveDisconnectedBrush;
            GamepadLiveStatusText.Text = "未接続（Windows にゲームコントローラーを接続するとここで入力テストできます）";
            return;
        }

        GamepadLiveDot.Fill = InputUiHelpers.LiveConnectedBrush;
        GamepadLiveStatusText.Text = pressedLabels.Count > 0
            ? $"接続中: {snapshot.DeviceName}  |  押下中: {string.Join(", ", pressedLabels)}"
            : $"接続中: {snapshot.DeviceName}  |  ボタンや十字キーを押してテストできます";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs args) => Close();
}
