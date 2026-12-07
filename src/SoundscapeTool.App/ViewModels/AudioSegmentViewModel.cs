using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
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

    /// <summary>Length of the crossfade that smooths the loop seam on export and in the preview (0 = none). The recording itself is never changed.</summary>
    [ObservableProperty]
    private int _crossfadeMs;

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

    /// <summary>Loop start in seconds from the start of this sound, editable; the loop always ends at the end of the sound.</summary>
    public string LoopStartText
    {
        get => (LoopStart / (double)(_owner.Clip?.SampleRate ?? 1)).ToString("0.000", CultureInfo.InvariantCulture);
        set
        {
            if (_owner.Clip is { } clip && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds >= 0)
            {
                LoopStart = Math.Clamp((int)Math.Round(seconds * clip.SampleRate), 0, Math.Max(0, End - Start - 1));
            }
        }
    }

    /// <summary>Loop marker position for the mini-waveform, relative to <see cref="Start"/>; -1 when this sound does not loop.</summary>
    public int LoopMarkerFrame => IsLoop ? LoopStart : -1;

    /// <summary>The path a soundscape would use for this sound (relative to <c>sound/</c>), or null when the name or folder is invalid.</summary>
    public string? SoundPath => _owner.SoundPathFor(this);

    public string? Problem => _owner.ProblemWith(this);

    public bool HasProblem => Problem is not null;

    /// <summary>A warning that does not block saving (an existing file would be replaced).</summary>
    public string? Note => _owner.NoteFor(this);

    public bool HasNote => Note is not null;

    private string Seconds(int frame) => (frame / (double)(_owner.Clip?.SampleRate ?? 1)).ToString("0.000", CultureInfo.InvariantCulture);

    partial void OnNameChanged(string value) => Changed();

    partial void OnFolderChanged(string value) => Changed();

    partial void OnIsLoopChanged(bool value) => Changed();

    partial void OnLoopStartChanged(int value) => Changed();

    partial void OnStartChanged(int value) => Changed();

    partial void OnEndChanged(int value) => Changed();

    internal void Changed()
    {
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(LoopText));
        OnPropertyChanged(nameof(LoopStartText));
        OnPropertyChanged(nameof(LoopMarkerFrame));
        OnPropertyChanged(nameof(SoundPath));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
        _owner.NotifySegmentsChanged();
    }
}
