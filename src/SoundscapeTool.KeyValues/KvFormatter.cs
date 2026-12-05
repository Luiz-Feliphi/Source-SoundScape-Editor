using System.Text;

namespace SoundscapeTool.KeyValues;

/// <summary>
/// Canonical formatting: tab indentation, quoted keys and values aligned with a tab, braces on their own lines.
/// Comments are kept (re-indented); duplicate keys, order and conditionals are untouched.
/// </summary>
public static class KvFormatter
{
    public static string Format(KvDocument document, string newline = "\n")
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach (var node in document.Entries)
        {
            if (!first)
            {
                sb.Append(newline);
            }

            WriteNode(node, 0, sb, newline);
            first = false;
        }

        AppendComments(document.Root.CloseBrace?.LeadingTrivia, string.Empty, sb, newline, includeFirstLine: !EndsWithPair(document.Root));
        return sb.ToString();
    }

    private static void WriteNode(KvNode node, int depth, StringBuilder sb, string nl)
    {
        string indent = new('\t', depth);
        AppendComments(node.KeyToken.LeadingTrivia, indent, sb, nl, includeFirstLine: !FollowsPair(node));
        // Comments between the key and its value or block (rare) are kept on their own lines before the entry.
        AppendComments(node.Conditional?.LeadingTrivia, indent, sb, nl, includeFirstLine: true);
        AppendComments(node.ValueToken?.LeadingTrivia, indent, sb, nl, includeFirstLine: true);
        AppendComments(node.OpenBrace?.LeadingTrivia, indent, sb, nl, includeFirstLine: true);

        if (node.Kind == KvNodeKind.Stray)
        {
            sb.Append(indent).Append("// (stray) ").Append(node.KeyToken.RawText).Append(nl);
            return;
        }

        sb.Append(indent).Append(Quote(node.Key));
        if (node.Conditional is { } cond)
        {
            sb.Append(' ').Append(cond.RawText);
        }

        if (node.Kind == KvNodeKind.Pair)
        {
            if (node.ValueToken is { } value)
            {
                sb.Append('\t').Append(Quote(value.Text));
            }

            if (node.TrailingConditional is { } tc)
            {
                sb.Append(' ').Append(tc.RawText);
            }

            AppendTrailingComment(node, sb);
            sb.Append(nl);
            return;
        }

        sb.Append(nl).Append(indent).Append('{').Append(nl);
        foreach (var child in node.Children)
        {
            WriteNode(child, depth + 1, sb, nl);
        }

        AppendComments(node.CloseBrace?.LeadingTrivia, indent + "\t", sb, nl, includeFirstLine: !EndsWithPair(node));
        sb.Append(indent).Append('}');
        if (node.TrailingConditional is { } btc)
        {
            sb.Append(' ').Append(btc.RawText);
        }

        sb.Append(nl);
    }

    /// <summary>A comment on the same line as a value lives in the next token's trivia; keep it on that line.</summary>
    private static void AppendTrailingComment(KvNode node, StringBuilder sb)
    {
        string? nextTrivia = NextToken(node)?.LeadingTrivia;
        if (nextTrivia is null)
        {
            return;
        }

        int nl = nextTrivia.IndexOf('\n');
        string firstLine = nl < 0 ? nextTrivia : nextTrivia[..nl];
        int c = firstLine.IndexOf("//", StringComparison.Ordinal);
        if (c >= 0)
        {
            sb.Append(' ').Append(firstLine[c..].TrimEnd('\r', ' ', '\t'));
        }
    }

    /// <summary>Whether the token before this node's key is a pair value (whose same-line comment was already written).</summary>
    private static bool FollowsPair(KvNode node)
    {
        var parent = node.Parent;
        if (parent is null)
        {
            return false;
        }

        int i = parent.IndexOf(node);
        return i > 0 && parent.Children[i - 1].Kind == KvNodeKind.Pair;
    }

    private static bool EndsWithPair(KvNode block) => block.Children.Count > 0 && block.Children[^1].Kind == KvNodeKind.Pair;

    private static KvToken? NextToken(KvNode node)
    {
        var parent = node.Parent;
        if (parent is null)
        {
            return null;
        }

        int i = parent.IndexOf(node);
        return i + 1 < parent.Children.Count ? parent.Children[i + 1].KeyToken : parent.CloseBrace;
    }

    private static void AppendComments(string? trivia, string indent, StringBuilder sb, string nl, bool includeFirstLine = false)
    {
        if (string.IsNullOrEmpty(trivia) || !trivia.Contains("//"))
        {
            return;
        }

        var lines = trivia.Split('\n');
        // The first line is the remainder of the previous token's line; a comment there was already
        // written as that token's trailing comment.
        for (int i = includeFirstLine ? 0 : 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith("//", StringComparison.Ordinal))
            {
                sb.Append(indent).Append(line).Append(nl);
            }
        }
    }

    private static string Quote(string s) => "\"" + s + "\"";
}
