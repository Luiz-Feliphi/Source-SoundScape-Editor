namespace SoundscapeTool.Audio.Effects;

/// <summary>In-place iterative radix-2 FFT on separate real/imaginary arrays (length must be a power of two).</summary>
public static class Fft
{
    public static void Transform(double[] re, double[] im, bool inverse)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = 2 * Math.PI / len * (inverse ? 1 : -1);
            double wr = Math.Cos(angle), wi = Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + (len / 2);
                    double tr = (re[b] * cr) - (im[b] * ci);
                    double ti = (re[b] * ci) + (im[b] * cr);
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    (cr, ci) = ((cr * wr) - (ci * wi), (cr * wi) + (ci * wr));
                }
            }
        }

        if (inverse)
        {
            for (int i = 0; i < n; i++)
            {
                re[i] /= n;
                im[i] /= n;
            }
        }
    }
}

public enum BiquadKind
{
    LowPass,
    HighPass,
    BandPass,
    Notch,
    Peak,
    LowShelf,
    HighShelf,
}

/// <summary>A second-order section designed with the RBJ "Audio EQ Cookbook" formulas, transposed direct form II.</summary>
public sealed class Biquad
{
    private readonly double _b0, _b1, _b2, _a1, _a2;
    private double _z1, _z2;

    public Biquad(BiquadKind kind, double frequency, double q, double gainDb, int rate)
    {
        double f = Math.Clamp(frequency, 1, (rate / 2.0) * 0.98);
        double w = 2 * Math.PI * f / rate;
        double cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * Math.Max(0.05, q));
        double a = Math.Pow(10, gainDb / 40);
        double b0, b1, b2, a0, a1, a2;
        switch (kind)
        {
            case BiquadKind.LowPass:
                b0 = (1 - cos) / 2; b1 = 1 - cos; b2 = b0; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha;
                break;
            case BiquadKind.HighPass:
                b0 = (1 + cos) / 2; b1 = -(1 + cos); b2 = b0; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha;
                break;
            case BiquadKind.BandPass:
                b0 = alpha; b1 = 0; b2 = -alpha; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha;
                break;
            case BiquadKind.Notch:
                b0 = 1; b1 = -2 * cos; b2 = 1; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha;
                break;
            case BiquadKind.Peak:
                b0 = 1 + (alpha * a); b1 = -2 * cos; b2 = 1 - (alpha * a); a0 = 1 + (alpha / a); a1 = -2 * cos; a2 = 1 - (alpha / a);
                break;
            case BiquadKind.LowShelf:
            {
                double s = 2 * Math.Sqrt(a) * alpha;
                b0 = a * ((a + 1) - ((a - 1) * cos) + s); b1 = 2 * a * ((a - 1) - ((a + 1) * cos)); b2 = a * ((a + 1) - ((a - 1) * cos) - s);
                a0 = (a + 1) + ((a - 1) * cos) + s; a1 = -2 * ((a - 1) + ((a + 1) * cos)); a2 = (a + 1) + ((a - 1) * cos) - s;
                break;
            }

            default:
            {
                double s = 2 * Math.Sqrt(a) * alpha;
                b0 = a * ((a + 1) + ((a - 1) * cos) + s); b1 = -2 * a * ((a - 1) + ((a + 1) * cos)); b2 = a * ((a + 1) + ((a - 1) * cos) - s);
                a0 = (a + 1) - ((a - 1) * cos) + s; a1 = 2 * ((a - 1) - ((a + 1) * cos)); a2 = (a + 1) - ((a - 1) * cos) - s;
                break;
            }
        }

        _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b2 / a0; _a1 = a1 / a0; _a2 = a2 / a0;
    }

    public float Process(float x)
    {
        double y = (_b0 * x) + _z1;
        _z1 = (_b1 * x) - (_a1 * y) + _z2;
        _z2 = (_b2 * x) - (_a2 * y);
        return (float)y;
    }
}

/// <summary>A delay line read at fractional positions (linear interpolation), for modulated effects.</summary>
public sealed class DelayLine
{
    private readonly float[] _buffer;
    private int _write;

