using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Tests.KeyValues;

public class KvParserTests
{
    private const string Sample = """
        // header comment
        "ambient.sewer"
        {
        	"dsp"	"1"
        	"playrandom"
        	{
        		"time"	"10,20" // trailing
        		"rndwave"
        		{
        			"wave"	"ambient/a.wav"
        			"wave"	"ambient/b.wav"
        			"wave"	"ambient/c.wav"
        		}
        	}
        }
        """;

    [Theory]
    [InlineData("\"k\" ")] // keyed blocks: "k" { "k" { ...
    [InlineData("")]       // keyless blocks: { { { ...
    public void Very_deep_nesting_is_reported_without_overflowing_the_stack(string key)
    {
        // A binary file read as text (e.g. a .ssp zip) can hold this many '{' in a row.
        string text = string.Concat(Enumerable.Repeat(key + "{", 200_000));

        var doc = KvDocument.Parse(text);

        Assert.Equal(text, doc.ToText());
        Assert.Contains(doc.Diagnostics, d => d.Message.Contains("nested more than", StringComparison.Ordinal));
    }

    [Fact]
    public void KeepsRepeatedKeysInOrder()
    {
        var doc = KvDocument.Parse(Sample);
        var rndwave = doc.Entries[0].Find("playrandom")!.Find("rndwave")!;
        Assert.Equal(new[] { "ambient/a.wav", "ambient/b.wav", "ambient/c.wav" }, rndwave.FindAll("wave").Select(w => w.Value));
    }

    [Fact]
    public void KeyLookupIsCaseInsensitive()
    {
        var doc = KvDocument.Parse("\"A\" { \"DSP\" \"3\" }");
        Assert.Equal("3", doc.Entries[0].Find("dsp")!.Value);
    }

    [Theory]
    [InlineData("name \"port.Outside\"", "name", "port.Outside")]
    [InlineData("\"name\" port.Outside", "name", "port.Outside")]
    [InlineData("a b", "a", "b")]
    public void AcceptsUnquotedTokens(string text, string key, string value)
    {
        var doc = KvDocument.Parse(text);
        Assert.Equal(key, doc.Entries[0].Key);
        Assert.Equal(value, doc.Entries[0].Value);
        Assert.Equal(text, doc.ToText());
    }

    [Fact]
    public void QuotedStringsMayContainCommentMarkersAndBraces()
    {
        const string text = "\"k\" \"http://x/{y}\" // real comment";
        var doc = KvDocument.Parse(text);
        Assert.Equal("http://x/{y}", doc.Entries[0].Value);
        Assert.Equal(text, doc.ToText());
    }

    [Fact]
    public void ReadsConditionals()
    {
        const string text = "\"a\" \"1\" [$X360]\n\"b\" [$WIN32] { \"c\" \"2\" } [!$OSX]";
        var doc = KvDocument.Parse(text);
        Assert.Equal("$X360", doc.Entries[0].TrailingConditional!.Text);
        Assert.Equal("$WIN32", doc.Entries[1].Conditional!.Text);
        Assert.Equal("!$OSX", doc.Entries[1].TrailingConditional!.Text);
        Assert.Equal(text, doc.ToText());
    }

    [Fact]
    public void PreservesCrLfAndTabs()
    {
        const string text = "\"a\"\r\n{\r\n\t\"b\"\t\t\"c\"\r\n}\r\n";
        Assert.Equal(text, KvDocument.Parse(text).ToText());
    }

    [Fact]
    public void BackslashesAreLiteral()
    {
        const string text = "\"wave\" \"ambient\\water\\drip1.wav\"";
        Assert.Equal("ambient\\water\\drip1.wav", KvDocument.Parse(text).Entries[0].Value);
    }

    [Theory]
    [InlineData("\"a\" { \"b\" \"c\"", KvCodes.MissingCloseBrace)]
    [InlineData("\"a\" \"b\" }", KvCodes.UnexpectedCloseBrace)]
    [InlineData("\"a\" \"unterminated", KvCodes.UnterminatedString)]
    [InlineData("\"a\" { \"b\" }", KvCodes.MissingValue)]
    [InlineData("{ \"a\" \"b\" }", KvCodes.UnexpectedOpenBrace)]
    [InlineData("\"lonely\"", KvCodes.MissingValue)]
    public void MalformedInputIsReportedAndStillRoundTrips(string text, string code)
    {
        var doc = KvDocument.Parse(text);
        Assert.Contains(doc.Diagnostics, d => d.Code == code && d.Position.IsKnown);
        Assert.Equal(text, doc.ToText());
    }

    [Fact]
    public void DiagnosticsCarryLineAndColumn()
    {
        var doc = KvDocument.Parse("\"a\"\n{\n\t\"b\"\n}");
        var d = Assert.Single(doc.Diagnostics);
        Assert.Equal(KvCodes.MissingValue, d.Code);
        Assert.Equal(3, d.Position.Line);
        Assert.Equal(2, d.Position.Column);
    }

    [Fact]
    public void EmptyAndCommentOnlyDocuments()
    {
        Assert.Empty(KvDocument.Parse(string.Empty).Entries);
        var doc = KvDocument.Parse("// nothing here\n");
        Assert.Empty(doc.Entries);
        Assert.Equal("// nothing here\n", doc.ToText());
    }
}
