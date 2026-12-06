using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Decoding;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.App.ViewModels;

/// <summary>One sound cut out of the long recording, with where it will be saved and whether it loops.</summary>
public sealed partial class AudioSegmentViewModel : ObservableObject
{
    private readonly AudioEditorViewModel _owner;

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _folder = string.Empty;

    [ObservableProperty]
    private bool _isLoop;

    [ObservableProperty]
    private int _loopStart;

    [ObservableProperty]
    private int _start;

    [ObservableProperty]
    private int _end;

    public AudioSegmentViewModel(AudioEditorViewModel owner, FrameRange range, string name)
    {
        _owner = owner;
        _name = name;
        _start = range.Start;
        _end = range.End;
    }

    public FrameRange Range => new(Start, End);

    /// <summary>Where the loop begins, in frames of the whole recording.</summary>
    public int LoopStartInSource => Start + LoopStart;

    public string TimeText => _owner.Clip is null ? string.Empty
        : $"{Seconds(Start)} – {Seconds(End)} s · {(End - Start) / (double)_owner.Clip.SampleRate:0.000} s";

    public string LoopText => IsLoop ? $"loop from {LoopStart / (double)(_owner.Clip?.SampleRate ?? 1):0.000} s" : "plays once";

    /// <summary>The path a soundscape would use for this sound (relative to <c>sound/</c>), or null when the name or folder is invalid.</summary>
    public string? SoundPath => _owner.SoundPathFor(this);

    public string? Problem => _owner.ProblemWith(this);

    public bool HasProblem => Problem is not null;

    private string Seconds(int frame) => (frame / (double)(_owner.Clip?.SampleRate ?? 1)).ToString("0.000", CultureInfo.InvariantCulture);

    partial void OnNameChanged(string value) => Changed();

    partial void OnFolderChanged(string value) => Changed();

    partial void OnIsLoopChanged(bool value) => Changed();

    partial void OnLoopStartChanged(int value) => Changed();

    partial void OnStartChanged(int value) => Changed();

    partial void OnEndChanged(int value) => Changed();

    private void Changed()
    {
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(LoopText));
        OnPropertyChanged(nameof(SoundPath));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
        _owner.NotifySegmentsChanged();
    }
}

