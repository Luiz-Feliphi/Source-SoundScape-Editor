namespace SoundscapeTool.KeyValues;

public enum KvNodeKind
{
    /// <summary><c>"key" "value"</c></summary>
    Pair,

    /// <summary><c>"key" { ... }</c></summary>
    Block,

    /// <summary>A token that could not be placed (e.g. a stray <c>}</c>); kept so the text round-trips.</summary>
    Stray,
}

/// <summary>
/// One entry of a KeyValues tree. Order, duplicate keys, comments and formatting are all preserved:
/// nothing is ever merged or dropped.
/// </summary>
public sealed class KvNode
{
    private readonly List<KvNode> _children = new();

    private KvNode(KvNodeKind kind, KvToken keyToken)
    {
        Kind = kind;
        KeyToken = keyToken;
    }

    public KvNodeKind Kind { get; private set; }

    /// <summary>The key, or the stray token itself for <see cref="KvNodeKind.Stray"/>.</summary>
    public KvToken KeyToken { get; }

    /// <summary>Conditional written between the key and its value or block.</summary>
    public KvToken? Conditional { get; internal set; }

    public KvToken? ValueToken { get; internal set; }

    public KvToken? OpenBrace { get; internal set; }

    public KvToken? CloseBrace { get; internal set; }

    /// <summary>Conditional written after the value or after the closing brace.</summary>
    public KvToken? TrailingConditional { get; internal set; }

    public KvNode? Parent { get; private set; }

    public IReadOnlyList<KvNode> Children => _children;

    public string Key
    {
        get => KeyToken.Text;
        set => KeyToken.Text = value;
    }

    /// <summary>The value of a pair; <c>null</c> for blocks and for pairs whose value is missing.</summary>
    public string? Value
    {
        get => ValueToken?.Text;
        set
        {
            if (Kind != KvNodeKind.Pair)
            {
                throw new InvalidOperationException("Only key/value pairs have a value.");
            }

            if (value is null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            if (ValueToken is null)
            {
                ValueToken = KvToken.NewString(value, "\t", KeyToken.Quoted);
            }
            else
            {
                ValueToken.Text = value;
            }
        }
    }

    public bool IsBlock => Kind == KvNodeKind.Block;

    public bool IsPair => Kind == KvNodeKind.Pair;

    public bool KeyIs(string key) => string.Equals(Key, key, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first child with the given key (case-insensitive), as the engine's <c>FindKey</c> does.</summary>
    public KvNode? Find(string key) => _children.FirstOrDefault(c => c.Kind != KvNodeKind.Stray && c.KeyIs(key));

    public IEnumerable<KvNode> FindAll(string key) => _children.Where(c => c.Kind != KvNodeKind.Stray && c.KeyIs(key));

    public int IndexOf(KvNode child) => _children.IndexOf(child);

    internal static KvNode CreatePair(KvToken key) => new(KvNodeKind.Pair, key);

    internal static KvNode CreateBlock(KvToken key) => new(KvNodeKind.Block, key);

    internal static KvNode CreateStray(KvToken token) => new(KvNodeKind.Stray, token);

    /// <summary>A new pair, formatted like its future siblings once inserted.</summary>
    public static KvNode NewPair(string key, string value, bool quoted = true)
    {
        var node = new KvNode(KvNodeKind.Pair, KvToken.NewString(key, string.Empty, quoted))
        {
            ValueToken = KvToken.NewString(value, "\t", quoted),
        };
        return node;
    }

    /// <summary>A new empty block, formatted like its future siblings once inserted.</summary>
    public static KvNode NewBlock(string key, bool quoted = true)
    {
        return new KvNode(KvNodeKind.Block, KvToken.NewString(key, string.Empty, quoted))
        {
            OpenBrace = KvToken.NewSymbol(KvTokenKind.OpenBrace, string.Empty),
            CloseBrace = KvToken.NewSymbol(KvTokenKind.CloseBrace, string.Empty),
        };
    }

    internal void AddParsedChild(KvNode child)
    {
        child.Parent = this;
        _children.Add(child);
    }

    /// <summary>Inserts a child at <paramref name="index"/>, fixing up indentation so the file stays tidy.</summary>
    public void InsertChild(int index, KvNode child)
    {
        if (Kind != KvNodeKind.Block)
        {
            throw new InvalidOperationException("Children can only be added to a block.");
        }

        if (child.Parent is not null)
        {
            throw new InvalidOperationException("The node already belongs to a tree; remove it first.");
        }

        index = Math.Clamp(index, 0, _children.Count);
        KvLayout.PrepareForInsert(this, child, index);
        child.Parent = this;
        _children.Insert(index, child);
    }

    public void AddChild(KvNode child) => InsertChild(_children.Count, child);

    /// <summary>Removes a child together with the comments and whitespace attached in front of it.</summary>
    public bool RemoveChild(KvNode child)
    {
        int index = _children.IndexOf(child);
        if (index < 0)
        {
            return false;
        }

        KvLayout.PrepareForRemove(this, index);
        _children.RemoveAt(index);
        child.Parent = null;
        return true;
    }

    /// <summary>Moves a child to a new index among its siblings, keeping its own leading comments with it.</summary>
    public void MoveChild(KvNode child, int newIndex)
    {
        if (!RemoveChild(child))
        {
            throw new InvalidOperationException("The node is not a child of this block.");
        }

        InsertChild(newIndex, child);
    }

    /// <summary>Deep copy, detached from any parent; trivia is copied too.</summary>
    public KvNode Clone()
    {
        var copy = new KvNode(Kind, Copy(KeyToken)!)
        {
            Conditional = Copy(Conditional),
            ValueToken = Copy(ValueToken),
            OpenBrace = Copy(OpenBrace),
            CloseBrace = Copy(CloseBrace),
            TrailingConditional = Copy(TrailingConditional),
        };
        foreach (var child in _children)
        {
            copy.AddParsedChild(child.Clone());
        }

        return copy;
    }

    /// <summary>The synthetic root of a document: no key, no braces; its close slot holds the end-of-file trivia.</summary>
    public bool IsRoot { get; private init; }

    /// <summary>Nesting level: 0 for top-level entries of a document.</summary>
    public int Depth
    {
        get
        {
            int depth = 0;
            for (var p = Parent; p is not null && !p.IsRoot; p = p.Parent)
            {
                depth++;
            }

            return depth;
        }
    }

    internal static KvNode CreateRoot() =>
        new(KvNodeKind.Block, new KvToken(KvTokenKind.String, string.Empty, false, string.Empty, default)) { IsRoot = true };

    internal void SetParent(KvNode? parent) => Parent = parent;

    internal List<KvNode> MutableChildren => _children;

    private static KvToken? Copy(KvToken? t) =>
        t is null ? null : new KvToken(t.Kind, t.Text, t.Quoted, t.LeadingTrivia, t.Position, t.Unterminated);

    public override string ToString() => Kind switch
    {
        KvNodeKind.Pair => $"\"{Key}\" \"{Value}\"",
        KvNodeKind.Block => $"\"{Key}\" {{ {_children.Count} }}",
        _ => $"stray {KeyToken.RawText}",
    };
}
