using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
/// Shared monochrome styling and label metadata for the 3 menu categories.
/// </summary>
public static class MenuCategoryTheme
{
    private static readonly IBrush NeutralBadgeBg = new SolidColorBrush(Color.FromArgb(0x18, 0x94, 0x9C, 0xA8));
    private static readonly IBrush NeutralBadgeBorder = new SolidColorBrush(Color.FromArgb(0x3D, 0x94, 0x9C, 0xA8));

    public static IBrush GetBackground(MenuCategory _) => NeutralBadgeBg;

    public static IBrush GetBorder(MenuCategory _) => NeutralBadgeBorder;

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
/// Monochrome vector icon used inside dropdown menu items.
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

    protected override Type StyleKeyOverride => typeof(PathIcon);

    public MenuGlyphIcon()
    {
        Width = 14;
        Height = 14;
        Opacity = 0.85;
    }

    public static MenuGlyphIcon Create(string pathData, MenuCategory category = MenuCategory.Standard) =>
        new()
        {
            Data = Geometry.Parse(pathData),
            Category = category,
        };
}

/// <summary>
/// Compact horizontal icon + text control for tab headers, section titles, and buttons.
/// </summary>
public sealed class IconText : StackPanel
{
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<IconText, string>(nameof(Text), string.Empty);

    public static readonly StyledProperty<string> IconDataProperty =
        AvaloniaProperty.Register<IconText, string>(nameof(IconData), string.Empty);

    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<IconText, double>(nameof(IconSize), 14.0);

    public static readonly StyledProperty<double> IconOpacityProperty =
        AvaloniaProperty.Register<IconText, double>(nameof(IconOpacity), 0.85);

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<IconText>();

    public static readonly StyledProperty<FontWeight> FontWeightProperty =
        TextElement.FontWeightProperty.AddOwner<IconText>();

    private readonly PathIcon icon;
    private readonly TextBlock label;

    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string IconData
    {
        get => GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public double IconOpacity
    {
        get => GetValue(IconOpacityProperty);
        set => SetValue(IconOpacityProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public IconText()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 6;
        VerticalAlignment = VerticalAlignment.Center;

        icon = new PathIcon
        {
            Width = 14,
            Height = 14,
            Opacity = 0.85,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
        };

        Children.Add(icon);
        Children.Add(label);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            label.Text = Text;
        }
        else if (change.Property == IconDataProperty)
        {
            icon.Data = string.IsNullOrEmpty(IconData) ? null : Geometry.Parse(IconData);
        }
        else if (change.Property == IconSizeProperty)
        {
            icon.Width = IconSize;
            icon.Height = IconSize;
        }
        else if (change.Property == IconOpacityProperty)
        {
            icon.Opacity = IconOpacity;
        }
    }
}

/// <summary>
/// Top-level menu bar header with a monochrome theme-matching vector icon and label.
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
            Opacity = 0.88,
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
            FontWeight = FontWeight.Medium,
            Opacity = 0.68,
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
    public const string Info = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z";
    public const string Library = "M4 6H2v14c0 1.1.9 2 2 2h14v-2H4V6zm16-4H8c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm-1 9H9V9h10v2zm-4 4H9v-2h6v2zm4-8H9V5h10v2z";
    public const string Search = "M15.5 14h-.79l-.28-.27A6.47 6.47 0 0 0 16 9.5 6.5 6.5 0 1 0 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z";
    public const string Merge = "M17 20.41 18.41 19 15 15.59 13.59 17 17 20.41zM7.5 8H11v5.59L5.59 19 7 20.41l6-6V8h3.5L12 3.5 7.5 8z";
    public const string Split = "M14 4l2.29 2.29-2.88 2.88 1.42 1.42 2.88-2.88L20 10V4h-6zm-4 0H4v6l2.29-2.29 4.71 4.7V20h2v-8.41l-5.29-5.3L10 4z";
    public const string ArchiveZip = "M20 6h-8l-2-2H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2zm-6 10h-2v-2h2v2zm0-4h-2v-2h2v2zm2 2h-2v-2h2v2zm-2-6v2h-2V8h2z";
    public const string More = "M6 10a2 2 0 1 0 0 4 2 2 0 0 0 0-4zm6 0a2 2 0 1 0 0 4 2 2 0 0 0 0-4zm6 0a2 2 0 1 0 0 4 2 2 0 0 0 0-4z";
    public const string Clock = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm0 18a8 8 0 1 1 0-16 8 8 0 0 1 0 16zm.5-13H11v6l5.25 3.15.75-1.23-4.5-2.67V7z";
    public const string Aspect = "M19 3H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm0 16H5V5h14v14zm-2-6h-2v2h-2v2h4v-4zm-6-6H7v4h2V9h2V7z";
    public const string Palette = "M12 3a9 9 0 0 0 0 18c.83 0 1.5-.67 1.5-1.5 0-.39-.15-.74-.39-1.01-.23-.26-.38-.61-.38-.99 0-.83.67-1.5 1.5-1.5H16a5 5 0 0 0 5-5c0-4.42-4.03-8-9-8zm-5.5 9a1.5 1.5 0 1 1 0-3 1.5 1.5 0 0 1 0 3zm3-4a1.5 1.5 0 1 1 0-3 1.5 1.5 0 0 1 0 3zm5 0a1.5 1.5 0 1 1 0-3 1.5 1.5 0 0 1 0 3zm3 4a1.5 1.5 0 1 1 0-3 1.5 1.5 0 0 1 0 3z";
    public const string Edit = "M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04a1 1 0 0 0 0-1.41l-2.34-2.34a1 1 0 0 0-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z";
    public const string Sliders = "M3 17v2h6v-2H3zM3 5v2h10V5H3zm10 16v-2h8v-2h-8v-2h-2v6h2zM7 9v2H3v2h4v2h2V9H7zm14 4v-2H11v2h10zm-6-4h2V7h4V5h-4V3h-2v6z";
}
