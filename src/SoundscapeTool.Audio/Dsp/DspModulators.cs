namespace SoundscapeTool.Audio.Dsp;

/// <summary>
/// <c>pos_t</c>/<c>pos_one_t</c> of <c>snd_dsp.cpp</c>: a position that advances by a 20-bit fixed-point step,
/// looping or stopping at the end of a table.
/// </summary>
internal sealed class TablePosition
{
    private const int Bits = 20;
    private readonly int _d;
    private readonly bool _oneShot;
    private readonly int _step;
    private int _cstep;
    private int _pos;
    private int _held;

    public TablePosition(int d, double step, bool oneShot)
    {
        _d = d;
        _oneShot = oneShot;
        double limited = step;
        int max = (1 << (32 - Bits)) - 1;
        if ((int)limited > max)
        {
            limited = (limited - (int)limited) + max;
        }

        _step = (int)(limited * (1 << Bits));
    }

    public bool HitEnd { get; private set; }

    /// <summary>Current position, then advance (<c>POS_GetNext</c> / <c>POS_ONE_GetNext</c>).</summary>
    public int Next()
    {
        if (!_oneShot)
        {
            _cstep += _step;
            _pos += _cstep >> Bits;
            _cstep -= (_cstep >> Bits) << Bits;
            if (_pos > _d)
            {
                _pos -= _d + 1;
            }

            if (_pos < 0)
            {
                _pos += _d + 1;
            }

            return _pos;
        }

        // The engine returns its (already out-of-range) position after the end; hold the last valid one instead.
        int pos = HitEnd ? _held : _pos;
        if (HitEnd)
        {
            return pos;
        }

        _cstep += _step;
        _pos += _cstep >> Bits;
        _cstep -= (_cstep >> Bits) << Bits;
        if (_step == 0 || _pos < 0 || _pos >= _d)
        {
            HitEnd = true;
        }
        else
        {
            pos = _pos;
            _held = pos;
        }

        return pos;
    }
}

/// <summary><c>rmp_t</c>: a ramp between two integers over a time, used for gate attack/decay and delay glides.</summary>
internal sealed class Ramp
{
    private TablePosition? _ps;
    private int _initial;
    private int _sign = 1;
    private int _previous;
    private bool _endAtTime;

    /// <summary>True once the ramp reached its end (a fresh, unstarted ramp is also "at its end").</summary>
    public bool HitEnd { get; private set; } = true;

    /// <summary>
    /// <c>RMP_Init</c>. With <paramref name="endAtTime"/> the value moves by at most 1 per sample and the ramp ends when its time
    /// is up, even short of the target (the envelope's ramps); otherwise it always reaches the target.
    /// </summary>
    public void Init(double seconds, int rate, int initial, int target, bool endAtTime = false)
    {
        _endAtTime = endAtTime;
        int run = (int)(seconds * rate);
        int rise = target - initial;
        double step = run <= 0 ? 0 : Math.Abs(rise) / (double)run;
        _ps = new TablePosition(Math.Abs(rise), step, oneShot: true);
        _previous = initial;
        _initial = initial;
        _sign = rise < 0 ? -1 : 1;
        HitEnd = false;
    }

    public void SetEnd() => HitEnd = true;

    public int Next()
    {
        if (HitEnd || _ps is null)
        {
            return _previous;
        }

        int d = _ps.Next();
        if (_ps.HitEnd)
        {
            HitEnd = true;
        }

        int y = _sign > 0 ? _initial + d : _initial - d;
        if (!_endAtTime)
        {
            _previous = y;
        }
        else if (Math.Abs(y - _previous) >= 1)
        {
            _previous += _sign;
        }

        return _previous;
    }
}

/// <summary>
/// <c>LFO</c>: a wave-table oscillator. As a chain processor it ignores its input and outputs the table value,
/// which is how the "shock muffle" presets (35–37) produce a ringing tone.
/// </summary>
internal sealed class Lfo : IDspProcessor
{
    private const int Amp = (1 << 14) - 1;
    public const int TableSize = 512;
    private static readonly int[][] Tables = Enumerable.Range(0, 9).Select(Build).ToArray();

    private readonly int[] _table;
    private readonly TablePosition _pos;
    private readonly int _gain;

    public Lfo(int wave, double hz, bool oneShot, double gain, int rate)
    {
        _table = Tables[Math.Min(8, Math.Max(0, wave))];
        _gain = (int)(gain * Q.PMax);
        double step = hz / ((double)rate / TableSize);
        _pos = new TablePosition(TableSize, step, oneShot);
    }

