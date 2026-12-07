using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Mz1500.Core.Input;
using Mz1500.Core.Machine;
using Mz1500.Gui;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for controller-to-keyboard mapping, rapid fire, XInput/WinMM conversion,
/// native struct layouts and KeyboardMatrix layering with physical keys.
/// </summary>
public class GamepadMappingTests
{
    [Fact]
    public void InteropStructs_HaveExactWindowsSdkSizes()
    {
        Assert.Equal(16, Marshal.SizeOf<WindowsGamepadReader.XInputState>());
        Assert.Equal(52, Marshal.SizeOf<WindowsGamepadReader.JoyInfoEx>());
        Assert.Equal(728, Marshal.SizeOf<WindowsGamepadReader.JoyCapsW>());
    }

    [Fact]
    public void KeyboardMatrix_PhysicalKeyAndGamepadKey_DoNotCancelEachOther()
    {
        var keyboard = new KeyboardMatrix();
        keyboard.Reset();

        // Both physical Space and gamepad Space pressed (Space is col 6, row 4, VK 0x20).
        keyboard.SetKey(0x20, true);
        Span<int> padKeys = [0x20];
        keyboard.ApplyGamepadKeys(padKeys);

        keyboard.SetColumn(6);
        Assert.Equal(0xFF & ~(1 << 4), keyboard.GetPortBData());

        // Releasing gamepad Space leaves physical Space pressed.
        keyboard.ClearGamepadKeys();
        Assert.Equal(0xFF & ~(1 << 4), keyboard.GetPortBData());

        // Pressing gamepad Space alone works when physical Space is up.
        keyboard.SetKey(0x20, false);
        keyboard.ApplyGamepadKeys(padKeys);
        Assert.Equal(0xFF & ~(1 << 4), keyboard.GetPortBData());

        // Clearing gamepad releases it.
        keyboard.ClearGamepadKeys();
        Assert.Equal(0xFF, keyboard.GetPortBData());
    }

    [Fact]
    public void Mapper_LinksLeftStickToDpad_WhenEnabled()
    {
        var profile = GamepadProfile.CreateCursorDefault();
        profile.LinkLeftStickToDpad = true;

        var snapshot = new GamepadSnapshot(
            true,
            "xinput:0",
            "XInput #1",
            GamepadSnapshot.MaskFor(GamepadControl.LeftStickUp) | GamepadSnapshot.MaskFor(GamepadControl.ButtonA));

        var mapper = new GamepadKeyMapper();
        Span<int> output = stackalloc int[16];
        var count = mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 10, rapidFireHz: 15, output);

