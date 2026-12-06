using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Mz1500.Gui;

/// <summary>
/// Unified Help and per-key customization window for MZ-1500 special keys.
/// </summary>
public partial class KeyboardMappingWindow : Window
{
    private readonly EmulatorSettings settings;
    private readonly Action? onChanged;
    private readonly List<SpecialKeyRow> rows = [];
    private int? capturingVirtualKeyCode;

    private sealed class SpecialKeyRow
    {
        public required MzSpecialKeyDescriptor Descriptor { get; init; }
        public required Border RowBorder { get; init; }
        public required TextBlock BindingText { get; init; }
        public required Button ChangeButton { get; init; }
        public required Button ResetButton { get; init; }
    }

    // parameterless constructor required by XAML runtime loader (AVLN3001)
    public KeyboardMappingWindow()
        : this(new EmulatorSettings(), null)
    {
    }

    public KeyboardMappingWindow(EmulatorSettings settings, Action? onChanged = null)
    {
        InitializeComponent();
        this.settings = settings;
        this.onChanged = onChanged;

        BuildRows();
        RefreshRows();

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => CancelCapture();
    }

    internal int RowCountForTest => rows.Count;

    internal string GetBindingLabelForTest(int mzVirtualKeyCode) =>
        rows.First(r => r.Descriptor.VirtualKeyCode == mzVirtualKeyCode).BindingText.Text ?? string.Empty;

    internal void AssignBindingForTest(int mzVirtualKeyCode, Key key, PhysicalKey physicalKey) =>
        ApplyCustomBinding(mzVirtualKeyCode, key, physicalKey);

    internal void ResetBindingForTest(int mzVirtualKeyCode) =>
        ResetSingleBinding(mzVirtualKeyCode);

