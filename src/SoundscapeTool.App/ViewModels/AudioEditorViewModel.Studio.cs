using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Editing;
using SoundscapeTool.Audio.Effects;

namespace SoundscapeTool.App.ViewModels;

/// <summary>One point of the volume envelope: where (frame of the sound) and how loud (1 = unchanged, 0 = silent, up to 2).</summary>
public sealed record EnvelopePoint(int Frame, double Gain);

/// <summary>
/// The Audio editor's newer tools: time and pitch (speed, tempo and pitch are separate operations), duplicate/repeat, joining
/// sounds, the volume envelope (drawn on the waveform, heard on Play, baked by Apply envelope) and the hooks the Effects Studio uses.
/// </summary>
public sealed partial class AudioEditorViewModel
{
    public const double MaxEnvelopeGain = 2;

    /// <summary>The waveform tool: false = selection, true = envelope (click adds a point, drag moves it, Ctrl+click removes it).</summary>
    [ObservableProperty]
    private bool _envelopeTool;

    private EffectsStudioViewModel? _studio;

    /// <summary>The Effects Studio working on this editor (created on first use).</summary>
    public EffectsStudioViewModel Studio => _studio ??= new EffectsStudioViewModel(this);

    public ObservableCollection<EnvelopePoint> Envelope { get; } = new();

    public bool HasEnvelope => Envelope.Count > 0;

    partial void OnEnvelopeToolChanged(bool value)
    {
        Status = value
            ? "Envelope tool: click the waveform to add a point, drag a point to move it, Ctrl+click removes it. Play hears it; Apply envelope makes it permanent."
            : "Selection tool: drag on the waveform to select.";
        ViewChanged?.Invoke();
    }

    /// <summary>Selects the selection tool or the envelope tool ("envelope") from the toolbar.</summary>
    [RelayCommand]
    private void SetTool(string? tool) => EnvelopeTool = tool == "envelope";

    // ---------------------------------------------------------------- envelope

    /// <summary>Adds a point (replacing <paramref name="replaceIndex"/> when moving one) and returns its new index.</summary>
    public int SetEnvelopePoint(int frame, double gain, int replaceIndex = -1)
    {
        if (Clip is null)
        {
            return -1;
        }

        var point = new EnvelopePoint(Math.Clamp(frame, 0, Clip.FrameCount), Math.Clamp(gain, 0, MaxEnvelopeGain));
        if (replaceIndex >= 0 && replaceIndex < Envelope.Count)
        {
            Envelope.RemoveAt(replaceIndex);
        }

        int index = 0;
        while (index < Envelope.Count && Envelope[index].Frame < point.Frame)
        {
            index++;
        }

        Envelope.Insert(index, point);
        EnvelopeChanged();
        return index;
    }

    public void RemoveEnvelopePoint(int index)
    {
        if (index >= 0 && index < Envelope.Count)
        {
            Envelope.RemoveAt(index);
            EnvelopeChanged();
        }
    }

    /// <summary>The envelope's gain at a frame (1 when there is no envelope).</summary>
    public double EnvelopeGainAt(int frame)
    {
        if (Envelope.Count == 0)
        {
            return 1;
        }

        if (frame <= Envelope[0].Frame)
        {
            return Envelope[0].Gain;
        }

        for (int i = 0; i + 1 < Envelope.Count; i++)
        {
            var (a, b) = (Envelope[i], Envelope[i + 1]);
            if (frame <= b.Frame)
            {
                return a.Gain + ((b.Gain - a.Gain) * (frame - a.Frame) / Math.Max(1, b.Frame - a.Frame));
            }
        }

        return Envelope[^1].Gain;
    }

