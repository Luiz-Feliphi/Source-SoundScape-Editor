using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Dsp;
using SoundscapeTool.Audio.Mixing;

namespace SoundscapeTool.Tests.Audio;

public class DspTests
{
    private const int Rate = 44100;

    private const string SamplePresets = """
        // comment line
        {	0	LINEAR	0.2 0.7 0.0  0.0  80 0.5
            {0	0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 }
        }
        {	1	LINEAR	0.2 0.7 0.0  0.0  80 0.5
            {0	0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 }
        }
        {	2	LINEAR	0.3 0.9	0.0  0.0  70 0.25	// trailing comment
            { RVA  80.0 30.0  4  0.85  1.1  4000  1  0 0  0 0 0 0 0 0 0 }
        }
        {	3	LINEAR	0.2 0.7 0.0  0.0  80 0.5
            { DFR 1.0 3 0.15 }
            { FLT LP 1000 0 LO 1.0 }
            { EFO -30 20.0 200.0 }
        }
        {	4	LINEAR	0.2 0.7 0.0  0.0  80 0.5
            { DLY PLAIN 100 0.5 1.0 0 0 0 0 0 0 0 }
        }
        """;

    private static DspPresetFile Library => DspPresetFile.Parse(SamplePresets);

    private static float[] Impulse(int frames)
    {
        var x = new float[frames];
        x[0] = 1f;
        return x;
    }

    private static float[] Run(DspChannel channel, float[] input)
    {
        var left = (float[])input.Clone();
        var right = (float[])input.Clone();
        channel.Process(left, right);
        return left;
    }

    private static DspChannel Settled(DspPresetFile library, int preset)
    {
        var channel = new DspChannel(Rate, 0.2, new List<string>());
        Assert.True(channel.SetPreset(library, preset));
        Run(channel, new float[Rate]); // lets the 200 ms crossfade finish
        Assert.False(channel.IsCrossfading);
        return channel;
    }

    [Fact]
    public void The_preset_file_is_read_like_DSP_LoadPresetFile()
    {
        var library = Library;
        Assert.Equal(5, library.Count);
        var p = library.Find(2)!;
        Assert.Equal((0.3, 0.9, 70.0, 0.25), (p.MixMin, p.MixMax, p.DbMin, p.DbMixDrop));
        Assert.Equal("SIMPLE", p.Config); // a single processor is always SIMPLE
        Assert.Equal(new[] { "RVA" }, p.Processors.Select(x => x.Type));
        Assert.Equal(4, p.Processors[0].Get(2));

        var chain = library.Find(3)!;
        Assert.Equal("LINEAR", chain.Config);
        Assert.Equal(new[] { "DFR", "FLT", "EFO" }, chain.Processors.Select(x => x.Type));
        Assert.Equal(new double[] { 0, 1000, 0, 0, 1 }, chain.Processors[1].Params.Take(5));
        Assert.Equal("NULL", library.Find(0)!.Processors[0].Type);
    }

    [Fact]
    public void A_low_pass_filter_keeps_low_frequencies_and_removes_high_ones()
    {
        double Gain(double hz)
        {
            var filter = Filter.Create(0, 1000, 0, 0, 1.0, Rate);
            double peak = 0;
            for (int n = 0; n < Rate; n++)
            {
                float y = filter.Process((float)Math.Sin(2 * Math.PI * hz * n / Rate));
                if (n > Rate / 2)
                {
                    peak = Math.Max(peak, Math.Abs(y));
                }
            }

            return peak;
        }

        Assert.InRange(Gain(100), 0.9, 1.1);
        Assert.InRange(Gain(1000), 0.6, 0.8); // -3 dB at the cutoff
        Assert.True(Gain(10000) < 0.15);
    }

    [Fact]
    public void A_high_pass_filter_blocks_DC()
    {
        var filter = Filter.Create(1, 500, 0, 0, 1.0, Rate);
        float last = 0;
        for (int n = 0; n < Rate; n++)
        {
            last = filter.Process(1f);
        }

        Assert.True(Math.Abs(last) < 0.01f);
    }

    [Fact]
    public void A_plain_delay_echoes_after_exactly_its_length()
    {
        var channel = Settled(Library, 4);
        // 100 ms delay, feedback 0.5: the mono average of an impulse of 1 on both channels is 1.
        var y = Run(channel, Impulse(Rate));
        int d = Q.MsToSamples(100, Rate);
        int echo = Enumerable.Range(1, y.Length - 1).First(i => Math.Abs(y[i]) > 1e-4f);
        Assert.Equal(d, echo);
        Assert.True(y[d * 2] < y[d]); // the feedback repeat is quieter
    }

