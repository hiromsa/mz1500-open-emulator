using System.IO;
using Mz1500.Core.Machine;

namespace Mz1500.Gui;

/// <summary>
/// Tracks the active "game session" used to group quick save/load slots.
/// When a multi-disk game swaps disks without resetting the machine, the session
/// stays anchored to the first loaded disk so all save slots remain together.
/// </summary>
public sealed class GameSessionTracker
{
    public const string DefaultSessionKey = "default";
    public const string DefaultSessionLabel = "Default";

    private readonly string rootDirectory;

    public GameSessionTracker(string? rootDirectory = null)
    {
        this.rootDirectory = rootDirectory ?? EmulatorSettings.GetStateRootDirectory();
    }

    /// <summary>Filesystem-safe folder key for the active game session.</summary>
    public string CurrentSessionKey { get; private set; } = DefaultSessionKey;

    /// <summary>Human-readable label for menus and metadata.</summary>
    public string CurrentSessionLabel { get; private set; } = DefaultSessionLabel;

    /// <summary>Directory path containing slot files for the active session.</summary>
    public string CurrentSessionDirectory => Path.Combine(rootDirectory, CurrentSessionKey);

    /// <summary>Called when a media image is booted directly (e.g. command line startup).</summary>
    public void OnMediaBooted(string mediaPath) => SetSessionFromPath(mediaPath);

    /// <summary>
    /// Called when a media image is inserted without resetting the machine.
    /// Keeps the current game session if one is already established (multi-disk swaps).
    /// </summary>
    public void OnMediaInserted(string mediaPath)
    {
        if (string.Equals(CurrentSessionKey, DefaultSessionKey, StringComparison.Ordinal))
        {
            SetSessionFromPath(mediaPath);
        }
    }

    /// <summary>
    /// Called on machine reset: anchors the session to the currently inserted primary media
    /// (FD1 -> QD -> Tape -> FD2), or resets to Default if no media is inserted.
    /// </summary>
    public void OnMachineReset(Mz1500Machine machine)
    {
        var primaryPath = GetPrimaryInsertedMediaPath(machine);
        if (primaryPath is not null)
        {
            SetSessionFromPath(primaryPath);
        }
        else
        {
            CurrentSessionKey = DefaultSessionKey;
            CurrentSessionLabel = DefaultSessionLabel;
        }
    }

    /// <summary>Restores the session label from a loaded state file when available.</summary>
    public void OnStateLoaded(string? sessionLabel, Mz1500Machine machine)
    {
        if (!string.IsNullOrWhiteSpace(sessionLabel) &&
            !string.Equals(sessionLabel, DefaultSessionLabel, StringComparison.Ordinal))
        {
            SetSessionFromLabel(sessionLabel);
            return;
        }

        OnMachineReset(machine);
    }

    /// <summary>Returns the file path for the session's Quick Save/Load slot.</summary>
    public string GetQuickSlotFilePath() =>
        Path.Combine(CurrentSessionDirectory, "quick.mzstate");

    /// <summary>Returns the file path for numbered save slot <paramref name="slot"/> (1-10).</summary>
    public string GetSlotFilePath(int slot) =>
        Path.Combine(CurrentSessionDirectory, $"slot_{Math.Clamp(slot, 1, 10)}.mzstate");

    private void SetSessionFromPath(string mediaPath)
    {
        var title = Path.GetFileNameWithoutExtension(mediaPath);
        if (string.IsNullOrWhiteSpace(title))
        {
            title = DefaultSessionLabel;
        }

        SetSessionFromLabel(title);
    }

    private void SetSessionFromLabel(string label)
    {
        CurrentSessionLabel = label;
        CurrentSessionKey = SanitizeFileName(label);
    }

    private static string? GetPrimaryInsertedMediaPath(Mz1500Machine machine)
    {
        var fd0 = machine.FloppyController.GetDisk(0);
        if (fd0.Inserted && !string.IsNullOrEmpty(fd0.FilePath))
        {
            return fd0.FilePath;
        }

        if (machine.QuickDisk.IsInserted && !string.IsNullOrEmpty(machine.QuickDisk.FilePath))
        {
            return machine.QuickDisk.FilePath;
        }

        if (machine.DataRecorder.IsPlaying && !string.IsNullOrEmpty(machine.DataRecorder.FilePath))
        {
            return machine.DataRecorder.FilePath;
        }

        var fd1 = machine.FloppyController.GetDisk(1);
        if (fd1.Inserted && !string.IsNullOrEmpty(fd1.FilePath))
        {
            return fd1.FilePath;
        }

        return null;
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        var sanitized = new string(chars).Trim('.', ' ');
        if (string.IsNullOrEmpty(sanitized))
        {
            return DefaultSessionKey;
        }

        return sanitized.Length > 80 ? sanitized[..80] : sanitized;
    }
}
