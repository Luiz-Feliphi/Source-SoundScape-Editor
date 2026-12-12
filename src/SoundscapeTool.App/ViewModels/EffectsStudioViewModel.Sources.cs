using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;

namespace SoundscapeTool.App.ViewModels;

/// <summary>
/// A sound dropped on the Effects Studio: a game sound (path relative to <c>sound/</c>, from the Asset Browser) or a file on disk.
/// Only the reference is kept; loading reads a copy into the Audio editor, so the original is never moved, renamed or written.
/// </summary>
public sealed partial class StudioSource : ObservableObject
{
    [ObservableProperty]
    private bool _isActive;

    /// <summary>Drag feedback: the insertion line is drawn above this entry.</summary>
    [ObservableProperty]
    private bool _insertBefore;

    public StudioSource(string path, bool isGameSound)
    {
        Path = path;
        IsGameSound = isGameSound;
    }

    public string Path { get; }

    public bool IsGameSound { get; }

    public string Name => System.IO.Path.GetFileName(Path);

    public string Origin => IsGameSound ? "game  sound/" + Path : Path;
}

public sealed partial class EffectsStudioViewModel
{
    [ObservableProperty]
    private StudioSource? _selectedSource;

    private bool _loadingSource;

    /// <summary>Drag feedback: the insertion line is drawn after the last entry.</summary>
    [ObservableProperty]
    private bool _insertAtEnd;

    /// <summary>The sounds dropped on the studio; the active one is the sound in the Audio editor, which every effect processes.</summary>
    public ObservableCollection<StudioSource> Sources { get; } = new();

    public bool HasSources => Sources.Count > 0;

    /// <summary>Whether a dropped path is a sound the editor reads (by extension; files on disk must also exist).</summary>
    public static bool IsSupported(string path, bool isGameSound) =>
        isGameSound
            ? System.IO.Path.GetExtension(path) is { } ext && (ext.Equals(".wav", StringComparison.OrdinalIgnoreCase) || ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            : LaunchArguments.Classify(path).Kind == LaunchKind.Audio;

    /// <summary>
    /// Adds dropped sounds at <paramref name="index"/> (the end when out of range). Unsupported entries are refused and named in
    /// <see cref="Status"/>. When the editor has no sound yet, the first one added is loaded so the effects have something to work on.
    /// </summary>
    /// <returns>How many were added.</returns>
    public async Task<int> AddSourcesAsync(IEnumerable<(string Path, bool IsGameSound)> dropped, int index = int.MaxValue)
    {
        SetDropIndex(null);
        index = Math.Clamp(index, 0, Sources.Count);
        var added = new List<StudioSource>();
        var refused = new List<string>();
        foreach (var (raw, game) in dropped)
        {
            string path = game ? raw.Replace('\\', '/') : raw;
            if (!IsSupported(path, game))
            {
                refused.Add(System.IO.Path.GetFileName(path));
                continue;
            }

            if (Sources.Any(s => s.IsGameSound == game && string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue; // already listed
            }

            var source = new StudioSource(path, game);
            Sources.Insert(index++, source);
            added.Add(source);
        }

        OnPropertyChanged(nameof(HasSources));
        Status = (added.Count, refused.Count) switch
        {
            (0, 0) => "Already in the list.",
            (_, 0) => $"Added {Describe(added)}.",
            (0, _) => $"Not a sound the editor opens (WAV or MP3): {string.Join(", ", refused)}.",
            _ => $"Added {Describe(added)}; refused (not WAV or MP3): {string.Join(", ", refused)}.",
        };

        if (added.Count > 0)
        {
            SelectedSource = added[0];
            if (!_editor.HasClip)
            {
                await UseSourceAsync(added[0]);
            }
        }

        return added.Count;
    }

    private static string Describe(List<StudioSource> added) => added.Count == 1 ? added[0].Name : $"{added.Count} sounds";

    /// <summary>Loads the source into the Audio editor: from then on preview, Apply and the chain process it.</summary>
    [RelayCommand]
    private async Task UseSource(StudioSource? source)
    {
        if (source is not null)
        {
            await UseSourceAsync(source);
        }
    }

    public async Task<bool> UseSourceAsync(StudioSource source)
    {
        StopPreview();
        bool loaded;
        _loadingSource = true;
        try
        {
            loaded = source.IsGameSound ? await _editor.OpenGameSoundAsync(source.Path) : await _editor.OpenFileAsync(source.Path);
        }
        finally
        {
            _loadingSource = false;
        }

        if (loaded)
        {
            foreach (var s in Sources)
            {
                s.IsActive = ReferenceEquals(s, source);
            }

            SelectedSource = source;
            Status = $"{source.Name} is in the Audio editor: Before plays it, After and Apply process it.";
        }
        else
        {
            Status = _editor.Status.StartsWith("Could not", StringComparison.Ordinal) ? _editor.Status : $"{source.Name} was not loaded: the editor keeps its sound.";
        }

        RefreshGraph();
        return loaded;
    }

    [RelayCommand]
    private void RemoveSource(StudioSource? source)
    {
        if (source is not null && Sources.Remove(source))
        {
            OnPropertyChanged(nameof(HasSources));
            Status = source.IsActive ? $"{source.Name} removed from the list (it stays open in the editor)." : $"{source.Name} removed from the list.";
        }
    }

    [RelayCommand]
    private void MoveSourceUp(StudioSource? source) => MoveSource(source, source is null ? -1 : Sources.IndexOf(source) - 1);

    [RelayCommand]
    private void MoveSourceDown(StudioSource? source) => MoveSource(source, source is null ? -1 : Sources.IndexOf(source) + 2);

    /// <summary>Moves an entry so it ends up before the entry now at <paramref name="insertIndex"/> (a drop position, 0..Count).</summary>
    public void MoveSource(StudioSource? source, int insertIndex)
    {
        SetDropIndex(null);
        int from = source is null ? -1 : Sources.IndexOf(source);
        if (from < 0 || insertIndex < 0 || insertIndex > Sources.Count)
        {
            return;
        }

        int to = insertIndex > from ? insertIndex - 1 : insertIndex;
        if (to != from)
        {
            Sources.Move(from, to);
        }
    }

    /// <summary>Shows the insertion line before entry <paramref name="index"/> (Count: after the last; null: none).</summary>
    public void SetDropIndex(int? index)
    {
        for (int i = 0; i < Sources.Count; i++)
        {
            Sources[i].InsertBefore = index == i;
        }

        InsertAtEnd = index is { } n && n >= Sources.Count && Sources.Count > 0;
    }

    /// <summary>After an undo or redo from the studio window: the graph and the status follow the editor.</summary>
    public void RefreshAfterUndo()
    {
        Status = _editor.Status;
        RefreshGraph();
    }
}
