using Mz1500.Core.Capture;
using Mz1500.Core.Input;
using Mz1500.Core.Video;
using Mz1500.Gui;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for EmulatorSettings serialization, deserialization, clamping and default values.
/// </summary>
public class EmulatorSettingsTests
{
    [Fact]
    public void Settings_DefaultValues_AreSensible()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_settings_test_{Guid.NewGuid():N}.json");
        try
        {
            var settings = new EmulatorSettings(tempFile);
            Assert.Null(settings.RomDirectory);
            Assert.Null(settings.FontRomDirectory);
            Assert.Equal("Dark", settings.ThemeVariant);
            Assert.True(settings.OpmEnabled);
            Assert.True(settings.OpmClockReference);
            Assert.Equal(ScreenAspectMode.SquarePixels, settings.ScreenAspect);
            Assert.False(settings.SnapToIntegerScale);
            Assert.Equal(ScreenFilterMode.None, settings.ScreenFilter);
            Assert.Equal(ColorProfileMode.RawDigital, settings.ColorProfile);
            Assert.Equal(1.0, settings.MasterVolume);
            Assert.Equal(0.40, settings.TapeVolume, precision: 2);
            Assert.Equal(0, settings.SettingsSelectedTab);
            Assert.True(settings.TapeAutoKeyEnabled);
            Assert.False(settings.TapeFastLoad);
            Assert.False(settings.MztDropToTape);
            Assert.False(settings.FloppyInterfaceEnabled);
            Assert.True(settings.CmosRamEnabled);
            Assert.True(settings.RamFileEnabled);
            Assert.False(settings.Am7jEnabled);
            Assert.Equal(WindowsGamepadReader.AutoDeviceId, settings.Am7jPort1Source);
            Assert.Equal(GamepadInputEngine.Am7jDisabledSource, settings.Am7jPort2Source);
            Assert.False(settings.Am7jRapidFire);
            Assert.True(settings.Am7jLinkLeftStickToDirection);
            Assert.Equal(8, settings.Am7jPort1Bindings.Count);
            Assert.Equal(8, settings.Am7jPort2Bindings.Count);
            Assert.Equal(VideoRecordingBackend.BuiltIn, settings.RecordingBackend);
            Assert.Equal(60, settings.FfmpegFramerate);
            Assert.True(settings.RewindEnabled);
            Assert.Equal(5, settings.RewindIntervalFrames);
            Assert.Equal(60, settings.RewindMaxSeconds);
            Assert.True(settings.RewindAutoResumeOnRelease);
            Assert.Equal(100, settings.SoftwareKeyboardOpacityPercent);
            Assert.Empty(settings.SpecialKeyOverrides);
            Assert.True(settings.GamepadEnabled);
            Assert.Equal(WindowsGamepadReader.AutoDeviceId, settings.GamepadDeviceId);
            Assert.Equal(30, settings.GamepadDeadzonePercent);
            Assert.Equal(15, settings.GamepadRapidFireHz);
            Assert.False(settings.GamepadAllowBackgroundInput);
            Assert.True(settings.GamepadProfiles.Count >= 2);
            Assert.Equal(settings.GamepadProfiles[0].Name, settings.ActiveGamepadProfileName);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void Settings_SaveAndLoad_PreservesAllValues()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_settings_test_{Guid.NewGuid():N}.json");
        try
        {
            var original = new EmulatorSettings(tempFile)
            {
                RomDirectory = @"C:\FakeRomPath",
                FontRomDirectory = @"C:\FakeFontRomPath",
                ThemeVariant = "Light",
                OpmEnabled = false,
                OpmClockReference = false,
                ScreenAspect = ScreenAspectMode.Crt43,
                SnapToIntegerScale = true,
                ScreenFilter = ScreenFilterMode.SmoothPixel,
                ColorProfile = ColorProfileMode.CrtPhosphor,
                MasterVolume = 0.85,
                Dcsg1Volume = 0.75,
                Dcsg2Volume = 0.65,
                Dcsg1Pan = 1,
                Dcsg2Pan = 3,
                BeepVolume = 0.5,
                TapeVolume = 0.35,
                Ym2151Volume = 0.9,
                DcsgWavetableEnabled = true,
                DcsgWaveform = Core.Sound.DcsgWaveform.PulseTriangle,
                ReverbEnabled = true,
                ReverbWet = 0.45,
                ReverbRoomSize = 0.8,
                ReverbDamping = 0.3,
                QdAutoKeyEnabled = true,
                QdAutoKeyText = "run",
                QdAutoKeySpace = true,
                QdAutoKeyEnter = true,
                TapeAutoKeyEnabled = false,
                TapeFastLoad = true,
                MztDropToTape = true,
                FloppyInterfaceEnabled = true,
                CmosRamEnabled = false,
                RamFileEnabled = false,
                Am7jEnabled = true,
                Am7jPort1Source = GamepadInputEngine.Am7jKeyboardSource,
                Am7jPort2Source = "xinput:1",
                Am7jRapidFire = true,
                Am7jLinkLeftStickToDirection = false,
                Am7jPort1Bindings =
                [
                    new() { Target = Am7jButtons.TriggerA, Control = GamepadControl.ButtonX, RapidFire = true },
                ],
                RecordingBackend = VideoRecordingBackend.Ffmpeg,
                FfmpegPath = @"C:\tools\ffmpeg.exe",
                FfmpegFramerate = 30,
                FfmpegRecordCrtFilter = true,
                RewindEnabled = false,
                RewindIntervalFrames = 10,
                RewindMaxSeconds = 120,
                RewindAutoResumeOnRelease = false,
                SettingsSelectedTab = 5,
                SoftwareKeyboardOpacityPercent = 65,
                SpecialKeyOverrides = new Dictionary<int, HostKeyBinding>
                {
                    [0x21] = new() { KeyName = "Home", PhysicalKeyName = "Home" },
                },
                ActiveGamepadProfileName = "custom-profile",
                GamepadProfiles =
                [
                    new GamepadProfile
                    {
                        Name = "custom-profile",
                        LinkLeftStickToDpad = false,
                        Bindings = [new GamepadBinding { Control = GamepadControl.ButtonA, VirtualKeyCode = 'Z', RapidFire = true }],
                    },
                ],
            };
            original.Save();

            var loaded = new EmulatorSettings(tempFile);
            loaded.Load();

            Assert.Equal(@"C:\FakeRomPath", loaded.RomDirectory);
            Assert.Equal(@"C:\FakeFontRomPath", loaded.FontRomDirectory);
            Assert.Equal("Light", loaded.ThemeVariant);
            Assert.False(loaded.OpmEnabled);
            Assert.False(loaded.OpmClockReference);
            Assert.Equal(ScreenAspectMode.Crt43, loaded.ScreenAspect);
            Assert.True(loaded.SnapToIntegerScale);
            Assert.Equal(ScreenFilterMode.SmoothPixel, loaded.ScreenFilter);
            Assert.Equal(ColorProfileMode.CrtPhosphor, loaded.ColorProfile);
            Assert.Equal(0.85, loaded.MasterVolume, precision: 2);
            Assert.Equal(0.75, loaded.Dcsg1Volume, precision: 2);
            Assert.Equal(0.65, loaded.Dcsg2Volume, precision: 2);
            Assert.Equal(1, loaded.Dcsg1Pan);
            Assert.Equal(3, loaded.Dcsg2Pan);
            Assert.Equal(0.5, loaded.BeepVolume, precision: 2);
            Assert.Equal(0.35, loaded.TapeVolume, precision: 2);
            Assert.Equal(0.9, loaded.Ym2151Volume, precision: 2);
            Assert.True(loaded.DcsgWavetableEnabled);
            Assert.Equal(Core.Sound.DcsgWaveform.PulseTriangle, loaded.DcsgWaveform);
            Assert.True(loaded.ReverbEnabled);
            Assert.Equal(0.45, loaded.ReverbWet, precision: 2);
            Assert.Equal(0.8, loaded.ReverbRoomSize, precision: 2);
            Assert.Equal(0.3, loaded.ReverbDamping, precision: 2);
            Assert.True(loaded.QdAutoKeyEnabled);
            Assert.Equal("run", loaded.QdAutoKeyText);
            Assert.True(loaded.QdAutoKeySpace);
            Assert.True(loaded.QdAutoKeyEnter);
            Assert.False(loaded.TapeAutoKeyEnabled);
            Assert.True(loaded.TapeFastLoad);
            Assert.True(loaded.MztDropToTape);
            Assert.True(loaded.FloppyInterfaceEnabled);
            Assert.False(loaded.CmosRamEnabled);
            Assert.False(loaded.RamFileEnabled);
            Assert.True(loaded.Am7jEnabled);
            Assert.Equal(GamepadInputEngine.Am7jKeyboardSource, loaded.Am7jPort1Source);
            Assert.Equal("xinput:1", loaded.Am7jPort2Source);
            Assert.True(loaded.Am7jRapidFire);
            Assert.False(loaded.Am7jLinkLeftStickToDirection);
            var loadedTrigA = loaded.Am7jPort1Bindings.First(b => b.Target == Am7jButtons.TriggerA);
            Assert.Equal(GamepadControl.ButtonX, loadedTrigA.Control);
            Assert.True(loadedTrigA.RapidFire);
            Assert.Equal(VideoRecordingBackend.Ffmpeg, loaded.RecordingBackend);
            Assert.Equal(@"C:\tools\ffmpeg.exe", loaded.FfmpegPath);
            Assert.Equal(30, loaded.FfmpegFramerate);
            Assert.True(loaded.FfmpegRecordCrtFilter);
            Assert.False(loaded.RewindEnabled);
            Assert.Equal(10, loaded.RewindIntervalFrames);
            Assert.Equal(120, loaded.RewindMaxSeconds);
            Assert.False(loaded.RewindAutoResumeOnRelease);
            Assert.Equal(5, loaded.SettingsSelectedTab);
            Assert.Equal(65, loaded.SoftwareKeyboardOpacityPercent);
            Assert.True(loaded.SpecialKeyOverrides.TryGetValue(0x21, out var customGraph));
            Assert.Equal("Home", customGraph.KeyName);
            Assert.Equal("Home", customGraph.PhysicalKeyName);
            Assert.Equal("custom-profile", loaded.ActiveGamepadProfileName);
            Assert.Contains(loaded.GamepadProfiles, p => p.Name == "custom-profile");
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void Settings_LegacyJsonWithoutGamepadProfiles_PopulatesDefaultProfiles()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_settings_legacy_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """{ "ThemeVariant": "Dark" }""");
            var loaded = new EmulatorSettings(tempFile);
            loaded.Load();

            Assert.True(loaded.GamepadEnabled);
            Assert.True(loaded.GamepadProfiles.Count >= 2);
            Assert.NotNull(loaded.GetActiveGamepadProfile());
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void Settings_SoftwareKeyboardOpacity_IsClampedOnLoad()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mz1500_settings_opacity_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """{ "SoftwareKeyboardOpacityPercent": 5 }""");
            var tooLow = new EmulatorSettings(tempFile);
            tooLow.Load();
            Assert.Equal(25, tooLow.SoftwareKeyboardOpacityPercent);

