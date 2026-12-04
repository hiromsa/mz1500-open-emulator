using System.IO;

namespace Mz1500.Gui;

/// <summary>
/// Locates the MZ-1500 ROM image directory (IPL.ROM / FONT.ROM / EXT.ROM).
/// Priority: a "rom" or "romsample" folder beside the executable (portable
/// release layout), then the folder saved in the settings, then a "romsample"
/// folder found by walking up from the executable (development repository).
/// </summary>
public static class RomLocator
{
    /// <summary>Folder names checked directly beside the executable, in order.</summary>
    private static readonly string[] localFolderNames = ["rom", "romsample"];

    /// <summary>Returns the ROM directory to use, or null when none is found.</summary>
    public static string? Find(string? savedDirectory)
    {
        foreach (var name in localFolderNames)
        {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            if (Directory.Exists(path) && HasBootRom(path))
            {
                return path;
            }
        }

        if (!string.IsNullOrWhiteSpace(savedDirectory) && Directory.Exists(savedDirectory))
        {
            return savedDirectory;
        }

        // development repository layout: romsample sits above bin\...\Debug
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "romsample");
            if (Directory.Exists(candidate) && HasBootRom(candidate))
            {
                return candidate;
            }

            directory = directory.Parent!;
        }

        return null;
    }

    /// <summary>The IPL ROM is the minimum image required to boot the machine.</summary>
    public static bool HasBootRom(string directory) =>
        File.Exists(Path.Combine(directory, "IPL.ROM"));
}
