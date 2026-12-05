using System.Globalization;
using System.Runtime.InteropServices;

namespace Mz1500.Core.Input;

/// <summary>Identifies a connected Windows game controller backend.</summary>
public enum GamepadBackendKind
{
    XInput,
    WinMm,
}

/// <summary>Describes a detected controller selectable in the UI.</summary>
public sealed record GamepadDeviceDescriptor(
    string Id,
    string DisplayName,
    GamepadBackendKind BackendKind,
    int SlotIndex,
    bool IsXInputAlias = false);

/// <summary>
/// Polls Windows game controllers using both XInput (Xbox / XInput pads) and
/// WinMM Joystick API (DirectInput / generic USB gamepads and arcade sticks).
/// </summary>
public sealed class WindowsGamepadReader
{
    public const string AutoDeviceId = "auto";
    private const int XInputMaxUsers = 4;
    private const int WinMmMaxSlots = 16;
    private const long DeviceRescanIntervalMs = 1500;

    private static readonly Lazy<XInputGetStateDelegate?> xinputGetState = new(LoadXInputGetState);
    private static readonly GamepadControl[] WinMmButtonControls =
    [
        GamepadControl.ButtonA,
        GamepadControl.ButtonB,
        GamepadControl.ButtonX,
        GamepadControl.ButtonY,
        GamepadControl.LeftShoulder,
        GamepadControl.RightShoulder,
        GamepadControl.LeftTrigger,
        GamepadControl.RightTrigger,
        GamepadControl.Back,
        GamepadControl.Start,
        GamepadControl.LeftStickClick,
        GamepadControl.RightStickClick,
        GamepadControl.ExtraButton13,
        GamepadControl.ExtraButton14,
        GamepadControl.ExtraButton15,
        GamepadControl.ExtraButton16,
    ];

    private readonly object syncGate = new();
    private readonly List<WinMmCachedDevice> winMmDevices = [];
    private long lastWinMmScanTick = -DeviceRescanIntervalMs;

    private delegate int XInputGetStateDelegate(int dwUserIndex, out XInputState state);

    /// <summary>Enumerates all currently connected controllers across XInput and WinMM.</summary>
    public IReadOnlyList<GamepadDeviceDescriptor> EnumerateConnectedDevices()
    {
        var result = new List<GamepadDeviceDescriptor>();

        if (xinputGetState.Value is not null)
        {
            for (var index = 0; index < XInputMaxUsers; index++)
            {
                if (TryReadXInputRaw(index, out _))
                {
                    result.Add(new GamepadDeviceDescriptor(
                        Id: FormatXInputId(index),
                        DisplayName: $"XInput コントローラー #{index + 1}",
                        BackendKind: GamepadBackendKind.XInput,
                        SlotIndex: index));
                }
            }
        }

        lock (syncGate)
        {
            RefreshWinMmCacheLocked(force: true);
            foreach (var device in winMmDevices)
            {
                var suffix = device.IsXInputAlias ? " [XInput互換]" : string.Empty;
                result.Add(new GamepadDeviceDescriptor(
                    Id: FormatWinMmId(device.Slot),
                    DisplayName: $"{device.Name} (USB #{device.Slot + 1}){suffix}",
                    BackendKind: GamepadBackendKind.WinMm,
                    SlotIndex: device.Slot,
                    IsXInputAlias: device.IsXInputAlias));
            }
        }

        return result;
    }

