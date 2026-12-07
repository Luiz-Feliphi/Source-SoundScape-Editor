using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Editing;
using SoundscapeTool.Audio.Effects;

namespace SoundscapeTool.Tests.Audio;

/// <summary>The Effects Studio's processing really changes the audio, the way each effect says it does.</summary>
public class EffectStudioDspTests
{
    private const int Rate = 44100;

    private static float[] Sine(double hz, double seconds, float amp = 0.5f, int channels = 1)
    {
        int frames = (int)(Rate * seconds);
        var s = new float[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            for (int c = 0; c < channels; c++)
            {
                s[(f * channels) + c] = amp * MathF.Sin(2 * MathF.PI * (float)hz * f / Rate);
            }
        }

        return s;
    }

    private static float[] Noise(int frames, float amp, int seed = 1)
    {
        var r = new Random(seed);
        return Enumerable.Range(0, frames).Select(_ => (float)((r.NextDouble() * 2) - 1) * amp).ToArray();
    }

    private static double Rms(float[] s, int from = 0, int to = -1)
    {
        to = to < 0 ? s.Length : to;
        double sum = 0;
        for (int i = from; i < to; i++)
        {
            sum += s[i] * s[i];
        }

        return Math.Sqrt(sum / Math.Max(1, to - from));
    }

    private static float[] Run(string id, float[] input, int channels = 1, Dictionary<string, double>? values = null)
    {
        var s = (float[])input.Clone();
        EffectCatalog.Get(id).Process(s, channels, Rate, values);
        return s;
    }

    [Fact]
    public void Every_effect_changes_a_rich_signal_and_keeps_it_finite()
    {
        // A chord plus noise and a click, stereo with different sides, so every effect has something to work on.
        var left = Sine(220, 1, 0.3f);
        var right = Sine(330, 1, 0.3f);
        var noise = Noise(left.Length, 0.05f);
        var input = new float[left.Length * 2];
        for (int f = 0; f < left.Length; f++)
        {
            input[f * 2] = left[f] + noise[f] + (f == 20000 ? 1.5f : 0);
            input[(f * 2) + 1] = right[f] + noise[f];
            if (f > left.Length * 3 / 4)
            {
                input[f * 2] *= 0.003f; // a quiet tail for the level-dependent effects (gate, expander)
                input[(f * 2) + 1] *= 0.003f;
            }
        }

        foreach (var effect in EffectCatalog.All)
        {
            // Effects whose default is "no change" get their first non-default preset.
            var values = effect.Presets.Count > 1 ? effect.Presets[1].Values : effect.Defaults();
            var output = Run(effect.Id, input, 2, new Dictionary<string, double>(values));
            Assert.True(output.All(float.IsFinite), $"{effect.Name} produced NaN or infinity.");
            double diff = Rms(output.Zip(input, (a, b) => a - b).ToArray());
            Assert.True(diff > 1e-4, $"{effect.Name} did not change the audio (difference {diff}).");
        }
    }

    [Fact]
    public void Every_preset_matches_its_effect_parameters()
    {
        foreach (var effect in EffectCatalog.All)
        {
            foreach (var preset in effect.Presets)
            {
                Assert.Equal(effect.Parameters.Select(p => p.Id).OrderBy(x => x), preset.Values.Keys.OrderBy(x => x));
            }
        }
    }

    [Fact]
    public void Lowpass_keeps_low_and_removes_high_frequencies()
    {
        var values = new Dictionary<string, double> { ["freq"] = 1000, ["stages"] = 2 };
        double low = Rms(Run("lowpass", Sine(200, 0.5), values: values), 5000);
        double high = Rms(Run("lowpass", Sine(8000, 0.5), values: values), 5000);
        Assert.InRange(low, 0.33, 0.37); // a 0.5 amplitude sine has 0.354 RMS
        Assert.True(high < 0.01, $"8 kHz should be ~70 dB down, RMS {high}");
    }

