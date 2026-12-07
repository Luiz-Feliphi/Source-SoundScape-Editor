namespace SoundscapeTool.Audio.Effects;

/// <summary>
/// The data behind the Effects Studio graphs. Nothing here is drawn from a formula of its own: every curve is measured by
/// running the effect's real processing on a test signal (an impulse, sines, a ramp) or on the user's audio.
/// </summary>
public static class EffectAnalysis
{
    /// <summary>Log-spaced frequencies from 20 Hz to just under Nyquist.</summary>
    public static double[] LogFrequencies(int rate, int points = 160)
    {
        double lo = Math.Log(20), hi = Math.Log(rate / 2.0 * 0.98);
        return Enumerable.Range(0, points).Select(i => Math.Exp(lo + ((hi - lo) * i / (points - 1)))).ToArray();
    }

    /// <summary>Magnitude response in dB at <paramref name="frequencies"/>: an impulse through the effect (left channel), FFT.</summary>
    public static double[] FrequencyResponse(AudioEffect effect, IReadOnlyDictionary<string, double> values, int rate, double[] frequencies)
    {
        const int N = 8192;
        var buffer = new float[N];
        buffer[0] = 1;
        effect.Process(buffer, 1, rate, values);
        var re = buffer.Select(v => (double)v).ToArray();
        var im = new double[N];
        Fft.Transform(re, im, inverse: false);
        return frequencies.Select(f =>
        {
            int k = Math.Clamp((int)Math.Round(f * N / rate), 0, N / 2);
            return DspMath.GainToDb(Math.Sqrt((re[k] * re[k]) + (im[k] * im[k])));
        }).ToArray();
    }

    /// <summary>The impulse response (stereo: left, right) over <paramref name="seconds"/>.</summary>
    public static (float[] Left, float[] Right) ImpulseResponse(AudioEffect effect, IReadOnlyDictionary<string, double> values, int rate, double seconds)
    {
        int frames = Math.Max(16, (int)(rate * seconds));
        var buffer = new float[frames * 2];
        buffer[0] = buffer[1] = 1;
        effect.Process(buffer, 2, rate, values);
        return (DspMath.Channel(buffer, 2, 0), DspMath.Channel(buffer, 2, 1));
    }

    /// <summary>Steady-state output peak (dB) for a 1 kHz sine at each input level (dB), measured after 0.3 s.</summary>
    public static double[] Transfer(AudioEffect effect, IReadOnlyDictionary<string, double> values, int rate, double[] inputDb)
    {
        int frames = (int)(rate * 0.4);
        return inputDb.Select(db =>
        {
            float amp = (float)DspMath.DbToGain(db);
            var buffer = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                buffer[i] = amp * MathF.Sin(2 * MathF.PI * 1000 * i / rate);
            }

            effect.Process(buffer, 1, rate, values);
            float peak = 0;
            for (int i = (int)(rate * 0.3); i < frames; i++)
            {
                peak = Math.Max(peak, Math.Abs(buffer[i]));
            }

            return DspMath.GainToDb(peak);
        }).ToArray();
    }

    /// <summary>Output against input for a slow ramp from −1 to 1 (the waveshaper curve), <paramref name="points"/> samples.</summary>
    public static float[] Shape(AudioEffect effect, IReadOnlyDictionary<string, double> values, int rate, int points = 512)
    {
        var buffer = new float[points];
        for (int i = 0; i < points; i++)
        {
            buffer[i] = -1 + (2f * i / (points - 1));
        }

        effect.Process(buffer, 1, rate, values);
        return buffer;
    }

    /// <summary>Average magnitude spectrum in dB (mono mix, 4096-point Hann frames) at <paramref name="frequencies"/>.</summary>
    public static double[] Spectrum(float[] samples, int channels, int rate, double[] frequencies)
    {
        const int N = 4096;
        int frames = samples.Length / channels;
        var sum = new double[(N / 2) + 1];
        int count = 0;
        var re = new double[N];
        var im = new double[N];
        for (int start = 0; start + N <= Math.Max(frames, N) && count < 64; start += N / 2)
        {
            for (int i = 0; i < N; i++)
            {
                double v = 0;
                int f = start + i;
                if (f < frames)
                {
                    for (int c = 0; c < channels; c++)
                    {
                        v += samples[(f * channels) + c];
                    }
                }

                re[i] = v / channels * (0.5 - (0.5 * Math.Cos(2 * Math.PI * i / N)));
                im[i] = 0;
            }

            Fft.Transform(re, im, inverse: false);
            for (int k = 0; k < sum.Length; k++)
            {
                sum[k] += Math.Sqrt((re[k] * re[k]) + (im[k] * im[k]));
            }

            count++;
        }

        return frequencies.Select(f =>
        {
            int k = Math.Clamp((int)Math.Round(f * N / rate), 0, N / 2);
            return DspMath.GainToDb(sum[k] / Math.Max(1, count) / (N / 4.0));
        }).ToArray();
    }
}
