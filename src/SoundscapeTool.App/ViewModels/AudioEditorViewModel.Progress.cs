using SoundscapeTool.App.Services;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.App.ViewModels;

/// <summary>Saving and restoring the Audio editor's work in a progress file (.ssp).</summary>
public sealed partial class AudioEditorViewModel
{
    /// <summary>The current work, or null when no sound is open. The sound itself is <see cref="Clip"/>.</summary>
    public ProgressAudio? ToProgress() => Clip is null ? null : new ProgressAudio(
        FileName, BaseName, DestinationFolder, Mono, ThresholdDb, MinSilence, MinSound, _sourceHadLoopPoint,
        Segments.Select(s => new ProgressSegment(s.Name, s.Folder, s.IsLoop, s.LoopStart, s.Start, s.End, s.CrossfadeMs)).ToArray(),
        SelectedSegment is null ? -1 : Segments.IndexOf(SelectedSegment), SelectionStart, SelectionEnd, Cursor,
        Envelope.Count == 0 ? null : Envelope.Select(p => new ProgressEnvelopePoint(p.Frame, p.Gain)).ToArray());

    /// <summary>Shows a sound restored from a progress file, with its marked sounds and options. Undo starts empty.</summary>
    public void LoadProgress(ProgressAudio work, AudioClip clip)
    {
        SetClip(clip, new WaveformPeaks(clip), ClipEditing.CountClipped(clip), work.FileName, work.BaseName);
        _sourceHadLoopPoint = work.SourceHadLoopPoint;
        DestinationFolder = work.DestinationFolder;
        Mono = work.Mono;
        ThresholdDb = work.ThresholdDb;
        MinSilence = work.MinSilence;
        MinSound = work.MinSound;
        foreach (var s in work.Segments)
        {
            Segments.Add(new AudioSegmentViewModel(this, new FrameRange(s.Start, s.End), s.Name)
            {
                Folder = s.Folder, IsLoop = s.IsLoop, LoopStart = s.LoopStart, CrossfadeMs = s.CrossfadeMs,
            });
        }

        SelectedSegment = work.SelectedSegment >= 0 && work.SelectedSegment < Segments.Count ? Segments[work.SelectedSegment] : null;
        SelectionStart = work.SelectionStart;
        SelectionEnd = work.SelectionEnd;
        Cursor = work.Cursor;
        foreach (var p in work.Envelope ?? Array.Empty<ProgressEnvelopePoint>())
        {
            if (p.Frame >= 0 && p.Frame <= clip.FrameCount && double.IsFinite(p.Gain))
            {
                SetEnvelopePoint(p.Frame, p.Gain);
            }
        }

        NotifySegmentsChanged();
        ClipChanged();
    }
}
