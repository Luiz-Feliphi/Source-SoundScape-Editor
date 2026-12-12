namespace SoundscapeTool.Audio.Dsp;

/// <summary>A single-sample DSP processor (<c>prc_t</c> of the engine's <c>snd_dsp.cpp</c>).</summary>
public interface IDspProcessor
{
    float Process(float x);
}

/// <summary>A processor with a modulation entry point (<c>pfnMod</c>), which the engine drives through <c>DSP_ChangePresetValue</c>.</summary>
public interface IDspModulatable
{
    void Modulate(float value);
}

/// <summary>
/// Ports of the engine's processors. The engine works on 16-bit integers with 12-bit parameters (<c>PBITS</c>);
/// parameters are quantised the same way here (so coefficients match) and the signal runs in floating point, with
/// delay times and filter cutoffs converted for the device's sample rate.
/// </summary>
internal static class Q
{
    public const int PMax = 4096;

    public static int MsToSamples(double ms, int rate) => (int)(ms * rate / 1000.0);

    public static double Param(DspProcessorSpec spec, int index, double lo, double hi)
    {
        double v = spec.Get(index);

        // PRC_CheckParams: zero always passes; anything else outside the range is clamped.
        return v != 0 && (v > hi || v < lo) ? Math.Clamp(v, lo, hi) : v;
    }
}

/// <summary>First-order IIR section (<c>IIRFilter_Update_Order1</c>) with the engine's quantised coefficients.</summary>
internal sealed class FilterSection
{
    private readonly float _a1;
    private readonly float _b0;
    private readonly float _b1;
    private float _w1;

    public FilterSection(int a1, int b0, int b1)
    {
        _a1 = a1 / (float)Q.PMax;
        _b0 = b0 / (float)Q.PMax;
        _b1 = b1 / (float)Q.PMax;
    }

    public float Process(float x)
    {
        float w0 = x - (_a1 * _w1);
        float y = (_b1 * _w1) + (_b0 * w0);
        _w1 = w0;
        return y;
    }

    /// <summary><c>FLT_Design_3db_IIR</c> (type 0 low-pass, 1 high-pass).</summary>
    public static (int A1, int B0, int B1) Design(double cutoff, int type, int rate)
    {
        double wc = 2.0 * Math.PI * cutoff / rate;
        double oc = Math.Tan(wc / 2.0);
        double fa = (1.0 - oc) / (1.0 + oc);
        double fb = type == 1 ? (1.0 + fa) / 2.0 : (1.0 - fa) / 2.0;
        int a1 = (int)(-fa * Q.PMax);
        int b0 = (int)(fb * Q.PMax);
        int b1 = type == 1 ? -b0 : b0;
        return (a1, b0, b1);
    }
}

/// <summary><c>FLT</c>: low/high/band-pass filter made of 1–4 first-order sections.</summary>
internal sealed class Filter : IDspProcessor
{
    private readonly FilterSection[] _sections;

    private Filter(FilterSection[] sections) => _sections = sections;

    /// <summary>Params: type (0 LP, 1 HP, 2 BP), cutoff Hz, bandwidth Hz, quality 0–3, gain.</summary>
    public static Filter Create(double type, double cutoff, double qwidth, double quality, double gain, int rate)
    {
        bool bandPass = qwidth > 0;
        int ftype = bandPass ? 0 : (int)type;
        var (ba, bb0, bb1) = (0, 0, 0);
        if (bandPass)
        {
            (ba, bb0, bb1) = FilterSection.Design(cutoff, 1, rate);
            cutoff += qwidth;
        }

        var (a, b0, b1) = FilterSection.Design(cutoff, ftype, rate);
        int n = Math.Clamp((int)quality, 0, 3);
        if (bandPass)
        {
            n = Math.Max(n, 1);
        }

        var sections = new List<FilterSection>
        {
            bandPass
                ? new FilterSection(ba, (int)(bb0 * (float)gain), (int)(bb1 * (float)gain))
                : new FilterSection(a, (int)(b0 * (float)gain), (int)(b1 * (float)gain)),
        };
        for (int s = 1; s <= n; s++)
        {
            // pf3 is the band-pass high-pass section again; pf1 and pf2 are always the low-pass.
            bool hp = bandPass && s == 3;
            sections.Add(hp ? new FilterSection(ba, bb0, bb1) : new FilterSection(a, b0, b1));
        }

        return new Filter(sections.ToArray());
    }

