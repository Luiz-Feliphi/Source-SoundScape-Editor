using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;

namespace SoundscapeTool.App.ViewModels;

/// <summary>App updates: the "Update" button in the menu bar, Help › Check for updates, and the install on exit.</summary>
public sealed partial class MainViewModel
{
    private UpdateInfo? _update;
    private string? _updateFiles;

    [ObservableProperty]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    private string _updateText = string.Empty;

    /// <summary>Raised when a downloaded update needs the window closed (unsaved changes are asked about as usual).</summary>
    public event Action? CloseRequested;

    /// <summary>Looks for a newer release; <paramref name="quiet"/> (the check at start-up) reports nothing when there is none or offline.</summary>
    public async Task CheckForUpdatesAsync(bool quiet)
    {
        if (UpdateService.InstallDirectory is null)
        {
            if (!quiet)
            {
                await Dialogs.ShowMessageAsync("Updates", "This is a development build; updates install only into a published copy.");
            }

            return;
        }

        try
        {
            _update = await UpdateService.CheckAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            if (!quiet)
            {
                await Dialogs.ShowMessageAsync("Updates", "Could not check for updates: " + ex.Message);
            }

            return;
        }

        IsUpdateAvailable = _update is not null;
        UpdateText = _update is null ? string.Empty : $"Update to {_update.Tag}";
        if (!quiet && _update is null)
        {
            await Dialogs.ShowMessageAsync("Updates", $"You have the latest version ({UpdateService.CurrentVersion}).");
        }
    }

    [RelayCommand]
    private Task CheckForUpdates() => CheckForUpdatesAsync(quiet: false);

    [RelayCommand]
    private async Task InstallUpdate()
    {
        if (_update is null)
        {
            return;
        }

        if (_updateFiles is null)
        {
            if (await Dialogs.AskAsync("Update Soundscape Tool",
                    $"Version {_update.Tag} is available (you have {UpdateService.CurrentVersion}).\n\n" +
                    "It is downloaded now; then the app closes, installs it and opens again. You are asked about unsaved changes first.",
                    "Update", "Not now", allowCancel: false) != true)
            {
                return;
            }

            try
            {
                _updateFiles = await UpdateService.DownloadAsync(_update, new Progress<double>(p => UpdateText = $"Downloading… {p:P0}"));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                UpdateText = $"Update to {_update.Tag}";
                await Dialogs.ShowMessageAsync("Update failed", "The update could not be downloaded: " + ex.Message);
                return;
            }

            UpdateText = "Restart to update";
        }

        CloseRequested?.Invoke();
    }

    /// <summary>Called as the application exits: hands a downloaded update to the script that installs it.</summary>
    public void ApplyPendingUpdate()
    {
        if (_updateFiles is null || UpdateService.InstallDirectory is not { } dir)
        {
            return;
        }

        try
        {
            UpdateService.ApplyAfterExit(_updateFiles, dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Exiting anyway: the old version stays installed and offers the update again next start.
        }
    }
}
