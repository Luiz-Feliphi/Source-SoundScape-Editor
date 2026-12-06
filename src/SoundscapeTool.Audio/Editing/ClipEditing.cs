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
}
