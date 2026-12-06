namespace SoundscapeTool.Audio.Editing;

/// <summary>
/// Minimum and maximum sample values of a clip for drawing its waveform. Zoomed-out views read a table of 256-frame
/// blocks instead of every sample, so redrawing a long file stays cheap.
/// </summary>
public sealed class WaveformPeaks
{
    public const int BlockFrames = 256;

    private readonly AudioClip _clip;
    private readonly float[][] _blockMin;
    private readonly float[][] _blockMax;

    public WaveformPeaks(AudioClip clip)
    {
        _clip = clip;
        int blocks = (clip.FrameCount + BlockFrames - 1) / BlockFrames;
        _blockMin = new float[clip.Channels][];
        _blockMax = new float[clip.Channels][];
        for (int c = 0; c < clip.Channels; c++)
        {
            var min = _blockMin[c] = new float[blocks];
            var max = _blockMax[c] = new float[blocks];
            for (int b = 0; b < blocks; b++)
            {
                (min[b], max[b]) = Scan(c, b * BlockFrames, Math.Min(clip.FrameCount, (b + 1) * BlockFrames));
            }
        }
    }

    public int Channels => _clip.Channels;

    /// <summary>Peaks of <paramref name="channel"/> for the frames [<paramref name="start"/>, <paramref name="end"/>).</summary>
    public (float Min, float Max) Range(int channel, int start, int end)
    {
        start = Math.Clamp(start, 0, _clip.FrameCount);
        end = Math.Clamp(end, start, _clip.FrameCount);
        if (end - start < BlockFrames * 2)
        {
            return Scan(channel, start, end);
        }

        // Whole blocks from the table, the ragged edges from the samples.
        int firstBlock = (start + BlockFrames - 1) / BlockFrames;
        int lastBlock = end / BlockFrames;
        var (min, max) = Scan(channel, start, firstBlock * BlockFrames);
        var (min2, max2) = Scan(channel, lastBlock * BlockFrames, end);
        min = Math.Min(min, min2);
        max = Math.Max(max, max2);
        for (int b = firstBlock; b < lastBlock; b++)
        {
            min = Math.Min(min, _blockMin[channel][b]);
            max = Math.Max(max, _blockMax[channel][b]);
        }

        return (min, max);
    }

    /// <summary>Fills one min/max pair per column for a view that starts at <paramref name="startFrame"/>.</summary>
    public void Fill(int channel, double startFrame, double framesPerColumn, float[] min, float[] max, int columns)
    {
        for (int x = 0; x < columns; x++)
        {
            int a = (int)Math.Floor(startFrame + (x * framesPerColumn));
            int b = (int)Math.Floor(startFrame + ((x + 1) * framesPerColumn));
            if (b <= a)
            {
                b = a + 1;
            }

            if (a >= _clip.FrameCount || b <= 0)
            {
                min[x] = max[x] = 0;
                continue;
            }

            (min[x], max[x]) = Range(channel, a, b);
        }
    }

    private (float Min, float Max) Scan(int channel, int start, int end)
    {
        float min = 0, max = 0;
        bool first = true;
        int n = _clip.Channels;
        var samples = _clip.Samples;
        for (int f = Math.Max(0, start); f < Math.Min(end, _clip.FrameCount); f++)
        {
            float v = samples[(f * n) + channel];
            if (first)
            {
                min = max = v;
                first = false;
            }
            else
            {
                if (v < min)
                {
                    min = v;
                }

                if (v > max)
                {
                    max = v;
                }
            }
        }

        return (min, max);
    }
}
