using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Decoding;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.Tests.Audio;

public class EditingTests
{
    private static AudioClip Ramp(int frames, int channels = 1, int rate = 22050)
    {
        var samples = new float[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            for (int c = 0; c < channels; c++)
            {
                samples[(f * channels) + c] = ((f % 200) - 100) / 100f * (c == 0 ? 1f : 0.5f);
            }
        }

        return new AudioClip(samples, channels, rate, -1, "test", true);
    }

    [Fact]
    public void A_written_wave_reads_back_with_the_same_samples_and_format()
    {
        var clip = Ramp(1000, channels: 2);
        var back = AudioDecoder.Decode(WaveWriter.Write(clip.Samples, 2, clip.SampleRate), "x.wav");

        Assert.Equal(2, back.Channels);
        Assert.Equal(22050, back.SampleRate);
        Assert.Equal(1000, back.FrameCount);
        Assert.False(back.HasLoopPoint);
        Assert.True(back.EngineSupported);
        for (int i = 0; i < clip.Samples.Length; i++)
        {
            Assert.Equal(clip.Samples[i], back.Samples[i], 3);
        }
    }

    [Fact]
    public void A_loop_is_stored_so_the_engine_and_the_decoder_find_it()
    {
        var clip = Ramp(5000);
        byte[] bytes = WaveWriter.Write(clip.Samples, 1, clip.SampleRate, loopStartFrame: 1234);

        Assert.Equal(1234, AudioDecoder.Decode(bytes, "loop.wav").LoopStart);
        Assert.Equal(5000, AudioDecoder.Decode(bytes, "loop.wav").FrameCount);

        // The RIFF size covers the whole file, and both the cue and the sampler chunk are present.
        Assert.Equal(bytes.Length - 8, BitConverter.ToInt32(bytes, 4));
        string text = System.Text.Encoding.ASCII.GetString(bytes);
        Assert.Contains("cue ", text);
        Assert.Contains("smpl", text);
        Assert.Contains("data", text);
    }

    [Fact]
    public void A_loop_outside_the_sound_is_refused()
    {
        var clip = Ramp(100);
        Assert.Throws<ArgumentOutOfRangeException>(() => WaveWriter.Write(clip.Samples, 1, 22050, loopStartFrame: 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => WaveWriter.Write(clip.Samples, 3, 22050));
    }

    [Fact]
    public void Slicing_copies_the_range_and_can_carry_a_loop_or_downmix()
    {
        var clip = Ramp(1000, channels: 2);
        var slice = ClipEditing.Slice(clip, new FrameRange(100, 400), loopStartFrame: 50);

        Assert.Equal(300, slice.FrameCount);
        Assert.Equal(50, slice.LoopStart);
        Assert.Equal(clip.Samples[200], slice.Samples[0]);

        var mono = ClipEditing.Slice(clip, new FrameRange(0, 10), mono: true);
        Assert.Equal(1, mono.Channels);
        Assert.Equal((clip.Samples[0] + clip.Samples[1]) / 2, mono.Samples[0], 6);

        Assert.Equal(0, ClipEditing.Slice(clip, new FrameRange(5000, 6000)).FrameCount); // clamped, not an error
    }

    [Fact]
    public void Peaks_match_a_direct_scan_at_every_zoom()
    {
        var clip = Ramp(100_000);
        var peaks = new WaveformPeaks(clip);
        foreach (var (a, b) in new[] { (0, 100_000), (1234, 98_765), (500, 700), (255, 257), (90_000, 120_000) })
        {
            float min = float.MaxValue, max = float.MinValue;
            for (int f = a; f < Math.Min(b, clip.FrameCount); f++)
            {
                min = Math.Min(min, clip.Samples[f]);
                max = Math.Max(max, clip.Samples[f]);
            }

            var (pmin, pmax) = peaks.Range(0, a, b);
            Assert.Equal(min, pmin);
            Assert.Equal(max, pmax);
        }

        var columns = new float[10];
        var other = new float[10];
        peaks.Fill(0, 0, 10_000, columns, other, 10);
        Assert.All(columns, v => Assert.Equal(-1f, v));
        Assert.All(other, v => Assert.Equal(0.99f, v, 3));
    }

    [Fact]
    public void Sounds_are_found_between_silences()
    {
        int rate = 1000;
        var samples = new float[10_000];
        void Burst(int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                samples[i] = 0.5f * MathF.Sin(i);
            }
        }

        Burst(1000, 2000);
        Burst(4000, 4300);   // short
        Burst(6000, 8000);
        var clip = new AudioClip(samples, 1, rate, -1, "t", true);

        var all = ClipEditing.FindSounds(clip, -40, minSilenceSeconds: 0.5, minSoundSeconds: 0.05, paddingSeconds: 0);
        Assert.Equal(3, all.Count);
        Assert.Equal(1000, all[0].Start);
        Assert.InRange(all[0].End, 1990, 2010);

        // A longer minimum silence merges nothing here, but a longer minimum sound drops the short burst.
        var long_ = ClipEditing.FindSounds(clip, -40, 0.5, minSoundSeconds: 0.5, paddingSeconds: 0);
        Assert.Equal(2, long_.Count);

        // A big silence requirement joins the first two (gap 2000 frames = 2 s) only when it is longer than the gap.
        var joined = ClipEditing.FindSounds(clip, -40, minSilenceSeconds: 2.5, minSoundSeconds: 0.05, paddingSeconds: 0);
        Assert.Single(joined);

        // Padding never makes ranges overlap.
        var padded = ClipEditing.FindSounds(clip, -40, 0.5, 0.05, paddingSeconds: 1.2);
        for (int i = 1; i < padded.Count; i++)
        {
            Assert.True(padded[i].Start >= padded[i - 1].End);
        }
    }

