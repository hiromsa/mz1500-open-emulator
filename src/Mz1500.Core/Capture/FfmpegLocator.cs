namespace Mz1500.Core.Capture;

/// <summary>
/// Locates the ffmpeg executable: an explicitly configured path wins,
/// otherwise the directories of the PATH environment variable are searched.
/// </summary>
public static class FfmpegLocator
{
    /// <summary>
    /// Resolves the ffmpeg executable path; throws when no usable ffmpeg was found.
    /// </summary>
    /// <param name="configuredPath">Path configured in the settings (may be empty).</param>
    public static string Resolve(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (File.Exists(configuredPath))
            {
                return configuredPath;
            }

            throw new FileNotFoundException($"The configured ffmpeg executable was not found: {configuredPath}");
        }

        var found = FindInPath();
        if (found is null)
        {
            throw new FileNotFoundException(
                "ffmpeg.exe was not found in PATH. Install FFmpeg or set its path in Settings > Capture.");
        }

        return found;
    }

    /// <summary>Returns the first ffmpeg.exe found in the PATH directories, or null.</summary>
    public static string? FindInPath()
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVariable))
        {
            return null;
        }

        foreach (var directory in pathVariable.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(directory, "ffmpeg.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
