using SoundscapeTool.Audio.Mixing;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Preview;
using SoundscapeTool.Tests.Audio;

namespace SoundscapeTool.Tests.Preview;

/// <summary>scripts/soundmixers.txt and the engine's MXR_* behaviour (engine/audio/private/snd_dma.cpp, 2018 source).</summary>
public sealed class SoundMixerTests
{
    private const string File = """
        // comment line
        "GROUPRULES"
        {
        //  group             dir              class     chan           min   max  pri  ducked causes pct thresh
            "Ambient_Wind"    "ambient/wind"   ""        ""             ""    ""   "20" "1"    "0"    "60" "40"
            "Loud"            ""               ""        ""             "120" ""   "50" "0"    "1"    "100" "20"
            "Player"          ""               "Player"  ""             ""    ""   "50" "0"    "0"    "100" "40"
            "Npc_Static"      ""               "NPC"     "CHAN_STATIC"  ""    ""   "50" "0"    "0"    "100" "40"
            "All"             ""               ""        ""             ""    ""   "10" "0"    "0"    "100" "40"
        }
        "Default_Mix"
        {
            "All"   "1.0"
        }
        "Quiet_Wind"
        {
            "Ambient_Wind"  "0.25"
            "All"           "0.5"
            "Missing_Group" "0.1"
        }
        """;

    [Fact]
    public void The_file_is_read_like_MXR_LoadAllSoundMixers()
    {
        var file = SoundMixerFile.Parse(File);
        Assert.Equal(5, file.Rules.Count);
        Assert.Equal(new[] { "Default_Mix", "Quiet_Wind" }, file.Mixers.Select(m => m.Name));

        var wind = file.Rules[0];
        Assert.Equal((-1, -1, -1, 20, true, false), (wind.Channel, wind.SoundLevelMin, wind.SoundLevelMax, wind.Priority, wind.IsDucked, wind.CausesDucking));
        Assert.Equal(0.6, wind.DuckTargetPercent, 6);
        Assert.Equal(0.4, wind.DuckerThreshold, 6);
        Assert.Equal(SoundMixerFile.ChanStatic, file.Rules[3].Channel);
        Assert.Single(file.Warnings); // Missing_Group is skipped (the engine would write outside its table)
    }

    [Fact]
    public void A_sound_joins_every_group_whose_row_matches_in_file_order()
    {
        var file = SoundMixerFile.Parse(File);
        string[] Names(int[] ids) => ids.Select(i => file.GroupName(i)!).ToArray();

        // Ambient soundscape sound: from the local player, CHAN_STATIC, SNDLVL_NONE.
        Assert.Equal(new[] { "Ambient_Wind", "Player", "All" }, Names(file.Groups("ambient/wind/wind_gust.wav", "CTFPlayer", 6, 0)));
        // Positioned: from the world; the level decides "Loud".
        Assert.Equal(new[] { "Loud", "All" }, Names(file.Groups(")ambient\\machines\\hum.wav", "CWorld", 6, 140)));
        Assert.Equal(new[] { "All" }, Names(file.Groups("ambient/machines/hum.wav", "CWorld", 6, 75)));
    }

    [Fact]
    public void The_first_group_the_mixer_sets_decides_the_volume_and_unknown_names_keep_the_previous_mixer()
    {
        var state = new SoundMixerState(SoundMixerFile.Parse(File));
        var file = state.File;
        int[] windGroups = file.Groups("ambient/wind/a.wav", "CTFPlayer", 6, 0);

        Assert.Equal(1, state.Volume(windGroups, out _)); // no mixer selected yet
        Assert.True(state.SetCurrent("default_mix"));
        Assert.Equal(1.0, state.Volume(windGroups, out int used));
        Assert.Equal("All", file.GroupName(used)); // Default_Mix does not set Ambient_Wind or Player

        Assert.True(state.SetCurrent("Quiet_Wind"));
        Assert.Equal(0.25, state.Volume(windGroups, out used));
        Assert.Equal("Ambient_Wind", file.GroupName(used));

        Assert.False(state.SetCurrent("No_Such_Mix"));
        Assert.Equal("Quiet_Wind", state.Current!.Name);
    }

    [Fact]
    public void Ducking_steps_every_tenth_of_a_second_with_attack_and_release_times()
    {
        var state = new SoundMixerState(SoundMixerFile.Parse(File));
        state.SetCurrent("Quiet_Wind");
        var file = state.File;
        int[] wind = file.Groups("ambient/wind/a.wav", "CTFPlayer", 6, 0);
        int[] loud = file.Groups("weapons/boom.wav", "CWorld", 6, 140);
        int windId = wind[0];

        // "Loud" (priority 50, causes ducking, threshold 0.2) is above its threshold: Ambient_Wind (priority 20) ducks to 60 %.
        // Frames 0.125 s apart (exact in binary; 0.1 steps drift below the engine's 0.1 s gate and skip updates, as they would in game).
        double t = 0;
        for (int i = 0; i < 5; i++, t += 0.125)
        {
            state.UpdateDucking(t, new[] { (wind, 1.0), (loud, 0.5) });
        }

        Assert.Equal(0.6, state.DuckVolume(windId), 6); // 0.4 × (0.1 / 0.5) per update → 5 updates
        Assert.Equal(0.25 * 0.6, state.Volume(wind, out _), 6);

        state.UpdateDucking(t - 0.05, new[] { (wind, 1.0) }); // less than 0.1 s after the last update: ignored
        Assert.Equal(0.6, state.DuckVolume(windId), 6);

        for (int i = 0; i < 25; i++, t += 0.125)
        {
            state.UpdateDucking(t, new[] { (wind, 1.0) });
        }

        Assert.Equal(1.0, state.DuckVolume(windId), 6); // released over 2.5 s
    }

