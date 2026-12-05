namespace Mz1500.Core.Input;

/// <summary>
/// Logical buttons and directional inputs exposed by Windows game controllers
/// (both XInput gamepads and generic WinMM/DirectInput controllers).
/// </summary>
public enum GamepadControl
{
    DPadUp = 0,
    DPadDown = 1,
    DPadLeft = 2,
    DPadRight = 3,
    LeftStickUp = 4,
    LeftStickDown = 5,
    LeftStickLeft = 6,
    LeftStickRight = 7,
    RightStickUp = 8,
    RightStickDown = 9,
    RightStickLeft = 10,
    RightStickRight = 11,
    ButtonA = 12,
    ButtonB = 13,
    ButtonX = 14,
    ButtonY = 15,
    LeftShoulder = 16,
    RightShoulder = 17,
    LeftTrigger = 18,
    RightTrigger = 19,
    Back = 20,
    Start = 21,
    LeftStickClick = 22,
    RightStickClick = 23,
    ExtraButton13 = 24,
    ExtraButton14 = 25,
    ExtraButton15 = 26,
    ExtraButton16 = 27,
}

/// <summary>Display metadata for a <see cref="GamepadControl"/>.</summary>
public sealed record GamepadControlDescriptor(GamepadControl Control, string DisplayName, bool IsLeftStickDirection = false);

/// <summary>Catalog of all assignable controller inputs in display order.</summary>
public static class GamepadControlCatalog
{
    public static IReadOnlyList<GamepadControlDescriptor> All { get; } =
    [
        new(GamepadControl.DPadUp, "十字キー ↑ (D-Pad Up)"),
        new(GamepadControl.DPadDown, "十字キー ↓ (D-Pad Down)"),
        new(GamepadControl.DPadLeft, "十字キー ← (D-Pad Left)"),
        new(GamepadControl.DPadRight, "十字キー → (D-Pad Right)"),
        new(GamepadControl.ButtonA, "ボタン A / ボタン 1 (×)"),
        new(GamepadControl.ButtonB, "ボタン B / ボタン 2 (○)"),
        new(GamepadControl.ButtonX, "ボタン X / ボタン 3 (□)"),
        new(GamepadControl.ButtonY, "ボタン Y / ボタン 4 (△)"),
        new(GamepadControl.LeftShoulder, "LB / L1 / ボタン 5"),
        new(GamepadControl.RightShoulder, "RB / R1 / ボタン 6"),
        new(GamepadControl.LeftTrigger, "LT / L2 / ボタン 7"),
        new(GamepadControl.RightTrigger, "RT / R2 / ボタン 8"),
        new(GamepadControl.Back, "Back / Select / ボタン 9"),
        new(GamepadControl.Start, "Start / Options / ボタン 10"),
        new(GamepadControl.LeftStickClick, "L3 (左スティック押込) / ボタン 11"),
        new(GamepadControl.RightStickClick, "R3 (右スティック押込) / ボタン 12"),
        new(GamepadControl.LeftStickUp, "左スティック ↑", IsLeftStickDirection: true),
        new(GamepadControl.LeftStickDown, "左スティック ↓", IsLeftStickDirection: true),
        new(GamepadControl.LeftStickLeft, "左スティック ←", IsLeftStickDirection: true),
        new(GamepadControl.LeftStickRight, "左スティック →", IsLeftStickDirection: true),
        new(GamepadControl.RightStickUp, "右スティック ↑"),
        new(GamepadControl.RightStickDown, "右スティック ↓"),
        new(GamepadControl.RightStickLeft, "右スティック ←"),
        new(GamepadControl.RightStickRight, "右スティック →"),
        new(GamepadControl.ExtraButton13, "拡張ボタン 13"),
        new(GamepadControl.ExtraButton14, "拡張ボタン 14"),
        new(GamepadControl.ExtraButton15, "拡張ボタン 15"),
        new(GamepadControl.ExtraButton16, "拡張ボタン 16"),
    ];

