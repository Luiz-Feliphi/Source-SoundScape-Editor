using SoundscapeTool.Audio.Mixing;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Preview;
using SoundscapeTool.Tests.Audio;

namespace SoundscapeTool.Tests.Preview;

public class EngineSpatializerTests
{
    [Fact]
    public void SoundLevelZeroMeansNoAttenuation()
    {
        Assert.Equal(1.0, EngineSpatializer.GainFromDistance(0, 5000));
    }

    [Fact]
    public void GainAtReferenceDistanceIsCompressedLikeTheEngine()
    {
        // 60 dB at 36 units: relative distance 1.0139, gain 0.9863, compressed with power 2.5 → ≈ 0.9085.
        Assert.InRange(EngineSpatializer.GainFromDistance(60, 36), 0.905, 0.912);
    }

    [Fact]
    public void VeryDistantSoundsFloorAtTheEngineMinimum()
    {
        Assert.Equal(0.001, EngineSpatializer.GainFromDistance(75, 10_000), 6);
    }

    [Fact]
    public void LouderSoundLevelsCarryFurther()
    {
        Assert.True(EngineSpatializer.GainFromDistance(90, 1000) > EngineSpatializer.GainFromDistance(70, 1000));
    }

    [Fact]
    public void AmbientSoundsGetThePlayerRemapOnBothChannels()
    {
        // volume 0.5 → 127; ×0.9 per front speaker → 114; player remap sums both channels → 228.
        var (l, r) = EngineSpatializer.Compute(0.5, 0, 0, 0, fromPlayer: true, omni: false);
        Assert.Equal(228 / 255f, l, 5);
        Assert.Equal(l, r);
        Assert.Equal(1f, EngineSpatializer.Compute(1.0, 0, 0, 0, fromPlayer: true, omni: false).Left, 5);
    }

    [Fact]
    public void SourcesArePannedByDirection()
    {
        var right = EngineSpatializer.Compute(1, 75, 36, 90, fromPlayer: false, omni: false);
        Assert.Equal(0f, right.Left);
        Assert.True(right.Right > 0.5f);

        var front = EngineSpatializer.Compute(1, 75, 36, 0, fromPlayer: false, omni: false);
        Assert.Equal(front.Left, front.Right);

        var omni = EngineSpatializer.Compute(1, 75, 36, 90, fromPlayer: false, omni: true);
        Assert.Equal(omni.Left, omni.Right);
    }

    [Fact]
    public void EncodedLevelsAbove255UseGoldSrcLinearFalloff()
    {
        // "attenuation" ".07" → ATTN_TO_SNDLVL = 335 → compatibility mode, level 79, attenuation 20/29.
        Assert.True(EngineSpatializer.IsCompatibilityLevel(335));
        Assert.Equal(79, EngineSpatializer.EffectiveLevel(335));
        double attenuation = SoundscapeTool.Core.Engine.SoundLevels.ToAttenuation(EngineSpatializer.SoundLevelFromDistMult(EngineSpatializer.DistMult(79)));
        Assert.Equal(1 - (500 * attenuation / 1000), EngineSpatializer.Gain(335, 500), 9);
        Assert.Equal(0, EngineSpatializer.Gain(335, 5000));
        Assert.Equal(EngineSpatializer.GainFromDistance(79, 500), EngineSpatializer.Gain(79, 500));
    }

    [Theory]
    [InlineData("ambient/a.wav", true, true)]
    [InlineData("ambient/a.wav", false, false)]
    [InlineData(")ambient/a.wav", true, false)]
    [InlineData("@ambient/a.wav", false, true)]
    [InlineData("#music/a.wav", true, false)]
    public void WaveTypeFollowsSoundCharacters(string wave, bool stereo, bool omni)
    {
        Assert.Equal(omni, EngineSpatializer.IsOmni(wave, stereo));
    }
}

public class PreviewEngineTests
{
    private const string Loop = "\"wave\" \"ambient/loop.wav\"";

