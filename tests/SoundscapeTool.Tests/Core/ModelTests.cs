using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Tests.Core;

public class ModelTests
{
    private const string Text = """
        "ambient.sewer"
        {
        	"dsp"	"1"
        	"custom_key"	"kept"
        	"playlooping"
        	{
        		"volume"	"0.7"
        		"wave"	"ambient/old.wav"
        		"wave"	"ambient/sewer.wav"
        		"attenuation"	"1"
        		"soundlevel"	"SNDLVL_60dB"
        	}
        	"playrandom"
        	{
        		"time"	"10,20"
        		"volume"	"0.5,0.8"
        		"rndwave"
        		{
        			"wave"	"ambient/a.wav"
        			"wave"	"ambient/b.wav"
        		}
        	}
        	"playsoundscape"
        	{
        		"name"	"other"
        	}
        }
        "other"
        {
        }
        """;

    [Fact]
    public void ReadsSoundscapesAndRules()
    {
        var script = SoundscapeScript.Parse(Text);
        Assert.Equal(new[] { "ambient.sewer", "other" }, script.Soundscapes.Select(s => s.Name));
        var sewer = script.Find("AMBIENT.SEWER")!;
        Assert.Equal("1", sewer.Dsp);
        Assert.Equal(new[] { RuleKind.Looping, RuleKind.Random, RuleKind.Nested }, sewer.Rules.Select(r => r.Kind));
        Assert.Equal("custom_key", Assert.Single(sewer.UnknownEntries).Key);
    }

    [Fact]
    public void LastScalarWinsLikeTheEngine()
    {
        var loop = SoundscapeScript.Parse(Text).Soundscapes[0].Rules.OfType<LoopingRule>().Single();
        Assert.Equal("ambient/sewer.wav", loop.Wave);
        Assert.Equal(2, loop.WaveEntries.Count());
        Assert.Equal(60, loop.EffectiveSoundLevel.Start); // soundlevel after attenuation wins
    }

    [Fact]
    public void LoopingVolumeDefaultsToZero()
    {
        var script = SoundscapeScript.Parse("\"s\" { \"playlooping\" { \"wave\" \"a.wav\" } }");
        Assert.Equal(0, script.Soundscapes[0].Rules.OfType<LoopingRule>().Single().EffectiveVolume.Start);
    }

    [Fact]
    public void RandomRulesAreZeroInitialisedLikeTheEngine()
    {
        var script = SoundscapeScript.Parse("\"s\" { \"playrandom\" { \"rndwave\" { \"wave\" \"a.wav\" } } \"playlooping\" { \"wave\" \"b.wav\" } }");
        var random = script.Soundscapes[0].Rules.OfType<RandomRule>().Single();
        var loop = script.Soundscapes[0].Rules.OfType<LoopingRule>().Single();
        Assert.Equal(0, random.EffectivePitch.Start);
        Assert.Equal(0, random.EffectiveVolume.Start);
        Assert.Equal(0, random.EffectiveSoundLevel.Start);
        Assert.Equal(100, loop.EffectivePitch.Start);
        Assert.Equal(75, loop.EffectiveSoundLevel.Start);
    }

    [Fact]
    public void SettingAPropertyKeepsEverythingElse()
    {
        var script = SoundscapeScript.Parse(Text);
        var random = script.Soundscapes[0].Rules.OfType<RandomRule>().Single();
        random.Time = "5,15";
        random.Pitch = "90,110";
        string text = script.ToText();
        Assert.Contains("\"time\"\t\"5,15\"", text);
        Assert.Contains("\"custom_key\"\t\"kept\"", text);
        Assert.Contains("\"pitch\"\t\"90,110\"", text);
        Assert.True(text.IndexOf("\"pitch\"", StringComparison.Ordinal) < text.IndexOf("\"rndwave\"", StringComparison.Ordinal));
        Assert.Empty(KvDocument.Parse(text).Diagnostics);
    }

    [Fact]
    public void RemovingAScalarRemovesEveryOccurrence()
    {
        var script = SoundscapeScript.Parse(Text);
        var loop = script.Soundscapes[0].Rules.OfType<LoopingRule>().Single();
        loop.Wave = null;
        Assert.Empty(loop.WaveEntries);
    }

