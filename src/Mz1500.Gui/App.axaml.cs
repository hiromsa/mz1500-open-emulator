using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Mz1500.Gui;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var settings = new EmulatorSettings();
        settings.Load();
        RequestedThemeVariant = settings.ThemeVariant switch
        {
            "Light" => Avalonia.Styling.ThemeVariant.Light,
            "Dark" => Avalonia.Styling.ThemeVariant.Dark,
            _ => Avalonia.Styling.ThemeVariant.Default,
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // a quick disk / tape image path on the command line is inserted and
            // booted right after the ROMs are loaded (see MainWindow.OnLoaded)
            desktop.MainWindow = new MainWindow(MainWindow.FindMediaPathArgument(desktop.Args ?? []));
        }

        base.OnFrameworkInitializationCompleted();
    }
}