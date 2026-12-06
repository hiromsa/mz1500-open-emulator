using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Mz1500.Gui;

public sealed record LibraryDiskButtonVm(
    MediaLibraryGroup Group,
    MediaLibraryItem Item,
    string Content,
    string Tooltip,
    bool IsEnabled,
    bool IsMztDual,
    Geometry IconGeometry,
    FontWeight FontWeight,
    IBrush? BorderBrush,
    Thickness BorderThickness);

public sealed record LibraryGroupCardVm(
    MediaLibraryGroup Group,
    string FavoriteSymbol,
    IBrush FavoriteBrush,
    string Title,
    string CountBadge,
    bool HasCountBadge,
    string Subtitle,
    string Tooltip,
    IReadOnlyList<LibraryDiskButtonVm> Buttons);

/// <summary>
/// Non-modal Quick Disk / Tape library browser: virtualized UI for large collections,
/// instant search/favorite filtering, A/B side and multi-disk action buttons,
/// drag-drop import into the managed library folder, and non-resetting drive insertion.
/// </summary>
public partial class MediaLibraryWindow : Window
{
    private static readonly IBrush FavoriteOnBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly IBrush MutedTextBrush = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
    private static readonly IBrush ActiveButtonBorder = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Geometry QuickDiskIconGeometry = Geometry.Parse(MenuIcons.QuickDisk);
    private static readonly Geometry TapeIconGeometry = Geometry.Parse(MenuIcons.Tape);
    private static readonly Thickness NormalBorderThickness = new(1);
    private static readonly Thickness ActiveBorderThickness = new(1.5);

    private readonly MediaLibraryService library = null!;
    private readonly Action<MediaLibraryGroup, MediaLibraryItem, LibraryInsertTarget> onInsertItem = null!;
    private readonly Action onOpenManager = null!;
    private readonly Func<(string? QdKey, string? TapeKey)> getActiveMediaKeys = null!;

    private LibraryInsertTarget targetMode = LibraryInsertTarget.QuickDisk;
    private LibraryFilterKind currentFilter = LibraryFilterKind.All;
    private bool suppressFilterEvents;
    private bool isInitialized;
    private bool isImporting;

    // parameterless constructor required by XAML runtime loader
    public MediaLibraryWindow()
    {
        InitializeComponent();
        isInitialized = true;
    }

    public MediaLibraryWindow(
        MediaLibraryService library,
        LibraryInsertTarget initialTargetMode,
        Action<MediaLibraryGroup, MediaLibraryItem, LibraryInsertTarget> onInsertItem,
        Action onOpenManager,
        Func<(string? QdKey, string? TapeKey)> getActiveMediaKeys)
    {
        this.library = library;
        this.onInsertItem = onInsertItem;
        this.onOpenManager = onOpenManager;
        this.getActiveMediaKeys = getActiveMediaKeys;

        InitializeComponent();
        isInitialized = true;

        SetTargetMode(initialTargetMode, updateFilter: true);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        library.LibraryChanged += OnLibraryChanged;
        Opened += (_, _) =>
        {
            RefreshList();
            SearchTextBox.Focus();
        };
        Activated += (_, _) => SearchTextBox.Focus();
        Closed += (_, _) => library.LibraryChanged -= OnLibraryChanged;
    }

    public void SetTargetMode(LibraryInsertTarget mode, bool updateFilter = true)
    {
        targetMode = mode == LibraryInsertTarget.Tape
            ? LibraryInsertTarget.Tape
            : LibraryInsertTarget.QuickDisk;

        suppressFilterEvents = true;
        TargetQdRadio.IsChecked = targetMode == LibraryInsertTarget.QuickDisk;
        TargetTapeRadio.IsChecked = targetMode == LibraryInsertTarget.Tape;

        if (updateFilter && currentFilter is LibraryFilterKind.QuickDisk or LibraryFilterKind.Tape or LibraryFilterKind.All)
        {
            currentFilter = targetMode == LibraryInsertTarget.Tape
                ? LibraryFilterKind.Tape
                : LibraryFilterKind.QuickDisk;
            SyncFilterButtons();
        }

        suppressFilterEvents = false;
        RefreshList();
    }

    public void RefreshActiveHighlights() => RefreshList();

    private void OnLibraryChanged() => Dispatcher.UIThread.Post(RefreshList);

    private void OnTargetModeChanged(object? sender, RoutedEventArgs args)
    {
        if (!isInitialized || suppressFilterEvents)
        {
            return;
        }

        var next = TargetTapeRadio.IsChecked == true
            ? LibraryInsertTarget.Tape
            : LibraryInsertTarget.QuickDisk;
        if (next != targetMode)
        {
            SetTargetMode(next, updateFilter: true);
        }
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs args) => RefreshList();

