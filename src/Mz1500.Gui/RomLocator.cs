using System.IO;

namespace Mz1500.Gui;

/// <summary>
/// Locates the MZ-1500 monitor ROM directory (IPL.ROM / EXT.ROM) and font ROM directory (FONT.ROM).
/// When an explicit directory is saved in settings and exists, it is honored first;
/// otherwise a local "rom" / "romsample" folder beside the executable or a parent "romsample" folder is used.
/// </summary>
public static class RomLocator
{
    /// <summary>Folder names checked directly beside the executable, in order.</summary>
    private static readonly string[] localFolderNames = ["rom", "romsample"];

    /// <summary>Backwards-compatible alias for <see cref="FindMonitor"/>.</summary>
    public static string? Find(string? savedDirectory) => FindMonitor(savedDirectory);

    /// <summary>Returns the monitor ROM directory to use, or null when none is found.</summary>
    public static string? FindMonitor(string? savedMonitorDirectory)
    {
        if (!string.IsNullOrWhiteSpace(savedMonitorDirectory) && Directory.Exists(savedMonitorDirectory))
        {
            return savedMonitorDirectory;
        }

        return FindDefaultDirectory(HasBootRom);
    }

    /// <summary>
    /// Returns the font ROM directory to use: an explicit <paramref name="savedFontDirectory"/> if it exists,
    /// otherwise <paramref name="monitorDirectory"/> when it contains FONT.ROM, otherwise a default bundled/repo
    /// folder containing FONT.ROM, or finally <paramref name="monitorDirectory"/>.
    /// </summary>
    public static string? FindFont(string? savedFontDirectory, string? monitorDirectory)
    {
        if (!string.IsNullOrWhiteSpace(savedFontDirectory) && Directory.Exists(savedFontDirectory))
        {
            return savedFontDirectory;
        }

        if (!string.IsNullOrWhiteSpace(monitorDirectory) && HasFontRom(monitorDirectory))
        {
            return monitorDirectory;
        }

        return FindDefaultDirectory(HasFontRom) ?? monitorDirectory;
    }

    /// <summary>The IPL ROM is the minimum image required to boot the machine.</summary>
    public static bool HasBootRom(string directory) =>
        File.Exists(Path.Combine(directory, "IPL.ROM"));

    /// <summary>Returns true if EXT.ROM exists in <paramref name="directory"/>.</summary>
    public static bool HasExtRom(string directory) =>
        File.Exists(Path.Combine(directory, "EXT.ROM"));

    /// <summary>Returns true if FONT.ROM exists in <paramref name="directory"/>.</summary>
    public static bool HasFontRom(string directory) =>
        File.Exists(Path.Combine(directory, "FONT.ROM"));

    /// <summary>Returns the leaf folder name for compact UI status display.</summary>
    public static string GetFolderDisplayName(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return "(none)";
        }

        var trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private static string? FindDefaultDirectory(Func<string, bool> predicate)
    {
        foreach (var name in localFolderNames)
        {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            if (Directory.Exists(path) && predicate(path))
            {
                return path;
            }
        }

        // development repository layout: romsample sits above bin\...\Debug
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "romsample");
            if (Directory.Exists(candidate) && predicate(candidate))
            {
                return candidate;
            }

            directory = directory.Parent!;
        }

        return null;
    }
}