    [Fact]
    public void A_room_reverb_leaves_a_decaying_tail()
    {
        var channel = Settled(Library, 2);
        var y = Run(channel, Impulse(Rate * 2));
        double early = y.Skip(2000).Take(Rate / 4).Sum(v => (double)v * v);
        double late = y.Skip(Rate + 20000).Take(Rate / 4).Sum(v => (double)v * v);
        Assert.True(early > 1e-6);
        Assert.True(late < early);
        Assert.All(y, v => Assert.True(float.IsFinite(v) && Math.Abs(v) < 20));
    }

    [Fact]
    public void Switching_presets_crossfades_over_the_channels_default_time()
    {
        var channel = new DspChannel(Rate, 0.2, new List<string>());
        Assert.True(channel.SetPreset(Library, 2));
        Assert.True(channel.IsCrossfading);
        Run(channel, new float[Rate / 10]);
        Assert.True(channel.IsCrossfading); // 100 ms of 200 ms
        Run(channel, new float[Rate / 5]);
        Assert.False(channel.IsCrossfading);
        Assert.Equal(2, channel.Preset);
        Assert.Equal(0, channel.PreviousPreset);
    }

    [Fact]
    public void Presets_outside_the_file_or_equal_to_the_current_one_are_ignored()
    {
        var channel = new DspChannel(Rate, 0.2, new List<string>());
        Assert.False(channel.SetPreset(Library, -1));
        Assert.False(channel.SetPreset(Library, 99));
        Assert.False(channel.SetPreset(Library, 0));
        Assert.True(channel.SetPreset(Library, 3));
        Assert.False(channel.SetPreset(Library, 3));
    }

    [Fact]
    public void Unported_processors_are_reported_and_pass_the_signal_through()
    {
        var notes = new List<string>();
        var channel = new DspChannel(Rate, 0.2, notes);
        channel.SetPreset(DspPresetFile.Parse(SamplePresets + "{ 5 SIMPLE 0.2 0.7 0 0 80 0.5 { PTC 1 2 3 4 } }"), 5);
        Assert.Contains("PTC", notes);
    }

    private static IDspProcessor Build(string line) =>
        DspFactory.Create(DspPresetFile.Parse("{ 0 SIMPLE 0.2 0.7 0 0 80 0.5 " + line + " }").Find(0)!.Processors[0], Rate, new List<string>());

    [Fact]
    public void An_LFO_outputs_its_table_as_a_tone_at_the_requested_rate_ignoring_the_input()
    {
        var lfo = Build("{ LFO SIN 3000.0 0.0 0.25 }");
        var y = Enumerable.Range(0, Rate).Select(_ => lfo.Process(1f)).ToArray();

        // Peak = 16383 * 0.25 / 32768, never negative (the engine's table is unipolar), and the input has no say.
        Assert.InRange(y.Max(), 0.12, 0.126);
        Assert.True(y.Min() >= 0);
        int crossings = 0;
        double mean = y.Average();
        for (int i = 1; i < y.Length; i++)
        {
            if ((y[i - 1] < mean) != (y[i] < mean))
            {
                crossings++;
            }
        }

        Assert.InRange(crossings / 2.0, 2950, 3050); // cycles in one second
    }

    [Fact]
    public void A_one_shot_LFO_stops_at_the_end_of_its_table()
    {
        var lfo = Build("{ LFO LIN_IN 100.0 1.0 1.0 }");
        float last = 0;
        for (int i = 0; i < Rate; i++)
        {
            last = lfo.Process(0);
        }

        float again = lfo.Process(0);
        Assert.Equal(last, again);
        Assert.True(last > 0.4f);
    }

    [Fact]
    public void An_EFO_gate_passes_loud_sound_and_closes_on_quiet_sound()
    {
        var gate = Build("{ EFO -30 20.0 200.0 }");
        float Tone(int n) => 0.5f * MathF.Sin(n * 0.2f);

        // Loud: after the attack ramp the gate is fully open and the signal is untouched.
        float last = 0;
        int count = Rate;
        for (int n = 0; n < count; n++)
        {
            last = gate.Process(Tone(n));
        }

        Assert.Equal(Tone(count - 1), last, 6);

        // Quiet (-60 dB, under the -30 dB threshold): once the envelope falls, the decay ramp closes the gate completely.
        float quiet = 0;
        for (int n = 0; n < Rate * 4; n++)
        {
            quiet = gate.Process(0.0005f * MathF.Sin(n * 0.2f));
        }

        Assert.Equal(0f, quiet);
    }