    public float Process(float x)
    {
        int i = _pos.Next();
        int w = _table[i];
        return (_gain == Q.PMax ? w : (w * _gain) >> 12) / 32768f;
    }

    /// <summary><c>LFOWAV_Fill</c>; the tables hold 513 entries and the last one stays 0.</summary>
    private static int[] Build(int type)
    {
        const int count = TableSize;
        var w = new int[count + 1];
        var rnd = new Random(type);
        for (int i = 0; i < count; i++)
        {
            double f = (double)i / count;
            w[i] = type switch
            {
                1 => i > count / 2 ? (int)((2f * Amp) - (2f * Amp * i / count)) : (int)(2f * Amp * i / count),
                2 => i > count / 2 ? 0 : Amp,
                3 or 7 => (int)(Amp * f),
                4 => rnd.Next(0, Amp + 1),
                5 => (int)(Amp * Math.Pow(f, 2)),
                6 => (int)(Amp * Math.Pow(1.0 - f, 2)),
                8 => Amp - (int)(Amp * f),
                _ => ((int)(Amp * Math.Sin((2.0 * Math.PI * f) + (Math.PI * 1.5))) + Amp) / 2,
            };
        }

        return w;
    }
}

/// <summary>
/// <c>EFO</c>: envelope follower and noise gate. With a threshold the gate passes the signal only while its
/// envelope is above it (with 1000-unit hysteresis, attack and decay ramps); without one the output is the envelope.
/// </summary>
internal sealed class EnvelopeGate : IDspProcessor
{
    private const int Hysteresis = 1000;
    private readonly bool _gate;
    private readonly bool _exponential;
    private readonly int _threshold;
    private readonly int _thresholdOff;
    private readonly double _attack;
    private readonly double _decay;
    private readonly int _rate;
    private readonly float _l;
    private readonly Ramp _rampAttack = new();
    private readonly Ramp _rampDecay = new();
    private float _envelope;
    private bool _on;

    public EnvelopeGate(double thresholdDb, double attackMs, double decayMs, bool exponential, int rate)
    {
        _rate = rate;
        _exponential = exponential;
        _attack = attackMs / 1000.0;
        _decay = decayMs / 1000.0;
        int threshold = thresholdDb == 0 ? 0 : (int)(Math.Pow(10, thresholdDb / 20.0) * 32768);
        _gate = threshold > 0;
        _threshold = threshold;
        _thresholdOff = Math.Max(1, threshold - Hysteresis);

        // The engine's envelope has L = 1 − 2^-11 per sample at 44.1 kHz; keep the same time constant at other rates.
        _l = (float)Math.Pow(1.0 - (1.0 / 2048), 44100.0 / rate);
        _rampAttack.SetEnd();
        _rampDecay.SetEnd();
    }

    public float Process(float x)
    {
        float xi = x * 32768f;
        float xa = Math.Abs(xi);
        _envelope = xa + ((_envelope - xa) * _l);
        if (!_gate)
        {
            return _envelope / 32768f;
        }

        bool previous = _on;
        _on = previous ? _envelope >= _thresholdOff : _envelope >= _threshold;
        if (_on)
        {
            if (previous && _rampAttack.HitEnd)
            {
                return x;
            }

            if (!previous)
            {
                int start = _rampDecay.HitEnd ? 0 : _rampDecay.Next();
                _rampDecay.SetEnd();
                _rampAttack.Init(_attack, _rate, start, Q.PMax);
                return x * start / Q.PMax;
            }

            return x * _rampAttack.Next() / Q.PMax;
        }

        if (!previous && _rampDecay.HitEnd)
        {
            return 0;
        }

        int r;
        if (previous)
        {
            r = _rampAttack.HitEnd ? Q.PMax : _rampAttack.Next();
            _rampAttack.SetEnd();
            _rampDecay.Init(_decay, _rate, r, 0);
        }
        else if (!_rampDecay.HitEnd)
        {
            r = _rampDecay.Next();
        }
        else
        {
            return x;
        }

        float gain = r / (float)Q.PMax;
        return _exponential ? x * gain * gain : x * gain;
    }
}

/// <summary><c>MDY</c>: a delay whose length jumps to a random shorter value now and then, gliding between the two by crossfade.</summary>
internal sealed class ModulatedDelay : IDspProcessor, IDspModulatable
{
    private readonly Delay _delay;
    private readonly int _rate;
    private readonly double _glide;
    private readonly int _modTime;
    private readonly double _depth;
    private readonly float _mix;
    private readonly Ramp _ramp = new();
    private readonly Random _random = new();
    private int _modCurrent;
    private bool _changing;
    private int _target;
    private float _crossfade;

