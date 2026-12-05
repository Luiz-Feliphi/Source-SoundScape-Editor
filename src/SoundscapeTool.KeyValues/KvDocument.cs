using System.Text;

namespace SoundscapeTool.KeyValues;

/// <summary>
/// A lossless KeyValues document. <see cref="ToText"/> returns the original text byte-for-byte until something is
/// edited, and edits only touch the tokens they change.
/// </summary>
public sealed class KvDocument
{
    private KvDocument(KvNode root, IReadOnlyList<KvDiagnostic> diagnostics)
    {
        Root = root;
        Diagnostics = diagnostics;
    }

    /// <summary>Synthetic root block; its children are the top-level entries.</summary>
    public KvNode Root { get; }

    public IReadOnlyList<KvNode> Entries => Root.Children;

    /// <summary>Syntax problems found while parsing. Parsing never throws; it recovers and keeps every character.</summary>
    public IReadOnlyList<KvDiagnostic> Diagnostics { get; }

    public bool HasErrors => Diagnostics.Any(d => d.Severity == KvSeverity.Error);

    public static KvDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lexer = new KvLexer(text);
        var tokens = lexer.Tokenize();
        var parser = new KvParser(tokens);
        var root = parser.ParseDocument();
        var diagnostics = lexer.Diagnostics.Concat(parser.Diagnostics).OrderBy(d => d.Position.Offset).ToList();
        return new KvDocument(root, diagnostics);
    }

    public static KvDocument Empty() => Parse(string.Empty);

    public string ToText()
    {
        var sb = new StringBuilder();
        KvWriter.Write(Root, sb);
        return sb.ToString();
    }

    /// <summary>
    /// Where a node's key starts in the current <see cref="ToText"/> output (token positions are only valid until the
    /// tree is edited); -1 when the node is not in this document.
    /// </summary>
    public int OffsetOf(KvNode node)
    {
        int found = -1;
        KvWriter.Write(Root, new StringBuilder(), (n, offset) =>
        {
            if (found < 0 && ReferenceEquals(n, node))
            {
                found = offset;
            }
        });
        return found;
    }

    /// <summary>All nodes in document order (depth-first).</summary>
    public IEnumerable<KvNode> Descendants() => Walk(Root);

    private static IEnumerable<KvNode> Walk(KvNode node)
    {
        foreach (var child in node.Children)
        {
            yield return child;
            foreach (var d in Walk(child))
            {
                yield return d;
            }
        }
    }

    public override string ToString() => ToText();
}