    public float Process(float x)
    {
        foreach (var s in _sections)
        {
            x = s.Process(x);
        }

        return x;
    }
}

/// <summary><c>DLY</c>: circular delay line with feedback, in the engine's seven flavours.</summary>
internal sealed class Delay : IDspProcessor
{
    public const int Plain = 0;
    public const int Allpass = 1;
    public const int Lowpass = 2;
    public const int Linear = 3;
    public const int FLinear = 4;
    public const int Lowpass4Tap = 5;
    public const int Plain4Tap = 6;

    private readonly int _type;
    private readonly int _d;
    private readonly int _d0;
    private readonly float[] _w;
    private readonly float _a;
    private readonly float _b;
    private readonly FilterSection? _filter;
    private int _p;
    private int _t;
    private int _t1;
    private int _t2;
    private int _t3;

    /// <summary><c>DLY_AllocLP</c>: <paramref name="a"/> feedback and <paramref name="b"/> gain in 0–4096 units.</summary>
    public Delay(int d, int a, int b, int type, (int A1, int B0, int B1)? filter = null)
    {
        _type = type;
        _d = Math.Max(d, 0);
        _d0 = _d;
        _w = new float[_d + 1];
        _t = _t1 = _t2 = _t3 = _d;
        int feedback = a;
        if (HasMultitap(type))
        {
            b = (int)(b * 0.25f);
        }

        if (HasFilter(type) && filter is { } f)
        {
            // FLT_Alloc(…, gain = a / PMAX): the feedback is baked into the filter's numerator.
            float gain = a / (float)Q.PMax;
            _filter = new FilterSection(f.A1, (int)(f.B0 * gain), (int)(f.B1 * gain));
        }

        int ai = Math.Min(a, Q.PMax - 1);
        int bi = b;
        if (type is Linear or FLinear)
        {
            ai = 0;
            bi = Q.PMax;
        }
        else
        {
            bi = NormalizingGain(bi, feedback);
        }

        _a = ai / (float)Q.PMax;
        _b = bi / (float)Q.PMax;
        if (HasMultitap(type))
        {
            ChangeTaps(_d, _d, _d, _d);
        }
    }

    public static bool HasMultitap(int type) => type is Lowpass4Tap or Plain4Tap;

    public static bool HasFilter(int type) => type is FLinear or Lowpass or Lowpass4Tap;

    /// <summary><c>DLY_SetNormalizingGain</c>: lowers the output gain as feedback grows.</summary>
    private static int NormalizingGain(int b, int feedback)
    {
        float fb = MathF.Min(feedback / (float)Q.PMax, 0.999f);
        int bcur = b != 0 ? b : Q.PMax;
        float fgain = 1f / (1f - fb);
        float gain = (int)((1f / fgain) * Q.PMax);
        gain *= 4;
        gain = Math.Clamp(gain, Q.PMax * 0.25f, Q.PMax);
        gain = (bcur / (float)Q.PMax) * gain;
        return (int)gain;
    }

    /// <summary><c>DLY_ChangeTaps</c>: the four taps are sorted and none exceeds the full delay.</summary>
    public void ChangeTaps(int t0, int t1, int t2, int t3)
    {
        int[] t = { t0, t1, t2, t3 };
        Array.Sort(t);
        _t = Math.Min(t[0], _d0);
        _t1 = Math.Min(t[1], _d0);
        _t2 = Math.Min(t[2], _d0);
        _t3 = Math.Min(t[3], _d0);
    }

    public int Size => _d;

    /// <summary>The full delay, which a modulated delay never exceeds (<c>D0</c>).</summary>
    public int MaxDelay => _d0;

