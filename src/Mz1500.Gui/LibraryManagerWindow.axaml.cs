using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Mz1500.Gui;

public sealed class ManagerGroupRowVm
{
    public required MediaLibraryGroup Group { get; init; }
    public string Id => Group.Id;
    public bool IsChecked { get; set; }
    public string DisplayTitle => (Group.IsFavorite ? "★ " : "") + Group.Title;
    public bool HasMultiple => Group.Items.Count > 1;
    public string CountText => $"{Group.Items.Count}枚";
}

/// <summary>
/// Non-modal Quick Disk / Tape library organizer: configures the managed library
/// folder, imports folders/ZIPs/files asynchronously, auto-organizes naming
/// variations, and provides icon-guided editing for titles, labels, merges, and splits.
/// </summary>
public partial class LibraryManagerWindow : Window
{
    private static readonly IBrush MissingBrush = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly IBrush FavoriteAmberBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly string[] LabelPresets = ["A面", "B面", "Disk 1", "Disk 2", "PCG Data", "Program", "Data"];

    private readonly MediaLibraryService library = null!;
    private readonly Action<string> onChangeLibraryDirectory = null!;
    private readonly Action onOpenPicker = null!;
    private readonly HashSet<string> checkedGroupIds = [];
    private string? selectedGroupId;
    private bool isInitialized;
    private bool isBusy;
    private bool suppressSelectionChanged;

    // parameterless constructor required by XAML runtime loader
    public LibraryManagerWindow()
    {
        InitializeComponent();
        isInitialized = true;
    }

    public LibraryManagerWindow(
        MediaLibraryService library,
        Action<string> onChangeLibraryDirectory,
        Action onOpenPicker)
    {
        this.library = library;
        this.onChangeLibraryDirectory = onChangeLibraryDirectory;
        this.onOpenPicker = onOpenPicker;

        InitializeComponent();
        isInitialized = true;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);