    private void OnClearSearchClick(object? sender, RoutedEventArgs args)
    {
        SearchTextBox.Text = string.Empty;
        SearchTextBox.Focus();
    }

    private void OnFilterButtonClick(object? sender, RoutedEventArgs args)
    {
        if (!isInitialized || suppressFilterEvents || sender is not ToggleButton { Tag: string tag })
        {
            return;
        }

        currentFilter = tag switch
        {
            "Favorites" => LibraryFilterKind.Favorites,
            "QuickDisk" => LibraryFilterKind.QuickDisk,
            "Tape" => LibraryFilterKind.Tape,
            _ => LibraryFilterKind.All,
        };
        SyncFilterButtons();
        RefreshList();
    }

    private void SyncFilterButtons()
    {
        suppressFilterEvents = true;
        FilterAllButton.IsChecked = currentFilter == LibraryFilterKind.All;
        FilterFavButton.IsChecked = currentFilter == LibraryFilterKind.Favorites;
        FilterQdButton.IsChecked = currentFilter == LibraryFilterKind.QuickDisk;
        FilterTapeButton.IsChecked = currentFilter == LibraryFilterKind.Tape;
        suppressFilterEvents = false;
    }

    private void OnSortChanged(object? sender, SelectionChangedEventArgs args) => RefreshList();

    private void OnOpenManagerClick(object? sender, RoutedEventArgs args) => onOpenManager();

    private void OnCloseClick(object? sender, RoutedEventArgs args) => Close();