    /// <summary>
    /// Reads the current button and direction state of the requested device
    /// (<see cref="AutoDeviceId"/> prefers connected XInput controllers and
    /// falls back to the first connected generic WinMM controller).
    /// </summary>
    public GamepadSnapshot ReadSnapshot(string? deviceId, double deadzoneRatio = 0.30)
    {
        var clampedDeadzone = Math.Clamp(deadzoneRatio, 0.05, 0.90);
        var normalizedId = string.IsNullOrWhiteSpace(deviceId) ? AutoDeviceId : deviceId.Trim();

        if (!string.Equals(normalizedId, AutoDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDeviceId(normalizedId, out var kind, out var slot))
            {
                return kind == GamepadBackendKind.XInput
                    ? ReadXInputSnapshot(slot, clampedDeadzone)
                    : ReadWinMmSnapshot(slot, clampedDeadzone);
            }

            return GamepadSnapshot.Disconnected;
        }

        // Auto mode: prefer XInput #1..#4 first, then non-XInput WinMM #1..#16.
        for (var i = 0; i < XInputMaxUsers; i++)
        {
            var xinput = ReadXInputSnapshot(i, clampedDeadzone);
            if (xinput.IsConnected)
            {
                return xinput;
            }
        }

        lock (syncGate)
        {
            var now = Environment.TickCount64;
            if (now - lastWinMmScanTick >= DeviceRescanIntervalMs)
            {
                RefreshWinMmCacheLocked(force: true);
            }

            for (var i = 0; i < winMmDevices.Count; i++)
            {
                var dev = winMmDevices[i];
                if (dev.IsXInputAlias)
                {
                    continue;
                }

                if (TryReadWinMmSnapshotLocked(dev, clampedDeadzone, out var snapshot))
                {
                    return snapshot;
                }
            }

            // Fallback: if a WinMM slot is flagged as XInput alias but XInput DLL failed to report it
            for (var i = 0; i < winMmDevices.Count; i++)
            {
                if (TryReadWinMmSnapshotLocked(winMmDevices[i], clampedDeadzone, out var snapshot))
                {
                    return snapshot;
                }
            }
        }

        return GamepadSnapshot.Disconnected;
    }

    public static string FormatXInputId(int slot) => $"xinput:{slot}";

    public static string FormatWinMmId(int slot) => $"winmm:{slot}";

    public static bool TryParseDeviceId(string? deviceId, out GamepadBackendKind kind, out int slot)
    {
        kind = default;
        slot = -1;
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return false;
        }

