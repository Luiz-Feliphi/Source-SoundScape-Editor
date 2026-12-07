namespace SoundscapeTool.Audio.Editing;

/// <summary>A range of frames of a clip: <see cref="Start"/> inclusive, <see cref="End"/> exclusive.</summary>
public readonly record struct FrameRange(int Start, int End)
{
    public int Length => End - Start;

    public bool IsEmpty => End <= Start;
}

/// <summary>Cutting a clip into pieces and finding where the pieces are.</summary>
public static class ClipEditing
{
    /// <summary>Copies a range into a new clip. <paramref name="loopStartFrame"/> is relative to the range (-1 = no loop); <paramref name="mono"/> averages both channels.</summary>
    public static AudioClip Slice(AudioClip clip, FrameRange range, int loopStartFrame = -1, bool mono = false)
    {
        int start = Math.Clamp(range.Start, 0, clip.FrameCount);
        int end = Math.Clamp(range.End, start, clip.FrameCount);
        int frames = end - start;
        int channels = mono ? 1 : clip.Channels;
        var samples = new float[frames * channels];
        if (clip.Channels == channels)
        {
            Array.Copy(clip.Samples, start * clip.Channels, samples, 0, samples.Length);
        }
        else
        {
            for (int f = 0; f < frames; f++)
            {
                samples[f] = (clip.Samples[((start + f) * 2)] + clip.Samples[((start + f) * 2) + 1]) * 0.5f;
            }
        }

        return new AudioClip(samples, channels, clip.SampleRate, loopStartFrame, clip.Format, clip.EngineSupported);
    }

    /// <summary>
    /// Finds the sounds in a recording: stretches louder than <paramref name="thresholdDb"/> separated by at least
    /// <paramref name="minSilenceSeconds"/> of quiet. Sounds shorter than <paramref name="minSoundSeconds"/> are dropped,
    /// and each sound keeps <paramref name="paddingSeconds"/> of its surroundings so tails are not cut.
    /// </summary>
    public static IReadOnlyList<FrameRange> FindSounds(AudioClip clip, double thresholdDb, double minSilenceSeconds, double minSoundSeconds, double paddingSeconds = 0.01)
    {
        float threshold = (float)Math.Pow(10, thresholdDb / 20.0);
        int window = Math.Max(1, clip.SampleRate / 200); // 5 ms
        int minSilence = Math.Max(1, (int)(minSilenceSeconds * clip.SampleRate));
        int minSound = (int)(minSoundSeconds * clip.SampleRate);
        int padding = (int)(paddingSeconds * clip.SampleRate);
        var sounds = new List<FrameRange>();
        int soundStart = -1;
        int lastLoud = -1;
        for (int w = 0; w * window < clip.FrameCount; w++)
        {
            int a = w * window;
            int b = Math.Min(clip.FrameCount, a + window);
            float peak = 0;
            for (int f = a; f < b; f++)
            {
                for (int c = 0; c < clip.Channels; c++)
                {
                    peak = Math.Max(peak, Math.Abs(clip.Samples[(f * clip.Channels) + c]));
                }
            }

            if (peak >= threshold)
            {
                if (soundStart < 0)
                {
                    soundStart = a;
                }

                lastLoud = b;
            }
            else if (soundStart >= 0 && a - lastLoud >= minSilence)
            {
                Add(soundStart, lastLoud);
                soundStart = -1;
            }
        }

        if (soundStart >= 0)
        {
            Add(soundStart, lastLoud);
        }

        // Neighbouring sounds can share padding; never let two ranges overlap.
        for (int i = 1; i < sounds.Count; i++)
        {
            if (sounds[i].Start < sounds[i - 1].End)
            {
                sounds[i] = sounds[i] with { Start = sounds[i - 1].End };
            }
        }

        return sounds;

        void Add(int start, int end)
        {
            if (end - start >= minSound)
            {
                sounds.Add(new FrameRange(Math.Max(0, start - padding), Math.Min(clip.FrameCount, end + padding)));
            }
        }
    }

    // ---------------------------------------------------------------- edits that change the length (return a new clip)

