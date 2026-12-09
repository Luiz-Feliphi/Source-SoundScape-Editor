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
        // Record what killed the app (it still exits: carrying on after an unknown failure could save corrupted work).
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write("Unhandled exception", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => CrashLog.Write("Unobserved task exception", e.Exception);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<SoundscapeApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