    private void EnvelopeChanged()
    {
        OnPropertyChanged(nameof(HasEnvelope));
        ApplyEnvelopeCommand.NotifyCanExecuteChanged();
        ClearEnvelopeCommand.NotifyCanExecuteChanged();
        ViewChanged?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(HasEnvelope))]
    private async Task ApplyEnvelopeAsync()
    {
        var points = Envelope.Select(p => (p.Frame, p.Gain)).ToList();
        if (points.Count > 0 && await ApplyEditAsync("Volume envelope", c =>
            {
                var copy = ClipEditing.Clone(c);
                ClipEditing.ApplyEnvelope(copy, points);
                return copy;
            }, Identity, () => Envelope.Clear()))
        {
            EnvelopeChanged();
            Status = "The volume envelope was applied to the sound.";
        }
    }

    [RelayCommand(CanExecute = nameof(HasEnvelope))]
    private void ClearEnvelope()
    {
        Envelope.Clear();
        EnvelopeChanged();
        Status = "Envelope cleared.";
    }

    /// <summary>The played piece heard through the envelope (a copy; the sound itself is unchanged).</summary>
    private AudioClip WithEnvelope(AudioClip piece, int offset)
    {
        if (Envelope.Count == 0)
        {
            return piece;
        }

        var copy = ClipEditing.Clone(piece);
        ClipEditing.ApplyEnvelope(copy, Envelope.Select(p => (p.Frame - offset, p.Gain)).ToList());
        return copy;
    }

    // ---------------------------------------------------------------- time and pitch (length-changing edits)

    /// <summary>The selection, or the whole sound.</summary>
    private FrameRange WorkRange() => HasSelection ? SelectionRange : new FrameRange(0, Clip?.FrameCount ?? 0);

    /// <summary>Replaces <paramref name="range"/> by <paramref name="render"/>'s output (any length); positions inside it scale.</summary>
    private async Task<bool> ReplaceRangeAsync(string label, FrameRange range, Func<float[], int, int, float[]> render)
    {
        if (Clip is null || range.IsEmpty)
        {
            return false;
        }

        int newLength = range.Length;
        bool hadSelection = HasSelection;
        return await ApplyEditAsync(label, c =>
            {
                var piece = ClipEditing.Slice(c, range);
                var output = render(piece.Samples, c.Channels, c.SampleRate);
                newLength = output.Length / c.Channels;
                return ClipEditing.ReplaceRange(c, range, output);
            },
            (f, isEnd) => f < range.Start ? f
                : f >= range.End ? f - range.Length + newLength
                : range.Start + (int)((long)(f - range.Start) * newLength / Math.Max(1, range.Length)),
            () =>
            {
                Envelope.Clear(); // its points were placed on the old timing
                EnvelopeChanged();
                if (hadSelection)
                {
                    SetSelection(range.Start, range.Start + newLength);
                }
            });
    }

    private async Task<double?> AskNumber(string title, string message, string initial, double min, double max)
    {
        string? text = await _main.Dialogs.PromptAsync(title, message, initial);
        if (text is null)
        {
            return null;
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || value < min || value > max)
        {
            Status = $"{title}: enter a number from {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}.";
            return null;
        }

        return value;
    }

    /// <summary>Speed: length and pitch change together, like playing a tape faster.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ChangeSpeedAsync()
    {
        if (await AskNumber("Change speed", "Speed in percent (200 = twice as fast and an octave higher, 50 = half speed and an octave lower):", "100", 10, 1000) is { } percent
            && await ReplaceRangeAsync($"Speed {percent:0.#}%", WorkRange(), (s, ch, rate) => TimePitch.Resample(s, ch, rate, percent / 100)))
        {
            Status = $"Speed changed to {percent:0.#}% (length and pitch both changed).";
        }
    }

    /// <summary>Tempo: the length changes, the pitch stays.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ChangeTempoAsync()
    {
        if (await AskNumber("Change tempo", "Tempo in percent (200 = twice as fast, same pitch; 50 = twice as long, same pitch):", "100", 10, 1000) is { } percent
            && await ReplaceRangeAsync($"Tempo {percent:0.#}%", WorkRange(), (s, ch, rate) => TimePitch.TimeStretch(s, ch, rate, 100 / percent)))
        {
            Status = $"Tempo changed to {percent:0.#}% (the pitch is unchanged).";
        }
    }

    /// <summary>Pitch: the pitch changes, the length stays.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ChangePitchAsync()
    {
        if (await AskNumber("Change pitch", "Pitch change in semitones (−24 to 24; 12 = one octave up). The length does not change:", "0", -24, 24) is { } semitones
            && await ReplaceRangeAsync($"Pitch {semitones:+0.#;-0.#} st", WorkRange(), (s, ch, rate) => TimePitch.PitchShift(s, ch, rate, semitones)))
        {
            Status = $"Pitch changed by {semitones:+0.#;-0.#} semitones (the length is unchanged).";
        }
    }

    /// <summary>Puts a copy of the selection right after it.</summary>
    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private async Task DuplicateSelectionAsync()
    {
        if (await ReplaceRangeAsync("Duplicate", SelectionRange, (s, ch, rate) => s.Concat(s).ToArray()))
        {
            Status = "The selection now plays twice; both copies are selected.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private async Task RepeatSelectionAsync()
    {
        if (await AskNumber("Repeat", "Play the selection this many times in a row (2–100):", "2", 2, 100) is { } times
            && await ReplaceRangeAsync($"Repeat ×{(int)times}", SelectionRange, (s, ch, rate) => Enumerable.Repeat(s, (int)times).SelectMany(x => x).ToArray()))
        {
            Status = $"The selection is repeated {(int)times} times.";
        }
    }

    private bool CanJoin() => SelectedSegment is { } s && Segments.IndexOf(s) + 1 < Segments.Count && !IsBusy;

    /// <summary>Joins the chosen sound with the next one in the list: one sound from the first's start to the second's end.</summary>
    [RelayCommand(CanExecute = nameof(CanJoin))]
    private void JoinSegments()
    {
        if (SelectedSegment is not { } first || Segments.IndexOf(first) + 1 >= Segments.Count)
        {
            return;
        }

        Checkpoint("Join");
        var second = Segments[Segments.IndexOf(first) + 1];
        first.Start = Math.Min(first.Start, second.Start);
        first.End = Math.Max(first.End, second.End);
        Segments.Remove(second);
        NotifySegmentsChanged();
        JoinSegmentsCommand.NotifyCanExecuteChanged();
        Status = $"Joined {second.Name} into {first.Name}.";
    }

    // ---------------------------------------------------------------- Effects Studio hooks

    /// <summary>What an effect processes: the selection, or the whole sound (null).</summary>
    public FrameRange? EffectTarget => EffectRange();

    public string EffectTargetText => Clip is null ? "No sound open." : HasSelection ? $"Processes the selection ({SelectionText})" : $"Processes the whole sound ({TotalText})";

    /// <summary>The audio an effect preview plays: the selection, or up to 10 s from the cursor. Null when no sound is open.</summary>
    public AudioClip? PreviewSource(out int offset)
    {
        offset = 0;
        if (Clip is null)
        {
            return null;
        }

        int from = Cursor < Clip.FrameCount ? Cursor : 0;
        var r = EffectRange() ?? new FrameRange(from, Math.Min(Clip.FrameCount, from + (Clip.SampleRate * 10)));
        offset = r.Start;
        return ClipEditing.Slice(Clip, r, LoopPlayback ? 0 : -1, Mono);
    }

    /// <summary>Plays a rendered preview piece (from the Effects Studio) with the editor's playhead.</summary>
    public void PlayPreview(AudioClip piece, int offset, string status) => StartPlayback(piece, offset, status);

    /// <summary>Applies an effect (or chain) to the selection or the whole sound as one undo step, off the UI thread.</summary>
    /// <returns>True when the sound changed.</returns>
    public Task<bool> ApplyEffectAsync(string label, Action<AudioClip, FrameRange?> effect) => RunEffectAsync(label, effect, preview: false);
}
