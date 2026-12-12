using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.App.ViewModels;

/// <summary>Editing the sound: undo history, the editor's own clipboard, cut/copy/paste/delete/trim/split and the effects.</summary>
public sealed partial class AudioEditorViewModel
{
    private const int MaxHistory = 50;

    // shortcut: whole-sound snapshots (no copy for unchanged sounds, one per edit otherwise); capped by this many samples
    // (~400 MB) so long recordings drop their oldest steps. Upgrade to region-based undo if hours-long files become common.
    private const long MaxHistorySamples = 100_000_000;

    private readonly List<EditState> _undo = new();
    private readonly List<EditState> _redo = new();
    private AudioClip? _clipboard;

    /// <summary>How a frame position moves through an edit; <c>isEnd</c> marks an exclusive end (it stays before audio inserted right there).</summary>
    private delegate int FrameMap(int frame, bool isEnd);

    private sealed record SegmentState(string Name, string Folder, bool IsLoop, int LoopStart, int Start, int End, int CrossfadeMs);

    private sealed record EditState(AudioClip Clip, WaveformPeaks Peaks, int Clipped, SegmentState[] Segments, int Selected, int SelectionStart, int SelectionEnd, int Cursor, string Label);

    /// <summary>Plays the result of an effect on the selection (or 10 s from the cursor) instead of applying it.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private bool _previewEffects;

    public bool CanUndo => _undo.Count > 0 && !IsBusy;

    public bool CanRedo => _redo.Count > 0 && !IsBusy;

    public string UndoText => _undo.Count > 0 ? $"Undo {_undo[^1].Label} (Ctrl+Z)" : "Nothing to undo (Ctrl+Z)";

    public string RedoText => _redo.Count > 0 ? $"Redo {_redo[^1].Label} (Ctrl+Y)" : "Nothing to redo (Ctrl+Y)";

    public bool HasClipboard => _clipboard is not null;

    private bool CanPaste() => Clip is not null && _clipboard is not null && !IsBusy;

    private bool CanEditSelection() => HasSelection && !IsBusy;

    private bool CanEdit() => Clip is not null && !IsBusy;

    private bool CanMakeMono() => IsStereo && !IsBusy;

    private bool CanMakeStereo() => IsMono && !IsBusy;

    partial void OnIsBusyChanged(bool value) => NotifyEditCommands();

