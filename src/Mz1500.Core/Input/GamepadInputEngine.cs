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
        bool rapidFire)
    {
        var p1 = NormalizeAm7jSource(port1Source, WindowsGamepadReader.AutoDeviceId);
        var p2 = NormalizeAm7jSource(port2Source, Am7jDisabledSource);

        lock (configGate)
        {
            am7jEnabled = enabled;
            am7jPort1Source = p1;
            am7jPort2Source = p2;
            am7jRapidFire = rapidFire;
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

        am7j.Port1 = ResolveAm7jPort(p1Source, port1Rapid, keyboard, PollCached, frameNumber, targetHz, pRapid);
        am7j.Port2 = ResolveAm7jPort(p2Source, port2Rapid, keyboard, PollCached, frameNumber, targetHz, pRapid);
    }

    private static Am7jButtons ResolveAm7jPort(
        string source,
        Am7jRapidTracker rapidTracker,
        KeyboardMatrix keyboard,
        Func<string, GamepadSnapshot> pollSnapshot,
        long frameNumber,
        int rapidHz,
        bool rapidFirePrimaryTriggers)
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
        return ResolveAm7jFromSnapshot(snapshot, rapidTracker, frameNumber, rapidHz, rapidFirePrimaryTriggers);
    }

    internal static Am7jButtons ResolveAm7jFromKeyboard(
        KeyboardMatrix keyboard,
        Am7jRapidTracker rapidTracker,
        long frameNumber,
        int rapidHz,
        bool rapidFireTriggers)
    {
        var buttons = Am7jButtons.None;
        if (keyboard.IsPhysicalKeyPressed(0x26)) buttons |= Am7jButtons.Up;
        if (keyboard.IsPhysicalKeyPressed(0x28)) buttons |= Am7jButtons.Down;
        if (keyboard.IsPhysicalKeyPressed(0x25)) buttons |= Am7jButtons.Left;
        if (keyboard.IsPhysicalKeyPressed(0x27)) buttons |= Am7jButtons.Right;
        if (keyboard.IsPhysicalKeyPressed('S')) buttons |= Am7jButtons.Run;
        if (keyboard.IsPhysicalKeyPressed('A')) buttons |= Am7jButtons.Select;

        return buttons | rapidTracker.ResolveTriggers(
            trigAHold: keyboard.IsPhysicalKeyPressed('Z'),
            trigBHold: keyboard.IsPhysicalKeyPressed('X'),
            rapidAHold: false,
            rapidBHold: false,
            rapidFirePrimary: rapidFireTriggers,
            frameNumber: frameNumber,
            rapidHz: rapidHz);
    }

    internal static Am7jButtons ResolveAm7jFromSnapshot(
        GamepadSnapshot snapshot,
        Am7jRapidTracker rapidTracker,
        long frameNumber,
        int rapidHz,
        bool rapidFirePrimaryTriggers)
    {
        if (!snapshot.IsConnected)
        {
            rapidTracker.Reset();
            return Am7jButtons.None;
        }

        var buttons = Am7jButtons.None;
        if (snapshot.IsPressed(GamepadControl.DPadUp) || snapshot.IsPressed(GamepadControl.LeftStickUp))
            buttons |= Am7jButtons.Up;
        if (snapshot.IsPressed(GamepadControl.DPadDown) || snapshot.IsPressed(GamepadControl.LeftStickDown))
            buttons |= Am7jButtons.Down;
        if (snapshot.IsPressed(GamepadControl.DPadLeft) || snapshot.IsPressed(GamepadControl.LeftStickLeft))
            buttons |= Am7jButtons.Left;
        if (snapshot.IsPressed(GamepadControl.DPadRight) || snapshot.IsPressed(GamepadControl.LeftStickRight))
            buttons |= Am7jButtons.Right;
        if (snapshot.IsPressed(GamepadControl.Start))
            buttons |= Am7jButtons.Run;
        if (snapshot.IsPressed(GamepadControl.Back))
            buttons |= Am7jButtons.Select;

        return buttons | rapidTracker.ResolveTriggers(
            trigAHold: snapshot.IsPressed(GamepadControl.ButtonA),
            trigBHold: snapshot.IsPressed(GamepadControl.ButtonB),
            rapidAHold: snapshot.IsPressed(GamepadControl.ButtonX),
            rapidBHold: snapshot.IsPressed(GamepadControl.ButtonY),
            rapidFirePrimary: rapidFirePrimaryTriggers,
            frameNumber: frameNumber,
            rapidHz: rapidHz);
    }

    internal sealed class Am7jRapidTracker
    {
        private bool prevA;
        private bool prevB;
        private bool prevRapidA;
        private bool prevRapidB;
        private long startA;
        private long startB;
        private long startRapidA;
        private long startRapidB;

        public void Reset()
        {
            prevA = prevB = prevRapidA = prevRapidB = false;
            startA = startB = startRapidA = startRapidB = 0;
        }

        public Am7jButtons ResolveTriggers(
            bool trigAHold,
            bool trigBHold,
            bool rapidAHold,
            bool rapidBHold,
            bool rapidFirePrimary,
            long frameNumber,
            int rapidHz)
        {
            var result = Am7jButtons.None;

            if (EvaluateButton(trigAHold, rapidFirePrimary, ref prevA, ref startA, frameNumber, rapidHz) ||
                EvaluateButton(rapidAHold, true, ref prevRapidA, ref startRapidA, frameNumber, rapidHz))
            {
                result |= Am7jButtons.TriggerA;
            }

            if (EvaluateButton(trigBHold, rapidFirePrimary, ref prevB, ref startB, frameNumber, rapidHz) ||
                EvaluateButton(rapidBHold, true, ref prevRapidB, ref startRapidB, frameNumber, rapidHz))
            {
                result |= Am7jButtons.TriggerB;
            }

            return result;
        }

        private static bool EvaluateButton(
            bool held,
            bool applyRapid,
            ref bool prevHeld,
            ref long startFrame,
            long frameNumber,
            int rapidHz)
        {
            if (held && !prevHeld)
            {
                startFrame = frameNumber;
            }

            prevHeld = held;
            if (!held)
            {
                return false;
            }

            return !applyRapid || GamepadKeyMapper.IsRapidFirePulseOn(frameNumber, startFrame, rapidHz);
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