    [Fact]
    public void AmbientLoopFadesInLinearlyOverTheFadeTime()
    {
        var rig = new Rig();
        rig.Play($"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "s");
        rig.Run(1.5);
        var sound = Assert.Single(rig.Engine.Snapshot().Sounds);
        Assert.True(sound.Ambient);
        Assert.InRange(sound.EngineVolume, 0.48, 0.52);
        rig.Run(2);
        Assert.Equal(1.0, rig.Engine.Snapshot().Sounds[0].EngineVolume, 6);
    }

    [Fact]
    public void LoopWithoutVolumeIsNotPlayed()
    {
        var rig = new Rig();
        rig.Play($"\"s\" {{ \"playlooping\" {{ {Loop} }} }}", "s");
        rig.Run(0.1);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.NotPlayed);
        Assert.Empty(rig.Engine.Snapshot().Sounds);
    }

    [Fact]
    public void RandomSoundsFollowTheEngineSchedule()
    {
        var rig = new Rig();
        rig.Play("\"s\" { \"playrandom\" { \"time\" \"4,6\" \"volume\" \"1\" \"pitch\" \"100\" \"rndwave\" { \"wave\" \"a.wav\" } } }", "s");
        rig.Run(120);
        var shots = rig.Events.Where(e => e.Kind == PreviewEventKind.RandomPlayed).Select(e => e.Time).ToList();

        // First shot after half an interval, then a full interval after each shot.
        Assert.InRange(shots[0], 2.0, 3.0 + Rig.Block);
        Assert.All(shots.Zip(shots.Skip(1), (a, b) => b - a), gap => Assert.InRange(gap, 4.0, 6.0 + Rig.Block));
        Assert.InRange(shots.Count, 19, 30);
    }

