using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Mz1500.Core.State;

namespace Mz1500.Gui;

public partial class MainWindow
{
    private readonly GameSessionTracker sessionTracker = new();
    private readonly DispatcherTimer rewindHoldTimer = new() { Interval = TimeSpan.FromMilliseconds(75) };

    private bool isRewindKeyDown;
    private bool isForwardKeyDown;
    private int rewindHoldDirection; // -1 = backward, +1 = forward, 0 = idle
    private bool isRewindSessionActive;
    private bool wasPausedBeforeRewind;

    private void InitializeStateAndRewind()
    {
        ApplyStoredRewindSettings();
        rewindHoldTimer.Tick += (_, _) => OnRewindHoldTick();
        Deactivated += (_, _) => ReleaseRewindHoldKeys();
        RefreshStateMenus();
    }

    private void ApplyStoredRewindSettings()
    {
        runner.Invoke(() =>
        {
            runner.Rewind.Enabled = settings.RewindEnabled;
            runner.Rewind.IntervalFrames = settings.RewindIntervalFrames;
            runner.Rewind.MaxDurationSeconds = settings.RewindMaxSeconds;
        });
    }

    private void OnStateMenuOpened(object? sender, RoutedEventArgs args) => RefreshStateMenus();

    private void OnQuickSaveClick(object? sender, RoutedEventArgs args) => QuickSaveState();

    private void OnQuickLoadClick(object? sender, RoutedEventArgs args) => QuickLoadState();

    private void OnRewindStepClick(object? sender, RoutedEventArgs args)
    {
        if (!settings.RewindEnabled)
        {
            StatusText.Text = "Rewind is disabled in Settings > State & Rewind";
            return;
        }

        if (!runner.Paused)
        {
            SetPausedForRewind(true);
            isRewindSessionActive = true;
            wasPausedBeforeRewind = false;
        }

        ExecuteRewindStep(forward: false);
    }

    private void OnForwardStepClick(object? sender, RoutedEventArgs args)
    {
        if (!settings.RewindEnabled)
        {
            StatusText.Text = "Rewind is disabled in Settings > State & Rewind";
            return;
        }

        if (!runner.Paused && !runner.Rewind.CanStepForward)
        {
            StatusText.Text = "No forward rewind history available";
            return;
        }

        if (!runner.Paused)
        {
            SetPausedForRewind(true);
            isRewindSessionActive = true;
            wasPausedBeforeRewind = false;
        }

        ExecuteRewindStep(forward: true);
    }

    private void OnClearRewindHistoryClick(object? sender, RoutedEventArgs args)
    {
        runner.Invoke(() => runner.Rewind.ResetToCurrent(machine));
        RefreshStateMenus();
        StatusText.Text = "Rewind history cleared";
    }

