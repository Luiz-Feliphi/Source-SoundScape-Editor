using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;

namespace SoundscapeTool.Core.Editing;

/// <summary>What is being typed at a position of a soundscape script.</summary>
/// <param name="Blocks">Names of the enclosing blocks, outermost first.</param>
/// <param name="Key">The key whose value is being typed, or null when a key is being typed.</param>
/// <param name="Start">Where the text to be replaced begins (the opening quote of a key; the content of a value).</param>
/// <param name="Prefix">What was typed so far, without quotes.</param>
public sealed record CompletionContext(IReadOnlyList<string> Blocks, string? Key, int Start, string Prefix, bool Quoted);

/// <summary>A suggestion. <paramref name="Insert"/> replaces the context's range; <c>$0</c> marks where the caret ends up.</summary>
public sealed record Suggestion(string Label, string Insert, string Description);

/// <summary>Context-aware completion, snippets and block ranges for soundscape scripts.</summary>
public static class ScriptCompletion
{
    public const int MaxSuggestions = 200;

    /// <summary>The context at <paramref name="offset"/>, or null inside a comment.</summary>
    public static CompletionContext? Analyze(string text, int offset)
    {
        var blocks = new List<string>();
        string? key = null;
        int keyEnd = 0;
        int i = 0;
        while (i < offset)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                int newline = text.IndexOf('\n', i);
                if (newline < 0 || newline >= offset)
                {
                    return null;
                }

                i = newline;
            }
            else if (c == '{')
            {
                blocks.Add(key ?? string.Empty);
                key = null;
                i++;
            }
            else if (c == '}')
            {
                if (blocks.Count > 0)
                {
                    blocks.RemoveAt(blocks.Count - 1);
                }

                key = null;
                i++;
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else
            {
                bool quoted = c == '"';
                int content = quoted ? i + 1 : i;
                int end = content;
                while (end < text.Length && !EndsToken(text[end], quoted))
                {
                    end++;
                }

                bool isValue = key is not null && SameLine(text, keyEnd, i);
                bool closed = quoted && end < text.Length && text[end] == '"';
                if (offset >= content && offset <= end)
                {
                    return new CompletionContext(blocks, isValue ? key : null, isValue ? content : i, text[content..offset], quoted);
                }

                int next = closed ? end + 1 : end;
                if (isValue)
                {
                    key = null;
                }
                else
                {
                    key = text[content..end];
                    keyEnd = next;
                }

                i = Math.Max(next, i + 1);
            }
        }

        bool valueNext = key is not null && SameLine(text, keyEnd, offset);
        return new CompletionContext(blocks, valueNext ? key : null, offset, string.Empty, false);
    }

    /// <param name="context">Where the caret is.</param>
    /// <param name="catalog">Snippets and values (built-in plus the community's JSON files).</param>
    /// <param name="waves">Sound paths (relative to <c>sound/</c>) matching a search text.</param>
    /// <param name="soundscapes">Names of the known soundscapes.</param>
    public static IReadOnlyList<Suggestion> Suggest(CompletionContext context, SnippetCatalog catalog, Func<string, IEnumerable<string>> waves, IEnumerable<string> soundscapes)
    {
        string parent = context.Blocks.Count == 0 ? string.Empty : context.Blocks[^1].ToLowerInvariant();
        string scope = context.Blocks.Count switch
        {
            0 => SnippetCatalog.FileScope,
            1 => SnippetCatalog.SoundscapeScope,
            _ => parent,
        };
        if (context.Key is null)
        {
            return Filter(catalog.ForScope(scope), context.Prefix);
        }

        string key = context.Key.ToLowerInvariant();
        if (key == Keys.Wave)
        {
            // Sound characters such as ")" or "*" stay in front of the chosen path.
            string rest = SoundChars.Skip(context.Prefix);
            string chars = context.Prefix[..(context.Prefix.Length - rest.Length)];
            return waves(rest.Replace('\\', '/')).Take(MaxSuggestions)
                .Select(w => new Suggestion(w, chars + w, "Sound file from the selected game")).ToList();
        }

        // Names of the loaded soundscapes can only come from the open files; the rest comes from the catalog.
        var values = catalog.ForValue(key, scope == SnippetCatalog.SoundscapeScope ? scope : parent);
        if (key == Keys.Name && parent == Keys.PlaySoundscape)
        {
            values = values.Concat(soundscapes.Select(n => new Suggestion(n, n, "Soundscape from the open files")));
        }

        return Filter(values, context.Prefix);
    }

    /// <summary>Offsets of every matched <c>{ }</c> pair that spans more than one line, ordered by opening brace.</summary>
    public static IReadOnlyList<(int Start, int End)> Blocks(string text)
    {
        var open = new Stack<int>();
        var result = new List<(int Start, int End)>();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == '\n')
            {
                quoted = false;
            }
            else if (!quoted && c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                int newline = text.IndexOf('\n', i);
                i = newline < 0 ? text.Length : newline;
            }
            else if (!quoted && c == '{')
            {
                open.Push(i);
            }
            else if (!quoted && c == '}' && open.Count > 0)
            {
                int start = open.Pop();
                if (!SameLine(text, start, i))
                {
                    result.Add((start, i + 1));
                }
            }
        }

        result.Sort((a, b) => a.Start.CompareTo(b.Start));
        return result;
    }

    private static List<Suggestion> Filter(IEnumerable<Suggestion> items, string prefix) => items
        .Where(s => s.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(s => s.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        .ToList();

    private static bool EndsToken(char c, bool quoted) =>
        c is '\r' or '\n' || (quoted ? c == '"' : char.IsWhiteSpace(c) || c is '{' or '}' or '"');

    private static bool SameLine(string text, int from, int to) => text.AsSpan(from, Math.Max(0, to - from)).IndexOf('\n') < 0;
}