        var resolved = output[..count].ToArray();
        Assert.Contains(0x26, resolved); // Up
        Assert.Contains(0x20, resolved); // Space
        Assert.Equal(2, resolved.Length);
    }

    [Fact]
    public void Mapper_UsesSeparateLeftStickBindings_WhenLinkDisabled()
    {
        var profile = GamepadProfile.CreateCursorDefault();
        profile.LinkLeftStickToDpad = false;
        profile.GetOrCreateBinding(GamepadControl.LeftStickUp).VirtualKeyCode = 'W';

        var snapshot = new GamepadSnapshot(
            true,
            "xinput:0",
            "XInput #1",
            GamepadSnapshot.MaskFor(GamepadControl.LeftStickUp));

        var mapper = new GamepadKeyMapper();
        Span<int> output = stackalloc int[16];
        var count = mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 10, rapidFireHz: 15, output);

        Assert.Equal(1, count);
        Assert.Equal('W', output[0]);
    }

    [Fact]
    public void Mapper_WithShift_AddsVirtualKeyShift()
    {
        var profile = new GamepadProfile
        {
            Name = "ShiftTest",
            LinkLeftStickToDpad = true,
            Bindings =
            [
                new GamepadBinding
                {
                    Control = GamepadControl.ButtonX,
                    VirtualKeyCode = 0x08, // BS -> Shift + BS (BREAK)
                    WithShift = true,
                },
            ],
        };

        var snapshot = new GamepadSnapshot(
            true,
            "xinput:0",
            "XInput #1",
            GamepadSnapshot.MaskFor(GamepadControl.ButtonX));

        var mapper = new GamepadKeyMapper();
        Span<int> output = stackalloc int[8];
        var count = mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 0, rapidFireHz: 15, output);

        var resolved = output[..count].ToArray();
        Assert.Contains(0x08, resolved);
        Assert.Contains(MzKeyCatalog.VirtualKeyShift, resolved);
    }

    [Fact]
    public void Mapper_RapidFire_FiresOnFirstFrameAndPulses()
    {
        var profile = new GamepadProfile
        {
            Name = "RapidTest",
            LinkLeftStickToDpad = true,
            Bindings =
            [
                new GamepadBinding
                {
                    Control = GamepadControl.ButtonA,
                    VirtualKeyCode = 0x20,
                    RapidFire = true,
                },
            ],
        };

        var snapshot = new GamepadSnapshot(
            true,
            "xinput:0",
            "XInput #1",
            GamepadSnapshot.MaskFor(GamepadControl.ButtonA));

        var mapper = new GamepadKeyMapper();
        Span<int> output = stackalloc int[8];

        // 15 Hz at 60 fps => period = 4 frames (2 frames ON, 2 frames OFF).
        Assert.Equal(1, mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 100, rapidFireHz: 15, output));
        Assert.Equal(1, mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 101, rapidFireHz: 15, output));
        Assert.Equal(0, mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 102, rapidFireHz: 15, output));
        Assert.Equal(0, mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 103, rapidFireHz: 15, output));
        Assert.Equal(1, mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 104, rapidFireHz: 15, output));
    }

    [Fact]
    public void ConvertXInputStateToMask_HandlesButtonsTriggersAndDeadzone()
    {
        var pad = new WindowsGamepadReader.XInputGamepad
        {
            wButtons = 0x0001 | 0x1000 | 0x0010, // DPadUp + A + Start
            bLeftTrigger = 200,
            bRightTrigger = 20, // below threshold (64)
            sThumbLX = 25000,   // right
            sThumbLY = -5000,   // within 30% deadzone
        };

        var mask = WindowsGamepadReader.ConvertXInputStateToMask(pad, deadzoneRatio: 0.30);

        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.DPadUp)) != 0);
        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.ButtonA)) != 0);
        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.Start)) != 0);
        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftTrigger)) != 0);
        Assert.False((mask & GamepadSnapshot.MaskFor(GamepadControl.RightTrigger)) != 0);
        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftStickRight)) != 0);
        Assert.False((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftStickDown)) != 0);
    }

    [Fact]
    public void ConvertWinMmStateToMask_HandlesInvertedYAxisDiagonalPovAndButtons()
    {
        var xRange = new WindowsGamepadReader.JoyAxisRange(0, 65535);
        var yRange = new WindowsGamepadReader.JoyAxisRange(0, 65535);
        var info = new WindowsGamepadReader.JoyInfoEx
        {
            dwXpos = 32767, // center
            dwYpos = 0,     // WinMM top = min => LeftStickUp
            dwPOV = 13500,  // Down + Right diagonal
            dwButtons = 0b101, // Button 1 (A) + Button 3 (X)
        };

        var mask = WindowsGamepadReader.ConvertWinMmStateToMask(info, xRange, yRange, hasPov: true, deadzoneRatio: 0.30);

        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftStickUp)) != 0);
        Assert.False((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftStickLeft)) != 0);
        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.DPadDown)) != 0);
        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.DPadRight)) != 0);
        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.ButtonA)) != 0);
        Assert.True((mask & GamepadSnapshot.MaskFor(GamepadControl.ButtonX)) != 0);
        Assert.False((mask & GamepadSnapshot.MaskFor(GamepadControl.ButtonB)) != 0);
    }

    [Fact]
    public void TryExtractHexToken_ParsesVidAndPid()
    {
        const string devicePath = @"\\?\HID#VID_045E&PID_028E&IG_00#7&1234&0&0000#{4d1e55b2}";

        Assert.True(WindowsGamepadReader.TryExtractHexToken(devicePath, "VID_", out var vid));
        Assert.True(WindowsGamepadReader.TryExtractHexToken(devicePath, "PID_", out var pid));
        Assert.Equal((ushort)0x045E, vid);
        Assert.Equal((ushort)0x028E, pid);
    }

    [Fact]
    public void MzKeyCatalog_ContainsOnlyValidKeyboardMatrixKeys()
    {
        var matrix = new KeyboardMatrix();
        foreach (var option in MzKeyCatalog.All)
        {
            if (option.VirtualKeyCode == 0)
            {
                continue;
            }

            matrix.Reset();
            matrix.SetKey(option.VirtualKeyCode, true);

            var foundInMatrix = false;
            for (var col = 0; col < 10; col++)
            {
                matrix.SetColumn(col);
                if (matrix.GetPortBData() != 0xFF)
                {
                    foundInMatrix = true;
                    break;
                }
            }

            Assert.True(foundInMatrix, $"VK 0x{option.VirtualKeyCode:X2} ({option.DisplayName}) missing from KeyboardMatrix");
        }
    }

    [Fact]
    public void SettingsWindow_OpensAndSelectsInputTab_WithoutControllerConnected()
    {
        AvaloniaUiTestHost.Run(() =>
        {
            var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_sw_test_{Guid.NewGuid():N}.json");
            try
            {
                var settings = new EmulatorSettings(tempFile);
                var machine = new Mz1500Machine();
                using var runner = new EmulatorRunner(machine);
                var engine = new GamepadInputEngine();

                var window = new SettingsWindow(settings, runner, machine, null, engine, null);
                window.SelectTab(3);
                window.LoadFromSettings();
                window.Close();
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        });
    }

    [Fact]
    public void GamepadSettingsWindow_KeyCapture_SpaceAndImeProcessedSpace_AssignsSpaceAndStopsCapture()
    {
        AvaloniaUiTestHost.Run(() =>
        {
            var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_capture_test_{Guid.NewGuid():N}.json");
            try
            {
                var settings = new EmulatorSettings(tempFile);
                var engine = new GamepadInputEngine();

                var window = new GamepadSettingsWindow(settings, engine);

                var captureButton = window.GetCaptureButtonForTest(GamepadControl.ButtonB);
                Assert.False(captureButton.Focusable);

                // 1) Normal Space KeyDown + KeyUp must assign Space and leave capture mode.
                captureButton.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                Assert.True(window.IsCapturingKey);
                Assert.Equal("入力待ち...", captureButton.Content);

                window.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.Space,
                    PhysicalKey = PhysicalKey.Space,
                    Source = captureButton,
                });
                window.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyUpEvent,
                    Key = Key.Space,
                    PhysicalKey = PhysicalKey.Space,
                    Source = captureButton,
                });

                Assert.False(window.IsCapturingKey);
                Assert.Equal("取得", captureButton.Content);
                Assert.Equal(0x20, settings.GetActiveGamepadProfile().FindBinding(GamepadControl.ButtonB)?.VirtualKeyCode);
                var selectedOption = Assert.IsType<MzKeyOption>(window.GetKeyComboBoxForTest(GamepadControl.ButtonB).SelectedItem);
                Assert.Equal(0x20, selectedOption.VirtualKeyCode);

                // 2) Japanese IME active (Key.ImeProcessed with PhysicalKey.Space) must also assign Space.
                var captureX = window.GetCaptureButtonForTest(GamepadControl.ButtonX);
                captureX.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                Assert.True(window.IsCapturingKey);

                window.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.ImeProcessed,
                    PhysicalKey = PhysicalKey.Space,
                    Source = captureX,
                });
                window.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyUpEvent,
                    Key = Key.Space,
                    PhysicalKey = PhysicalKey.Space,
                    Source = captureX,
                });

                Assert.False(window.IsCapturingKey);
                Assert.Equal("取得", captureX.Content);
                Assert.Equal(0x20, settings.GetActiveGamepadProfile().FindBinding(GamepadControl.ButtonX)?.VirtualKeyCode);

                // 3) Selecting an emulator host action updates binding and restores cleanly.
                var ltCombo = window.GetKeyComboBoxForTest(GamepadControl.LeftTrigger);
                var pauseIndex = MzKeyCatalog.IndexOfBinding(new GamepadBinding
                {
                    Control = GamepadControl.LeftTrigger,
                    EmulatorAction = GamepadEmulatorAction.TogglePause,
                });
                Assert.True(pauseIndex > 0);
                ltCombo.SelectedIndex = pauseIndex;
                Assert.Equal(
                    GamepadEmulatorAction.TogglePause,
                    settings.GetActiveGamepadProfile().FindBinding(GamepadControl.LeftTrigger)?.EmulatorAction);

                window.LoadFromSettings();
                var restoredOption = Assert.IsType<MzKeyOption>(ltCombo.SelectedItem);
                Assert.Equal(GamepadEmulatorAction.TogglePause, restoredOption.EmulatorAction);

                window.Close();
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        });
    }

    [Fact]
    public void Am7jSettingsWindow_UpdatesPerButtonBindingAndRapidFire()
    {
        AvaloniaUiTestHost.Run(() =>
        {
            var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_am7j_ui_{Guid.NewGuid():N}.json");
            try
            {
                var settings = new EmulatorSettings(tempFile);
                var engine = new GamepadInputEngine();
                var window = new Am7jSettingsWindow(settings, engine);

                var trigACombo = window.GetControlComboBoxForTest(0, Am7jButtons.TriggerA);
                trigACombo.SelectedIndex = InputUiHelpers.IndexOfControllerControl(GamepadControl.ButtonX);

                var trigARapid = window.GetRapidCheckBoxForTest(0, Am7jButtons.TriggerA);
                trigARapid.IsChecked = true;

                var p1Binding = settings.Am7jPort1Bindings.First(b => b.Target == Am7jButtons.TriggerA);
                Assert.Equal(GamepadControl.ButtonX, p1Binding.Control);
                Assert.True(p1Binding.RapidFire);

                window.LoadFromSettings();
                var restoredChoice = Assert.IsType<ControllerControlChoice>(trigACombo.SelectedItem);
                Assert.Equal(GamepadControl.ButtonX, restoredChoice.Control);
                Assert.True(trigARapid.IsChecked);

                window.Close();
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        });
    }

    [Fact]
    public void Mapper_EmulatorActions_EmitHostActionMaskAndDoNotPressMzKeys()
    {
        var profile = new GamepadProfile
        {
            Name = "HostActions",
            LinkLeftStickToDpad = true,
            Bindings =
            [
                new GamepadBinding { Control = GamepadControl.ButtonA, VirtualKeyCode = 0x20 },
                new GamepadBinding { Control = GamepadControl.LeftTrigger, EmulatorAction = GamepadEmulatorAction.Rewind },
                new GamepadBinding { Control = GamepadControl.RightTrigger, EmulatorAction = GamepadEmulatorAction.Forward },
                new GamepadBinding { Control = GamepadControl.Start, EmulatorAction = GamepadEmulatorAction.TogglePause },
                new GamepadBinding { Control = GamepadControl.Back, EmulatorAction = GamepadEmulatorAction.QuickSave },
            ],
        };

        var snapshot = new GamepadSnapshot(
            true,
            "xinput:0",
            "XInput #1",
            GamepadSnapshot.MaskFor(GamepadControl.ButtonA)
                | GamepadSnapshot.MaskFor(GamepadControl.LeftTrigger)
                | GamepadSnapshot.MaskFor(GamepadControl.Start));

        var mapper = new GamepadKeyMapper();
        Span<int> keys = stackalloc int[8];
        var keyCount = mapper.ResolvePressedKeys(snapshot, profile, frameNumber: 0, rapidFireHz: 15, keys);

        Assert.Equal(1, keyCount);
        Assert.Equal(0x20, keys[0]);

        var actionMask = GamepadKeyMapper.ResolveEmulatorActionMask(snapshot, profile);
        Assert.True((actionMask & (1u << (int)GamepadEmulatorAction.Rewind)) != 0);
        Assert.True((actionMask & (1u << (int)GamepadEmulatorAction.TogglePause)) != 0);
        Assert.False((actionMask & (1u << (int)GamepadEmulatorAction.Forward)) != 0);
        Assert.False((actionMask & (1u << (int)GamepadEmulatorAction.QuickSave)) != 0);
    }

    [Fact]
    public void HostActionTracker_DetectsRisingAndFallingEdgesCleanly()
    {
        var tracker = new GamepadHostActionTracker();

        // Press TogglePause + Rewind + QuickSave
        var pressMask =
            (1u << (int)GamepadEmulatorAction.TogglePause)
            | (1u << (int)GamepadEmulatorAction.Rewind)
            | (1u << (int)GamepadEmulatorAction.QuickSave);

        var t1 = tracker.Update(pressMask);
        Assert.True(t1.TogglePauseTriggered);
        Assert.True(t1.QuickSaveTriggered);
        Assert.True(t1.RewindPressed);
        Assert.False(t1.RewindReleased);

        // Held next frame: no duplicate triggers
        var t2 = tracker.Update(pressMask);
        Assert.False(t2.TogglePauseTriggered);
        Assert.False(t2.QuickSaveTriggered);
        Assert.False(t2.RewindPressed);
        Assert.False(t2.RewindReleased);

        // Release all: RewindReleased fires once
        var t3 = tracker.Update(0);
        Assert.False(t3.RewindPressed);
        Assert.True(t3.RewindReleased);

        // Press Pause / Resume / QuickLoad / Forward separately
        var mask2 =
            (1u << (int)GamepadEmulatorAction.Pause)
            | (1u << (int)GamepadEmulatorAction.Resume)
            | (1u << (int)GamepadEmulatorAction.QuickLoad)
            | (1u << (int)GamepadEmulatorAction.Forward);
        var t4 = tracker.Update(mask2);
        Assert.True(t4.PauseTriggered);
        Assert.True(t4.ResumeTriggered);
        Assert.True(t4.QuickLoadTriggered);
        Assert.True(t4.ForwardPressed);

        var t5 = tracker.Update(0);
        Assert.True(t5.ForwardReleased);
    }

    [Fact]
    public void SoftwareKeyboardWindow_BuildsAllKeys_HandlesClickAndStickyShift()
    {
        AvaloniaUiTestHost.Run(() =>
        {
            var machine = new Mz1500Machine();
            using var runner = new EmulatorRunner(machine);
            var settingsFile = Path.Combine(Path.GetTempPath(), $"mz1500_softkbd_{Guid.NewGuid():N}.json");
            try
            {
                var settings = new EmulatorSettings(settingsFile) { SoftwareKeyboardOpacityPercent = 70 };
                var window = new SoftwareKeyboardWindow(runner, machine, settings);
                Assert.Equal(70, window.KeyboardOpacityPercentForTest);

                // Changing the opacity slider updates window state and settings
                window.SetOpacityPercentForTest(55);
                Assert.Equal(55, window.KeyboardOpacityPercentForTest);
                Assert.Equal(55, settings.SoftwareKeyboardOpacityPercent);

                // 5 Fn + 2 Edit + 15+15+14+13+1 Main + 4 Cursor = 69 interactive keys
                Assert.Equal(69, window.InteractiveKeyCount);
                // 13 numeric/kanji + 13 Q-row + 12 A-row + 11 Z-row = 49 keys carry graphic legends
                Assert.Equal(49, window.GraphicKeyCount);

                // Every corner key including the rightmost cursor key (→) must fit unclipped inside the chassis deck
                Assert.True(window.IsKeyVisibleInsideDeckForTest(0x21)); // GRAPH
                Assert.True(window.IsKeyVisibleInsideDeckForTest(0x2E)); // DEL
                Assert.True(window.IsKeyVisibleInsideDeckForTest(0x27)); // → (right cursor)
                Assert.True(window.IsKeyVisibleInsideDeckForTest(0x28)); // ↓ (down cursor)

                // Clicking GRAPH activates GRAPH (pulsing 0x21), and 2nd click exits to 英数 (pulsing 0x09)
                runner.Start();
                try
                {
                    var normalFrameBg = window.GetGraphicFrameBackgroundForTest('Z');
                    window.SimulateKeyClickForTest(0x21, hold: true);
                    Assert.True(window.IsGraphVisualActiveForTest);
                    Assert.True(machine.Keyboard.IsKeyPressed(0x21));
                    window.SimulateKeyClickForTest(0x21, hold: false);
                    Assert.False(machine.Keyboard.IsKeyPressed(0x21));
                    Assert.True(window.IsGraphVisualActiveForTest);
                    var activeFrameBg = window.GetGraphicFrameBackgroundForTest('Z');
                    Assert.NotEqual(normalFrameBg, activeFrameBg);

                    // 2nd click sends 英数 (0x09) to return BASIC/Monitor to alphanumeric mode and disables GRAPH highlight
                    window.SimulateKeyClickForTest(0x21, hold: true);
                    Assert.False(window.IsGraphVisualActiveForTest);
                    Assert.False(machine.Keyboard.IsKeyPressed(0x21));
                    Assert.True(machine.Keyboard.IsKeyPressed(0x09));
                    window.SimulateKeyClickForTest(0x21, hold: false);
                    Assert.False(machine.Keyboard.IsKeyPressed(0x09));
                    Assert.Equal(normalFrameBg, window.GetGraphicFrameBackgroundForTest('Z'));
                    Assert.Equal(0, window.GetSelectedModeRadioIndexForTest());
                }
                finally
                {
                    runner.Pause();
                }

                // カナ switches kana highlight on, CTRL+カナ switches to hiragana, 英数 switches back off
                window.SimulateKeyClickForTest(0x22, hold: true);
                window.SimulateKeyClickForTest(0x22, hold: false);
                Assert.True(window.IsKanaVisualActiveForTest);
                Assert.False(window.IsHiraganaVisualActiveForTest);
                Assert.Equal("ア", window.GetKanaLabelTextForTest('1'));

                // Lock CTRL then click カナ => ひらがな mode & CTRL auto-releases on key-up
                window.SimulateKeyClickForTest(0x11, hold: true);
                Assert.True(machine.Keyboard.IsKeyPressed(0x11));
                window.SimulateKeyClickForTest(0x22, hold: true);
                Assert.True(window.IsHiraganaVisualActiveForTest);
                Assert.Equal("あ", window.GetKanaLabelTextForTest('1'));
                Assert.Equal("か", window.GetKanaLabelTextForTest('Q'));
                window.SimulateKeyClickForTest(0x22, hold: false);
                Assert.False(machine.Keyboard.IsKeyPressed(0x11));

                window.SimulateKeyClickForTest(0x09, hold: true);
                window.SimulateKeyClickForTest(0x09, hold: false);
                Assert.False(window.IsKanaVisualActiveForTest);
                Assert.False(window.IsHiraganaVisualActiveForTest);
                Assert.Equal("ア", window.GetKanaLabelTextForTest('1'));
                Assert.Equal(0, window.GetSelectedModeRadioIndexForTest());

                // Selecting top mode radio buttons updates keyboard visuals, matrix & bidirectional sync
                window.SelectModeRadioForTest(4); // 小文字
                Assert.True(machine.Keyboard.IsKeyPressed(0x10));
                Assert.Equal("a", window.GetPrimaryLabelTextForTest('A'));
                Assert.Equal("q", window.GetPrimaryLabelTextForTest('Q'));
                Assert.Equal("z", window.GetPrimaryLabelTextForTest('Z'));

                window.SelectModeRadioForTest(1); // 図形 (GRAPH)
                Assert.False(machine.Keyboard.IsKeyPressed(0x10));
                Assert.True(window.IsGraphVisualActiveForTest);
                Assert.True(machine.Keyboard.IsKeyPressed(0x21));
                Assert.Equal("A", window.GetPrimaryLabelTextForTest('A'));

                window.SelectModeRadioForTest(2); // カナ
                Assert.False(window.IsGraphVisualActiveForTest);
                Assert.True(window.IsKanaVisualActiveForTest);
                Assert.False(machine.Keyboard.IsKeyPressed(0x21));
                Assert.True(machine.Keyboard.IsKeyPressed(0x22));

                window.SelectModeRadioForTest(3); // かな
                Assert.True(window.IsHiraganaVisualActiveForTest);
                Assert.Equal("あ", window.GetKanaLabelTextForTest('1'));
                Assert.True(machine.Keyboard.IsKeyPressed(0x11));
                Assert.True(machine.Keyboard.IsKeyPressed(0x22));

                window.SelectModeRadioForTest(0); // 標準
                Assert.False(window.IsKanaVisualActiveForTest);
                Assert.False(window.IsHiraganaVisualActiveForTest);
                Assert.Equal(0, window.GetSelectedModeRadioIndexForTest());
                Assert.True(machine.Keyboard.IsKeyPressed(0x09));

                // Sticky SHIFT toggles lowercase keycaps & mode radio bidirectionally
                window.SimulateKeyClickForTest(0x10, hold: true);
                Assert.True(machine.Keyboard.IsKeyPressed(0x10));
                Assert.Equal(4, window.GetSelectedModeRadioIndexForTest());
                Assert.Equal("a", window.GetPrimaryLabelTextForTest('A'));
                window.SimulateKeyClickForTest(0x10, hold: true);
                Assert.False(machine.Keyboard.IsKeyPressed(0x10));
                Assert.Equal(0, window.GetSelectedModeRadioIndexForTest());
                Assert.Equal("A", window.GetPrimaryLabelTextForTest('A'));

                // Regular key press and release (e.g. '=' 0x78 and Space 0x20)
                window.SimulateKeyClickForTest(0x78, hold: true);
                Assert.True(machine.Keyboard.IsKeyPressed(0x78));
                window.SimulateKeyClickForTest(0x78, hold: false);
                Assert.False(machine.Keyboard.IsKeyPressed(0x78));

                // Closing window clears any held software keys and saves opacity
                window.SimulateKeyClickForTest(0x11, hold: true);
                Assert.True(machine.Keyboard.IsKeyPressed(0x11));
                window.Close();
                Assert.False(machine.Keyboard.IsKeyPressed(0x11));
                var reloaded = new EmulatorSettings(settingsFile);
                reloaded.Load();
                Assert.Equal(55, reloaded.SoftwareKeyboardOpacityPercent);
            }
            finally
            {
                if (File.Exists(settingsFile))
                {
                    File.Delete(settingsFile);
                }
            }
        });
    }

    [Fact]
    public void HostKeyboardSession_SymbolicTypingAndCustomSpecialKeys_BehaveCleanly()
    {
        var matrix = new KeyboardMatrix();
        var session = new HostKeyboardSession();
        var overrides = new Dictionary<int, HostKeyBinding>();

        // Default symbolic typing: JIS Shift+- ('=') sends unshifted 0x78 with SHIFT suppressed,
        // and releasing Shift before '-' still releases 0x78 cleanly without getting stuck.
        session.HandleKeyDown(matrix, overrides, Key.LeftShift, PhysicalKey.ShiftLeft, null);
        Assert.True(matrix.IsKeyPressed(0x10));

        session.HandleKeyDown(matrix, overrides, Key.OemMinus, PhysicalKey.Minus, "=");
        Assert.True(matrix.IsKeyPressed(0x78));
        Assert.False(matrix.IsKeyPressed(0xBD));
        Assert.False(matrix.IsKeyPressed(0x10));

        session.HandleKeyUp(matrix, Key.LeftShift, PhysicalKey.ShiftLeft);
        Assert.True(matrix.IsKeyPressed(0x78));

        session.HandleKeyUp(matrix, Key.OemMinus, PhysicalKey.Minus);
        Assert.False(matrix.IsKeyPressed(0x78));
        Assert.False(matrix.IsKeyPressed(0x10));

        // '+', '*', '?', '(' and ')' normalize Shift for MZ-1500 BASIC
        session.HandleKeyDown(matrix, overrides, Key.OemPlus, PhysicalKey.Semicolon, "+");
        Assert.True(matrix.IsKeyPressed(0xDE));
        Assert.False(matrix.IsKeyPressed(0x10));
        session.HandleKeyUp(matrix, Key.OemPlus, PhysicalKey.Semicolon);

        session.HandleKeyDown(matrix, overrides, Key.OemSemicolon, PhysicalKey.Quote, "*");
        Assert.True(matrix.IsKeyPressed(0xDC));
        Assert.False(matrix.IsKeyPressed(0x10));
        session.HandleKeyUp(matrix, Key.OemSemicolon, PhysicalKey.Quote);

        session.HandleKeyDown(matrix, overrides, Key.OemQuestion, PhysicalKey.Slash, "?");
        Assert.True(matrix.IsKeyPressed(0xE2));
        Assert.False(matrix.IsKeyPressed(0x10));
        session.HandleKeyUp(matrix, Key.OemQuestion, PhysicalKey.Slash);

        session.HandleKeyDown(matrix, overrides, Key.D9, PhysicalKey.Digit9, "(");
        Assert.True(matrix.IsKeyPressed('8'));
        Assert.True(matrix.IsKeyPressed(0x10));
        session.HandleKeyUp(matrix, Key.D9, PhysicalKey.Digit9);
        Assert.False(matrix.IsKeyPressed('8'));
        Assert.False(matrix.IsKeyPressed(0x10));

        // Letters preserve physical Shift state naturally
        session.HandleKeyDown(matrix, overrides, Key.LeftShift, PhysicalKey.ShiftLeft, null);
        session.HandleKeyDown(matrix, overrides, Key.A, PhysicalKey.A, "A");
        Assert.True(matrix.IsKeyPressed('A'));
        Assert.True(matrix.IsKeyPressed(0x10));
        session.HandleKeyUp(matrix, Key.A, PhysicalKey.A);
        session.HandleKeyUp(matrix, Key.LeftShift, PhysicalKey.ShiftLeft);

        // MZ-1500 special keys work by default (including IME-wrapped PhysicalKey)
        session.HandleKeyDown(matrix, overrides, Key.ImeProcessed, PhysicalKey.NonConvert, null);
        Assert.True(matrix.IsKeyPressed(0x21)); // GRAPH
        session.HandleKeyUp(matrix, Key.ImeProcessed, PhysicalKey.NonConvert);
        Assert.False(matrix.IsKeyPressed(0x21));

        session.HandleKeyDown(matrix, overrides, Key.ImeProcessed, PhysicalKey.Convert, null);
        Assert.True(matrix.IsKeyPressed(0x22)); // カナ
        session.HandleKeyUp(matrix, Key.ImeProcessed, PhysicalKey.Convert);

        session.HandleKeyDown(matrix, overrides, Key.Pause, PhysicalKey.Pause, null);
        Assert.True(matrix.IsKeyPressed(0x08)); // BREAK
        session.HandleKeyUp(matrix, Key.Pause, PhysicalKey.Pause);

        // Per-key override replaces default cleanly: remap GRAPH (0x21) -> Home
        overrides[0x21] = new HostKeyBinding { KeyName = "Home", PhysicalKeyName = "Home" };
        session.HandleKeyDown(matrix, overrides, Key.Home, PhysicalKey.Home, null);
        Assert.True(matrix.IsKeyPressed(0x21));
        session.HandleKeyUp(matrix, Key.Home, PhysicalKey.Home);

        // Old default PageUp no longer triggers GRAPH once GRAPH is customized
        session.HandleKeyDown(matrix, overrides, Key.PageUp, PhysicalKey.PageUp, null);
        Assert.False(matrix.IsKeyPressed(0x21));
        session.HandleKeyUp(matrix, Key.PageUp, PhysicalKey.PageUp);

        // ClearAll cleans up everything on focus loss
        session.HandleKeyDown(matrix, overrides, Key.Home, PhysicalKey.Home, null);
        session.HandleKeyDown(matrix, overrides, Key.LeftShift, PhysicalKey.ShiftLeft, null);
        session.ClearAll(matrix);
        Assert.False(matrix.IsKeyPressed(0x21));
        Assert.False(matrix.IsKeyPressed(0x10));

        // KeyboardMappingWindow displays all 8 special keys and saves/deduplicates overrides
        AvaloniaUiTestHost.Run(() =>
        {
            var tempSettingsPath = Path.Combine(Path.GetTempPath(), $"mz1500_keymap_{Guid.NewGuid():N}.json");
            try
            {
                var settings = new EmulatorSettings(tempSettingsPath);
                var mapWindow = new KeyboardMappingWindow(settings);
                Assert.Equal(8, mapWindow.RowCountForTest);

                mapWindow.AssignBindingForTest(0x21, Key.Home, PhysicalKey.Home);
                Assert.Equal("Home", mapWindow.GetBindingLabelForTest(0x21));
                Assert.True(settings.SpecialKeyOverrides.ContainsKey(0x21));

                // Assigning the same Home key to カナ (0x22) removes duplicate override on 0x21
                mapWindow.AssignBindingForTest(0x22, Key.Home, PhysicalKey.Home);
                Assert.Equal("Home", mapWindow.GetBindingLabelForTest(0x22));
                Assert.False(settings.SpecialKeyOverrides.ContainsKey(0x21));

                mapWindow.ResetBindingForTest(0x22);
                Assert.False(settings.SpecialKeyOverrides.ContainsKey(0x22));
                mapWindow.Close();

                // DebuggerWindow renders all tabs and shows Frame & PC cleanly
                var debugMachine = new Mz1500Machine();
                using var debugRunner = new EmulatorRunner(debugMachine);
                var debugger = new DebuggerWindow(debugRunner, debugMachine);
                debugger.Show();
                Assert.Contains("PC=", debugger.HeaderPcTextForTest);
                Assert.Contains("Frame:", debugger.HeaderFrameTextForTest);
                Assert.True(debugger.DisasmCountForTest > 0);
                debugger.Close();
            }
            finally
            {
                if (File.Exists(tempSettingsPath))
                {
                    File.Delete(tempSettingsPath);
                }
            }
        });
    }

    private static class AvaloniaUiTestHost
    {
        private static readonly object StartGate = new();
        private static bool started;
        private static Exception? startupFailure;

        public static void Run(Action action)
        {
            EnsureStarted();
            if (startupFailure is not null)
            {
                throw startupFailure;
            }

            Exception? actionFailure = null;
            using var done = new ManualResetEventSlim();
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    actionFailure = ex;
                }
                finally
                {
                    done.Set();
                }
            });
            done.Wait();

            if (actionFailure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(actionFailure).Throw();
            }
        }

        private static void EnsureStarted()
        {
            lock (StartGate)
            {
                if (started)
                {
                    return;
                }

                using var ready = new ManualResetEventSlim();
                var thread = new Thread(() =>
                {
                    try
                    {
                        if (Application.Current is null)
                        {
                            AppBuilder.Configure<App>()
                                .UsePlatformDetect()
                                .SetupWithoutStarting();
                        }
                    }
                    catch (Exception ex)
                    {
                        startupFailure = ex;
                    }
                    finally
                    {
                        ready.Set();
                    }

                    if (startupFailure is null)
                    {
                        Dispatcher.UIThread.MainLoop(CancellationToken.None);
                    }
                })
                {
                    IsBackground = true,
                    Name = "Avalonia UI Test Thread",
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.Wait();
                started = true;
            }
        }
    }

    [Fact]
    public void MainWindow_IsMonitorRomExecuting_DetectsIplAndExtMonitorStates()
    {
        var machine = new Mz1500Machine();
        machine.Reset(); // MonitorLow + MonitorHigh active

        machine.Cpu.Registers.PC = 0x0468; // IPL GETKY loop (open-monitor boot menu)
        Assert.True(MainWindow.IsMonitorRomExecuting(machine));

        machine.Cpu.Registers.PC = 0xF727; // EXT boot menu
        Assert.True(MainWindow.IsMonitorRomExecuting(machine));

        machine.Cpu.Registers.PC = 0x1200; // Running RAM program
        Assert.False(MainWindow.IsMonitorRomExecuting(machine));

        machine.Memory.WriteControlPort(0xE0, 0); // Map 0000h-0FFFh to RAM
        machine.Cpu.Registers.PC = 0x0468;
        Assert.False(MainWindow.IsMonitorRomExecuting(machine));
    }
}
