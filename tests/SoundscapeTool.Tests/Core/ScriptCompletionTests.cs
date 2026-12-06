using SoundscapeTool.Core.Editing;

namespace SoundscapeTool.Tests.Core;

public class ScriptCompletionTests
{
    // '|' marks the caret.
    private static CompletionContext? At(string marked) =>
        ScriptCompletion.Analyze(marked.Replace("|", string.Empty), marked.IndexOf('|'));

    private static IReadOnlyList<Suggestion> Suggest(string marked) => ScriptCompletion.Suggest(
        At(marked)!, q => new[] { "ambient/water/wave1.wav" }.Where(w => w.Contains(q)), new[] { "test.one" });

    private static IEnumerable<string> Labels(string marked) => Suggest(marked).Select(s => s.Label);

    [Fact]
    public void Keys_depend_on_the_enclosing_block()
    {
        Assert.Equal(new[] { "soundscape" }, Labels("|"));
        Assert.Contains("playrandom", Labels("\"a\"\n{\n\t\"pla|\"\n}"));
        Assert.Contains("rndwave", Labels("\"a\"\n{\n\t\"playrandom\"\n\t{\n\t\t|\n\t}\n}"));
        Assert.Equal(new[] { "wave" }, Labels("\"a\" { \"playrandom\" { \"rndwave\" {\n|"));
        Assert.DoesNotContain("rndwave", Labels("\"a\" { \"playlooping\" {\n|"));
    }

    [Fact]
    public void Values_depend_on_the_key()
    {
        Assert.Equal(new[] { "ambient/water/wave1.wav" }, Labels("\"a\" { \"playlooping\" {\n\"wave\" \"water|\" } }"));
        Assert.Contains("SNDLVL_140dB", Labels("\"a\" { \"playlooping\" {\n\"soundlevel\" \"140|"));
        Assert.Equal(new[] { "test.one" }, Labels("\"a\" { \"playsoundscape\" {\n\"name\" |"));
        Assert.Contains("random", Labels("\"a\" { \"playrandom\" {\n\"position\" \"|\""));
    }

    [Fact]
    public void Wave_prefix_characters_are_kept() =>
        Assert.Equal(")ambient/water/wave1.wav", Suggest("\"a\" { \"playlooping\" {\n\"wave\" \")amb|\"").Single().Insert);

    [Fact]
    public void Nothing_is_suggested_inside_a_comment() => Assert.Null(At("\"a\" { // play|"));

    [Fact]
    public void Blocks_ignore_braces_in_strings_and_comments()
    {
        const string text = "\"a\"\n{\n// }\n\"k\" \"}\"\n}";
        Assert.Equal(new[] { (4, text.Length) }, ScriptCompletion.Blocks(text));
    }
}
