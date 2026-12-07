using Avalonia;
using SoundscapeTool.App.Services;

namespace SoundscapeTool.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // A second launch forwards its files to the running editor and exits.
        using var instance = SingleInstance.Acquire(args);
        if (instance is null)
        {
            return;
        }

        SoundscapeApp.Instance = instance;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<SoundscapeApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