    [Fact]
    public void RandomWithoutPitchIsIgnoredLikeTheEngine()
    {
        var rig = new Rig();
        rig.Play("\"s\" { \"playrandom\" { \"time\" \"1\" \"volume\" \"1\" \"rndwave\" { \"wave\" \"a.wav\" } } }", "s");
        rig.Run(5);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.PitchZero);
        Assert.DoesNotContain(rig.Events, e => e.Kind == PreviewEventKind.RandomPlayed);
    }

    [Fact]
    public void PositionsMustBeAvailable()
    {
        var rig = new Rig();
        rig.Play($"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" \"position\" \"3\" {Loop} }} \"playlooping\" {{ \"volume\" \"1\" \"position\" \"1\" \"wave\" \"b.wav\" }} }}", "s", ListenerSetup.ConsoleCommand());
        rig.Run(0.05);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.PositionUnavailable && e.Wave == "ambient/loop.wav");
        var sound = Assert.Single(rig.Engine.Snapshot().Sounds);
        Assert.Equal("b.wav", sound.Wave);
        Assert.False(sound.Ambient);
        Assert.Equal(1, sound.PositionIndex);

        // Positional loops start at 0.05 rather than 0.
        Assert.True(sound.EngineVolume > 0.05);
    }

    [Fact]
    public void PositionOverrideAppliesToEverySoundOfTheNestedSoundscape()
    {
        const string script = """
            "outer" { "playsoundscape" { "name" "inner" "positionoverride" "5" "volume" "0.5" } }
            "inner"
            {
                "playlooping" { "volume" "1" "wave" "loop.wav" }
                "playrandom" { "time" "10" "volume" "1" "pitch" "100" "position" "random" "rndwave" { "wave" "r.wav" } }
            }
            """;
        var rig = new Rig();
        rig.Play(script, "outer", ListenerSetup.AllPositions());
        rig.Run(0.05);
        var snapshot = rig.Engine.Snapshot();
        var loop = Assert.Single(snapshot.Sounds);
        Assert.False(loop.Ambient);
        Assert.Equal(5, loop.PositionIndex);
        Assert.Equal(0.5, loop.TargetVolume, 6);
        // "position" "random" leaves the index at -1, so only the ambient override applies and the sound stays
        // random (the engine cancels random only when a numbered position is overridden).
        var random = Assert.Single(snapshot.Upcoming);
        Assert.True(random.RandomPosition);

        var only0 = new Rig();
        only0.Play(script, "outer", ListenerSetup.OnlyPosition(0));
        only0.Run(0.05);
        Assert.Empty(only0.Engine.Snapshot().Sounds);
        Assert.Single(only0.Engine.Snapshot().Upcoming);
    }

    [Fact]
    public void SelfNestingStopsAfterEightLevels()
    {
        var rig = new Rig();
        rig.Play($"\"a\" {{ \"playsoundscape\" {{ \"name\" \"a\" }} \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "a");
        rig.Run(0.05);
        Assert.Single(rig.Events, e => e.Kind == PreviewEventKind.RecursionLimit);
        Assert.Equal(9, rig.Engine.Snapshot().Sounds.Count);
    }

    [Fact]
    public void PositionedSoundsOutsideEmitSoundBoundsAreRejected()
    {
        var rig = new Rig();
        rig.Play("\"s\" { \"playlooping\" { \"volume\" \"1.5\" \"position\" \"0\" \"wave\" \"a.wav\" } \"playlooping\" { \"volume\" \"1.5\" \"wave\" \"b.wav\" } \"playrandom\" { \"time\" \"1\" \"volume\" \"2\" \"pitch\" \"100\" \"position\" \"1\" \"rndwave\" { \"wave\" \"c.wav\" } } }", "s");
        rig.Run(6);
        var sounds = rig.Engine.Snapshot().Sounds;

        // The positioned loop stops rising once its volume passes 1; the ambient one is only clamped.
        var positioned = sounds.Single(s => s.Wave == "a.wav");
        Assert.InRange(positioned.EngineVolume, 0.98, 1.0);
        Assert.Equal(1.5, sounds.Single(s => s.Wave == "b.wav").EngineVolume, 6);
        Assert.Single(rig.Events, e => e.Kind == PreviewEventKind.EmitRejected && e.Wave == "a.wav");
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.EmitRejected && e.Wave == "c.wav");
        Assert.DoesNotContain(rig.Events, e => e.Kind == PreviewEventKind.RandomPlayed);
    }

    [Fact]
    public void MissingLoopFileIsReportedOnce()
    {
        var rig = new Rig(_ => null);
        rig.Play("\"s\" { \"playlooping\" { \"volume\" \"1\" \"position\" \"0\" \"wave\" \"a.wav\" } }", "s");
        rig.Run(4);
        Assert.Single(rig.Events, e => e.Kind == PreviewEventKind.MissingFile);
    }

    [Fact]
    public void UnknownNestedSoundscapeIsReported()
    {
        var rig = new Rig();
        rig.Play("\"a\" { \"playsoundscape\" { \"name\" \"nope\" } }", "a");
        rig.Run(0.05);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.UnknownSoundscape);
    }

    [Fact]
    public void SwitchingSoundscapesReusesIdenticalLoopsAndFadesOutTheRest()
    {
        const string script = """
            "a" { "playlooping" { "volume" "1" "wave" "shared.wav" } "playlooping" { "volume" "1" "wave" "only_a.wav" } }
            "b" { "playlooping" { "volume" "0.5" "wave" "shared.wav" } "playlooping" { "volume" "1" "wave" "only_b.wav" } }
            """;
        var rig = new Rig();
        var parsed = SoundscapeScript.Parse(script);
        var library = new SoundscapeLibrary(new[] { parsed });
        rig.Engine.Start(parsed.Find("a")!, library, ListenerSetup.ConsoleCommand());
        rig.Run(4);
        int sharedVoice = rig.Engine.Snapshot().Sounds.Single(s => s.Wave == "shared.wav").VoiceId;

        rig.Engine.Start(parsed.Find("b")!, library, ListenerSetup.ConsoleCommand());
        rig.Run(0.05);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.LoopReused && e.Wave == "shared.wav");
        Assert.Equal(sharedVoice, rig.Engine.Snapshot().Sounds.Single(s => s.Wave == "shared.wav").VoiceId);

        rig.Run(3.1);
        var waves = rig.Engine.Snapshot().Sounds.Select(s => s.Wave).OrderBy(w => w).ToList();
        Assert.Equal(new[] { "only_b.wav", "shared.wav" }, waves);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.LoopRemoved && e.Wave == "only_a.wav");
        Assert.Equal(0.5, rig.Engine.Snapshot().Sounds.Single(s => s.Wave == "shared.wav").EngineVolume, 6);
    }

    // ---- DSP, dsp_player, dsp_volume and soundmixer (C_SoundscapeSystem::StartNewSoundscape) ------------------

    private static DspState DspAfter(params string[] scripts)
    {
        var rig = new Rig();
        var parsed = scripts.Select(text => SoundscapeScript.Parse(text)).ToList();
        var library = new SoundscapeLibrary(parsed);
        foreach (var file in parsed)
        {
            rig.Engine.Start(PreviewProgram.Build(file.Soundscapes[0], library), ListenerSetup.ConsoleCommand());
            rig.Run(0.05);
        }

        return rig.Engine.Snapshot().Dsp;
    }

    [Fact]
    public void TheTopLevelSoundscapeWritesRoomPlayerVolumeAndMixer()
    {
        var dsp = DspAfter("\"s\" { \"dsp\" \"7\" \"dsp_player\" \"3\" \"dsp_volume\" \"1.5\" \"soundmixer\" \"Weird_Mix\" }");
        Assert.Equal(new DspState(7, 3, 1.5, "Weird_Mix"), dsp);
    }

    [Fact]
    public void RoomAndPlayerPresetsStayWhenTheNextSoundscapeDoesNotSetThem()
    {
        var dsp = DspAfter("\"a\" { \"dsp\" \"7\" \"dsp_player\" \"3\" }", "\"b\" { \"dsp_volume\" \"2\" }");
        Assert.Equal(7, dsp.Room);
        Assert.Equal(3, dsp.Player);
    }

    [Fact]
    public void VolumeAndMixerRevertToTheirDefaultsWhenTheNextSoundscapeDoesNotSetThem()
    {
        var dsp = DspAfter("\"a\" { \"dsp_volume\" \"0.5\" \"soundmixer\" \"Weird_Mix\" }", "\"b\" { \"dsp\" \"1\" }");
        Assert.Equal(DspState.DefaultVolume, dsp.Volume);
        Assert.Equal(DspState.DefaultSoundMixer, dsp.SoundMixer);
        Assert.Equal(1, dsp.Room);
    }

    [Fact]
    public void NestedSoundscapesNeverChangeTheEffects()
    {
        var rig = new Rig();
        rig.Play("\"inner\" { \"dsp\" \"9\" \"dsp_player\" \"9\" \"dsp_volume\" \"0\" \"soundmixer\" \"Inner_Mix\" } " +
                 "\"outer\" { \"dsp\" \"2\" \"playsoundscape\" { \"name\" \"inner\" } }", "outer");
        rig.Run(0.05);
        var dsp = rig.Engine.Snapshot().Dsp;
        Assert.Equal(new DspState(2, 0, 1.0, "Default_Mix"), dsp);
    }

    [Fact]
    public void ANonNumericVolumeIsStillWrittenAsZeroLikeGetFloat()
    {
        var dsp = DspAfter("\"s\" { \"dsp_volume\" \"loud\" }");
        Assert.Equal(0.0, dsp.Volume);
    }

    [Fact]
    public void ChangesAreReportedAndStopStartsFromTheDefaults()
    {
        var rig = new Rig();
        rig.Play("\"s\" { \"dsp\" \"5\" \"dsp_volume\" \"0.5\" }", "s");
        rig.Run(0.05);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.DspChanged && e.Message.StartsWith("dsp_room 0 → 5"));
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.DspChanged && e.Message.StartsWith("dsp_volume 1 → 0.5"));

        rig.Engine.Stop();
        rig.Run(0.05);
        Assert.Equal(DspState.Default, rig.Engine.Snapshot().Dsp);
    }

    private const string RoomPresets = "{ 0 LINEAR 0.2 0.7 0 0 80 0.5 { 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 } } { 1 LINEAR 0.2 0.7 0 0 80 0.5 { 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 } } " +
        "{ 2 LINEAR 0.4 0.9 0 0 90 0.5 { RVA 80 30 4 0.85 1.1 4000 1 0 0 0 0 0 0 0 0 0 } }";

    [Fact]
    public void RoomSoundscapeSettingsReachTheMixersDspStageAndNewSoundsTakeThePresetsMixRange()
    {
        var rig = new Rig();
        var bus = new SoundscapeTool.Audio.Dsp.DspBus(44100);
        bus.SetLibrary(SoundscapeTool.Audio.Dsp.DspPresetFile.Parse(RoomPresets));
        rig.Mixer.Dsp = bus;

        rig.Play($"\"a\" {{ \"dsp\" \"2\" \"dsp_volume\" \"0.5\" \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "a");
        rig.Run(0.05);

        Assert.Equal(2, bus.Room.Preset);
        Assert.Equal(0.5, bus.Volume);
        Assert.True(bus.RoomActive);
        Assert.Equal(new SoundscapeTool.Audio.Dsp.DspMixParams(0.4, 0.9, 90, 0.5), bus.CurrentMix);

        // The loop started in the same tick as the room change, so it kept the previous range (0.2–0.8, level 0 → halved, 12 units away).
        double firstLoop = (0.2 + (0.6 * 12 / 1440)) * 0.5;
        var first = rig.Mixer.SnapshotVoices().Single();
        Assert.Equal(firstLoop, first.DspMix, 5);

        // A sound that starts afterwards uses the preset's range: ambient, 12 units away, level 0 <= db_min 90 -> halved.
        rig.Play($"\"b\" {{ \"playlooping\" {{ \"volume\" \"1\" \"wave\" \"other.wav\" }} }}", "b");
        rig.Run(0.05);
        var second = rig.Mixer.SnapshotVoices().Single(v => v.Id != first.Id);
        Assert.Equal((0.4 + (0.5 * 12 / 1440)) * 0.5, second.DspMix, 5);
        Assert.Equal(firstLoop, first.DspMix, 5); // a running sound keeps the range it started with
    }

    [Fact]
    public void ActiveSoundsReportTheirDistanceAndTheLevelItCosts()
    {
        var rig = new Rig();
        rig.Play($"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" \"position\" \"0\" \"soundlevel\" \"SNDLVL_70dB\" {Loop} }} \"playlooping\" {{ \"volume\" \"1\" \"wave\" \"amb.wav\" }} }}", "s", ListenerSetup.AllPositions(1000));
        rig.Run(0.05);

        var sounds = rig.Engine.Snapshot().Sounds;
        var positioned = sounds.Single(x => !x.Ambient);
        Assert.Equal(1000, positioned.Distance);
        Assert.InRange(positioned.DistanceGain, 0.0001, 0.99);
        Assert.Equal(EngineSpatializer.Gain(70, 1000), positioned.DistanceGain, 9);
        var ambient = sounds.Single(x => x.Ambient);
        Assert.Equal(12, ambient.Distance);
        Assert.Equal(1, ambient.DistanceGain);
    }

    [Fact]
    public void ChangingTheDistanceOfARunningPreviewKeepsTimersAndMovesTheSounds()
    {
        var rig = new Rig();
        rig.Play($"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" \"position\" \"0\" \"soundlevel\" \"SNDLVL_70dB\" {Loop} }} " +
                 "\"playrandom\" { \"time\" \"100\" \"volume\" \"1\" \"pitch\" \"100\" \"position\" \"0\" \"rndwave\" { \"wave\" \"other.wav\" } } }", "s", ListenerSetup.AllPositions(500));
        rig.Run(0.5);
        double timer = rig.Engine.Snapshot().Upcoming.Single().NextPlayTime;
        float before = rig.Mixer.SnapshotVoices().Single().TargetLeft + rig.Mixer.SnapshotVoices().Single().TargetRight;
        int voices = rig.Mixer.SnapshotVoices().Count;

        Assert.True(rig.Engine.UpdateListener(ListenerSetup.AllPositions(100)));
        rig.Run(0.1);

        var snap = rig.Engine.Snapshot();
        Assert.Equal(timer, snap.Upcoming.Single().NextPlayTime); // the waiting shot was not rescheduled
        Assert.Equal(voices, rig.Mixer.SnapshotVoices().Count);   // the loop was not restarted
        Assert.Equal(100, snap.Sounds.Single().Distance);
        var v = rig.Mixer.SnapshotVoices().Single();
        Assert.True(v.TargetLeft + v.TargetRight > before);       // closer is louder

        // A different set of positions changes which sounds exist: the caller has to restart.
        Assert.False(rig.Engine.UpdateListener(ListenerSetup.OnlyPosition(1)));
        Assert.False(rig.Engine.UpdateListener(ListenerSetup.Flat()));
    }

    [Fact]
    public void RestartingForANewListenerStopsEverythingOfThePreviousRun()
    {
        // A 20 s one-shot: after a plain Start it would still be playing next to the next shot of the new run.
        const string script = "\"s\" { \"playrandom\" { \"time\" \"1,1\" \"volume\" \"1\" \"pitch\" \"100\" \"rndwave\" { \"wave\" \"long.wav\" } } }";
        var rig = new Rig(_ => TestWaves.Pcm16(44100 * 20));
        var parsed = SoundscapeScript.Parse(script);
        var program = PreviewProgram.Build(parsed.Find("s")!, new SoundscapeLibrary(new[] { parsed }));
        rig.Engine.Start(program, ListenerSetup.ConsoleCommand());
        rig.Run(2);
        Assert.NotEmpty(rig.Engine.Snapshot().Sounds);

        rig.Engine.Restart(program, ListenerSetup.AllPositions(500));
        rig.Run(0.05);

        Assert.Empty(rig.Engine.Snapshot().Sounds);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.Stopped);
    }

    [Fact]
    public void RestartingStartsLoopsAtFullVolumeWithoutAFadeIn()
    {
        var rig = new Rig();
        var parsed = SoundscapeScript.Parse($"\"s\" {{ \"playlooping\" {{ \"volume\" \"0.6\" {Loop} }} }}");
        var program = PreviewProgram.Build(parsed.Find("s")!, new SoundscapeLibrary(new[] { parsed }));
        rig.Engine.Restart(program, ListenerSetup.ConsoleCommand());
        rig.Run(0.05);

        Assert.Equal(0.6, Assert.Single(rig.Engine.Snapshot().Sounds).EngineVolume, 6);
    }

    [Fact]
    public void LoopRuleWithANonLoopingFileRestartsOnlyWhileFading()
    {
        var rig = new Rig(_ => TestWaves.Pcm16(22050));
        rig.Play($"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "s");
        rig.Run(3.2);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.LoopRestarted);
        rig.Run(1.0);
        Assert.Empty(rig.Engine.Snapshot().Sounds);
    }

    [Fact]
    public void MuteAndSoloSilenceRules()
    {
        var parsed = SoundscapeScript.Parse("\"s\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"a.wav\" } \"playlooping\" { \"volume\" \"1\" \"wave\" \"b.wav\" } }");
        var rules = parsed.Soundscapes[0].Rules;
        var rig = new Rig();
        rig.Engine.Start(parsed.Soundscapes[0], null, ListenerSetup.ConsoleCommand());
        rig.Run(3.5);

        rig.Engine.SetMuted(rules[0].Node, true);
        rig.Run(0.05);
        var sounds = rig.Engine.Snapshot().Sounds;
        Assert.False(sounds.Single(s => s.Wave == "a.wav").Audible);
        Assert.True(sounds.Single(s => s.Wave == "b.wav").Audible);

        rig.Engine.SetMuted(rules[0].Node, false);
        rig.Engine.SetSolo(rules[0].Node, true);
        rig.Run(0.05);
        sounds = rig.Engine.Snapshot().Sounds;
        Assert.True(sounds.Single(s => s.Wave == "a.wav").Audible);
        Assert.False(sounds.Single(s => s.Wave == "b.wav").Audible);

        rig.Engine.SetMuted(rules[0].Node, true);
        rig.Run(0.05);
        Assert.Equal(0f, rig.RenderPeak(1024));
    }

    [Fact]
    public void ForcedVariantPicksTheChosenWave()
    {
        var parsed = SoundscapeScript.Parse("\"s\" { \"playrandom\" { \"time\" \"1\" \"volume\" \"1\" \"pitch\" \"100\" \"rndwave\" { \"wave\" \"a.wav\" \"wave\" \"b.wav\" \"wave\" \"c.wav\" } } }");
        var rig = new Rig();
        rig.Engine.SetForcedVariant(parsed.Soundscapes[0].Rules[0].Node, 2);
        rig.Engine.Start(parsed.Soundscapes[0], null, ListenerSetup.ConsoleCommand());
        rig.Run(10);
        var played = rig.Events.Where(e => e.Kind == PreviewEventKind.RandomPlayed).Select(e => e.Wave).ToList();
        Assert.True(played.Count >= 8);
        Assert.All(played, w => Assert.Equal("c.wav", w));
    }

    [Fact]
    public void MissingFilesAreReported()
    {
        var rig = new Rig(_ => null);
        rig.Play($"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "s");
        rig.Run(0.05);
        var e = Assert.Single(rig.Events, e => e.Kind == PreviewEventKind.MissingFile);
        Assert.Contains("sound/ambient/loop.wav", e.Message);
    }

    [Fact]
    public void StopSilencesEverything()
    {
        var rig = new Rig();
        rig.Play($"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "s");
        rig.Run(1);
        rig.Engine.Stop();
        rig.Run(0.05);
        Assert.Empty(rig.Engine.Snapshot().Sounds);
        Assert.Equal(0, rig.Mixer.VoiceCount);
    }

    [Fact]
    public void ProgramSkipsInactiveConditionals()
    {
        var parsed = SoundscapeScript.Parse("\"s\" { \"playlooping\" { \"volume\" \"1\" \"wave\" \"pc.wav\" \"wave\" \"x360.wav\" [$X360] } }");
        var program = PreviewProgram.Build(parsed.Soundscapes[0]);
        Assert.Equal(new[] { "pc.wav" }, program.AllWaves());
        Assert.True(Conditions.IsActive("[!$X360]"));
        Assert.False(Conditions.IsActive("[$OSX||$X360]"));
    }

    [Fact]
    public void EveryCorpusSoundscapeSimulatesWithoutErrors()
    {
        var scripts = Corpus.Files.Select(SoundscapeScript.Load).ToList();
        var library = new SoundscapeLibrary(scripts);
        var rig = new Rig(_ => TestWaves.Pcm16(200, rate: 8000, marker: TestWaves.LoopMarker.Cue), rate: 8000);
        int count = 0;
        foreach (var soundscape in library.AllSoundscapes)
        {
            rig.Engine.Start(soundscape, library, ListenerSetup.ConsoleCommand());
            rig.Run(2);
            count++;
        }

        Assert.True(count > 500);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.RandomPlayed);
        Assert.Contains(rig.Events, e => e.Kind == PreviewEventKind.LoopReused);
    }

    private sealed class Rig
    {
        public const double Block = (double)Mixer.BlockFrames / 44100;

        public Rig(Func<string, byte[]?>? files = null, int rate = 44100)
        {
            Mixer = new Mixer(rate);
            var loop = TestWaves.Pcm16(44100, marker: TestWaves.LoopMarker.Cue);
            Engine = new PreviewEngine(Mixer, new ClipCache(files ?? (_ => loop)), seed: 7);
            Engine.EventRaised += Events.Add;
        }

        public Mixer Mixer { get; }

        public PreviewEngine Engine { get; }

        public List<PreviewEvent> Events { get; } = new();

        public void Play(string script, string name, ListenerSetup? listener = null)
        {
            var parsed = SoundscapeScript.Parse(script);
            Engine.Start(parsed.Find(name)!, new SoundscapeLibrary(new[] { parsed }), listener ?? ListenerSetup.ConsoleCommand());
        }

        public void Run(double seconds)
        {
            int frames = (int)(seconds * Mixer.SampleRate);
            var buffer = new float[Mixer.BlockFrames * 2];
            while (frames > 0)
            {
                int n = Math.Min(frames, Mixer.BlockFrames);
                Mixer.Read(buffer, 0, n * 2);
                frames -= n;
            }
        }

        public float RenderPeak(int frames)
        {
            var buffer = new float[frames * 2];
            Mixer.Read(buffer, 0, buffer.Length);
            return buffer.Max(Math.Abs);
        }
    }
}