        library.LibraryChanged += OnLibraryChanged;
        Opened += (_, _) => RefreshAll();
        Closed += (_, _) => library.LibraryChanged -= OnLibraryChanged;
    }

    private void OnLibraryChanged() => Dispatcher.UIThread.Post(RefreshAll);

    private void OnOpenPickerClick(object? sender, RoutedEventArgs args) => onOpenPicker();

    private void OnCloseClick(object? sender, RoutedEventArgs args) => Close();

    private void OnGroupFilterChanged(object? sender, TextChangedEventArgs args) => RefreshGroupList();

    private void OnClearFilterClick(object? sender, RoutedEventArgs args)
    {
        GroupFilterTextBox.Text = string.Empty;
        GroupFilterTextBox.Focus();
    }

    private async void OnChangeLibraryFolderClick(object? sender, RoutedEventArgs args)
    {
        if (isBusy)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "ライブラリの保存先フォルダを選択",
            AllowMultiple = false,
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        SetBusyState(true, "保存先フォルダを切り替えてスキャンしています...");
        try
        {
            await Task.Run(() => onChangeLibraryDirectory(path));
            RefreshAll();
            StatusText.Text = $"保存先フォルダを変更しました: {library.LibraryDirectory}";
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private void OnOpenLibraryFolderClick(object? sender, RoutedEventArgs args)
    {
        try
        {
            var dir = library.LibraryDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"フォルダを開けません: {ex.Message}";
        }
    }

    private async void OnAddFolderClick(object? sender, RoutedEventArgs args)
    {
        if (isBusy)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "ライブラリへコピーするフォルダを選択 (サブフォルダ・ZIP も取り込み)",
            AllowMultiple = true,
        });
        var paths = folders.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
        if (paths.Count > 0)
        {
            await ImportPathsAsync(paths);
        }
    }

    private async void OnAddZipClick(object? sender, RoutedEventArgs args)
    {
        if (isBusy)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "ライブラリへ展開する ZIP アーカイブを選択",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("ZIP Archive") { Patterns = ["*.zip"] }],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
        if (paths.Count > 0)
        {
            await ImportPathsAsync(paths);
        }
    }

    private async void OnAddFilesClick(object? sender, RoutedEventArgs args)
    {
        if (isBusy)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "ライブラリへコピーする QD / Tape ファイルを選択",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("MZ-1500 QD / Tape") { Patterns = ["*.qdf", "*.q20", "*.mzt", "*.mzf", "*.m12"] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
        if (paths.Count > 0)
        {
            await ImportPathsAsync(paths);
        }
    }

    private async void OnAutoOrganizeClick(object? sender, RoutedEventArgs args)
    {
        if (isBusy)
        {
            return;
        }

        SetBusyState(true, "A面・B面や複数ディスクのグループを自動整理しています...");
        try
        {
            var (merged, relabeled) = await Task.Run(library.AutoOrganizeGroups);
            RefreshAll();
            StatusText.Text = merged > 0 || relabeled > 0
                ? $"自動整理完了: {merged} グループ統合 / {relabeled} ラベル整理"
                : "すでにきれいに整理されています";
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private async void OnRescanAllClick(object? sender, RoutedEventArgs args)
    {
        if (isBusy)
        {
            return;
        }

        SetBusyState(true, "保存先フォルダを再スキャンしています...");
        try
        {
            var progress = new Progress<string>(msg => StatusText.Text = msg);
            var summary = await library.RescanAllAsync(progress);
            StatusText.Text = $"再スキャン完了: +{summary.ItemsAdded} 件追加 / {summary.ItemsUpdated} 件更新";
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private void OnPruneMissingClick(object? sender, RoutedEventArgs args)
    {
        var removed = library.PruneMissingItems();
        StatusText.Text = removed > 0
            ? $"見つからない {removed} 項目をライブラリから整理しました"
            : "リンク切れの項目はありませんでした";
    }

    private async void OnWindowDrop(object? sender, DragEventArgs args)
    {
        if (isBusy)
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
        await ImportPathsAsync(paths);
    }

    private async Task ImportPathsAsync(IReadOnlyList<string> paths)
    {
        SetBusyState(true, "保存先フォルダへコピー・展開しています...");
        try
        {
            var progress = new Progress<string>(msg => StatusText.Text = msg);
            var summary = await library.AddPathsAsync(paths, progress);
            StatusText.Text = $"取り込み完了: コピー/展開 {summary.FilesCopiedOrExtracted} ファイル / 新規 +{summary.ItemsAdded} 件";
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private void SetBusyState(bool busy, string? status = null)
    {
        isBusy = busy;
        ImportButtonsPanel.IsEnabled = !busy;
        ChangeFolderButton.IsEnabled = !busy;
        if (!string.IsNullOrEmpty(status))
        {
            StatusText.Text = status;
        }
    }

    private void OnGroupSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!isInitialized || suppressSelectionChanged)
        {
            return;
        }

        if (GroupsListBox.SelectedItem is ManagerGroupRowVm row)
        {
            selectedGroupId = row.Id;
            UpdateSelectionButtons();
            RefreshSelectedGroupEditor();
        }
    }

    private void OnRowCheckChanged(object? sender, RoutedEventArgs args)
    {
        if (sender is CheckBox { Tag: ManagerGroupRowVm row } cb)
        {
            var isChecked = cb.IsChecked == true;
            row.IsChecked = isChecked;
            if (isChecked)
            {
                checkedGroupIds.Add(row.Id);
            }
            else
            {
                checkedGroupIds.Remove(row.Id);
            }

            UpdateSelectionButtons();
        }
    }

    private void OnMergeCheckedGroupsClick(object? sender, RoutedEventArgs args)
    {
        if (checkedGroupIds.Count < 2)
        {
            return;
        }

        var merged = library.MergeGroups(checkedGroupIds.ToList());
        checkedGroupIds.Clear();
        if (merged is not null)
        {
            selectedGroupId = merged.Id;
            StatusText.Text = $"グループを統合しました: {merged.Title} ({merged.Items.Count} 枚)";
        }

        RefreshAll();
    }

    private void OnClearCheckedGroupsClick(object? sender, RoutedEventArgs args)
    {
        checkedGroupIds.Clear();
        RefreshGroupList();
    }

    private void OnDeleteSelectedGroupClick(object? sender, RoutedEventArgs args)
    {
        if (selectedGroupId is null)
        {
            return;
        }

        var deleteFiles = DeleteFilesCheckBox.IsChecked == true;
        var deletedId = selectedGroupId;
        selectedGroupId = null;
        checkedGroupIds.Remove(deletedId);
        library.DeleteGroup(deletedId, deleteCopiedFiles: deleteFiles);
        StatusText.Text = deleteFiles
            ? "タイトルと保存先フォルダ内のコピー済みファイルを削除しました"
            : "タイトルをライブラリ一覧から削除しました";
    }

    private void OnSelectedGroupFavoriteClick(object? sender, RoutedEventArgs args)
    {
        if (selectedGroupId is null)
        {
            return;
        }

        var fav = SelectedGroupFavoriteToggle.IsChecked == true;
        library.SetGroupFavorite(selectedGroupId, fav);
    }

    private void OnTitleBoxLostFocus(object? sender, RoutedEventArgs args) => CommitSelectedGroupTitle();

    private void OnTitleBoxKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter)
        {
            CommitSelectedGroupTitle();
            args.Handled = true;
        }
    }

    private void CommitSelectedGroupTitle()
    {
        if (selectedGroupId is null || string.IsNullOrWhiteSpace(SelectedGroupTitleBox.Text))
        {
            return;
        }

        var group = library.FindGroup(selectedGroupId);
        var next = SelectedGroupTitleBox.Text.Trim();
        if (group is not null && group.Title != next)
        {
            library.RenameGroup(selectedGroupId, next);
            StatusText.Text = $"タイトルを保存しました: {next}";
        }
    }

    private void RefreshAll()
    {
        if (!isInitialized || library is null)
        {
            return;
        }

        LibraryFolderText.Text = library.LibraryDirectory;
        ToolTip.SetTip(LibraryFolderText, library.LibraryDirectory);

        if (selectedGroupId is not null && library.FindGroup(selectedGroupId) is null)
        {
            selectedGroupId = null;
        }

        checkedGroupIds.RemoveWhere(id => library.FindGroup(id) is null);
        if (selectedGroupId is null && library.Groups.Count > 0)
        {
            selectedGroupId = library.Groups[0].Id;
        }

        RefreshGroupList();
        RefreshSelectedGroupEditor();
        if (!isBusy)
        {
            var totalItems = library.Groups.Sum(g => g.Items.Count);
            StatusText.Text = $"{library.Groups.Count:N0} タイトル / {totalItems:N0} ファイル";
        }
    }

    private void RefreshGroupList()
    {
        if (!isInitialized || library is null)
        {
            return;
        }

        var groups = library.FilterGroups(GroupFilterTextBox.Text, LibraryFilterKind.All, LibrarySortOrder.TitleAscending);
        var rows = groups.Select(g => new ManagerGroupRowVm
        {
            Group = g,
            IsChecked = checkedGroupIds.Contains(g.Id),
        }).ToList();

        suppressSelectionChanged = true;
        GroupsListBox.ItemsSource = rows;
        GroupsListBox.SelectedItem = rows.FirstOrDefault(r => r.Id == selectedGroupId);
        suppressSelectionChanged = false;

        UpdateSelectionButtons();
    }

    private void UpdateSelectionButtons()
    {
        var count = checkedGroupIds.Count;
        MergeHintText.IsVisible = count < 2;
        MergeActionsPanel.IsVisible = count >= 2;
        MergeButtonLabel.Text = $"{count}件を1つにまとめる";
        DeleteGroupButton.IsEnabled = selectedGroupId is not null;
    }

    private void RefreshSelectedGroupEditor()
    {
        if (!isInitialized || library is null)
        {
            return;
        }

        GroupItemsPanel.Children.Clear();
        var group = selectedGroupId is null ? null : library.FindGroup(selectedGroupId);
        if (group is null)
        {
            GroupHeaderEditorPanel.IsEnabled = false;
            SelectedGroupTitleBox.Text = string.Empty;
            UpdateFavoriteToggleVisual(false);
            NoGroupSelectedPanel.IsVisible = true;
            return;
        }

        NoGroupSelectedPanel.IsVisible = false;
        GroupHeaderEditorPanel.IsEnabled = true;
        SelectedGroupTitleBox.Text = group.Title;
        UpdateFavoriteToggleVisual(group.IsFavorite);

        for (var i = 0; i < group.Items.Count; i++)
        {
            var item = group.Items[i];
            var exists = !item.IsMissingCached;
            var itemCard = new Border
            {
                Background = Application.Current?.FindResource("SemiColorFill1") as IBrush,
                BorderBrush = Application.Current?.FindResource("SemiColorBorder") as IBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 8),
            };

            var stack = new StackPanel { Spacing = 6 };

            // Top row: Media Icon + Pill | Label + Preset | Target | Reorder/Split/Delete
            var editGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,120,Auto,Auto,*,Auto"),
                ColumnSpacing = 6,
            };

            // Kind badge with icon
            var kindIconData = item.Kind == LibraryMediaKind.Tape ? MenuIcons.Tape : MenuIcons.QuickDisk;
            var kindLabel = item.Kind switch
            {
                LibraryMediaKind.QuickDisk => "QD",
                LibraryMediaKind.Tape => "Tape",
                _ => "QD / Tape",
            };
            var kindPill = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                BorderBrush = Application.Current?.FindResource("SemiColorBorder") as IBrush,
                Padding = new Thickness(6, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children =
                    {
                        new PathIcon { Data = Geometry.Parse(kindIconData), Width = 12, Height = 12, Opacity = 0.85 },
                        new TextBlock { Text = kindLabel, FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            Grid.SetColumn(kindPill, 0);
            editGrid.Children.Add(kindPill);

            // Auto-saving Label TextBox
            var labelBox = new TextBox
            {
                Text = item.DisplayLabel,
                FontSize = 12,
                PlaceholderText = "例: A面 / Disk 1",
                [ToolTip.TipProperty] = "ボタンに表示する名前（A面・B面・Disk 1 など）",
            };
            Grid.SetColumn(labelBox, 1);
            editGrid.Children.Add(labelBox);

            // Preset selector button
            var presetMenu = new ContextMenu();
            foreach (var preset in LabelPresets)
            {
                var menuItem = new MenuItem { Header = preset };
                menuItem.Click += (_, _) =>
                {
                    labelBox.Text = preset;
                    library.UpdateItem(group.Id, item.Id, preset, item.PreferredTarget);
                };
                presetMenu.Items.Add(menuItem);
            }

            var presetBtn = new Button
            {
                Content = "▾",
                FontSize = 11,
                Padding = new Thickness(7, 4),
                Classes = { "Tertiary" },
                [ToolTip.TipProperty] = "よく使うラベル（A面・B面・PCG Data など）から選ぶ",
            };
            presetBtn.Click += (_, _) => presetMenu.Open(presetBtn);
            Grid.SetColumn(presetBtn, 2);
            editGrid.Children.Add(presetBtn);

            // Target selector (auto-saves on selection change)
            var targetBox = new ComboBox
            {
                FontSize = 11.5,
                Width = 148,
                IsEnabled = item.Kind == LibraryMediaKind.MztDual,
                Items = { "自動 (呼び出し元)", "QD 専用", "Tape 専用" },
                SelectedIndex = item.Kind switch
                {
                    LibraryMediaKind.QuickDisk => 1,
                    LibraryMediaKind.Tape => 2,
                    _ => item.PreferredTarget switch
                    {
                        LibraryInsertTarget.QuickDisk => 1,
                        LibraryInsertTarget.Tape => 2,
                        _ => 0,
                    },
                },
                [ToolTip.TipProperty] = item.Kind == LibraryMediaKind.MztDual
                    ? ".mzt のセット先を固定したい場合に指定します"
                    : "拡張子により自動で固定されています",
            };

            void CommitItemEdit()
            {
                var nextLabel = string.IsNullOrWhiteSpace(labelBox.Text) ? item.DisplayLabel : labelBox.Text.Trim();
                var nextTarget = item.Kind != LibraryMediaKind.MztDual
                    ? item.PreferredTarget
                    : targetBox.SelectedIndex switch
                    {
                        1 => LibraryInsertTarget.QuickDisk,
                        2 => LibraryInsertTarget.Tape,
                        _ => LibraryInsertTarget.Auto,
                    };
                library.UpdateItem(group.Id, item.Id, nextLabel, nextTarget);
            }

            labelBox.LostFocus += (_, _) => CommitItemEdit();
            labelBox.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Enter)
                {
                    CommitItemEdit();
                    args.Handled = true;
                }
            };
            targetBox.SelectionChanged += (_, _) => CommitItemEdit();

            Grid.SetColumn(targetBox, 3);
            editGrid.Children.Add(targetBox);

            // Compact icon actions on right
            var opsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            var upBtn = new Button
            {
                Content = "↑",
                FontSize = 11.5,
                Padding = new Thickness(8, 3),
                IsEnabled = i > 0,
                Classes = { "Tertiary" },
                [ToolTip.TipProperty] = "順番を1つ上へ",
            };
            upBtn.Click += (_, _) => library.MoveItemWithinGroup(group.Id, item.Id, -1);

            var downBtn = new Button
            {
                Content = "↓",
                FontSize = 11.5,
                Padding = new Thickness(8, 3),
                IsEnabled = i < group.Items.Count - 1,
                Classes = { "Tertiary" },
                [ToolTip.TipProperty] = "順番を1つ下へ",
            };
            downBtn.Click += (_, _) => library.MoveItemWithinGroup(group.Id, item.Id, +1);

            var splitBtn = new Button
            {
                IsEnabled = group.Items.Count > 1,
                Padding = new Thickness(8, 3),
                Classes = { "Tertiary" },
                [ToolTip.TipProperty] = "このディスクを別のタイトルとして分離します",
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children =
                    {
                        new PathIcon { Data = Geometry.Parse(MenuIcons.Split), Width = 12, Height = 12 },
                        new TextBlock { Text = "分離", FontSize = 11 },
                    },
                },
            };
            splitBtn.Click += (_, _) =>
            {
                var split = library.SplitItemToNewGroup(group.Id, item.Id);
                if (split is not null)
                {
                    StatusText.Text = $"別タイトルへ分離しました: {split.Title}";
                }
            };

            var removeBtn = new Button
            {
                Padding = new Thickness(7, 3),
                Classes = { "Danger" },
                [ToolTip.TipProperty] = "このディスクをグループから除外します",
                Content = new PathIcon { Data = Geometry.Parse(MenuIcons.Trash), Width = 12, Height = 12 },
            };
            removeBtn.Click += (_, _) => library.RemoveItem(group.Id, item.Id, deleteCopiedFile: DeleteFilesCheckBox.IsChecked == true);

            opsPanel.Children.Add(upBtn);
            opsPanel.Children.Add(downBtn);
            opsPanel.Children.Add(splitBtn);
            opsPanel.Children.Add(removeBtn);
            Grid.SetColumn(opsPanel, 5);
            editGrid.Children.Add(opsPanel);

            stack.Children.Add(editGrid);

            var mztNote = string.IsNullOrWhiteSpace(item.InternalTitle) ? "" : $"  •  MZT: {item.InternalTitle}";
            var pathText = new TextBlock
            {
                Text = exists
                    ? $"{item.FileName}  •  {FormatSize(item.FileSize)}{mztNote}"
                    : $"[ファイル未検出] {item.DisplayLocation}",
                FontSize = 11,
                Opacity = exists ? 0.72 : 1.0,
                TextTrimming = TextTrimming.CharacterEllipsis,
                [ToolTip.TipProperty] = item.DisplayLocation,
            };
            if (!exists)
            {
                pathText.Foreground = MissingBrush;
            }
            stack.Children.Add(pathText);

            itemCard.Child = stack;
            GroupItemsPanel.Children.Add(itemCard);
        }
    }

    private void UpdateFavoriteToggleVisual(bool isFavorite)
    {
        SelectedGroupFavoriteToggle.IsChecked = isFavorite;
        FavoriteToggleText.Text = isFavorite ? "★ お気に入り" : "☆ お気に入り";
        if (isFavorite)
        {
            FavoriteToggleText.Foreground = FavoriteAmberBrush;
        }
        else
        {
            // Foreground = null は親 ToggleButton からの文字色継承を上書きして透明化するため ClearValue を使用する
            FavoriteToggleText.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 ? $"{bytes / 1024.0:F1} KB" : $"{bytes} B";
}
