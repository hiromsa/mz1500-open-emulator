using System.IO;
using System.Text.Json;

namespace Mz1500.Gui;

/// <summary>
/// Most recently used media image paths (newest first) shown in the QD menu.
/// The list is persisted as JSON under the per-user application data directory
/// so it survives application restarts. Keeps at most <see cref="MaxEntries"/>
/// entries.
/// </summary>
public sealed class RecentFileHistory
{
    /// <summary>Number of entries kept in the history.</summary>
    public const int MaxEntries = 10;

    private static readonly JsonSerializerOptions serializerOptions = new() { WriteIndented = true };

    private readonly string filePath;
    private readonly List<string> paths = [];

    /// <summary>Creates the history; <paramref name="filePath"/> defaults to
    /// %APPDATA%\Mz1500Emulator\recent_qd.json.</summary>
    public RecentFileHistory(string? filePath = null)
    {
        this.filePath = filePath ?? GetDefaultFilePath();
    }

    /// <summary>History paths, newest first.</summary>
    public IReadOnlyList<string> Paths => paths;

    /// <summary>Moves the path to the front of the history (deduplicated, capped).</summary>
    public void Add(string path)
    {
        paths.RemoveAll(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase));
        paths.Insert(0, path);
        if (paths.Count > MaxEntries)
        {
            paths.RemoveRange(MaxEntries, paths.Count - MaxEntries);
        }
    }

    /// <summary>Loads the history; a missing or broken file yields an empty history.</summary>
    public void Load()
    {
        paths.Clear();
        try
        {
            if (!File.Exists(filePath))
            {
                return;
            }

            var stored = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(filePath));
            if (stored is null)
            {
                return;
            }

            foreach (var path in stored)
            {
                if (!string.IsNullOrWhiteSpace(path) &&
                    !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    paths.Add(path);
                }
            }

            if (paths.Count > MaxEntries)
            {
                paths.RemoveRange(MaxEntries, paths.Count - MaxEntries);
            }
        }
        catch (Exception)
        {
            // a broken history file must not keep the emulator from starting
            paths.Clear();
        }
    }

    /// <summary>Writes the history; failures (e.g. read-only location) are ignored.</summary>
    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(filePath, JsonSerializer.Serialize(paths, serializerOptions));
        }
        catch (Exception)
        {
            // losing the history is preferable to crashing on save
        }
    }

    private static string GetDefaultFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            "recent_qd.json");

    /// <summary>Creates a history store for floppy disk drive <paramref name="driveIndex"/> (0 = FD1, 1 = FD2).</summary>
    public static RecentFileHistory ForFloppyDrive(int driveIndex) =>
        new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            $"recent_fd{driveIndex + 1}.json"));

    /// <summary>Creates a history store for cassette tape images.</summary>
    public static RecentFileHistory ForTape() =>
        new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            "recent_tape.json"));
}