        if (deviceId.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(deviceId.AsSpan(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out slot) &&
            slot is >= 0 and < XInputMaxUsers)
        {
            kind = GamepadBackendKind.XInput;
            return true;
        }

        if (deviceId.StartsWith("winmm:", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(deviceId.AsSpan(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out slot) &&
            slot is >= 0 and < WinMmMaxSlots)
        {
            kind = GamepadBackendKind.WinMm;
            return true;
        }

        return false;
    }

    internal static uint ConvertXInputStateToMask(XInputGamepad gamepad, double deadzoneRatio)
    {
        uint mask = 0;

        if ((gamepad.wButtons & 0x0001) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadUp);
        if ((gamepad.wButtons & 0x0002) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadDown);
        if ((gamepad.wButtons & 0x0004) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadLeft);
        if ((gamepad.wButtons & 0x0008) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadRight);
        if ((gamepad.wButtons & 0x0010) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.Start);
        if ((gamepad.wButtons & 0x0020) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.Back);
        if ((gamepad.wButtons & 0x0040) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickClick);
        if ((gamepad.wButtons & 0x0080) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.RightStickClick);
        if ((gamepad.wButtons & 0x0100) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftShoulder);
        if ((gamepad.wButtons & 0x0200) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.RightShoulder);
        if ((gamepad.wButtons & 0x1000) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.ButtonA);
        if ((gamepad.wButtons & 0x2000) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.ButtonB);
        if ((gamepad.wButtons & 0x4000) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.ButtonX);
        if ((gamepad.wButtons & 0x8000) != 0) mask |= GamepadSnapshot.MaskFor(GamepadControl.ButtonY);

        if (gamepad.bLeftTrigger >= 64) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftTrigger);
        if (gamepad.bRightTrigger >= 64) mask |= GamepadSnapshot.MaskFor(GamepadControl.RightTrigger);

        var lx = NormalizeSignedShort(gamepad.sThumbLX);
        var ly = NormalizeSignedShort(gamepad.sThumbLY);
        if (lx < -deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickLeft);
        if (lx > deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickRight);
        if (ly > deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickUp);
        if (ly < -deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickDown);

        var rx = NormalizeSignedShort(gamepad.sThumbRX);
        var ry = NormalizeSignedShort(gamepad.sThumbRY);
        if (rx < -deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.RightStickLeft);
        if (rx > deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.RightStickRight);
        if (ry > deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.RightStickUp);
        if (ry < -deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.RightStickDown);

        return mask;
    }

    internal static uint ConvertWinMmStateToMask(
        in JoyInfoEx info,
        in JoyAxisRange xRange,
        in JoyAxisRange yRange,
        bool hasPov,
        double deadzoneRatio)
    {
        uint mask = 0;

        var nx = xRange.Normalize(info.dwXpos);
        var ny = yRange.Normalize(info.dwYpos);
        if (nx < -deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickLeft);
        if (nx > deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickRight);
        // WinMM Y axis has minimum at top (Up) and maximum at bottom (Down).
        if (ny < -deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickUp);
        if (ny > deadzoneRatio) mask |= GamepadSnapshot.MaskFor(GamepadControl.LeftStickDown);

        if (hasPov && info.dwPOV <= 35999)
        {
            var pov = info.dwPOV;
            if (pov <= 4500 || pov >= 31500) mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadUp);
            if (pov is >= 4500 and <= 13500) mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadRight);
            if (pov is >= 13500 and <= 22500) mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadDown);
            if (pov is >= 22500 and <= 31500) mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadLeft);
        }

        for (var i = 0; i < WinMmButtonControls.Length; i++)
        {
            if ((info.dwButtons & (1u << i)) != 0)
            {
                mask |= GamepadSnapshot.MaskFor(WinMmButtonControls[i]);
            }
        }

        return mask;
    }

    private GamepadSnapshot ReadXInputSnapshot(int slot, double deadzoneRatio)
    {
        if (!TryReadXInputRaw(slot, out var state))
        {
            return GamepadSnapshot.Disconnected;
        }

        var mask = ConvertXInputStateToMask(state.Gamepad, deadzoneRatio);
        return new GamepadSnapshot(
            IsConnected: true,
            DeviceId: FormatXInputId(slot),
            DeviceName: $"XInput コントローラー #{slot + 1}",
            PressedMask: mask);
    }

    private GamepadSnapshot ReadWinMmSnapshot(int slot, double deadzoneRatio)
    {
        lock (syncGate)
        {
            var dev = FindWinMmDeviceLocked(slot);
            if (dev is null)
            {
                var now = Environment.TickCount64;
                if (now - lastWinMmScanTick >= DeviceRescanIntervalMs)
                {
                    RefreshWinMmCacheLocked(force: true);
                    dev = FindWinMmDeviceLocked(slot);
                }
            }

            if (dev is not null && TryReadWinMmSnapshotLocked(dev, deadzoneRatio, out var snapshot))
            {
                return snapshot;
            }
        }

        return GamepadSnapshot.Disconnected;
    }

    private WinMmCachedDevice? FindWinMmDeviceLocked(int slot)
    {
        for (var i = 0; i < winMmDevices.Count; i++)
        {
            if (winMmDevices[i].Slot == slot)
            {
                return winMmDevices[i];
            }
        }

        return null;
    }

    private bool TryReadWinMmSnapshotLocked(
        WinMmCachedDevice device,
        double deadzoneRatio,
        out GamepadSnapshot snapshot)
    {
        var info = new JoyInfoEx
        {
            dwSize = (uint)Marshal.SizeOf<JoyInfoEx>(),
            dwFlags = JoyReturnAll,
        };

        if (joyGetPosEx((uint)device.Slot, ref info) != 0)
        {
            snapshot = GamepadSnapshot.Disconnected;
            return false;
        }

        var mask = ConvertWinMmStateToMask(info, device.XRange, device.YRange, device.HasPov, deadzoneRatio);
        snapshot = new GamepadSnapshot(
            IsConnected: true,
            DeviceId: FormatWinMmId(device.Slot),
            DeviceName: $"{device.Name} (USB #{device.Slot + 1})",
            PressedMask: mask);
        return true;
    }

    private void RefreshWinMmCacheLocked(bool force)
    {
        var now = Environment.TickCount64;
        if (!force && now - lastWinMmScanTick < DeviceRescanIntervalMs)
        {
            return;
        }

        lastWinMmScanTick = now;
        winMmDevices.Clear();

        try
        {
            var maxDevs = Math.Min((int)joyGetNumDevs(), WinMmMaxSlots);
            if (maxDevs <= 0)
            {
                return;
            }

            var xinputVidPids = GetXInputVidPidPairs();
            var capsSize = (uint)Marshal.SizeOf<JoyCapsW>();

            for (var slot = 0; slot < maxDevs; slot++)
            {
                if (joyGetDevCapsW((uint)slot, out var caps, capsSize) != 0)
                {
                    continue;
                }

                // Verify the device is actually plugged in by polling once
                var probe = new JoyInfoEx
                {
                    dwSize = (uint)Marshal.SizeOf<JoyInfoEx>(),
                    dwFlags = JoyReturnAll,
                };
                if (joyGetPosEx((uint)slot, ref probe) != 0)
                {
                    continue;
                }

                var rawName = string.IsNullOrWhiteSpace(caps.szPname) ? $"USB Gamepad #{slot + 1}" : caps.szPname.Trim();
                var isAlias = xinputVidPids.Contains((caps.wMid, caps.wPid));

                winMmDevices.Add(new WinMmCachedDevice(
                    Slot: slot,
                    Name: rawName,
                    XRange: new JoyAxisRange(caps.wXmin, caps.wXmax),
                    YRange: new JoyAxisRange(caps.wYmin, caps.wYmax),
                    HasPov: (caps.wCaps & JoyCapsHasPov) != 0,
                    IsXInputAlias: isAlias));
            }
        }
        catch (Exception)
        {
            // Keep running safely if multimedia joystick driver is unavailable
        }
    }

    private static bool TryReadXInputRaw(int index, out XInputState state)
    {
        state = default;
        var fn = xinputGetState.Value;
        if (fn is null || index is < 0 or >= XInputMaxUsers)
        {
            return false;
        }

        try
        {
            return fn(index, out state) == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static double NormalizeSignedShort(short value) =>
        value < 0 ? value / 32768.0 : value / 32767.0;

    private static XInputGetStateDelegate? LoadXInputGetState()
    {
        ReadOnlySpan<string> candidates = ["xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll"];
        foreach (var dll in candidates)
        {
            if (NativeLibrary.TryLoad(dll, out var handle) &&
                NativeLibrary.TryGetExport(handle, "XInputGetState", out var proc))
            {
                return Marshal.GetDelegateForFunctionPointer<XInputGetStateDelegate>(proc);
            }
        }

        return null;
    }

    /// <summary>
    /// Uses RawInput HID device names (which include "IG_" for XInput devices)
    /// to avoid double-polling the same Xbox controller through both XInput and WinMM.
    /// </summary>
    private static HashSet<(ushort Vid, ushort Pid)> GetXInputVidPidPairs()
    {
        var pairs = new HashSet<(ushort, ushort)>();
        try
        {
            uint deviceCount = 0;
            var elemSize = (uint)Marshal.SizeOf<RawInputDeviceListEntry>();
            if (GetRawInputDeviceList(null, ref deviceCount, elemSize) != 0 || deviceCount == 0)
            {
                return pairs;
            }

            var list = new RawInputDeviceListEntry[deviceCount];
            if (GetRawInputDeviceList(list, ref deviceCount, elemSize) == uint.MaxValue)
            {
                return pairs;
            }

            var nameBuffer = new char[512];
            for (var i = 0; i < deviceCount; i++)
            {
                if (list[i].dwType != RimTypeHid)
                {
                    continue;
                }

                uint charCount = (uint)nameBuffer.Length;
                if (GetRawInputDeviceInfoW(list[i].hDevice, RidiDeviceName, nameBuffer, ref charCount) == uint.MaxValue ||
                    charCount == 0)
                {
                    continue;
                }

                var devName = new string(nameBuffer, 0, (int)Math.Min(charCount, (uint)nameBuffer.Length)).TrimEnd('\0');
                if (!devName.Contains("IG_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (TryExtractHexToken(devName, "VID_", out var vid) &&
                    TryExtractHexToken(devName, "PID_", out var pid))
                {
                    pairs.Add((vid, pid));
                }
            }
        }
        catch (Exception)
        {
            // Ignore RawInput enumeration errors
        }

        return pairs;
    }

    internal static bool TryExtractHexToken(string source, string prefix, out ushort value)
    {
        value = 0;
        var idx = source.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0 || idx + prefix.Length + 4 > source.Length)
        {
            return false;
        }

        return ushort.TryParse(
            source.AsSpan(idx + prefix.Length, 4),
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out value);
    }

    // --- Interop structs and constants ---------------------------------------

    private const uint JoyReturnAll = 0x000000FF;
    private const uint JoyCapsHasPov = 0x0010;
    private const uint RimTypeHid = 2;
    private const uint RidiDeviceName = 0x20000007;

    private sealed record WinMmCachedDevice(
        int Slot,
        string Name,
        JoyAxisRange XRange,
        JoyAxisRange YRange,
        bool HasPov,
        bool IsXInputAlias);

    internal readonly record struct JoyAxisRange(uint Min, uint Max)
    {
        public double Normalize(uint raw)
        {
            if (Max <= Min)
            {
                return 0.0;
            }

            var span = (double)(Max - Min);
            var clamped = Math.Clamp((double)raw, Min, Max);
            return ((clamped - Min) / span) * 2.0 - 1.0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XInputGamepad
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XInputState
    {
        public uint dwPacketNumber;
        public XInputGamepad Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JoyInfoEx
    {
        public uint dwSize;
        public uint dwFlags;
        public uint dwXpos;
        public uint dwYpos;
        public uint dwZpos;
        public uint dwRpos;
        public uint dwUpos;
        public uint dwVpos;
        public uint dwButtons;
        public uint dwButtonNumber;
        public uint dwPOV;
        public uint dwReserved1;
        public uint dwReserved2;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    internal struct JoyCapsW
    {
        public ushort wMid;
        public ushort wPid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint wXmin;
        public uint wXmax;
        public uint wYmin;
        public uint wYmax;
        public uint wZmin;
        public uint wZmax;
        public uint wNumButtons;
        public uint wPeriodMin;
        public uint wPeriodMax;
        public uint wRmin;
        public uint wRmax;
        public uint wUmin;
        public uint wUmax;
        public uint wVmin;
        public uint wVmax;
        public uint wCaps;
        public uint wMaxAxes;
        public uint wNumAxes;
        public uint wMaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szRegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szOEMVxD;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDeviceListEntry
    {
        public nint hDevice;
        public uint dwType;
    }

    [DllImport("winmm.dll")]
    private static extern uint joyGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint joyGetDevCapsW(nuint uJoyID, out JoyCapsW pjc, uint cbjc);

    [DllImport("winmm.dll")]
    private static extern uint joyGetPosEx(uint uJoyID, ref JoyInfoEx pji);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [Out] RawInputDeviceListEntry[]? pRawInputDeviceList,
        ref uint puiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfoW(
        nint hDevice,
        uint uiCommand,
        [Out] char[]? pData,
        ref uint pcbSize);
}
