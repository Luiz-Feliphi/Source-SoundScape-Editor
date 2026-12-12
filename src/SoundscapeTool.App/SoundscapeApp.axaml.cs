using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using SoundscapeTool.App.Controls;
using SoundscapeTool.App.Services;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.App.Views;

namespace SoundscapeTool.App;

public sealed class SoundscapeApp : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>Set by <see cref="Program.Main"/> when this process is the running instance; null in tests.</summary>
    public static SingleInstance? Instance { get; set; }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var vm = new MainViewModel(window);
            window.DataContext = vm;
            desktop.MainWindow = window;
            NewBadge.Settings = vm.Settings;
            vm.CloseRequested += window.Close;
            desktop.Exit += (_, _) =>
            {
                vm.AutosaveOnExit();
                vm.Dispose();
                vm.ApplyPendingUpdate();
            };
            vm.Initialize(desktop.Args ?? Array.Empty<string>());

            // Only the real application autosaves (the UI tests build their own windows and must not touch the user's files).
            window.Opened += async (_, _) =>
            {
                if (vm.StartupProgressPath is { } ssp)
                {
                    await vm.LoadProgressAsync(ssp);
                }
                else
                {
                    await vm.OfferRestoreAsync();
                }

                // Sounds and the files that could not be opened (scripts and the .ssp were handled above).
                await vm.OpenLaunchFilesAsync(vm.StartupFiles.Where(f => f.Kind is not (LaunchKind.Script or LaunchKind.Progress)).ToList(), confirm: false);
                vm.StartAutosave();
                await vm.CheckForUpdatesAsync(quiet: true);
            };

            // A second launch (another file double-clicked while the editor is open) hands its files to this window.
            if (Instance is { } instance)
            {
                instance.Received += launch => Dispatcher.UIThread.Post(async () =>
                {
                    window.Activate();
                    await vm.OpenLaunchFilesAsync(LaunchArguments.Classify(launch.Args, launch.WorkingDirectory));
                });
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
