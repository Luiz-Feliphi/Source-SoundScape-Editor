using SoundscapeTool.Core.Model;

namespace SoundscapeTool.Core.Editing;

/// <summary>
/// Undo/redo for one script. Each step stores the full text before and after the edit, so undo is exact
/// (comments, formatting and unknown keys included) no matter which editor — visual or text — made the change.
/// </summary>
public sealed class EditHistory
{
    private static int _nextVersion;

    private readonly List<Step> _undo = new();
    private readonly List<Step> _redo = new();
    private int _savedMarker;
    private int _version;

    public EditHistory(SoundscapeScript script, int capacity = 500)
    {
        Script = script;
        Capacity = capacity;
    }

    public SoundscapeScript Script { get; }

    public int Capacity { get; }

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public string? UndoLabel => _undo.Count > 0 ? _undo[^1].Label : null;

    public string? RedoLabel => _redo.Count > 0 ? _redo[^1].Label : null;

    /// <summary>True when the text differs from the last <see cref="MarkSaved"/> point.</summary>
    public bool IsDirty => _version != _savedMarker;

    /// <summary>Raised after an edit, undo, redo or save marker change.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Runs <paramref name="edit"/> against the live model and records it. Consecutive edits with the same
    /// non-null <paramref name="mergeKey"/> (e.g. typing in one field) collapse into one undo step.
    /// Returns false when the edit changed nothing.
    /// </summary>
    public bool Edit(string label, Action edit, string? mergeKey = null)
    {
        string before = Script.ToText();
        edit();
        return Record(label, before, Script.ToText(), mergeKey);
    }

    /// <summary>Replaces the whole text (text editor) as one undoable step.</summary>
    public bool ReplaceText(string label, string newText, string? mergeKey = null)
    {
        string before = Script.ToText();
        if (before == newText)
        {
            return false;
        }

        Script.ReplaceText(newText);
        return Record(label, before, newText, mergeKey);
    }

    public bool Undo()
    {
        if (_undo.Count == 0)
        {
            return false;
        }

        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(step with { MergeKey = null });
        Script.ReplaceText(step.Before);
        _version = step.VersionBefore;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0)
        {
            return false;
        }

        var step = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(step);
        Script.ReplaceText(step.After);
        _version = step.VersionAfter;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void MarkSaved()
    {
        _savedMarker = _version;
        if (_undo.Count > 0)
        {
            // Never merge typing across a save point.
            _undo[^1] = _undo[^1] with { MergeKey = null };
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Marks the current text as not saved: a restored session whose file on disk is older than this text.</summary>
    public void MarkUnsaved()
    {
        _savedMarker = -1;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool Record(string label, string before, string after, string? mergeKey)
    {
        if (before == after)
        {
            return false;
        }

        int newVersion = Interlocked.Increment(ref _nextVersion);
        _redo.Clear();
        if (mergeKey is not null && _undo.Count > 0 && _undo[^1].MergeKey == mergeKey)
        {
            _undo[^1] = _undo[^1] with { After = after, VersionAfter = newVersion };
        }
        else
        {
            _undo.Add(new Step(label, before, after, mergeKey, _version, newVersion));
            if (_undo.Count > Capacity)
            {
                _undo.RemoveAt(0);
            }
        }

        _version = newVersion;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private sealed record Step(string Label, string Before, string After, string? MergeKey, int VersionBefore, int VersionAfter);
}
