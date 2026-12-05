using SoundscapeTool.Core.Model;

namespace SoundscapeTool.Tests.Core;

public class ManifestTests
{
    [Fact]
    public void Reads_the_files_of_the_corpus_manifest_in_order()
    {
        var manifest = SoundscapeManifest.Parse(Corpus.Read("soundscapes_manifest.txt"));
        Assert.Equal(19, manifest.Files.Count);
        Assert.Equal("scripts/soundscapes_dust.txt", manifest.Files[0]);
        Assert.Equal("scripts/soundscapes_italy.txt", manifest.Files[1]);
        Assert.Empty(manifest.BogusEntries);
    }

    [Fact]
    public void Adding_missing_scripts_appends_them_and_keeps_everything_else()
    {
        string original = Corpus.Read("soundscapes_manifest.txt");
        var manifest = SoundscapeManifest.Parse(original);

        var added = manifest.AddMissing(new[]
        {
            "scripts/soundscapes_dust.txt",          // already listed
            "SCRIPTS\\soundscapes_Italy.txt",         // listed, different case and slash
            "scripts/soundscapes_mymap.txt",
            "scripts/soundscapes_mymap.txt",          // repeated in the input
        });

        Assert.Equal(new[] { "scripts/soundscapes_mymap.txt" }, added);
        Assert.Equal(20, manifest.Files.Count);
        Assert.Equal("scripts/soundscapes_mymap.txt", manifest.Files[^1]);
        string text = manifest.ToText();
        Assert.StartsWith(original[..original.IndexOf("\"file\"", StringComparison.Ordinal)], text);
        Assert.Contains("// 28: \"Weirdo 3\"", text);

        // Parsing the result gives the same list: the edit is well-formed KeyValues.
        Assert.Equal(manifest.Files, SoundscapeManifest.Parse(text).Files);
    }

    [Fact]
    public void A_new_manifest_uses_the_root_name_of_valves_files()
    {
        var manifest = SoundscapeManifest.New();
        manifest.AddMissing(new[] { SoundscapeManifest.GamePathFor(@"C:\mod\scripts\soundscapes_a.txt") });
        var reparsed = SoundscapeManifest.Parse(manifest.ToText());
        Assert.Equal(SoundscapeManifest.RootKey, reparsed.Root.Key);
        Assert.Equal(new[] { "scripts/soundscapes_a.txt" }, reparsed.Files);
    }

    [Fact]
    public void Reports_listed_files_that_do_not_exist_and_bogus_keys()
    {
        var manifest = SoundscapeManifest.Parse("""
            "soundscaples_manifest"
            {
                "file" "scripts/soundscapes_a.txt"
                "file" "scripts/soundscapes_gone.txt"
                "include" "scripts/other.txt"
            }
            """);
        var missing = manifest.Missing(p => p.EndsWith("_a.txt", StringComparison.Ordinal));
        Assert.Equal(new[] { "scripts/soundscapes_gone.txt" }, missing);
        Assert.Equal("include", Assert.Single(manifest.BogusEntries).Key);
    }
}