    /// <summary>An independent copy, so an edit can change it while the original stays in the undo history.</summary>
    public static AudioClip Clone(AudioClip clip) =>
        new((float[])clip.Samples.Clone(), clip.Channels, clip.SampleRate, clip.LoopStart, clip.Format, clip.EngineSupported);

    /// <summary>The clip without <paramref name="range"/> (cut, delete).</summary>
    public static AudioClip Remove(AudioClip clip, FrameRange range)
    {
        var r = Resolve(clip, range);
        int ch = clip.Channels;
        var samples = new float[(clip.FrameCount - r.Length) * ch];
        Array.Copy(clip.Samples, 0, samples, 0, r.Start * ch);
        Array.Copy(clip.Samples, r.End * ch, samples, r.Start * ch, (clip.FrameCount - r.End) * ch);
        return new AudioClip(samples, ch, clip.SampleRate, -1, clip.Format, clip.EngineSupported);
    }

    /// <summary>The clip with <paramref name="piece"/> inserted before frame <paramref name="at"/> (paste). The piece is
    /// converted to the clip's channel count; both must have the same sample rate (there is no resampling).</summary>
    public static AudioClip Insert(AudioClip clip, int at, AudioClip piece)
    {
        if (piece.SampleRate != clip.SampleRate)
        {
            throw new ArgumentException($"The inserted audio is {piece.SampleRate} Hz but the clip is {clip.SampleRate} Hz.", nameof(piece));
        }

        at = Math.Clamp(at, 0, clip.FrameCount);
        var p = WithChannels(piece, clip.Channels);
        int ch = clip.Channels;
        var samples = new float[clip.Samples.Length + p.Samples.Length];
        Array.Copy(clip.Samples, 0, samples, 0, at * ch);
        Array.Copy(p.Samples, 0, samples, at * ch, p.Samples.Length);
        Array.Copy(clip.Samples, at * ch, samples, (at * ch) + p.Samples.Length, clip.Samples.Length - (at * ch));
        return new AudioClip(samples, ch, clip.SampleRate, -1, clip.Format, clip.EngineSupported);
    }

    /// <summary>The clip with <paramref name="range"/> replaced by <paramref name="samples"/> (interleaved, same channel count; any length).</summary>
    public static AudioClip ReplaceRange(AudioClip clip, FrameRange range, float[] samples)
    {
        var r = Resolve(clip, range);
        int ch = clip.Channels;
        var result = new float[((clip.FrameCount - r.Length) * ch) + samples.Length];
        Array.Copy(clip.Samples, 0, result, 0, r.Start * ch);
        Array.Copy(samples, 0, result, r.Start * ch, samples.Length);
        Array.Copy(clip.Samples, r.End * ch, result, (r.Start * ch) + samples.Length, (clip.FrameCount - r.End) * ch);
        return new AudioClip(result, ch, clip.SampleRate, -1, clip.Format, clip.EngineSupported);
    }

    /// <summary>The clip with <paramref name="range"/> played <paramref name="times"/> times in a row (1 = unchanged).</summary>
    public static AudioClip Repeat(AudioClip clip, FrameRange range, int times)
    {
        var piece = Slice(clip, range);
        int n = Math.Max(1, times);
        var all = new float[piece.Samples.Length * n];
        for (int i = 0; i < n; i++)
        {
            Array.Copy(piece.Samples, 0, all, i * piece.Samples.Length, piece.Samples.Length);
        }

        return ReplaceRange(clip, range, all);
    }