            File.WriteAllText(tempFile, """{ "SoftwareKeyboardOpacityPercent": 150 }""");
            var tooHigh = new EmulatorSettings(tempFile);
            tooHigh.Load();
            Assert.Equal(100, tooHigh.SoftwareKeyboardOpacityPercent);

            File.WriteAllText(tempFile, """{ "SpecialKeyOverrides": { "33": { "KeyName": "NotAKey", "PhysicalKeyName": "None" } } }""");
            var invalidOverride = new EmulatorSettings(tempFile);
            invalidOverride.Load();
            Assert.Empty(invalidOverride.SpecialKeyOverrides);

            Assert.Equal("MZ-1500 Open Emulator", AppVersion.ProductName);
            Assert.StartsWith("0.2.0-beta", AppVersion.Current, StringComparison.Ordinal);
            Assert.DoesNotContain("+", AppVersion.Current, StringComparison.Ordinal);
            Assert.Equal($"MZ-1500 Open Emulator v{AppVersion.Current}", AppVersion.WindowTitle());
            Assert.Equal($"MZ-1500 Open Emulator v{AppVersion.Current} [PAUSED]", AppVersion.WindowTitle(paused: true));

            // QdFastLoad defaults to false and persists across Save/Load.
            var qdDefaults = new EmulatorSettings(tempFile);
            Assert.False(qdDefaults.QdFastLoad);
            qdDefaults.QdFastLoad = true;
            qdDefaults.Save();

            var qdReloaded = new EmulatorSettings(tempFile);
            qdReloaded.Load();
            Assert.True(qdReloaded.QdFastLoad);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
