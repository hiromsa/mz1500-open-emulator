using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mz1500.Core.Machine;
using PathShape = Avalonia.Controls.Shapes.Path;

namespace Mz1500.Gui;

/// <summary>
/// On-screen MZ-1500 software keyboard modeled after the original Sharp MZ-1500
/// chassis and keycap color scheme, including the graphic / kanji legends printed
/// on each key that highlight when GRAPH, SHIFT, or カナ mode is active.
/// </summary>
public partial class SoftwareKeyboardWindow : Window
{
    private const double UnitPx = 44.0;
    private const double KeyGapPx = 3.0;
    private const double KeyHeightPx = 44.0;
    private const int GwlExStyle = -20;
    private const long WsExLayered = 0x00080000L;
    private const uint LwaAlpha = 0x00000002;

    private readonly EmulatorRunner runner;
    private readonly Mz1500Machine machine;
    private readonly EmulatorSettings? settings;
    private readonly HostKeyboardSession hostKeyboard;
    private readonly List<KeyCapVisual> keyVisuals = [];
    private readonly HashSet<int> activePointerKeys = [];
    private readonly HashSet<int> stickyLockedKeys = [];
    private readonly List<int> activePulseKeys = [];
    private readonly DispatcherTimer syncTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer pulseReleaseTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };

    private KeyCapVisual? pressedPointerVisual;
    private int pressedPointerSentVk;
    private long pressedPointerTimestampMs;
    private string? lastStatusLabel;
    private bool isGraphVisualActive;
    private bool isKanaVisualActive;
    private bool isHiraganaVisualActive;
    private bool pendingReleaseCtrlAfterKana;
    private bool fontRomApplied;
    private bool controlsInitialized;
    private bool updatingModeRadios;
    private int opacityPercent = 100;

    private enum KeyTone
    {
        Alphanumeric,
        Modifier,
        FunctionBlue,
    }

    private sealed record KeySpec(
        string Primary,
        int VirtualKeyCode,
        double Units = 1.0,
        KeyTone Tone = KeyTone.Alphanumeric,
        string? ShiftLabel = null,
        string? KanaLabel = null,
        int? GraphicFontCode = null,
        bool GraphicIsKanji = false,
        string? BottomSubLabel = null,
        bool IsStickyModifier = false,
        bool IsSpacer = false);

    private sealed class KeyCapVisual
    {
        public required KeySpec Spec { get; init; }
        public required Border OuterBevel { get; init; }
        public required Border TopSurface { get; init; }
        public required Border LockLed { get; init; }
        public required KeyPalette Palette { get; init; }
        public TextBlock? PrimaryText { get; init; }
        public TextBlock? ShiftText { get; init; }
        public TextBlock? KanaText { get; init; }
        public Border? GraphicFrame { get; init; }
        public PathShape? GraphicPath { get; init; }
        public bool IsHovered { get; set; }
    }

    private sealed record KeyPalette(
        IBrush BevelNormal,
        IBrush BevelPressed,
        IBrush TopNormal,
        IBrush TopHover,
        IBrush TopPressed,
        IBrush TopBorderNormal,
        IBrush Foreground,
        IBrush SubForeground,
        IBrush KanaForeground);

    private static readonly KeyPalette AlphaPalette = new(
        BevelNormal: new SolidColorBrush(Color.FromRgb(0x9E, 0x96, 0x80)),
        BevelPressed: new SolidColorBrush(Color.FromRgb(0x7B, 0x74, 0x62)),
        TopNormal: CreateKeyGradient(0xF1, 0xEB, 0xDA, 0xE2, 0xD9, 0xC1),
        TopHover: CreateKeyGradient(0xF8, 0xF4, 0xE7, 0xEC, 0xE5, 0xD0),
        TopPressed: CreateKeyGradient(0xD5, 0xCC, 0xB3, 0xCC, 0xC2, 0xA8),
        TopBorderNormal: new SolidColorBrush(Color.FromRgb(0xFB, 0xF7, 0xED)),
        Foreground: new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x28)),
        SubForeground: new SolidColorBrush(Color.FromRgb(0x36, 0x3D, 0x47)),
        KanaForeground: new SolidColorBrush(Color.FromRgb(0x6D, 0x67, 0x57)));

    private static readonly KeyPalette ModifierPalette = new(
        BevelNormal: new SolidColorBrush(Color.FromRgb(0x7B, 0x77, 0x6C)),
        BevelPressed: new SolidColorBrush(Color.FromRgb(0x5E, 0x5B, 0x52)),
        TopNormal: CreateKeyGradient(0xCD, 0xC8, 0xBC, 0xBA, 0xB5, 0xA8),
        TopHover: CreateKeyGradient(0xD8, 0xD4, 0xC9, 0xC6, 0xC1, 0xB5),
        TopPressed: CreateKeyGradient(0xAE, 0xA9, 0x9C, 0xA4, 0x9F, 0x92),
        TopBorderNormal: new SolidColorBrush(Color.FromRgb(0xE1, 0xDC, 0xD1)),
        Foreground: new SolidColorBrush(Color.FromRgb(0x1C, 0x20, 0x26)),
        SubForeground: new SolidColorBrush(Color.FromRgb(0x3E, 0x44, 0x4E)),
        KanaForeground: new SolidColorBrush(Color.FromRgb(0x56, 0x53, 0x4B)));

    private static readonly KeyPalette FunctionBluePalette = new(
        BevelNormal: new SolidColorBrush(Color.FromRgb(0x23, 0x3A, 0x52)),
        BevelPressed: new SolidColorBrush(Color.FromRgb(0x18, 0x29, 0x3A)),
        TopNormal: CreateKeyGradient(0x52, 0x7D, 0xA8, 0x3E, 0x65, 0x8D),
        TopHover: CreateKeyGradient(0x5F, 0x8C, 0xB8, 0x49, 0x73, 0x9E),
        TopPressed: CreateKeyGradient(0x37, 0x5A, 0x7D, 0x2F, 0x4E, 0x6E),
        TopBorderNormal: new SolidColorBrush(Color.FromRgb(0x75, 0xA0, 0xCA)),
        Foreground: new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFA)),
        SubForeground: new SolidColorBrush(Color.FromRgb(0xD8, 0xE5, 0xF2)),
        KanaForeground: new SolidColorBrush(Color.FromRgb(0xD8, 0xE5, 0xF2)));

    // Modifier indicator & highlight brushes
    private static readonly IBrush ShiftLockLedBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x1C));
    private static readonly IBrush GraphLockLedBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly IBrush KanaLockLedBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly IBrush HiraganaLockLedBrush = new SolidColorBrush(Color.FromRgb(0xEC, 0x48, 0x99));
    private static readonly IBrush ShiftActiveTextBrush = new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09));
    private static readonly IBrush KanaActiveTextBrush = new SolidColorBrush(Color.FromRgb(0x1B, 0x6E, 0x2D));
    private static readonly IBrush HiraganaActiveTextBrush = new SolidColorBrush(Color.FromRgb(0xAD, 0x14, 0x57));

    // Graphic print box brushes (normal printed look vs GRAPH active highlighted look)
    private static readonly IBrush GraphicFrameBgNormal = new SolidColorBrush(Color.FromRgb(0xE0, 0xD8, 0xC3));
    private static readonly IBrush GraphicFrameBorderNormal = new SolidColorBrush(Color.FromRgb(0x88, 0x81, 0x6F));
    private static readonly IBrush GraphicGlyphNormal = new SolidColorBrush(Color.FromRgb(0x2F, 0x35, 0x3D));
    private static readonly IBrush GraphicFrameBgActive = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0x80));
    private static readonly IBrush GraphicFrameBorderActive = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly IBrush GraphicGlyphActive = Brushes.White;
    private static readonly IBrush KanjiNormalBrush = new SolidColorBrush(Color.FromRgb(0x52, 0x4E, 0x42));
    private static readonly IBrush KanjiActiveBrush = new SolidColorBrush(Color.FromRgb(0x0D, 0x47, 0xA1));

    private static readonly Transform PressedTransform = new TranslateTransform(0, 1.5);
    private static readonly Transform UnpressedTransform = new TranslateTransform(0, 0);
    private static readonly Transform GraphicNormalScale = new ScaleTransform(1.0, 1.0);
    private static readonly Transform GraphicActiveScale = new ScaleTransform(1.22, 1.22);

    // parameterless constructor required by XAML runtime loader (AVLN3001)
    public SoftwareKeyboardWindow()
        : this(new EmulatorRunner(new Mz1500Machine()), new Mz1500Machine(), null, null)
    {
    }

    public SoftwareKeyboardWindow(EmulatorRunner runner, Mz1500Machine machine)
        : this(runner, machine, null, null)
    {
    }

    public SoftwareKeyboardWindow(
        EmulatorRunner runner,
        Mz1500Machine machine,
        EmulatorSettings? settings,
        HostKeyboardSession? hostKeyboard = null)
    {
        InitializeComponent();
        this.runner = runner;
        this.machine = machine;
        this.settings = settings;
        this.hostKeyboard = hostKeyboard ?? new HostKeyboardSession();
        opacityPercent = Math.Clamp(settings?.SoftwareKeyboardOpacityPercent ?? 100, 25, 100);
        KeyboardOpacitySlider.Value = opacityPercent;
        KeyboardOpacityText.Text = $"{opacityPercent}%";
        controlsInitialized = true;

        BuildKeyboardLayout();

        syncTimer.Tick += (_, _) => UpdateKeyVisualStates();
        pulseReleaseTimer.Tick += (_, _) =>
        {
            CancelActivePulse();
            UpdateKeyVisualStates();
        };
        Opened += (_, _) =>
        {
            TryUpgradeGlyphsFromFontRom();
            ApplyWindowOpacity();
            UpdateKeyVisualStates();
            syncTimer.Start();
        };
        Deactivated += (_, _) => ReleaseTransientPointerKey();
        Closed += (_, _) =>
        {
            syncTimer.Stop();
            pulseReleaseTimer.Stop();
            ReleaseAllSoftwareKeys();
            this.settings?.Save();
        };

        // Forward physical keyboard presses even while the software keyboard window is focused.
        AddHandler(KeyDownEvent, OnHostKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnHostKeyUp, RoutingStrategies.Tunnel);
    }

    internal int InteractiveKeyCount => keyVisuals.Count;
    internal int GraphicKeyCount => keyVisuals.Count(v => v.Spec.GraphicFontCode.HasValue);

    private static LinearGradientBrush CreateKeyGradient(
        byte r1, byte g1, byte b1,
        byte r2, byte g2, byte b2) =>
        new()
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(r1, g1, b1), 0.0),
                new GradientStop(Color.FromRgb(r2, g2, b2), 1.0),
            },
        };

    private void BuildKeyboardLayout()
    {
        // Top-left F1..F5
        ReadOnlySpan<KeySpec> fnKeys =
        [
            new("F1", 0x70, 1.48, KeyTone.FunctionBlue),
            new("F2", 0x71, 1.48, KeyTone.FunctionBlue),
            new("F3", 0x72, 1.48, KeyTone.FunctionBlue),
            new("F4", 0x73, 1.48, KeyTone.FunctionBlue),
            new("F5", 0x74, 1.48, KeyTone.FunctionBlue),
        ];
        foreach (var spec in fnKeys)
        {
            FunctionKeysPanel.Children.Add(CreateKeyControl(spec, heightPx: 32, widthPx: 64));
        }

        // Top-right INST / DEL
        EditKeysPanel.Children.Add(CreateKeyControl(
            new KeySpec("INST", 0x2D, 1.45, KeyTone.Modifier, BottomSubLabel: "CLR"),
            heightPx: 32,
            widthPx: 64));
        EditKeysPanel.Children.Add(CreateKeyControl(
            new KeySpec("DEL", 0x2E, 1.45, KeyTone.Modifier, BottomSubLabel: "HOME"),
            heightPx: 32,
            widthPx: 64));

        // Main rows (each totals 16.00 units)
        KeySpec[][] mainRows =
        [
            [
                new("GRAPH", 0x21, 1.25, KeyTone.Modifier),
                new("1", '1', 1.0, ShiftLabel: "!", KanaLabel: "ア", GraphicFontCode: 0xD0, GraphicIsKanji: true),
                new("2", '2', 1.0, ShiftLabel: "\"", KanaLabel: "イ", GraphicFontCode: 0xD1, GraphicIsKanji: true),
                new("3", '3', 1.0, ShiftLabel: "#", KanaLabel: "ウ", GraphicFontCode: 0xD2, GraphicIsKanji: true),
                new("4", '4', 1.0, ShiftLabel: "$", KanaLabel: "エ", GraphicFontCode: 0xD3, GraphicIsKanji: true),
                new("5", '5', 1.0, ShiftLabel: "%", KanaLabel: "オ", GraphicFontCode: 0xD4, GraphicIsKanji: true),
                new("6", '6', 1.0, ShiftLabel: "&", KanaLabel: "ナ", GraphicFontCode: 0xD5, GraphicIsKanji: true),
                new("7", '7', 1.0, ShiftLabel: "'", KanaLabel: "ニ", GraphicFontCode: 0xD6, GraphicIsKanji: true),
                new("8", '8', 1.0, ShiftLabel: "(", KanaLabel: "ヌ", GraphicFontCode: 0xD7, GraphicIsKanji: true),
                new("9", '9', 1.0, ShiftLabel: ")", KanaLabel: "ネ", GraphicFontCode: 0xD8, GraphicIsKanji: true),
                new("0", '0', 1.0, ShiftLabel: "π", KanaLabel: "ノ", GraphicFontCode: 0xD9, GraphicIsKanji: true),
                new("-", 0xBD, 1.0, ShiftLabel: "¥", KanaLabel: "ヤ", GraphicFontCode: 0xDA, GraphicIsKanji: true),
                new("+", 0xDE, 1.0, ShiftLabel: "£", KanaLabel: "ユ", GraphicFontCode: 0xDB, GraphicIsKanji: true),
                new("*", 0xDC, 1.0, ShiftLabel: "\\", KanaLabel: "ヨ", GraphicFontCode: 0xDC, GraphicIsKanji: true),
                new("BREAK", 0x08, 1.75, KeyTone.Modifier),
            ],
            [
                new("英数", 0x09, 1.50, KeyTone.Modifier),
                new("Q", 'Q', 1.0, KanaLabel: "カ", GraphicFontCode: 0x72),
                new("W", 'W', 1.0, KanaLabel: "キ", GraphicFontCode: 0x73),
                new("E", 'E', 1.0, KanaLabel: "ク", GraphicFontCode: 0x32),
                new("R", 'R', 1.0, KanaLabel: "ケ", GraphicFontCode: 0x33),
                new("T", 'T', 1.0, KanaLabel: "コ", GraphicFontCode: 0x71),
                new("Y", 'Y', 1.0, KanaLabel: "ハ", GraphicFontCode: 0x3D),
                new("U", 'U', 1.0, KanaLabel: "ヒ", GraphicFontCode: 0x70),
                new("I", 'I', 1.0, KanaLabel: "フ", GraphicFontCode: 0x3C),
                new("O", 'O', 1.0, KanaLabel: "ヘ", GraphicFontCode: 0x77),
                new("P", 'P', 1.0, KanaLabel: "ホ", GraphicFontCode: 0x76),
                new("@", 0xC0, 1.0, KanaLabel: "ワ", GraphicFontCode: 0x6D),
                new("(", 0xDB, 1.0, ShiftLabel: "↑", KanaLabel: "ヲ", GraphicFontCode: 0x36),
                new("=", 0x78, 1.0, KanaLabel: "ン", GraphicFontCode: 0x7B),
                new("カナ", 0x22, 1.50, KeyTone.Modifier),
            ],
            [
                new("CTRL", 0x11, 1.75, KeyTone.Modifier, IsStickyModifier: true),
                new("A", 'A', 1.0, KanaLabel: "サ", GraphicFontCode: 0x5C),
                new("S", 'S', 1.0, KanaLabel: "シ", GraphicFontCode: 0x5D),
                new("D", 'D', 1.0, KanaLabel: "ス", GraphicFontCode: 0x1C),
                new("F", 'F', 1.0, KanaLabel: "セ", GraphicFontCode: 0x1D),
                new("G", 'G', 1.0, KanaLabel: "ソ", GraphicFontCode: 0x1F),
                new("H", 'H', 1.0, KanaLabel: "マ", GraphicFontCode: 0x5F),
                new("J", 'J', 1.0, KanaLabel: "ミ", GraphicFontCode: 0x1E),
                new("K", 'K', 1.0, KanaLabel: "ム", GraphicFontCode: 0x5E),
                new("L", 'L', 1.0, KanaLabel: "メ", GraphicFontCode: 0x78),
                new(";", 0xBB, 1.0, KanaLabel: "モ", GraphicFontCode: 0x79),
                new(":", 0xBA, 1.0, KanaLabel: "゛", GraphicFontCode: 0x7A),
                new(")", 0xDD, 1.0, ShiftLabel: "↓", KanaLabel: "゜", GraphicFontCode: 0x4A),
                new("CR", 0x0D, 2.25, KeyTone.Modifier),
            ],
            [
                new("SHIFT", 0x10, 2.00, KeyTone.Modifier, IsStickyModifier: true),
                new("Z", 'Z', 1.0, KanaLabel: "タ", GraphicFontCode: 0x5A),
                new("X", 'X', 1.0, KanaLabel: "チ", GraphicFontCode: 0x53),
                new("C", 'C', 1.0, KanaLabel: "ツ", GraphicFontCode: 0x44),
                new("V", 'V', 1.0, KanaLabel: "テ", GraphicFontCode: 0x46),
                new("B", 'B', 1.0, KanaLabel: "ト", GraphicFontCode: 0x41),
                new("N", 'N', 1.0, KanaLabel: "ラ", GraphicFontCode: 0x43),
                new("M", 'M', 1.0, KanaLabel: "リ", GraphicFontCode: 0x56),
                new(",", 0xBC, 1.0, ShiftLabel: "<", KanaLabel: "ル", GraphicFontCode: 0x42),
                new(".", 0xBE, 1.0, ShiftLabel: ">", KanaLabel: "レ", GraphicFontCode: 0x4D),
                new("/", 0xBF, 1.0, ShiftLabel: "←", KanaLabel: "ロ", GraphicFontCode: 0x4E),
                new("?", 0xE2, 1.0, ShiftLabel: "→", KanaLabel: "ー", GraphicFontCode: 0x47),
                new("SHIFT", 0x10, 3.00, KeyTone.Modifier, IsStickyModifier: true),
            ],
            [
                new("", 0, 3.25, IsSpacer: true),
                new("", 0x20, 8.75),
                new("", 0, 4.00, IsSpacer: true),
            ],
        ];

        foreach (var row in mainRows)
        {
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = KeyGapPx,
            };

            foreach (var spec in row)
            {
                var width = spec.Units * UnitPx + Math.Max(0, spec.Units - 1) * KeyGapPx;
                if (spec.IsSpacer)
                {
                    rowPanel.Children.Add(new Border { Width = width, Height = KeyHeightPx });
                }
                else
                {
                    rowPanel.Children.Add(CreateKeyControl(spec, KeyHeightPx, width));
                }
            }

            MainRowsPanel.Children.Add(rowPanel);
        }

        // Cross-shaped cursor keys
        AddCursorKey(new KeySpec("↑", 0x26, 1.0, KeyTone.Alphanumeric), row: 0, column: 1);
        AddCursorKey(new KeySpec("←", 0x25, 1.0, KeyTone.Alphanumeric), row: 1, column: 0);
        AddCursorKey(new KeySpec("→", 0x27, 1.0, KeyTone.Alphanumeric), row: 1, column: 2);
        AddCursorKey(new KeySpec("↓", 0x28, 1.0, KeyTone.Alphanumeric), row: 2, column: 1);

        fontRomApplied = HasLoadedFontRom();
    }

    private void AddCursorKey(KeySpec spec, int row, int column)
    {
        var key = CreateKeyControl(spec, heightPx: 44, widthPx: 44);
        Grid.SetRow(key, row);
        Grid.SetColumn(key, column);
        CursorGrid.Children.Add(key);
    }

    private Control CreateKeyControl(KeySpec spec, double heightPx, double widthPx)
    {
        var palette = spec.Tone switch
        {
            KeyTone.FunctionBlue => FunctionBluePalette,
            KeyTone.Modifier => ModifierPalette,
            _ => AlphaPalette,
        };

        var lockLed = new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(5, 2, 5, 0),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top,
        };

        var legend = BuildLegendContent(spec, palette);

        var topSurface = new Border
        {
            Background = palette.TopNormal,
            BorderBrush = palette.TopBorderNormal,
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(3.5),
            Child = new Grid
            {
                Children =
                {
                    legend.Control,
                    lockLed,
                },
            },
        };

        var outerBevel = new Border
        {
            Width = widthPx,
            Height = heightPx,
            CornerRadius = new CornerRadius(5),
            Background = palette.BevelNormal,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)),
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(2.5, 1.5, 2.5, 4.5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = topSurface,
        };

        if (spec.VirtualKeyCode == 0x08) // BREAK
        {
            ToolTip.SetTip(outerBevel, "BREAK キー（中断するには SHIFT をロックして BREAK を押してください）");
        }
        else if (spec.VirtualKeyCode == 0x21) // GRAPH
        {
            ToolTip.SetTip(outerBevel, "GRAPH: グラフィック・漢字入力に切替（再クリックで英数に戻る）");
        }
        else if (spec.VirtualKeyCode == 0x22) // カナ
        {
            ToolTip.SetTip(outerBevel, "カナ: カタカナ入力に切替（CTRL をロックして押すと ひらがな モードに切替）");
        }
        else if (spec.VirtualKeyCode == 0x09) // 英数
        {
            ToolTip.SetTip(outerBevel, "英数: 英数入力モードに戻す");
        }
        else if (spec.IsStickyModifier)
        {
            ToolTip.SetTip(outerBevel, $"{spec.Primary}: クリックでロック固定 / 再クリックで解除");
        }

        var visual = new KeyCapVisual
        {
            Spec = spec,
            OuterBevel = outerBevel,
            TopSurface = topSurface,
            LockLed = lockLed,
            Palette = palette,
            PrimaryText = legend.PrimaryText,
            ShiftText = legend.ShiftText,
            KanaText = legend.KanaText,
            GraphicFrame = legend.GraphicFrame,
            GraphicPath = legend.GraphicPath,
        };
        keyVisuals.Add(visual);

        outerBevel.PointerEntered += (_, _) =>
        {
            visual.IsHovered = true;
            ApplySingleVisualState(visual, IsShiftVisualActive(), IsGraphVisualActive(), isKanaVisualActive, isHiraganaVisualActive);
        };
        outerBevel.PointerExited += (_, _) =>
        {
            visual.IsHovered = false;
            ApplySingleVisualState(visual, IsShiftVisualActive(), IsGraphVisualActive(), isKanaVisualActive, isHiraganaVisualActive);
        };
        outerBevel.PointerPressed += (_, args) => OnKeyCapPointerPressed(visual, args);
        outerBevel.PointerReleased += (_, args) => OnKeyCapPointerReleased(visual, args);
        outerBevel.PointerCaptureLost += (_, _) => OnKeyCapPointerCaptureLost(visual);

        return outerBevel;
    }

    private sealed record LegendElements(
        Control Control,
        TextBlock? PrimaryText = null,
        TextBlock? ShiftText = null,
        TextBlock? KanaText = null,
        Border? GraphicFrame = null,
        PathShape? GraphicPath = null);

    private LegendElements BuildLegendContent(KeySpec spec, KeyPalette palette)
    {
        if (spec.VirtualKeyCode == 0x20)
        {
            return new LegendElements(new Border());
        }

        if (spec.Tone is KeyTone.FunctionBlue or KeyTone.Modifier && string.IsNullOrEmpty(spec.BottomSubLabel))
        {
            var tb = new TextBlock
            {
                Text = spec.Primary,
                FontSize = spec.Primary.Length >= 4 ? 9.5 : 11.0,
                FontWeight = FontWeight.SemiBold,
                Foreground = palette.Foreground,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            return new LegendElements(tb, PrimaryText: tb);
        }

        if (!string.IsNullOrEmpty(spec.BottomSubLabel))
        {
            var primaryTb = new TextBlock
            {
                Text = spec.Primary,
                FontSize = 9.5,
                FontWeight = FontWeight.Bold,
                Foreground = palette.Foreground,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var subTb = new TextBlock
            {
                Text = spec.BottomSubLabel,
                FontSize = 7.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = palette.SubForeground,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            return new LegendElements(
                new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Spacing = 0,
                    Children = { primaryTb, subTb },
                },
                PrimaryText: primaryTb,
                ShiftText: subTb);
        }

        if (spec.Primary is "↑" or "↓" or "←" or "→")
        {
            var arrowTb = new TextBlock
            {
                Text = spec.Primary,
                FontSize = 15.5,
                FontWeight = FontWeight.Bold,
                Foreground = palette.Foreground,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            return new LegendElements(arrowTb, PrimaryText: arrowTb);
        }

        // Standard 4-quadrant MZ-1500 keycap grid:
        // Top-Left: Shift symbol (or main letter on letter keys)
        // Bottom-Left: Primary digit/symbol (unused on letter keys so layout matches real keycaps)
        // Top-Right: Katakana legend
        // Bottom-Right: Framed 8x8 graphic glyph or kanji icon
        var grid = new Grid
        {
            Margin = new Thickness(3.5, 2.5, 3, 2.5),
            RowDefinitions = new RowDefinitions("*,*"),
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        };

        TextBlock? primaryTbResult = null;
        TextBlock? shiftTbResult = null;
        TextBlock? kanaTbResult = null;
        Border? graphicFrameResult = null;
        PathShape? graphicPathResult = null;

        if (!string.IsNullOrEmpty(spec.ShiftLabel))
        {
            shiftTbResult = new TextBlock
            {
                Text = spec.ShiftLabel,
                FontSize = 9.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = palette.SubForeground,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetRow(shiftTbResult, 0);
            Grid.SetColumn(shiftTbResult, 0);
            grid.Children.Add(shiftTbResult);

            primaryTbResult = new TextBlock
            {
                Text = spec.Primary,
                FontSize = 11.5,
                FontWeight = FontWeight.Bold,
                Foreground = palette.Foreground,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            Grid.SetRow(primaryTbResult, 1);
            Grid.SetColumn(primaryTbResult, 0);
            grid.Children.Add(primaryTbResult);
        }
        else
        {
            primaryTbResult = new TextBlock
            {
                Text = spec.Primary,
                FontSize = 12.0,
                FontWeight = FontWeight.Bold,
                Foreground = palette.Foreground,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetRow(primaryTbResult, 0);
            Grid.SetColumn(primaryTbResult, 0);
            grid.Children.Add(primaryTbResult);
        }

        if (!string.IsNullOrEmpty(spec.KanaLabel))
        {
            kanaTbResult = new TextBlock
            {
                Text = spec.KanaLabel,
                FontSize = 8.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = palette.KanaForeground,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetRow(kanaTbResult, 0);
            Grid.SetColumn(kanaTbResult, 1);
            grid.Children.Add(kanaTbResult);
        }

        if (spec.GraphicFontCode is { } fontCode)
        {
            var geometry = Mz1500GraphicGlyphs.BuildGeometry(machine.Memory.FontRom, fontCode);
            graphicPathResult = new PathShape
            {
                Width = 8,
                Height = 8,
                Data = geometry,
                Fill = spec.GraphicIsKanji ? KanjiNormalBrush : GraphicGlyphNormal,
            };

            var canvas = new Canvas
            {
                Width = 8,
                Height = 8,
                Children = { graphicPathResult },
            };

            var viewbox = new Viewbox
            {
                Width = spec.GraphicIsKanji ? 11 : 10,
                Height = spec.GraphicIsKanji ? 11 : 10,
                Stretch = Stretch.Uniform,
                Child = canvas,
            };

            if (spec.GraphicIsKanji)
            {
                graphicFrameResult = new Border
                {
                    Padding = new Thickness(1),
                    CornerRadius = new CornerRadius(2),
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    RenderTransformOrigin = RelativePoint.Center,
                    Child = viewbox,
                };
            }
            else
            {
                graphicFrameResult = new Border
                {
                    Padding = new Thickness(1.5),
                    CornerRadius = new CornerRadius(1.5),
                    Background = GraphicFrameBgNormal,
                    BorderBrush = GraphicFrameBorderNormal,
                    BorderThickness = new Thickness(0.8),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    RenderTransformOrigin = RelativePoint.Center,
                    Child = viewbox,
                };
            }

            Grid.SetRow(graphicFrameResult, 1);
            Grid.SetColumn(graphicFrameResult, 1);
            grid.Children.Add(graphicFrameResult);
        }

        return new LegendElements(
            grid,
            PrimaryText: primaryTbResult,
            ShiftText: shiftTbResult,
            KanaText: kanaTbResult,
            GraphicFrame: graphicFrameResult,
            GraphicPath: graphicPathResult);
    }

    private bool HasLoadedFontRom()
    {
        var font = machine.Memory.FontRom;
        // Sample the kanji block (0xD0) to check if FONT.ROM has been loaded yet.
        var offset = 0xD0 * 8;
        for (var i = 0; i < 8; i++)
        {
            if (font[offset + i] != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Rebuilds keycap graphic glyphs from the currently loaded FONT.ROM.</summary>
    public void RefreshFontRom()
    {
        fontRomApplied = HasLoadedFontRom();
        foreach (var visual in keyVisuals)
        {
            if (visual.GraphicPath is not null && visual.Spec.GraphicFontCode is { } code)
            {
                visual.GraphicPath.Data = Mz1500GraphicGlyphs.BuildGeometry(machine.Memory.FontRom, code);
            }
        }
    }

    private void TryUpgradeGlyphsFromFontRom()
    {
        if (fontRomApplied || !HasLoadedFontRom())
        {
            return;
        }

        RefreshFontRom();
    }

    private void OnKeyCapPointerPressed(KeyCapVisual visual, PointerPressedEventArgs args)
    {
        var point = args.GetCurrentPoint(visual.OuterBevel);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        args.Handled = true;
        var vk = visual.Spec.VirtualKeyCode;

        if (visual.Spec.IsStickyModifier)
        {
            if (stickyLockedKeys.Contains(vk))
            {
                stickyLockedKeys.Remove(vk);
                SendSoftwareKeyState(vk, pressed: false);
            }
            else
            {
                stickyLockedKeys.Add(vk);
                SendSoftwareKeyState(vk, pressed: true);
            }

            lastStatusLabel = null;
            UpdateKeyVisualStates();
            return;
        }

        ReleaseTransientPointerKey();
        CancelActivePulse();

        var sentVk = ResolveModeKeyPress(vk);
        pressedPointerVisual = visual;
        pressedPointerSentVk = sentVk;
        pressedPointerTimestampMs = Environment.TickCount64;
        activePointerKeys.Add(sentVk);
        args.Pointer.Capture(visual.OuterBevel);
        SendSoftwareKeyState(sentVk, pressed: true);
        lastStatusLabel = DescribeKey(visual.Spec);
        UpdateKeyVisualStates();
    }

    private int ResolveModeKeyPress(int requestedVk)
    {
        if (requestedVk == 0x21) // GRAPH toggles GRAPH mode <-> 英数
        {
            if (isGraphVisualActive)
            {
                isGraphVisualActive = false;
                isKanaVisualActive = false;
                isHiraganaVisualActive = false;
                pendingReleaseCtrlAfterKana = false;
                return 0x09; // Exit GRAPH mode in BASIC/Monitor by sending 英数
            }

            isGraphVisualActive = true;
            isKanaVisualActive = false;
            isHiraganaVisualActive = false;
            pendingReleaseCtrlAfterKana = false;
            return 0x21;
        }

        if (requestedVk == 0x22) // カナ (or CTRL+カナ for ひらがな)
        {
            isGraphVisualActive = false;
            if (IsCtrlVisualActive())
            {
                isHiraganaVisualActive = true;
                isKanaVisualActive = false;
                pendingReleaseCtrlAfterKana = stickyLockedKeys.Contains(0x11);
            }
            else
            {
                isKanaVisualActive = true;
                isHiraganaVisualActive = false;
                pendingReleaseCtrlAfterKana = false;
            }
        }
        else if (requestedVk == 0x09) // 英数
        {
            isGraphVisualActive = false;
            isKanaVisualActive = false;
            isHiraganaVisualActive = false;
            pendingReleaseCtrlAfterKana = false;
        }

        return requestedVk;
    }

    private void OnKeyCapPointerReleased(KeyCapVisual visual, PointerReleasedEventArgs args)
    {
        if (ReferenceEquals(pressedPointerVisual, visual))
        {
            args.Handled = true;
            args.Pointer.Capture(null);
            ReleaseTransientPointerKey(preserveShortModePulse: true);
        }
    }

    private void OnKeyCapPointerCaptureLost(KeyCapVisual visual)
    {
        if (ReferenceEquals(pressedPointerVisual, visual))
        {
            ReleaseTransientPointerKey();
        }
    }

    private void ReleaseTransientPointerKey(bool preserveShortModePulse = false)
    {
        if (pressedPointerVisual is null)
        {
            return;
        }

        var keyVk = pressedPointerVisual.Spec.VirtualKeyCode;
        var sentVk = pressedPointerSentVk != 0 ? pressedPointerSentVk : keyVk;
        pressedPointerVisual = null;
        pressedPointerSentVk = 0;
        activePointerKeys.Remove(sentVk);

        var isModeKey = sentVk is 0x09 or 0x21 or 0x22;
        if (preserveShortModePulse && isModeKey && Environment.TickCount64 - pressedPointerTimestampMs < 80)
        {
            // Keep brief pointer clicks asserted long enough for S-BASIC / Monitor to scan the key edge.
            activePulseKeys.Add(sentVk);
            if (keyVk == 0x22 && pendingReleaseCtrlAfterKana)
            {
                pendingReleaseCtrlAfterKana = false;
                if (stickyLockedKeys.Remove(0x11) && !activePointerKeys.Contains(0x11))
                {
                    activePulseKeys.Add(0x11);
                }
            }

            pulseReleaseTimer.Stop();
            pulseReleaseTimer.Start();
            UpdateKeyVisualStates();
            return;
        }

        if (!stickyLockedKeys.Contains(sentVk))
        {
            SendSoftwareKeyState(sentVk, pressed: false);
        }

        if (keyVk == 0x22 && pendingReleaseCtrlAfterKana)
        {
            pendingReleaseCtrlAfterKana = false;
            if (stickyLockedKeys.Remove(0x11) && !activePointerKeys.Contains(0x11))
            {
                SendSoftwareKeyState(0x11, pressed: false);
            }
        }

        UpdateKeyVisualStates();
    }

    private void ReleaseAllSoftwareKeys()
    {
        pressedPointerVisual = null;
        pressedPointerSentVk = 0;
        activePointerKeys.Clear();
        stickyLockedKeys.Clear();
        activePulseKeys.Clear();
        pulseReleaseTimer.Stop();
        isGraphVisualActive = false;
        isKanaVisualActive = false;
        isHiraganaVisualActive = false;
        pendingReleaseCtrlAfterKana = false;
        runner.Invoke(() => machine.Keyboard.ClearSoftwareKeys());
        UpdateKeyVisualStates();
    }

    private void PulseMachineKeys(ReadOnlySpan<int> virtualKeyCodes)
    {
        CancelActivePulse();
        foreach (var vk in virtualKeyCodes)
        {
            activePulseKeys.Add(vk);
            SendSoftwareKeyState(vk, pressed: true);
        }

        if (activePulseKeys.Count > 0)
        {
            pulseReleaseTimer.Stop();
            pulseReleaseTimer.Start();
        }
    }

    private void CancelActivePulse()
    {
        pulseReleaseTimer.Stop();
        if (activePulseKeys.Count == 0)
        {
            return;
        }

        for (var i = 0; i < activePulseKeys.Count; i++)
        {
            var vk = activePulseKeys[i];
            if (!stickyLockedKeys.Contains(vk) && !activePointerKeys.Contains(vk))
            {
                SendSoftwareKeyState(vk, pressed: false);
            }
        }

        activePulseKeys.Clear();
    }

    private void SetStickyModifier(int virtualKeyCode, bool active)
    {
        if (active)
        {
            stickyLockedKeys.Add(virtualKeyCode);
            SendSoftwareKeyState(virtualKeyCode, pressed: true);
        }
        else if (stickyLockedKeys.Remove(virtualKeyCode))
        {
            SendSoftwareKeyState(virtualKeyCode, pressed: false);
        }
    }

    private void OnModeRadioChanged(object? sender, RoutedEventArgs args)
    {
        if (!controlsInitialized || updatingModeRadios)
        {
            return;
        }

        if (sender is not RadioButton { IsChecked: true } radio)
        {
            return;
        }

        if (ReferenceEquals(radio, ModeGraphRadio))
        {
            CancelActivePulse();
            SetStickyModifier(0x10, active: false);
            isGraphVisualActive = true;
            isKanaVisualActive = false;
            isHiraganaVisualActive = false;
            pendingReleaseCtrlAfterKana = false;
            PulseMachineKeys([0x21]);
        }
        else if (ReferenceEquals(radio, ModeLowercaseRadio))
        {
            var wasLatchedMode = isGraphVisualActive || isKanaVisualActive || isHiraganaVisualActive;
            CancelActivePulse();
            isGraphVisualActive = false;
            isKanaVisualActive = false;
            isHiraganaVisualActive = false;
            pendingReleaseCtrlAfterKana = false;
            SetStickyModifier(0x10, active: true);
            if (wasLatchedMode)
            {
                PulseMachineKeys([0x09]);
            }
        }
        else if (ReferenceEquals(radio, ModeKatakanaRadio))
        {
            SetStickyModifier(0x10, active: false);
            isGraphVisualActive = false;
            isKanaVisualActive = true;
            isHiraganaVisualActive = false;
            pendingReleaseCtrlAfterKana = false;
            PulseMachineKeys([0x22]);
        }
        else if (ReferenceEquals(radio, ModeHiraganaRadio))
        {
            SetStickyModifier(0x10, active: false);
            isGraphVisualActive = false;
            isKanaVisualActive = false;
            isHiraganaVisualActive = true;
            pendingReleaseCtrlAfterKana = false;
            PulseMachineKeys([0x11, 0x22]);
        }
        else
        {
            // ModeNormalRadio (標準 / 英大文字)
            SetStickyModifier(0x10, active: false);
            isGraphVisualActive = false;
            isKanaVisualActive = false;
            isHiraganaVisualActive = false;
            pendingReleaseCtrlAfterKana = false;
            PulseMachineKeys([0x09]);
        }

        lastStatusLabel = null;
        UpdateKeyVisualStates();
    }

    private void SyncModeRadioButtons(bool shiftActive, bool graphActive)
    {
        if (!controlsInitialized)
        {
            return;
        }

        updatingModeRadios = true;
        try
        {
            if (graphActive)
            {
                ModeGraphRadio.IsChecked = true;
            }
            else if (isHiraganaVisualActive)
            {
                ModeHiraganaRadio.IsChecked = true;
            }
            else if (isKanaVisualActive)
            {
                ModeKatakanaRadio.IsChecked = true;
            }
            else if (shiftActive)
            {
                ModeLowercaseRadio.IsChecked = true;
            }
            else
            {
                ModeNormalRadio.IsChecked = true;
            }
        }
        finally
        {
            updatingModeRadios = false;
        }
    }

    private void SendSoftwareKeyState(int virtualKeyCode, bool pressed) =>
        runner.Invoke(() => machine.Keyboard.SetSoftwareKey(virtualKeyCode, pressed));

    private bool IsShiftVisualActive() =>
        stickyLockedKeys.Contains(0x10)
        || activePointerKeys.Contains(0x10)
        || machine.Keyboard.IsHardwareOrGamepadKeyPressed(0x10);

    private bool IsCtrlVisualActive() =>
        stickyLockedKeys.Contains(0x11)
        || activePointerKeys.Contains(0x11)
        || machine.Keyboard.IsHardwareOrGamepadKeyPressed(0x11);

    private bool IsGraphVisualActive() =>
        isGraphVisualActive
        || activePointerKeys.Contains(0x21)
        || machine.Keyboard.IsHardwareOrGamepadKeyPressed(0x21);

    private void UpdateKeyVisualStates()
    {
        TryUpgradeGlyphsFromFontRom();

        var shiftActive = IsShiftVisualActive();
        var graphActive = IsGraphVisualActive();

        for (var i = 0; i < keyVisuals.Count; i++)
        {
            ApplySingleVisualState(keyVisuals[i], shiftActive, graphActive, isKanaVisualActive, isHiraganaVisualActive);
        }

        ReleaseModifiersButton.IsEnabled = stickyLockedKeys.Count > 0 || isGraphVisualActive || isKanaVisualActive || isHiraganaVisualActive;
        SyncModeRadioButtons(shiftActive, graphActive);
        UpdateStatusText(shiftActive, graphActive);
    }

    private void ApplySingleVisualState(
        KeyCapVisual visual,
        bool shiftActive,
        bool graphActive,
        bool kanaActive,
        bool hiraganaActive)
    {
        var vk = visual.Spec.VirtualKeyCode;
        var isSticky = visual.Spec.IsStickyModifier && stickyLockedKeys.Contains(vk);
        var isPressed = ReferenceEquals(pressedPointerVisual, visual)
            || activePointerKeys.Contains(vk)
            || isSticky
            || machine.Keyboard.IsHardwareOrGamepadKeyPressed(vk);

        if (isPressed)
        {
            visual.OuterBevel.Background = visual.Palette.BevelPressed;
            visual.OuterBevel.RenderTransform = PressedTransform;
            visual.TopSurface.Background = visual.Palette.TopPressed;
        }
        else
        {
            visual.OuterBevel.Background = visual.Palette.BevelNormal;
            visual.OuterBevel.RenderTransform = UnpressedTransform;
            visual.TopSurface.Background = visual.IsHovered
                ? visual.Palette.TopHover
                : visual.Palette.TopNormal;
        }

        if (isSticky)
        {
            visual.LockLed.Background = ShiftLockLedBrush;
        }
        else if (vk == 0x21 && graphActive)
        {
            visual.LockLed.Background = GraphLockLedBrush;
        }
        else if (vk == 0x22 && hiraganaActive)
        {
            visual.LockLed.Background = HiraganaLockLedBrush;
        }
        else if (vk == 0x22 && kanaActive)
        {
            visual.LockLed.Background = KanaLockLedBrush;
        }
        else
        {
            visual.LockLed.Background = Brushes.Transparent;
        }

        // Mode-aware legend highlighting on alphanumeric / symbol keys
        if (visual.Spec.Tone != KeyTone.Alphanumeric)
        {
            return;
        }

        if (visual.KanaText is not null && !string.IsNullOrEmpty(visual.Spec.KanaLabel))
        {
            visual.KanaText.Text = hiraganaActive
                ? KatakanaToHiragana(visual.Spec.KanaLabel)
                : visual.Spec.KanaLabel;
        }

        var anyKanaMode = kanaActive || hiraganaActive;
        var isAsciiLetter = IsAsciiUpperLetterKey(visual.Spec.Primary);
        var showLowercase = isAsciiLetter && shiftActive && !graphActive && !anyKanaMode;
        if (visual.PrimaryText is not null && isAsciiLetter)
        {
            visual.PrimaryText.Text = showLowercase
                ? visual.Spec.Primary.ToLowerInvariant()
                : visual.Spec.Primary;
        }

        if (graphActive && visual.Spec.GraphicFontCode.HasValue)
        {
            if (visual.PrimaryText is not null)
            {
                visual.PrimaryText.Opacity = 0.25;
                visual.PrimaryText.Foreground = visual.Palette.Foreground;
            }
            if (visual.ShiftText is not null)
            {
                visual.ShiftText.Opacity = 0.25;
                visual.ShiftText.Foreground = visual.Palette.SubForeground;
            }
            if (visual.KanaText is not null)
            {
                visual.KanaText.Opacity = 0.25;
                visual.KanaText.Foreground = visual.Palette.KanaForeground;
            }

            if (visual.GraphicFrame is not null && visual.GraphicPath is not null)
            {
                visual.GraphicFrame.RenderTransform = GraphicActiveScale;
                if (visual.Spec.GraphicIsKanji)
                {
                    visual.GraphicFrame.Background = Brushes.Transparent;
                    visual.GraphicFrame.BorderBrush = Brushes.Transparent;
                    visual.GraphicPath.Fill = KanjiActiveBrush;
                }
                else
                {
                    visual.GraphicFrame.Background = GraphicFrameBgActive;
                    visual.GraphicFrame.BorderBrush = GraphicFrameBorderActive;
                    visual.GraphicPath.Fill = GraphicGlyphActive;
                }
            }
        }
        else
        {
            if (visual.PrimaryText is not null)
            {
                visual.PrimaryText.Opacity = shiftActive && visual.ShiftText is not null ? 0.55 :
                    anyKanaMode && visual.KanaText is not null ? 0.32 : 1.0;
                visual.PrimaryText.Foreground = showLowercase ? ShiftActiveTextBrush : visual.Palette.Foreground;
            }

            if (visual.ShiftText is not null)
            {
                visual.ShiftText.Opacity = anyKanaMode ? 0.40 : 1.0;
                visual.ShiftText.Foreground = shiftActive ? ShiftActiveTextBrush : visual.Palette.SubForeground;
            }

            if (visual.KanaText is not null)
            {
                visual.KanaText.Opacity = anyKanaMode ? 1.0 : 0.85;
                visual.KanaText.FontSize = anyKanaMode ? 10.5 : 8.5;
                visual.KanaText.Foreground = hiraganaActive ? HiraganaActiveTextBrush :
                    kanaActive ? KanaActiveTextBrush : visual.Palette.KanaForeground;
            }

            if (visual.GraphicFrame is not null && visual.GraphicPath is not null)
            {
                visual.GraphicFrame.RenderTransform = GraphicNormalScale;
                if (visual.Spec.GraphicIsKanji)
                {
                    visual.GraphicFrame.Background = Brushes.Transparent;
                    visual.GraphicFrame.BorderBrush = Brushes.Transparent;
                    visual.GraphicPath.Fill = KanjiNormalBrush;
                }
                else
                {
                    visual.GraphicFrame.Background = GraphicFrameBgNormal;
                    visual.GraphicFrame.BorderBrush = GraphicFrameBorderNormal;
                    visual.GraphicPath.Fill = GraphicGlyphNormal;
                }
            }
        }
    }

    private static bool IsAsciiUpperLetterKey(string text) =>
        text.Length == 1 && text[0] is >= 'A' and <= 'Z';

    private static string KatakanaToHiragana(string text)
    {
        Span<char> chars = stackalloc char[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            chars[i] = c is >= 'ァ' and <= 'ン' ? (char)(c - 0x60) : c;
        }

        return new string(chars);
    }

    private void UpdateStatusText(bool shiftActive, bool graphActive)
    {
        var activeModes = new List<string>();
        if (graphActive) activeModes.Add("GRAPH (特殊図形・漢字)");
        if (isHiraganaVisualActive) activeModes.Add("ひらがな (CTRL+カナ)");
        else if (isKanaVisualActive) activeModes.Add("カタカナ (カナ)");
        if (shiftActive) activeModes.Add(anyKanaOrGraph(graphActive) ? "SHIFT" : "英小文字 (SHIFT)");
        if (IsCtrlVisualActive()) activeModes.Add("CTRL");

        if (pressedPointerVisual is not null && lastStatusLabel is not null)
        {
            KeyboardStatusText.Text = activeModes.Count > 0
                ? $"入力中: {lastStatusLabel}  |  有効モード: {string.Join(" + ", activeModes)}"
                : $"入力中: {lastStatusLabel}";
            return;
        }

        if (activeModes.Count > 0)
        {
            KeyboardStatusText.Text = $"有効モード: {string.Join(" + ", activeModes)}（「標準」または「ロック解除」で解除）";
            return;
        }

        KeyboardStatusText.Text = "小文字: SHIFT固定 / GRAPH: 図形強調 / カナ: カタカナ / CTRL→カナ: ひらがな";

        bool anyKanaOrGraph(bool isGraph) => isGraph || isKanaVisualActive || isHiraganaVisualActive;
    }

    private static string DescribeKey(KeySpec spec) =>
        spec.VirtualKeyCode == 0x20 ? "SPACE" :
        string.IsNullOrEmpty(spec.ShiftLabel) ? spec.Primary : $"{spec.Primary} ({spec.ShiftLabel})";

    private void OnReleaseModifiersClick(object? sender, RoutedEventArgs args)
    {
        var hadLatchedMode = isGraphVisualActive || isKanaVisualActive || isHiraganaVisualActive;
        CancelActivePulse();
        foreach (var vk in stickyLockedKeys)
        {
            if (!activePointerKeys.Contains(vk))
            {
                SendSoftwareKeyState(vk, pressed: false);
            }
        }

        stickyLockedKeys.Clear();
        isGraphVisualActive = false;
        isKanaVisualActive = false;
        isHiraganaVisualActive = false;
        pendingReleaseCtrlAfterKana = false;
        if (hadLatchedMode)
        {
            PulseMachineKeys([0x09]);
        }

        UpdateKeyVisualStates();
    }

    private void OnTopmostChanged(object? sender, RoutedEventArgs args) =>
        Topmost = TopmostCheckBox.IsChecked == true;

    private void OnKeyboardOpacityChanged(object? sender, RangeBaseValueChangedEventArgs args)
    {
        if (!controlsInitialized)
        {
            return;
        }

        var nextPercent = Math.Clamp((int)Math.Round(args.NewValue), 25, 100);
        opacityPercent = nextPercent;
        if (settings is not null)
        {
            settings.SoftwareKeyboardOpacityPercent = nextPercent;
        }

        ApplyWindowOpacity();
    }

    private void ApplyWindowOpacity()
    {
        var clamped = Math.Clamp(opacityPercent, 25, 100);
        opacityPercent = clamped;
        KeyboardOpacityText.Text = $"{clamped}%";

        if (!OperatingSystem.IsWindows())
        {
            Opacity = clamped / 100.0;
            return;
        }

        var hwnd = TryGetPlatformHandle()?.Handle ?? 0;
        if (hwnd == 0)
        {
            return;
        }

        var exStyle = GetWindowLongStyle(hwnd);
        if (clamped >= 100)
        {
            if ((exStyle & WsExLayered) != 0)
            {
                SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
                SetWindowLongStyle(hwnd, new nint(exStyle & ~WsExLayered));
            }
            return;
        }

        if ((exStyle & WsExLayered) == 0)
        {
            SetWindowLongStyle(hwnd, new nint(exStyle | WsExLayered));
        }

        var alpha = (byte)Math.Clamp((int)Math.Round(clamped * 255.0 / 100.0), 1, 255);
        SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha);
    }

    private static long GetWindowLongStyle(nint hwnd) =>
        nint.Size == 8
            ? GetWindowLongPtrW(hwnd, GwlExStyle).ToInt64()
            : GetWindowLongW(hwnd, GwlExStyle);

    private static void SetWindowLongStyle(nint hwnd, nint value)
    {
        if (nint.Size == 8)
        {
            SetWindowLongPtrW(hwnd, GwlExStyle, value);
        }
        else
        {
            SetWindowLongW(hwnd, GwlExStyle, value.ToInt32());
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLongW(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    private void OnHostKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            Close();
            args.Handled = true;
            return;
        }

        var overrides = settings?.SpecialKeyOverrides;
        var key = args.Key;
        var physicalKey = args.PhysicalKey;
        var keySymbol = args.KeySymbol;
        if (KeyMap.Resolve(overrides, key, physicalKey, keySymbol) is not null)
        {
            runner.Post(() => hostKeyboard.HandleKeyDown(machine.Keyboard, overrides, key, physicalKey, keySymbol));
            args.Handled = true;
        }
    }

    private void OnHostKeyUp(object? sender, KeyEventArgs args)
    {
        var key = args.Key;
        var physicalKey = args.PhysicalKey;
        var overrides = settings?.SpecialKeyOverrides;
        runner.Post(() => hostKeyboard.HandleKeyUp(machine.Keyboard, key, physicalKey));
        if (KeyMap.Resolve(overrides, key, physicalKey, args.KeySymbol) is not null)
        {
            args.Handled = true;
        }
    }

    // --- Test helpers --------------------------------------------------------

    internal void SimulateKeyClickForTest(int virtualKeyCode, bool hold)
    {
        var visual = keyVisuals.First(v => v.Spec.VirtualKeyCode == virtualKeyCode);
        if (visual.Spec.IsStickyModifier)
        {
            if (stickyLockedKeys.Contains(virtualKeyCode))
            {
                stickyLockedKeys.Remove(virtualKeyCode);
                SendSoftwareKeyState(virtualKeyCode, false);
            }
            else
            {
                stickyLockedKeys.Add(virtualKeyCode);
                SendSoftwareKeyState(virtualKeyCode, true);
            }

            UpdateKeyVisualStates();
            return;
        }

        if (hold)
        {
            CancelActivePulse();
            var sentVk = ResolveModeKeyPress(virtualKeyCode);
            pressedPointerVisual = visual;
            pressedPointerSentVk = sentVk;
            activePointerKeys.Add(sentVk);
            SendSoftwareKeyState(sentVk, true);
        }
        else
        {
            var sentVk = pressedPointerSentVk != 0 ? pressedPointerSentVk : virtualKeyCode;
            pressedPointerVisual = null;
            pressedPointerSentVk = 0;
            activePointerKeys.Remove(sentVk);
            SendSoftwareKeyState(sentVk, false);
            if (virtualKeyCode == 0x22 && pendingReleaseCtrlAfterKana)
            {
                pendingReleaseCtrlAfterKana = false;
                if (stickyLockedKeys.Remove(0x11) && !activePointerKeys.Contains(0x11))
                {
                    SendSoftwareKeyState(0x11, false);
                }
            }
        }

        UpdateKeyVisualStates();
    }

    internal bool IsGraphVisualActiveForTest => IsGraphVisualActive();
    internal bool IsKanaVisualActiveForTest => isKanaVisualActive;
    internal bool IsHiraganaVisualActiveForTest => isHiraganaVisualActive;
    internal int KeyboardOpacityPercentForTest => opacityPercent;
    internal void SetOpacityPercentForTest(int percent) => KeyboardOpacitySlider.Value = percent;
    internal string? GetPrimaryLabelTextForTest(int virtualKeyCode) =>
        keyVisuals.First(v => v.Spec.VirtualKeyCode == virtualKeyCode).PrimaryText?.Text;
    internal bool IsKeyVisibleInsideDeckForTest(int virtualKeyCode)
    {
        Measure(new Size(980, 415));
        Arrange(new Rect(0, 0, 980, 415));
        var key = keyVisuals.First(v => v.Spec.VirtualKeyCode == virtualKeyCode).OuterBevel;
        var origin = key.TranslatePoint(new Point(0, 0), DeckChassisBorder);
        var rightEdge = (origin?.X ?? double.PositiveInfinity) + key.Bounds.Width;
        var bottomEdge = (origin?.Y ?? double.PositiveInfinity) + key.Bounds.Height;
        return origin is not null
            && origin.Value.X >= 0
            && origin.Value.Y >= 0
            && rightEdge <= DeckChassisBorder.Bounds.Width + 0.5
            && bottomEdge <= DeckChassisBorder.Bounds.Height + 0.5;
    }
    internal string? GetKanaLabelTextForTest(int virtualKeyCode) =>
        keyVisuals.First(v => v.Spec.VirtualKeyCode == virtualKeyCode).KanaText?.Text;
    internal IBrush? GetGraphicFrameBackgroundForTest(int virtualKeyCode) =>
        keyVisuals.First(v => v.Spec.VirtualKeyCode == virtualKeyCode).GraphicFrame?.Background;
    internal void SelectModeRadioForTest(int modeIndex)
    {
        switch (modeIndex)
        {
            case 1:
                ModeGraphRadio.IsChecked = true;
                break;
            case 2:
                ModeKatakanaRadio.IsChecked = true;
                break;
            case 3:
                ModeHiraganaRadio.IsChecked = true;
                break;
            case 4:
                ModeLowercaseRadio.IsChecked = true;
                break;
            default:
                ModeNormalRadio.IsChecked = true;
                break;
        }
    }
    internal int GetSelectedModeRadioIndexForTest() =>
        ModeGraphRadio.IsChecked == true ? 1 :
        ModeKatakanaRadio.IsChecked == true ? 2 :
        ModeHiraganaRadio.IsChecked == true ? 3 :
        ModeLowercaseRadio.IsChecked == true ? 4 : 0;
}