    private void NotifyEditCommands()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoText));
        OnPropertyChanged(nameof(RedoText));
        OnPropertyChanged(nameof(HasClipboard));
        foreach (var command in new IRelayCommand[]
        {
            UndoCommand, RedoCommand, CutCommand, CopyCommand, PasteCommand, DeleteCommand, TrimCommand, SplitCommand,
            SilenceSelectionCommand, NormalizeCommand, GainCommand, ChangeVolumeCommand, FadeInCommand, FadeOutCommand, ReverseCommand,
            MakeMonoCommand, MakeStereoCommand, AddAsSoundCommand, AddAsLoopCommand, ApplySelectionCommand, SetLoopStartCommand,
            ExportSelectedCommand, SaveToSoundscapeCommand, CopyPathCommand, PlaySegmentOriginalCommand, RevealSegmentCommand,
            ChangeSpeedCommand, ChangeTempoCommand, ChangePitchCommand, DuplicateSelectionCommand, RepeatSelectionCommand, JoinSegmentsCommand,
            ApplyEnvelopeCommand, ClearEnvelopeCommand,
        })
        {
            command.NotifyCanExecuteChanged();
        }
    }

    // ---------------------------------------------------------------- history

    private EditState Capture(string label) => new(
        Clip!, Peaks!, _clipped,
        Segments.Select(s => new SegmentState(s.Name, s.Folder, s.IsLoop, s.LoopStart, s.Start, s.End, s.CrossfadeMs)).ToArray(),
        SelectedSegment is null ? -1 : Segments.IndexOf(SelectedSegment),
        SelectionStart, SelectionEnd, Cursor, label);

    private void Restore(EditState state)
    {
        Stop();
        Clip = state.Clip;
        Peaks = state.Peaks;
        _clipped = state.Clipped;
        Segments.Clear();
        foreach (var s in state.Segments)
        {
            Segments.Add(new AudioSegmentViewModel(this, new FrameRange(s.Start, s.End), s.Name)
            {
                Folder = s.Folder, IsLoop = s.IsLoop, LoopStart = s.LoopStart, CrossfadeMs = s.CrossfadeMs,
            });
        }

        SelectedSegment = state.Selected >= 0 && state.Selected < Segments.Count ? Segments[state.Selected] : null;
        SelectionStart = state.SelectionStart;
        SelectionEnd = state.SelectionEnd;
        Cursor = state.Cursor;
        NotifySegmentsChanged();
        ClipChanged();
    }

    private void PushUndo(EditState before)
    {
        _undo.Add(before);
        _redo.Clear();
        while (_undo.Count > MaxHistory || (_undo.Count > 1 && HistorySamples() > MaxHistorySamples))
        {
            _undo.RemoveAt(0);
        }

        NotifyEditCommands();
    }

    private long HistorySamples() => _undo.Concat(_redo).Select(s => s.Clip).Where(c => !ReferenceEquals(c, Clip)).Distinct().Sum(c => (long)c.Samples.Length);

    /// <summary>Records the current state so a change to the sounds alone (no audio change) can be undone.</summary>
    private void Checkpoint(string label)
    {
        if (Clip is not null)
        {
            PushUndo(Capture(label));
        }
    }

    private void ClearHistory()
    {
        _undo.Clear();
        _redo.Clear();
        NotifyEditCommands();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (!CanUndo)
        {
            return;
        }

        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(Capture(previous.Label));
        Restore(previous);
        Status = $"Undid {previous.Label}.";
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (!CanRedo)
        {
            return;
        }

        var next = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(Capture(next.Label));
        Restore(next);
        Status = $"Redid {next.Label}.";
    }

    /// <summary>
    /// Replaces the sound with <paramref name="transform"/>'s result, computed off the UI thread, as one undo step. Sounds,
    /// cursor and selection follow <paramref name="map"/>; a sound that collapses to nothing is removed.
    /// </summary>
    private async Task<bool> ApplyEditAsync(string label, Func<AudioClip, AudioClip> transform, FrameMap map, Action? after = null)
    {
        if (Clip is not { } source || IsBusy)
        {
            return false;
        }

        Stop();
        var before = Capture(label);
        IsBusy = true;
        try
        {
            var (clip, peaks, clipped) = await Task.Run(() =>
            {
                var c = transform(source);
                return (c, new WaveformPeaks(c), ClipEditing.CountClipped(c));
            });

            Clip = clip;
            Peaks = peaks;
            _clipped = clipped;
            RemapSegments(map);
            int selStart = SelectionStart, selEnd = SelectionEnd;
            Cursor = Math.Clamp(map(Cursor, false), 0, clip.FrameCount);
            if (selEnd > selStart && selStart >= 0)
            {
                SetSelection(map(selStart, false), map(selEnd, true));
            }

            after?.Invoke();
            IsBusy = false;
            PushUndo(before);
            ClipChanged();
            return true;
        }
        catch (ArgumentException ex)
        {
            Status = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RemapSegments(FrameMap map)
    {
        foreach (var s in Segments.ToList())
        {
            int loopAt = map(s.LoopStartInSource, false);
            int start = map(s.Start, false);
            int end = map(s.End, true);
            if (end - start < 1)
            {
                Segments.Remove(s);
                continue;
            }

            s.Start = start;
            s.End = end;
            s.LoopStart = Math.Clamp(loopAt - start, 0, end - start - 1);
        }

        if (SelectedSegment is not null && !Segments.Contains(SelectedSegment))
        {
            SelectedSegment = Segments.FirstOrDefault();
        }

        NotifySegmentsChanged();
    }

    private static int Identity(int frame, bool isEnd) => frame;

    private static FrameMap RemoveMap(FrameRange r) => (f, _) => f < r.Start ? f : f >= r.End ? f - r.Length : r.Start;

    private static FrameMap InsertMap(int at, int length) => (f, isEnd) => (isEnd ? f <= at : f < at) ? f : f + length;

    // ---------------------------------------------------------------- clipboard and cutting

    private FrameRange SelectionRange => new(SelectionStart, SelectionEnd);

    private string Duration(int frames) => (frames / (double)(Clip?.SampleRate ?? 1)).ToString("0.000", CultureInfo.InvariantCulture) + " s";

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private async Task CutAsync()
    {
        if (Clip is null || !HasSelection)
        {
            return;
        }

        var range = SelectionRange;
        SetClipboard(ClipEditing.Slice(Clip, range));
        if (await ApplyEditAsync("Cut", c => ClipEditing.Remove(c, range), RemoveMap(range), () => Cursor = range.Start))
        {
            Status = $"Cut {Duration(range.Length)}; Paste puts it back at the cursor.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private void Copy()
    {
        if (Clip is not null && HasSelection)
        {
            SetClipboard(ClipEditing.Slice(Clip, SelectionRange));
            Status = $"Copied {Duration(SelectionRange.Length)}.";
        }
    }

    private void SetClipboard(AudioClip piece)
    {
        _clipboard = piece;
        NotifyEditCommands();
    }

    /// <summary>Inserts the copied audio at the cursor, or in place of the selection; the pasted audio ends up selected.</summary>
    [RelayCommand(CanExecute = nameof(CanPaste))]
    private async Task PasteAsync()
    {
        if (Clip is null || _clipboard is not { } piece)
        {
            return;
        }

        if (piece.SampleRate != Clip.SampleRate)
        {
            Status = $"The copied audio is {piece.SampleRate} Hz but this sound is {Clip.SampleRate} Hz: pasting would change its speed, and resampling is not supported.";
            return;
        }

        bool replace = HasSelection;
        var range = replace ? SelectionRange : new FrameRange(Cursor, Cursor);
        int at = range.Start;
        int length = piece.FrameCount;
        var remove = RemoveMap(range);
        var insert = InsertMap(at, length);
        if (await ApplyEditAsync("Paste", c => ClipEditing.Insert(replace ? ClipEditing.Remove(c, range) : c, at, piece),
                (f, isEnd) => insert(remove(f, isEnd), isEnd), () => SetSelection(at, at + length)))
        {
            Status = $"Pasted {Duration(length)}" + (replace ? " over the selection." : " at the cursor.");
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private async Task DeleteAsync()
    {
        if (Clip is null || !HasSelection)
        {
            return;
        }

        var range = SelectionRange;
        if (await ApplyEditAsync("Delete", c => ClipEditing.Remove(c, range), RemoveMap(range), () => Cursor = range.Start))
        {
            Status = $"Deleted {Duration(range.Length)}.";
        }
    }

    /// <summary>Keeps only the selection.</summary>
    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private async Task TrimAsync()
    {
        if (Clip is null || !HasSelection)
        {
            return;
        }

        var range = SelectionRange;
        if (await ApplyEditAsync("Trim", c => ClipEditing.Slice(c, range), (f, _) => Math.Clamp(f - range.Start, 0, range.Length), () => SetSelection(0, range.Length)))
        {
            Status = $"Kept {Duration(range.Length)}; the rest was removed.";
        }
    }

    /// <summary>
    /// Splits at the cursor (or at both edges of the selection) without losing audio: a sound that spans a split point becomes two,
    /// and when no sound is there the whole recording is divided into sounds at those points.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Split()
    {
        if (Clip is not { } clip)
        {
            return;
        }

        var points = (HasSelection ? new[] { SelectionStart, SelectionEnd } : new[] { Cursor })
            .Where(p => p > 0 && p < clip.FrameCount).Distinct().OrderBy(p => p).ToList();
        if (points.Count == 0)
        {
            Status = "Put the cursor (or a selection edge) inside the sound to split there.";
            return;
        }

        Checkpoint("Split");
        int splits = 0;
        foreach (int p in points)
        {
            foreach (var s in Segments.Where(s => s.Start < p && p < s.End).ToList())
            {
                int loopAt = s.LoopStartInSource;
                var second = new AudioSegmentViewModel(this, new FrameRange(p, s.End), NextName()) { Folder = s.Folder };
                if (s.IsLoop && loopAt >= p)
                {
                    second.IsLoop = true;
                    second.LoopStart = loopAt - p;
                    s.IsLoop = false;
                }

                s.End = p;
                s.LoopStart = Math.Clamp(s.LoopStart, 0, Math.Max(0, s.End - s.Start - 1));
                Segments.Insert(Segments.IndexOf(s) + 1, second);
                splits++;
            }
        }

        if (splits == 0)
        {
            var bounds = points.Prepend(0).Append(clip.FrameCount).ToList();
            for (int i = 0; i + 1 < bounds.Count; i++)
            {
                AddSegment(new FrameRange(bounds[i], bounds[i + 1]));
            }

            Status = $"Divided the recording into {bounds.Count - 1} sounds.";
        }
        else
        {
            Status = $"Split {splits} sound(s); nothing was removed.";
        }

        NotifySegmentsChanged();
    }

    // ---------------------------------------------------------------- effects (the selection, or the whole sound)

    /// <summary>The selection, or null (meaning the whole sound) when nothing is selected.</summary>
    private FrameRange? EffectRange() => HasSelection ? SelectionRange : null;

    /// <returns>True when the effect changed the sound (false: no sound, previewed only, or the edit did not run).</returns>
    private async Task<bool> RunEffectAsync(string label, Action<AudioClip, FrameRange?> effect, bool? preview = null)
    {
        if (Clip is null)
        {
            return false;
        }

        var range = EffectRange();
        if (preview ?? PreviewEffects)
        {
            var r = range ?? new FrameRange(Cursor < Clip.FrameCount ? Cursor : 0, Math.Min(Clip.FrameCount, (Cursor < Clip.FrameCount ? Cursor : 0) + (Clip.SampleRate * 10)));
            var piece = ClipEditing.Slice(Clip, r, LoopPlayback ? 0 : -1, Mono);
            // Off the UI thread: a long selection through a heavy effect takes seconds (noise reduction ≈ 26 ms per second of audio).
            await Task.Run(() => effect(piece, null));
            StartPlayback(piece, r.Start, $"Previewing {label} — not applied. Turn off Preview to apply it.");
            return false;
        }

        if (await ApplyEditAsync(label, c =>
            {
                var copy = ClipEditing.Clone(c);
                effect(copy, range);
                return copy;
            }, Identity))
        {
            Status = $"{label}: applied to the {(range is null ? "whole sound" : "selection")}."
                + (_clipped > 0 ? $" Warning: {_clipped} samples are at full scale (clipping)." : string.Empty);
            return true;
        }

        return false;
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task NormalizeAsync() => RunEffectAsync("Normalize", (c, r) => ClipEditing.Normalize(c, r));

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task GainAsync()
    {
        string? text = await _main.Dialogs.PromptAsync("Amplify", "Gain in dB (negative reduces, positive increases):", "3");
        if (text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double db))
        {
            await RunEffectAsync($"Amplify {db:+0.#;-0.#} dB", (c, r) => ClipEditing.Gain(c, r, db));
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ChangeVolumeAsync()
    {
        string? text = await _main.Dialogs.PromptAsync("Change volume", "New volume in percent of the current one (50 = half, 200 = double):", "100");
        if (text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double percent) && percent > 0)
        {
            double db = 20 * Math.Log10(percent / 100);
            await RunEffectAsync($"Volume {percent:0.#}%", (c, r) => ClipEditing.Gain(c, r, db));
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task FadeInAsync() => RunEffectAsync("Fade in", (c, r) => ClipEditing.FadeIn(c, r));

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task FadeOutAsync() => RunEffectAsync("Fade out", (c, r) => ClipEditing.FadeOut(c, r));

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task ReverseAsync() => RunEffectAsync("Reverse", (c, r) => ClipEditing.Reverse(c, r));

    /// <summary>Replaces the selection (or the whole sound) with silence, keeping its length.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task SilenceSelectionAsync() => RunEffectAsync("Silence", (c, r) => ClipEditing.Silence(c, r));

    [RelayCommand(CanExecute = nameof(CanMakeMono))]
    private async Task MakeMonoAsync()
    {
        if (await ApplyEditAsync("Make mono", c => ClipEditing.WithChannels(c, 1), Identity))
        {
            Status = "The sound is now mono (both channels averaged).";
        }
    }

    [RelayCommand(CanExecute = nameof(CanMakeStereo))]
    private async Task MakeStereoAsync()
    {
        if (await ApplyEditAsync("Make stereo", c => ClipEditing.WithChannels(c, 2), Identity))
        {
            Status = "The sound is now stereo (the same audio on both sides).";
        }
    }
}