/// <summary>
/// The audio editor next to the Asset Browser: open a long recording, mark the sounds in it, say which of them loop and
/// where each one goes inside the game's <c>sound/</c> folder, then save them as separate WAVE files.
/// </summary>
public sealed partial class AudioEditorViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _playTimer;
    private int _playOffset;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private string _info = "Drop a sound here, or open a file.";

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string _destinationFolder = string.Empty;

    [ObservableProperty]
    private string _baseName = "sound";

    [ObservableProperty]
    private bool _mono;

    [ObservableProperty]
    private double _thresholdDb = -45;

    [ObservableProperty]
    private double _minSilence = 0.3;

    [ObservableProperty]
    private double _minSound = 0.1;

    [ObservableProperty]
    private AudioSegmentViewModel? _selectedSegment;

    [ObservableProperty]
    private int _selectionStart = -1;

    [ObservableProperty]
    private int _selectionEnd = -1;

    [ObservableProperty]
    private int _cursor;

    [ObservableProperty]
    private int _playhead = -1;

    [ObservableProperty]
    private bool _isBusy;

    public AudioEditorViewModel(MainViewModel main)
    {
        _main = main;
        _playTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (_, _) => TickPlayhead());
    }

    public AudioClip? Clip { get; private set; }

    public WaveformPeaks? Peaks { get; private set; }

    public ObservableCollection<AudioSegmentViewModel> Segments { get; } = new();

    public ObservableCollection<string> FolderSuggestions { get; } = new();

    /// <summary>The viewing area changed: a sound was loaded, or segments, selection or playhead moved. The control redraws.</summary>
    public event Action? ViewChanged;

    /// <summary>A new sound was loaded: the control shows it in full.</summary>
    public event Action? ClipLoaded;

    public bool HasClip => Clip is not null;

    public bool HasNoClip => Clip is null;

    public bool HasSelection => SelectionEnd > SelectionStart && SelectionStart >= 0;

    public bool HasSegment => SelectedSegment is not null;

    public bool HasSegments => Segments.Count > 0;

    /// <summary>The game's <c>sound/</c> folder that receives the files, or null when no game is chosen.</summary>
    public string? SoundRoot => _main.Game.Active is { } game ? Path.Combine(game.ModDirectory, "sound") : null;

    public string DestinationText => SoundRoot is { } root
        ? Path.Combine(root, DestinationFolder.Replace('/', Path.DirectorySeparatorChar))
        : "Choose a game in the Assets tab: sounds are saved in its sound folder.";

    public string SelectionText => !HasSelection || Clip is null ? "No selection: drag on the waveform."
        : $"{Sec(SelectionStart)} – {Sec(SelectionEnd)} s · {(SelectionEnd - SelectionStart) / (double)Clip.SampleRate:0.000} s";

    private string Sec(int frame) => (frame / (double)(Clip?.SampleRate ?? 1)).ToString("0.000", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- loading

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        var files = await _main.Dialogs.OpenFilesAsync("Open a sound (WAV or MP3)", allowMultiple: false, startingFolder: _main.Settings.LastSoundFolder ?? SoundRoot);
        if (files.Count > 0)
        {
            await OpenFileAsync(files[0]);
        }
    }

    public async Task OpenFileAsync(string path)
    {
        _main.Settings.LastSoundFolder = Path.GetDirectoryName(path);
        await LoadAsync(() => File.ReadAllBytes(path), path, Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>Loads a sound of the active game (dragged from the Asset Browser), by its path relative to <c>sound/</c>.</summary>
    public async Task OpenGameSoundAsync(string soundPath)
    {
        await LoadAsync(() => _main.Game.ReadFile("sound/" + soundPath) ?? throw new FileNotFoundException(soundPath), soundPath, Path.GetFileNameWithoutExtension(soundPath));
    }

    private async Task LoadAsync(Func<byte[]> read, string name, string baseName)
    {
        IsBusy = true;
        Status = "Loading…";
        try
        {
            var clip = await Task.Run(() => AudioDecoder.Decode(read(), name));
            var peaks = await Task.Run(() => new WaveformPeaks(clip));
            SetClip(clip, peaks, Path.GetFileName(name), baseName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or FileNotFoundException)
        {
            Status = $"Could not open {Path.GetFileName(name)}: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Shows a decoded sound (used by the loaders and the tests).</summary>
    public void LoadClip(AudioClip clip, string fileName) => SetClip(clip, new WaveformPeaks(clip), fileName, Path.GetFileNameWithoutExtension(fileName));

    private void SetClip(AudioClip clip, WaveformPeaks peaks, string fileName, string baseName)
    {
        Stop();
        Clip = clip;
        Peaks = peaks;
        Segments.Clear();
        SelectedSegment = null;
        SelectionStart = SelectionEnd = -1;
        Cursor = 0;
        Playhead = -1;
        FileName = fileName;
        BaseName = SanitizeName(baseName);
        Info = $"{clip.Duration:0.000} s · {clip.SampleRate} Hz · {(clip.Channels == 1 ? "mono" : "stereo")} · {clip.Format}" + (clip.HasLoopPoint ? " · has a loop point" : string.Empty);
        Status = "Drag on the waveform to select a sound, then Add as sound. Or use Find sounds to split on silence.";
        if (SoundRoot is not null && DestinationFolder.Length == 0)
        {
            DestinationFolder = "custom";
        }

        OnPropertyChanged(nameof(HasClip));
        OnPropertyChanged(nameof(HasNoClip));
        OnPropertyChanged(nameof(HasSegments));
        RefreshFolders();
        ClipLoaded?.Invoke();
        ViewChanged?.Invoke();
    }

    /// <summary>The active game changed: the destination folder and its suggestions follow it.</summary>
    public void OnGameChanged()
    {
        OnPropertyChanged(nameof(SoundRoot));
        OnPropertyChanged(nameof(DestinationText));
        if (Clip is not null && DestinationFolder.Length == 0 && SoundRoot is not null)
        {
            DestinationFolder = "custom";
        }

        RefreshFolders();
    }

    // ---------------------------------------------------------------- selection

    public void SetSelection(int start, int end)
    {
        if (Clip is null)
        {
            return;
        }

        start = Math.Clamp(start, 0, Clip.FrameCount);
        end = Math.Clamp(end, 0, Clip.FrameCount);
        (SelectionStart, SelectionEnd) = start <= end ? (start, end) : (end, start);
        if (SelectionEnd - SelectionStart < 1)
        {
            SelectionStart = SelectionEnd = -1;
        }
    }

    public void ClearSelection() => SelectionStart = SelectionEnd = -1;

    partial void OnSelectionStartChanged(int value) => SelectionChanged();

    partial void OnSelectionEndChanged(int value) => SelectionChanged();

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        AddSelectionCommand.NotifyCanExecuteChanged();
        PlayCommand.NotifyCanExecuteChanged();
        ApplySelectionCommand.NotifyCanExecuteChanged();
        SetLoopStartCommand.NotifyCanExecuteChanged();
        ViewChanged?.Invoke();
    }

    partial void OnCursorChanged(int value) => ViewChanged?.Invoke();

    partial void OnPlayheadChanged(int value) => ViewChanged?.Invoke();

    partial void OnSelectedSegmentChanged(AudioSegmentViewModel? value)
    {
        OnPropertyChanged(nameof(HasSegment));
        RemoveSegmentCommand.NotifyCanExecuteChanged();
        ExportSelectedCommand.NotifyCanExecuteChanged();
        ApplySelectionCommand.NotifyCanExecuteChanged();
        SetLoopStartCommand.NotifyCanExecuteChanged();
        ViewChanged?.Invoke();
    }

    partial void OnDestinationFolderChanged(string value)
    {
        OnPropertyChanged(nameof(DestinationText));
        NotifySegmentsChanged();
    }

    partial void OnBaseNameChanged(string value) => NotifySegmentsChanged();

    internal void NotifySegmentsChanged()
    {
        OnPropertyChanged(nameof(HasSegments));
        ExportAllCommand.NotifyCanExecuteChanged();
        ViewChanged?.Invoke();
    }

    // ---------------------------------------------------------------- segments

    /// <summary>Adds the selection as a sound and asks whether it loops, like GoldWave does when a loop is marked.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task AddSelectionAsync()
    {
        if (Clip is null || !HasSelection)
        {
            return;
        }

        var segment = AddSegment(new FrameRange(SelectionStart, SelectionEnd));
        bool? loops = await _main.Dialogs.AskAsync("Is this a loop?",
            $"Is \"{segment.Name}\" a looping sound (ambience, a hum, a machine)?\n\n" +
            "The Source engine repeats a looping sound from its loop start to the end of the file, and a playlooping rule only repeats a file that has a loop point. " +
            "If you say yes, the loop starts at the beginning of this sound; you can move it afterwards.",
            "Yes, it loops", "No, plays once", allowCancel: false);
        segment.IsLoop = loops == true;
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

        var found = ClipEditing.FindSounds(Clip, ThresholdDb, MinSilence, MinSound);
        if (found.Count == 0)
        {
            Status = "No sound found with these settings: raise the threshold (closer to 0 dB) or shorten the silence.";
            return;
        }

        Segments.Clear();
        foreach (var range in found)
        {
            AddSegment(range);
        }

        SelectedSegment = Segments.FirstOrDefault();
        Status = $"Found {found.Count} sound(s). Rename them, mark the loops and choose the folder, then export.";
    }

    [RelayCommand(CanExecute = nameof(HasSegment))]
    private void RemoveSegment()
    {
        if (SelectedSegment is { } segment)
        {
            int index = Segments.IndexOf(segment);
            Segments.Remove(segment);
            SelectedSegment = Segments.Count == 0 ? null : Segments[Math.Min(index, Segments.Count - 1)];
            NotifySegmentsChanged();
        }
    }

    [RelayCommand]
    private void ClearSegments()
    {
        Segments.Clear();
        SelectedSegment = null;
        NotifySegmentsChanged();
    }

    /// <summary>Gives the selected sound the range that is currently selected on the waveform.</summary>
    [RelayCommand(CanExecute = nameof(CanApplySelection))]
    private void ApplySelection()
    {
        if (SelectedSegment is { } segment && HasSelection)
        {
            segment.Start = SelectionStart;
            segment.End = SelectionEnd;
            segment.LoopStart = Math.Clamp(segment.LoopStart, 0, Math.Max(0, segment.End - segment.Start - 1));
        }
    }

    private bool CanApplySelection() => SelectedSegment is not null && HasSelection;

    /// <summary>Starts the loop of the selected sound where the selection starts (or at the cursor).</summary>
    [RelayCommand(CanExecute = nameof(CanApplySelection))]
    private void SetLoopStart()
    {
        if (SelectedSegment is { } segment)
        {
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

    // ---------------------------------------------------------------- playback

    /// <summary>Plays the selection (or everything), looped when the selected sound is a loop with the same range.</summary>
    [RelayCommand]
    private void Play()
    {
        if (Clip is null)
        {
            return;
        }

        var range = HasSelection ? new FrameRange(SelectionStart, SelectionEnd) : new FrameRange(Cursor, Clip.FrameCount);
        int loop = -1;
        if (SelectedSegment is { IsLoop: true } seg && seg.Start == range.Start && seg.End == range.End)
        {
            loop = seg.LoopStart;
        }

        PlayRange(range, loop);
    }

    [RelayCommand]
    private void PlaySegment(AudioSegmentViewModel? segment)
    {
        if (segment is not null)
        {
            SelectedSegment = segment;
            PlayRange(segment.Range, segment.IsLoop ? segment.LoopStart : -1);
        }
    }

    private void PlayRange(FrameRange range, int loopStart)
    {
        if (Clip is null || range.IsEmpty)
        {
            return;
        }

        var slice = ClipEditing.Slice(Clip, range, loopStart, Mono);
        _playOffset = range.Start;
        if (_main.Audio.PlayClip(slice))
        {
            Playhead = range.Start;
            _playTimer.Start();
            Status = loopStart >= 0 ? "Playing the loop (press Stop to end)." : "Playing…";
        }
        else
        {
            Status = _main.Audio.Error ?? "No audio output.";
        }
    }

    [RelayCommand]
    public void Stop()
    {
        _main.Audio.StopFile();
        _playTimer.Stop();
        Playhead = -1;
    }

    private void TickPlayhead()
    {
        if (Clip is null || !_main.Audio.IsFilePlaying)
        {
            _playTimer.Stop();
            Playhead = -1;
            return;
        }

        Playhead = _playOffset + (int)(_main.Audio.FilePosition * Clip.SampleRate);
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

    // ---------------------------------------------------------------- export

    [RelayCommand(CanExecute = nameof(HasSegment))]
    private Task ExportSelectedAsync() => SelectedSegment is { } s ? ExportAsync(new[] { s }) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasSegments))]
    private Task ExportAllAsync() => ExportAsync(Segments.ToList());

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
                var slice = ClipEditing.Slice(Clip, segment.Range, segment.IsLoop ? segment.LoopStart : -1, Mono);
                byte[] bytes = WaveWriter.Write(slice.Samples, slice.Channels, slice.SampleRate, slice.LoopStart);
                string temp = path + ".tmp";
                await File.WriteAllBytesAsync(temp, bytes);
                File.Move(temp, path, overwrite: true);
                written.Add(segment.SoundPath!);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not save: {ex.Message}";
            return written;
        }

        Status = written.Count == 1 ? $"Saved sound/{written[0]}." : $"Saved {written.Count} sounds in {DestinationText}.";
        RefreshFolders();
        _main.Game.Reindex();
        return written;
    }

    private static string FullPath(string root, AudioSegmentViewModel segment) =>
        Path.Combine(root, segment.SoundPath!.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Copies the path of the selected sound as a soundscape writes it.</summary>
    [RelayCommand]
    private async Task CopyPathAsync()
    {
        if (SelectedSegment?.SoundPath is { } path)
        {
            await _main.Dialogs.SetClipboardAsync(path);
            Status = $"Copied {path}.";
        }
    }
}
