using System.Text;

namespace SoundscapeTool.KeyValues;

/// <summary>
/// Keeps edited documents tidy: inserted nodes take the indentation and newline style of their neighbours,
/// and removed nodes take only the comments that belong to them.
/// </summary>
internal static class KvLayout
{
    public static void PrepareForInsert(KvNode parent, KvNode child, int index)
    {
        string nl = DetectNewline(parent);
        string unit = DetectIndentUnit(parent);
        string parentIndent = IndentForBlock(parent, unit);
        string indent = SiblingIndent(parent, index) ?? (parent.IsRoot ? string.Empty : parentIndent + unit);

        string oldIndent = LastLineIndent(child.KeyToken.LeadingTrivia) ?? string.Empty;
        ReindentSubtree(child, oldIndent, indent);

        bool firstInEmptyDocument = parent.IsRoot && parent.Children.Count == 0 && parent.CloseBrace?.LeadingTrivia.Length is null or 0;
        string separator = parent.IsRoot && !firstInEmptyDocument ? nl + nl : nl;
        string comments = CommentLines(child.KeyToken.LeadingTrivia, indent, nl);
        child.KeyToken.LeadingTrivia = firstInEmptyDocument && comments.Length == 0
            ? string.Empty
            : separator + comments + indent;

        EnsureBraces(child, indent, nl);

        if (!parent.IsRoot && parent.CloseBrace is { } close && !close.LeadingTrivia.Contains('\n'))
        {
            close.LeadingTrivia = nl + parentIndent;
        }

        if (!parent.IsRoot && parent.OpenBrace is { } open && open.LeadingTrivia.Length == 0)
        {
            open.LeadingTrivia = nl + parentIndent;
        }

        if (parent.IsRoot && parent.CloseBrace is { } eof && eof.LeadingTrivia.Length == 0 && !firstInEmptyDocument)
        {
            eof.LeadingTrivia = nl;
        }
    }

    public static void PrepareForRemove(KvNode parent, int index)
    {
        var child = parent.Children[index];
        string trivia = child.KeyToken.LeadingTrivia;
        int split = DetachedLength(trivia);
        if (split <= 0)
        {
            return;
        }

        string detached = trivia[..split];
        child.KeyToken.LeadingTrivia = trivia[split..];
        if (!detached.Contains("//"))
        {
            return;
        }

        KvToken? next = index + 1 < parent.Children.Count ? parent.Children[index + 1].KeyToken : parent.CloseBrace;
        if (next is not null)
        {
            next.LeadingTrivia = detached + next.LeadingTrivia;
        }
    }

    /// <summary>Length of the part of the trivia that is separated from the node by a blank line.</summary>
    private static int DetachedLength(string trivia)
    {
        // Find the last blank line; everything up to and including it is detached.
        int lineStart = 0;
        int detachedEnd = 0;
        for (int i = 0; i < trivia.Length; i++)
        {
            if (trivia[i] != '\n')
            {
                continue;
            }

            string line = trivia[lineStart..i];
            if (lineStart > 0 && line.Trim().Length == 0)
            {
                detachedEnd = i + 1;
            }

            lineStart = i + 1;
        }

        return detachedEnd;
    }

    private static void EnsureBraces(KvNode node, string indent, string nl)
    {
        if (node.ValueToken is { LeadingTrivia.Length: 0 } value)
        {
            value.LeadingTrivia = "\t";
        }

        if (node.Kind != KvNodeKind.Block)
        {
            return;
        }

        if (node.OpenBrace is { } open && !open.LeadingTrivia.Contains('\n'))
        {
            open.LeadingTrivia = nl + indent;
        }

        if (node.CloseBrace is { } close && !close.LeadingTrivia.Contains('\n'))
        {
            close.LeadingTrivia = nl + indent;
        }
    }