    [Fact]
    public void An_EFO_gate_reopens_with_an_attack_ramp()
    {
        var gate = Build("{ EFO -30 20.0 200.0 }");
        for (int n = 0; n < Rate * 4; n++)
        {
            gate.Process(0.0005f);
        }

        // A loud burst: the envelope needs time to reach the threshold, then the gain rises over the 20 ms attack.
        var outs = new List<float>();
        for (int n = 0; n < Rate / 2; n++)
        {
            outs.Add(gate.Process(0.5f));
        }

        Assert.Equal(0f, outs[0]);
        Assert.Equal(0.5f, outs[^1], 5);
        int firstSound = outs.FindIndex(v => v > 0);
        Assert.InRange(outs[firstSound], 0f, 0.5f);
        Assert.True(outs.Skip(firstSound).Take(200).Zip(outs.Skip(firstSound + 1), (a, b) => b >= a - 1e-6f).All(v => v));
    }

    [Fact]
    public void A_static_MDY_is_a_pure_delay_and_the_mix_blends_the_dry_signal()
    {
        var full = Build("{ MDY DLINEAR 100 0.0 1.0 0 0 0 LO 0 0 50 1.0 }");
        var half = Build("{ MDY DLINEAR 100 0.0 1.0 0 0 0 LO 0 0 50 0.5 }");
        int d = Q.MsToSamples(100, Rate);
        var a = new float[d + 2];
        var b = new float[d + 2];
        for (int n = 0; n < a.Length; n++)
        {
            float x = n == 0 ? 1f : 0f;
            a[n] = full.Process(x);
            b[n] = half.Process(x);
        }

        Assert.Equal(0f, a[0]);
        Assert.Equal(1f, a[d], 5);
        Assert.Equal(0.5f, b[0], 5); // half dry
        Assert.Equal(0.5f, b[d], 5); // half wet
    }

    [Fact]
    public void A_modulated_MDY_moves_its_delay_and_stays_finite()
    {
        var mdy = Build("{ MDY PLAIN 500.0 0.4 1.0 0 0 0 LO 20.0 0.5 15 1.0 }");
        var rnd = new Random(1);
        float peak = 0;
        for (int n = 0; n < Rate * 5; n++)
        {
            float y = mdy.Process((float)(rnd.NextDouble() - 0.5));
            Assert.True(float.IsFinite(y));
            peak = Math.Max(peak, Math.Abs(y));
        }

        Assert.True(peak > 0 && peak < 10);
    }

    [Fact]
    public void LFO_EFO_and_MDY_are_no_longer_reported_as_unported()
    {
        var notes = new List<string>();
        var library = DspPresetFile.Parse(SamplePresets + "{ 5 LINEAR 0.2 0.7 0 0 80 0.5 { LFO SIN 3000 0 0.25 } { EFO -30 20 200 } { MDY PLAIN 100 0.0 1.0 0 0 0 LO 0 0 50 1.0 } { PTC 1 2 3 4 } }");
        var channel = new DspChannel(Rate, 0.2, notes);
        channel.SetPreset(library, 5);
        Assert.Equal(new[] { "PTC" }, notes);
    }

    [Fact]
    public void The_wet_share_follows_SND_GetDspMix()
    {
        var p = DspMixParams.Default;
        // Far, loud sound: dsp_mix_max. Near, loud sound: dsp_mix_min.
        Assert.Equal(0.8, DspBus.GetDspMix(p, 5000, 100), 9);
        Assert.Equal(0.2, DspBus.GetDspMix(p, 0, 100), 9);
        Assert.Equal(0.5, DspBus.GetDspMix(p, 720, 100), 9);
        // Quiet sounds (≤ dsp_db_min) get dsp_db_mixdrop of that; ambient sounds are 12 units away at level 0.
        Assert.Equal((0.2 + (0.6 * 12 / 1440)) * 0.5, DspBus.GetDspMix(p, 12, 0), 9);
        Assert.Equal(0, DspBus.GetDspMix(p, 500, 100, dopplerWave: true));
    }

    [Fact]
    public void A_room_preset_takes_effect_at_the_next_block_and_gives_new_sounds_its_mix_range()
    {
        var mixer = new Mixer(Rate) { Dsp = new DspBus(Rate) };
        mixer.Dsp.SetLibrary(Library);
        mixer.Dsp.SetCvars(2, 0);
        Assert.Equal(DspMixParams.Default, mixer.Dsp.CurrentMix);
        mixer.Read(new float[Mixer.BlockFrames * 2], 0, Mixer.BlockFrames * 2);
        Assert.Equal(new DspMixParams(0.3, 0.9, 70, 0.25), mixer.Dsp.CurrentMix);
        Assert.True(mixer.Dsp.RoomActive);
    }

