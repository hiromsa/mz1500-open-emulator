namespace Mz1500.Core.Input;

/// <summary>
/// Thread-safe bridge between Windows controller polling, profile mapping,
/// and <see cref="KeyboardMatrix"/>.
/// </summary>
public sealed class GamepadInputEngine
{
    public const string Am7jDisabledSource = "disabled";
    public const string Am7jKeyboardSource = "keyboard";

    private readonly object configGate = new();
    private readonly WindowsGamepadReader reader = new();
    private readonly GamepadKeyMapper mapper = new();
    private readonly Am7jRapidTracker port1Rapid = new();
    private readonly Am7jRapidTracker port2Rapid = new();
    private readonly Am7jRapidTracker[] previewAm7jRapid = [new(), new()];

    private bool enabled = true;
    private string deviceId = WindowsGamepadReader.AutoDeviceId;
    private double deadzoneRatio = 0.30;
    private int rapidFireHz = 15;
    private bool allowBackgroundInput;
    private GamepadProfile activeProfile = GamepadProfile.CreateCursorDefault();
    private GamepadSnapshot latestSnapshot = GamepadSnapshot.Disconnected;

    private bool am7jEnabled;
    private string am7jPort1Source = WindowsGamepadReader.AutoDeviceId;
    private string am7jPort2Source = Am7jDisabledSource;
    private bool am7jRapidFire;
    private bool am7jLinkLeftStickToDirection = true;
    private List<Am7jButtonBinding> am7jPort1Bindings = Am7jMappingCatalog.CreateDefaultBindings();
    private List<Am7jButtonBinding> am7jPort2Bindings = Am7jMappingCatalog.CreateDefaultBindings();

    public GamepadSnapshot LatestSnapshot
    {
        get
        {
            lock (configGate)
            {
                return latestSnapshot;
            }
        }
    }

    public IReadOnlyList<GamepadDeviceDescriptor> EnumerateConnectedDevices() =>
        reader.EnumerateConnectedDevices();

    public GamepadSnapshot ReadPreviewSnapshot(string? targetDeviceId = null, double? targetDeadzone = null)
    {
        string resolvedDevice;
        double resolvedDeadzone;
        lock (configGate)
        {
            resolvedDevice = targetDeviceId ?? deviceId;
            resolvedDeadzone = targetDeadzone ?? deadzoneRatio;
        }

        return reader.ReadSnapshot(resolvedDevice, resolvedDeadzone);
    }

    /// <summary>Evaluates AM7J button output for UI live-preview without touching emulated machine state.</summary>
    public Am7jButtons PreviewAm7jFromSnapshot(
        int portIndex,
        GamepadSnapshot snapshot,
        IReadOnlyList<Am7jButtonBinding> bindings,
        long frameNumber,
        int rapidFireHz,
        bool rapidFirePrimaryTriggers,
        bool linkLeftStickToDirection)
    {
        var tracker = previewAm7jRapid[Math.Clamp(portIndex, 0, 1)];
        return ResolveAm7jFromSnapshot(
            snapshot,
            bindings,
            tracker,
            frameNumber,
            Math.Clamp(rapidFireHz, 5, 30),
            rapidFirePrimaryTriggers,
            linkLeftStickToDirection);
    }

    /// <summary>
    /// Updates configuration from settings on the UI thread safely; clones the
    /// profile so UI edits never race with the emulation thread.
    /// </summary>
    public void UpdateConfiguration(
        bool enabled,
        string? deviceId,
        int deadzonePercent,
        int rapidFireHz,
        bool allowBackgroundInput,
        GamepadProfile? profile)
    {
        var clonedProfile = (profile ?? GamepadProfile.CreateCursorDefault()).Clone();
        var clampedDeadzone = Math.Clamp(deadzonePercent, 10, 70) / 100.0;
        var clampedHz = Math.Clamp(rapidFireHz, 5, 30);
        var normalizedDeviceId = string.IsNullOrWhiteSpace(deviceId)
            ? WindowsGamepadReader.AutoDeviceId
            : deviceId.Trim();

        lock (configGate)
        {
            this.enabled = enabled;
            this.deviceId = normalizedDeviceId;
            this.deadzoneRatio = clampedDeadzone;
            this.rapidFireHz = clampedHz;
            this.allowBackgroundInput = allowBackgroundInput;
            this.activeProfile = clonedProfile;
        }
    }

