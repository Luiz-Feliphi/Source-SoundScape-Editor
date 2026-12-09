using System.Numerics;
using SoundscapeTool.Audio.Mixing;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.Validation;
using SoundscapeTool.Preview;
using SoundscapeTool.Tests.Audio;

namespace SoundscapeTool.Tests.Preview;

/// <summary>Behaviour that differs between engine branches, as read from TF2's and Garry's Mod's client.dll.</summary>
public sealed class EngineProfileTests
{
    private const string Loop = "\"wave\" \"loop.wav\"";

    [Fact]
    public void Curved_fade_follows_a_quarter_sine_up_and_a_quarter_cosine_down()
    {
        double t = 0, rate = 1 / 3.0;
        Assert.Equal(Math.Sin(Math.PI / 4), PreviewEngine.CurvedFadeStep(0, 1, ref t, ref rate, 1.5), 9);
        t = 0;
        Assert.Equal(Math.Cos(Math.PI / 4), PreviewEngine.CurvedFadeStep(1, 0, ref t, ref rate, 1.5), 9);
        Assert.Equal(0.25, PreviewEngine.CurvedFadeStep(1, 0.25, ref t, ref rate, 2), 9);
        Assert.Equal(1, t);
        Assert.Equal(0, rate);
    }

    [Fact]
    public void Garrys_mod_fadetime_sets_how_fast_the_loops_fade_in_and_other_engines_ignore_it()
    {
        string script = $"\"s\" {{ \"fadetime\" \"1\" \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}";

        var gmod = new Rig(EngineProfile.GarrysMod);
        gmod.Play(script, "s");
        gmod.Run(0.5);
        Assert.Equal(Math.Sin(0.5 * Math.PI / 2), Volume(gmod), 1);
        Assert.Contains(gmod.Events, e => e.Kind == PreviewEventKind.FadeTimeSet);
        gmod.Run(0.6);
        Assert.Equal(1, Volume(gmod), 6);

        var tf2 = new Rig(EngineProfile.Source2013);
        tf2.Play(script, "s");
        tf2.Run(0.5);
        Assert.Equal(0.5 / 3, Volume(tf2), 1); // linear over soundscape_fadetime (3 s)
        Assert.DoesNotContain(tf2.Events, e => e.Kind == PreviewEventKind.FadeTimeSet);
    }

