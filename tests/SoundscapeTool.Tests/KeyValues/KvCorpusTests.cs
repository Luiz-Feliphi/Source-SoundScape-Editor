using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Tests.KeyValues;

public class KvCorpusTests
{
    [Fact]
    public void CorpusIsPresent()
    {
        Assert.Equal(92, Corpus.Files.Count());
    }

    [Theory]
    [MemberData(nameof(Corpus.FileNames), MemberType = typeof(Corpus))]
    public void RoundTripsByteForByte(string fileName)
    {
        string text = Corpus.Read(fileName);
        var doc = KvDocument.Parse(text);
        Assert.Equal(text, doc.ToText());
    }

    [Theory]
    [MemberData(nameof(Corpus.FileNames), MemberType = typeof(Corpus))]
    public void ParsesWithoutSyntaxErrors(string fileName)
    {
        var doc = KvDocument.Parse(Corpus.Read(fileName));
        Assert.Empty(doc.Diagnostics.Where(d => d.Severity == KvSeverity.Error));
    }

    [Theory]
    [MemberData(nameof(Corpus.FileNames), MemberType = typeof(Corpus))]
    public void CanonicalFormattingPreservesStructure(string fileName)
    {
        var original = KvDocument.Parse(Corpus.Read(fileName));
        string formatted = KvFormatter.Format(original);
        var reparsed = KvDocument.Parse(formatted);

        Assert.Empty(reparsed.Diagnostics.Where(d => d.Severity == KvSeverity.Error));
        Assert.Equal(Shape(original.Root), Shape(reparsed.Root));
        Assert.Equal(CommentCount(Corpus.Read(fileName)), CommentCount(formatted));
    }

    [Fact]
    public void DuplicateKeysAreNeverMerged()
    {
        // Counts taken with an independent tokenizer over the same files (see docs/reverse-engineering/soundscape-editor.md).
        var counts = new Dictionary<string, int>();
        foreach (var file in Corpus.Files)
        {
            var doc = KvDocument.Parse(File.ReadAllText(file));
            foreach (var node in doc.Descendants().Where(n => n.IsPair && n.Parent is { IsRoot: false }))
            {
                string parent = node.Parent!.Depth == 0 ? "<entry>" : node.Parent.Key.ToLowerInvariant();
                string key = parent + "/" + node.Key.ToLowerInvariant();
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }

        Assert.Equal(3589, counts["rndwave/wave"]);
        Assert.Equal(1155, counts["playlooping/wave"]);
        Assert.Equal(1158, counts["playlooping/volume"]);
        Assert.Equal(902, counts["playsoundscape/name"]);
        Assert.Equal(659, counts["<entry>/dsp"]);
        Assert.Equal(335, counts["playsoundscape/positionoverride"]);
        Assert.Equal(12, counts["playsoundscape/ambientpositionoverride"]);
    }

    private static string Shape(KvNode node)
    {
        var sb = new System.Text.StringBuilder();
        Append(node, sb);
        return sb.ToString();

        static void Append(KvNode n, System.Text.StringBuilder sb)
        {
            foreach (var c in n.Children)
            {
                sb.Append(c.Kind).Append('|').Append(c.Key).Append('|').Append(c.Value).Append('|')
                  .Append(c.Conditional?.Text).Append('|').Append(c.TrailingConditional?.Text).Append('\n');
                if (c.IsBlock)
                {
                    sb.Append("{\n");
                    Append(c, sb);
                    sb.Append("}\n");
                }
            }
        }
    }

    private static int CommentCount(string text)
    {
        // Comments outside quoted strings.
        int count = 0;
        bool inQuote = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                inQuote = !inQuote;
            }
            else if (!inQuote && c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                count++;
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }
            }
        }

        return count;
    }
}