    /// <summary>The main tap.</summary>
    public int MainTapSamples => _t;

    /// <summary><c>DLY_ChangeVal</c>: moves the main tap (never beyond the full delay).</summary>
    public void SetTap(int t) => _t = Math.Min(t, _d0);

    /// <summary>
    /// <c>DLY_GetNextXfade</c>: the main tap reads the old and new position blended by <paramref name="blend"/> (0–1);
    /// everything else is the delay's normal step.
    /// </summary>
    public float ProcessCrossfade(float x, int newTap, float blend)
    {
        _tNew = Math.Min(newTap, _d0);
        _blend = blend;
        float result = Process(x);
        _tNew = -1;
        return result;
    }

    private int _tNew = -1;
    private float _blend;

    private float MainTap()
    {
        float s = Tap(_t);
        return _tNew < 0 ? s : s + ((Tap(_tNew) - s) * _blend);
    }

    private float Tap(int t)
    {
        int pout = _p + t;
        return pout <= _d ? _w[pout] : _w[pout - _d - 1];
    }

    private void Advance()
    {
        _p--;
        if (_p < 0)
        {
            _p += _d + 1;
        }
    }

    public float Process(float x)
    {
        float result;
        switch (_type)
        {
            default:
            case Plain:
            {
                float s = MainTap();
                float o = x + (_a * s);
                _w[_p] = o;
                result = o * _b;
                break;
            }

            case Allpass:
            {
                float s = MainTap();
                float s0 = x + (_a * s);
                float o = (-_a * s0) + s;
                _w[_p] = s0;
                result = o * _b;
                break;
            }

            case Lowpass:
            {
                float s = MainTap();
                float o = x + (_filter?.Process(s) ?? 0f);
                _w[_p] = o;
                result = o * _b;
                break;
            }

            case Linear:
            {
                result = MainTap();
                _w[_p] = x;
                break;
            }

            case FLinear:
            {
                float s = MainTap();
                float o = _filter?.Process(s) ?? 0f;
                _w[_p] = x;
                result = o * _b;
                break;
            }

            case Plain4Tap:
            {
                float sum = MainTap() + Tap(_t1) + Tap(_t2) + Tap(_t3);
                float s4 = Tap(_t3);
                _w[_p] = x + (s4 * _a);
                result = (sum + x) * _b;
                break;
            }

            case Lowpass4Tap:
            {
                float sum = MainTap() + Tap(_t1) + Tap(_t2) + Tap(_t3);
                float s4 = Tap(_t3);
                _w[_p] = x + (_filter?.Process(s4) ?? 0f);
                result = (sum + x) * _b;
                break;
            }
        }

        Advance();
        return result;
    }

    /// <summary>The diffusor's inner step: an all-pass using this delay's normalised parameters.</summary>
    public float ProcessAllpass(float x)
    {
        float s = Tap(_t);
        float s0 = x + (_a * s);
        float o = (-_a * s0) + s;
        _w[_p] = s0;
        Advance();
        return o * _b;
    }
}

/// <summary><c>DFR</c>: a diffusor, 1–8 all-pass delays in series.</summary>
internal sealed class Diffuser : IDspProcessor
{
    private static readonly float[] Delays = { 13, 19, 26, 21, 32, 36, 38, 16, 24, 28, 41, 35, 10, 46, 50, 27 };
    private static readonly float[] Feedbacks = { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };

    private readonly Delay[] _delays;

    private Diffuser(Delay[] delays) => _delays = delays;

    public static Diffuser Create(DspProcessorSpec spec, int rate)
    {
        double size = Q.Param(spec, 0, 0, 1);
        double numDelays = Q.Param(spec, 1, 0, 4);
        double feedback = Q.Param(spec, 2, 0, 1);
        double gain = Q.Param(spec, 3, 0, 10);
        if (gain == 0)
        {
            gain = 1;
        }

        int n = Math.Clamp((int)Math.Round(numDelays, MidpointRounding.ToEven), 1, 8);
        var delays = new Delay[n];
        for (int i = 0; i < n; i++)
        {
            int s = (int)(Delays[i] * (float)size);
            int d = Q.MsToSamples(s, rate);
            int a = (int)Math.Min(0.999 * Q.PMax, (double)(Feedbacks[i] * Q.PMax * (float)feedback));
            int b = (int)((float)gain * Q.PMax);
            delays[i] = new Delay(d, a, b, Delay.Allpass);
        }

        return new Diffuser(delays);
    }

