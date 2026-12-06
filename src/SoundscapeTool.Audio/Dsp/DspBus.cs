namespace SoundscapeTool.Audio.Dsp;

/// <summary>
/// The wet/dry parameters the engine keeps in the <c>dsp_mix_min</c>, <c>dsp_mix_max</c>, <c>dsp_db_min</c> and
/// <c>dsp_db_mixdrop</c> console variables; they come from the current room preset, and each sound keeps the values it
/// started with.
/// </summary>
public readonly record struct DspMixParams(double MixMin, double MixMax, double DbMin, double DbMixDrop)
{
    public static DspMixParams Default { get; } = new(0.2, 0.8, 80, 0.5);
}

/// <summary>A preset in use by a <see cref="DspChannel"/>: its template and the live processors.</summary>
internal sealed class PresetInstance
{
    private readonly IDspProcessor[] _chain;

    public PresetInstance(DspPreset preset, int rate, ICollection<string> notes)
    {
        Preset = preset;
        _chain = preset.Processors.Select(p => DspFactory.Create(p, rate, notes)).ToArray();
    }

    public DspPreset Preset { get; }

    /// <summary><c>PSET_GetNext</c> for the SIMPLE and LINEAR configurations (the only ones the stock file uses).</summary>
    public float Process(float x)
    {
        foreach (var p in _chain)
        {
            x = p.Process(x);
        }

        return x;
    }
}

/// <summary>
/// One <c>dsp_t</c> of the engine on a stereo device (one mono processor): a current preset, the previous one while
/// crossfading, and the crossfade ramp. Input is the mono average of left and right; output is written to both channels.
/// </summary>
public sealed class DspChannel
{
    private readonly int _rate;
    private readonly double _defaultFade;
    private readonly List<string> _notes;
    private PresetInstance? _current;
    private PresetInstance? _previous;
    private double _rampPosition;
    private double _rampLength;
    private bool _exponential;
    private bool _crossfading;

    internal DspChannel(int rate, double defaultFadeSeconds, List<string> notes)
    {
        _rate = rate;
        _defaultFade = defaultFadeSeconds;
        _notes = notes;
    }

    /// <summary>Preset id (<c>ipset</c>); 0 means off.</summary>
    public int Preset { get; private set; }

    public int PreviousPreset { get; private set; }

    public bool IsCrossfading => _crossfading;

    /// <summary>True when neither the current nor the previous preset is 0 (<c>!DSP_PresetIsOff</c>).</summary>
    public bool IsActive => Preset != 0 || PreviousPreset != 0;

    public DspPreset? CurrentTemplate => _current?.Preset;

    /// <summary><c>DSP_SetPreset</c>: ids outside the file or equal to the current one are ignored.</summary>
    public bool SetPreset(DspPresetFile library, int id)
    {
        if (id < 0 || id >= library.Count || id == Preset)
        {
            return false;
        }

        var template = library.Find(id);
        if (template is null)
        {
            return false;
        }

        var previousTemplate = _current?.Preset;
        _previous = _current;
        PreviousPreset = Preset;
        _current = id == 0 ? null : new PresetInstance(template, _rate, _notes);
        Preset = id;

        // Fade time is the fade-out of the preset being left; without one the channel's default is used (negative = exponential).
        double fade = previousTemplate?.Fade ?? 0;
        _exponential = fade < 0;
        double seconds = Math.Abs(fade) > 0 ? Math.Abs(fade) : _defaultFade;
        _rampLength = Math.Max(1, seconds * _rate);
        _rampPosition = 0;
        _crossfading = true;
        return true;
    }

