using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mz1500.Core.Capture;
using Mz1500.Core.Input;
using Mz1500.Core.Sound;
using Mz1500.Core.Video;

namespace Mz1500.Gui;

/// <summary>Serializable Windows key binding (Avalonia Key and PhysicalKey names).</summary>
public sealed class HostKeyBinding
{
    public string KeyName { get; set; } = string.Empty;
    public string PhysicalKeyName { get; set; } = string.Empty;
}

/// <summary>
/// Persistent application settings stored as JSON under the per-user
/// application data directory. Currently keeps the ROM image directory chosen
/// by the user so a released build finds the images again on later starts.
/// </summary>
public sealed class EmulatorSettings
{
    private static readonly JsonSerializerOptions serializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string filePath;

    /// <summary>Directory holding monitor ROMs (IPL.ROM / EXT.ROM), and fallback for FONT.ROM.</summary>
    public string? RomDirectory { get; set; }

    /// <summary>Optional separate directory holding FONT.ROM.</summary>
    public string? FontRomDirectory { get; set; }

    /// <summary>Managed folder where imported Quick Disk and Tape files are copied/extracted.</summary>
    public string? LibraryDirectory { get; set; }

    /// <summary>Application theme variant ("Dark", "Light", "Default").</summary>
    public string ThemeVariant { get; set; } = "Dark";

    /// <summary>Enables the ACZ-8BS1MZ YM2151 (OPM) FM sound expansion board.</summary>
    public bool OpmEnabled { get; set; } = true;

    /// <summary>True for 4.0 MHz reference clock, false for 3.58 MHz standard clock.</summary>
    public bool OpmClockReference { get; set; } = true;

    /// <summary>Enables the MZ-1E05 floppy disk interface (ports D8h-DFh). Disabled by default like a stock MZ-1500.</summary>
    public bool FloppyInterfaceEnabled { get; set; }

    /// <summary>Enables the MZ-1R12 32 KB CMOS RAM expansion board (ports F8h-FAh).</summary>
    public bool CmosRamEnabled { get; set; } = true;

    /// <summary>Enables the MZ-1R18 64 KB RAM file expansion board (ports EAh-EBh).</summary>
    public bool RamFileEnabled { get; set; } = true;

    // --- screen style ---------------------------------------------------------

    /// <summary>Screen aspect ratio mode (SquarePixels, Crt43, Free).</summary>
    public ScreenAspectMode ScreenAspect { get; set; } = ScreenAspectMode.SquarePixels;

    /// <summary>Snaps screen scaling to whole integer multiples.</summary>
    public bool SnapToIntegerScale { get; set; }

    /// <summary>Screen rendering style (none / smooth pixel / CRT look).</summary>
    public ScreenFilterMode ScreenFilter { get; set; } = ScreenFilterMode.None;

    /// <summary>Color palette profile applied on the display side.</summary>
    public ColorProfileMode ColorProfile { get; set; } = ColorProfileMode.RawDigital;

    // --- volume (linear gains, 1.0 = full level) ----------------------------

    /// <summary>Master volume of the mixed audio output (0-1).</summary>
    public double MasterVolume { get; set; } = 1.0;

    /// <summary>Volume of the left DCSG chip (PSG 1, port F2h) (0-1).</summary>
    public double Dcsg1Volume { get; set; } = 1.0;

    /// <summary>Volume of the right DCSG chip (PSG 2, port F3h) (0-1).</summary>
    public double Dcsg2Volume { get; set; } = 1.0;

    /// <summary>Stereo pan of the left DCSG chip (0 = left ... 4 = right, 2 = center).</summary>
    public int Dcsg1Pan { get; set; } = 2;

    /// <summary>Stereo pan of the right DCSG chip (0 = left ... 4 = right, 2 = center).</summary>
    public int Dcsg2Pan { get; set; } = 2;

    /// <summary>Monitor switches of the 8 DCSG channels (index = chip * 4 + channel,
    /// 0 = on, 1 = solo, 2 = mute), as configured in the sound monitor window.</summary>
    public int[] DcsgSwitches { get; set; } = new int[8];

    /// <summary>Volume of the BEEP (1 bit PCM speaker) (0-1).</summary>
    public double BeepVolume { get; set; } = 1.0;

    /// <summary>Volume of the cassette tape (CMT) audio monitor (0-1).</summary>
    public double TapeVolume { get; set; } = 0.20;