    public float Process(float x)
    {
        foreach (var d in _delays)
        {
            x = d.ProcessAllpass(x);
        }

        return x;
    }
}

/// <summary><c>RVA</c>: parallel feedback delays, the engine's room reverb.</summary>
internal sealed class Reverb : IDspProcessor
{
    private const int MinSeparation = 7;

    private readonly IDspProcessor[] _delays;
    private readonly bool _parallelFilters;
    private readonly FilterSection[]? _outputFilter;

    private Reverb(IDspProcessor[] delays, bool parallelFilters, FilterSection[]? outputFilter)
    {
        _delays = delays;
        _parallelFilters = parallelFilters;
        _outputFilter = outputFilter;
    }

    public static Reverb Create(DspProcessorSpec spec, int rate)
    {
        double sizeMax = Q.Param(spec, 0, 0, 1000);
        double sizeMin = Q.Param(spec, 1, 0, 1000);
        double numDelays = Q.Param(spec, 2, 1, 12);
        double feedback = Q.Param(spec, 3, 0, 1);
        double gain = Q.Param(spec, 4, 0, 10);
        double cutoff = Q.Param(spec, 5, 10, 22050);
        bool parallel = Q.Param(spec, 6, 0, 1) != 0;
        double modDelay = Q.Param(spec, 7, 0, 50);
        double modRate = Q.Param(spec, 8, 0, 10);
        double width = Math.Abs(Q.Param(spec, 9, -1000, 1000));
        double depth = Math.Abs(Q.Param(spec, 10, -1000, 1000));
        double height = Math.Abs(Q.Param(spec, 11, -1000, 1000));
        double fbWidth = Q.Param(spec, 12, -1, 1);
        double fbDepth = Q.Param(spec, 13, -1, 1);
        double fbHeight = Q.Param(spec, 14, -1, 1);
        double taps = Q.Param(spec, 15, 0, 0.333);

        int m = (int)Math.Clamp(numDelays, 1, 12);
        var d = new int[12];
        var a = new int[12];
        var b = new int[12];
        if ((int)width != 0 || (int)height != 0 || (int)depth != 0)
        {
            if (m < 3)
            {
                m = 3;
            }

            if (m is > 3 and < 6)
            {
                m = 6;
            }

            if (m is > 6 and < 9)
            {
                m = 9;
            }

            if (m > 9)
            {
                m = 12;
            }

            var rgd = new float[] { (float)width, (float)depth, (float)height };
            var rgf = new float[] { (float)fbWidth, (float)fbDepth, (float)fbHeight };
            ConstructDelays(rgd, rgf, m, d, a, b, (float)gain, (float)feedback, rate);
        }
        else
        {
            for (int i = 0; i < m; i++)
            {
                d[i] = Q.MsToSamples(sizeMin + (int)(((float)(sizeMax - sizeMin) / m) * i), rate);
                a[i] = i == 0
                    ? (int)Math.Min(0.999 * Q.PMax, Q.PMax * feedback)
                    : (int)Math.Min(0.999 * Q.PMax, Q.PMax * NormalizeFeedback(d[0], (float)feedback, d[i]));
                b[i] = (int)((float)(gain * Q.PMax) / m);
            }
        }

        (int A1, int B0, int B1)? lowpass = cutoff != 0 ? FilterSection.Design(cutoff, 0, rate) : null;
        bool btaps = taps > 0;
        var delays = new Delay[m];
        for (int i = 0; i < m; i++)
        {
            int type;
            if (lowpass is not null && parallel)
            {
                type = a[i] < 0 ? Delay.FLinear : Delay.Lowpass;
            }
            else
            {
                type = btaps ? Delay.Plain4Tap : Delay.Plain;
            }

            if (type == Delay.Lowpass && btaps)
            {
                type = Delay.Lowpass4Tap;
            }

            delays[i] = new Delay(d[i], Math.Abs(a[i]), b[i], type, Delay.HasFilter(type) ? lowpass : null);
            if (Delay.HasMultitap(type))
            {
                float t1 = (float)Math.Max(Q.MsToSamples(5, rate), d[i] * (1.0 - (taps * 3.141592)));
                float t2 = (float)Math.Max(Q.MsToSamples(7, rate), d[i] * (1.0 - (taps * 1.697043)));
                float t3 = (float)Math.Max(Q.MsToSamples(10, rate), d[i] * (1.0 - (taps * 0.96325)));
                delays[i].ChangeTaps((int)t1, (int)t2, (int)t3, d[i]);
            }
        }

        FilterSection[]? outputFilter = null;
        if (lowpass is { } lp && !parallel)
        {
            outputFilter = new[] { new FilterSection(lp.A1, lp.B0, lp.B1), new FilterSection(lp.A1, lp.B0, lp.B1) };
        }

        IDspProcessor[] lines = delays;
        if (modDelay > 0)
        {
            // fmoddly: every delay becomes a mod delay that jumps within modDelay ms every modRate passes of itself.
            lines = delays.Select(dly =>
            {
                double modTime = dly.Size / (double)rate;
                double modDepth = Math.Clamp(modDelay * 0.001 / modTime, 0.01, 0.99);
                modTime *= modRate;
                return (IDspProcessor)new ModulatedDelay(dly, rate, Math.Min(0.02, modTime / 2), modTime, modDepth, 1.0);
            }).ToArray();
        }

        return new Reverb(lines, parallel && lowpass is not null, outputFilter);
    }

