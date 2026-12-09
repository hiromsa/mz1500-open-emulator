using System.IO;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Mz1500.Core.Input;
using Mz1500.Core.Sound;

namespace Mz1500.Gui;

public partial class MainWindow
{
    // --- Responsive menu bar (full -> compact icons -> overflow) -----------

    private readonly List<MenuItem> primaryTopMenus = [];
    private readonly List<double> fullMenuWidths = [];
    private readonly List<double> compactMenuWidths = [];
    private bool menuWidthsMeasured;
    private bool? lastCompactMenuMode;
    private int lastVisibleMenuCount = -1;

    private void InitializeResponsiveMenu()
    {
        primaryTopMenus.Clear();
        foreach (var item in MainMenu.Items)
        {
            if (item is MenuItem menuItem && !ReferenceEquals(menuItem, OverflowMenuItem))
            {
                primaryTopMenus.Add(menuItem);
            }
        }

        foreach (var item in primaryTopMenus)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.Property == MenuItem.IsSubMenuOpenProperty && !item.IsSubMenuOpen)
                {
                    UpdateResponsiveMenuLayout();
                }
            };
        }

        OverflowMenuItem.PropertyChanged += (_, e) =>
        {
            if (e.Property == MenuItem.IsSubMenuOpenProperty && !OverflowMenuItem.IsSubMenuOpen)
            {
                UpdateResponsiveMenuLayout();
                ScheduleFullscreenMenuHideIfOutside();
            }
        };
        foreach (var item in primaryTopMenus)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.Property == MenuItem.IsSubMenuOpenProperty && !item.IsSubMenuOpen)
                {
                    ScheduleFullscreenMenuHideIfOutside();
                }
            };
        }

        MainMenu.Loaded += (_, _) => UpdateResponsiveMenuLayout();
        MainMenu.SizeChanged += (_, _) => UpdateResponsiveMenuLayout();
        InitializeFullscreenHoverMenu();
    }

    // --- Fullscreen hover slide-down menu ----------------------------------

    private readonly DispatcherTimer fullscreenMenuHideTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private TranslateTransform? menuTranslateTransform;
    private bool isFullscreenMenuShown = true;
    private double lastPointerY = 9999;

    private void InitializeFullscreenHoverMenu()
    {
        menuTranslateTransform = MainMenu.RenderTransform as TranslateTransform ?? new TranslateTransform();
        MainMenu.RenderTransform = menuTranslateTransform;

        fullscreenMenuHideTimer.Tick += (_, _) =>
        {
            fullscreenMenuHideTimer.Stop();
            if (WindowState == WindowState.FullScreen && !IsAnyTopMenuOpen() && lastPointerY > GetMenuTriggerBottomY())
            {
                SetFullscreenMenuShown(false, animate: true);
            }
        };

        AddHandler(PointerMovedEvent, OnWindowPointerMovedForMenu, RoutingStrategies.Tunnel);
        PointerExited += (_, _) =>
        {
            if (WindowState == WindowState.FullScreen && isFullscreenMenuShown && !IsAnyTopMenuOpen())
            {
                fullscreenMenuHideTimer.Start();
            }
        };
    }

    private void OnEnteredFullscreenOverlay()
    {
        Grid.SetRow(ScreenBorder, 0);
        Grid.SetRowSpan(ScreenBorder, 3);
        MainMenu.Background = ResolveFullscreenOverlayBackground();
        MainMenu.Classes.Add("fullscreen-overlay");
        MainMenu.IsVisible = true;
        EnableFullscreenMenuTransitions(true);
        SetFullscreenMenuShown(false, animate: false);
    }

    private void OnExitedFullscreenOverlay()
    {
        fullscreenMenuHideTimer.Stop();
        EnableFullscreenMenuTransitions(false);
        SetFullscreenMenuShown(true, animate: false);
        MainMenu.Classes.Remove("fullscreen-overlay");
        MainMenu.ClearValue(BackgroundProperty);
        MainMenu.IsVisible = true;
        Grid.SetRow(ScreenBorder, 1);
        Grid.SetRowSpan(ScreenBorder, 1);
    }

    private IBrush ResolveFullscreenOverlayBackground()
    {
        if (Background is ISolidColorBrush solid)
        {
            return new SolidColorBrush(Color.FromArgb(242, solid.Color.R, solid.Color.G, solid.Color.B));
        }

        return ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light
            ? new SolidColorBrush(Color.FromArgb(242, 245, 246, 248))
            : new SolidColorBrush(Color.FromArgb(242, 24, 25, 28));
    }

    private void EnableFullscreenMenuTransitions(bool enable)
    {
        if (!enable)
        {
            MainMenu.Transitions = null;
            if (menuTranslateTransform is not null)
            {
                menuTranslateTransform.Transitions = null;
            }

            return;
        }

        var duration = TimeSpan.FromMilliseconds(180);
        var easing = new CubicEaseOut();
        MainMenu.Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = easing },
        ];
        if (menuTranslateTransform is not null)
        {
            menuTranslateTransform.Transitions =
            [
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = duration, Easing = easing },
            ];
        }
    }

    private void OnWindowPointerMovedForMenu(object? sender, PointerEventArgs args)
    {
        if (WindowState != WindowState.FullScreen)
        {
            return;
        }

        var y = args.GetPosition(this).Y;
        lastPointerY = y;

        if (!isFullscreenMenuShown)
        {
            if (y <= 10)
            {
                fullscreenMenuHideTimer.Stop();
                SetFullscreenMenuShown(true, animate: true);
            }

            return;
        }

        if (y <= GetMenuTriggerBottomY() || IsAnyTopMenuOpen())
        {
            fullscreenMenuHideTimer.Stop();
        }
        else if (!fullscreenMenuHideTimer.IsEnabled)
        {
            fullscreenMenuHideTimer.Start();
        }
    }

    private void ScheduleFullscreenMenuHideIfOutside()
    {
        if (WindowState == WindowState.FullScreen &&
            isFullscreenMenuShown &&
            !IsAnyTopMenuOpen() &&
            lastPointerY > GetMenuTriggerBottomY())
        {
            fullscreenMenuHideTimer.Start();
        }
    }

    private bool IsAnyTopMenuOpen() =>
        OverflowMenuItem.IsSubMenuOpen || primaryTopMenus.Any(m => m.IsSubMenuOpen);

    private double GetMenuTriggerBottomY() => Math.Max(30.0, MainMenu.Bounds.Height) + 10.0;

    private void SetFullscreenMenuShown(bool show, bool animate)
    {
        isFullscreenMenuShown = show;
        if (!animate)
        {
            EnableFullscreenMenuTransitions(false);
        }

        var hiddenY = -(Math.Max(32.0, MainMenu.Bounds.Height) + 6.0);
        if (menuTranslateTransform is not null)
        {
            menuTranslateTransform.Y = show ? 0.0 : hiddenY;
        }

        MainMenu.Opacity = show ? 1.0 : 0.0;
        MainMenu.IsHitTestVisible = show;

        if (!animate && WindowState == WindowState.FullScreen)
        {
            EnableFullscreenMenuTransitions(true);
        }
    }

    private const double CompactMenuItemWidth = 26.0;
    private const double OverflowMenuItemReserve = 30.0;

    private void EnsureMenuWidthsMeasured()
    {
        if (menuWidthsMeasured || primaryTopMenus.Count == 0)
        {
            return;
        }

        menuWidthsMeasured = true;
        fullMenuWidths.Clear();
        compactMenuWidths.Clear();

        var infinity = new Size(double.PositiveInfinity, double.PositiveInfinity);

        foreach (var item in primaryTopMenus)
        {
            var headerWidth = 56.0;
            if (item.Header is TopMenuTitle title)
            {
                title.ShowLabel = true;
                title.InvalidateMeasure();
                title.Measure(infinity);
                headerWidth = Math.Ceiling(title.DesiredSize.Width);
            }

            // Full item width = header content + horizontal padding (7+7=14) + safety margin (4)
            fullMenuWidths.Add(headerWidth + 18.0);
            // Compact icon-only width = 13px icon + compact padding (4+4=8) + safety margin (5)
            compactMenuWidths.Add(CompactMenuItemWidth);
        }
    }

    private void UpdateResponsiveMenuLayout()
    {
        var availableWidth = MainMenu.Bounds.Width;
        if (availableWidth <= 0 || primaryTopMenus.Count == 0)
        {
            return;
        }

        // Avoid shuffling items while a dropdown is actively open
        if (OverflowMenuItem.IsSubMenuOpen || primaryTopMenus.Any(m => m.IsSubMenuOpen))
        {
            return;
        }

        EnsureMenuWidthsMeasured();

        var totalFullWidth = fullMenuWidths.Sum();
        var totalCompactWidth = compactMenuWidths.Sum();

        bool targetCompact;
        int targetVisibleCount;

        if (availableWidth >= totalFullWidth + 8)
        {
            targetCompact = false;
            targetVisibleCount = primaryTopMenus.Count;
        }
        else if (availableWidth >= totalCompactWidth + 8)
        {
            targetCompact = true;
            targetVisibleCount = primaryTopMenus.Count;
        }
        else
        {
            targetCompact = true;
            var budget = Math.Max(0, availableWidth - OverflowMenuItemReserve);
            var used = 0.0;
            targetVisibleCount = 0;
            for (var i = 0; i < compactMenuWidths.Count; i++)
            {
                if (used + compactMenuWidths[i] > budget)
                {
                    break;
                }

                used += compactMenuWidths[i];
                targetVisibleCount++;
            }
        }

        if (lastCompactMenuMode == targetCompact && lastVisibleMenuCount == targetVisibleCount)
        {
            return;
        }

        lastCompactMenuMode = targetCompact;
        lastVisibleMenuCount = targetVisibleCount;

        if (targetCompact)
        {
            MainMenu.Classes.Add("compact");
        }
        else
        {
            MainMenu.Classes.Remove("compact");
        }

        OverflowMenuItem.Items.Clear();
        for (var i = MainMenu.Items.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(MainMenu.Items[i], OverflowMenuItem))
            {
                MainMenu.Items.RemoveAt(i);
            }
        }

        var insertIndex = 0;
        for (var i = 0; i < primaryTopMenus.Count; i++)
        {
            var item = primaryTopMenus[i];
            var isOverflow = i >= targetVisibleCount;
            if (item.Header is TopMenuTitle title)
            {
                title.ShowLabel = !targetCompact || isOverflow;
            }

            if (isOverflow)
            {
                OverflowMenuItem.Items.Add(item);
            }
            else
            {
                MainMenu.Items.Insert(insertIndex++, item);
            }
        }

        OverflowMenuItem.IsVisible = targetVisibleCount < primaryTopMenus.Count;
    }

    // --- Machine menu extras ------------------------------------------------

    private async void OnSelectMonitorRomFolderClick(object? sender, RoutedEventArgs args)
    {
        var romDirectory = await PickFolderAsync("モニタ ROM フォルダを選択 (IPL.ROM / EXT.ROM)");
        if (romDirectory is null)
        {
            return;
        }

        settings.RomDirectory = romDirectory;
        settings.Save();
        StartWithCurrentRoms();
        RefreshSettingsWindowIfOpen();
    }

    private async void OnSelectFontRomFolderClick(object? sender, RoutedEventArgs args)
    {
        var fontDirectory = await PickFolderAsync("フォント ROM フォルダを選択 (FONT.ROM)");
        if (fontDirectory is null)
        {
            return;
        }

        settings.FontRomDirectory = fontDirectory;
        settings.Save();
        StartWithCurrentRoms();
        RefreshSettingsWindowIfOpen();
    }

    // --- Hardware menu (MZ expansion boards) --------------------------------

    private void OnHardwareMenuOpened(object? sender, RoutedEventArgs args) => RefreshHardwareMenu();

    private void RefreshHardwareMenu()
    {
        HwOpmMenuItem.IsChecked = settings.OpmEnabled;
        HwOpm4MhzMenuItem.IsChecked = settings.OpmClockReference;
        HwOpm358MhzMenuItem.IsChecked = !settings.OpmClockReference;
        HwFloppyMenuItem.IsChecked = settings.FloppyInterfaceEnabled;
        HwCmosMenuItem.IsChecked = settings.CmosRamEnabled;
        HwRamFileMenuItem.IsChecked = settings.RamFileEnabled;
    }

    private void OnToggleOpmHardwareClick(object? sender, RoutedEventArgs args)
    {
        var enabled = HwOpmMenuItem.IsChecked == true;
        settings.OpmEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.OpmEnabled = enabled);
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"ACZ-8BS1MZ YM2151 (OPM): {(enabled ? "ON" : "OFF")}";
    }

    private void OnSelectOpm4MhzClick(object? sender, RoutedEventArgs args) => SetOpmClockReference(true);

    private void OnSelectOpm358MhzClick(object? sender, RoutedEventArgs args) => SetOpmClockReference(false);

    private void SetOpmClockReference(bool useReference4Mhz)
    {
        settings.OpmClockReference = useReference4Mhz;
        settings.Save();
        var hz = useReference4Mhz ? Ym2151.ReferenceClockHz : Ym2151.StandardClockHz;
        runner.Invoke(() => machine.SetOpmChipClock(hz));
        RefreshHardwareMenu();
        RefreshSettingsWindowIfOpen();
        StatusText.Text = useReference4Mhz
            ? "YM2151 Clock: 4.00 MHz (X1 / reference)"
            : "YM2151 Clock: 3.58 MHz (NTSC standard)";
    }

    private void OnToggleFloppyHardwareClick(object? sender, RoutedEventArgs args)
    {
        var enabled = HwFloppyMenuItem.IsChecked == true;
        settings.FloppyInterfaceEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.FloppyEnabled = enabled);
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"MZ-1E05 Floppy I/F: {(enabled ? "ON" : "OFF")}";
    }

    private void OnToggleCmosHardwareClick(object? sender, RoutedEventArgs args)
    {
        var enabled = HwCmosMenuItem.IsChecked == true;
        settings.CmosRamEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.CmosRamEnabled = enabled);
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"MZ-1R12 CMOS RAM (32KB): {(enabled ? "ON" : "OFF")}";
    }

    private void OnClearCmosMenuClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(() => machine.CmosRam.Clear());
        try
        {
            var cmosPath = EmulatorSettings.GetCmosRamFilePath();
            if (File.Exists(cmosPath))
            {
                File.WriteAllBytes(cmosPath, new byte[machine.CmosRam.Memory.Length]);
            }
        }
        catch (Exception)
        {
        }

        StatusText.Text = "MZ-1R12 CMOS RAM cleared";
    }

    private void OnToggleRamFileHardwareClick(object? sender, RoutedEventArgs args)
    {
        var enabled = HwRamFileMenuItem.IsChecked == true;
        settings.RamFileEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.RamFileEnabled = enabled);
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"MZ-1R18 RAM File (64KB): {(enabled ? "ON" : "OFF")}";
    }

    private void OnClearRamFileMenuClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(machine.RamFile.Clear);
        StatusText.Text = "MZ-1R18 RAM File cleared";
    }

    // --- QD & Tape menu extras ----------------------------------------------

    private void OnQdMenuOpened(object? sender, RoutedEventArgs args)
    {
        QdFastLoadMenuItem.IsChecked = settings.QdFastLoad;
    }

    private void OnToggleQdFastLoadClick(object? sender, RoutedEventArgs args)
    {
        var enabled = QdFastLoadMenuItem.IsChecked == true;
        settings.QdFastLoad = enabled;
        settings.Save();
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"QD fast turbo I/O: {(enabled ? "ON" : "OFF")}";
    }

    private void OnTapeMenuOpened(object? sender, RoutedEventArgs args)
    {
        TapeFastLoadMenuItem.IsChecked = settings.TapeFastLoad;
        TapeAutoKeyMenuItem.IsChecked = settings.TapeAutoKeyEnabled;
        TapeMztDropMenuItem.IsChecked = settings.MztDropToTape;
        RebuildTapeHistoryMenu();
    }

    private void OnToggleTapeFastLoadClick(object? sender, RoutedEventArgs args)
    {
        var enabled = TapeFastLoadMenuItem.IsChecked == true;
        settings.TapeFastLoad = enabled;
        settings.Save();
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"Tape fast turbo load: {(enabled ? "ON" : "OFF")}";
    }

    private void OnToggleTapeAutoKeyClick(object? sender, RoutedEventArgs args)
    {
        var enabled = TapeAutoKeyMenuItem.IsChecked == true;
        settings.TapeAutoKeyEnabled = enabled;
        settings.Save();
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"Tape auto-type 'C': {(enabled ? "ON" : "OFF")}";
    }

    private void OnToggleMztDropToTapeClick(object? sender, RoutedEventArgs args)
    {
        var enabled = TapeMztDropMenuItem.IsChecked == true;
        settings.MztDropToTape = enabled;
        settings.Save();
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $".mzt drop target: {(enabled ? "Cassette Tape" : "Quick Disk")}";
    }

    // --- Input menu ---------------------------------------------------------

    private void OnInputMenuOpened(object? sender, RoutedEventArgs args)
    {
        settings.EnsureGamepadProfilesPopulated();
        GamepadEnabledMenuItem.IsChecked = settings.GamepadEnabled;

        GamepadProfileSubMenu.Items.Clear();
        var activeName = settings.GetActiveGamepadProfile().Name;
        foreach (var profile in settings.GamepadProfiles)
        {
            var profileName = profile.Name;
            var item = new MenuItem
            {
                Icon = MenuGlyphIcon.Create(MenuIcons.Input, MenuCategory.Emulator),
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = string.Equals(profileName, activeName, StringComparison.Ordinal),
                Header = new MenuHeaderLabel { Text = profileName, Category = MenuCategory.Emulator },
            };
            item.Click += (_, _) =>
            {
                settings.ActiveGamepadProfileName = profileName;
                settings.Save();
                ApplyGamepadSettings();
                RefreshSettingsWindowIfOpen();
                StatusText.Text = $"Controller profile: {profileName}";
            };
            GamepadProfileSubMenu.Items.Add(item);
        }

        var snapshot = gamepadEngine.ReadPreviewSnapshot();
        var deviceState = snapshot.IsConnected ? snapshot.DeviceName : "未接続";
        var enableLabel = settings.GamepadEnabled ? "ON" : "OFF";
        GamepadStatusMenuItem.Header = $"コントローラー: {enableLabel} ({deviceState}) | {activeName}";

        Am7jEnabledMenuItem.IsChecked = settings.Am7jEnabled;
        if (!settings.Am7jEnabled)
        {
            InputAm7jSummaryMenuItem.Header = "AM7J: OFF (通常動作)";
        }
        else
        {
            static string FormatSource(string src) => src switch
            {
                var s when string.Equals(s, GamepadInputEngine.Am7jDisabledSource, StringComparison.OrdinalIgnoreCase) => "未使用",
                var s when string.Equals(s, GamepadInputEngine.Am7jKeyboardSource, StringComparison.OrdinalIgnoreCase) => "キーボード",
                var s when string.Equals(s, WindowsGamepadReader.AutoDeviceId, StringComparison.OrdinalIgnoreCase) => "自動",
                _ => src,
            };
            var rapid = settings.Am7jRapidFire ? " | 連射: ON" : string.Empty;
            InputAm7jSummaryMenuItem.Header =
                $"AM7J: ON (1P={FormatSource(settings.Am7jPort1Source)}, 2P={FormatSource(settings.Am7jPort2Source)}{rapid})";
        }
    }

    private void OnToggleAm7jEnabledClick(object? sender, RoutedEventArgs args)
    {
        var enabled = Am7jEnabledMenuItem.IsChecked == true;
        settings.Am7jEnabled = enabled;
        settings.Save();
        ApplyGamepadSettings();
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"AM7J adapter: {(enabled ? "ON" : "OFF")}";
    }

    private void OnToggleGamepadEnabledClick(object? sender, RoutedEventArgs args)
    {
        var enabled = GamepadEnabledMenuItem.IsChecked == true;
        settings.GamepadEnabled = enabled;
        settings.Save();
        ApplyGamepadSettings();
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"Controller mapping: {(enabled ? "ON" : "OFF")}";
    }

    private void OnShowKeyboardGuideClick(object? sender, RoutedEventArgs args) =>
        OpenKeyboardMappingWindow();

    // --- Sound menu extras --------------------------------------------------

    private void OnSoundMenuOpened(object? sender, RoutedEventArgs args)
    {
        SoundRetroMenuItem.IsChecked = !settings.DcsgWavetableEnabled;
        SoundWavetableMenuItem.IsChecked = settings.DcsgWavetableEnabled;
        SoundReverbMenuItem.IsChecked = settings.ReverbEnabled;
    }

    private void OnSelectRetroDcsgClick(object? sender, RoutedEventArgs args) => SetDcsgWavetableEnabled(false);

    private void OnSelectWavetableDcsgClick(object? sender, RoutedEventArgs args) => SetDcsgWavetableEnabled(true);

    private void SetDcsgWavetableEnabled(bool enabled)
    {
        settings.DcsgWavetableEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.DcsgWavetableEnabled = enabled);
        OnSoundMenuOpened(null, new RoutedEventArgs());
        RefreshSettingsWindowIfOpen();
        StatusText.Text = enabled ? "DCSG Style: Wavetable (modern)" : "DCSG Style: Square Wave (stock)";
    }

    private void OnToggleReverbClick(object? sender, RoutedEventArgs args)
    {
        var enabled = SoundReverbMenuItem.IsChecked == true;
        settings.ReverbEnabled = enabled;
        settings.Save();
        runner.Invoke(() => machine.ReverbEnabled = enabled);
        RefreshSettingsWindowIfOpen();
        StatusText.Text = $"Master Reverb: {(enabled ? "ON" : "OFF")}";
    }

    // --- Settings tab shortcuts ---------------------------------------------

    private void OnOpenSoundSettingsClick(object? sender, RoutedEventArgs args) => OpenSettings(1);

    private void OnOpenMediaSettingsClick(object? sender, RoutedEventArgs args) => OpenSettings(2);

    private void OnOpenInputSettingsClick(object? sender, RoutedEventArgs args) => OpenSettings(3);

    private void OnOpenGamepadSettingsClick(object? sender, RoutedEventArgs args) => OpenGamepadSettingsWindow();

    private void OnOpenAm7jSettingsClick(object? sender, RoutedEventArgs args) => OpenAm7jSettingsWindow();

    private void OnOpenCaptureSettingsClick(object? sender, RoutedEventArgs args) => OpenSettings(4);

    private void OnOpenStateSettingsClick(object? sender, RoutedEventArgs args) => OpenSettings(5);

    private void RefreshSettingsWindowIfOpen()
    {
        if (settingsWindow is { IsVisible: true })
        {
            settingsWindow.LoadFromSettings();
        }

        if (gamepadSettingsWindow is { IsVisible: true })
        {
            gamepadSettingsWindow.LoadFromSettings();
        }

        if (am7jSettingsWindow is { IsVisible: true })
        {
            am7jSettingsWindow.LoadFromSettings();
        }
    }
}
