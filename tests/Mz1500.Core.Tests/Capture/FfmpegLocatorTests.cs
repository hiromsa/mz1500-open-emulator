using Mz1500.Core.Capture;

namespace Mz1500.Core.Tests;

/// <summary>Tests for the ffmpeg executable resolution.</summary>
public class FfmpegLocatorTests
{
    [Fact]
    public void Resolve_ExistingConfiguredPath_IsReturnedUnchanged()
    {
        var dummy = Path.Combine(Path.GetTempPath(), $"mz_ffmpeg_found_{Guid.NewGuid():N}.exe");
        File.WriteAllText(dummy, string.Empty);
        try
        {
            Assert.Equal(dummy, FfmpegLocator.Resolve(dummy));
        }
        finally
        {
            File.Delete(dummy);
        }
    }

    [Fact]
    public void Resolve_MissingConfiguredPath_Throws()
    {
        Assert.Throws<FileNotFoundException>(
            () => FfmpegLocator.Resolve(Path.Combine(Path.GetTempPath(), "does_not_exist_ffmpeg.exe")));
    }

    [Fact]
    public void Resolve_EmptyConfiguredPath_UsesThePathSearch()
    {
        var inPath = FfmpegLocator.FindInPath();
        if (inPath is null)
        {
            Assert.Throws<FileNotFoundException>(() => FfmpegLocator.Resolve(null));
            return;
        }

        Assert.Equal(inPath, FfmpegLocator.Resolve(string.Empty));
    }

    [Fact]
    public void FindInPath_FindsFfmpegInPathDirectories()
    {
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            var directory = Directory.CreateTempSubdirectory("mz_ffmpeg_path").FullName;
            var dummy = Path.Combine(directory, "ffmpeg.exe");
            File.WriteAllText(dummy, string.Empty);

            Environment.SetEnvironmentVariable("PATH", directory);
            Assert.Equal(dummy, FfmpegLocator.FindInPath());
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
        }
    }
}
