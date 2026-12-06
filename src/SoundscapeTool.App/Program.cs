using Avalonia;

namespace SoundscapeTool.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<SoundscapeApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
