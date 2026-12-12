using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.App.ViewModels;

/// <summary>The sounds marked in the recording: adding, splitting, loops, where they are saved, and saving them.</summary>
public sealed partial class AudioEditorViewModel
{
    private const int MaxExportHistory = 30;

    /// <summary>What was saved in this session, newest first ("14:02  sound/custom/hum.wav").</summary>
    public ObservableCollection<string> ExportHistory { get; } = new();

    public bool HasExportHistory => ExportHistory.Count > 0;

    /// <summary>The format files are written in. The sample rate is always kept; only the channel count follows Mix to mono.</summary>
    public string ExportFormatText => Clip is null ? "WAV · PCM 16-bit"
        : $"WAV · PCM 16-bit · {Clip.SampleRate} Hz · {(Mono || Clip.Channels == 1 ? "mono" : "stereo")}"
          + (Clip.Format.Contains("16-bit", StringComparison.Ordinal) ? string.Empty : $" (the source is {Clip.Format})");

    internal void NotifySegmentsChanged()
    {
        OnPropertyChanged(nameof(HasSegments));
        ExportAllCommand.NotifyCanExecuteChanged();
        ViewChanged?.Invoke();
    }

    partial void OnDestinationFolderChanged(string value)
    {
        OnPropertyChanged(nameof(DestinationText));
        RefreshSegmentTexts();
    }

    partial void OnBaseNameChanged(string value) => NotifySegmentsChanged();

    private void RefreshSegmentTexts()
    {
        foreach (var s in Segments)
        {
            s.Changed();
        }

        NotifySegmentsChanged();
    }

    // ---------------------------------------------------------------- adding and removing

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private void AddAsSound() => AddSelectionAs(loop: false);

    /// <summary>Adds the selection as a loop that starts at its beginning, like marking a loop in GoldWave: the saved file gets
    /// the loop point the engine needs for playlooping.</summary>
    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private void AddAsLoop() => AddSelectionAs(loop: true);

    private void AddSelectionAs(bool loop)
    {
        if (Clip is null || !HasSelection)
        {
            return;
        }

        Checkpoint(loop ? "Add as loop" : "Add as sound");
        var segment = AddSegment(SelectionRange);
        segment.IsLoop = loop;
        segment.LoopStart = 0;
        Status = $"Added \"{segment.Name}\" ({segment.LoopText}).";
    }

    public AudioSegmentViewModel AddSegment(FrameRange range, string? name = null)
    {
        var segment = new AudioSegmentViewModel(this, range, name ?? NextName());
        Segments.Add(segment);
        SelectedSegment = segment;
        NotifySegmentsChanged();
        return segment;
    }