    public ModulatedDelay(Delay delay, int rate, double glideSeconds, double modSeconds, double depth, double mix)
    {
        _delay = delay;
        _rate = rate;
        _glide = glideSeconds;
        _modTime = (int)(modSeconds * rate);
        _modCurrent = _modTime;
        _depth = depth;
        _mix = (int)(Q.PMax * mix) / (float)Q.PMax;
    }

    public float Process(float x)
    {
        float y;
        if (!_changing)
        {
            y = _delay.Process(x);
            if (_modTime == 0)
            {
                return Mix(x, y);
            }
        }
        else
        {
            y = _delay.ProcessCrossfade(x, _target, _crossfade);
            _crossfade = _ramp.Next() / (float)Q.PMax;
            if (_ramp.HitEnd)
            {
                _delay.SetTap(_target);
                _changing = false;
            }
        }

        if (_modTime != 0 && _modCurrent-- == 0)
        {
            _modCurrent = _modTime;
            int d0 = _delay.MaxDelay;
            int low = (int)(d0 * (1.0 - _depth));
            ChangeTap(_random.Next(low, d0 + 1));
        }

        return Mix(x, y);
    }

    public int MaxDelay => _delay.MaxDelay;

    /// <summary>The tap the delay reads (or is gliding to).</summary>
    public int Tap => _changing ? _target : _delay.MainTapSamples;

    /// <summary>
    /// <c>MDY_Mod</c>: <paramref name="value"/> 1 … -1 sets the tap to 0 … the full delay; below -2 the value is taken +10 and the
    /// output's phase is inverted.
    /// </summary>
    public void Modulate(float value)
    {
        _phaseInvert = value < -2;
        if (_phaseInvert)
        {
            value += 10;
        }

        float v2 = -(value + 1f) / 2f;
        int d0 = _delay.MaxDelay;
        ChangeTap(d0 + (int)(d0 * v2));
    }

    private bool _phaseInvert;

    /// <summary><c>MDY_ChangeVal</c>: glide to tap <paramref name="t"/> (capped at the full delay) over the glide time.</summary>
    public void ChangeTap(int t)
    {
        _target = Math.Min(_delay.MaxDelay, t);
        _changing = true;
        _ramp.Init(_glide, _rate, 0, Q.PMax);
        _crossfade = 0;
    }

    private float Mix(float x, float y) => x + (((_phaseInvert ? -y : y) - x) * _mix);
}

/// <summary>
/// <c>CRS</c>: chorus/flanger. An LFO (wave 0–8, rate in Hz) sweeps the tap of a linear delay of up to 100 ms × depth; each change
/// of the LFO value glides to the new tap over 5 ms. The result is mixed with the input by <c>mix</c>.
/// </summary>
internal sealed class Chorus : IDspProcessor
{
    private const int LfoBits = 14;
    private readonly ModulatedDelay _delay;
    private readonly Lfo _lfo;
    private int _lfoPrevious;

    public Chorus(int lfoType, double hz, double depth, double mix, int rate)
    {
        int d = (int)(depth * Q.MsToSamples(100, rate));
        _delay = new ModulatedDelay(new Delay(d, 0, Q.PMax, Delay.Linear), rate, 0.005, 0, 0, mix);
        _lfo = new Lfo(lfoType, hz, oneShot: false, gain: 1.0, rate);
    }

    public float Process(float x)
    {
        float y = _delay.Process(x);
        int l = (int)MathF.Round(_lfo.Process(x) * 32768f);
        if (l != _lfoPrevious)
        {
            int d = _delay.MaxDelay;
            l = Math.Max(0, l);
            _delay.ChangeTap(d - ((l * d) >> LfoBits));
            _lfoPrevious = l;
        }

        return y;
    }
}

/// <summary>
/// <c>ENV</c>: a one-shot ADSR envelope (attack 0→amp1, decay →amp2, sustain →amp3, release →0) multiplied into the signal.
/// The ramps move at most one 14-bit step per sample and stop when their time is up; after the release the output is silent.
/// </summary>
internal sealed class Envelope : IDspProcessor
{
    private const int Bits = 14;
    private readonly Ramp[] _ramps = { new(), new(), new(), new() };
    private readonly bool _exponential;
    private int _index;
    private bool _done;

