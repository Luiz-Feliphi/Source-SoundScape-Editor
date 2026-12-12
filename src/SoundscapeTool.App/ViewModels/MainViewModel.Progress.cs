using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Audio;

namespace SoundscapeTool.App.ViewModels;

/// <summary>
/// MainViewModel: SoundScapeProgress files (.ssp). They keep the whole session (open files with their unsaved text, the
/// selection and the Audio editor's sound and marked sounds) and are written again every five minutes.
/// </summary>
public sealed partial class MainViewModel
{
    public static readonly TimeSpan AutosaveInterval = TimeSpan.FromMinutes(5);

    private DispatcherTimer? _autosaveTimer;
    private bool _writingProgress;

    /// <summary>Where autosave writes until the user saves a progress file of their own.</summary>
    public static string AutosavePath => Path.Combine(AppPaths.ConfigDirectory, "autosave" + ProgressFile.Extension);

    /// <summary>The progress file chosen with Save progress as / Open progress; autosave writes there.</summary>
    public string? ProgressPath { get; private set; }

    /// <summary>A .ssp passed on the command line (opened from Explorer): loaded instead of offering the autosave.</summary>
    public string? StartupProgressPath { get; private set; }

    /// <summary>Makes double-clicking a .ssp in Explorer open it in this copy of the application.</summary>
    [RelayCommand]
    private async Task AssociateProgressFiles()
    {
        string? exe = Environment.ProcessPath;
        if (exe is null || !FileAssociation.RegisterProgressFiles(exe))
        {
            await Dialogs.ShowMessageAsync("Open .ssp files with Soundscape Tool", "This only works on Windows.");
            return;
        }

        StatusText = $".ssp files now open with {exe}";
    }

    /// <summary>The whole session as a progress state, and the Audio editor's sound (null when none is open).</summary>
    public ProgressState CaptureProgress(out AudioClip? clip)
    {
        FlushText();
        clip = AudioEditor.Clip;
        var docs = Documents.Select(d => new ProgressDocument(
            d.Document.Script.ToText(), d.Document.Path, d.Document.Origin, d.Document.IsReadOnly, d.Document.IsDirty)).ToArray();
        return new ProgressState(
            ProgressFile.CurrentVersion, DateTime.Now, docs,
            ActiveDocument is null ? -1 : Documents.IndexOf(ActiveDocument),
            SelectedSoundscape?.Name, SelectedRule?.Index ?? -1, LeftTab, AudioEditor.ToProgress());
    }