    private void BuildRows()
    {
        SpecialKeyRowsPanel.Children.Clear();
        rows.Clear();

        foreach (var descriptor in KeyMap.SpecialKeysCatalog)
        {
            var mzBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x32, 0x39, 0x44)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x52, 0x5C, 0x6C)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 3),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = new TextBlock
                {
                    Text = descriptor.KeyLabel,
                    FontSize = 11.5,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };

            var helpText = new TextBlock
            {
                Text = descriptor.HelpDescription,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.86,
            };

            var bindingText = new TextBlock
            {
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var changeButton = new Button
            {
                Content = "変更",
                FontSize = 11,
                Padding = new Thickness(9, 3),
                Focusable = false,
            };
            changeButton.Click += (_, _) => ToggleCapture(descriptor.VirtualKeyCode);

            var resetButton = new Button
            {
                Content = "既定",
                FontSize = 11,
                Padding = new Thickness(9, 3),
                Focusable = false,
            };
            resetButton.Click += (_, _) => ResetSingleBinding(descriptor.VirtualKeyCode);

            var actionsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { changeButton, resetButton },
            };

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("82,*,150,126"),
                ColumnSpacing = 8,
                Children = { mzBadge, helpText, bindingText, actionsPanel },
            };
            Grid.SetColumn(mzBadge, 0);
            Grid.SetColumn(helpText, 1);
            Grid.SetColumn(bindingText, 2);
            Grid.SetColumn(actionsPanel, 3);

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 5),
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Child = rowGrid,
            };

            rows.Add(new SpecialKeyRow
            {
                Descriptor = descriptor,
                RowBorder = rowBorder,
                BindingText = bindingText,
                ChangeButton = changeButton,
                ResetButton = resetButton,
            });
            SpecialKeyRowsPanel.Children.Add(rowBorder);
        }
    }

    private void ToggleCapture(int mzVirtualKeyCode)
    {
        if (capturingVirtualKeyCode == mzVirtualKeyCode)
        {
            CancelCapture();
            return;
        }

        capturingVirtualKeyCode = mzVirtualKeyCode;
        var descriptor = KeyMap.SpecialKeysCatalog.First(d => d.VirtualKeyCode == mzVirtualKeyCode);
        CaptureHintText.Text = $"「{descriptor.KeyLabel}」に割り当てる Windows キーを押してください（Esc で中止）。";
        RefreshRows();
    }

    private void CancelCapture(string? hintMessage = null)
    {
        capturingVirtualKeyCode = null;
        CaptureHintText.Text = hintMessage
            ?? "「変更」ボタンをクリックしてから、割り当てたい Windows キーを押してください（Esc で中止）。";
        RefreshRows();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (capturingVirtualKeyCode is not { } targetVk)
        {
            if (args.Key == Key.Escape)
            {
                Close();
                args.Handled = true;
            }

            return;
        }

        args.Handled = true;
        if (args.Key == Key.Escape)
        {
            CancelCapture("割り当て変更を中止しました。");
            return;
        }

        if (args.Key is Key.F6 or Key.F7 or Key.F8 or Key.F10 or Key.F11 or Key.F12)
        {
            CancelCapture($"{args.Key} はエミュレータ操作の予約キーのため割り当てできません。別のキーでお試しください。");
            return;
        }

        if (args.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl
            || args.PhysicalKey is PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight
                or PhysicalKey.ControlLeft or PhysicalKey.ControlRight)
        {
            CancelCapture("SHIFT / CTRL 単体は修飾キー専用のため割り当てできません。別のキーでお試しください。");
            return;
        }

        ApplyCustomBinding(targetVk, args.Key, args.PhysicalKey);
    }

    private void ApplyCustomBinding(int mzVirtualKeyCode, Key key, PhysicalKey physicalKey)
    {
        var descriptor = KeyMap.SpecialKeysCatalog.First(d => d.VirtualKeyCode == mzVirtualKeyCode);
        var nextBinding = new HostKeyBinding
        {
            KeyName = key.ToString(),
            PhysicalKeyName = physicalKey.ToString(),
        };

        // Remove the same host key from any other customized special key so bindings stay unambiguous.
        var toClear = settings.SpecialKeyOverrides
            .Where(kv => kv.Key != mzVirtualKeyCode && KeyMap.MatchesHostBinding(kv.Value, key, physicalKey))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var otherVk in toClear)
        {
            settings.SpecialKeyOverrides.Remove(otherVk);
        }

        settings.SpecialKeyOverrides[mzVirtualKeyCode] = nextBinding;
        settings.Save();
        onChanged?.Invoke();

        var keyLabel = KeyMap.FormatHostKeyName(key, physicalKey);
        CancelCapture($"「{descriptor.KeyLabel}」を「{keyLabel}」に設定しました。");
    }

    private void ResetSingleBinding(int mzVirtualKeyCode)
    {
        if (settings.SpecialKeyOverrides.Remove(mzVirtualKeyCode))
        {
            settings.Save();
            onChanged?.Invoke();
        }

        var descriptor = KeyMap.SpecialKeysCatalog.First(d => d.VirtualKeyCode == mzVirtualKeyCode);
        CancelCapture($"「{descriptor.KeyLabel}」の割り当てを既定（{descriptor.DefaultDisplay}）に戻しました。");
    }

    private void OnRestoreAllDefaultsClick(object? sender, RoutedEventArgs args)
    {
        if (settings.SpecialKeyOverrides.Count > 0)
        {
            settings.SpecialKeyOverrides.Clear();
            settings.Save();
            onChanged?.Invoke();
        }

        CancelCapture("すべての特殊キー割り当てを既定値に戻しました。");
    }

    private void RefreshRows()
    {
        foreach (var row in rows)
        {
            var vk = row.Descriptor.VirtualKeyCode;
            var isCustom = settings.SpecialKeyOverrides.TryGetValue(vk, out var custom);
            var isCapturing = capturingVirtualKeyCode == vk;

            row.BindingText.Text = isCustom
                ? KeyMap.FormatHostKeyBinding(custom, row.Descriptor)
                : row.Descriptor.DefaultDisplay;
            row.BindingText.FontWeight = isCustom ? FontWeight.SemiBold : FontWeight.Normal;
            row.BindingText.Opacity = isCustom ? 1.0 : 0.78;

            row.ChangeButton.Content = isCapturing ? "待機中" : "変更";
            row.ResetButton.IsEnabled = isCustom;
            row.RowBorder.BorderBrush = isCapturing
                ? new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8))
                : Brushes.Transparent;
            row.RowBorder.Background = isCapturing
                ? new SolidColorBrush(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8))
                : Brushes.Transparent;
        }

        RestoreAllDefaultsButton.IsEnabled = settings.SpecialKeyOverrides.Count > 0;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs args) => Close();
}
