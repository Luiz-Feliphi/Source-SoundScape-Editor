using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Decoding;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.App.ViewModels;

/// <summary>
/// The audio editor next to the Asset Browser: open a recording, edit it (cut, paste, trim, effects, with undo), mark the
/// sounds in it, say which of them loop and where each one goes inside the game's <c>sound/</c> folder, then save them as
/// separate WAVE files. Editing lives in <c>AudioEditorViewModel.Editing.cs</c>, the sounds and their export in
/// <c>AudioEditorViewModel.Sounds.cs</c>.
/// </summary>
public sealed partial class AudioEditorViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _playTimer;
    private int _playOffset;

    /// <summary>Samples at full scale in the whole sound, counted when it loads and after each edit.</summary>
    private int _clipped;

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

    /// <summary>Find sounds also splits sounds that touch, at a dip at least 10 dB under both sides.</summary>
    [ObservableProperty]
    private bool _splitTouching = true;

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

    /// <summary>Repeats what Play plays until Stop (preview only: unrelated to a sound's export loop point).</summary>
    [ObservableProperty]
    private bool _loopPlayback;

    /// <summary>Plays at half speed (an octave lower, like a slowed tape) to hear clicks and seams.</summary>
    [ObservableProperty]
    private bool _halfSpeed;

    /// <summary>Peak level of the last ~50 ms played, 0–1 linear, for the level meter. 0 when nothing plays.</summary>
    [ObservableProperty]
    private float _level;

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

    /// <summary>An edit or undo replaced the sound (its length may have changed): the control keeps its zoom.</summary>
    public event Action? ClipEdited;

    /// <summary>The view should zoom to the selection (a sound was picked for editing again).</summary>
    public event Action? RevealSelectionRequested;

    public bool HasClip => Clip is not null;

    public bool HasNoClip => Clip is null;

    public bool HasSelection => SelectionEnd > SelectionStart && SelectionStart >= 0;

    public bool HasSegment => SelectedSegment is not null;

    public bool HasSegments => Segments.Count > 0;

    public bool IsStereo => Clip?.Channels == 2;

    public bool IsMono => Clip?.Channels == 1;

    /// <summary>The game's <c>sound/</c> folder that receives the files, or null when no game is chosen.</summary>
    public string? SoundRoot => _main.Game.Active is { } game ? Path.Combine(game.ModDirectory, "sound") : null;

    public string DestinationText => SoundRoot is { } root
        ? Path.Combine(root, DestinationFolder.Replace('/', Path.DirectorySeparatorChar))
        : "Choose a game in the Assets tab: sounds are saved in its sound folder.";

    public string SelectionText => !HasSelection || Clip is null ? "No selection: drag on the waveform."
        : $"{Sec(SelectionStart)} – {Sec(SelectionEnd)} s · {(SelectionEnd - SelectionStart) / (double)Clip.SampleRate:0.000} s";

    public string TotalText => Clip is null ? string.Empty : $"Total {Sec(Clip.FrameCount)} s";

    /// <summary>Peak of the selection (or of the whole sound), and whether the sound clips anywhere.</summary>
    public string PeakText
    {
        get
        {
            if (Clip is null || Peaks is null)
            {
                return string.Empty;
            }

            int start = HasSelection ? SelectionStart : 0;
            int end = HasSelection ? SelectionEnd : Clip.FrameCount;
            float peak = 0;
            for (int c = 0; c < Clip.Channels; c++)
            {
                var (min, max) = Peaks.Range(c, start, end);
                peak = Math.Max(peak, Math.Max(-min, max));
            }

            string level = peak <= 1e-6f ? "Peak −∞ dB" : $"Peak {20 * Math.Log10(peak):0.0} dB";
            return _clipped > 0 ? $"{level} · {_clipped} clipped samples in the sound" : level;
        }
    }

    public bool HasClipping => _clipped > 0;

    private string Sec(int frame) => (frame / (double)(Clip?.SampleRate ?? 1)).ToString("0.000", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- selection toolbar (editable start/end/length)

    /// <summary>Selection start in seconds, editable like Audacity's Selection Toolbar. Setting it moves the start.</summary>
    public string SelectionStartText
    {
        get => Clip is null ? "0.000" : Sec(Math.Max(0, HasSelection ? SelectionStart : Cursor));
        set
        {
            if (Clip is not null && TryParseSeconds(value, out int frame))
            {
                SetSelection(frame, HasSelection ? SelectionEnd : frame);
                if (!HasSelection)
                {
                    Cursor = Math.Clamp(frame, 0, Clip.FrameCount);
                }
            }
        }
    }

    /// <summary>Selection end in seconds. Setting it moves the end (from the cursor when nothing is selected).</summary>
    public string SelectionEndText
    {
        get => Clip is null ? "0.000" : Sec(Math.Max(0, HasSelection ? SelectionEnd : Cursor));
        set
        {
            if (Clip is not null && TryParseSeconds(value, out int frame))
            {
                SetSelection(HasSelection ? SelectionStart : Cursor, frame);
            }
        }
    }

    /// <summary>Selection length in seconds. Setting it keeps the start (or the cursor) and moves the end.</summary>
    public string SelectionLengthText
    {
        get => Clip is null || !HasSelection ? "0.000" : ((SelectionEnd - SelectionStart) / (double)Clip.SampleRate).ToString("0.000", CultureInfo.InvariantCulture);
        set
        {
            if (Clip is not null && TryParseSeconds(value, out int frames) && frames > 0)
            {
                int start = HasSelection ? SelectionStart : Cursor;
                SetSelection(start, start + frames);
            }
        }
    }

    private bool TryParseSeconds(string text, out int frame)
    {
        frame = 0;
        if (Clip is null || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || seconds < 0)
        {
            return false;
        }

        frame = (int)Math.Round(seconds * Clip.SampleRate);
        return true;
    }

    [RelayCommand]
    private void SkipToStart()
    {
        if (Clip is not null)
        {
            ClearSelection();
            Cursor = 0;
        }
    }

    [RelayCommand]
    private void SkipToEnd()
    {
        if (Clip is not null)
        {
            ClearSelection();
            Cursor = Clip.FrameCount;
        }
    }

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

    /// <returns>True when the sound is now in the editor.</returns>
    public async Task<bool> OpenFileAsync(string path)
    {
        _main.Settings.LastSoundFolder = Path.GetDirectoryName(path);
        return await LoadAsync(() => File.ReadAllBytes(path), path, Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>Loads a sound of the active game (dragged from the Asset Browser), by its path relative to <c>sound/</c>.</summary>
    public async Task<bool> OpenGameSoundAsync(string soundPath)
    {
        return await LoadAsync(() => _main.Game.ReadFile("sound/" + soundPath) ?? throw new FileNotFoundException(soundPath), soundPath, Path.GetFileNameWithoutExtension(soundPath));
    }

    private async Task<bool> LoadAsync(Func<byte[]> read, string name, string baseName)
    {
        // Loading replaces the clip and clears its undo history: edits would be lost without a word.
        if (Clip is not null && _undo.Count > 0 && await _main.Dialogs.AskAsync("Replace the sound",
                $"{FileName} has edits in the Audio editor. Opening {Path.GetFileName(name)} discards them and their undo history (files on disk are not touched).",
                "Replace", "Keep editing", allowCancel: false) != true)
        {
            return false;
        }

        IsBusy = true;
        Status = "Loading…";
        try
        {
            var (clip, peaks, clipped) = await Task.Run(() =>
            {
                var c = AudioDecoder.Decode(read(), name);
                return (c, new WaveformPeaks(c), ClipEditing.CountClipped(c));
            });
            SetClip(clip, peaks, clipped, Path.GetFileName(name), baseName);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or FileNotFoundException)
        {
            Status = $"Could not open {Path.GetFileName(name)}: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Shows a decoded sound (used by the loaders and the tests).</summary>
    public void LoadClip(AudioClip clip, string fileName) =>
        SetClip(clip, new WaveformPeaks(clip), ClipEditing.CountClipped(clip), fileName, Path.GetFileNameWithoutExtension(fileName));

    private void SetClip(AudioClip clip, WaveformPeaks peaks, int clipped, string fileName, string baseName)
    {
        Stop();
        Clip = clip;
        Peaks = peaks;
        _clipped = clipped;
        Segments.Clear();
        Envelope.Clear();
        EnvelopeChanged();
        SelectedSegment = null;
        SelectionStart = SelectionEnd = -1;
        Cursor = 0;
        Playhead = -1;
        ClearHistory();
        FileName = fileName;
        BaseName = SanitizeName(baseName);
        _sourceHadLoopPoint = clip.HasLoopPoint;
        Status = "Drag on the waveform to select, then Add as sound or Add as loop. Or use Find sounds to split on silence.";
        if (SoundRoot is not null && DestinationFolder.Length == 0)
        {
            DestinationFolder = "custom";
        }

        OnPropertyChanged(nameof(HasClip));
        OnPropertyChanged(nameof(HasNoClip));
        OnPropertyChanged(nameof(HasSegments));
        RefreshFolders();
        ClipChanged();
        ClipLoaded?.Invoke();
    }

    private bool _sourceHadLoopPoint;

    /// <summary>Everything that shows the sound's length, format or level follows a new or edited sound.</summary>
    private void ClipChanged()
    {
        if (Clip is { } clip)
        {
            Info = $"{clip.Duration:0.000} s · {clip.SampleRate} Hz · {(clip.Channels == 1 ? "mono" : "stereo")} · {clip.Format}"
                + (_sourceHadLoopPoint ? " · has a loop point" : string.Empty);
        }

        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(PeakText));
        OnPropertyChanged(nameof(HasClipping));
        OnPropertyChanged(nameof(IsStereo));
        OnPropertyChanged(nameof(IsMono));
        OnPropertyChanged(nameof(ExportFormatText));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(SelectionStartText));
        OnPropertyChanged(nameof(SelectionEndText));
        OnPropertyChanged(nameof(SelectionLengthText));
        OnPropertyChanged(nameof(EffectTargetText));
        foreach (var s in Segments)
        {
            s.Changed();
        }

        NotifyEditCommands();
        ClipEdited?.Invoke();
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
        OnPropertyChanged(nameof(SelectionStartText));
        OnPropertyChanged(nameof(SelectionEndText));
        OnPropertyChanged(nameof(SelectionLengthText));
        OnPropertyChanged(nameof(PeakText));
        OnPropertyChanged(nameof(EffectTargetText));
        NotifyEditCommands();
        ViewChanged?.Invoke();
    }

    partial void OnCursorChanged(int value)
    {
        if (!HasSelection)
        {
            OnPropertyChanged(nameof(SelectionStartText));
            OnPropertyChanged(nameof(SelectionEndText));
        }

        ViewChanged?.Invoke();
    }

    partial void OnPlayheadChanged(int value) => ViewChanged?.Invoke();

    partial void OnSelectedSegmentChanged(AudioSegmentViewModel? value)
    {
        OnPropertyChanged(nameof(HasSegment));
        NotifyEditCommands();
        ViewChanged?.Invoke();
    }

    partial void OnMonoChanged(bool value) => OnPropertyChanged(nameof(ExportFormatText));

    // ---------------------------------------------------------------- playback

    /// <summary>Plays the selection (or from the cursor), looped when Loop play is on or the selected sound is a loop with the same range.</summary>
    [RelayCommand]
    private void Play()
    {
        if (Clip is null)
        {
            return;
        }

        var range = HasSelection ? new FrameRange(SelectionStart, SelectionEnd) : new FrameRange(Cursor, Clip.FrameCount);
        if (range.IsEmpty)
        {
            range = new FrameRange(0, Clip.FrameCount);
        }

        int loop = -1;
        if (LoopPlayback)
        {
            loop = 0;
        }
        else if (SelectedSegment is { IsLoop: true } seg && seg.Start == range.Start && seg.End == range.End)
        {
            loop = seg.LoopStart;
        }

        StartPlayback(WithEnvelope(ClipEditing.Slice(Clip, range, loop, Mono), range.Start), range.Start, loop >= 0 ? "Playing in a loop (Stop ends it)." : "Playing…");
    }

    /// <summary>Space: stops when something plays, otherwise plays.</summary>
    [RelayCommand]
    private void PlayStop()
    {
        if (_main.Audio.IsFilePlaying)
        {
            Stop();
        }
        else
        {
            Play();
        }
    }

    /// <summary>Plays a sound as it will be saved (with its loop and crossfade).</summary>
    [RelayCommand]
    private void PlaySegment(AudioSegmentViewModel? segment)
    {
        if (segment is not null && Clip is not null)
        {
            SelectedSegment = segment;
            StartPlayback(RenderSegment(segment), segment.Start, segment.IsLoop ? "Playing the loop as it will be saved (Stop ends it)." : "Playing…");
        }
    }

    /// <summary>Plays the chosen sound's untouched audio (loop point, no crossfade), to compare with the processed one.</summary>
    [RelayCommand(CanExecute = nameof(HasSegment))]
    private void PlaySegmentOriginal()
    {
        if (SelectedSegment is { } segment && Clip is not null)
        {
            StartPlayback(RenderSegment(segment, processed: false), segment.Start, "Playing the original (no crossfade).");
        }
    }

    private void StartPlayback(AudioClip piece, int offset, string status)
    {
        if (piece.FrameCount == 0)
        {
            return;
        }

        _playOffset = offset;
        if (_main.Audio.PlayClip(piece, HalfSpeed ? 50 : 100))
        {
            Playhead = offset;
            _playTimer.Start();
            Status = HalfSpeed ? status + " (half speed)" : status;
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
        Level = 0;
    }

    private void TickPlayhead()
    {
        if (Clip is null || !_main.Audio.IsFilePlaying)
        {
            _playTimer.Stop();
            Playhead = -1;
            Level = 0;
            return;
        }

        // shortcut: a looped piece wraps, but the playhead keeps counting past its end; clamping keeps it on the sound.
        Playhead = Math.Min(Clip.FrameCount, _playOffset + (int)(_main.Audio.FilePosition * Clip.SampleRate));
        Level = PeakAround(Playhead);
    }

    /// <summary>Peak of the clip's own samples near <paramref name="frame"/>, for the level meter: reading the engine's actual
    /// output would need a metering tap in the mixer, so this reads the source instead (close enough for a preview meter).</summary>
    private float PeakAround(int frame)
    {
        if (Clip is null)
        {
            return 0;
        }

        int window = Math.Max(1, Clip.SampleRate / 20); // ~50 ms
        int start = Math.Clamp(frame, 0, Clip.FrameCount);
        int end = Math.Clamp(start + window, 0, Clip.FrameCount);
        float peak = 0;
        for (int f = start; f < end; f++)
        {
            for (int c = 0; c < Clip.Channels; c++)
            {
                peak = Math.Max(peak, Math.Abs(Clip.Samples[(f * Clip.Channels) + c]));
            }
        }

        return peak;
    }
}
