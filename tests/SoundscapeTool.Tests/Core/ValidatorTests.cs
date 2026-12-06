using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.Validation;

namespace SoundscapeTool.Tests.Core;

public class ValidatorTests
{
    private static IReadOnlyList<SoundscapeDiagnostic> Check(string text) =>
        SoundscapeValidator.Validate(SoundscapeScript.Parse(text, "test.txt"));

    private static void AssertHas(string text, string code) =>
        Assert.Contains(Check(text), d => d.Code == code);

    [Fact]
    public void CleanSoundscapeHasNoFindings()
    {
        const string text = """
            "a"
            {
            	"dsp"	"1"
            	"playlooping" { "volume" "1" "pitch" "100" "wave" "ambient/a.wav" }
            	"playrandom" { "time" "5,10" "volume" "0.5,1" "pitch" "95,105" "position" "random" "rndwave" { "wave" "ambient/b.wav" } }
            	"playsoundscape" { "name" "b" "volume" "0.5" "positionoverride" "0" }
            }
            "b" { "playlooping" { "volume" "1" "wave" "*ambient/c.mp3" "soundlevel" "SNDLVL_70dB" } }
            """;
        Assert.Empty(Check(text));
    }

    [Fact]
    public void DspVolumeMustBeANumberWithinTheDocumentedRange()
    {
        Assert.Contains(Check("\"a\" { \"dsp_volume\" \"loud\" }"), d => d.Code == Codes.IntervalSuspicious && d.Message.Contains("not a number"));
        Assert.Contains(Check("\"a\" { \"dsp_volume\" \"3\" }"), d => d.Message.Contains("outside 0–2"));
        Assert.Empty(Check("\"a\" { \"dsp_volume\" \"1.5\" \"soundmixer\" \"Default_Mix\" \"dsp_player\" \"2\" \"playlooping\" { \"volume\" \"1\" \"wave\" \"a.wav\" } }"));
    }

    [Fact]
    public void RepeatedDspKeysAreReportedAsOnlyTheLastOneCounting() =>
        Assert.Contains(Check("\"a\" { \"dsp\" \"1\" \"dsp\" \"2\" }"), d => d.Severity == Severity.Info && d.Message.Contains("more than once"));