    [Fact]
    public void The_automatic_room_preset_needs_map_geometry_so_the_room_stays_dry()
    {
        var mixer = new Mixer(Rate) { Dsp = new DspBus(Rate) };
        mixer.Dsp.SetLibrary(Library);
        mixer.Dsp.SetCvars(1, 0);
        mixer.Read(new float[Mixer.BlockFrames * 2], 0, Mixer.BlockFrames * 2);
        Assert.False(mixer.Dsp.RoomActive);
        Assert.Equal((1f, 0f), mixer.Dsp.Split(0.5));
    }

    [Fact]
    public void Dsp_volume_scales_the_wet_send_and_below_one_the_dry_loss()
    {
        var mixer = new Mixer(Rate) { Dsp = new DspBus(Rate) };
        mixer.Dsp.SetLibrary(Library);
        mixer.Dsp.SetCvars(2, 0);
        mixer.Read(new float[Mixer.BlockFrames * 2], 0, Mixer.BlockFrames * 2);

        mixer.Dsp.Volume = 1.0;
        Assert.Equal((0.5f, 0.5f), mixer.Dsp.Split(0.5));
        mixer.Dsp.Volume = 2.0;
        Assert.Equal((0.5f, 1.0f), mixer.Dsp.Split(0.5)); // wet capped at 1, dry not reduced further
        mixer.Dsp.Volume = 0.5;
        Assert.Equal((0.75f, 0.25f), mixer.Dsp.Split(0.5));
    }

    [Fact]
    public void A_voice_sent_to_the_room_leaves_a_reverb_tail_after_it_ends()
    {
        var mixer = new Mixer(Rate) { Dsp = new DspBus(Rate) };
        mixer.Dsp.SetLibrary(Library);
        mixer.Dsp.SetCvars(2, 0);
        var clip = SoundscapeTool.Audio.Decoding.AudioDecoder.Decode(TestWaves.Pcm16(Rate / 10, value: 16384), "t.wav");
        var voice = mixer.Play(clip, 1f, 1f);
        voice.DspMix = 0.8f;

        var buffer = new float[Rate * 2];
        mixer.Read(buffer, 0, buffer.Length);

        // The clip is 100 ms long; one second later the dry sound is gone but the reverb is still audible.
        double tail = 0;
        for (int i = (int)(Rate * 0.3) * 2; i < (int)(Rate * 0.6) * 2; i++)
        {
            tail += Math.Abs(buffer[i]);
        }

        Assert.True(voice.Finished);
        Assert.True(tail > 1.0, $"tail {tail}");
        Assert.All(buffer, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void Without_a_room_preset_the_mix_is_unchanged()
    {
        var dry = new Mixer(Rate);
        var wet = new Mixer(Rate) { Dsp = new DspBus(Rate) };
        wet.Dsp!.SetLibrary(Library);
        var clip = SoundscapeTool.Audio.Decoding.AudioDecoder.Decode(TestWaves.Pcm16(2000, value: 8000), "t.wav");
        dry.Play(clip, 0.5f, 0.25f);
        var v = wet.Play(clip, 0.5f, 0.25f);
        v.DspMix = 0.7f;
        var a = new float[2048];
        var b = new float[2048];
        dry.Read(a, 0, a.Length);
        wet.Read(b, 0, b.Length);
        Assert.Equal(a, b);
    }

    /// <summary>Every preset of a real game's file builds and renders without blowing up (skipped when no game file is around).</summary>
    [Fact]
    public void Every_preset_of_a_real_game_file_renders_finite_audio()
    {
        string? path = new[]
        {
            Environment.GetEnvironmentVariable("SSTOOL_DSP_PRESETS"),
        }.FirstOrDefault(p => p is not null && File.Exists(p));
        if (path is null)
        {
            return;
        }

        var library = DspPresetFile.Parse(File.ReadAllText(path));
        Assert.True(library.Count > 100);
        foreach (var id in library.Presets.Keys)
        {
            var channel = new DspChannel(Rate, 0.0001, new List<string>());
            channel.SetPreset(library, id);
            var left = new float[Rate / 2];
            var right = new float[Rate / 2];
            left[0] = right[0] = 0.5f;
            for (int n = 1; n < left.Length; n++)
            {
                left[n] = right[n] = 0.2f * MathF.Sin(n * 0.05f);
            }

            channel.Process(left, right);
            Assert.True(left.All(v => float.IsFinite(v) && Math.Abs(v) < 100), $"preset {id}");
        }
    }
}