    private static float NormalizeFeedback(int dmin, float fbmin, int dly) => MathF.Pow(fbmin, dly / (float)dmin);

    /// <summary><c>RVA_ConstructDelays</c>: room size in feet (width, depth, height) to delay times and feedbacks.</summary>
    private static void ConstructDelays(float[] rgd, float[] rgf, int m, int[] d, int[] a, int[] b, float gain, float feedback, int rate)
    {
        void Swap(int x, int y)
        {
            (rgd[x], rgd[y]) = (rgd[y], rgd[x]);
            (rgf[x], rgf[y]) = (rgf[y], rgf[x]);
        }

        if (rgd[2] > rgd[1])
        {
            Swap(2, 1);
        }

        if (rgd[1] > rgd[0])
        {
            Swap(1, 0);
        }

        if (rgd[2] > rgd[1])
        {
            Swap(2, 1);
        }

        if (rgf[0] == 0 && rgf[1] == 0 && rgf[2] == 0)
        {
            rgf[0] = rgf[1] = rgf[2] = feedback;
            rgf[0] = NormalizeFeedback((int)rgd[2], rgf[2], (int)rgd[0]);
            rgf[1] = NormalizeFeedback((int)rgd[2], rgf[2], (int)rgd[1]);
        }

        int dmin = m / 3 * MinSeparation;
        float d1 = rgd[1] - rgd[2];
        if (d1 <= dmin)
        {
            rgd[1] += dmin - d1;
        }

        float d2 = rgd[0] - rgd[1];
        if (d2 <= dmin)
        {
            rgd[0] += dmin - d1;
        }

        for (int i = 0; i < m; i++)
        {
            int j = i % 3;
            int delay = (int)rgd[j];
            float r = MathF.Abs(rgf[j]);
            bool predelay = rgf[j] < 0 && i < 3;
            if (rgf[j] < 0 && !predelay)
            {
                delay = Math.Max((int)(rgd[j] / 4f), MinSeparation);
            }

            double dm = i < 3 ? 0 : Math.Max(MinSeparation * (i / 3), (i / 3) * (delay * 0.18));
            delay += (int)dm;
            d[i] = Q.MsToSamples(delay, rate);
            a[i] = (int)Math.Min(0.999 * Q.PMax, Q.PMax * (double)r);
            if (predelay)
            {
                a[i] = -a[i];
            }

            b[i] = (int)(gain * Q.PMax / m);
        }
    }