    public static string GetDisplayName(GamepadControl control)
    {
        foreach (var item in All)
        {
            if (item.Control == control)
            {
                return item.DisplayName;
            }
        }

        return control.ToString();
    }
}

/// <summary>Emulator-level host actions assignable to controller buttons.</summary>
public enum GamepadEmulatorAction
{
    None = 0,
    TogglePause = 1,
    Pause = 2,
    Resume = 3,
    QuickSave = 4,
    QuickLoad = 5,
    Rewind = 6,
    Forward = 7,
}

/// <summary>Describes an MZ-1500 keyboard matrix key or emulator host action selectable for controller mapping.</summary>
public sealed record MzKeyOption(
    int VirtualKeyCode,
    string DisplayName,
    GamepadEmulatorAction EmulatorAction = GamepadEmulatorAction.None)
{
    public bool IsEmulatorAction => EmulatorAction != GamepadEmulatorAction.None;

    public override string ToString() => DisplayName;
}

/// <summary>All keys present in the MZ-1500 <see cref="KeyboardMatrix"/> plus assignable emulator host actions.</summary>
public static class MzKeyCatalog
{
    public const int VirtualKeyShift = 0x10;
    public const int VirtualKeyCtrl = 0x11;

    public static IReadOnlyList<MzKeyOption> All { get; } = BuildCatalog();

