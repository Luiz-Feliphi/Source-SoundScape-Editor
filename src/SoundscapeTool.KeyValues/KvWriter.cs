using System.Text;

namespace SoundscapeTool.KeyValues;

/// <summary>Writes a tree back to text by emitting every token with its leading trivia.</summary>
internal static class KvWriter
{
    /// <param name="onKey">Called with each node and the offset of its key text (after trivia and the opening quote).</param>
    public static void Write(KvNode node, StringBuilder sb, Action<KvNode, int>? onKey = null)
    {
        if (node.IsRoot)
        {
            foreach (var child in node.Children)
            {
                Write(child, sb, onKey);
            }

            Emit(node.CloseBrace, sb);
            return;
        }

        onKey?.Invoke(node, sb.Length + node.KeyToken.LeadingTrivia.Length + (node.KeyToken.Quoted ? 1 : 0));
        Emit(node.KeyToken, sb);
        Emit(node.Conditional, sb);
        if (node.Kind == KvNodeKind.Block)
        {
            Emit(node.OpenBrace, sb);
            foreach (var child in node.Children)
            {
                Write(child, sb, onKey);
            }

            Emit(node.CloseBrace, sb);
        }
        else
        {
            Emit(node.ValueToken, sb);
        }

        Emit(node.TrailingConditional, sb);
    }

    private static void Emit(KvToken? token, StringBuilder sb)
    {
        if (token is null)
        {
            return;
        }

        sb.Append(token.LeadingTrivia).Append(token.RawText);
    }
}