    /// <summary>Updates AM7J joystick adapter settings from the UI thread safely.</summary>
    public void UpdateAm7jConfiguration(
        bool enabled,
        string? port1Source,
        string? port2Source,
        bool rapidFire,
        bool linkLeftStickToDirection = true,
        IEnumerable<Am7jButtonBinding>? port1Bindings = null,
        IEnumerable<Am7jButtonBinding>? port2Bindings = null)
    {
        var p1 = NormalizeAm7jSource(port1Source, WindowsGamepadReader.AutoDeviceId);
        var p2 = NormalizeAm7jSource(port2Source, Am7jDisabledSource);
        var b1 = Am7jMappingCatalog.NormalizeBindings(port1Bindings);
        var b2 = Am7jMappingCatalog.NormalizeBindings(port2Bindings);

        lock (configGate)
        {
            am7jEnabled = enabled;
            am7jPort1Source = p1;
            am7jPort2Source = p2;
            am7jRapidFire = rapidFire;
            am7jLinkLeftStickToDirection = linkLeftStickToDirection;
            am7jPort1Bindings = b1;
            am7jPort2Bindings = b2;
        }
    }

    public static string NormalizeAm7jSource(string? source, string fallback)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return fallback;
        }

        var trimmed = source.Trim();
        if (string.Equals(trimmed, Am7jDisabledSource, StringComparison.OrdinalIgnoreCase))
        {
            return Am7jDisabledSource;
        }

        if (string.Equals(trimmed, Am7jKeyboardSource, StringComparison.OrdinalIgnoreCase))
        {
            return Am7jKeyboardSource;
        }

        if (string.Equals(trimmed, WindowsGamepadReader.AutoDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            return WindowsGamepadReader.AutoDeviceId;
        }

        return trimmed;
    }

    /// <summary>
    /// Polls the configured controller and updates the keyboard matrix gamepad layer.
    /// Intended to be called once per frame on the emulation thread before <c>RunFrame()</c>.
    /// </summary>
    public void UpdateFrame(KeyboardMatrix keyboard, long frameNumber, bool isHostWindowActive) =>
        UpdateFrame(keyboard, am7j: null, frameNumber, isHostWindowActive);

    /// <summary>
    /// Polls configured controllers and updates both the keyboard matrix gamepad layer
    /// and (when supplied) the optional AM7J joystick adapter state.
    /// </summary>
    public void UpdateFrame(KeyboardMatrix keyboard, Am7jAdapter? am7j, long frameNumber, bool isHostWindowActive)
    {
        bool isEnabled;
        string targetDeviceId;
        double targetDeadzone;
        int targetHz;
        bool bgAllowed;
        GamepadProfile profile;
        bool isAm7jEnabled;
        string p1Source;
        string p2Source;
        bool pRapid;
        bool pLinkStick;
        List<Am7jButtonBinding> p1Bindings;
        List<Am7jButtonBinding> p2Bindings;

        lock (configGate)
        {
            isEnabled = enabled;
            targetDeviceId = deviceId;
            targetDeadzone = deadzoneRatio;
            targetHz = rapidFireHz;
            bgAllowed = allowBackgroundInput;
            profile = activeProfile;
            isAm7jEnabled = am7jEnabled;
            p1Source = am7jPort1Source;
            p2Source = am7jPort2Source;
            pRapid = am7jRapidFire;
            pLinkStick = am7jLinkLeftStickToDirection;
            p1Bindings = am7jPort1Bindings;
            p2Bindings = am7jPort2Bindings;
        }

        var windowAllowsInput = isHostWindowActive || bgAllowed;
        GamepadSnapshot? cachedSnapshot = null;
        string? cachedDeviceId = null;

        GamepadSnapshot PollCached(string requestedId)
        {
            if (cachedSnapshot.HasValue &&
                string.Equals(cachedDeviceId, requestedId, StringComparison.OrdinalIgnoreCase))
            {
                return cachedSnapshot.Value;
            }

            var polled = reader.ReadSnapshot(requestedId, targetDeadzone);
            cachedDeviceId = requestedId;
            cachedSnapshot = polled;
            return polled;
        }

        if (!isEnabled || !windowAllowsInput)
        {
            mapper.Reset();
            keyboard.ClearGamepadKeys();
            lock (configGate)
            {
                latestSnapshot = GamepadSnapshot.Disconnected;
            }
        }
        else
        {
            var snapshot = PollCached(targetDeviceId);
            lock (configGate)
            {
                latestSnapshot = snapshot;
            }

            if (!snapshot.IsConnected)
            {
                mapper.Reset();
                keyboard.ClearGamepadKeys();
            }
            else
            {
                Span<int> pressedKeys = stackalloc int[64];
                var count = mapper.ResolvePressedKeys(snapshot, profile, frameNumber, targetHz, pressedKeys);
                keyboard.ApplyGamepadKeys(pressedKeys[..count]);
            }
        }

        if (am7j is null)
        {
            return;
        }

        am7j.Enabled = isAm7jEnabled;
        if (!isAm7jEnabled || !windowAllowsInput)
        {
            am7j.Reset();
            port1Rapid.Reset();
            port2Rapid.Reset();
            return;
        }

        am7j.Port1 = ResolveAm7jPort(p1Source, p1Bindings, port1Rapid, keyboard, PollCached, frameNumber, targetHz, pRapid, pLinkStick);
        am7j.Port2 = ResolveAm7jPort(p2Source, p2Bindings, port2Rapid, keyboard, PollCached, frameNumber, targetHz, pRapid, pLinkStick);
    }

    private static Am7jButtons ResolveAm7jPort(
        string source,
        IReadOnlyList<Am7jButtonBinding> bindings,
        Am7jRapidTracker rapidTracker,
        KeyboardMatrix keyboard,
        Func<string, GamepadSnapshot> pollSnapshot,
        long frameNumber,
        int rapidHz,
        bool rapidFirePrimaryTriggers,
        bool linkLeftStickToDirection)
    {
        if (string.Equals(source, Am7jDisabledSource, StringComparison.OrdinalIgnoreCase))
        {
            rapidTracker.Reset();
            return Am7jButtons.None;
        }

        if (string.Equals(source, Am7jKeyboardSource, StringComparison.OrdinalIgnoreCase))
        {
            return ResolveAm7jFromKeyboard(keyboard, rapidTracker, frameNumber, rapidHz, rapidFirePrimaryTriggers);
        }

        var snapshot = pollSnapshot(source);
        return ResolveAm7jFromSnapshot(
            snapshot, bindings, rapidTracker, frameNumber, rapidHz, rapidFirePrimaryTriggers, linkLeftStickToDirection);
    }

    internal static Am7jButtons ResolveAm7jFromKeyboard(
        KeyboardMatrix keyboard,
        Am7jRapidTracker rapidTracker,
        long frameNumber,
        int rapidHz,
        bool rapidFireTriggers)
    {
        var raw = Am7jButtons.None;
        if (keyboard.IsPhysicalKeyPressed(0x26)) raw |= Am7jButtons.Up;
        if (keyboard.IsPhysicalKeyPressed(0x28)) raw |= Am7jButtons.Down;
        if (keyboard.IsPhysicalKeyPressed(0x25)) raw |= Am7jButtons.Left;
        if (keyboard.IsPhysicalKeyPressed(0x27)) raw |= Am7jButtons.Right;
        if (keyboard.IsPhysicalKeyPressed('Z')) raw |= Am7jButtons.TriggerA;
        if (keyboard.IsPhysicalKeyPressed('X')) raw |= Am7jButtons.TriggerB;
        if (keyboard.IsPhysicalKeyPressed('S')) raw |= Am7jButtons.Run;
        if (keyboard.IsPhysicalKeyPressed('A')) raw |= Am7jButtons.Select;

        var rapidMask = rapidFireTriggers ? (byte)(Am7jButtons.TriggerA | Am7jButtons.TriggerB) : (byte)0;
        return rapidTracker.ApplyRapidFire(raw, rapidMask, frameNumber, rapidHz);
    }

    internal static Am7jButtons ResolveAm7jFromSnapshot(
        GamepadSnapshot snapshot,
        IReadOnlyList<Am7jButtonBinding> bindings,
        Am7jRapidTracker rapidTracker,
        long frameNumber,
        int rapidHz,
        bool rapidFirePrimaryTriggers = false,
        bool linkLeftStickToDirection = true)
    {
        if (!snapshot.IsConnected || snapshot.PressedMask == 0)
        {
            rapidTracker.Reset();
            return Am7jButtons.None;
        }

        var effectiveMask = linkLeftStickToDirection
            ? GamepadKeyMapper.MergeLeftStickIntoDpad(snapshot.PressedMask)
            : snapshot.PressedMask;

        var raw = Am7jButtons.None;
        byte rapidMask = 0;

        for (var i = 0; i < bindings.Count; i++)
        {
            var binding = bindings[i];
            if (binding.Control is { } control &&
                (effectiveMask & GamepadSnapshot.MaskFor(control)) != 0)
            {
                raw |= binding.Target;
                if (binding.RapidFire)
                {
                    rapidMask |= (byte)binding.Target;
                }
            }
        }

        if (rapidFirePrimaryTriggers)
        {
            rapidMask |= (byte)(Am7jButtons.TriggerA | Am7jButtons.TriggerB);
        }

        return rapidTracker.ApplyRapidFire(raw, rapidMask, frameNumber, rapidHz);
    }

    internal sealed class Am7jRapidTracker
    {
        private readonly long[] pressStartFrames = new long[8];
        private byte prevRawMask;

        public void Reset()
        {
            prevRawMask = 0;
            Array.Clear(pressStartFrames, 0, pressStartFrames.Length);
        }

        public Am7jButtons ApplyRapidFire(Am7jButtons raw, byte rapidMask, long frameNumber, int rapidHz)
        {
            var rawByte = (byte)raw;
            byte result = 0;

            for (var bit = 0; bit < 8; bit++)
            {
                var mask = (byte)(1 << bit);
                var isHeld = (rawByte & mask) != 0;
                if (isHeld && (prevRawMask & mask) == 0)
                {
                    pressStartFrames[bit] = frameNumber;
                }

                if (!isHeld)
                {
                    continue;
                }

                if ((rapidMask & mask) == 0 ||
                    GamepadKeyMapper.IsRapidFirePulseOn(frameNumber, pressStartFrames[bit], rapidHz))
                {
                    result |= mask;
                }
            }

            prevRawMask = rawByte;
            return (Am7jButtons)result;
        }
    }

    /// <summary>
    /// Polls the configured controller on the UI thread and returns the currently
    /// held <see cref="GamepadEmulatorAction"/> bitmask. Works even while emulation is paused
    /// so resume, step-forward, and quick-load remain responsive from a controller.
    /// </summary>
    public uint ReadHostActionMask(bool isHostWindowActive)
    {
        bool isEnabled;
        string targetDeviceId;
        double targetDeadzone;
        bool bgAllowed;
        GamepadProfile profile;

        lock (configGate)
        {
            isEnabled = enabled;
            targetDeviceId = deviceId;
            targetDeadzone = deadzoneRatio;
            bgAllowed = allowBackgroundInput;
            profile = activeProfile;
        }

        if (!isEnabled || (!isHostWindowActive && !bgAllowed))
        {
            return 0;
        }

        var snapshot = reader.ReadSnapshot(targetDeviceId, targetDeadzone);
        return GamepadKeyMapper.ResolveEmulatorActionMask(snapshot, profile);
    }
}