    public static int IndexOfVirtualKey(int virtualKeyCode)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (!All[i].IsEmulatorAction && All[i].VirtualKeyCode == virtualKeyCode)
            {
                return i;
            }
        }

        return 0;
    }

    public static int IndexOfBinding(GamepadBinding? binding)
    {
        if (binding is null)
        {
            return 0;
        }

        if (binding.EmulatorAction != GamepadEmulatorAction.None)
        {
            for (var i = 0; i < All.Count; i++)
            {
                if (All[i].EmulatorAction == binding.EmulatorAction)
                {
                    return i;
                }
            }

            return 0;
        }

        return IndexOfVirtualKey(binding.VirtualKeyCode);
    }

    public static string GetDisplayName(int virtualKeyCode)
    {
        var index = IndexOfVirtualKey(virtualKeyCode);
        return index > 0 ? All[index].DisplayName : All[0].DisplayName;
    }

    public static bool IsSupportedVirtualKey(int virtualKeyCode)
    {
        if (virtualKeyCode <= 0)
        {
            return false;
        }

        for (var i = 1; i < All.Count; i++)
        {
            if (!All[i].IsEmulatorAction && All[i].VirtualKeyCode == virtualKeyCode)
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<MzKeyOption> BuildCatalog()
    {
        var list = new List<MzKeyOption>
        {
            new(0, "(未割り当て)"),
            // Emulator host actions
            new(0, "[操作] ポーズ / 再開 (切替)", GamepadEmulatorAction.TogglePause),
            new(0, "[操作] ポーズ (一時停止)", GamepadEmulatorAction.Pause),
            new(0, "[操作] 再開 (ポーズ解除)", GamepadEmulatorAction.Resume),
            new(0, "[操作] クイックセーブ", GamepadEmulatorAction.QuickSave),
            new(0, "[操作] クイックロード", GamepadEmulatorAction.QuickLoad),
            new(0, "[操作] 巻き戻し (単押し/長押し)", GamepadEmulatorAction.Rewind),
            new(0, "[操作] やり直し / 進める (単押し/長押し)", GamepadEmulatorAction.Forward),
            // Most common game controls first
            new(0x26, "↑ (カーソル上)"),
            new(0x28, "↓ (カーソル下)"),
            new(0x25, "← (カーソル左)"),
            new(0x27, "→ (カーソル右)"),
            new(0x20, "Space"),
            new(0x0D, "Return (Enter)"),
            new(0x10, "Shift"),
            new(0x11, "Ctrl"),
            new(0x09, "Tab"),
            new(0x08, "BS / DEL"),
            new(0x78, "F9 (CLR / HOME)"),
            new(0x2D, "Ins"),
            new(0x2E, "Del"),
            new(0x21, "PageUp (GRAPH)"),
            new(0x22, "PageDown (かな)"),
            // Function keys
            new(0x70, "PF1 (F1)"),
            new(0x71, "PF2 (F2)"),
            new(0x72, "PF3 (F3)"),
            new(0x73, "PF4 (F4)"),
            new(0x74, "PF5 (F5)"),
        };

        for (var digit = '0'; digit <= '9'; digit++)
        {
            list.Add(new(digit, digit.ToString()));
        }

        for (var letter = 'A'; letter <= 'Z'; letter++)
        {
            list.Add(new(letter, letter.ToString()));
        }

        list.Add(new(0xBA, ": (コロン)"));
        list.Add(new(0xBB, "; (セミコロン)"));
        list.Add(new(0xBC, ", (カンマ)"));
        list.Add(new(0xBD, "- (マイナス)"));
        list.Add(new(0xBE, ". (ピリオド)"));
        list.Add(new(0xBF, "/ (スラッシュ)"));
        list.Add(new(0xC0, "@ (アット)"));
        list.Add(new(0xDB, "[ (左角括弧)"));
        list.Add(new(0xDC, "\\ (円記号 / バックスラッシュ)"));
        list.Add(new(0xDD, "] (右角括弧)"));
        list.Add(new(0xDE, "^ (キャレット)"));
        list.Add(new(0xE2, "_ (アンダースコア)"));

        return list;
    }
}

/// <summary>Maps one <see cref="GamepadControl"/> to an MZ-1500 virtual key or an emulator host action.</summary>
public sealed class GamepadBinding
{
    public GamepadControl Control { get; set; }

    /// <summary>Windows virtual key code used by <see cref="KeyboardMatrix"/>; 0 means unassigned.</summary>
    public int VirtualKeyCode { get; set; }

    /// <summary>Optional emulator host action (pause/resume/quick save/load/rewind/forward).</summary>
    public GamepadEmulatorAction EmulatorAction { get; set; }

    /// <summary>When true, holds Shift (VK 0x10) together with <see cref="VirtualKeyCode"/>.</summary>
    public bool WithShift { get; set; }

    /// <summary>When true, toggles press state at the configured rapid-fire rate while held.</summary>
    public bool RapidFire { get; set; }

    public GamepadBinding Clone() => new()
    {
        Control = Control,
        VirtualKeyCode = VirtualKeyCode,
        EmulatorAction = EmulatorAction,
        WithShift = WithShift,
        RapidFire = RapidFire,
    };
}

/// <summary>Named controller-to-keyboard mapping preset.</summary>
public sealed class GamepadProfile
{
    public string Name { get; set; } = "標準 (矢印キー + Space)";

    /// <summary>
    /// When true, left analog stick directions share the D-Pad bindings so
    /// either the D-Pad or the left thumbstick moves in games automatically.
    /// </summary>
    public bool LinkLeftStickToDpad { get; set; } = true;

    public List<GamepadBinding> Bindings { get; set; } = [];

    public GamepadBinding? FindBinding(GamepadControl control)
    {
        for (var i = 0; i < Bindings.Count; i++)
        {
            if (Bindings[i].Control == control)
            {
                return Bindings[i];
            }
        }

        return null;
    }

    public GamepadBinding GetOrCreateBinding(GamepadControl control)
    {
        var existing = FindBinding(control);
        if (existing is not null)
        {
            return existing;
        }

        var created = new GamepadBinding { Control = control };
        Bindings.Add(created);
        return created;
    }

    public GamepadProfile Clone(string? newName = null) => new()
    {
        Name = string.IsNullOrWhiteSpace(newName) ? Name : newName,
        LinkLeftStickToDpad = LinkLeftStickToDpad,
        Bindings = Bindings.Select(b => b.Clone()).ToList(),
    };

    public static List<GamepadProfile> CreateDefaultProfiles() =>
    [
        CreateCursorDefault(),
        CreateNumpad8246Default(),
        CreateWasdDefault(),
    ];

    public static GamepadProfile CreateCursorDefault() => new()
    {
        Name = "標準 (矢印キー + Space)",
        LinkLeftStickToDpad = true,
        Bindings =
        [
            new() { Control = GamepadControl.DPadUp, VirtualKeyCode = 0x26 },
            new() { Control = GamepadControl.DPadDown, VirtualKeyCode = 0x28 },
            new() { Control = GamepadControl.DPadLeft, VirtualKeyCode = 0x25 },
            new() { Control = GamepadControl.DPadRight, VirtualKeyCode = 0x27 },
            new() { Control = GamepadControl.ButtonA, VirtualKeyCode = 0x20 },
            new() { Control = GamepadControl.ButtonB, VirtualKeyCode = 0x0D },
            new() { Control = GamepadControl.ButtonX, VirtualKeyCode = 'Z' },
            new() { Control = GamepadControl.ButtonY, VirtualKeyCode = 'X' },
            new() { Control = GamepadControl.LeftShoulder, VirtualKeyCode = MzKeyCatalog.VirtualKeyShift },
            new() { Control = GamepadControl.RightShoulder, VirtualKeyCode = 0x20, RapidFire = true },
            new() { Control = GamepadControl.Back, VirtualKeyCode = '1' },
            new() { Control = GamepadControl.Start, VirtualKeyCode = 0x0D },
        ],
    };

    public static GamepadProfile CreateNumpad8246Default() => new()
    {
        Name = "テンキー移動 (8・2・4・6 + Space)",
        LinkLeftStickToDpad = true,
        Bindings =
        [
            new() { Control = GamepadControl.DPadUp, VirtualKeyCode = '8' },
            new() { Control = GamepadControl.DPadDown, VirtualKeyCode = '2' },
            new() { Control = GamepadControl.DPadLeft, VirtualKeyCode = '4' },
            new() { Control = GamepadControl.DPadRight, VirtualKeyCode = '6' },
            new() { Control = GamepadControl.ButtonA, VirtualKeyCode = 0x20 },
            new() { Control = GamepadControl.ButtonB, VirtualKeyCode = 0x0D },
            new() { Control = GamepadControl.ButtonX, VirtualKeyCode = 'Z' },
            new() { Control = GamepadControl.ButtonY, VirtualKeyCode = 'X' },
            new() { Control = GamepadControl.LeftShoulder, VirtualKeyCode = '5' },
            new() { Control = GamepadControl.RightShoulder, VirtualKeyCode = 0x20, RapidFire = true },
            new() { Control = GamepadControl.Back, VirtualKeyCode = '1' },
            new() { Control = GamepadControl.Start, VirtualKeyCode = 0x0D },
        ],
    };

    public static GamepadProfile CreateWasdDefault() => new()
    {
        Name = "WASD + Space / Z",
        LinkLeftStickToDpad = true,
        Bindings =
        [
            new() { Control = GamepadControl.DPadUp, VirtualKeyCode = 'W' },
            new() { Control = GamepadControl.DPadDown, VirtualKeyCode = 'S' },
            new() { Control = GamepadControl.DPadLeft, VirtualKeyCode = 'A' },
            new() { Control = GamepadControl.DPadRight, VirtualKeyCode = 'D' },
            new() { Control = GamepadControl.ButtonA, VirtualKeyCode = 0x20 },
            new() { Control = GamepadControl.ButtonB, VirtualKeyCode = 'Z' },
            new() { Control = GamepadControl.ButtonX, VirtualKeyCode = 'X' },
            new() { Control = GamepadControl.ButtonY, VirtualKeyCode = 0x0D },
            new() { Control = GamepadControl.LeftShoulder, VirtualKeyCode = MzKeyCatalog.VirtualKeyShift },
            new() { Control = GamepadControl.RightShoulder, VirtualKeyCode = 0x20, RapidFire = true },
            new() { Control = GamepadControl.Back, VirtualKeyCode = '1' },
            new() { Control = GamepadControl.Start, VirtualKeyCode = 0x0D },
        ],
    };
}

/// <summary>Snapshot of the pressed controls of one controller at a single poll.</summary>
public readonly record struct GamepadSnapshot(
    bool IsConnected,
    string DeviceId,
    string DeviceName,
    uint PressedMask)
{
    public static GamepadSnapshot Disconnected => new(false, string.Empty, string.Empty, 0);

    public bool IsPressed(GamepadControl control) => (PressedMask & (1u << (int)control)) != 0;

    public static uint MaskFor(GamepadControl control) => 1u << (int)control;
}

/// <summary>
/// Translates a <see cref="GamepadSnapshot"/> into MZ-1500 virtual key codes
/// according to a <see cref="GamepadProfile"/>, handling left-stick linking,
/// Shift modifiers and phase-aligned rapid fire.
/// </summary>
public sealed class GamepadKeyMapper
{
    private const int ControlCount = 32;
    private readonly long[] pressStartFrames = new long[ControlCount];
    private uint previousPressedMask;

    public void Reset()
    {
        previousPressedMask = 0;
        Array.Clear(pressStartFrames, 0, pressStartFrames.Length);
    }

    /// <summary>
    /// Computes the virtual keys to hold for the current frame into
    /// <paramref name="outputVirtualKeys"/> and returns the number of keys written.
    /// </summary>
    public int ResolvePressedKeys(
        GamepadSnapshot snapshot,
        GamepadProfile profile,
        long frameNumber,
        int rapidFireHz,
        Span<int> outputVirtualKeys)
    {
        if (!snapshot.IsConnected || snapshot.PressedMask == 0)
        {
            Reset();
            return 0;
        }

        var effectiveMask = snapshot.PressedMask;
        if (profile.LinkLeftStickToDpad)
        {
            effectiveMask = MergeLeftStickIntoDpad(effectiveMask);
        }

        // Record the frame each newly pressed input began so rapid fire fires immediately on frame 0.
        for (var i = 0; i < ControlCount; i++)
        {
            var bit = 1u << i;
            if ((effectiveMask & bit) != 0 && (previousPressedMask & bit) == 0)
            {
                pressStartFrames[i] = frameNumber;
            }
        }

        previousPressedMask = effectiveMask;

        var periodFrames = Math.Max(2, (int)Math.Round(60.0 / Math.Clamp(rapidFireHz, 1, 30)));
        var onFrames = Math.Max(1, periodFrames / 2);
        var count = 0;

        for (var i = 0; i < profile.Bindings.Count; i++)
        {
            var binding = profile.Bindings[i];
            if (binding.EmulatorAction != GamepadEmulatorAction.None || binding.VirtualKeyCode <= 0)
            {
                continue;
            }

            if (profile.LinkLeftStickToDpad && binding.Control is
                    GamepadControl.LeftStickUp or
                    GamepadControl.LeftStickDown or
                    GamepadControl.LeftStickLeft or
                    GamepadControl.LeftStickRight)
            {
                continue;
            }

            var controlIndex = (int)binding.Control;
            if ((uint)controlIndex >= ControlCount || (effectiveMask & (1u << controlIndex)) == 0)
            {
                continue;
            }

            if (binding.RapidFire)
            {
                var elapsed = Math.Max(0, frameNumber - pressStartFrames[controlIndex]);
                if ((elapsed % periodFrames) >= onFrames)
                {
                    continue;
                }
            }

            count = AppendUnique(outputVirtualKeys, count, binding.VirtualKeyCode);
            if (binding.WithShift)
            {
                count = AppendUnique(outputVirtualKeys, count, MzKeyCatalog.VirtualKeyShift);
            }
        }

        return count;
    }

    /// <summary>
    /// Computes the bitmask of <see cref="GamepadEmulatorAction"/> values currently held
    /// by <paramref name="snapshot"/> according to <paramref name="profile"/>.
    /// </summary>
    public static uint ResolveEmulatorActionMask(GamepadSnapshot snapshot, GamepadProfile profile)
    {
        if (!snapshot.IsConnected || snapshot.PressedMask == 0)
        {
            return 0;
        }

        var effectiveMask = snapshot.PressedMask;
        if (profile.LinkLeftStickToDpad)
        {
            effectiveMask = MergeLeftStickIntoDpad(effectiveMask);
        }

        uint actionMask = 0;
        for (var i = 0; i < profile.Bindings.Count; i++)
        {
            var binding = profile.Bindings[i];
            if (binding.EmulatorAction == GamepadEmulatorAction.None)
            {
                continue;
            }

            if (profile.LinkLeftStickToDpad && binding.Control is
                    GamepadControl.LeftStickUp or
                    GamepadControl.LeftStickDown or
                    GamepadControl.LeftStickLeft or
                    GamepadControl.LeftStickRight)
            {
                continue;
            }

            var controlIndex = (int)binding.Control;
            if ((uint)controlIndex < ControlCount && (effectiveMask & (1u << controlIndex)) != 0)
            {
                actionMask |= 1u << (int)binding.EmulatorAction;
            }
        }

        return actionMask;
    }

    private static uint MergeLeftStickIntoDpad(uint mask)
    {
        if ((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftStickUp)) != 0)
        {
            mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadUp);
        }

        if ((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftStickDown)) != 0)
        {
            mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadDown);
        }

        if ((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftStickLeft)) != 0)
        {
            mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadLeft);
        }

        if ((mask & GamepadSnapshot.MaskFor(GamepadControl.LeftStickRight)) != 0)
        {
            mask |= GamepadSnapshot.MaskFor(GamepadControl.DPadRight);
        }

        return mask;
    }

    private static int AppendUnique(Span<int> target, int count, int virtualKeyCode)
    {
        for (var i = 0; i < count; i++)
        {
            if (target[i] == virtualKeyCode)
            {
                return count;
            }
        }

        if (count < target.Length)
        {
            target[count++] = virtualKeyCode;
        }

        return count;
    }
}

