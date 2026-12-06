using System.Reflection;

namespace Mz1500.Gui;

/// <summary>Application version string sourced from <c>Directory.Build.props</c>.</summary>
internal static class AppVersion
{
    public const string ProductName = "MZ-1500 Open Emulator";

    public static string Current { get; } =
        typeof(AppVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
        ?? typeof(AppVersion).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";

    public static string Display => $"v{Current}";

    public static string WindowTitle(bool paused = false) =>
        paused ? $"{ProductName} {Display} [PAUSED]" : $"{ProductName} {Display}";
}