    /// <summary>Monitor switch of the BEEP speaker (0 = on, 1 = solo, 2 = mute).</summary>
    public int BeepSwitch { get; set; }

    /// <summary>Volume of the YM2151 (OPM) board (0-1).</summary>
    public double Ym2151Volume { get; set; } = 1.0;

    /// <summary>Monitor switches of the 8 YM2151 FM channels (0 = on, 1 = solo, 2 = mute).</summary>
    public int[] Ym2151Switches { get; set; } = new int[8];

    // --- DCSG sound style (wavetable mode) and reverb ------------------------
    // Both are opt-in; everything off keeps the stock MZ-1500 sound.

    /// <summary>Replaces the DCSG tone generators with wavetable generators (modern sound).</summary>
    public bool DcsgWavetableEnabled { get; set; }

    /// <summary>Wave table used by the wavetable tone generators.</summary>
    public DcsgWaveform DcsgWaveform { get; set; } = DcsgWaveform.RoundedSaw;

    /// <summary>Master algorithmic reverb applied to all sound sources.</summary>
    public bool ReverbEnabled { get; set; }

    /// <summary>Wet level of the reverb (0-1, level of the reverberated tail).</summary>
    public double ReverbWet { get; set; } = 0.35;

    /// <summary>Room size of the reverb (0-1, scales the decay length).</summary>
    public double ReverbRoomSize { get; set; } = 0.7;

    /// <summary>Damping of the reverb (0-1, absorption of high frequencies).</summary>
    public double ReverbDamping { get; set; } = 0.2;

    // --- quick disk auto key --------------------------------------------------

    /// <summary>Types the configured keys whenever a quick disk is inserted.</summary>
    public bool QdAutoKeyEnabled { get; set; }

    /// <summary>Text typed automatically (letters, digits and punctuation), up to 10 characters.</summary>
    public string QdAutoKeyText { get; set; } = "q";

    /// <summary>Also presses the space key after the text.</summary>
    public bool QdAutoKeySpace { get; set; }

    /// <summary>Also presses the enter key after the text.</summary>
    public bool QdAutoKeyEnter { get; set; }

    /// <summary>Fast turbo I/O (skip real-time frame wait while QD motor is actively driven).</summary>
    public bool QdFastLoad { get; set; }

    // --- tape (CMT) options ---------------------------------------------------

    /// <summary>Types LOAD automatically when a tape is inserted.</summary>
    public bool TapeAutoKeyEnabled { get; set; } = true;

    /// <summary>Fast turbo loading (bypass real-time audio playback).</summary>
    public bool TapeFastLoad { get; set; }

    /// <summary>When true, dropping or passing a .mzt file mounts it on Cassette Tape instead of Quick Disk.</summary>
    public bool MztDropToTape { get; set; }

    // --- keyboard input options -----------------------------------------------

    /// <summary>Per-special-key custom Windows bindings keyed by MZ-1500 virtual key code.</summary>
    public Dictionary<int, HostKeyBinding> SpecialKeyOverrides { get; set; } = [];

    // --- AM7J joystick adapter options ----------------------------------------

    /// <summary>Enables the AM7J ATARI joystick adapter at E008h (requires AM7J-patched/aware software).</summary>
    public bool Am7jEnabled { get; set; }

    /// <summary>Input source for AM7J port 1 ("disabled", "auto", "keyboard", or controller device ID).</summary>
    public string Am7jPort1Source { get; set; } = WindowsGamepadReader.AutoDeviceId;

    /// <summary>Input source for AM7J port 2 ("disabled", "auto", "keyboard", or controller device ID).</summary>
    public string Am7jPort2Source { get; set; } = GamepadInputEngine.Am7jDisabledSource;

    /// <summary>Rapid fire for Trigger A / B on AM7J.</summary>
    public bool Am7jRapidFire { get; set; }

    /// <summary>Links Left Analog Stick direction to D-Pad inputs for AM7J controller bindings.</summary>
    public bool Am7jLinkLeftStickToDirection { get; set; } = true;

    /// <summary>Per-button Windows controller assignments for AM7J Port 1.</summary>
    public List<Am7jButtonBinding> Am7jPort1Bindings { get; set; } = Am7jMappingCatalog.CreateDefaultBindings();

    /// <summary>Per-button Windows controller assignments for AM7J Port 2.</summary>
    public List<Am7jButtonBinding> Am7jPort2Bindings { get; set; } = Am7jMappingCatalog.CreateDefaultBindings();

