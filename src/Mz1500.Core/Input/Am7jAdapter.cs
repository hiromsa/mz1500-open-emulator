namespace Mz1500.Core.Input;

/// <summary>
/// Active-high logical button/direction flags for one ATARI joystick port
/// connected through the AM7J adapter.
/// </summary>
[Flags]
public enum Am7jButtons : byte
{
    None = 0,
    Up = 1 << 0,
    Down = 1 << 1,
    Left = 1 << 2,
    Right = 1 << 3,
    TriggerA = 1 << 4,
    TriggerB = 1 << 5,
    Run = 1 << 6,
    Select = 1 << 7,
}

/// <summary>Per-button binding mapping one Windows controller input to an AM7J signal.</summary>
public sealed class Am7jButtonBinding
{
    public Am7jButtons Target { get; set; }

    public GamepadControl? Control { get; set; }

    public bool RapidFire { get; set; }

    public Am7jButtonBinding Clone() => new()
    {
        Target = Target,
        Control = Control,
        RapidFire = RapidFire,
    };
}

/// <summary>Display metadata for an AM7J controller button.</summary>
public sealed record Am7jButtonDescriptor(Am7jButtons Target, string DisplayName, string KeyboardHint);

/// <summary>Catalog and normalization helpers for AM7J per-button assignments.</summary>
public static class Am7jMappingCatalog
{
    public static IReadOnlyList<Am7jButtonDescriptor> AllButtons { get; } =
    [
        new(Am7jButtons.Up, "↑ 上", "↑"),
        new(Am7jButtons.Down, "↓ 下", "↓"),
        new(Am7jButtons.Left, "← 左", "←"),
        new(Am7jButtons.Right, "→ 右", "→"),
        new(Am7jButtons.TriggerA, "トリガー A", "Z"),
        new(Am7jButtons.TriggerB, "トリガー B", "X"),
        new(Am7jButtons.Run, "RUN", "S"),
        new(Am7jButtons.Select, "SELECT", "A"),
    ];

    public static List<Am7jButtonBinding> CreateDefaultBindings() =>
    [
        new() { Target = Am7jButtons.Up, Control = GamepadControl.DPadUp },
        new() { Target = Am7jButtons.Down, Control = GamepadControl.DPadDown },
        new() { Target = Am7jButtons.Left, Control = GamepadControl.DPadLeft },
        new() { Target = Am7jButtons.Right, Control = GamepadControl.DPadRight },
        new() { Target = Am7jButtons.TriggerA, Control = GamepadControl.ButtonA },
        new() { Target = Am7jButtons.TriggerB, Control = GamepadControl.ButtonB },
        new() { Target = Am7jButtons.Run, Control = GamepadControl.Start },
        new() { Target = Am7jButtons.Select, Control = GamepadControl.Back },
    ];

    public static List<Am7jButtonBinding> CloneBindings(IEnumerable<Am7jButtonBinding> source) =>
        source.Select(b => b.Clone()).ToList();

    public static List<Am7jButtonBinding> NormalizeBindings(IEnumerable<Am7jButtonBinding>? source)
    {
        var defaults = CreateDefaultBindings();
        if (source is null)
        {
            return defaults;
        }

        var byTarget = new Dictionary<Am7jButtons, Am7jButtonBinding>();
        foreach (var item in source)
        {
            if (item is not null)
            {
                byTarget[item.Target] = item.Clone();
            }
        }

        var normalized = new List<Am7jButtonBinding>(defaults.Count);
        foreach (var fallback in defaults)
        {
            normalized.Add(byTarget.TryGetValue(fallback.Target, out var found) ? found : fallback);
        }

        return normalized;
    }
}

/// <summary>
/// Emulates the AM7J ATARI joystick adapter (doujin hardware for MZ-700/MZ-1500
/// created by Kocha Youkan; http://www.maroon.dti.ne.jp/youkan/mz700/joy_am7j.html).
/// Encodes up to two ATARI controllers onto the E008h status port (bits 1-2 for P1,
/// bits 3-4 for P2) using a 128-T-state four-phase serial protocol synchronized
/// with CPU clock phase.
/// </summary>
public sealed class Am7jAdapter
{
    private const byte UnconnectedBits = 0x7E;

