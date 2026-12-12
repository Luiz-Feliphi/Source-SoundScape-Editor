namespace SoundscapeTool.Audio.Effects;

/// <summary>
/// The three distinct time operations: <see cref="Resample"/> changes speed (length and pitch together, like a tape),
/// <see cref="TimeStretch"/> changes tempo (length only, WSOLA), <see cref="PitchShift"/> changes pitch only (stretch, then resample
/// back to the original length).
/// </summary>
public static class TimePitch
{
    /// <summary>
    /// Plays the interleaved buffer <paramref name="speed"/> times faster: the result has length/speed frames and every frequency
    /// is multiplied by <paramref name="speed"/>. Cubic (Catmull-Rom) interpolation; when speeding up, a low-pass first keeps
    /// content above the new Nyquist from folding back.
    /// </summary>
    public static float[] Resample(float[] samples, int channels, int rate, double speed)
    {
        if (speed <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(speed));
        }

        int frames = samples.Length / channels;
        int outFrames = Math.Max(1, (int)Math.Round(frames / speed));
        var output = new float[outFrames * channels];
        for (int c = 0; c < channels; c++)
        {
            var x = DspMath.Channel(samples, channels, c);
            if (speed > 1.01)
            {
                var a = new Biquad(BiquadKind.LowPass, 0.45 * rate / speed, 0.707, 0, rate);
                var b = new Biquad(BiquadKind.LowPass, 0.45 * rate / speed, 0.707, 0, rate);
                for (int i = 0; i < x.Length; i++)
                {
                    x[i] = b.Process(a.Process(x[i]));
                }
            }

            for (int f = 0; f < outFrames; f++)
            {
                double pos = f * speed;
                int i = (int)pos;
                double t = pos - i;
                float p0 = At(x, i - 1), p1 = At(x, i), p2 = At(x, i + 1), p3 = At(x, i + 2);
                double v = p1 + (0.5 * t * (p2 - p0 + (t * ((2 * p0) - (5 * p1) + (4 * p2) - p3 + (t * ((3 * (p1 - p2)) + p3 - p0))))));
                output[(f * channels) + c] = (float)v;
            }
        }

        return output;
    }

    /// <summary>
    /// WSOLA time stretch: the result is <paramref name="factor"/> times as long with the same pitch. 40 ms Hann frames overlap by
    /// half; each frame is taken from where it best continues the previous one (±12 ms search, correlated on the channel sum).
    /// </summary>
    public static float[] TimeStretch(float[] samples, int channels, int rate, double factor)
    {
        if (factor <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(factor));
        }

        int frames = samples.Length / channels;
        int n = Math.Max(64, (int)(rate * 0.04) & ~1);
        int hs = n / 2;
        double ha = hs / factor;
        int tol = Math.Max(1, (int)(rate * 0.012));
        int outFrames = Math.Max(1, (int)Math.Round(frames * factor));
        if (frames < n * 2)
        {
            return Resample(samples, channels, rate, 1 / factor); // too short to stretch: fall back to a speed change
        }

        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            for (int c = 0; c < channels; c++)
            {
                mono[f] += samples[(f * channels) + c];
            }
        }

        var window = new float[n];
        for (int i = 0; i < n; i++)
        {
            window[i] = (float)(0.5 - (0.5 * Math.Cos(2 * Math.PI * i / n)));
        }

        var output = new float[(outFrames + n) * channels];
        var norm = new float[outFrames + n];
        int prev = 0;
        for (int k = 0; (long)k * hs < outFrames; k++)
        {
            int pos;
            if (k == 0)
            {
                pos = 0;
            }
            else
            {
                int natural = prev + hs;
                int nominal = (int)(k * ha);
                int best = Math.Clamp(nominal, 0, frames - n);
                double bestScore = double.NegativeInfinity;
                for (int d = -tol; d <= tol; d++)
                {
                    int cand = nominal + d;
                    if (cand < 0 || cand + n > frames)
                    {
                        continue;
                    }

                    double score = 0;
                    for (int i = 0; i < hs; i += 4)
                    {
                        int a = natural + i;
                        if (a >= frames)
                        {
                            break;
                        }

                        score += mono[a] * mono[cand + i];
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = cand;
                    }
                }

                pos = best;
            }

            int outStart = k * hs;
            for (int i = 0; i < n && pos + i < frames; i++)
            {
                float w = window[i];
                norm[outStart + i] += w;
                for (int c = 0; c < channels; c++)
                {
                    output[((outStart + i) * channels) + c] += samples[((pos + i) * channels) + c] * w;
                }
            }

            prev = pos;
        }

        var result = new float[outFrames * channels];
        for (int f = 0; f < outFrames; f++)
        {
            float g = norm[f] > 0.05f ? 1 / norm[f] : 0;
            for (int c = 0; c < channels; c++)
            {
                result[(f * channels) + c] = output[(f * channels) + c] * g;
            }
        }

        return result;
    }

    /// <summary>Changes the pitch by <paramref name="semitones"/> and keeps the length (the result has exactly as many frames).</summary>
    public static float[] PitchShift(float[] samples, int channels, int rate, double semitones)
    {
        double ratio = Math.Pow(2, semitones / 12);
        var stretched = TimeStretch(samples, channels, rate, ratio);
        var shifted = Resample(stretched, channels, rate, ratio);
        var result = new float[samples.Length];
        Array.Copy(shifted, result, Math.Min(shifted.Length, result.Length));
        return result;
    }

    private static float At(float[] x, int i) => x[Math.Clamp(i, 0, x.Length - 1)];
}