    // --- game controller to keyboard mapping ----------------------------------

    /// <summary>Enables translating Windows game controller input into MZ-1500 keyboard presses.</summary>
    public bool GamepadEnabled { get; set; } = true;

    /// <summary>Selected controller ID ("auto", "xinput:0", "winmm:0", ...).</summary>
    public string GamepadDeviceId { get; set; } = WindowsGamepadReader.AutoDeviceId;

    /// <summary>Analog stick deadzone threshold in percent (10-70).</summary>
    public int GamepadDeadzonePercent { get; set; } = 30;

    /// <summary>Rapid-fire toggle frequency in Hz (5-30).</summary>
    public int GamepadRapidFireHz { get; set; } = 15;

    /// <summary>When true, accepts controller input even while the emulator window is unfocused.</summary>
    public bool GamepadAllowBackgroundInput { get; set; }

    /// <summary>Name of the active controller-to-keyboard profile.</summary>
    public string ActiveGamepadProfileName { get; set; } = GamepadProfile.CreateCursorDefault().Name;

    /// <summary>User-editable controller-to-keyboard mapping profiles.</summary>
    public List<GamepadProfile> GamepadProfiles { get; set; } = GamepadProfile.CreateDefaultProfiles();

    /// <summary>Returns the active profile (or falls back to the first profile).</summary>
    public GamepadProfile GetActiveGamepadProfile()
    {
        EnsureGamepadProfilesPopulated();
        foreach (var profile in GamepadProfiles)
        {
            if (string.Equals(profile.Name, ActiveGamepadProfileName, StringComparison.Ordinal))
            {
                return profile;
            }
        }

        ActiveGamepadProfileName = GamepadProfiles[0].Name;
        return GamepadProfiles[0];
    }

    /// <summary>Ensures at least one valid controller profile exists.</summary>
    public void EnsureGamepadProfilesPopulated()
    {
        if (GamepadProfiles is not { Count: > 0 })
        {
            GamepadProfiles = GamepadProfile.CreateDefaultProfiles();
        }

        for (var i = 0; i < GamepadProfiles.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(GamepadProfiles[i].Name))
            {
                GamepadProfiles[i].Name = $"プロファイル {i + 1}";
            }

            GamepadProfiles[i].Bindings ??= [];
        }

