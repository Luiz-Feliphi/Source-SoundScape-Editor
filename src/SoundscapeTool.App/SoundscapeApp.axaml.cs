using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.App.Views;

namespace SoundscapeTool.App;

public sealed class SoundscapeApp : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var vm = new MainViewModel(window);
            window.DataContext = vm;
            desktop.MainWindow = window;
            desktop.Exit += (_, _) =>
            {
                vm.AutosaveOnExit();
                vm.Dispose();
            };
            vm.Initialize(desktop.Args ?? Array.Empty<string>());

            // Only the real application autosaves (the UI tests build their own windows and must not touch the user's files).
            window.Opened += async (_, _) =>
            {
                await vm.OfferRestoreAsync();
                vm.StartAutosave();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