    [Fact]
    public void AddWaveCreatesRndWaveWhenMissing()
    {
        var script = SoundscapeScript.Parse("\"s\"\n{\n\t\"playrandom\"\n\t{\n\t\t\"time\"\t\"1\"\n\t}\n}\n");
        var random = script.Soundscapes[0].Rules.OfType<RandomRule>().Single();
        random.AddWave("a.wav");
        random.AddWave("b.wav");
        Assert.Equal(new[] { "a.wav", "b.wav" }, random.Waves);
        Assert.Contains("\t\t\"rndwave\"\n\t\t{\n\t\t\t\"wave\"\t\"a.wav\"\n\t\t\t\"wave\"\t\"b.wav\"\n\t\t}\n", script.ToText());
    }

    [Fact]
    public void AddDuplicateMoveAndRemoveRules()
    {
        var script = SoundscapeScript.Parse(Text);
        var s = script.Soundscapes[0];
        var added = s.AddRule(RuleKind.Looping);
        Assert.Equal(4, s.Rules.Count);
        Assert.Equal(added, s.Rules[^1]);

        var copy = s.DuplicateRule(s.Rules[1]);
        Assert.Equal(RuleKind.Random, s.Rules[2].Kind);
        Assert.Equal(copy, s.Rules[2]);

        s.MoveRule(added, 0);
        Assert.Equal(added, s.Rules[0]);
        Assert.Equal("custom_key", s.Node.Children[1].Key); // non-rule entries keep their place

        Assert.True(s.RemoveRule(copy));
        Assert.Equal(4, s.Rules.Count);
        Assert.Empty(KvDocument.Parse(script.ToText()).Diagnostics);
    }

    [Fact]
    public void NewScriptFromScratch()
    {
        var script = SoundscapeScript.New();
        var s = script.AddSoundscape("my.scape");
        var loop = (LoopingRule)s.AddRule(RuleKind.Looping);
        loop.Wave = "ambient/x.wav";
        var dup = script.DuplicateSoundscape(s, script.UniqueName("my.scape"));
        Assert.Equal("my.scape_2", dup.Name);

        var reread = SoundscapeScript.Parse(script.ToText());
        Assert.Equal(new[] { "my.scape", "my.scape_2" }, reread.Soundscapes.Select(x => x.Name));
        Assert.Equal("ambient/x.wav", reread.Soundscapes[1].Rules.OfType<LoopingRule>().Single().Wave);
    }

    [Fact]
    public void LibraryFindsFirstDefinitionAcrossFiles()
    {
        var a = SoundscapeScript.Parse("\"x\" { \"dsp\" \"1\" }", "a.txt");
        var b = SoundscapeScript.Parse("\"X\" { \"dsp\" \"2\" } \"y\" { \"playsoundscape\" { \"name\" \"x\" } }", "b.txt");
        var library = new SoundscapeLibrary(new[] { a, b });
        Assert.Equal("1", library.Find("x")!.Dsp);
        Assert.Equal("y", Assert.Single(library.FindNesters("x")).Owner.Name);
    }

    [Theory]
    [InlineData("soundscapes_dust.txt", true)]
    [InlineData("soundscapes.txt", true)]
    [InlineData("soundscapes_manifest.txt", false)]
    [InlineData("level_sounds.txt", false)]
    public void ScriptFileNames(string name, bool expected) => Assert.Equal(expected, SoundscapeScript.IsScriptFileName(name));

    [Theory]
    [MemberData(nameof(Corpus.FileNames), MemberType = typeof(Corpus))]
    public void ModelEditsKeepCorpusFilesValid(string fileName)
    {
        var script = SoundscapeScript.Parse(Corpus.Read(fileName));
        int before = script.Soundscapes.Count;
        foreach (var s in script.Soundscapes)
        {
            foreach (var rule in s.Rules)
            {
                rule.Volume = rule.Volume ?? "1";
            }

            if (s.Rules.Count > 0)
            {
                s.DuplicateRule(s.Rules[0]);
            }
        }

        var reparsed = KvDocument.Parse(script.ToText());
        Assert.DoesNotContain(reparsed.Diagnostics, d => d.Severity == KvSeverity.Error);
        Assert.Equal(before, SoundscapeScript.Parse(script.ToText()).Soundscapes.Count);
    }
}