    public Envelope(double amp1, double amp2, double amp3, double attackMs, double decayMs, double sustainMs, double releaseMs, bool exponential, int rate)
    {
        int a1 = (int)(amp1 * (1 << Bits));
        int a2 = (int)(amp2 * (1 << Bits));
        int a3 = (int)(amp3 * (1 << Bits));
        _ramps[0].Init(attackMs / 1000.0, rate, 0, a1, endAtTime: true);
        _ramps[1].Init(decayMs / 1000.0, rate, a1, a2, endAtTime: true);
        _ramps[2].Init(sustainMs / 1000.0, rate, a2, a3, endAtTime: true);
        _ramps[3].Init(releaseMs / 1000.0, rate, a3, 0, endAtTime: true);
        _exponential = exponential;
    }

    public float Process(float x)
    {
        if (_done)
        {
            return 0;
        }

        var ramp = _ramps[_index];
        float y = ramp.Next() / (float)(1 << Bits);
        if (ramp.HitEnd && ++_index > 3)
        {
            _done = true;
        }

        return _exponential ? x * y * y : x * y;
    }
}

/// <summary>
/// <c>PTC</c>: pitch shift without changing the length. Input is collected in slices of <c>timeslice</c> ms; each full slice is
/// lengthened (pitch up) or shortened (pitch down) by repeating or cutting its end with a linear crossfade, and the previous
/// rebuilt slice is read back at <c>pitch</c> × speed. One slice of latency, as in the engine.
/// </summary>
internal sealed class PitchShifter : IDspProcessor
{
    private readonly float[] _in;
    private readonly float[] _out;
    private readonly int _crossfade;
    private readonly int _cut;
    private readonly bool _expand;
    private readonly double _step;
    private TablePosition _position;
    private int _index;

    public PitchShifter(double pitch, double timesliceMs, double crossfadeMs, int rate)
    {
        double cutdup = Math.Abs((pitch - 1.0) * timesliceMs);
        double slice = Math.Max(timesliceMs, 1.1 * cutdup);
        double xfade = Math.Min(crossfadeMs, 0.9 * cutdup);
        xfade = Math.Min(xfade, 0.9 * (slice - cutdup));
        _crossfade = Q.MsToSamples(xfade, rate);
        _cut = Q.MsToSamples(cutdup, rate);
        _in = new float[Math.Max(1, Q.MsToSamples(slice, rate))];
        _out = new float[Math.Max(1, Q.MsToSamples(slice * pitch, rate))];
        _expand = pitch > 1.0;
        _step = pitch;
        _position = new TablePosition(_out.Length, _step, oneShot: true);
    }

    public float Process(float x)
    {
        _in[_index++] = x;
        int i = _position.Next();
        float y = i < _out.Length ? _out[i] : 0f;
        if (_index >= _in.Length)
        {
            _index = 0;
            _position = new TablePosition(_out.Length, _step, oneShot: true);
            if (_expand)
            {
                TimeExpand();
            }
            else
            {
                TimeCompress();
            }
        }

        return y;
    }

    private float Fade(float fadeIn, float fadeOut, int position) => fadeOut + ((fadeIn - fadeOut) * position / _crossfade);

    /// <summary>Repeat the last <c>cut</c> samples; the end of the slice crossfades into the start of the repeat.</summary>
    private void TimeExpand()
    {
        int cin = _in.Length;
        int last = cin - 1;
        int m = cin - _cut;
        int p = m - _crossfade;
        int q = cin - _crossfade;
        Array.Copy(_in, _out, Math.Min(Math.Max(q, 0), _out.Length));
        for (int i = Math.Max(q, 0), j = p; i <= last && i < _out.Length; i++, j++)
        {
            _out[i] = j >= 0 ? Fade(_in[j], _in[i], i - q) : _in[i];
        }

        for (int i = Math.Max(m, 0), j = last + 1; i <= last && j < _out.Length; i++, j++)
        {
            _out[j] = _in[i];
        }
    }

    /// <summary>Drop the last <c>cut</c> samples; the part before the cut crossfades into the end of the slice.</summary>
    private void TimeCompress()
    {
        int cin = _in.Length;
        int m = cin - _cut;
        int p = cin - _crossfade;
        int q = m - _crossfade;
        Array.Copy(_in, _out, Math.Min(Math.Max(q, 0), _out.Length));
        for (int i = Math.Max(q, 0), j = p + (Math.Max(q, 0) - q); i < m && i < _out.Length; i++, j++)
        {
            _out[i] = Fade(_in[j], _in[i], i - q);
        }
    }
}