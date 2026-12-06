using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Core.Model;

/// <summary>A soundscape script file (<c>scripts/soundscapes_*.txt</c>) and the soundscapes it defines.</summary>
public sealed class SoundscapeScript
{
    private SoundscapeScript(KvDocument document, string? path)
    {
        Document = document;
        Path = path;
    }

    public KvDocument Document { get; private set; }

    /// <summary>Raised after the whole document was replaced (undo, redo, text editing). Model wrappers must be re-read.</summary>
    public event EventHandler? DocumentReplaced;

    /// <summary>Replaces the content with <paramref name="text"/>, parsed losslessly.</summary>
    public void ReplaceText(string text)
    {
        Document = KvDocument.Parse(text);
        DocumentReplaced?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Where the file was read from or will be saved to; null for an unsaved file.</summary>
    public string? Path { get; set; }

    public static SoundscapeScript Parse(string text, string? path = null) => new(KvDocument.Parse(text), path);

    public static SoundscapeScript Load(string path) => Parse(File.ReadAllText(path), path);

    public static SoundscapeScript New() => new(KvDocument.Empty(), null);

    /// <summary>Every top-level block with a name, in file order (duplicates included).</summary>
    public IReadOnlyList<Soundscape> Soundscapes =>
        Document.Entries.Where(e => e.IsBlock && !string.IsNullOrEmpty(e.Key)).Select(e => new Soundscape(e, this)).ToList();

    /// <summary>The soundscape the engine would use for this name: the first one, compared case-insensitively.</summary>
    public Soundscape? Find(string name) =>
        Soundscapes.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    public Soundscape AddSoundscape(string name, Soundscape? after = null)
    {
        var block = KvNode.NewBlock(name);
        block.AddChild(KvNode.NewPair(Model.Keys.Dsp, "1"));
        int index = after is null ? Document.Root.Children.Count : Document.Root.IndexOf(after.Node) + 1;
        Document.Root.InsertChild(index, block);
        return new Soundscape(block, this);
    }

    public Soundscape DuplicateSoundscape(Soundscape source, string newName)
    {
        var copy = source.Node.Clone();
        copy.Key = newName;
        Document.Root.InsertChild(Document.Root.IndexOf(source.Node) + 1, copy);
        return new Soundscape(copy, this);
    }

    public bool RemoveSoundscape(Soundscape soundscape) => Document.Root.RemoveChild(soundscape.Node);

    /// <summary>Clones a soundscape from another script (e.g. a reference library) into this one, under <paramref name="newName"/>.</summary>
    public Soundscape ImportSoundscape(Soundscape source, string newName, Soundscape? after = null)
    {
        var copy = source.Node.Clone();
        copy.Key = newName;
        int index = after is null ? Document.Root.Children.Count : Document.Root.IndexOf(after.Node) + 1;
        Document.Root.InsertChild(index, copy);
        return new Soundscape(copy, this);
    }

    /// <summary>A name not used yet in this file, based on <paramref name="baseName"/>.</summary>
    public string UniqueName(string baseName)
    {
        var used = new HashSet<string>(Soundscapes.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(baseName))
        {
            return baseName;
        }

        for (int i = 2; ; i++)
        {
            string candidate = baseName + "_" + i;
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    public string ToText() => Document.ToText();

    public void Save(string? path = null)
    {
        Path = path ?? Path ?? throw new InvalidOperationException("No file path to save to.");
        File.WriteAllText(Path, ToText());
    }

    /// <summary>Whether a file name is a soundscape script the manifest should list.</summary>
    public static bool IsScriptFileName(string fileName)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        return System.IO.Path.GetExtension(fileName).Equals(".txt", StringComparison.OrdinalIgnoreCase) &&
               (name.Equals("soundscapes", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("soundscapes_", StringComparison.OrdinalIgnoreCase)) &&
               !name.Equals("soundscapes_manifest", StringComparison.OrdinalIgnoreCase);
    }
}