    /// <summary>
    /// Multiplies the clip by a volume envelope: linear interpolation between (frame, gain) points, holding the first and last
    /// gain beyond them. No points leaves the clip unchanged.
    /// </summary>
    public static void ApplyEnvelope(AudioClip clip, IReadOnlyList<(int Frame, double Gain)> points)
    {
        if (points.Count == 0)
        {
            return;
        }

        var sorted = points.OrderBy(p => p.Frame).ToList();
        int ch = clip.Channels;
        int k = 0;
        for (int f = 0; f < clip.FrameCount; f++)
        {
            while (k + 1 < sorted.Count && sorted[k + 1].Frame <= f)
            {
                k++;
            }

            double g;
            if (f <= sorted[0].Frame)
            {
                g = sorted[0].Gain;
            }
            else if (k + 1 >= sorted.Count)
            {
                g = sorted[^1].Gain;
            }
            else
            {
                var (a, b) = (sorted[k], sorted[k + 1]);
                g = a.Gain + ((b.Gain - a.Gain) * (f - a.Frame) / Math.Max(1, b.Frame - a.Frame));
            }

            for (int c = 0; c < ch; c++)
            {
                clip.Samples[(f * ch) + c] *= (float)g;
            }
        }
    }

    /// <summary>The clip as mono (channels averaged) or stereo (the mono channel on both sides); itself when already so.</summary>
    public static AudioClip WithChannels(AudioClip clip, int channels)
    {
        if (clip.Channels == channels)
        {
            return clip;
        }

        if (channels == 1)
        {
            return Slice(clip, new FrameRange(0, clip.FrameCount), clip.LoopStart, mono: true);
        }

        var samples = new float[clip.FrameCount * 2];
        for (int f = 0; f < clip.FrameCount; f++)
        {
            samples[f * 2] = samples[(f * 2) + 1] = clip.Samples[f];
        }

        return new AudioClip(samples, 2, clip.SampleRate, clip.LoopStart, clip.Format, clip.EngineSupported);
    }

    /// <summary>
    /// Smooths the seam of a loop that plays from <paramref name="loopStart"/> to the end and back. The last
    /// <paramref name="fadeFrames"/> fade out while the audio that leads into the loop start fades in (equal power), so the
    /// jump back lands on audio that continues what was playing. When there is enough audio before the loop start that audio is
    /// used and the length stays the same; otherwise (a loop from the very start) the first frames of the loop are used and
    /// dropped from the front, so the result is <paramref name="fadeFrames"/> shorter and the loop start stays where it was.
    /// </summary>
    public static AudioClip CrossfadeLoop(AudioClip piece, int loopStart, int fadeFrames)
    {
        int n = piece.FrameCount;
        int l = Math.Clamp(loopStart, 0, Math.Max(0, n - 1));
        int fade = Math.Min(fadeFrames, (n - l) / 2);
        if (fade < 2)
        {
            return new AudioClip((float[])piece.Samples.Clone(), piece.Channels, piece.SampleRate, l, piece.Format, piece.EngineSupported);
        }

        int ch = piece.Channels;
        var src = piece.Samples;
        bool lead = l >= fade;
        int length = lead ? n : n - fade;
        var samples = new float[length * ch];
        if (lead)
        {
            Array.Copy(src, samples, src.Length);
        }
        else
        {
            // Keep [0, l), drop [l, l + fade): that stretch is what the tail fades into.
            Array.Copy(src, 0, samples, 0, l * ch);
            Array.Copy(src, (l + fade) * ch, samples, l * ch, (n - l - fade) * ch);
        }

        int incoming = lead ? l - fade : l; // first frame of the audio that fades in
        int tail = length - fade;
        for (int i = 0; i < fade; i++)
        {
            double t = (i + 0.5) / fade;
            float outGain = (float)Math.Cos(t * Math.PI / 2);
            float inGain = (float)Math.Sin(t * Math.PI / 2);
            for (int c = 0; c < ch; c++)
            {
                int o = ((tail + i) * ch) + c;
                samples[o] = (samples[o] * outGain) + (src[((incoming + i) * ch) + c] * inGain);
            }
        }

        return new AudioClip(samples, ch, piece.SampleRate, l, piece.Format, piece.EngineSupported);
    }

    /// <summary>Highest absolute sample value in <paramref name="range"/> (or the whole clip), 0–1.</summary>
    public static float PeakOf(AudioClip clip, FrameRange? range = null) => Peak(clip, Resolve(clip, range));