    private static AudioClip Tones(int rate, params (double From, double To, float Amp)[] parts)
    {
        var samples = new float[(int)(parts.Max(p => p.To) * rate) + rate];
        var noise = new Random(1);
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)((noise.NextDouble() - 0.5) * 0.002); // a -60 dB-ish floor, like a real recording
        }

        foreach (var (from, to, amp) in parts)
        {
            for (int i = (int)(from * rate); i < (int)(to * rate); i++)
            {
                samples[i] += amp * MathF.Sin(i * 2 * MathF.PI * 440 / rate);
            }
        }

        return new AudioClip(samples, 1, rate, -1, "t", true);
    }

    [Fact]
    public void Find_sounds_splits_sounds_that_touch_at_a_deep_dip_only_when_asked()
    {
        // Two loud bursts joined by a quiet (but not silent) 60 ms bridge: no silence long enough to split on.
        const int rate = 22050;
        var clip = Tones(rate, (0.5, 1.0, 0.5f), (1.0, 1.06, 0.03f), (1.06, 1.6, 0.5f));

        Assert.Single(ClipEditing.FindSounds(clip, -40, 0.3, 0.05));
        var split = ClipEditing.FindSounds(clip, -40, 0.3, 0.05, splitTouching: true);
        Assert.Equal(2, split.Count);
        Assert.InRange(split[0].End / (double)rate, 0.98, 1.08);
        Assert.Equal(split[0].End, split[1].Start);
    }

    [Fact]
    public void Find_sounds_does_not_chop_a_sound_that_hovers_around_the_threshold()
    {
        // A tremolo between -34 dB and -44 dB (peaks under the -40 dB threshold): one sound, not a string of crumbs.
        const int rate = 22050;
        var parts = Enumerable.Range(0, 20).Select(k => (0.5 + (k * 0.05), 0.55 + (k * 0.05), k % 2 == 0 ? 0.028f : 0.009f)).ToArray();
        var found = ClipEditing.FindSounds(Tones(rate, parts), -40, 0.03, 0.02);
        Assert.Single(found);
    }

    [Fact]
    public void Find_sounds_cuts_on_zero_crossings_and_auto_threshold_sits_between_floor_and_sound()
    {
        const int rate = 22050;
        var clip = Tones(rate, (0.5, 1.0, 0.5f), (2.0, 2.5, 0.05f));
        double auto = ClipEditing.AutoThresholdDb(clip);
        Assert.InRange(auto, -55, -30); // floor about -60 dB, loud parts about -9 dB
        var found = ClipEditing.FindSounds(clip, auto, 0.3, 0.05);
        Assert.Equal(2, found.Count);
        foreach (var r in found)
        {
            Assert.True(Math.Abs(clip.Samples[r.Start]) < 0.02 && Math.Abs(clip.Samples[r.End - 1]) < 0.05, $"cut at {r}");
        }
    }
}
