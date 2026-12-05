using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Mz1500.Gui;

/// <summary>
/// Functional classification shown in menus so users can distinguish
/// stock MZ-1500 features, official expansion hardware, and emulator extras.
/// </summary>
public enum MenuCategory
{
    Standard,
    Expansion,
    Emulator,
}

/// <summary>
/// Shared colors and badge styling for the 3 menu categories.
/// </summary>
public static class MenuCategoryTheme
{
    // Sky blue (stock MZ-1500), Amber (MZ expansion), Violet (emulator feature)
    private static readonly IBrush StandardFg = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly IBrush StandardBg = new SolidColorBrush(Color.FromArgb(0x22, 0x38, 0xBD, 0xF8));
    private static readonly IBrush StandardBorder = new SolidColorBrush(Color.FromArgb(0x55, 0x38, 0xBD, 0xF8));

    private static readonly IBrush ExpansionFg = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly IBrush ExpansionBg = new SolidColorBrush(Color.FromArgb(0x22, 0xFB, 0xBF, 0x24));
    private static readonly IBrush ExpansionBorder = new SolidColorBrush(Color.FromArgb(0x55, 0xFB, 0xBF, 0x24));

    private static readonly IBrush EmulatorFg = new SolidColorBrush(Color.FromRgb(0xC0, 0x84, 0xFC));
    private static readonly IBrush EmulatorBg = new SolidColorBrush(Color.FromArgb(0x22, 0xC0, 0x84, 0xFC));
    private static readonly IBrush EmulatorBorder = new SolidColorBrush(Color.FromArgb(0x55, 0xC0, 0x84, 0xFC));

    public static IBrush GetForeground(MenuCategory category) => category switch
    {
        MenuCategory.Standard => StandardFg,
        MenuCategory.Expansion => ExpansionFg,
        _ => EmulatorFg,
    };

    public static IBrush GetBackground(MenuCategory category) => category switch
    {
        MenuCategory.Standard => StandardBg,
        MenuCategory.Expansion => ExpansionBg,
        _ => EmulatorBg,
    };

    public static IBrush GetBorder(MenuCategory category) => category switch
    {
        MenuCategory.Standard => StandardBorder,
        MenuCategory.Expansion => ExpansionBorder,
        _ => EmulatorBorder,
    };

    public static string GetBadgeText(MenuCategory category) => category switch
    {
        MenuCategory.Standard => "MZ標準",
        MenuCategory.Expansion => "MZ拡張",
        _ => "独自",
    };

    public static string GetTooltipDescription(MenuCategory category) => category switch
    {
        MenuCategory.Standard => "MZ-1500 標準機能",
        MenuCategory.Expansion => "MZ-1500 拡張機能",
        _ => "エミュレータ独自機能",
    };
}

/// <summary>
/// Colored vector icon used inside dropdown menu items.
/// </summary>
public sealed class MenuGlyphIcon : PathIcon
{
    public static readonly StyledProperty<MenuCategory> CategoryProperty =
        AvaloniaProperty.Register<MenuGlyphIcon, MenuCategory>(nameof(Category), MenuCategory.Standard);

    public MenuCategory Category
    {
        get => GetValue(CategoryProperty);
        set => SetValue(CategoryProperty, value);
    }

    public MenuGlyphIcon()
    {
        Width = 14;
        Height = 14;
        Foreground = MenuCategoryTheme.GetForeground(Category);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CategoryProperty)
        {
            Foreground = MenuCategoryTheme.GetForeground(Category);
        }
    }
}

/// <summary>
/// Top-level menu bar header with a category-colored vector icon and label.
/// </summary>
public sealed class TopMenuTitle : StackPanel
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<TopMenuTitle, string>(nameof(Title), string.Empty);

    public static readonly StyledProperty<string> IconPathProperty =
        AvaloniaProperty.Register<TopMenuTitle, string>(nameof(IconPath), string.Empty);

    public static readonly StyledProperty<MenuCategory> CategoryProperty =
        AvaloniaProperty.Register<TopMenuTitle, MenuCategory>(nameof(Category), MenuCategory.Standard);

    public static readonly StyledProperty<bool> ShowLabelProperty =
        AvaloniaProperty.Register<TopMenuTitle, bool>(nameof(ShowLabel), true);

    private readonly PathIcon icon;
    private readonly AccessText label;

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string IconPath
    {
        get => GetValue(IconPathProperty);
        set => SetValue(IconPathProperty, value);
    }

    public MenuCategory Category
    {
        get => GetValue(CategoryProperty);
        set => SetValue(CategoryProperty, value);
    }

    public bool ShowLabel
    {
        get => GetValue(ShowLabelProperty);
        set => SetValue(ShowLabelProperty, value);
    }

    public TopMenuTitle()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 5;
        VerticalAlignment = VerticalAlignment.Center;

        icon = new PathIcon
        {
            Width = 13,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = MenuCategoryTheme.GetForeground(Category),
        };
        label = new AccessText
        {
            VerticalAlignment = VerticalAlignment.Center,
        };

        Children.Add(icon);
        Children.Add(label);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty)
        {
            label.Text = Title;
        }
        else if (change.Property == IconPathProperty)
        {
            icon.Data = string.IsNullOrEmpty(IconPath) ? null : Geometry.Parse(IconPath);
        }
        else if (change.Property == CategoryProperty)
        {
            icon.Foreground = MenuCategoryTheme.GetForeground(Category);
        }
        else if (change.Property == ShowLabelProperty)
        {
            label.IsVisible = ShowLabel;
            Spacing = ShowLabel ? 5 : 0;
        }
    }
}