    [Fact]
    public void An_auditioned_file_feeds_the_duckers_like_a_game_sound()
    {
        // "Loud" (≥ 120 dB) cannot match a 75 dB file, so this file adds a ducking rule by directory.
        string file = File.Replace("\"Player\" ", "\"Weapons\"  \"weapons\" \"\" \"\" \"\" \"\" \"60\" \"0\" \"1\" \"100\" \"10\"\n    \"Player\" ");
        var mixer = new Mixer(44100);
        var loop = TestWaves.Pcm16(44100, marker: TestWaves.LoopMarker.Cue);
        var engine = new PreviewEngine(mixer, new ClipCache(_ => loop), seed: 1) { PlayerClassName = "CTFPlayer" };
        engine.SetSoundMixers(SoundMixerFile.Parse(file));
        var script = SoundscapeScript.Parse("\"s\" { \"soundmixer\" \"Default_Mix\" \"playlooping\" { \"volume\" \"1\" \"wave\" \"ambient/wind/loop.wav\" } }");
        engine.Start(script.Find("s")!, new SoundscapeLibrary(new[] { script }), ListenerSetup.ConsoleCommand());
        var buffer = new float[Mixer.BlockFrames * 2];
        void Run(double seconds)
        {
            for (int frames = (int)(44100 * seconds); frames > 0; frames -= Mixer.BlockFrames)
            {
                mixer.Read(buffer, 0, buffer.Length);
            }
        }

        Run(1);
        Assert.Equal(1.0, Assert.Single(engine.Snapshot().Sounds).MixVolume, 3);

        var shot = mixer.Play(SoundscapeTool.Audio.Decoding.AudioDecoder.Decode(TestWaves.Pcm16(44100 * 5), "w.wav"), 1f, 1f, tag: "file");
        engine.SetExternalSound(shot, "weapons/shotgun.wav");
        Run(1);
        Assert.Equal(0.6, engine.Snapshot().Sounds.Single(s => s.FromLoopRule).MixVolume, 2); // Ambient_Wind ducked to 60 %
    }

    /// <summary>The installed games' own files (TF2 keeps it in a VPK, Garry's Mod loose); passes trivially when neither is installed.</summary>
    [Fact]
    public void Installed_games_soundmixers_parse_with_a_default_mix()
    {
        List<SoundscapeTool.SourceFs.Installations.GameInstallation> games;
        try
        {
            games = SoundscapeTool.SourceFs.Installations.SteamDiscovery.FindInstallations().Where(i => i.SteamAppId is 4000 or 440 && i.Exists).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var game in games)
        {
            using var fs = SoundscapeTool.SourceFs.GameFileSystem.FromGameInfo(game.LoadGameInfo());
            var found = fs.Find("scripts/soundmixers.txt");
            Assert.True(found is not null, $"{game.Name}: no scripts/soundmixers.txt");
            using var reader = new StreamReader(found!.Open());
            var file = SoundMixerFile.Parse(reader.ReadToEnd());
            Assert.True(file.Rules.Count > 10, game.Name);
            Assert.NotNull(file.Find("Default_Mix"));
            // TF2's file (tf2_misc_dir.vpk) keeps HL2 mixer lines for groups it no longer defines (AHELI_WEAPON…): the engine writes them
            // to index -1, past the end of the mixer's name, so they change nothing. Anything else would be a parsing problem.
            Assert.All(file.Warnings, w => Assert.Contains("sets unknown group", w));
            Assert.All(file.Mixers, m => Assert.NotEmpty(m.GroupVolumes));
        }
    }

    [Fact]
    public void The_preview_applies_the_soundscape_mixer_to_the_sounds_it_plays()
    {
        var mixer = new Mixer(44100);
        var loop = TestWaves.Pcm16(44100, marker: TestWaves.LoopMarker.Cue);
        var engine = new PreviewEngine(mixer, new ClipCache(_ => loop), seed: 1) { Profile = EngineProfile.Source2013, PlayerClassName = "CTFPlayer" };
        var events = new List<PreviewEvent>();
        engine.EventRaised += events.Add;
        engine.SetSoundMixers(SoundMixerFile.Parse(File));

        var script = SoundscapeScript.Parse("\"s\" { \"soundmixer\" \"Quiet_Wind\" \"playlooping\" { \"volume\" \"1\" \"wave\" \"ambient/wind/loop.wav\" } }");
        engine.Start(script.Find("s")!, new SoundscapeLibrary(new[] { script }), ListenerSetup.ConsoleCommand());
        var buffer = new float[Mixer.BlockFrames * 2];
        for (int frames = 44100 * 4; frames > 0; frames -= Mixer.BlockFrames)
        {
            mixer.Read(buffer, 0, buffer.Length);
        }

        var sound = Assert.Single(engine.Snapshot().Sounds);
        Assert.Equal("Ambient_Wind", sound.MixGroup);
        Assert.Equal(0.25, sound.MixVolume, 6);
        Assert.Contains(events, e => e.Kind == PreviewEventKind.SoundMixerChanged && e.Message.Contains("Quiet_Wind"));
    }
}