    private void OnOpenStateFolderClick(object? sender, RoutedEventArgs args)
    {
        try
        {
            Directory.CreateDirectory(sessionTracker.CurrentSessionDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = sessionTracker.CurrentSessionDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not open folder: {ex.Message}";
        }
    }

    private async void OnSaveStateAsClick(object? sender, RoutedEventArgs args) => await SaveStateAsAsync();

    private async void OnLoadStateFileClick(object? sender, RoutedEventArgs args) => await LoadStateFileAsync();

    private void QuickSaveState()
    {
        var path = sessionTracker.GetQuickSlotFilePath();
        try
        {
            MachineStateMetadata meta = null!;
            runner.Invoke(() =>
            {
                meta = MachineStateSerializer.SaveToFile(machine, path, sessionTracker.CurrentSessionLabel);
            });
            RefreshStateMenus();
            StatusText.Text = $"Quick saved [{sessionTracker.CurrentSessionLabel}] (Frame {meta.FrameCount})";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Quick save failed: {ex.Message}";
        }
    }

    private void QuickLoadState()
    {
        var path = sessionTracker.GetQuickSlotFilePath();
        if (!File.Exists(path))
        {
            StatusText.Text = $"No quick save found [{sessionTracker.CurrentSessionLabel}]";
            return;
        }

        LoadStateFromPath(path, "Quick Save");
    }

    private void SaveStateToSlot(int slot)
    {
        slot = Math.Clamp(slot, 1, 10);
        var path = sessionTracker.GetSlotFilePath(slot);
        try
        {
            MachineStateMetadata meta = null!;
            runner.Invoke(() =>
            {
                meta = MachineStateSerializer.SaveToFile(machine, path, sessionTracker.CurrentSessionLabel);
            });
            RefreshStateMenus();
            StatusText.Text = $"Saved Slot {slot} [{sessionTracker.CurrentSessionLabel}] (Frame {meta.FrameCount})";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"State save failed: {ex.Message}";
        }
    }

    private void LoadStateFromSlot(int slot)
    {
        slot = Math.Clamp(slot, 1, 10);
        var path = sessionTracker.GetSlotFilePath(slot);
        if (!File.Exists(path))
        {
            StatusText.Text = $"Slot {slot} is empty [{sessionTracker.CurrentSessionLabel}]";
            return;
        }

        LoadStateFromPath(path, $"Slot {slot}");
    }

    private async Task SaveStateAsAsync()
    {
        Directory.CreateDirectory(sessionTracker.CurrentSessionDirectory);
        var startFolder = await StorageProvider.TryGetFolderFromPathAsync(sessionTracker.CurrentSessionDirectory);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedStartLocation = startFolder,
            SuggestedFileName = $"{sessionTracker.CurrentSessionKey}_{DateTime.Now:yyyyMMdd_HHmmss}",
            DefaultExtension = "mzstate",
            FileTypeChoices = [new FilePickerFileType("MZ-1500 State File") { Patterns = ["*.mzstate"] }],
        });
        var path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        try
        {
            MachineStateMetadata meta = null!;
            runner.Invoke(() =>
            {
                meta = MachineStateSerializer.SaveToFile(machine, path, sessionTracker.CurrentSessionLabel);
            });
            StatusText.Text = $"Saved state: {Path.GetFileName(path)} (Frame {meta.FrameCount})";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"State save failed: {ex.Message}";
        }
    }

    private async Task LoadStateFileAsync()
    {
        IStorageFolder? startFolder = null;
        if (Directory.Exists(sessionTracker.CurrentSessionDirectory))
        {
            startFolder = await StorageProvider.TryGetFolderFromPathAsync(sessionTracker.CurrentSessionDirectory);
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load MZ-1500 State File",
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
            FileTypeFilter =
            [
                new FilePickerFileType("MZ-1500 State File") { Patterns = ["*.mzstate"] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (path is null)
        {
            return;
        }

        LoadStateFromPath(path, Path.GetFileName(path));
    }

    private void LoadStateFromPath(string path, string displayLabel)
    {
        try
        {
            ReleaseRewindHoldKeys();
            isRewindSessionActive = false;

            MachineStateMetadata meta = null!;
            runner.Invoke(() =>
            {
                meta = MachineStateSerializer.LoadFromFile(machine, path);
                runner.Rewind.ResetToCurrent(machine);
                runner.NotifyStateRestored();
            });

            sessionTracker.OnStateLoaded(meta.SessionLabel, machine);
            AfterStateRestored();
            StatusText.Text = $"Loaded {displayLabel} (Frame {meta.FrameCount})";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"State load failed: {ex.Message}";
        }
    }

    private void AfterStateRestored()
    {
        paletteFrame = -1;
        ComposePaletteLookup();
        Screen.Present(machine.FrameBuffer, composedPalette);
        displayedFrameVersion = runner.FrameVersion;

        RefreshQdMenuState();
        RebuildQdHistoryMenu();
        RebuildTapeHistoryMenu();
        RefreshFloppyMenus(0);
        RefreshFloppyMenus(1);
        RefreshStateMenus();
    }

    private void RefreshStateMenus()
    {
        var quickPath = sessionTracker.GetQuickSlotFilePath();
        var hasQuick = MachineStateSerializer.TryReadMetadata(quickPath, out var meta) && meta is not null;

        StateSessionMenuItem.Header = $"Group: {EscapeMenuHeader(sessionTracker.CurrentSessionLabel)}";
        QuickLoadMenuLabel.Text = hasQuick
            ? $"クイックロード ({meta!.SavedAtUtc.ToLocalTime():MM/dd HH:mm:ss} - F{meta.FrameCount})"
            : "クイックロード (未保存)";
        QuickLoadMenuItem.IsEnabled = hasQuick;
        ToolTip.SetTip(QuickLoadMenuItem, hasQuick ? meta!.MediaSummary : null);

        RewindStepMenuItem.IsEnabled = settings.RewindEnabled && runner.Rewind.Count > 1;
        ForwardStepMenuItem.IsEnabled = settings.RewindEnabled && runner.Rewind.CanStepForward;
        ClearRewindMenuItem.IsEnabled = settings.RewindEnabled && runner.Rewind.Count > 0;

        SaveToSlotMenu.Items.Clear();
        LoadFromSlotMenu.Items.Clear();

        for (var i = 1; i <= 10; i++)
        {
            var slotIndex = i;
            var slotPath = sessionTracker.GetSlotFilePath(slotIndex);
            var hasMeta = MachineStateSerializer.TryReadMetadata(slotPath, out var slotMeta) && slotMeta is not null;
            var summary = hasMeta
                ? $"{slotMeta!.SavedAtUtc.ToLocalTime():MM/dd HH:mm:ss} - F{slotMeta.FrameCount}"
                : "(Empty)";
            var header = $"_{slotIndex % 10}. Slot {slotIndex}  {EscapeMenuHeader(summary)}";

            var saveItem = new MenuItem
            {
                Icon = MenuGlyphIcon.Create(MenuIcons.Save, MenuCategory.Emulator),
                Header = header,
            };
            if (hasMeta)
            {
                ToolTip.SetTip(saveItem, slotMeta!.MediaSummary);
            }

            saveItem.Click += (_, _) => SaveStateToSlot(slotIndex);
            SaveToSlotMenu.Items.Add(saveItem);

            var loadItem = new MenuItem
            {
                Icon = MenuGlyphIcon.Create(MenuIcons.Load, MenuCategory.Emulator),
                Header = header,
                IsEnabled = hasMeta,
            };
            if (hasMeta)
            {
                ToolTip.SetTip(loadItem, slotMeta!.MediaSummary);
            }

            loadItem.Click += (_, _) => LoadStateFromSlot(slotIndex);
            LoadFromSlotMenu.Items.Add(loadItem);
        }
    }

    // --- Rewind / Step Forward keyboard hold flow ----------------------------

    private void HandleRewindKeyDown()
    {
        if (!settings.RewindEnabled)
        {
            StatusText.Text = "Rewind is disabled in Settings > State & Rewind";
            return;
        }

        if (isRewindKeyDown)
        {
            return;
        }

        isRewindKeyDown = true;
        if (!isRewindSessionActive)
        {
            wasPausedBeforeRewind = runner.Paused;
            isRewindSessionActive = true;
        }

        if (!runner.Paused)
        {
            SetPausedForRewind(true);
        }

        ExecuteRewindStep(forward: false);
        rewindHoldDirection = -1;
        rewindHoldTimer.Start();
    }

    private void HandleForwardKeyDown()
    {
        if (!settings.RewindEnabled)
        {
            StatusText.Text = "Rewind is disabled in Settings > State & Rewind";
            return;
        }

        if (isForwardKeyDown)
        {
            return;
        }

        isForwardKeyDown = true;
        if (!runner.Paused && !runner.Rewind.CanStepForward)
        {
            StatusText.Text = "No forward rewind history available";
            return;
        }

        if (!isRewindSessionActive)
        {
            wasPausedBeforeRewind = runner.Paused;
            isRewindSessionActive = true;
        }

        if (!runner.Paused)
        {
            SetPausedForRewind(true);
        }

        ExecuteRewindStep(forward: true);
        rewindHoldDirection = 1;
        rewindHoldTimer.Start();
    }

    private void HandleRewindKeyUp()
    {
        isRewindKeyDown = false;
        if (isForwardKeyDown)
        {
            rewindHoldDirection = 1;
            return;
        }

        FinishRewindHold();
    }

    private void HandleForwardKeyUp()
    {
        isForwardKeyDown = false;
        if (isRewindKeyDown)
        {
            rewindHoldDirection = -1;
            return;
        }

        FinishRewindHold();
    }

    private void ReleaseRewindHoldKeys()
    {
        if (!isRewindKeyDown && !isForwardKeyDown && !rewindHoldTimer.IsEnabled)
        {
            return;
        }

        isRewindKeyDown = false;
        isForwardKeyDown = false;
        FinishRewindHold();
    }

    private void FinishRewindHold()
    {
        rewindHoldTimer.Stop();
        rewindHoldDirection = 0;

        if (!isRewindSessionActive)
        {
            return;
        }

        if (wasPausedBeforeRewind)
        {
            return;
        }

        if (settings.RewindAutoResumeOnRelease)
        {
            isRewindSessionActive = false;
            SetPausedForRewind(false);
        }
        else
        {
            StatusText.Text = $"Rewound to frame {machine.FrameCount} (Paused - Ctrl+P to resume)";
        }
    }

    private void OnRewindHoldTick()
    {
        if (rewindHoldDirection < 0)
        {
            ExecuteRewindStep(forward: false);
        }
        else if (rewindHoldDirection > 0)
        {
            ExecuteRewindStep(forward: true);
        }
    }

    private void ExecuteRewindStep(bool forward)
    {
        var moved = forward ? runner.RewindStepForward() : runner.RewindStepBackward();
        if (!moved)
        {
            StatusText.Text = forward
                ? $"At latest frame ({machine.FrameCount})"
                : $"At oldest rewind frame ({machine.FrameCount})";
            return;
        }

        AfterStateRestored();
        var deltaFrames = runner.Rewind.LatestFrameCount - machine.FrameCount;
        var deltaSec = deltaFrames / Mz1500.Core.Machine.HardwareConstants.FramesPerSecond;
        StatusText.Text = forward
            ? $"Step forward: frame {machine.FrameCount} (-{deltaSec:F2}s)"
            : $"Rewind: frame {machine.FrameCount} (-{deltaSec:F2}s)";
    }

    private void SetPausedForRewind(bool paused)
    {
        runner.Paused = paused;
        PauseMenuItem.IsChecked = paused;
        if (paused)
        {
            audio?.Stop();
        }
        else
        {
            audio?.Start();
            StatusText.Text = "Resumed";
        }
    }
}