/// <summary>
/// Dropdown menu item header showing an aligned label on the left and a subtle
/// classification pill badge ("MZ標準" / "MZ拡張" / "独自") on the right.
/// </summary>
public sealed class MenuHeaderLabel : Grid
{
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<MenuHeaderLabel, string>(nameof(Text), string.Empty);

    public static readonly StyledProperty<MenuCategory> CategoryProperty =
        AvaloniaProperty.Register<MenuHeaderLabel, MenuCategory>(nameof(Category), MenuCategory.Standard);

    public static readonly StyledProperty<bool> ShowBadgeProperty =
        AvaloniaProperty.Register<MenuHeaderLabel, bool>(nameof(ShowBadge), true);

    private readonly AccessText textBlock;
    private readonly Border badgeBorder;
    private readonly TextBlock badgeText;

    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public MenuCategory Category
    {
        get => GetValue(CategoryProperty);
        set => SetValue(CategoryProperty, value);
    }

    public bool ShowBadge
    {
        get => GetValue(ShowBadgeProperty);
        set => SetValue(ShowBadgeProperty, value);
    }

    public MenuHeaderLabel()
    {
        MinWidth = 225;
        VerticalAlignment = VerticalAlignment.Center;
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        textBlock = new AccessText
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        };

        badgeText = new TextBlock
        {
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };

        badgeBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText,
        };

        SetColumn(textBlock, 0);
        SetColumn(badgeBorder, 1);
        Children.Add(textBlock);
        Children.Add(badgeBorder);

        ApplyCategory();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            textBlock.Text = Text;
        }
        else if (change.Property == CategoryProperty)
        {
            ApplyCategory();
        }
        else if (change.Property == ShowBadgeProperty)
        {
            badgeBorder.IsVisible = ShowBadge;
        }
    }

    private void ApplyCategory()
    {
        badgeBorder.Background = MenuCategoryTheme.GetBackground(Category);
        badgeBorder.BorderBrush = MenuCategoryTheme.GetBorder(Category);
        badgeText.Foreground = MenuCategoryTheme.GetForeground(Category);
        badgeText.Text = MenuCategoryTheme.GetBadgeText(Category);
    }
}

/// <summary>
/// Compact 24x24 vector path constants for menu and toolbar icons.
/// </summary>
public static class MenuIcons
{
    public const string Machine = "M4 6a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6zm2 0v8h12V6H6zm-3 12h18v2H3v-2z";
    public const string Hardware = "M9 2v2H7a2 2 0 0 0-2 2v2H3v2h2v4H3v2h2v2a2 2 0 0 0 2 2h2v2h2v-2h2v2h2v-2h2a2 2 0 0 0 2-2v-2h2v-2h-2v-4h2V8h-2V6a2 2 0 0 0-2-2h-2V2h-2v2h-2V2H9zm0 6h6v8H9V8z";
    public const string Floppy = "M5 3a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V7.4L16.6 3H5zm2 2h7v4H7V5zm5 8a3 3 0 1 1 0 6 3 3 0 0 1 0-6z";
    public const string QuickDisk = "M4 4h16v16H4V4zm2 2v12h12V6H6zm6 2a4 4 0 1 1 0 8 4 4 0 0 1 0-8zm0 2.5a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3z";
    public const string Tape = "M4 6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2H4zm4 4a2 2 0 1 1 0 4 2 2 0 0 1 0-4zm8 0a2 2 0 1 1 0 4 2 2 0 0 1 0-4zm-6 1h4v2h-4v-2z";
    public const string Input = "M7 6a5 5 0 0 0-5 5v2a5 5 0 0 0 5 5h10a5 5 0 0 0 5-5v-2a5 5 0 0 0-5-5H7zm0 3h2v2h2v2H9v2H7v-2H5v-2h2V9zm8.5 1a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3zm3 2a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3z";
    public const string Sound = "M3 9v6h4l5 5V4L7 9H3zm13.5 3A4.5 4.5 0 0 0 14 7.97v8.05c1.48-.73 2.5-2.25 2.5-4.02zM14 3.23v2.06c2.89.86 5 3.54 5 6.71s-2.11 5.85-5 6.71v2.06c4.01-.91 7-4.49 7-8.77s-2.99-7.86-7-8.77z";
    public const string Screen = "M3 4a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h7v2H7v2h10v-2h-3v-2h7a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2H3zm0 2h18v10H3V6z";
    public const string Capture = "M9 4 7.17 6H4a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-3.17L15 4H9zm3 5a4 4 0 1 1 0 8 4 4 0 0 1 0-8z";
    public const string State = "M13 3a9 9 0 0 0-9 9H1l4 4 4-4H6a7 7 0 1 1 2.05 4.95l-1.42 1.42A9 9 0 1 0 13 3zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z";