    public float Process(float x)
    {
        float y = 0;
        foreach (var d in _delays)
        {
            y += d.Process(x);
        }

        if (_parallelFilters || _outputFilter is null)
        {
            return y;
        }

        foreach (var f in _outputFilter)
        {
            y = f.Process(y);
        }

        return y;
    }
}

/// <summary>
/// <c>AMP</c>: gain with optional clipping distortion. With a modulation rate the gain glides, every 1/rate seconds, to a new value
/// between gain×(1−depth) and gain: random when <c>rand</c> is set. Without it the engine means to alternate between the two, but its
/// ramp (<c>POS_ONE_GetNext</c>) ends one unit short of the target, <c>gain == G1</c> never holds and the gain drops once and stays there:
/// underwater (preset 14) is steadily quieter, it does not pulse.
/// </summary>
internal sealed class Amplifier : IDspProcessor
{
    private readonly float _threshold;
    private readonly float _distMix;
    private readonly bool _distort;
    private readonly int _gainMax;
    private readonly int _rate;
    private readonly double _glide;
    private readonly int _modTime;
    private readonly int _depth;
    private readonly bool _random;
    private readonly Ramp _ramp = new();
    private readonly Random _rng = new();
    private int _gain;
    private int _modCurrent;
    private bool _changing;

    public Amplifier(DspProcessorSpec spec, int rate)
    {
        _gain = _gainMax = (int)(Q.Param(spec, 0, 0, 1000) * Q.PMax);
        int threshold = (int)(Q.Param(spec, 1, 0, 1) * 32767.0);
        int distMix = (int)(Q.Param(spec, 2, 0, 1) * Q.PMax);
        _threshold = threshold / 32767f;
        _distMix = distMix / (float)Q.PMax;

        // AMP_GetNext tests the 16-bit threshold against PMAX (4096): only small thresholds distort.
        _distort = threshold < Q.PMax && distMix != 0;

        double modRate = Q.Param(spec, 4, 0, 200);
        if (modRate > 0)
        {
            _glide = Q.Param(spec, 6, 0.01, 100) / 1000.0;
            _modTime = (int)(1.0 / Math.Max(modRate, 0.01) * rate);
            _depth = (int)(Q.Param(spec, 5, 0, 1) * Q.PMax);
        }

        _modCurrent = _modTime;
        _random = Q.Param(spec, 7, 0, 1) > 0;
        _rate = rate;
    }

    public float Process(float x)
    {
        float y = x;
        if (_distort)
        {
            float clipped = Math.Clamp(y, -_threshold, _threshold);
            y = _distMix < 1 ? y + ((clipped - y) * _distMix) : clipped;
        }

        float output = y * _gain / Q.PMax;
        if (!_changing && _modTime == 0)
        {
            return output;
        }

        if (_changing)
        {
            _gain = _ramp.Next();
            if (_ramp.HitEnd)
            {
                _changing = false;
            }
        }

        if (_modTime != 0 && _modCurrent-- == 0)
        {
            _modCurrent = _modTime;
            int g1 = _gainMax - ((_gainMax * _depth) >> 12);
            int g2 = _gainMax;
            int target = _random ? _rng.Next(Math.Min(g1, g2), Math.Max(g1, g2) + 1) : (_gain == g1 ? g2 : g1);
            _changing = true;
            _ramp.Init(_glide, _rate, _gain, target);
        }

        return output;
    }
}

/// <summary>A processor the port does not implement yet; the signal passes through unchanged.</summary>
internal sealed class PassThrough : IDspProcessor
{
    public PassThrough(string type) => Type = type;

    public string Type { get; }

    public float Process(float x) => x;
}