    /// <summary><c>DSP_ProcessStereoToMono</c>.</summary>
    public void Process(Span<float> left, Span<float> right)
    {
        if (_crossfading && _rampPosition >= _rampLength)
        {
            _crossfading = false;
        }

        if (!_crossfading)
        {
            _previous = null;
            PreviousPreset = 0;
        }

        if (!IsActive)
        {
            return;
        }

        for (int i = 0; i < left.Length; i++)
        {
            float av = (left[i] + right[i]) * 0.5f;
            if (!_crossfading)
            {
                if (_current is null)
                {
                    return;
                }

                float y = _current.Process(av);
                left[i] = right[i] = y;
                continue;
            }

            bool toOrFromOff = _current is null || _previous is null;
            float cl = _current is null ? left[i] : _current.Process(av);
            float cr = _current is null ? right[i] : cl;
            float pl = _previous is null ? left[i] : _previous.Process(av);
            float pr = _previous is null ? right[i] : pl;
            if (!toOrFromOff)
            {
                cr = cl;
                pr = pl;
            }

            float r = (float)Math.Min(1.0, _rampPosition / _rampLength);
            _rampPosition++;
            float k = _exponential ? r * r : r;
            left[i] = pl + ((cl - pl) * k);
            right[i] = pr + ((cr - pr) * k);

            if (_rampPosition >= _rampLength)
            {
                _crossfading = false;
                _previous = null;
                PreviousPreset = 0;
            }
        }
    }
}

/// <summary>
/// The engine's DSP stage for a stereo device: the room effect on a separate "room" bus, the dry bus, and the player
/// effect over the sum (<c>MIX_PaintChannels</c>), with the wet/dry split of <c>SND_GetDspMix</c> and <c>MIX_ScaleChannelVolume</c>.
/// </summary>
public sealed class DspBus
{
    private readonly object _lock = new();
    private readonly int _rate;
    private readonly List<string> _notes = new();
    private DspPresetFile? _library;
    private int _roomCvar;
    private int _roomApplied = -1;
    private int _playerCvar;
    private int _playerApplied = -1;
    private DspMixParams _mix = DspMixParams.Default;
    private float[] _wetLeft = Array.Empty<float>();
    private float[] _wetRight = Array.Empty<float>();

    public DspBus(int sampleRate)
    {
        _rate = sampleRate;
        Room = new DspChannel(sampleRate, 0.2, _notes);
        Player = new DspChannel(sampleRate, 0.1, _notes);
    }

    public DspChannel Room { get; }

    public DspChannel Player { get; }

    /// <summary><c>dsp_volume</c> as the game holds it.</summary>
    public double Volume { get; set; } = 1.0;

    /// <summary><c>dsp_off</c>: all DSP processing disabled.</summary>
    public bool Off { get; set; }

    /// <summary>True when a preset file is loaded; without it no effect can be rendered.</summary>
    public bool HasLibrary
    {
        get
        {
            lock (_lock)
            {
                return _library is not null;
            }
        }
    }

    public DspMixParams CurrentMix
    {
        get
        {
            lock (_lock)
            {
                return _mix;
            }
        }
    }

    /// <summary>Processors the loaded presets use that this port does not implement (they pass the signal through).</summary>
    public IReadOnlyList<string> Notes
    {
        get
        {
            lock (_lock)
            {
                return _notes.Distinct().ToList();
            }
        }
    }

    public void SetLibrary(DspPresetFile? library)
    {
        lock (_lock)
        {
            _library = library;
            _roomApplied = _playerApplied = -1;
            _notes.Clear();
        }
    }

    /// <summary>The <c>dsp_room</c> and <c>dsp_player</c> console variables; applied at the start of the next block like <c>CheckNewDspPresets</c>.</summary>
    public void SetCvars(int room, int player)
    {
        lock (_lock)
        {
            _roomCvar = room;
            _playerCvar = player;
        }
    }

    /// <summary>
    /// <c>dsp_room 1</c> turns on the automatic room detector, which needs the map's geometry; with none, the
    /// automatic preset stays 0 and the room is dry.
    /// </summary>
    public bool RoomActive
    {
        get
        {
            lock (_lock)
            {
                return !Off && _library is not null && _roomCvar != 1 && Room.IsActive;
            }
        }
    }