    /// <summary>Replaces the session with a progress file. Returns false (and says why) when the file cannot be read.</summary>
    public async Task<bool> LoadProgressAsync(string path)
    {
        ProgressState state;
        AudioClip? clip;
        try
        {
            (state, clip) = await Task.Run(() => (ProgressFile.Load(path, out var c), c));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            await Dialogs.ShowMessageAsync("Open progress", $"Could not read {path}:\n{ex.Message}");
            return false;
        }

        foreach (var d in Documents)
        {
            Library.Remove(d.Document.Script);
        }

        Documents.Clear();
        ActiveDocument = null;
        SelectedSoundscape = null;
        foreach (var d in state.Documents)
        {
            AddDocument(ScriptDocument.Restore(d.Text, d.Path, d.Origin, d.ReadOnly, d.Dirty));
        }

        if (Documents.Count == 0)
        {
            AddDocument(ScriptDocument.New());
        }

        var active = state.ActiveDocument >= 0 && state.ActiveDocument < Documents.Count ? Documents[state.ActiveDocument] : Documents[0];
        SelectFirstSoundscape(active);
        if (state.SelectedSoundscape is { } name && active.Soundscapes.FirstOrDefault(s => s.Name == name) is { } soundscape)
        {
            SelectedTreeItem = soundscape;
        }

        if (state.SelectedRule >= 0 && state.SelectedRule < Rules.Count)
        {
            SelectedRule = Rules[state.SelectedRule];
        }

        if (state.Audio is not null)
        {
            if (clip is not null)
            {
                AudioEditor.LoadProgress(state.Audio, clip);
            }
            else
            {
                await Dialogs.ShowMessageAsync("Audio file not identified",
                    $"The Audio editor's sound ({state.Audio.FileName}) was not identified in this progress file: it is missing or damaged, " +
                    "so it could not be restored. The rest of the progress was restored.");
            }
        }

        LeftTab = Math.Clamp(state.LeftTab, 0, 3);
        if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(AutosavePath), StringComparison.OrdinalIgnoreCase))
        {
            ProgressPath = path;
        }

        ScheduleValidate();
        StatusText = $"Progress restored from {Path.GetFileName(path)} (saved {state.SavedAt:g}).";
        return true;
    }

    /// <summary>Files from launch arguments chosen before the window was shown (opened by <see cref="OpenLaunchFilesAsync"/>).</summary>
    public IReadOnlyList<LaunchItem> StartupFiles { get; private set; } = Array.Empty<LaunchItem>();

    /// <summary>
    /// Opens files given on the command line, forwarded by a second instance, or dropped on the window: scripts as documents, the
    /// first sound in the Audio editor, a progress file as the session (after asking about unsaved work when <paramref name="confirm"/>).
    /// Missing and unsupported files are reported, never silently skipped. Returns the problems.
    /// </summary>
    public async Task<IReadOnlyList<string>> OpenLaunchFilesAsync(IReadOnlyList<LaunchItem> items, bool confirm = true)
    {
        var problems = items.Where(i => i.Problem is not null).Select(i => i.Problem!).ToList();
        var progress = items.Where(i => i.Kind == LaunchKind.Progress).ToList();
        if (progress.Count > 0)
        {
            if (progress.Count > 1)
            {
                problems.Add($"Only one progress file can be open: {Path.GetFileName(progress[0].Path)} was opened, the others were not.");
            }

            if (!confirm || await ConfirmExitAsync())
            {
                await LoadProgressAsync(progress[0].Path);
            }
        }

        DocumentItem? first = null;
        foreach (var script in items.Where(i => i.Kind == LaunchKind.Script))
        {
            first ??= OpenPath(script.Path, select: false);
        }

        if (first is not null)
        {
            SelectFirstSoundscape(first);
        }

        var audio = items.Where(i => i.Kind == LaunchKind.Audio).ToList();
        if (audio.Count > 0)
        {
            if (audio.Count > 1)
            {
                problems.Add($"The Audio editor holds one sound: {Path.GetFileName(audio[0].Path)} was opened, the others were not.");
            }

            await AudioEditor.OpenFileAsync(audio[0].Path);
            LeftTab = AudioEditorTabIndex;
        }

        if (problems.Count > 0)
        {
            StatusText = problems[0];
            await Dialogs.ShowMessageAsync("Some files were not opened", string.Join(Environment.NewLine, problems));
        }

        return problems;
    }

    /// <summary>Index of the Audio editor in the left tabs.</summary>
    public const int AudioEditorTabIndex = 2;

    [RelayCommand]
    private async Task OpenProgress()
    {
        var files = await Dialogs.OpenFilesAsync("Open progress (SoundScapeProgress .ssp)", allowMultiple: false);
        if (files.Count == 0 || !await ConfirmExitAsync())
        {
            return;
        }

        await LoadProgressAsync(files[0]);
    }

    [RelayCommand]
    private async Task SaveProgress()
    {
        if (ProgressPath is null)
        {
            await SaveProgressAs();
            return;
        }

        await WriteProgressAsync(ProgressPath, "Progress saved to ");
    }

    [RelayCommand]
    private async Task SaveProgressAs()
    {
        string? path = await Dialogs.SaveFileAsync("Save progress", "SoundScapeProgress" + ProgressFile.Extension);
        if (path is not null && await WriteProgressAsync(path, "Progress saved to "))
        {
            ProgressPath = path;
        }
    }

    private async Task<bool> WriteProgressAsync(string path, string status)
    {
        if (_writingProgress)
        {
            return false;
        }

        _writingProgress = true;
        try
        {
            var state = CaptureProgress(out var clip);
            await Task.Run(() => ProgressFile.Save(path, state, clip));
            StatusText = $"{status}{Path.GetFileName(path)} at {DateTime.Now:t}.";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Could not save the progress to {path}: {ex.Message}";
            return false;
        }
        finally
        {
            _writingProgress = false;
        }
    }

    /// <summary>Anything that would be lost on exit: an unsaved file, or a sound in the Audio editor.</summary>
    public bool HasUnsavedWork => Documents.Any(d => d.Document.IsDirty) || AudioEditor.HasClip;

    /// <summary>Writes the progress every <see cref="AutosaveInterval"/>: to the chosen .ssp, or to the automatic one.</summary>
    public void StartAutosave()
    {
        _autosaveTimer ??= new DispatcherTimer(AutosaveInterval, DispatcherPriority.Background, async (_, _) => await AutosaveAsync());
        _autosaveTimer.Start();
    }

    public async Task AutosaveAsync()
    {
        if (ProgressPath is { } chosen)
        {
            await WriteProgressAsync(chosen, "Progress autosaved to ");
        }
        else if (HasUnsavedWork)
        {
            Directory.CreateDirectory(AppPaths.ConfigDirectory);
            await WriteProgressAsync(AutosavePath, "Progress autosaved to ");
        }
        else
        {
            TryDeleteAutosave();
        }
    }

    /// <summary>Last autosave when the application closes (no dialogs can be shown any more, so failures are ignored).</summary>
    public void AutosaveOnExit()
    {
        _autosaveTimer?.Stop();
        try
        {
            if (ProgressPath is null && !HasUnsavedWork)
            {
                TryDeleteAutosave();
                return;
            }

            var state = CaptureProgress(out var clip);
            if (ProgressPath is null)
            {
                Directory.CreateDirectory(AppPaths.ConfigDirectory);
            }

            ProgressFile.Save(ProgressPath ?? AutosavePath, state, clip);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing to tell the user at this point; the previous autosave is still in place (writes are atomic).
        }
    }

    /// <summary>At start-up: offers to bring back the progress the last session left in the automatic file.</summary>
    public async Task OfferRestoreAsync()
    {
        if (!File.Exists(AutosavePath))
        {
            return;
        }

        var when = File.GetLastWriteTime(AutosavePath);
        bool? restore = await Dialogs.AskAsync("Restore progress",
            $"The last session left progress that was not saved to a file (autosaved {when:g}).\n\nRestore it?",
            "Restore", "Discard", allowCancel: false);
        if (restore == true)
        {
            await LoadProgressAsync(AutosavePath);
        }
        else
        {
            TryDeleteAutosave();
        }
    }

    private static void TryDeleteAutosave()
    {
        try
        {
            File.Delete(AutosavePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A stale autosave is only offered again next time; not worth bothering the user.
        }
    }
}
