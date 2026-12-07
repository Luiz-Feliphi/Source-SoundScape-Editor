using System.Text;
using SoundscapeTool.Core.Editing;
using SoundscapeTool.Core.Model;

namespace SoundscapeTool.App.Services;

/// <summary>An open soundscape file: the script, its undo history and where it came from.</summary>
public sealed class ScriptDocument
{
    private static int _untitled;
    private bool _replaced;

    private ScriptDocument(SoundscapeScript script, string? origin, bool readOnly)
    {
        Script = script;
        History = new EditHistory(script);
        Origin = origin;
        IsReadOnly = readOnly;
        script.DocumentReplaced += (_, _) => _replaced = true;
        UntitledName = script.Path is null ? $"untitled-{++_untitled}.txt" : null;
    }

    public SoundscapeScript Script { get; }

    public EditHistory History { get; }

    /// <summary>Where a read-only script was found (e.g. "tf2_misc_dir.vpk › scripts/soundscapes_2fort.txt").</summary>
    public string? Origin { get; }

    /// <summary>Loaded from a VPK: it can be edited but must be saved somewhere else.</summary>
    public bool IsReadOnly { get; private set; }

    public string? UntitledName { get; }

    public string? Path => Script.Path;

    public string FileName => Path is not null ? System.IO.Path.GetFileName(Path) : UntitledName ?? "untitled.txt";

    public bool IsDirty => History.IsDirty;

    public static ScriptDocument Open(string path) => new(SoundscapeScript.Load(path), null, false);

    public static ScriptDocument FromText(string text, string? diskPath, string? origin) =>
        new(SoundscapeScript.Parse(text, diskPath), origin, diskPath is null);

    /// <summary>Recreates a document from a progress file (.ssp), keeping its read-only and unsaved state.</summary>
    public static ScriptDocument Restore(string text, string? path, string? origin, bool readOnly, bool dirty)
    {
        var doc = new ScriptDocument(SoundscapeScript.Parse(text, path), origin, readOnly);
        if (dirty)
        {
            doc.History.MarkUnsaved();
        }

        return doc;
    }

    public static ScriptDocument New(string? soundscapeName = "new.soundscape")
    {
        var script = SoundscapeScript.New();
        if (soundscapeName is not null)
        {
            script.AddSoundscape(soundscapeName);
        }

        var doc = new ScriptDocument(script, null, false);
        doc.History.MarkSaved();
        return doc;
    }

    /// <summary>True once after the document was replaced (undo, redo or text editing): wrappers must be rebuilt.</summary>
    public bool ConsumeReplaced()
    {
        bool replaced = _replaced;
        _replaced = false;
        return replaced;
    }

    /// <summary>Saves atomically (temporary file, then replace) so a failure never leaves a half-written script.</summary>
    public void Save(string? path = null)
    {
        string target = path ?? Path ?? throw new InvalidOperationException("Choose where to save this file.");
        string temp = target + ".tmp";
        File.WriteAllText(temp, Script.ToText(), new UTF8Encoding(false));
        File.Move(temp, target, overwrite: true);
        Script.Path = target;
        IsReadOnly = false;
        History.MarkSaved();
    }
}
