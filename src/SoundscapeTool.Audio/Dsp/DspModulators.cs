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

    /// <summary>True once the ramp reached its end (a fresh, unstarted ramp is also "at its end").</summary>
    public bool HitEnd { get; private set; } = true;

    public void Init(double seconds, int rate, int initial, int target)
    {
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

        _previous = _sign > 0 ? _initial + d : _initial - d;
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
internal sealed class ModulatedDelay : IDspProcessor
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
            _target = Math.Min(d0, _random.Next(low, d0 + 1));
            _changing = true;
            _ramp.Init(_glide, _rate, 0, Q.PMax);
            _crossfade = 0;
        }

        return Mix(x, y);
    }

    private float Mix(float x, float y) => x + ((y - x) * _mix);
}