    private string NextName()
    {
        int n = Segments.Count + 1;
        string name;
        do
        {
            name = $"{BaseName}_{n++:00}";
        }
        while (Segments.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)));
        return name;
    }

    [RelayCommand]
    private void FindSounds()
    {
        if (Clip is null)
        {
            return;
        }

        var found = ClipEditing.FindSounds(Clip, ThresholdDb, MinSilence, MinSound, splitTouching: SplitTouching);
        if (found.Count == 0)
        {
            Status = "No sound found with these settings: raise the threshold (closer to 0 dB) or shorten the silence.";
            return;
        }

        Checkpoint("Find sounds");
        Segments.Clear();
        foreach (var range in found)
        {
            AddSegment(range);
        }

        SelectedSegment = Segments.FirstOrDefault();
        Status = $"Found {found.Count} sound(s). Rename them, mark the loops and choose the folder, then save.";
    }

    /// <summary>Sets the silence threshold from the recording's own noise floor and loud parts.</summary>
    [RelayCommand]
    private void AutoThreshold()
    {
        if (Clip is null)
        {
            return;
        }

        ThresholdDb = ClipEditing.AutoThresholdDb(Clip);
        Status = $"Silence threshold set to {ThresholdDb:0} dB from the recording's noise floor.";
    }

    [RelayCommand]
    private void DeleteSegment(AudioSegmentViewModel? segment)
    {
        segment ??= SelectedSegment;
        if (segment is null || !Segments.Contains(segment))
        {
            return;
        }

        Checkpoint("Delete sound");
        int index = Segments.IndexOf(segment);
        Segments.Remove(segment);
        if (ReferenceEquals(SelectedSegment, segment))
        {
            SelectedSegment = Segments.Count == 0 ? null : Segments[Math.Min(index, Segments.Count - 1)];
        }

        NotifySegmentsChanged();
        Status = $"Removed \"{segment.Name}\" from the list (the recording is unchanged).";
    }

    [RelayCommand]
    private void ClearSegments()
    {
        if (Segments.Count > 0)
        {
            Checkpoint("Clear sounds");
            Segments.Clear();
            SelectedSegment = null;
            NotifySegmentsChanged();
        }
    }

    private bool CanApplySelection() => SelectedSegment is not null && HasSelection && !IsBusy;

    /// <summary>Gives the chosen sound the range that is selected on the waveform.</summary>
    [RelayCommand(CanExecute = nameof(CanApplySelection))]
    private void ApplySelection()
    {
        if (SelectedSegment is { } segment && HasSelection)
        {
            Checkpoint("Change sound range");
            int loopAt = segment.LoopStartInSource;
            segment.Start = SelectionStart;
            segment.End = SelectionEnd;
            segment.LoopStart = Math.Clamp(loopAt - segment.Start, 0, Math.Max(0, segment.End - segment.Start - 1));
        }
    }

    private bool CanSetLoopStart() => SelectedSegment is not null && Clip is not null && !IsBusy;

    /// <summary>Starts the chosen sound's loop where the selection starts (or at the cursor); it loops to the sound's end, as the engine does.</summary>
    [RelayCommand(CanExecute = nameof(CanSetLoopStart))]
    private void SetLoopStart()
    {
        if (SelectedSegment is { } segment)
        {
            Checkpoint("Set loop start");
            int at = HasSelection ? SelectionStart : Cursor;
            segment.LoopStart = Math.Clamp(at - segment.Start, 0, Math.Max(0, segment.End - segment.Start - 1));
            segment.IsLoop = true;
            Status = $"\"{segment.Name}\" loops from {segment.LoopStart / (double)Clip!.SampleRate:0.000} s to its end.";
        }
    }

    public void SelectSegment(AudioSegmentViewModel segment)
    {
        SelectedSegment = segment;
        SetSelection(segment.Start, segment.End);
    }

    /// <summary>Edit again: selects the sound's range on the waveform and zooms to it.</summary>
    [RelayCommand(CanExecute = nameof(HasSegment))]
    private void RevealSegment(AudioSegmentViewModel? segment)
    {
        segment ??= SelectedSegment;
        if (segment is not null)
        {
            SelectSegment(segment);
            RevealSelectionRequested?.Invoke();
        }
    }

    /// <summary>The audio of a sound as it is saved: its range, its loop point and, when <paramref name="processed"/>, its crossfade.</summary>
    internal AudioClip RenderSegment(AudioSegmentViewModel segment, bool processed = true)
    {
        var slice = ClipEditing.Slice(Clip!, segment.Range, segment.IsLoop ? segment.LoopStart : -1, Mono);
        return processed && segment.IsLoop && segment.CrossfadeMs > 0
            ? ClipEditing.CrossfadeLoop(slice, segment.LoopStart, (int)((long)segment.CrossfadeMs * slice.SampleRate / 1000))
            : slice;
    }

    // ---------------------------------------------------------------- destination

    [RelayCommand]
    private async Task CreateFolderAsync()
    {
        if (SoundRoot is not { } root)
        {
            Status = "Choose a game first.";
            return;
        }

        string? answer = await _main.Dialogs.PromptAsync("New folder", $"Folder inside sound/ (use / for sub-folders):", DestinationFolder);
        if (answer is null)
        {
            return;
        }

        string? folder = NormalizeFolder(answer);
        if (folder is null)
        {
            Status = "That folder name is not valid: use letters, digits, _ - and / only, without \"..\".";
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar)));
            DestinationFolder = folder;
            RefreshFolders();
            Status = $"Folder sound/{folder} is ready.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not create the folder: {ex.Message}";
        }
    }

    /// <summary>Existing folders under the game's <c>sound/</c> (a few levels deep) for the folder box.</summary>
    public void RefreshFolders()
    {
        FolderSuggestions.Clear();
        if (SoundRoot is not { } root || !Directory.Exists(root))
        {
            return;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        foreach (string dir in Directory.EnumerateDirectories(root, "*", options).Take(800).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            FolderSuggestions.Add(Path.GetRelativePath(root, dir).Replace('\\', '/'));
        }
    }

    /// <summary>A folder relative to <c>sound/</c> with forward slashes, or null if it could escape or has odd characters.</summary>
    public static string? NormalizeFolder(string? folder)
    {
        string text = (folder ?? string.Empty).Replace('\\', '/').Trim().Trim('/');
        if (text.Length == 0)
        {
            return string.Empty;
        }

        foreach (string part in text.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '-' or ' ' or '.')) || part.EndsWith('.') || part.EndsWith(' '))
            {
                return null;
            }
        }

        return text;
    }

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or ' ' or '.') && !name.EndsWith('.') && !name.EndsWith(' ');

    private static string SanitizeName(string name)
    {
        var chars = name.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray();
        string text = new string(chars).Trim('_');
        return text.Length == 0 ? "sound" : text.ToLowerInvariant();
    }

    internal string? SoundPathFor(AudioSegmentViewModel segment)
    {
        string? folder = NormalizeFolder(segment.Folder.Length > 0 ? segment.Folder : DestinationFolder);
        if (folder is null || !IsValidName(segment.Name))
        {
            return null;
        }

        string name = segment.Name.Trim();
        return (folder.Length == 0 ? string.Empty : folder + "/") + name + ".wav";
    }

    internal string? ProblemWith(AudioSegmentViewModel segment)
    {
        if (!IsValidName(segment.Name))
        {
            return "The name may only have letters, digits, _ - . and spaces.";
        }

        if (NormalizeFolder(segment.Folder.Length > 0 ? segment.Folder : DestinationFolder) is null)
        {
            return "The folder is not valid.";
        }

        if (segment.End - segment.Start < 1)
        {
            return "The sound is empty.";
        }

        if (Segments.Any(o => !ReferenceEquals(o, segment) && string.Equals(o.SoundPath, segment.SoundPath, StringComparison.OrdinalIgnoreCase)))
        {
            return "Another sound is saved to the same file.";
        }

        return null;
    }

    internal string? NoteFor(AudioSegmentViewModel segment) =>
        SoundRoot is { } root && segment.SoundPath is not null && File.Exists(FullPath(root, segment))
            ? "This file already exists in the game: saving replaces it." : null;

    // ---------------------------------------------------------------- export

    [RelayCommand(CanExecute = nameof(HasSegment))]
    private Task ExportSelectedAsync() => SelectedSegment is { } s ? ExportAsync(new[] { s }) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasSegments))]
    private Task ExportAllAsync() => ExportAsync(Segments.ToList());

    /// <summary>Saves the chosen sound, then adds it to the selected soundscape: a playlooping rule for a loop, a playrandom rule otherwise.</summary>
    [RelayCommand(CanExecute = nameof(HasSegment))]
    private async Task SaveToSoundscapeAsync()
    {
        if (SelectedSegment is not { } segment)
        {
            return;
        }

        var written = await ExportAsync(new[] { segment });
        if (written.Count == 0)
        {
            return;
        }

        string? soundscape = _main.AddSoundToSoundscape(written[0], segment.IsLoop);
        Status = soundscape is null
            ? $"Saved sound/{written[0]}, but no soundscape is selected: pick one in the Soundscapes tab, then try again."
            : $"Saved sound/{written[0]} and added it to \"{soundscape}\" as a {(segment.IsLoop ? "playlooping" : "playrandom")} rule.";
    }

    /// <summary>Writes the sounds as 16-bit WAVE files under the game's <c>sound/</c> folder; returns the sound paths written.</summary>
    public async Task<IReadOnlyList<string>> ExportAsync(IReadOnlyList<AudioSegmentViewModel> segments)
    {
        var written = new List<string>();
        if (Clip is null || segments.Count == 0)
        {
            return written;
        }

        if (SoundRoot is not { } root)
        {
            Status = "Choose a game in the Assets tab first: the sounds are saved in its sound folder.";
            return written;
        }

        var problem = segments.FirstOrDefault(s => s.HasProblem);
        if (problem is not null)
        {
            Status = $"\"{problem.Name}\": {problem.Problem}";
            SelectedSegment = problem;
            return written;
        }

        var existing = segments.Where(s => File.Exists(FullPath(root, s))).ToList();
        if (existing.Count > 0)
        {
            bool? replace = await _main.Dialogs.AskAsync("Replace files?",
                existing.Count == 1 ? $"sound/{existing[0].SoundPath} already exists. Replace it?"
                                    : $"{existing.Count} of these files already exist in the game's sound folder (for example sound/{existing[0].SoundPath}). Replace them?",
                "Replace", "Cancel", allowCancel: false);
            if (replace != true)
            {
                Status = "Nothing was saved.";
                return written;
            }
        }

        try
        {
            foreach (var segment in segments)
            {
                string path = FullPath(root, segment);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var audio = RenderSegment(segment);
                byte[] bytes = await Task.Run(() => WaveWriter.Write(audio.Samples, audio.Channels, audio.SampleRate, audio.LoopStart));
                string temp = path + ".tmp";
                await File.WriteAllBytesAsync(temp, bytes);
                File.Move(temp, path, overwrite: true);
                written.Add(segment.SoundPath!);
                ExportHistory.Insert(0, $"{DateTime.Now:HH:mm}  sound/{segment.SoundPath}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not save: {ex.Message}";
            return written;
        }
        finally
        {
            while (ExportHistory.Count > MaxExportHistory)
            {
                ExportHistory.RemoveAt(ExportHistory.Count - 1);
            }

            OnPropertyChanged(nameof(HasExportHistory));
            RefreshSegmentTexts();
        }

        Status = written.Count == 1 ? $"Saved sound/{written[0]}." : $"Saved {written.Count} sounds in {DestinationText}.";
        RefreshFolders();
        _main.Game.Reindex();
        return written;
    }

    private static string FullPath(string root, AudioSegmentViewModel segment) =>
        Path.Combine(root, segment.SoundPath!.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Copies the path of the chosen sound as a soundscape writes it.</summary>
    [RelayCommand(CanExecute = nameof(HasSegment))]
    private async Task CopyPathAsync()
    {
        if (SelectedSegment?.SoundPath is { } path)
        {
            await _main.Dialogs.SetClipboardAsync(path);
            Status = $"Copied {path}.";
        }
    }
}