        if (!GamepadProfiles.Any(p => string.Equals(p.Name, ActiveGamepadProfileName, StringComparison.Ordinal)))
        {
            ActiveGamepadProfileName = GamepadProfiles[0].Name;
        }
    }

    // --- capture / video recording --------------------------------------------

    /// <summary>Encoder backend used for MP4 recording (BuiltIn Windows Media Foundation or external FFmpeg).</summary>
    public VideoRecordingBackend RecordingBackend { get; set; } = VideoRecordingBackend.BuiltIn;

    /// <summary>Path to the ffmpeg executable for MP4 video recording.</summary>
    public string FfmpegPath { get; set; } = string.Empty;

    /// <summary>Target framerate for recording (60 or 30).</summary>
    public int FfmpegFramerate { get; set; } = 60;

    /// <summary>Capture rendered CRT display effect.</summary>
    public bool FfmpegRecordCrtFilter { get; set; }

    /// <summary>Recording resolution as a percent of the emulated screen size
    /// (100 = 320x200 ... 400 = 1280x800, steps of 50).</summary>
    public int FfmpegScalePercent { get; set; } = 100;

    // --- state save / rewind options ------------------------------------------

    /// <summary>Enables rolling rewind/forward history snapshots.</summary>
    public bool RewindEnabled { get; set; } = true;

    /// <summary>Frames between automatic rewind snapshots (1-30).</summary>
    public int RewindIntervalFrames { get; set; } = 5;

    /// <summary>Maximum retained rewind duration in seconds (10-120).</summary>
    public int RewindMaxSeconds { get; set; } = 60;

    /// <summary>When true, releasing the rewind/forward key resumes gameplay immediately; when false, stays paused.</summary>
    public bool RewindAutoResumeOnRelease { get; set; } = true;

    // --- UI state -------------------------------------------------------------

    /// <summary>Last selected tab index in the Settings dialog.</summary>
    public int SettingsSelectedTab { get; set; }

    /// <summary>Software keyboard window opacity percentage (25-100).</summary>
    public int SoftwareKeyboardOpacityPercent { get; set; } = 100;

    /// <summary>Parameterless constructor for JSON deserialization.</summary>
    [JsonConstructor]
    public EmulatorSettings()
        : this(null)
    {
    }

    /// <summary>Creates the settings; <paramref name="filePath"/> defaults to
    /// %APPDATA%\Mz1500Emulator\settings.json.</summary>
    public EmulatorSettings(string? filePath)
    {
        this.filePath = filePath ?? GetDefaultFilePath();
    }

    /// <summary>Loads the settings; a missing or broken file yields defaults.</summary>
    public void Load()
    {
        RomDirectory = null;
        FontRomDirectory = null;
        LibraryDirectory = null;
        try
        {
            if (!File.Exists(filePath))
            {
                return;
            }

            var stored = JsonSerializer.Deserialize<EmulatorSettings>(File.ReadAllText(filePath), serializerOptions);
            if (stored is not null)
            {
                RomDirectory = string.IsNullOrWhiteSpace(stored.RomDirectory) ? null : stored.RomDirectory;
                FontRomDirectory = string.IsNullOrWhiteSpace(stored.FontRomDirectory) ? null : stored.FontRomDirectory;
                LibraryDirectory = stored.LibraryDirectory;
                ThemeVariant = stored.ThemeVariant is "Dark" or "Light" or "Default" ? stored.ThemeVariant : "Dark";
                OpmEnabled = stored.OpmEnabled;
                OpmClockReference = stored.OpmClockReference;
                FloppyInterfaceEnabled = stored.FloppyInterfaceEnabled;
                CmosRamEnabled = stored.CmosRamEnabled;
                RamFileEnabled = stored.RamFileEnabled;
                ScreenAspect = Enum.IsDefined(stored.ScreenAspect) ? stored.ScreenAspect : ScreenAspectMode.SquarePixels;
                SnapToIntegerScale = stored.SnapToIntegerScale;
                ScreenFilter = Enum.IsDefined(stored.ScreenFilter) ? stored.ScreenFilter : ScreenFilterMode.None;
                ColorProfile = Enum.IsDefined(stored.ColorProfile) ? stored.ColorProfile : ColorProfileMode.RawDigital;
                MasterVolume = Math.Clamp(stored.MasterVolume, 0.0, 1.0);
                Dcsg1Volume = Math.Clamp(stored.Dcsg1Volume, 0.0, 1.0);
                Dcsg2Volume = Math.Clamp(stored.Dcsg2Volume, 0.0, 1.0);
                Dcsg1Pan = Math.Clamp(stored.Dcsg1Pan, 0, 4);
                Dcsg2Pan = Math.Clamp(stored.Dcsg2Pan, 0, 4);
                if (stored.DcsgSwitches is { Length: 8 } switches)
                {
                    DcsgSwitches = switches.Select(value => Math.Clamp(value, 0, 2)).ToArray();
                }

                BeepVolume = Math.Clamp(stored.BeepVolume, 0.0, 1.0);
                TapeVolume = Math.Clamp(stored.TapeVolume, 0.0, 1.0);
                BeepSwitch = Math.Clamp(stored.BeepSwitch, 0, 2);
                Ym2151Volume = Math.Clamp(stored.Ym2151Volume, 0.0, 1.0);
                if (stored.Ym2151Switches is { Length: 8 } opmSwitches)
                {
                    Ym2151Switches = opmSwitches.Select(value => Math.Clamp(value, 0, 2)).ToArray();
                }
                DcsgWavetableEnabled = stored.DcsgWavetableEnabled;
                DcsgWaveform = Enum.IsDefined(stored.DcsgWaveform) ? stored.DcsgWaveform : DcsgWaveform.RoundedSaw;
                ReverbEnabled = stored.ReverbEnabled;
                ReverbWet = Math.Clamp(stored.ReverbWet, 0.0, 1.0);
                ReverbRoomSize = Math.Clamp(stored.ReverbRoomSize, 0.0, 1.0);
                ReverbDamping = Math.Clamp(stored.ReverbDamping, 0.0, 1.0);
                QdAutoKeyEnabled = stored.QdAutoKeyEnabled;
                QdAutoKeyText = stored.QdAutoKeyText ?? string.Empty;
                QdAutoKeySpace = stored.QdAutoKeySpace;
                QdAutoKeyEnter = stored.QdAutoKeyEnter;
                QdFastLoad = stored.QdFastLoad;
                TapeAutoKeyEnabled = stored.TapeAutoKeyEnabled;
                TapeFastLoad = stored.TapeFastLoad;
                MztDropToTape = stored.MztDropToTape;
                SpecialKeyOverrides = stored.SpecialKeyOverrides is not null
                    ? new Dictionary<int, HostKeyBinding>(
                        stored.SpecialKeyOverrides.Where(kv =>
                            kv.Value is not null
                            && Enum.TryParse<Avalonia.Input.Key>(kv.Value.KeyName, out _)))
                    : [];
                Am7jEnabled = stored.Am7jEnabled;
                Am7jPort1Source = GamepadInputEngine.NormalizeAm7jSource(
                    stored.Am7jPort1Source, WindowsGamepadReader.AutoDeviceId);
                Am7jPort2Source = GamepadInputEngine.NormalizeAm7jSource(
                    stored.Am7jPort2Source, GamepadInputEngine.Am7jDisabledSource);
                Am7jRapidFire = stored.Am7jRapidFire;
                Am7jLinkLeftStickToDirection = stored.Am7jLinkLeftStickToDirection;
                Am7jPort1Bindings = Am7jMappingCatalog.NormalizeBindings(stored.Am7jPort1Bindings);
                Am7jPort2Bindings = Am7jMappingCatalog.NormalizeBindings(stored.Am7jPort2Bindings);
                GamepadEnabled = stored.GamepadEnabled;
                GamepadDeviceId = string.IsNullOrWhiteSpace(stored.GamepadDeviceId)
                    ? WindowsGamepadReader.AutoDeviceId
                    : stored.GamepadDeviceId.Trim();
                GamepadDeadzonePercent = Math.Clamp(stored.GamepadDeadzonePercent, 10, 70);
                GamepadRapidFireHz = Math.Clamp(stored.GamepadRapidFireHz, 5, 30);
                GamepadAllowBackgroundInput = stored.GamepadAllowBackgroundInput;
                GamepadProfiles = stored.GamepadProfiles is { Count: > 0 }
                    ? stored.GamepadProfiles
                    : GamepadProfile.CreateDefaultProfiles();
                ActiveGamepadProfileName = stored.ActiveGamepadProfileName ?? string.Empty;
                EnsureGamepadProfilesPopulated();
                RecordingBackend = Enum.IsDefined(stored.RecordingBackend)
                    ? stored.RecordingBackend
                    : VideoRecordingBackend.BuiltIn;
                FfmpegPath = stored.FfmpegPath ?? string.Empty;
                FfmpegFramerate = stored.FfmpegFramerate is 30 or 60 ? stored.FfmpegFramerate : 60;
                FfmpegRecordCrtFilter = stored.FfmpegRecordCrtFilter;
                FfmpegScalePercent = Math.Clamp(stored.FfmpegScalePercent / 50 * 50, 100, 400);
                RewindEnabled = stored.RewindEnabled;
                RewindIntervalFrames = Math.Clamp(stored.RewindIntervalFrames, 1, 30);
                RewindMaxSeconds = Math.Clamp(stored.RewindMaxSeconds, 10, 120);
                RewindAutoResumeOnRelease = stored.RewindAutoResumeOnRelease;
                SettingsSelectedTab = Math.Clamp(stored.SettingsSelectedTab, 0, 5);
                SoftwareKeyboardOpacityPercent = Math.Clamp(stored.SoftwareKeyboardOpacityPercent, 25, 100);
            }
        }
        catch (Exception)
        {
            // a broken settings file must not keep the emulator from starting
            RomDirectory = null;
            FontRomDirectory = null;
        }
    }

    /// <summary>Writes the settings; failures (e.g. read-only location) are ignored.</summary>
    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(filePath, JsonSerializer.Serialize(this, serializerOptions));
        }
        catch (Exception)
        {
            // losing the settings is preferable to crashing on save
        }
    }

    private static string GetDefaultFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            "settings.json");

    /// <summary>Path to battery-backed MZ-1R12 CMOS RAM persistence file.</summary>
    public static string GetCmosRamFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            "cmos_1r12.bin");

    /// <summary>Root directory where per-game state save slot folders are stored.</summary>
    public static string GetStateRootDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            "states");

    /// <summary>Default managed folder for the QD / Tape media library.</summary>
    public static string GetDefaultLibraryDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            "library");
}