    [Fact]
    public void Frequency_response_of_the_notch_dips_at_its_frequency()
    {
        var effect = EffectCatalog.Get("notch");
        var values = new Dictionary<string, double> { ["freq"] = 1000, ["q"] = 8 };
        var db = EffectAnalysis.FrequencyResponse(effect, values, Rate, new[] { 200.0, 1000.0, 5000.0 });
        Assert.InRange(db[0], -1, 1);
        Assert.True(db[1] < -20, $"notch depth {db[1]} dB");
        Assert.InRange(db[2], -1, 1);
    }

    [Fact]
    public void Echo_repeats_an_impulse_at_the_delay_time_with_decaying_gain()
    {
        var effect = EffectCatalog.Get("echo");
        var values = new Dictionary<string, double> { ["delay"] = 100, ["feedback"] = 0.5, ["gain"] = 0.8, ["repeats"] = 3, ["mix"] = 50 };
        var (l, _) = EffectAnalysis.ImpulseResponse(effect, values, Rate, 0.5);
        int d = Rate / 10;
        Assert.Equal(1f, l[0], 3);
        Assert.Equal(0.8f, l[d], 3);
        Assert.Equal(0.4f, l[2 * d], 3);
        Assert.Equal(0.2f, l[3 * d], 3);
        Assert.Equal(0f, l[4 * d], 3); // only three repeats
    }

    [Fact]
    public void Ping_pong_delay_alternates_sides()
    {
        var effect = EffectCatalog.Get("delay");
        var values = new Dictionary<string, double> { ["time"] = 50, ["feedback"] = 0.5, ["wet"] = 1, ["dry"] = 0, ["pingpong"] = 1 };
        var (l, r) = EffectAnalysis.ImpulseResponse(effect, values, Rate, 0.3);
        int d = (int)(0.05 * Rate);
        Assert.True(Math.Abs(l[d]) > 0.5 && Math.Abs(r[d]) < 1e-6, "first repeat on the left");
        Assert.True(Math.Abs(r[2 * d]) > 0.2 && Math.Abs(l[2 * d]) < 1e-6, "second repeat on the right");
    }

    [Fact]
    public void Longer_reverb_decay_leaves_a_longer_tail()
    {
        var effect = EffectCatalog.Get("reverb");
        double Tail(double decay)
        {
            var (l, _) = EffectAnalysis.ImpulseResponse(effect, new Dictionary<string, double> { ["decay"] = decay, ["mix"] = 100, ["predelay"] = 0 }, Rate, 2);
            return Rms(l, Rate, 2 * Rate);
        }

        double shortTail = Tail(0.3), longTail = Tail(3);
        Assert.True(longTail > shortTail * 20, $"tail after 1 s: {shortTail} vs {longTail}");
        Assert.Equal(
            new[] { "Default", "Small Room", "Large Room", "Hall", "Corridor", "Tunnel", "Industrial Space", "Underground Chamber" },
            effect.Presets.Select(p => p.Name));
    }

    [Fact]
    public void Compressor_follows_its_static_curve_above_threshold()
    {
        var effect = EffectCatalog.Get("compressor");
        var values = new Dictionary<string, double> { ["threshold"] = -20, ["ratio"] = 4, ["knee"] = 0, ["makeup"] = 0, ["attack"] = 1, ["release"] = 50 };
        var output = EffectAnalysis.Transfer(effect, values, Rate, new[] { -40.0, -4.0 });
        Assert.InRange(output[0], -40.5, -39.5); // below threshold: unchanged
        Assert.InRange(output[1], -17, -15);     // 16 dB over becomes 4 dB over: about −16 dB
    }

    [Fact]
    public void Limiter_never_exceeds_its_ceiling()
    {
        var loud = Sine(100, 0.5, 0.95f).Select((v, i) => i == 5000 ? 1.5f : v).ToArray();
        var output = Run("limiter", loud, values: new Dictionary<string, double> { ["ceiling"] = -6, ["input"] = 6 });
        Assert.True(output.Max(MathF.Abs) <= DspMath.DbToGain(-6) + 1e-6);
    }

