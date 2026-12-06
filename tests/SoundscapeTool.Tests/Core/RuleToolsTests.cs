using SoundscapeTool.Core.Editing;
using SoundscapeTool.Core.Model;

namespace SoundscapeTool.Tests.Core;

public sealed class RuleToolsTests
{
    private static Soundscape Parse(string body) => SoundscapeScript.Parse($"\"s\"\n{{\n{body}\n}}\n").Soundscapes[0];

    [Fact]
    public void Copy_takes_the_last_value_of_each_key_and_never_the_wave()
    {
        var rule = Parse("\"playlooping\" { \"volume\" \"0.2\" \"volume\" \"0.8\" \"pitch\" \"100\" \"wave\" \"a.wav\" \"odd\" \"1\" }").Rules[0];
        var copied = RuleTools.Copy(rule);
        Assert.Equal(new[] { ("pitch", "100"), ("volume", "0.8") }, copied.Select(p => (p.Key, p.Value)));
    }

    [Fact]
    public void Paste_refuses_keys_the_target_does_not_read()
    {
        var s = Parse("\"playrandom\" { \"time\" \"5,10\" \"volume\" \"0.5\" \"rndwave\" { } } \"playlooping\" { \"wave\" \"a.wav\" }");
        var result = RuleTools.Paste(s.Rules[1], RuleTools.Copy(s.Rules[0]));
        Assert.Equal(new[] { "volume" }, result.Applied);
        Assert.Equal(new[] { "time" }, result.Refused);
        Assert.Null(s.Rules[1].Get("time"));
    }

    [Fact]
    public void Compare_reports_type_values_waves_and_other_entries()
    {
        var s = Parse("\"playlooping\" { \"volume\" \"0.5\" \"wave\" \"a.wav\" \"x\" \"1\" } \"playrandom\" { \"volume\" \"0.7\" \"time\" \"5\" \"rndwave\" { \"wave\" \"b.wav\" } }");
        var lines = RuleTools.Compare(s.Rules[0], s.Rules[1]);
        Assert.Contains("type: playlooping ≠ playrandom", lines);
        Assert.Contains("volume: \"0.5\" ≠ \"0.7\"", lines);
        Assert.Contains("time: (not read by playlooping) ≠ \"5\"", lines);
        Assert.Contains("waves only in the first: a.wav", lines);
        Assert.Contains("waves only in the second: b.wav", lines);
        Assert.Contains("other entries (kept as they are) differ", lines);
        Assert.Empty(RuleTools.Compare(s.Rules[0], s.Rules[0]));
    }

    [Fact]
    public void Builtin_presets_are_valid_rules_and_user_presets_round_trip()
    {
        Assert.Equal(6, RulePresets.Builtin.Count);
        Assert.All(RulePresets.Builtin, p => Assert.NotNull(SoundscapeRule.TryCreate(p.Rule)));

        string path = Path.Combine(Path.GetTempPath(), "sstool-presets-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var rule = Parse("\"playrandom\" { // mine\n \"time\" \"1,2\" \"custom\" \"kept\" \"rndwave\" { \"wave\" \"a.wav\" } }").Rules[0];
            RulePresets.SaveUser(path, "Mine", "test", rule);
            RulePresets.SaveUser(path, "Mine", "replaced", rule);
            var preset = Assert.Single(RulePresets.LoadUser(path));
            Assert.Equal("replaced", preset.Description);
            var loaded = SoundscapeRule.TryCreate(preset.Rule)!;
            Assert.Equal("kept", loaded.Get("custom"));
            Assert.Equal(new[] { "a.wav" }, ((RandomRule)loaded).Waves);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Regression over the real corpus: a pasted copy of every rule is identical to its source after saving and parsing again.</summary>
    [Fact]
    public void Every_corpus_rule_survives_copy_paste_save_and_reload_unchanged()
    {
        int checkedRules = 0;
        foreach (string file in Corpus.Files)
        {
            var script = SoundscapeScript.Load(file);
            foreach (var s in script.Soundscapes)
            {
                var rules = s.Rules;
                for (int i = rules.Count - 1; i >= 0; i--)
                {
                    s.InsertRule(rules[i].Node, i);
                }
            }

            var reloaded = SoundscapeScript.Parse(script.ToText());
            foreach (var s in reloaded.Soundscapes)
            {
                var rules = s.Rules;
                Assert.True(rules.Count % 2 == 0, $"{Path.GetFileName(file)} {s.Name}");
                for (int i = 0; i < rules.Count; i += 2)
                {
                    Assert.Equal(Text(rules[i].Node), Text(rules[i + 1].Node));
                    Assert.Equal(rules[i].UnknownEntries.Count(), rules[i + 1].UnknownEntries.Count());
                    checkedRules++;
                }
            }
        }

        Assert.True(checkedRules > 2000);
    }

    private static string Text(SoundscapeTool.KeyValues.KvNode node)
    {
        var doc = SoundscapeTool.KeyValues.KvDocument.Empty();
        doc.Root.AddChild(node.Clone());
        return doc.ToText().Trim();
    }
}