    public const string Pause = "M6 5h4v14H6V5zm8 0h4v14h-4V5z";
    public const string Reset = "M17.65 6.35A7.95 7.95 0 0 0 12 4a8 8 0 1 0 8 8h-2a6 6 0 1 1-1.76-4.24L13 11h7V4l-2.35 2.35z";
    public const string Folder = "M10 4H4a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-8l-2-2z";
    public const string Settings = "M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8zm8.94 3a7.96 7.96 0 0 0-.47-1.13l1.39-1.39-1.41-1.41-1.39 1.39c-.36-.2-.74-.35-1.13-.47L17.5 6h-2l-.43 1.99c-.39.12-.77.27-1.13.47L12.55 7.07 11.14 8.48l1.39 1.39c-.2.36-.35.74-.47 1.13L10.07 11.5v2l1.99.43c.12.39.27.77.47 1.13l-1.39 1.39 1.41 1.41 1.39-1.39c.36.2.74.35 1.13.47l.43 1.99h2l.43-1.99c.39-.12.77-.27 1.13-.47l1.39 1.39 1.41-1.41-1.39-1.39c.2-.36.35-.74.47-1.13l1.99-.43v-2l-1.99-.43z";
    public const string PowerExit = "M13 3h-2v10h2V3zm4.83 2.17-1.42 1.42A6.92 6.92 0 0 1 19 12a7 7 0 1 1-11.41-5.41L6.17 5.17A8.93 8.93 0 0 0 3 12a9 9 0 0 0 18 0c0-2.74-1.23-5.19-3.17-6.83z";
    public const string Insert = "M5 20h14v-2H5v2zm7-14-5 5h3v4h4v-4h3l-5-5z";
    public const string Eject = "M5 17h14v2H5v-2zm7-12L5.33 15h13.34L12 5z";
    public const string Lock = "M12 2a5 5 0 0 0-5 5v3H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-8a2 2 0 0 0-2-2h-1V7a5 5 0 0 0-5-5zm-3 5a3 3 0 1 1 6 0v3H9V7z";
    public const string Play = "M8 5v14l11-7L8 5z";
    public const string Rewind = "M11 18V6l-8.5 6L11 18zm.5-6 8.5 6V6l-8.5 6z";
    public const string FastForward = "M4 18l8.5-6L4 6v12zm9-12v12l8.5-6L13 6z";
    public const string Save = "M17 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V7l-4-4zm-5 16a3 3 0 1 1 0-6 3 3 0 0 1 0 6zm3-10H5V5h10v4z";
    public const string Load = "M19 9h-4V3H9v6H5l7 7 7-7zM5 18v2h14v-2H5z";
    public const string Video = "M17 10.5V7a1 1 0 0 0-1-1H4a1 1 0 0 0-1 1v10a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-3.5l4 4v-11l-4 4z";
    public const string Copy = "M16 1H4a2 2 0 0 0-2 2v14h2V3h12V1zm3 4H8a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h11a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2zm0 16H8V7h11v14z";
    public const string Fullscreen = "M7 14H5v5h5v-2H7v-3zm-2-4h2V7h3V5H5v5zm12 7h-3v2h5v-5h-2v3zM14 5v2h3v3h2V5h-5z";
    public const string Sparkle = "M12 2l2.4 7.2L22 12l-7.6 2.8L12 22l-2.4-7.2L2 12l7.6-2.8L12 2z";
    public const string Trash = "M6 19a2 2 0 0 0 2 2h8a2 2 0 0 0 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z";
    public const string Keyboard = "M20 5H4a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2zM7 8h2v2H7V8zm0 3h2v2H7v-2zm-3-3h2v2H4V8zm0 3h2v2H4v-2zm4 5H5v-2h3v2zm7 0H9v-2h6v2zm-1-5h-2V8h2v3zm0 2h-2v-1h2v1zm3-2h-2V8h2v3zm0 2h-2v-1h2v1zm3-5h-2v2h2V8zm0 3h-2v2h2v-2zm0 5h-3v-2h3v2z";
    public const string Meter = "M5 9.2h3V19H5V9.2zM10.6 5h2.8v14h-2.8V5zm5.6 8H19v6h-2.8v-6z";
    public const string More = "M6 10a2 2 0 1 0 0 4 2 2 0 0 0 0-4zm6 0a2 2 0 1 0 0 4 2 2 0 0 0 0-4zm6 0a2 2 0 1 0 0 4 2 2 0 0 0 0-4z";
}