public class ClipCacheTests
{
    [Fact]
    public void CachesHitsAndMissesAndStripsSoundCharacters()
    {
        int reads = 0;
        var cache = new ClipCache(path =>
        {
            reads++;
            return path == "sound/ambient/a.wav" ? TestWaves.Pcm16(10) : null;
        });

        Assert.True(cache.Load(@")ambient\a.wav").Ok);
        Assert.True(cache.Load("ambient/a.wav").Ok);
        Assert.False(cache.Load("ambient/missing.wav").Ok);
        Assert.False(cache.Load("ambient/missing.wav").Ok);
        Assert.Equal(2, reads);
        Assert.Equal(10 * sizeof(float), cache.Bytes);
    }

    [Fact]
    public void EvictsOldestClipsBeyondTheBudget()
    {
        var cache = new ClipCache(_ => TestWaves.Pcm16(1000)) { MaxBytes = 2500 * sizeof(float) };
        cache.Load("a.wav");
        cache.Load("b.wav");
        cache.Load("c.wav");
        Assert.False(cache.TryGet("a.wav", out _));
        Assert.True(cache.TryGet("c.wav", out _));
        Assert.True(cache.Bytes <= cache.MaxBytes);
    }

    [Fact]
    public void CorruptFilesBecomeErrorsNotExceptions()
    {
        var cache = new ClipCache(_ => "RIFF\0\0\0\0WAVEjunk"u8.ToArray());
        var result = cache.Load("x.wav");
        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
    }
}