    [Fact] public void DuplicateName() => AssertHas("\"a\" { } \"A\" { }", Codes.DuplicateName);
    [Fact] public void NestedUnknown() => AssertHas("\"a\" { \"playsoundscape\" { \"name\" \"missing\" } }", Codes.NestedUnknown);
    [Fact] public void NestedWithoutName() => AssertHas("\"a\" { \"playsoundscape\" { \"volume\" \"1\" } }", Codes.NestedWithoutName);
    [Fact] public void NestedCycle() => AssertHas("\"a\" { \"playsoundscape\" { \"name\" \"b\" } } \"b\" { \"playsoundscape\" { \"name\" \"a\" } }", Codes.NestedCycle);
    [Fact] public void SelfNesting() => AssertHas("\"a\" { \"playsoundscape\" { \"name\" \"a\" } }", Codes.NestedCycle);
    [Fact] public void LoopWithoutWave() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" } }", Codes.LoopWithoutWave);
    [Fact] public void LoopMultipleWaves() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"wave\" \"y.wav\" } }", Codes.LoopMultipleWaves);
    [Fact] public void LoopWithoutVolumeIsSilent() => AssertHas("\"a\" { \"playlooping\" { \"wave\" \"x.wav\" } }", Codes.LoopSilent);
    [Fact] public void RandomWithoutWaves() => AssertHas("\"a\" { \"playrandom\" { \"time\" \"1\" } }", Codes.RandomWithoutWaves);
    [Fact] public void RandomMisplacedWave() => AssertHas("\"a\" { \"playrandom\" { \"time\" \"1\" \"wave\" \"x.wav\" \"rndwave\" { \"wave\" \"y.wav\" } } }", Codes.RandomMisplacedWave);
    [Fact] public void RandomWithoutPitchIsSilent() => AssertHas("\"a\" { \"playrandom\" { \"time\" \"1\" \"volume\" \"1\" \"rndwave\" { \"wave\" \"y.wav\" } } }", Codes.RandomSilent);
    [Fact] public void RandomWithoutVolumeIsSilent() => AssertHas("\"a\" { \"playrandom\" { \"time\" \"1\" \"pitch\" \"100\" \"rndwave\" { \"wave\" \"y.wav\" } } }", Codes.RandomSilent);
    [Fact] public void RandomWithoutTime() => AssertHas("\"a\" { \"playrandom\" { \"rndwave\" { \"wave\" \"y.wav\" } } }", Codes.RandomTime);
    [Fact] public void UnknownKey() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"loudness\" \"3\" } }", Codes.UnknownKey);
    [Fact] public void SpaceSeparatedRange() => AssertHas("\"a\" { \"playrandom\" { \"time\" \"8 20\" \"rndwave\" { \"wave\" \"y.wav\" } } }", Codes.IntervalSuspicious);
    [Fact] public void UnknownSoundLevel() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"soundlevel\" \"SNDLVL_LOUD\" } }", Codes.SoundLevelUnknown);
    [Fact] public void LoopRandomPosition() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"position\" \"random\" } }", Codes.PositionInvalid);
    [Fact] public void PositionOutOfRange() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"position\" \"9\" } }", Codes.PositionInvalid);
    [Fact] public void EmptyWave() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"\" } }", Codes.EmptyWave);
    [Fact] public void WavePathWithSoundPrefix() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"sound/x.wav\" } }", Codes.WavePath);
    [Fact] public void UnsupportedFormat() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.ogg\" } }", Codes.WavePath);
    [Fact] public void PitchOutOfRange() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"pitch\" \"300\" } }", Codes.PitchRange);
    [Fact] public void PositionedVolumeAboveOne() => AssertHas("\"a\" { \"playrandom\" { \"time\" \"1\" \"volume\" \"0.5,1.2\" \"pitch\" \"100\" \"position\" \"0\" \"rndwave\" { \"wave\" \"y.wav\" } } }", Codes.EmitBounds);
    [Fact] public void SoundLevelAbove511() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"position\" \"0\" \"soundlevel\" \"600\" } }", Codes.EmitBounds);
    [Fact] public void TinyAttenuationIsGoldSrcCompatible() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"position\" \"0\" \"attenuation\" \".07\" } }", Codes.CompatibilitySoundLevel);
    [Fact] public void AmbientIgnoresSoundLevel() => AssertHas("\"a\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"x.wav\" \"soundlevel\" \"80\" } }", Codes.AmbientIgnoresSoundLevel);

    [Fact]
    public void AmbientVolumeAboveOneIsNotAnEmitBoundsProblem() =>
        Assert.DoesNotContain(Check("\"a\" { \"playlooping\" { \"volume\" \"1.5\" \"wave\" \"x.wav\" } }"), d => d.Code == Codes.EmitBounds);

    [Fact] public void RuleAsPlainValue() => AssertHas("\"a\" { \"playlooping\" \"x\" }", Codes.RuleNotBlock);
    [Fact] public void SyntaxErrorsAreReported() => AssertHas("\"a\" { \"playlooping\" {", Codes.Syntax);

    [Fact]
    public void TooDeepNesting()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 11; i++)
        {
            sb.Append($"\"s{i}\" {{ \"playsoundscape\" {{ \"name\" \"s{i + 1}\" }} }}\n");
        }

        sb.Append("\"s11\" { }\n");
        Assert.Contains(Check(sb.ToString()), d => d.Code == Codes.NestedTooDeep && d.Soundscape!.Name == "s0");
    }

    [Fact]
    public void DiagnosticsPointAtTheNode()
    {
        var d = Check("\"a\"\n{\n\t\"playlooping\"\n\t{\n\t\t\"volume\"\t\"1\"\n\t\t\"wave\"\t\"x.ogg\"\n\t}\n}\n").Single(x => x.Code == Codes.WavePath);
        Assert.Equal(6, d.Position.Line);
    }

    [Fact]
    public void CorpusHasNoErrorsWhenValidatedAsOneLibrary()
    {
        var library = new SoundscapeLibrary(Corpus.Files
            .Where(f => SoundscapeScript.IsScriptFileName(Path.GetFileName(f)))
            .Select(SoundscapeScript.Load));
        var all = SoundscapeValidator.ValidateAll(library);
        var errors = all.Where(d => d.Severity == Severity.Error && d.Code != Codes.NestedUnknown).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Take(20)));
    }
}