/// <summary>Edge-triggered and hold transitions produced by mapped emulator host actions.</summary>
public readonly record struct GamepadHostActionTransitions(
    bool TogglePauseTriggered,
    bool PauseTriggered,
    bool ResumeTriggered,
    bool QuickSaveTriggered,
    bool QuickLoadTriggered,
    bool RewindPressed,
    bool RewindReleased,
    bool ForwardPressed,
    bool ForwardReleased);

/// <summary>Tracks per-frame host action bitmasks to detect rising/falling edges cleanly.</summary>
public sealed class GamepadHostActionTracker
{
    private uint previousActionMask;

    public void Reset() => previousActionMask = 0;

    public GamepadHostActionTransitions Update(uint currentActionMask)
    {
        var rising = currentActionMask & ~previousActionMask;
        var falling = previousActionMask & ~currentActionMask;
        previousActionMask = currentActionMask;

        static bool Has(uint mask, GamepadEmulatorAction action) =>
            (mask & (1u << (int)action)) != 0;

        return new GamepadHostActionTransitions(
            TogglePauseTriggered: Has(rising, GamepadEmulatorAction.TogglePause),
            PauseTriggered: Has(rising, GamepadEmulatorAction.Pause),
            ResumeTriggered: Has(rising, GamepadEmulatorAction.Resume),
            QuickSaveTriggered: Has(rising, GamepadEmulatorAction.QuickSave),
            QuickLoadTriggered: Has(rising, GamepadEmulatorAction.QuickLoad),
            RewindPressed: Has(rising, GamepadEmulatorAction.Rewind),
            RewindReleased: Has(falling, GamepadEmulatorAction.Rewind),
            ForwardPressed: Has(rising, GamepadEmulatorAction.Forward),
            ForwardReleased: Has(falling, GamepadEmulatorAction.Forward));
    }
}
