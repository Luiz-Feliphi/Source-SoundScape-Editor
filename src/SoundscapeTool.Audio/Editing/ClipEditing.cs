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
    /// Finds the sounds in a recording. Loudness is the RMS of 10 ms windows every 5 ms (all channels). A sound starts
    /// above <paramref name="thresholdDb"/> and only ends after <paramref name="minSilenceSeconds"/> below a level 6 dB
    /// lower (hysteresis, so a sound that hovers around the threshold is not chopped). With <paramref name="splitTouching"/>,
    /// a dip at least <see cref="DipDb"/> below the loudness on both sides also splits two sounds that touch (laughs, words,
    /// hits with little or no silence between them). Each sound's start and end then follow the signal out to just above the noise floor (attack
    /// and tail, within limits), land on a zero crossing so the cut does not click, and keep <paramref name="paddingSeconds"/>
    /// of their surroundings. Sounds shorter than <paramref name="minSoundSeconds"/> are dropped; ranges never overlap.
    /// </summary>
    public static IReadOnlyList<FrameRange> FindSounds(AudioClip clip, double thresholdDb, double minSilenceSeconds, double minSoundSeconds, double paddingSeconds = 0.01, bool splitTouching = false)
    {
        int hop = Math.Max(1, clip.SampleRate / 200);
        double[] level = LevelsDb(clip, hop);
        if (level.Length == 0)
        {
            return Array.Empty<FrameRange>();
        }

        double floor = Percentile(level, 0.10);
        double on = thresholdDb;
        double off = thresholdDb - 6;
        int minSilence = Math.Max(1, (int)Math.Round(minSilenceSeconds * clip.SampleRate / hop));
        int minSound = (int)(minSoundSeconds * clip.SampleRate);
        int padding = (int)(paddingSeconds * clip.SampleRate);

        // 1. Regions: on above the threshold, off after enough quiet below the lower level.
        var regions = new List<(int A, int B)>();
        int start = -1;
        int lastLoud = -1;
        for (int i = 0; i < level.Length; i++)
        {
            if (start < 0)
            {
                if (level[i] >= on)
                {
                    start = i;
                    lastLoud = i;
                }
            }
            else if (level[i] >= off)
            {
                lastLoud = i;
            }
            else if (i - lastLoud >= minSilence)
            {
                regions.Add((start, lastLoud));
                start = -1;
            }
        }

        if (start >= 0)
        {
            regions.Add((start, lastLoud));
        }

        // 2. Split each region at deep dips between two louder parts.
        double[] smooth = Smooth(level, 6); // about 30 ms
        int minSoundHops = Math.Max(1, minSound / hop);
        var pieces = new List<(int A, int B, bool CutBefore, bool CutAfter)>();
        foreach (var (a, b) in regions)
        {
            int pieceStart = a;
            double peak = double.NegativeInfinity;
            double dipLevel = double.PositiveInfinity;
            int dip = -1;
            for (int i = a; i <= b; i++)
            {
                if (dip < 0)
                {
                    peak = Math.Max(peak, smooth[i]);
                }

                if (peak - smooth[i] >= DipDb && smooth[i] < dipLevel)
                {
                    dipLevel = smooth[i];
                    dip = i;
                }

                if (splitTouching && dip >= 0 && smooth[i] - dipLevel >= DipDb)
                {
                    if (dip - pieceStart >= minSoundHops && b - dip >= minSoundHops)
                    {
                        pieces.Add((pieceStart, dip, pieceStart != a, true));
                        pieceStart = dip;
                    }

                    peak = smooth[i];
                    dipLevel = double.PositiveInfinity;
                    dip = -1;
                }
            }

            pieces.Add((pieceStart, b, pieceStart != a, false));
        }

        // 3. Frames: follow attack and tail out to just above the floor, snap to zero crossings, drop short ones.
        double edge = Math.Max(floor + 3, off - 24);
        int maxAttack = (int)Math.Ceiling(0.1 * clip.SampleRate / hop);
        int maxTail = (int)Math.Ceiling(0.4 * clip.SampleRate / hop);
        var sounds = new List<FrameRange>();
        foreach (var (a, b, cutBefore, cutAfter) in pieces)
        {
            int ha = a;
            int hb = b;
            if (!cutBefore)
            {
                for (int k = 0; k < maxAttack && ha > 0 && level[ha - 1] > edge; k++)
                {
                    ha--;
                }
            }

            if (!cutAfter)
            {
                for (int k = 0; k < maxTail && hb < level.Length - 1 && level[hb + 1] > edge; k++)
                {
                    hb++;
                }
            }

            int fa = cutBefore ? ha * hop : FirstAbove(clip, ha * hop, Math.Min(clip.FrameCount, (ha + 2) * hop), edge);
            int fb = cutAfter ? hb * hop : LastAbove(clip, hb * hop, Math.Min(clip.FrameCount, (hb + 2) * hop), edge);
            fa = ZeroCrossingAtOrBefore(clip, fa);
            fb = ZeroCrossingAtOrAfter(clip, fb);
            if (fb - fa >= minSound && fb > fa)
            {
                sounds.Add(new FrameRange(Math.Max(0, fa - (cutBefore ? 0 : padding)), Math.Min(clip.FrameCount, fb + (cutAfter ? 0 : padding))));
            }
        }

        // Neighbouring sounds can share padding; never let two ranges overlap.
        for (int i = 1; i < sounds.Count; i++)
        {
            if (sounds[i].Start < sounds[i - 1].End)
            {
                sounds[i] = sounds[i] with { Start = sounds[i - 1].End };
            }
        }

        sounds.RemoveAll(r => r.End <= r.Start);
        return sounds;
    }

    /// <summary>How far (dB) the loudness must fall between two louder parts for <see cref="FindSounds"/> to split them.</summary>
    public const double DipDb = 10;

    /// <summary>
    /// A threshold for <see cref="FindSounds"/> from the recording itself: above the noise floor (10th percentile of the
    /// 10 ms loudness) by 30 % of the way to the loud parts (98th percentile), at least 8 dB, at most 10 dB under the loud
    /// parts, and never below −60 dB (digital silence would otherwise make every reverb tail a sound).
    /// </summary>
    public static double AutoThresholdDb(AudioClip clip)
    {
        double[] level = LevelsDb(clip, Math.Max(1, clip.SampleRate / 200));
        if (level.Length == 0)
        {
            return -45;
        }

        double floor = Percentile(level, 0.10);
        double loud = Percentile(level, 0.98);
        double t = floor + Math.Max(8, 0.3 * (loud - floor));
        return Math.Round(Math.Clamp(t, -60, Math.Max(-60, loud - 10)), 1);
    }

    private static double[] LevelsDb(AudioClip clip, int hop)
    {
        int count = (clip.FrameCount + hop - 1) / hop;
        var level = new double[count];
        int window = hop * 2;
        for (int i = 0; i < count; i++)
        {
            int a = i * hop;
            int b = Math.Min(clip.FrameCount, a + window);
            double sum = 0;
            for (int s = a * clip.Channels; s < b * clip.Channels; s++)
            {
                sum += clip.Samples[s] * (double)clip.Samples[s];
            }

            level[i] = 10 * Math.Log10((sum / Math.Max(1, (b - a) * clip.Channels)) + 1e-12);
        }

        return level;
    }

    private static double[] Smooth(double[] values, int width)
    {
        var result = new double[values.Length];
        double sum = 0;
        for (int i = 0; i < values.Length; i++)
        {
            sum += values[i];
            if (i >= width)
            {
                sum -= values[i - width];
            }

            result[i] = sum / Math.Min(i + 1, width);
        }

        // centre the moving average
        int shift = width / 2;
        return result.Skip(shift).Concat(Enumerable.Repeat(result[^1], shift)).ToArray();
    }

    private static double Percentile(double[] values, double p)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        return sorted[(int)Math.Clamp(Math.Round(p * (sorted.Length - 1)), 0, sorted.Length - 1)];
    }

    private static float AbsAt(AudioClip clip, int frame)
    {
        float v = 0;
        for (int c = 0; c < clip.Channels; c++)
        {
            v = Math.Max(v, Math.Abs(clip.Samples[(frame * clip.Channels) + c]));
        }

        return v;
    }

    // The first frame in [a, b) whose sample rises above the edge level; a if none.
    private static int FirstAbove(AudioClip clip, int a, int b, double edgeDb)
    {
        float edge = (float)Math.Pow(10, edgeDb / 20);
        for (int f = a; f < b; f++)
        {
            if (AbsAt(clip, f) > edge)
            {
                return f;
            }
        }

        return a;
    }

    // One past the last frame in [a, b) above the edge level; a + 1 if none.
    private static int LastAbove(AudioClip clip, int a, int b, double edgeDb)
    {
        float edge = (float)Math.Pow(10, edgeDb / 20);
        for (int f = b - 1; f >= a; f--)
        {
            if (AbsAt(clip, f) > edge)
            {
                return f + 1;
            }
        }

        return Math.Min(clip.FrameCount, a + 1);
    }

    // Moves a cut back (at most 2 ms) to where the first channel crosses or touches zero.
    private static int ZeroCrossingAtOrBefore(AudioClip clip, int frame)
    {
        int limit = Math.Max(1, frame - Math.Max(1, clip.SampleRate / 500));
        for (int f = Math.Min(frame, clip.FrameCount - 1); f >= limit; f--)
        {
            float x0 = clip.Samples[(f - 1) * clip.Channels];
            float x1 = clip.Samples[f * clip.Channels];
            if (x0 == 0 || (x0 < 0) != (x1 < 0))
            {
                return f;
            }
        }

        return Math.Clamp(frame, 0, clip.FrameCount);
    }

    // Moves a cut forward (at most 2 ms) to where the first channel crosses or touches zero.
    private static int ZeroCrossingAtOrAfter(AudioClip clip, int frame)
    {
        int limit = Math.Min(clip.FrameCount - 1, frame + Math.Max(1, clip.SampleRate / 500));
        for (int f = Math.Max(1, frame); f <= limit; f++)
        {
            float x0 = clip.Samples[(f - 1) * clip.Channels];
            float x1 = clip.Samples[f * clip.Channels];
            if (x1 == 0 || (x0 < 0) != (x1 < 0))
            {
                return f;
            }
        }

        return Math.Clamp(frame, 0, clip.FrameCount);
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