/// <summary>Builds processors from preset entries.</summary>
internal static class DspFactory
{
    public static IDspProcessor Create(DspProcessorSpec spec, int rate, ICollection<string> notes)
    {
        switch (spec.Type)
        {
            case "NULL":
                return new PassThrough("NULL");
            case "FLT":
                return Filter.Create(Q.Param(spec, 0, 0, 2), Q.Param(spec, 1, 10, 22050), Q.Param(spec, 2, 0, 11025), Q.Param(spec, 3, 0, 3), Q.Param(spec, 4, 0, 10), rate);
            case "DLY":
                return CreateDelay(spec, rate);
            case "RVA":
                return Reverb.Create(spec, rate);
            case "DFR":
                return Diffuser.Create(spec, rate);
            case "AMP":
                return new Amplifier(spec, rate);
            case "CRS":
                return new Chorus((int)Q.Param(spec, 0, 0, 8), Q.Param(spec, 1, 0, 1000), Q.Param(spec, 2, 0, 1), Q.Param(spec, 3, 0, 1), rate);
            case "ENV":
                return new Envelope(Q.Param(spec, 1, 0, 1), Q.Param(spec, 2, 0, 1), Q.Param(spec, 3, 0, 1), Q.Param(spec, 4, 0, 20000), Q.Param(spec, 5, 0, 20000),
                    Q.Param(spec, 6, 0, 20000), Q.Param(spec, 7, 0, 20000), Q.Param(spec, 8, 0, 1) > 0, rate);
            case "PTC":
                return new PitchShifter(Q.Param(spec, 0, 0.1, 4), Q.Param(spec, 1, 20, 300), Q.Param(spec, 2, 1, 200), rate);

            case "LFO":
                return new Lfo((int)Q.Param(spec, 0, 0, 8), Q.Param(spec, 1, 0, 16000), Q.Param(spec, 2, 0, 1) > 0, Q.Param(spec, 3, 0, 10), rate);
            case "EFO":
                return new EnvelopeGate(Q.Param(spec, 0, -140, 0), Q.Param(spec, 1, 0, 20000), Q.Param(spec, 2, 0, 20000), Q.Param(spec, 3, 0, 1) > 0, rate);
            case "MDY":
            {
                double modRate = Q.Param(spec, 8, 0.01, 200);
                double modTime = modRate != 0 ? 1.0 / modRate : 0;
                return new ModulatedDelay(CreateDelay(spec, rate), rate, Q.Param(spec, 10, 0.01, 100) / 1000.0, modTime, Q.Param(spec, 9, 0, 1), Q.Param(spec, 11, 0, 1));
            }

            default:
                notes.Add(spec.Type);
                return new PassThrough(spec.Type);
        }
    }

    private static Delay CreateDelay(DspProcessorSpec spec, int rate)
    {
        int type = (int)spec.Get(0);
        double delay = Math.Abs(Q.Param(spec, 1, -1, 1000));
        double feedback = Q.Param(spec, 2, 0, 0.99);
        double gain = Q.Param(spec, 3, 0, 10);
        int d = Q.MsToSamples(delay, rate);
        int a = (int)(feedback * Q.PMax);
        int b = (int)(gain * Q.PMax);
        (int, int, int)? filter = null;
        if (Delay.HasFilter(type))
        {
            // The delay uses the first section of FLT_Params with quality ignored and gain 1.
            double ftype = Q.Param(spec, 4, 0, 2);
            double cutoff = Q.Param(spec, 5, 10, 22050);
            double qwidth = Q.Param(spec, 6, 100, 11025);
            filter = qwidth > 0 ? FilterSection.Design(cutoff, 1, rate) : FilterSection.Design(cutoff, (int)ftype, rate);
        }

        var dly = new Delay(d, a, b, type, filter);
        if (Delay.HasMultitap(type))
        {
            dly.ChangeTaps(d, Q.MsToSamples(Math.Abs(spec.Get(8)), rate), Q.MsToSamples(Math.Abs(spec.Get(9)), rate), Q.MsToSamples(Math.Abs(spec.Get(10)), rate));
        }

        return dly;
    }
}