    public DelayLine(int maxSamples) => _buffer = new float[Math.Max(4, maxSamples + 4)];

    public void Write(float x)
    {
        _buffer[_write] = x;
        _write = (_write + 1) % _buffer.Length;
    }

    /// <summary>The sample written <paramref name="delay"/> samples ago (1 = the last one written).</summary>
    public float Read(double delay)
    {
        delay = Math.Clamp(delay, 1, _buffer.Length - 2);
        double pos = _write - delay;
        if (pos < 0)
        {
            pos += _buffer.Length;
        }

        int i = (int)pos;
        double frac = pos - i;
        float a = _buffer[i % _buffer.Length], b = _buffer[(i + 1) % _buffer.Length];
        return (float)(a + ((b - a) * frac));
    }
}

/// <summary>Helpers shared by the effects: per-channel views of interleaved buffers, dB, wet/dry mixing, STFT.</summary>
public static class DspMath
{
    public static double DbToGain(double db) => Math.Pow(10, db / 20);

    public static double GainToDb(double gain) => gain <= 1e-9 ? -180 : 20 * Math.Log10(gain);

    /// <summary>Balanced wet/dry: at 0 only dry, at 0.5 both at full level, at 1 only wet.</summary>
    public static float Mix(float dry, float wet, double mix) =>
        (float)((dry * Math.Min(1, 2 * (1 - mix))) + (wet * Math.Min(1, 2 * mix)));

    /// <summary>Runs a fresh per-channel processor over each channel of an interleaved buffer.</summary>
    public static void PerChannel(float[] samples, int channels, Func<int, Func<float, float>> create)
    {
        for (int c = 0; c < channels; c++)
        {
            var process = create(c);
            for (int i = c; i < samples.Length; i += channels)
            {
                samples[i] = process(samples[i]);
            }
        }
    }

    public static float[] Channel(float[] samples, int channels, int c)
    {
        var x = new float[samples.Length / channels];
        for (int f = 0; f < x.Length; f++)
        {
            x[f] = samples[(f * channels) + c];
        }

        return x;
    }

    public static void SetChannel(float[] samples, int channels, int c, float[] x)
    {
        int frames = Math.Min(x.Length, samples.Length / channels);
        for (int f = 0; f < frames; f++)
        {
            samples[(f * channels) + c] = x[f];
        }
    }

    public static int NextPow2(int n)
    {
        int p = 1;
        while (p < n)
        {
            p <<= 1;
        }

        return p;
    }

    /// <summary>
    /// Short-time Fourier processing of one channel: Hann windows with hop = size/4, overlap-add with the same window and
    /// normalisation by the summed window product, so an unchanged spectrum gives back the input. <paramref name="frame"/> gets
    /// the spectrum (re, im) and the frame's first sample index, and may change the spectrum.
    /// </summary>
    public static float[] Stft(float[] x, int size, Action<double[], double[], int> frame)
    {
        int hop = size / 4;
        var window = new double[size];
        for (int i = 0; i < size; i++)
        {
            window[i] = 0.5 - (0.5 * Math.Cos(2 * Math.PI * i / size));
        }

        var output = new double[x.Length];
        var norm = new double[x.Length];
        var re = new double[size];
        var im = new double[size];
        for (int start = -size + hop; start < x.Length; start += hop)
        {
            for (int i = 0; i < size; i++)
            {
                int n = start + i;
                re[i] = n >= 0 && n < x.Length ? x[n] * window[i] : 0;
                im[i] = 0;
            }

            Fft.Transform(re, im, inverse: false);
            frame(re, im, start);
            Fft.Transform(re, im, inverse: true);
            for (int i = 0; i < size; i++)
            {
                int n = start + i;
                if (n >= 0 && n < x.Length)
                {
                    output[n] += re[i] * window[i];
                    norm[n] += window[i] * window[i];
                }
            }
        }

        var y = new float[x.Length];
        for (int n = 0; n < y.Length; n++)
        {
            y[n] = norm[n] > 1e-6 ? (float)(output[n] / norm[n]) : 0;
        }

        return y;
    }
}
