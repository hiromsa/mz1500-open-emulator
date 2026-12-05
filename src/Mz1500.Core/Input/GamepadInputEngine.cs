namespace Mz1500.Core.Input;

/// <summary>
/// Thread-safe bridge between Windows controller polling, profile mapping,
/// and <see cref="KeyboardMatrix"/>.
/// </summary>
public sealed class GamepadInputEngine
{
    private readonly object configGate = new();
    private readonly WindowsGamepadReader reader = new();
    private readonly GamepadKeyMapper mapper = new();

    private bool enabled = true;
    private string deviceId = WindowsGamepadReader.AutoDeviceId;
    private double deadzoneRatio = 0.30;
    private int rapidFireHz = 15;
    private bool allowBackgroundInput;
    private GamepadProfile activeProfile = GamepadProfile.CreateCursorDefault();
    private GamepadSnapshot latestSnapshot = GamepadSnapshot.Disconnected;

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

    /// <summary>
    /// Polls the configured controller and updates the keyboard matrix gamepad layer.
    /// Intended to be called once per frame on the emulation thread before <c>RunFrame()</c>.
    /// </summary>
    public void UpdateFrame(KeyboardMatrix keyboard, long frameNumber, bool isHostWindowActive)
    {
        bool isEnabled;
        string targetDeviceId;
        double targetDeadzone;
        int targetHz;
        bool bgAllowed;
        GamepadProfile profile;

        lock (configGate)
        {
            isEnabled = enabled;
            targetDeviceId = deviceId;
            targetDeadzone = deadzoneRatio;
            targetHz = rapidFireHz;
            bgAllowed = allowBackgroundInput;
            profile = activeProfile;
        }

        if (!isEnabled || (!isHostWindowActive && !bgAllowed))
        {
            mapper.Reset();
            keyboard.ClearGamepadKeys();
            lock (configGate)
            {
                latestSnapshot = GamepadSnapshot.Disconnected;
            }
            return;
        }

        var snapshot = reader.ReadSnapshot(targetDeviceId, targetDeadzone);
        lock (configGate)
        {
            latestSnapshot = snapshot;
        }

        if (!snapshot.IsConnected)
        {
            mapper.Reset();
            keyboard.ClearGamepadKeys();
            return;
        }

        Span<int> pressedKeys = stackalloc int[64];
        var count = mapper.ResolvePressedKeys(snapshot, profile, frameNumber, targetHz, pressedKeys);
        keyboard.ApplyGamepadKeys(pressedKeys[..count]);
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