    /// <summary>Samples at full scale or beyond (|x| ≥ 0.999): where the sound was clipped.</summary>
    public static int CountClipped(AudioClip clip)
    {
        int count = 0;
        foreach (float v in clip.Samples)
        {
            if (Math.Abs(v) >= 0.999f)
            {
                count++;
            }
        }

        return count;
    }

    // ---------------------------------------------------------------- effects (mutate the clip's own samples in place)

    /// <summary>Scales <paramref name="range"/> (or the whole clip) so its peak reaches <paramref name="targetDb"/>.</summary>
    public static void Normalize(AudioClip clip, FrameRange? range = null, double targetDb = -1.0)
    {
        var r = Resolve(clip, range);
        float peak = Peak(clip, r);
        if (peak < 1e-6f)
        {
            return;
        }

        Scale(clip, r, (float)Math.Pow(10, targetDb / 20.0) / peak);
    }

    /// <summary>Scales <paramref name="range"/> (or the whole clip) by <paramref name="gainDb"/>, clipping at ±1.</summary>
    public static void Gain(AudioClip clip, FrameRange? range, double gainDb) => Scale(clip, Resolve(clip, range), (float)Math.Pow(10, gainDb / 20.0));

    /// <summary>Ramps <paramref name="range"/> (or the whole clip) from silence up to its original level.</summary>
    public static void FadeIn(AudioClip clip, FrameRange? range = null) => Fade(clip, Resolve(clip, range), rising: true);

    /// <summary>Ramps <paramref name="range"/> (or the whole clip) from its original level down to silence.</summary>
    public static void FadeOut(AudioClip clip, FrameRange? range = null) => Fade(clip, Resolve(clip, range), rising: false);

    /// <summary>Reverses the frame order of <paramref name="range"/> (or the whole clip).</summary>
    public static void Reverse(AudioClip clip, FrameRange? range = null)
    {
        var r = Resolve(clip, range);
        int channels = clip.Channels;
        var samples = clip.Samples;
        for (int a = r.Start, b = r.End - 1; a < b; a++, b--)
        {
            for (int c = 0; c < channels; c++)
            {
                (samples[(a * channels) + c], samples[(b * channels) + c]) = (samples[(b * channels) + c], samples[(a * channels) + c]);
            }
        }
    }

    /// <summary>Replaces <paramref name="range"/> (or the whole clip) with silence.</summary>
    public static void Silence(AudioClip clip, FrameRange? range = null)
    {
        var r = Resolve(clip, range);
        Array.Clear(clip.Samples, r.Start * clip.Channels, r.Length * clip.Channels);
    }

    private static float Peak(AudioClip clip, FrameRange r)
    {
        float peak = 0;
        var samples = clip.Samples;
        int from = r.Start * clip.Channels;
        int to = r.End * clip.Channels;
        for (int i = from; i < to; i++)
        {
            peak = Math.Max(peak, Math.Abs(samples[i]));
        }

        return peak;
    }

    private static void Scale(AudioClip clip, FrameRange r, float gain)
    {
        var samples = clip.Samples;
        int from = r.Start * clip.Channels;
        int to = r.End * clip.Channels;
        for (int i = from; i < to; i++)
        {
            samples[i] = Math.Clamp(samples[i] * gain, -1f, 1f);
        }
    }

    private static void Fade(AudioClip clip, FrameRange r, bool rising)
    {
        int n = r.Length;
        if (n <= 0)
        {
            return;
        }

        var samples = clip.Samples;
        int channels = clip.Channels;
        for (int f = 0; f < n; f++)
        {
            float g = n <= 1 ? 1f : (float)f / (n - 1);
            if (!rising)
            {
                g = 1f - g;
            }

            for (int c = 0; c < channels; c++)
            {
                samples[((r.Start + f) * channels) + c] *= g;
            }
        }
    }

    private static FrameRange Resolve(AudioClip clip, FrameRange? range)
    {
        var r = range ?? new FrameRange(0, clip.FrameCount);
        int start = Math.Clamp(r.Start, 0, clip.FrameCount);
        int end = Math.Clamp(r.End, start, clip.FrameCount);
        return new FrameRange(start, end);
    }
}
