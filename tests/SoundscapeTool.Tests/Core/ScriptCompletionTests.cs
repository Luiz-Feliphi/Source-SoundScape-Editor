using SoundscapeTool.Core.Editing;

namespace SoundscapeTool.Tests.Core;

public class ScriptCompletionTests
{
    // '|' marks the caret.
    private static CompletionContext? At(string marked) =>
        ScriptCompletion.Analyze(marked.Replace("|", string.Empty), marked.IndexOf('|'));

    private static IReadOnlyList<Suggestion> Suggest(string marked) => ScriptCompletion.Suggest(
        At(marked)!, SnippetCatalog.Builtin(), q => new[] { "ambient/water/wave1.wav" }.Where(w => w.Contains(q)), new[] { "test.one" });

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

    [Fact]
    public void Community_files_add_replace_and_disable_snippets()
    {
        var catalog = SnippetCatalog.Builtin();
        catalog.AddJson("""
            { // comments and trailing commas are fine
              "snippets": [
                { "label": "water-loop", "scope": "soundscape", "body": ["\"playlooping\"", "{", "}"], },
                { "id": "playrandom/pitch", "label": "pitch", "scope": "playrandom", "body": "\"pitch\"\t\"90,110$0\"" },
                { "id": "soundscape/soundmixer", "disabled": true },
              ],
              "values": [ { "key": "volume", "scope": "playlooping", "items": ["0.3"] } ]
            }
            """, "mine.json");

        Assert.True(catalog.Problems.Count == 0, string.Join("; ", catalog.Problems));
        var inSoundscape = catalog.ForScope("soundscape").Select(s => s.Label).ToList();
        Assert.Contains("water-loop", inSoundscape);
        Assert.DoesNotContain("soundmixer", inSoundscape);
        Assert.Equal("\"pitch\"	\"90,110$0\"", catalog.ForScope("playrandom").Single(s => s.Label == "pitch").Insert);
        Assert.Contains("0.3", catalog.ForValue("volume", "playlooping").Select(v => v.Label));
        Assert.DoesNotContain("0.3", catalog.ForValue("volume", "playrandom").Select(v => v.Label));
    }

    [Fact]
    public void A_broken_file_is_reported_and_does_not_hide_the_rest()
    {
        string folder = Path.Combine(Path.GetTempPath(), "sstool-snippets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a-broken.json"), "{ \"snippets\": [ { \"label\": ");
        File.WriteAllText(Path.Combine(folder, "b-partial.json"), "{ \"snippets\": [ { \"label\": \"x\" }, { \"label\": \"ok\", \"body\": \"ok\" } ] }");

        var catalog = SnippetCatalog.Load(folder);

        Assert.Equal(2, catalog.Problems.Count);
        Assert.Contains("a-broken.json", catalog.Problems[0]);
        Assert.Contains(catalog.ForScope("soundscape"), s => s.Label == "ok");
        Assert.Contains(catalog.ForScope("soundscape"), s => s.Label == "playlooping");
        Assert.NotEqual(SnippetCatalog.Signature(folder), SnippetCatalog.Signature(null));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void The_example_file_written_for_users_is_valid()
    {
        var catalog = new SnippetCatalog();
        catalog.AddJson(SnippetCatalog.ExampleFile, "example");
        Assert.True(catalog.Problems.Count == 0, string.Join("; ", catalog.Problems));
        Assert.Contains(catalog.ForScope("soundscape"), s => s.Label == "water-loop" && s.Insert.Contains("$0"));
    }
}
