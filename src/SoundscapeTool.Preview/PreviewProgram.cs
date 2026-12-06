using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Preview;

/// <summary>
/// Immutable copy of a KeyValues entry as the engine sees it after loading: comments gone, inactive
/// <c>[$X360]</c>-style conditionals dropped. <see cref="Source"/> points back to the editable node.
/// </summary>
public sealed class ScriptNode
{
    private ScriptNode(string key, string? value, bool isBlock, IReadOnlyList<ScriptNode> children, KvNode source)
    {
        Key = key;
        Value = value;
        IsBlock = isBlock;
        Children = children;
        Source = source;
    }

    public string Key { get; }

    public string? Value { get; }

    public bool IsBlock { get; }

    public IReadOnlyList<ScriptNode> Children { get; }

    public KvNode Source { get; }

    /// <summary><c>KeyValues::GetString</c>: a block has no string value.</summary>
    public string String => IsBlock ? string.Empty : Value ?? string.Empty;

    public bool KeyIs(string key) => string.Equals(Key, key, StringComparison.OrdinalIgnoreCase);

    public static ScriptNode From(KvNode node)
    {
        var children = new List<ScriptNode>();
        foreach (var child in node.Children)
        {
            if (child.Kind == KvNodeKind.Stray || !Conditions.IsActive(child.Conditional?.Text) || !Conditions.IsActive(child.TrailingConditional?.Text))
            {
                continue;
            }

            children.Add(From(child));
        }

        return new ScriptNode(node.Key, node.IsPair ? node.Value : null, node.IsBlock, children, node);
    }
}

/// <summary>Evaluates KeyValues conditionals the way a Windows PC build does.</summary>
public static class Conditions
{
    private static readonly HashSet<string> Defined = new(StringComparer.OrdinalIgnoreCase) { "$WIN32", "$WINDOWS" };

    /// <summary>True when there is no conditional or it holds on PC. Supports <c>!</c>, <c>||</c> and <c>&amp;&amp;</c>.</summary>
    public static bool IsActive(string? conditional)
    {
        if (string.IsNullOrWhiteSpace(conditional))
        {
            return true;
        }

        string text = conditional.Trim().TrimStart('[').TrimEnd(']');
        foreach (var alternative in text.Split("||"))
        {
            bool all = true;
            foreach (var term in alternative.Split("&&"))
            {
                string t = term.Trim();
                bool negate = t.StartsWith('!');
                bool value = Defined.Contains(t.TrimStart('!').Trim());
                if (negate ? value : !value)
                {
                    all = false;
                    break;
                }
            }

            if (all)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Everything the scheduler needs, captured on the calling (UI) thread so the audio thread never touches the
/// editable document: the soundscape to play and every soundscape it can reach through <c>playsoundscape</c>.
/// </summary>
public sealed class PreviewProgram
{
    private readonly Dictionary<string, ScriptNode> _byName;

    private PreviewProgram(ScriptNode root, Dictionary<string, ScriptNode> byName)
    {
        Root = root;
        _byName = byName;
    }

    public ScriptNode Root { get; }

    public string RootName => Root.Key;

    public IReadOnlyCollection<ScriptNode> Soundscapes => _byName.Values;

    /// <summary><c>FindSoundscapeByName</c> (case-insensitive; with duplicates the first loaded one wins).</summary>
    public ScriptNode? Find(string name) => _byName.TryGetValue(name, out var s) ? s : null;

    /// <param name="root">The soundscape to play (may be unsaved or not in <paramref name="library"/>).</param>
    /// <param name="library">Where nested soundscapes are looked up; when null only <paramref name="root"/>'s own file is used.</param>
    public static PreviewProgram Build(Soundscape root, SoundscapeLibrary? library = null)
    {
        library ??= new SoundscapeLibrary(new[] { root.Script });
        var rootNode = ScriptNode.From(root.Node);
        var byName = new Dictionary<string, ScriptNode>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<ScriptNode>();
        queue.Enqueue(rootNode);
        var visited = new HashSet<KvNode>(ReferenceEqualityComparer.Instance) { root.Node };

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var name in NestedNames(current))
            {
                if (byName.ContainsKey(name))
                {
                    continue;
                }

                var found = library.Find(name);
                if (found is null && string.Equals(name, root.Name, StringComparison.OrdinalIgnoreCase))
                {
                    found = root;
                }

                if (found is null)
                {
                    continue;
                }

                var node = ReferenceEquals(found.Node, root.Node) ? rootNode : ScriptNode.From(found.Node);
                byName[name] = node;
                if (visited.Add(found.Node))
                {
                    queue.Enqueue(node);
                }
            }
        }

        return new PreviewProgram(rootNode, byName);
    }

    /// <summary>Every wave any reachable rule can play (for preloading).</summary>
    public IEnumerable<string> AllWaves()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var soundscape in _byName.Values.Prepend(Root))
        {
            foreach (var rule in soundscape.Children)
            {
                if (rule.KeyIs(Keys.PlayLooping))
                {
                    var wave = rule.Children.LastOrDefault(c => c.KeyIs(Keys.Wave));
                    if (wave is not null && seen.Add(wave.String))
                    {
                        yield return wave.String;
                    }
                }
                else if (rule.KeyIs(Keys.PlayRandom))
                {
                    foreach (var rnd in rule.Children.Where(c => c.KeyIs(Keys.RndWave)))
                    {
                        foreach (var w in rnd.Children)
                        {
                            if (seen.Add(w.String))
                            {
                                yield return w.String;
                            }
                        }
                    }
                }
            }
        }
    }

    private static IEnumerable<string> NestedNames(ScriptNode soundscape)
    {
        foreach (var rule in soundscape.Children.Where(c => c.KeyIs(Keys.PlaySoundscape)))
        {
            // "name" is read in order; the last one is used.
            var name = rule.Children.LastOrDefault(c => c.KeyIs(Keys.Name));
            if (name is not null && name.String.Length > 0)
            {
                yield return name.String;
            }
        }
    }
}