    [Fact]
    public void Fadetime_1_fades_linearly_in_one_second_on_the_engine_source_profile_and_0_falls_back_to_the_convar()
    {
        var rig = new Rig(EngineProfile.EngineSource);
        rig.Play($"\"s\" {{ \"fadetime\" \"1.0\" \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "s");
        rig.Run(0.5);
        Assert.Equal(0.5, Volume(rig), 1);
        rig.Run(0.6);
        Assert.Equal(1, Volume(rig), 6);

        var zero = new Rig(EngineProfile.EngineSource);
        zero.Play($"\"s\" {{ \"fadetime\" \"0\" \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "s");
        zero.Run(0.5);
        Assert.Equal(0.5 / 3, Volume(zero), 1); // soundscape_fadetime, 3 s
    }

    [Fact]
    public void Fadetime_of_a_nested_soundscape_is_ignored()
    {
        string script = $"\"outer\" {{ \"playsoundscape\" {{ \"name\" \"inner\" }} }} \"inner\" {{ \"fadetime\" \"0.2\" \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}";
        var rig = new Rig(EngineProfile.GarrysMod);
        rig.Play(script, "outer");
        rig.Run(1.5); // 3 s curve: sin(0.5·π/2)
        Assert.Equal(Math.Sin(0.25 * Math.PI), Volume(rig), 1);
    }

    [Fact]
    public void Origin_places_garrys_mod_sounds_at_a_point_of_the_map()
    {
        string script = $"\"s\" {{ \"playlooping\" {{ \"volume\" \"0.5\" \"origin\" \"0, 200, 0\" {Loop} }} " +
                        "\"playrandom\" { \"time\" \"10\" \"volume\" \"1\" \"pitch\" \"100\" \"origin\" \"300,0,0\" \"rndwave\" { \"wave\" \"r.wav\" } } }";
        var listener = ListenerSetup.ConsoleCommand().At(Vector3.Zero, 0);

        var gmod = new Rig(EngineProfile.GarrysMod);
        gmod.Play(script, "s", listener);
        gmod.Run(0.05);
        var loop = Assert.Single(gmod.Engine.Snapshot().Sounds);
        Assert.False(loop.Ambient);
        Assert.Equal(200, loop.Distance, 3);
        var random = Assert.Single(gmod.Engine.Snapshot().Upcoming);
        Assert.False(random.Ambient);
        Assert.False(random.RandomPosition);

        var tf2 = new Rig(EngineProfile.Source2013);
        tf2.Play(script, "s", listener);
        tf2.Run(0.05);
        Assert.True(Assert.Single(tf2.Engine.Snapshot().Sounds).Ambient);
        Assert.True(Assert.Single(tf2.Engine.Snapshot().Upcoming).Ambient);
    }

    [Fact]
    public void Ambientoriginoverride_places_unpositioned_sounds_and_beats_random_on_random_rules()
    {
        string script = $"\"outer\" {{ \"playsoundscape\" {{ \"name\" \"inner\" \"ambientoriginoverride\" \"64 , 0, 0\" }} }} " +
                        $"\"inner\" {{ \"playlooping\" {{ \"volume\" \"1\" {Loop} }} " +
                        "\"playrandom\" { \"time\" \"10\" \"volume\" \"1\" \"pitch\" \"100\" \"position\" \"random\" \"rndwave\" { \"wave\" \"r.wav\" } } }";
        var rig = new Rig(EngineProfile.GarrysMod);
        rig.Play(script, "outer", ListenerSetup.ConsoleCommand().At(Vector3.Zero, 0));
        rig.Run(0.05);
        var loop = Assert.Single(rig.Engine.Snapshot().Sounds);
        Assert.False(loop.Ambient);
        Assert.Equal(64, loop.Distance, 3);
        Assert.False(Assert.Single(rig.Engine.Snapshot().Upcoming).RandomPosition);
    }

    [Fact]
    public void Garrys_mod_radius_curve_matches_its_client_dll()
    {
        Assert.Equal(1, PreviewEngine.RadiusVolume(0.3, 50, 100, 0.01));
        Assert.Equal(1 / 1.5, PreviewEngine.RadiusVolume(0.3, 200, 100, 0.01), 9);
        Assert.Equal(1 / 50.5, PreviewEngine.RadiusVolume(0.3, 10000, 100, 0.01), 9);
        Assert.Equal(0.5 + ((0.01 - 0.5) * 0.1), PreviewEngine.RadiusVolume(0.5, 10001, 100, 0.1), 9); // past 100 r: eases to 0.01
    }

    [Fact]
    public void Garrys_mod_radius_replaces_the_loop_volume_by_the_distance()
    {
        string script = $"\"s\" {{ \"playlooping\" {{ \"volume\" \"0.2\" \"origin\" \"300,0,0\" \"radius\" \"100\" {Loop} }} }}";
        var rig = new Rig(EngineProfile.GarrysMod);
        rig.Play(script, "s", ListenerSetup.ConsoleCommand().At(Vector3.Zero, 0));
        rig.Run(0.5);
        var loop = Assert.Single(rig.Engine.Snapshot().Sounds);
        Assert.Equal(0.5, loop.EngineVolume, 3); // 1 / (1 + 0.5 × (300 − 100) / 100)

        var tf2 = new Rig(EngineProfile.Source2013);
        tf2.Play(script.Replace("\"origin\" \"300,0,0\" ", string.Empty), "s", ListenerSetup.ConsoleCommand());
        tf2.Run(4);
        Assert.Equal(0.2, Assert.Single(tf2.Engine.Snapshot().Sounds).EngineVolume, 3); // TF2 does not read radius
    }

    [Fact]
    public void Garrys_mod_honours_position_random_on_loops_and_the_2013_code_reads_it_as_position_0()
    {
        string script = $"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" \"position\" \"random\" {Loop} }} }}";
        var gmod = new Rig(EngineProfile.GarrysMod);
        gmod.Play(script, "s", ListenerSetup.NoPositions());
        gmod.Run(0.05);
        Assert.Equal(ListenerSetup.DefaultSoundRadius, Assert.Single(gmod.Engine.Snapshot().Sounds).Distance, 3);

        var tf2 = new Rig(EngineProfile.Source2013);
        tf2.Play(script, "s", ListenerSetup.NoPositions());
        tf2.Run(0.05);
        Assert.Empty(tf2.Engine.Snapshot().Sounds); // position 0 does not exist for this listener
    }

    [Fact]
    public void Every_profile_writes_snd_soundmixer()
    {
        // TF2 and Garry's Mod compare "Soundmixer" in the same key handler as dsp_player and playlooping (client.dll x64).
        string script = $"\"s\" {{ \"soundmixer\" \"Underwater_Mix\" \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}";
        foreach (var profile in EngineProfile.All)
        {
            var rig = new Rig(profile);
            rig.Play(script, "s");
            rig.Run(0.05);
            Assert.Contains(rig.Events, e => e.Message.Contains("Underwater_Mix"));
        }
    }

    [Fact]
    public void Moving_the_listener_re_places_sounds_given_as_a_world_point()
    {
        string script = $"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" \"origin\" \"100, 0, 0\" {Loop} }} }}";
        var rig = new Rig(EngineProfile.GarrysMod);
        var listener = ListenerSetup.ConsoleCommand();
        rig.Play(script, "s", listener.At(Vector3.Zero, 0));
        rig.Run(0.05);
        Assert.True(rig.Engine.UpdateListener(listener.At(new Vector3(100, 300, 0), 0)));
        rig.Run(0.05);
        Assert.Equal(300, Assert.Single(rig.Engine.Snapshot().Sounds).Distance, 3);
    }

    [Fact]
    public void A_world_point_is_placed_by_the_listener_yaw()
    {
        var at0 = ListenerSetup.ConsoleCommand().At(Vector3.Zero, 0);
        Assert.Equal(0, at0.Place(new Vector3(50, 0, 0)).Azimuth, 6);     // ahead
        Assert.Equal(-90, at0.Place(new Vector3(0, 50, 0)).Azimuth, 6);   // +Y is the left side
        var at90 = ListenerSetup.ConsoleCommand().At(Vector3.Zero, 90);
        Assert.Equal(0, at90.Place(new Vector3(0, 50, 0)).Azimuth, 6);
    }

    [Theory]
    [InlineData("source2013", "fadetime", true)]
    [InlineData("garrysmod", "fadetime", false)]
    [InlineData("garrysmod", "soundmixer", false)]
    [InlineData("source2013", "soundmixer", false)]
    [InlineData("engine-source", "soundmixer", false)]
    public void The_validator_reports_soundscape_keys_the_chosen_engine_does_not_read(string profile, string key, bool reported)
    {
        var script = SoundscapeScript.Parse($"\"s\" {{ \"{key}\" \"1\" \"playlooping\" {{ \"volume\" \"1\" {Loop} }} }}", "t.txt");
        var result = SoundscapeValidator.Validate(script, profile: EngineProfile.Find(profile));
        Assert.Equal(reported, result.Any(d => d.Code == Codes.NotReadByEngine && d.Message.Contains(key)));
    }

    [Fact]
    public void The_validator_checks_origin_points_and_says_which_engine_reads_them()
    {
        var script = SoundscapeScript.Parse($"\"s\" {{ \"playlooping\" {{ \"volume\" \"1\" \"origin\" \"12 34\" {Loop} }} }}", "t.txt");
        Assert.Contains(SoundscapeValidator.Validate(script, profile: EngineProfile.GarrysMod), d => d.Code == Codes.OriginFormat);
        var tf2 = SoundscapeValidator.Validate(script, profile: EngineProfile.Source2013);
        Assert.Contains(tf2, d => d.Code == Codes.NotReadByEngine && d.Message.Contains("Garry's Mod"));
        Assert.DoesNotContain(tf2, d => d.Code == Codes.UnknownKey);
    }

    [Fact]
    public void Each_profile_reads_every_key_the_corpus_uses_in_its_place()
    {
        foreach (var profile in EngineProfile.All)
        {
            Assert.True(profile.Reads(KeyScope.Looping, Keys.Wave));
            Assert.True(profile.Reads(KeyScope.Random, Keys.RndWave));
            Assert.True(profile.Reads(KeyScope.Nested, Keys.PositionOverride));
            Assert.False(profile.Reads(KeyScope.Soundscape, Keys.DspSpatial));
            Assert.False(profile.Reads(KeyScope.Soundscape, Keys.PositionOverride)); // a playsoundscape key, not a soundscape one
        }

        Assert.Equal(EngineProfile.GarrysMod, EngineProfile.ForGameFolder("garrysmod"));
        Assert.Equal(EngineProfile.Source2013, EngineProfile.ForGameFolder("tf"));
    }

    private static double Volume(Rig rig) => Assert.Single(rig.Engine.Snapshot().Sounds).EngineVolume;

    private sealed class Rig
    {
        public Rig(EngineProfile profile)
        {
            Mixer = new Mixer(44100);
            var loop = TestWaves.Pcm16(44100, marker: TestWaves.LoopMarker.Cue);
            Engine = new PreviewEngine(Mixer, new ClipCache(_ => loop), seed: 7) { Profile = profile };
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
            var buffer = new float[Mixer.BlockFrames * 2];
            for (int frames = (int)(seconds * Mixer.SampleRate); frames > 0; frames -= Mixer.BlockFrames)
            {
                Mixer.Read(buffer, 0, Math.Min(frames, Mixer.BlockFrames) * 2);
            }
        }
    }
}
