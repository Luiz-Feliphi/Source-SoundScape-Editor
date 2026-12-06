using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Core.Model;

/// <summary>
/// <c>scripts/soundscapes_manifest.txt</c>: the list of soundscape scripts the client and server load, in order.
/// The engine (<c>C_SoundscapeSystem::Init</c>) reads every <c>file</c> key of the first block and warns about any
/// other key; the block's own name is not checked. Editing keeps comments, order and unknown entries.
/// </summary>
public sealed class SoundscapeManifest
{
    public const string FileName = "soundscapes_manifest.txt";

    public const string GamePath = "scripts/" + FileName;

    /// <summary>The root name Valve's own manifests use (misspelt; the engine ignores it).</summary>
    public const string RootKey = "soundscaples_manifest";

    private SoundscapeManifest(KvDocument document) => Document = document;

    public KvDocument Document { get; }

    /// <summary>The block whose <c>file</c> keys are read (created when the manifest is empty).</summary>
    public KvNode Root
    {
        get
        {
            var root = Document.Root.Children.FirstOrDefault(c => c.IsBlock);
            if (root is null)
            {
                root = KvNode.NewBlock(RootKey);
                Document.Root.AddChild(root);
            }

            return root;
        }
    }

    /// <summary>The listed scripts as written (game paths such as <c>scripts/soundscapes_2fort.txt</c>), in load order.</summary>
    public IReadOnlyList<string> Files =>
        Document.Root.Children.FirstOrDefault(c => c.IsBlock)?.Children
            .Where(c => c.IsPair && c.KeyIs("file"))
            .Select(c => c.Value ?? string.Empty)
            .ToList() ?? new List<string>();

    /// <summary>Keys other than <c>file</c>: the engine warns about them and skips them.</summary>
    public IEnumerable<KvNode> BogusEntries =>
        Document.Root.Children.FirstOrDefault(c => c.IsBlock)?.Children.Where(c => c.Kind != KvNodeKind.Stray && !c.KeyIs("file"))
        ?? Enumerable.Empty<KvNode>();

    public static SoundscapeManifest Parse(string text) => new(KvDocument.Parse(text));

    public static SoundscapeManifest New() => Parse($"\"{RootKey}\"\n{{\n}}\n");

    /// <summary>The game path a script in the <c>scripts</c> folder is listed under.</summary>
    public static string GamePathFor(string scriptFileName) => "scripts/" + Path.GetFileName(scriptFileName);

    public bool Contains(string gamePath) =>
        Files.Any(f => string.Equals(Normalize(f), Normalize(gamePath), StringComparison.OrdinalIgnoreCase));

    /// <summary>Appends the scripts that are not listed yet (after the existing ones), returning what was added.</summary>
    public IReadOnlyList<string> AddMissing(IEnumerable<string> gamePaths)
    {
        var added = new List<string>();
        foreach (string path in gamePaths)
        {
            string normalized = Normalize(path);
            if (!Contains(normalized) && !added.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                Root.AddChild(KvNode.NewPair("file", normalized));
                added.Add(normalized);
            }
        }

        return added;
    }

    /// <summary>Listed scripts for which <paramref name="exists"/> is false (reported, never removed automatically).</summary>
    public IReadOnlyList<string> Missing(Func<string, bool> exists) => Files.Where(f => !exists(Normalize(f))).ToList();

    public string ToText() => Document.ToText();

    private static string Normalize(string path) => path.Replace('\\', '/').Trim();
}