    /// <summary>When false (stock machine), E008h bits 1-6 remain fixed high (0x7E).</summary>
    public bool Enabled { get; set; }

    /// <summary>Current controller state on AM7J port 1 (mapped to E008h bits 1-2).</summary>
    public Am7jButtons Port1 { get; set; }

    /// <summary>Current controller state on AM7J port 2 (mapped to E008h bits 3-4).</summary>
    public Am7jButtons Port2 { get; set; }

    /// <summary>Clears transient button states on machine reset while keeping adapter attachment.</summary>
    public void Reset()
    {
        Port1 = Am7jButtons.None;
        Port2 = Am7jButtons.None;
    }

    /// <summary>
    /// Computes the E008h joystick bit mask (bits 1-6, active low) at the given CPU T-state.
    /// </summary>
    public byte ReadPortBits(long tStatesElapsed)
    {
        if (!Enabled)
        {
            return UnconnectedBits;
        }

        var clk = (int)(tStatesElapsed & 0x7F);
        var p1Raw = EncodePortRaw(Port1, clk);
        var p2Raw = EncodePortRaw(Port2, clk);

        // EncodePortRaw returns bit4 (JA2/JB2) and bit3 (JA1/JB1).
        // P1 uses bits 1-2 (shifted right by 2); P2 uses bits 3-4; bits 5-6 remain 1.
        return (byte)(0x60 | p2Raw | (p1Raw >> 2));
    }

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(Enabled);
        writer.Write((byte)Port1);
        writer.Write((byte)Port2);
    }

    internal void LoadState(BinaryReader reader)
    {
        Enabled = reader.ReadBoolean();
        Port1 = (Am7jButtons)reader.ReadByte();
        Port2 = (Am7jButtons)reader.ReadByte();
    }

    private static int EncodePortRaw(Am7jButtons buttons, int clk)
    {
        var js = (int)buttons;
        bool y1 = false;
        bool y0 = false;

        switch (js & 0xC0)
        {
            case 0x40: // RUN: y1=1, y0=1, LEFT+RIGHT
                y1 = true;
                y0 = true;
                js |= 0x0C;
                break;
            case 0x80: // SELECT: y1=0, y0=1, LEFT+RIGHT
                y0 = true;
                js |= 0x0C;
                break;
            case 0xC0: // RUN+SELECT: y1=0, y0=0, LEFT+RIGHT
                js |= 0x0C;
                break;
            default:
                switch (js & 0x03)
                {
                    case 0x01: // UP
                        break;
                    case 0x02: // DOWN
                        y0 = true;
                        break;
                    default: // Center
                        y1 = true;
                        y0 = true;
                        break;
                }
                break;
        }

        // bit4 = 0x10 (JA2/JB2), bit3 = 0x08 (JA1/JB1), active low when pressed/0.
        var val = 0x18;
        if (clk < 38)
        {
            // JA2 = 0 (sync pulse), JA1 = TRG-A
            val &= ~0x10;
            if ((js & 0x10) != 0)
            {
                val &= ~0x08;
            }
        }
        else if (clk < 68)
        {
            // JA2 = y1, JA1 = TRG-B
            if (!y1)
            {
                val &= ~0x10;
            }
            if ((js & 0x20) != 0)
            {
                val &= ~0x08;
            }
        }
        else if (clk < 98)
        {
            // JA2 = y0, JA1 = RIGHT
            if (!y0)
            {
                val &= ~0x10;
            }
            if ((js & 0x08) != 0)
            {
                val &= ~0x08;
            }
        }
        else
        {
            // JA2 = 1, JA1 = LEFT
            if ((js & 0x04) != 0)
            {
                val &= ~0x08;
            }
        }

        return val;
    }
}