    private static string CommentLines(string trivia, string indent, string nl)
    {
        if (!trivia.Contains("//"))
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var raw in trivia.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 0)
            {
                sb.Append(indent).Append(line).Append(nl);
            }
        }

        return sb.ToString();
    }

    private static void ReindentSubtree(KvNode node, string oldIndent, string newIndent)
    {
        if (oldIndent == newIndent)
        {
            return;
        }

        foreach (var token in Tokens(node, includeKey: false))
        {
            token.LeadingTrivia = Reindent(token.LeadingTrivia, oldIndent, newIndent);
        }
    }

    private static string Reindent(string trivia, string oldIndent, string newIndent)
    {
        if (!trivia.Contains('\n'))
        {
            return trivia;
        }

        var lines = trivia.Split('\n');
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            bool last = i == lines.Length - 1;
            string body = line.TrimEnd('\r');
            string cr = line.Length != body.Length ? "\r" : string.Empty;
            if (!last && body.Trim().Length == 0)
            {
                lines[i] = cr; // keep blank lines free of trailing whitespace
                continue;
            }

            lines[i] = (body.StartsWith(oldIndent, StringComparison.Ordinal) ? newIndent + body[oldIndent.Length..] : newIndent + body.TrimStart()) + cr;
        }

        return string.Join('\n', lines);
    }

    private static IEnumerable<KvToken> Tokens(KvNode node, bool includeKey)
    {
        if (includeKey)
        {
            yield return node.KeyToken;
        }

        foreach (var t in new[] { node.Conditional, node.ValueToken, node.OpenBrace })
        {
            if (t is not null)
            {
                yield return t;
            }
        }

        foreach (var child in node.Children)
        {
            foreach (var t in Tokens(child, includeKey: true))
            {
                yield return t;
            }
        }

        foreach (var t in new[] { node.CloseBrace, node.TrailingConditional })
        {
            if (t is not null)
            {
                yield return t;
            }
        }
    }

    private static string? SiblingIndent(KvNode parent, int index)
    {
        var siblings = parent.Children.Where(c => c.Kind != KvNodeKind.Stray).ToList();
        if (siblings.Count == 0)
        {
            return null;
        }

        // Prefer the node that will follow the insertion point, then the one before it.
        var ordered = parent.Children.Skip(index).Concat(parent.Children.Take(index).Reverse());
        foreach (var sibling in ordered)
        {
            if (sibling.Kind != KvNodeKind.Stray && LastLineIndent(sibling.KeyToken.LeadingTrivia) is { } indent)
            {
                return indent;
            }
        }

        return null;
    }

    private static string IndentForBlock(KvNode block, string unit)
    {
        if (block.IsRoot)
        {
            return string.Empty;
        }

        return LastLineIndent(block.KeyToken.LeadingTrivia) ?? string.Concat(Enumerable.Repeat(unit, block.Depth));
    }

    /// <summary>The whitespace after the last newline, or null if the trivia has no newline.</summary>
    private static string? LastLineIndent(string trivia)
    {
        int nl = trivia.LastIndexOf('\n');
        if (nl < 0)
        {
            return null;
        }

        string tail = trivia[(nl + 1)..];
        return tail.Trim().Length == 0 ? tail : null;
    }

    private static KvNode RootOf(KvNode node)
    {
        var n = node;
        while (n.Parent is not null)
        {
            n = n.Parent;
        }

        return n;
    }

    private static string DetectNewline(KvNode anyNode)
    {
        foreach (var token in Tokens(RootOf(anyNode), includeKey: true))
        {
            int i = token.LeadingTrivia.IndexOf('\n');
            if (i >= 0)
            {
                return i > 0 && token.LeadingTrivia[i - 1] == '\r' ? "\r\n" : "\n";
            }
        }

        return "\n";
    }

    private static string DetectIndentUnit(KvNode anyNode)
    {
        foreach (var token in Tokens(RootOf(anyNode), includeKey: true))
        {
            if (LastLineIndent(token.LeadingTrivia) is { Length: > 0 } indent)
            {
                return indent.StartsWith('\t') ? "\t" : indent.Length >= 4 ? "    " : indent;
            }
        }

        return "\t";
    }
}
