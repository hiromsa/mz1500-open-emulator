using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Mz1500.Core.Input;

namespace Mz1500.Gui;

internal sealed record GamepadDeviceChoice(string Id, string Label)
{
    public override string ToString() => Label;
}

internal sealed record ControllerControlChoice(GamepadControl? Control, string Label)
{
    public override string ToString() => Label;
}

internal static class InputUiHelpers
{
    public static readonly IBrush LiveConnectedBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    public static readonly IBrush LiveDisconnectedBrush = new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77));
    public static readonly IBrush LiveRowHighlightBrush = new SolidColorBrush(Color.FromArgb(0x28, 0x4C, 0xAF, 0x50));
    public static readonly IBrush LiveActivePillBgBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x4C, 0xAF, 0x50));
    public static readonly IBrush LiveInactivePillBgBrush = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));

    private static IReadOnlyList<ControllerControlChoice>? cachedControlChoices;

    public static IReadOnlyList<ControllerControlChoice> GetControllerControlChoices()
    {
        if (cachedControlChoices is not null)
        {
            return cachedControlChoices;
        }

        var list = new List<ControllerControlChoice>(GamepadControlCatalog.All.Count + 1)
        {
            new(null, "（割り当てなし）"),
        };
        foreach (var item in GamepadControlCatalog.All)
        {
            list.Add(new ControllerControlChoice(item.Control, item.DisplayName));
        }

        cachedControlChoices = list;
        return cachedControlChoices;
    }

    public static int IndexOfControllerControl(GamepadControl? control)
    {
        if (control is null)
        {
            return 0;
        }

        var choices = GetControllerControlChoices();
        for (var i = 1; i < choices.Count; i++)
        {
            if (choices[i].Control == control)
            {
                return i;
            }
        }

        return 0;
    }

    public static int? ResolvePhysicalVirtualKey(Key key, string? keySymbol, PhysicalKey physicalKey)
    {
        var resolved = KeyMap.ToVirtualKey(key, keySymbol) ?? PhysicalKeyToVirtualKey(physicalKey);
        if (resolved is null && keySymbol == " ")
        {
            resolved = 0x20;
        }

        return resolved;
    }

    private static int? PhysicalKeyToVirtualKey(PhysicalKey physicalKey) => physicalKey switch
    {
        PhysicalKey.Space => 0x20,
        PhysicalKey.Enter => 0x0D,
        PhysicalKey.Backspace => 0x08,
        PhysicalKey.Tab => 0x09,
        PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight => 0x10,
        PhysicalKey.ControlLeft or PhysicalKey.ControlRight => 0x11,
        PhysicalKey.ArrowUp => 0x26,
        PhysicalKey.ArrowDown => 0x28,
        PhysicalKey.ArrowLeft => 0x25,
        PhysicalKey.ArrowRight => 0x27,
        PhysicalKey.Insert => 0x2D,
        PhysicalKey.Delete => 0x2E,
        PhysicalKey.PageUp => 0x21,
        PhysicalKey.PageDown => 0x22,
        PhysicalKey.F1 => 0x70,
        PhysicalKey.F2 => 0x71,
        PhysicalKey.F3 => 0x72,
        PhysicalKey.F4 => 0x73,
        PhysicalKey.F5 => 0x74,
        PhysicalKey.F9 => 0x78,
        >= PhysicalKey.A and <= PhysicalKey.Z => 'A' + ((int)physicalKey - (int)PhysicalKey.A),
        >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9 => '0' + ((int)physicalKey - (int)PhysicalKey.Digit0),
        _ => null,
    };

    public static void PopulateDeviceComboBox(
        ComboBox comboBox,
        List<GamepadDeviceChoice> fixedLeadingChoices,
        IReadOnlyList<GamepadDeviceDescriptor> connectedDevices,
        string selectedId)
    {
        var items = new List<GamepadDeviceChoice>(fixedLeadingChoices.Count + connectedDevices.Count + 1);
        items.AddRange(fixedLeadingChoices);
        foreach (var device in connectedDevices)
        {
            items.Add(new GamepadDeviceChoice(device.Id, device.DisplayName));
        }

        var selectedIndex = items.FindIndex(
            c => string.Equals(c.Id, selectedId, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0)
        {
            items.Add(new GamepadDeviceChoice(selectedId, $"{selectedId} (未接続)"));
            selectedIndex = items.Count - 1;
        }

        comboBox.ItemsSource = null;
        comboBox.ItemsSource = items;
        comboBox.SelectedIndex = selectedIndex;
    }

    public static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }
}