    private void OnCardFavoriteClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: MediaLibraryGroup group })
        {
            library.SetGroupFavorite(group.Id, !group.IsFavorite);
        }
    }

    private void OnDiskButtonClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: LibraryDiskButtonVm vm })
        {
            onInsertItem(vm.Group, vm.Item, ResolveWindowTarget(vm.Item));
        }
    }

    private void OnExplicitQdClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: LibraryDiskButtonVm vm })
        {
            onInsertItem(vm.Group, vm.Item, LibraryInsertTarget.QuickDisk);
        }
    }

    private void OnExplicitTapeClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: LibraryDiskButtonVm vm })
        {
            onInsertItem(vm.Group, vm.Item, LibraryInsertTarget.Tape);
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(SearchTextBox.Text))
            {
                SearchTextBox.Text = string.Empty;
                SearchTextBox.Focus();
            }
            else
            {
                Close();
            }

            args.Handled = true;
        }
    }

    private async void OnWindowDrop(object? sender, DragEventArgs args)
    {
        if (isImporting)
        {
            return;
        }

        var paths = args.DataTransfer.TryGetFiles()
            ?.Select(item => item.TryGetLocalPath())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Cast<string>()
            .ToList();
        if (paths is not { Count: > 0 })
        {
            return;
        }

        args.Handled = true;
        isImporting = true;
        FooterStatusText.Text = "ライブラリフォルダへコピー・展開しています...";
        try
        {
            var progress = new Progress<string>(msg => FooterStatusText.Text = msg);
            var summary = await library.AddPathsAsync(paths, progress);
            FooterStatusText.Text = summary.ItemsAdded > 0
                ? $"インポート完了: +{summary.ItemsAdded} 件 (コピー/展開 {summary.FilesCopiedOrExtracted} ファイル)"
                : "ドロップされた項目を確認しました（新規追加なし）";
        }
        finally
        {
            isImporting = false;
        }
    }

    private void RefreshList()
    {
        if (!isInitialized || library is null)
        {
            return;
        }

        var sort = SortComboBox.SelectedIndex switch
        {
            1 => LibrarySortOrder.RecentlyPlayed,
            2 => LibrarySortOrder.RecentlyAdded,
            _ => LibrarySortOrder.TitleAscending,
        };

        var groups = library.FilterGroups(SearchTextBox.Text, currentFilter, sort);
        var (activeQdKey, activeTapeKey) = getActiveMediaKeys?.Invoke() ?? (null, null);
        var defaultBorder = Application.Current?.FindResource("SemiColorBorder") as IBrush;

        var cards = new List<LibraryGroupCardVm>(groups.Count);
        var totalItems = 0;

        foreach (var group in groups)
        {
            totalItems += group.Items.Count;
            var buttons = new List<LibraryDiskButtonVm>(group.Items.Count);
            foreach (var item in group.Items)
            {
                var isQdActive = string.Equals(item.SessionKey, activeQdKey, StringComparison.OrdinalIgnoreCase);
                var isTapeActive = string.Equals(item.SessionKey, activeTapeKey, StringComparison.OrdinalIgnoreCase);
                var isActive = isQdActive || isTapeActive;
                var exists = !item.IsMissingCached;

                var extBadge = item.Extension.TrimStart('.').ToUpperInvariant();
                var baseLabel = group.Items.Count == 1 && item.DisplayLabel == "本体"
                    ? (item.Kind switch
                    {
                        LibraryMediaKind.QuickDisk => "QD にセット",
                        LibraryMediaKind.Tape => "Tape にセット",
                        _ => targetMode == LibraryInsertTarget.Tape ? "Tape にセット" : "QD にセット",
                    })
                    : item.DisplayLabel;

                var activePrefix = isQdActive && isTapeActive
                    ? "● [QD/Tape] "
                    : isQdActive
                        ? "● [QD中] "
                        : isTapeActive
                            ? "● [Tape中] "
                            : string.Empty;

                var missingMark = exists ? string.Empty : " (未検出)";

                var effectiveTarget = ResolveWindowTarget(item);
                var iconGeometry = effectiveTarget == LibraryInsertTarget.Tape ? TapeIconGeometry : QuickDiskIconGeometry;

                buttons.Add(new LibraryDiskButtonVm(
                    group,
                    item,
                    $"{activePrefix}{baseLabel} ({extBadge}){missingMark}",
                    BuildItemTooltip(item),
                    exists,
                    item.Kind == LibraryMediaKind.MztDual,
                    iconGeometry,
                    isActive ? FontWeight.SemiBold : FontWeight.Normal,
                    isActive ? ActiveButtonBorder : defaultBorder,
                    isActive ? ActiveBorderThickness : NormalBorderThickness));
            }

            var firstItem = group.Items.FirstOrDefault();
            var subtitle = string.Empty;
            var tooltip = group.Title;
            if (firstItem is not null)
            {
                var internalNote = !string.IsNullOrWhiteSpace(firstItem.InternalTitle) &&
                                   !string.Equals(firstItem.InternalTitle, group.Title, StringComparison.OrdinalIgnoreCase)
                    ? $"MZT: {firstItem.InternalTitle}  |  "
                    : string.Empty;
                subtitle = $"{internalNote}{firstItem.FileName}";
                tooltip = firstItem.DisplayLocation;
            }

            cards.Add(new LibraryGroupCardVm(
                group,
                group.IsFavorite ? "★" : "☆",
                group.IsFavorite ? FavoriteOnBrush : MutedTextBrush,
                group.Title,
                $"{group.Items.Count}枚組",
                group.Items.Count > 1,
                subtitle,
                tooltip,
                buttons));
        }

        GroupsListBox.ItemsSource = cards;

        if (cards.Count == 0)
        {
            EmptyStatePanel.IsVisible = true;
            if (library.Groups.Count == 0)
            {
                EmptyStateTitle.Text = "ライブラリにメディアが登録されていません";
                EmptyStateHint.Text = "フォルダや .zip、.qdf / .mzt ファイルをこの画面にドラッグ＆ドロップするか、「ライブラリ管理...」からコピー登録してください。";
            }
            else
            {
                EmptyStateTitle.Text = "条件に一致するタイトルがありません";
                EmptyStateHint.Text = "検索キーワードまたはフィルタ（すべて / ★ / QD / Tape）を変更してください。";
            }
        }
        else
        {
            EmptyStatePanel.IsVisible = false;
        }

        if (!isImporting)
        {
            var modeText = targetMode == LibraryInsertTarget.Tape ? "Tape (CMT)" : "Quick Disk";
            FooterStatusText.Text = $"{cards.Count} タイトル / {totalItems} メディア表示中   |   .mzt セット先: {modeText}   |   ドロップでライブラリへ追加";
        }
    }

    private LibraryInsertTarget ResolveWindowTarget(MediaLibraryItem item) => item.Kind switch
    {
        LibraryMediaKind.QuickDisk => LibraryInsertTarget.QuickDisk,
        LibraryMediaKind.Tape => LibraryInsertTarget.Tape,
        _ => item.PreferredTarget != LibraryInsertTarget.Auto ? item.PreferredTarget : targetMode,
    };

    private static string BuildItemTooltip(MediaLibraryItem item)
    {
        var title = string.IsNullOrWhiteSpace(item.InternalTitle) ? "" : $"\nMZT内部名: {item.InternalTitle}";
        var targetNote = item.Kind == LibraryMediaKind.MztDual
            ? "\n右クリックで QD / Tape を個別に指定可能"
            : string.Empty;
        return $"{item.FileName} ({item.FileSize:N0} B){title}\n{item.DisplayLocation}{targetNote}";
    }
}