    [Fact]
    public void Gate_silences_quiet_noise_and_passes_loud_sound()
    {
        var input = Noise(Rate, 0.002f).Concat(Sine(440, 1, 0.5f)).ToArray();
        var output = Run("gate", input, values: new Dictionary<string, double> { ["threshold"] = -30, ["range"] = 80, ["hold"] = 0 });
        Assert.True(Rms(output, Rate / 2, Rate) < 0.0001);
        Assert.InRange(Rms(output, Rate + 10000), 0.33, 0.37);
    }

    [Fact]
    public void Noise_reduction_lowers_noise_but_keeps_the_tone()
    {
        var input = Noise(Rate, 0.02f).Concat(Sine(440, 1, 0.5f).Zip(Noise(Rate, 0.02f, 2), (a, b) => a + b)).ToArray();
        var output = Run("noisereduction", input, values: new Dictionary<string, double> { ["reduction"] = 24 });
        Assert.True(Rms(output, 4096, Rate - 4096) < Rms(input, 4096, Rate - 4096) / 4, "noise-only part");
        Assert.InRange(Rms(output, Rate + 4096, (2 * Rate) - 4096), 0.3, 0.4);
    }

    [Fact]
    public void Stereo_width_scales_the_side_signal_and_leaves_mono_alone()
    {
        var stereo = new float[] { 1, 0, 0.5f, -0.5f };
        var wide = Run("widen", stereo, 2, new Dictionary<string, double> { ["width"] = 200 });
        Assert.Equal(new[] { 1.5f, -0.5f, 1f, -1f }, wide);
        var mono = new float[] { 0.3f, -0.2f };
        Assert.Equal(mono, Run("widen", mono, 1));
    }

    [Fact]
    public void Change_speed_changes_length_and_pitch_together()
    {
        var faster = TimePitch.Resample(Sine(440, 1), 1, Rate, 2);
        Assert.InRange(faster.Length, (Rate / 2) - 2, (Rate / 2) + 2);
        Assert.InRange(DominantHz(faster), 860, 900);
    }

    [Fact]
    public void Change_tempo_changes_length_but_not_pitch()
    {
        var slower = TimePitch.TimeStretch(Sine(440, 1), 1, Rate, 1.5);
        Assert.InRange(slower.Length, (int)(Rate * 1.5) - 2, (int)(Rate * 1.5) + 2);
        Assert.InRange(DominantHz(slower), 430, 450);
    }

    [Fact]
    public void Change_pitch_changes_pitch_but_not_length()
    {
        var input = Sine(440, 1);
        var up = TimePitch.PitchShift(input, 1, Rate, 12);
        Assert.Equal(input.Length, up.Length);
        Assert.InRange(DominantHz(up.AsSpan(2000, Rate - 6000).ToArray()), 860, 900);
    }

    [Fact]
    public void Envelope_and_repeat_edit_the_clip()
    {
        var clip = new AudioClip(Enumerable.Repeat(1f, 101).ToArray(), 1, 100, -1, "t", true);
        ClipEditing.ApplyEnvelope(clip, new[] { (0, 0.0), (100, 1.0) });
        Assert.Equal(0f, clip.Samples[0], 4);
        Assert.Equal(0.5f, clip.Samples[50], 4);
        Assert.Equal(1f, clip.Samples[100], 4);

        var repeated = ClipEditing.Repeat(clip, new FrameRange(10, 20), 3);
        Assert.Equal(101 + 20, repeated.FrameCount);
        Assert.Equal(clip.Samples[10], repeated.Samples[20]);
    }

    /// <summary>Frequency of the strongest FFT bin.</summary>
    private static double DominantHz(float[] s)
    {
        int n = DspMath.NextPow2(s.Length) / 2;
        var re = s.Take(n).Select(v => (double)v).ToArray();
        var im = new double[n];
        Fft.Transform(re, im, inverse: false);
        int best = 1;
        for (int k = 1; k < n / 2; k++)
        {
            if ((re[k] * re[k]) + (im[k] * im[k]) > (re[best] * re[best]) + (im[best] * im[best]))
            {
                best = k;
            }
        }

        return best * (double)Rate / n;
    }
}
