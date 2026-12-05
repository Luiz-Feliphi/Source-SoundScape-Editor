using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Tests.KeyValues;

public class KvEditingTests
{
    private const string Text = "\"s\"\n{\n\t// the loop\n\t\"playlooping\"\n\t{\n\t\t\"wave\"\t\"a.wav\"\n\t}\n}\n";

    [Fact]
    public void ChangingAValueTouchesOnlyThatValue()
    {
        var doc = KvDocument.Parse(Text);
        doc.Entries[0].Find("playlooping")!.Find("wave")!.Value = "b.wav";
        Assert.Equal(Text.Replace("a.wav", "b.wav"), doc.ToText());
    }

    [Fact]
    public void InsertedPairMatchesSiblingIndentation()
    {
        var doc = KvDocument.Parse(Text);
        var loop = doc.Entries[0].Find("playlooping")!;
        loop.AddChild(KvNode.NewPair("volume", "0.5"));
        Assert.Equal(
            "\"s\"\n{\n\t// the loop\n\t\"playlooping\"\n\t{\n\t\t\"wave\"\t\"a.wav\"\n\t\t\"volume\"\t\"0.5\"\n\t}\n}\n",
            doc.ToText());
    }

    [Fact]
    public void InsertedBlockIsIndentedAndClosed()
    {
        var doc = KvDocument.Parse(Text);
        var block = KvNode.NewBlock("rndwave");
        block.AddChild(KvNode.NewPair("wave", "x.wav"));
        doc.Entries[0].AddChild(block);

        string expected = "\"s\"\n{\n\t// the loop\n\t\"playlooping\"\n\t{\n\t\t\"wave\"\t\"a.wav\"\n\t}\n" +
                          "\t\"rndwave\"\n\t{\n\t\t\"wave\"\t\"x.wav\"\n\t}\n}\n";
        Assert.Equal(expected, doc.ToText());
        Assert.Empty(KvDocument.Parse(doc.ToText()).Diagnostics);
    }

    [Fact]
    public void RemovingANodeTakesItsAttachedComment()
    {
        var doc = KvDocument.Parse(Text);
        var s = doc.Entries[0];
        Assert.True(s.RemoveChild(s.Find("playlooping")!));
        Assert.Equal("\"s\"\n{\n}\n", doc.ToText());
    }

    [Fact]
    public void RemovingKeepsCommentsSeparatedByABlankLine()
    {
        const string text = "\"s\"\n{\n\t// section\n\n\t\"a\"\t\"1\"\n\t\"b\"\t\"2\"\n}\n";
        var doc = KvDocument.Parse(text);
        doc.Entries[0].RemoveChild(doc.Entries[0].Find("a")!);
        Assert.Contains("// section", doc.ToText());
        Assert.DoesNotContain("\"a\"", doc.ToText());
        Assert.Empty(KvDocument.Parse(doc.ToText()).Diagnostics);
    }

    [Fact]
    public void MovingANodeKeepsItsComment()
    {
        const string text = "\"s\"\n{\n\t// first\n\t\"a\"\t\"1\"\n\t\"b\"\t\"2\"\n}\n";
        var doc = KvDocument.Parse(text);
        var s = doc.Entries[0];
        s.MoveChild(s.Find("a")!, 1);
        Assert.Equal("\"s\"\n{\n\t\"b\"\t\"2\"\n\t// first\n\t\"a\"\t\"1\"\n}\n", doc.ToText());
    }

    [Fact]
    public void CloneIntoDeeperLevelIsReindented()
    {
        var doc = KvDocument.Parse("\"a\"\n{\n\t\"x\"\t\"1\"\n}\n\"b\"\n{\n\t\"inner\"\n\t{\n\t}\n}\n");
        var copy = doc.Entries[0].Clone();
        doc.Entries[1].Find("inner")!.AddChild(copy);
        Assert.Contains("\t\t\"a\"\n\t\t{\n\t\t\t\"x\"\t\"1\"\n\t\t}\n", doc.ToText());
        Assert.Empty(KvDocument.Parse(doc.ToText()).Diagnostics);
    }

    [Fact]
    public void AddingToAnEmptyDocument()
    {
        var doc = KvDocument.Empty();
        var s = KvNode.NewBlock("new_soundscape");
        doc.Root.AddChild(s);
        s.AddChild(KvNode.NewPair("dsp", "1"));
        doc.Root.AddChild(KvNode.NewBlock("second"));
        var reparsed = KvDocument.Parse(doc.ToText());
        Assert.Empty(reparsed.Diagnostics);
        Assert.Equal(new[] { "new_soundscape", "second" }, reparsed.Entries.Select(e => e.Key));
        Assert.StartsWith("\"new_soundscape\"\n{\n\t\"dsp\"\t\"1\"\n}", doc.ToText());
    }

    [Fact]
    public void FollowsCrLfOfTheDocument()
    {
        var doc = KvDocument.Parse("\"s\"\r\n{\r\n\t\"a\"\t\"1\"\r\n}\r\n");
        doc.Entries[0].AddChild(KvNode.NewPair("b", "2"));
        Assert.Equal("\"s\"\r\n{\r\n\t\"a\"\t\"1\"\r\n\t\"b\"\t\"2\"\r\n}\r\n", doc.ToText());
    }

    [Fact]
    public void OffsetOf_points_at_the_key_text_in_the_current_output()
    {
        var doc = KvDocument.Parse("// c\n\"a\"\n{\n\tb \"1\"\n\t\"c\" \"2\"\n}\n");
        var a = doc.Root.Children.Single(n => n.IsBlock);
        var b = a.Find("b")!;
        var c = a.Find("c")!;
        string text = doc.ToText();
        Assert.Equal("a", text.Substring(doc.OffsetOf(a), 1));
        Assert.Equal("b", text.Substring(doc.OffsetOf(b), 1));
        Assert.Equal("c", text.Substring(doc.OffsetOf(c), 1));

        // After an edit the token positions are stale, but the offset follows the new text.
        a.InsertChild(0, KvNode.NewPair("inserted", "value"));
        text = doc.ToText();
        Assert.Equal("c", text.Substring(doc.OffsetOf(c), 1));
        Assert.Equal(-1, doc.OffsetOf(KvNode.NewPair("x", "y")));
    }
}
