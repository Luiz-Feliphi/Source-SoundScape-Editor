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

    /// <summary>The standard room types of <c>scripts/dsp_presets.txt</c> that soundscapes commonly use.</summary>
    private static readonly (string Id, string Name)[] DspPresets =
    {
        ("0", "Off"), ("1", "Generic"), ("2", "Metal small"), ("3", "Metal medium"), ("4", "Metal large"), ("5", "Tunnel small"),
        ("6", "Tunnel medium"), ("7", "Tunnel large"), ("8", "Chamber small"), ("9", "Chamber medium"), ("10", "Chamber large"),
        ("11", "Bright small"), ("12", "Bright medium"), ("13", "Bright large"), ("14", "Water 1"), ("15", "Water 2"),
        ("16", "Water 3"), ("17", "Concrete small"), ("18", "Concrete medium"), ("19", "Concrete large"), ("20", "Big 1"),
        ("21", "Big 2"), ("22", "Big 3"), ("23", "Cavern small"), ("24", "Cavern medium"), ("25", "Cavern large"),
    };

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
    /// <param name="waves">Sound paths (relative to <c>sound/</c>) matching a search text.</param>
    /// <param name="soundscapes">Names of the known soundscapes.</param>
    public static IReadOnlyList<Suggestion> Suggest(CompletionContext context, Func<string, IEnumerable<string>> waves, IEnumerable<string> soundscapes)
    {
        string parent = context.Blocks.Count == 0 ? string.Empty : context.Blocks[^1].ToLowerInvariant();
        if (context.Key is null)
        {
            return Filter(KeySuggestions(context.Blocks.Count, parent), context.Prefix);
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

        IEnumerable<Suggestion> values = key switch
        {
            Keys.Name when parent == Keys.PlaySoundscape => soundscapes.Select(n => Value(n, "Soundscape from the open files")),
            Keys.SoundLevel => SoundLevels.Named.Select(l => Value(l.Name, $"{l.Level} dB")),
            Keys.Dsp or Keys.DspPlayer => DspPresets.Select(p => new Suggestion($"{p.Id} · {p.Name}", p.Id, "DSP room preset")),
            Keys.Position when parent == Keys.PlayRandom => Positions().Prepend(Value("random", "A new random direction for every shot")),
            Keys.Position or Keys.PositionOverride or Keys.AmbientPositionOverride => Positions(),
            Keys.Volume => new[] { Value("1", "Full volume"), Value("0.5", "Half volume"), Value("0.4,0.8", "Random between two values") },
            Keys.Pitch => new[] { Value("100", "Original pitch"), Value("95,105", "Slight random variation") },
            Keys.Time => new[] { Value("10,30", "Seconds between shots"), Value("5,10", "Seconds between shots") },
            Keys.Attenuation => new[] { Value("0.8", "ATTN_NORM"), Value("1", "Falls off faster"), Value("0", "No attenuation") },
            Keys.SuppressOnRestore => new[] { Value("1", "Do not replay after loading a save"), Value("0", "Default") },
            _ => Array.Empty<Suggestion>(),
        };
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

    private static IEnumerable<Suggestion> KeySuggestions(int depth, string parent)
    {
        if (depth == 0)
        {
            return new[] { new Suggestion("soundscape", "\"$0\"\n{\n\t\"dsp\"\t\"1\"\n}", "Snippet: a new soundscape") };
        }

        if (depth == 1)
        {
            return new[]
            {
                new Suggestion(Keys.PlayLooping, "\"playlooping\"\n{\n\t\"volume\"\t\"0.5\"\n\t\"pitch\"\t\"100\"\n\t\"wave\"\t\"$0\"\n}", "Snippet: a sound that loops"),
                new Suggestion(Keys.PlayRandom, "\"playrandom\"\n{\n\t\"time\"\t\"10,30\"\n\t\"volume\"\t\"0.4,0.8\"\n\t\"pitch\"\t\"100\"\n\t\"rndwave\"\n\t{\n\t\t\"wave\"\t\"$0\"\n\t}\n}", "Snippet: random sounds at intervals"),
                new Suggestion(Keys.PlaySoundscape, "\"playsoundscape\"\n{\n\t\"name\"\t\"$0\"\n\t\"volume\"\t\"1\"\n}", "Snippet: include another soundscape"),
                Pair(Keys.Dsp, "1", "Room effect preset"),
                Pair(Keys.DspPlayer, "1", "DSP preset for player sounds"),
                Pair(Keys.DspVolume, "1", "dsp_volume while active"),
                Pair(Keys.SoundMixer, string.Empty, "Sound mixer group set"),
            };
        }

        return parent switch
        {
            Keys.PlayLooping => new[]
            {
                Pair(Keys.Wave, string.Empty, "Sound file"), Pair(Keys.Volume, "0.5", "0 to 1"), Pair(Keys.Pitch, "100", "100 is the original"),
                Pair(Keys.SoundLevel, "SNDLVL_NORM", "How far it carries"), Pair(Keys.Position, "0", "env_soundscape position 0–7"),
                Pair(Keys.Attenuation, "0.8", "Older alternative to soundlevel"), Pair(Keys.SuppressOnRestore, "1", "Skip after loading a save"),
            },
            Keys.PlayRandom => new[]
            {
                Pair(Keys.Time, "10,30", "Seconds between shots"), Pair(Keys.Volume, "0.4,0.8", "0 to 1"), Pair(Keys.Pitch, "100", "100 is the original"),
                new Suggestion(Keys.RndWave, "\"rndwave\"\n{\n\t\"wave\"\t\"$0\"\n}", "Snippet: the list of waves to pick from"),
                Pair(Keys.SoundLevel, "SNDLVL_NORM", "How far it carries"), Pair(Keys.Position, "random", "random or 0–7"),
                Pair(Keys.Attenuation, "0.8", "Older alternative to soundlevel"), Pair(Keys.SuppressOnRestore, "1", "Skip after loading a save"),
            },
            Keys.RndWave => new[] { Pair(Keys.Wave, string.Empty, "One of the possible sounds") },
            Keys.PlaySoundscape => new[]
            {
                Pair(Keys.Name, string.Empty, "Soundscape to include"), Pair(Keys.Volume, "1", "Multiplies the volumes inside"),
                Pair(Keys.Position, "0", "Offset added to positions"), Pair(Keys.PositionOverride, "0", "Force one position"),
                Pair(Keys.AmbientPositionOverride, "0", "Position for ambient sounds"),
            },
            _ => Array.Empty<Suggestion>(),
        };
    }

    private static Suggestion Pair(string key, string value, string description) =>
        new(key, $"\"{key}\"\t\"{value}$0\"", description);

    private static Suggestion Value(string value, string description) => new(value, value, description);

    private static IEnumerable<Suggestion> Positions() => Enumerable.Range(0, 8).Select(i => Value(i.ToString(), "env_soundscape position"));

    private static List<Suggestion> Filter(IEnumerable<Suggestion> items, string prefix) => items
        .Where(s => s.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(s => s.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        .ToList();

    private static bool EndsToken(char c, bool quoted) =>
        c is '\r' or '\n' || (quoted ? c == '"' : char.IsWhiteSpace(c) || c is '{' or '}' or '"');

    private static bool SameLine(string text, int from, int to) => text.AsSpan(from, Math.Max(0, to - from)).IndexOf('\n') < 0;
}