    public bool PlayerActive
    {
        get
        {
            lock (_lock)
            {
                return !Off && _library is not null && Player.IsActive;
            }
        }
    }

    /// <summary><c>SND_GetDspMix</c>: wet share of a sound by distance and level (0 = dry).</summary>
    public static double GetDspMix(DspMixParams p, double distance, int soundLevel, bool dopplerWave = false)
    {
        if (dopplerWave)
        {
            return 0;
        }

        double mixMin = p.MixMin;
        double mixMax = p.MixMax;
        if (soundLevel <= (int)p.DbMin)
        {
            mixMin *= p.DbMixDrop;
            mixMax *= p.DbMixDrop;
        }

        const double distMin = 0.0;
        const double distMax = 1440.0;
        double d = (Math.Clamp(distance, distMin, distMax) - distMin) / (distMax - distMin);
        return ((mixMax - mixMin) * d) + mixMin;
    }

    /// <summary>The mixer calls this before each block: <c>CheckNewDspPresets</c>.</summary>
    internal void BeginBlock()
    {
        lock (_lock)
        {
            if (_library is null)
            {
                return;
            }

            if (_playerCvar != _playerApplied && !Player.IsCrossfading)
            {
                Player.SetPreset(_library, _playerCvar);
                _playerApplied = _playerCvar;
            }

            if (_roomCvar != _roomApplied && !Room.IsCrossfading)
            {
                if (Room.SetPreset(_library, _roomCvar) && _library.Find(_roomCvar) is { } t)
                {
                    // DSP_SetPreset(idsp_room): new sounds take the preset's mix range.
                    _mix = new DspMixParams(t.MixMin, t.MixMax, t.DbMin, t.DbMixDrop);
                }

                _roomApplied = _roomCvar;
            }
        }
    }

    /// <summary>Wet and dry volume factors of a channel (<c>MIX_ScaleChannelVolume</c>).</summary>
    public (float Dry, float Wet) Split(double dspMix)
    {
        if (!RoomActive)
        {
            return (1f, 0f);
        }

        double wet = Math.Min(dspMix * Volume, 1.0);
        double mix = Volume < 1.0 ? dspMix * Volume : dspMix;
        return ((float)(1.0 - mix), (float)wet);
    }

    /// <summary>
    /// Processes the wet bus, adds it to the dry mix in <paramref name="dry"/> (interleaved stereo), then applies the
    /// player effect to the sum.
    /// </summary>
    internal void Finish(float[] dry, int offset, int frames, float[]? wet, bool wetUsed)
    {
        if (frames <= 0)
        {
            return;
        }

        if (_wetLeft.Length < frames)
        {
            _wetLeft = new float[frames];
            _wetRight = new float[frames];
        }

        var wl = _wetLeft.AsSpan(0, frames);
        var wr = _wetRight.AsSpan(0, frames);
        bool room = RoomActive;
        if (room)
        {
            for (int i = 0; i < frames; i++)
            {
                wl[i] = wetUsed && wet is not null ? wet[i * 2] : 0f;
                wr[i] = wetUsed && wet is not null ? wet[(i * 2) + 1] : 0f;
            }

            Room.Process(wl, wr);
            for (int i = 0; i < frames; i++)
            {
                dry[offset + (i * 2)] += wl[i];
                dry[offset + (i * 2) + 1] += wr[i];
            }
        }

        if (PlayerActive)
        {
            for (int i = 0; i < frames; i++)
            {
                wl[i] = dry[offset + (i * 2)];
                wr[i] = dry[offset + (i * 2) + 1];
            }

            Player.Process(wl, wr);
            for (int i = 0; i < frames; i++)
            {
                dry[offset + (i * 2)] = wl[i];
                dry[offset + (i * 2) + 1] = wr[i];
            }
        }
    }
}
