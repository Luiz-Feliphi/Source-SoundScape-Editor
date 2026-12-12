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

/// <summary>A preset in use by a <see cref="DspChannel"/>: its template, the live processors and, for timed presets, the samples left.</summary>
internal sealed class PresetInstance
{
    private readonly IDspProcessor[] _chain;
    private long _remaining;

    public PresetInstance(DspPreset preset, int rate, ICollection<string> notes)
    {
        Preset = preset;
        _chain = preset.Processors.Select(p => DspFactory.Create(p, rate, notes)).ToArray();
        _remaining = (long)(preset.Duration * rate);
    }

    public DspPreset Preset { get; }

    /// <summary><c>PSET_IsOneShot</c>: the preset has a duration.</summary>
    public bool IsOneShot => Preset.Duration > 0;

    /// <summary><c>PSET_HasExpired</c>.</summary>
    public bool HasExpired => IsOneShot && _remaining <= 0;

    /// <summary><c>PSET_UpdateDuration</c>.</summary>
    public void Advance(int samples)
    {
        if (IsOneShot && _remaining > 0)
        {
            _remaining -= samples;
        }
    }

    public IDspProcessor? Processor(int index) => index >= 0 && index < _chain.Length ? _chain[index] : null;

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
/// One <c>dsp_t</c> of the engine on a stereo device: a current preset, the previous one while crossfading, and the crossfade
/// ramp. With one processor channel the input is the mono average of left and right and the output goes to both
/// (<c>DSP_ProcessStereoToMono</c>); with two, left and right each run through their own copy of the preset
/// (<c>DSP_ProcessStereoToStereo</c>).
/// </summary>
public sealed class DspChannel
{
    private readonly int _rate;
    private readonly double _defaultFade;
    private readonly List<string> _notes;
    private readonly int _channels;
    private PresetInstance?[] _current;
    private PresetInstance?[] _previous;
    private double _rampPosition;
    private double _rampLength;
    private bool _exponential;
    private bool _crossfading;

    internal DspChannel(int rate, double defaultFadeSeconds, List<string> notes, int channels = 1)
    {
        _rate = rate;
        _defaultFade = defaultFadeSeconds;
        _notes = notes;
        _channels = Math.Clamp(channels, 1, 2);
        _current = new PresetInstance?[_channels];
        _previous = new PresetInstance?[_channels];
    }

    /// <summary>Preset id (<c>ipset</c>); 0 means off.</summary>
    public int Preset { get; private set; }

    public int PreviousPreset { get; private set; }

    public bool IsCrossfading => _crossfading;

    /// <summary>True when neither the current nor the previous preset is 0 (<c>!DSP_PresetIsOff</c>).</summary>
    public bool IsActive => Preset != 0 || PreviousPreset != 0;

    public DspPreset? CurrentTemplate => _current[0]?.Preset;

    /// <summary><c>DSP_HasExpired</c>: the current preset is timed and its duration has run out.</summary>
    public bool HasExpired => _current[0]?.HasExpired == true;

    /// <summary><c>DSP_OneShotPrevious</c>: the preset that was on before a timed one was set (0 if none).</summary>
    public int OneShotPrevious { get; private set; }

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

        var previousTemplate = _current[0]?.Preset;
        _previous = _current;
        PreviousPreset = Preset;
        _current = new PresetInstance?[_channels];
        if (id != 0)
        {
            for (int c = 0; c < _channels; c++)
            {
                _current[c] = new PresetInstance(template, _rate, _notes);
            }
        }

        Preset = id;

        // A timed preset remembers what to go back to, unless it replaced another timed preset.
        OneShotPrevious = template.Duration > 0 && !(previousTemplate?.Duration > 0) ? PreviousPreset : 0;

        // Fade time is the fade-out of the preset being left; without one the channel's default is used (negative = exponential).
        double fade = previousTemplate?.Fade ?? 0;
        _exponential = fade < 0;
        double seconds = Math.Abs(fade) > 0 ? Math.Abs(fade) : _defaultFade;
        _rampLength = Math.Max(1, seconds * _rate);
        _rampPosition = 0;
        _crossfading = true;
        return true;
    }

    /// <summary>
    /// <c>DSP_ChangePresetValue</c>: calls the modulation entry of processor <paramref name="processor"/> of the current preset on
    /// processor channel <paramref name="channel"/>. Does nothing when either does not exist or the processor has no modulation.
    /// </summary>
    public void Modulate(int channel, int processor, float value)
    {
        if (channel >= 0 && channel < _channels && _current[channel]?.Processor(processor) is IDspModulatable m)
        {
            m.Modulate(value);
        }
    }

    /// <summary>The processor of the current preset (for inspection).</summary>
    internal IDspProcessor? CurrentProcessor(int channel, int processor) =>
        channel >= 0 && channel < _channels ? _current[channel]?.Processor(processor) : null;

    /// <summary><c>DSP_Process</c> for a stereo buffer.</summary>
    public void Process(Span<float> left, Span<float> right)
    {
        if (_crossfading && _rampPosition >= _rampLength)
        {
            _crossfading = false;
        }

        if (!_crossfading)
        {
            Array.Clear(_previous);
            PreviousPreset = 0;
        }

        if (!IsActive)
        {
            return;
        }

        _current[0]?.Advance(left.Length);
        var cur0 = _current[0];
        var cur1 = _channels == 2 ? _current[1] : null;
        var prev0 = _previous[0];
        var prev1 = _channels == 2 ? _previous[1] : null;
        for (int i = 0; i < left.Length; i++)
        {
            float cl;
            float cr;
            float pl;
            float pr;
            if (_channels == 1)
            {
                float av = (left[i] + right[i]) * 0.5f;
                if (!_crossfading)
                {
                    if (cur0 is null)
                    {
                        return;
                    }

                    left[i] = right[i] = cur0.Process(av);
                    continue;
                }

                bool toOrFromOff = cur0 is null || prev0 is null;
                cl = cur0 is null ? left[i] : cur0.Process(av);
                cr = cur0 is null ? right[i] : cl;
                pl = prev0 is null ? left[i] : prev0.Process(av);
                pr = prev0 is null ? right[i] : pl;
                if (!toOrFromOff)
                {
                    cr = cl;
                    pr = pl;
                }
            }
            else
            {
                if (!_crossfading)
                {
                    if (cur0 is null)
                    {
                        return;
                    }

                    left[i] = cur0.Process(left[i]);
                    right[i] = cur1!.Process(right[i]);
                    continue;
                }

                cl = cur0 is null ? left[i] : cur0.Process(left[i]);
                cr = cur1 is null ? right[i] : cur1.Process(right[i]);
                pl = prev0 is null ? left[i] : prev0.Process(left[i]);
                pr = prev1 is null ? right[i] : prev1.Process(right[i]);
            }

            float r = (float)Math.Min(1.0, _rampPosition / _rampLength);
            _rampPosition++;
            float k = _exponential ? r * r : r;
            left[i] = pl + ((cl - pl) * k);
            right[i] = pr + ((cr - pr) * k);

            if (_rampPosition >= _rampLength)
            {
                _crossfading = false;
                Array.Clear(_previous);
                prev0 = prev1 = null;
                PreviousPreset = 0;
            }
        }
    }
}

/// <summary>Wet/dry/facing-away volume factors of one channel (<c>MIX_ScaleChannelVolume</c>).</summary>
public readonly record struct DspSplit(float Dry, float Wet, float Away);

/// <summary>
/// The engine's DSP stage for a stereo device (<c>MIX_PaintChannels</c>): sounds are split between the facing ("dry"), facing-away
/// and room buses; <c>dsp_facingaway</c> runs on the facing-away bus, the room preset (or the automatic one) and then
/// <c>dsp_spatial</c> on the room bus; the buses are summed, then <c>dsp_water</c> and <c>dsp_player</c> run over the sum.
/// </summary>
public sealed class DspBus
{
    /// <summary><c>DSP_AUTOMATIC</c>: <c>dsp_room 1</c> hands the room bus to the automatic room detector's preset.</summary>
    public const int AutomaticRoom = 1;

    private readonly object _lock = new();
    private readonly int _rate;
    private readonly List<string> _notes = new();
    private DspPresetFile? _library;
    private int _roomCvar;
    private int _roomApplied = -1;
    private int _playerCvar;
    private int _playerApplied = -1;
    private int _waterCvar = 14;
    private int _waterApplied = -1;
    private int _auditionApplied = -1;
    private int _facingAwayCvar;
    private int _facingAwayApplied = -1;
    private int _spatialCvar = 40;
    private int _spatialApplied = -1;
    private int _automaticCvar;
    private int _automaticApplied = -1;
    private DspMixParams _mix = DspMixParams.Default;
    private float[] _wetLeft = Array.Empty<float>();
    private float[] _wetRight = Array.Empty<float>();
    private float[] _awayLeft = Array.Empty<float>();
    private float[] _awayRight = Array.Empty<float>();

    public DspBus(int sampleRate)
    {
        _rate = sampleRate;

        // DSP_Alloc crossfade times (ms) and processor channels of a stereo device.
        Room = new DspChannel(sampleRate, 0.2, _notes);
        Automatic = new DspChannel(sampleRate, 0.2, _notes);
        Player = new DspChannel(sampleRate, 0.1, _notes);
        Water = new DspChannel(sampleRate, 0.1, _notes);
        _auditionWater = new DspChannel(sampleRate, 0.1, _notes);
        FacingAway = new DspChannel(sampleRate, 0.1, _notes, channels: 2);
        Spatial = new DspChannel(sampleRate, 0.3, _notes, channels: 2);
    }

    public DspChannel Room { get; }

    /// <summary><c>idsp_automatic</c>: used in place of the room channel while <c>dsp_room</c> is 1.</summary>
    public DspChannel Automatic { get; }

    public DspChannel Player { get; }

    /// <summary><c>idsp_water</c>: runs over the whole mix, before <c>dsp_player</c>, only while the listener is underwater.</summary>
    public DspChannel Water { get; }

    /// <summary><c>idsp_facingaway</c>: filters directional (<c>&lt;</c>) sounds that face away from the listener.</summary>
    public DspChannel FacingAway { get; }

    /// <summary><c>idsp_spatial</c>: left/right delays on the room bus, only with <see cref="EnhanceStereo"/>.</summary>
    public DspChannel Spatial { get; }

    /// <summary>The listener is underwater (<c>m_bIsUnderwater</c>), so <c>dsp_water</c> is applied.</summary>
    public bool Underwater { get; set; }

    // Its own delay lines: an auditioned file and the soundscape can be underwater separately.
    private readonly DspChannel _auditionWater;

    /// <summary>Files auditioned on their own (outside the game's mix) are heard through <c>dsp_water</c>.</summary>
    public bool AuditionUnderwater { get; set; }

    /// <summary><c>dsp_enhance_stereo</c> (default 0): run <c>dsp_spatial</c> on the room bus.</summary>
    public bool EnhanceStereo { get; set; }

    /// <summary><c>dsp_water</c> (default preset 14).</summary>
    public int WaterPreset
    {
        get => Read(() => _waterCvar);
        set => Write(() => _waterCvar = value);
    }

    /// <summary><c>dsp_facingaway</c> (default 0 = no directional filtering).</summary>
    public int FacingAwayPreset
    {
        get => Read(() => _facingAwayCvar);
        set => Write(() => _facingAwayCvar = value);
    }

    /// <summary><c>dsp_spatial</c> (default preset 40).</summary>
    public int SpatialPreset
    {
        get => Read(() => _spatialCvar);
        set => Write(() => _spatialCvar = value);
    }

    /// <summary><c>dsp_automatic</c>: the preset the automatic room detector chose (0 until it has one).</summary>
    public int AutomaticPreset
    {
        get => Read(() => _automaticCvar);
        set => Write(() => _automaticCvar = value);
    }

    /// <summary><c>dsp_volume</c> as the game holds it.</summary>
    public double Volume { get; set; } = 1.0;

    /// <summary><c>dsp_off</c>: all DSP processing disabled.</summary>
    public bool Off { get; set; }

    /// <summary>True when a preset file is loaded; without it no effect can be rendered.</summary>
    public bool HasLibrary => Read(() => _library is not null);

    /// <summary>The loaded preset file (the automatic room detector writes its constructed presets into it).</summary>
    public DspPresetFile? Library => Read(() => _library);

    public DspMixParams CurrentMix => Read(() => _mix);

    /// <summary>The <c>dsp_room</c> and <c>dsp_player</c> values in force (a timed preset that ran out puts the previous one back).</summary>
    public (int Room, int Player) Cvars => Read(() => (_roomCvar, _playerCvar));

    /// <summary>Processors the loaded presets use that this port does not implement (they pass the signal through).</summary>
    public IReadOnlyList<string> Notes => Read(() => (IReadOnlyList<string>)_notes.Distinct().ToList());

    public void SetLibrary(DspPresetFile? library)
    {
        lock (_lock)
        {
            _library = library;
            _roomApplied = _playerApplied = _waterApplied = _auditionApplied = _facingAwayApplied = _spatialApplied = _automaticApplied = -1;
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

    /// <summary>True while <c>dsp_room</c> is 1 (<c>DSP_CheckDspAutoEnabled</c>).</summary>
    public bool AutomaticEnabled => Read(() => _roomCvar == AutomaticRoom);

    /// <summary><c>Get_idsp_room</c>.</summary>
    private DspChannel RoomChannel => _roomCvar == AutomaticRoom ? Automatic : Room;

    /// <summary>The room bus is processed: DSP on, presets loaded and the room (or automatic) preset not off (<c>!DSP_RoomDSPIsOff</c>).</summary>
    public bool RoomActive => Read(() => !Off && _library is not null && RoomChannel.IsActive);

    public bool PlayerActive => Read(() => !Off && _library is not null && Player.IsActive);

    /// <summary><c>g_bdirectionalfx</c>: <c>dsp_facingaway</c> is set and DSP is on.</summary>
    public bool DirectionalActive => Read(() => !Off && _library is not null && _facingAwayCvar != 0);

    /// <summary>
    /// <c>SND_SetSpatialDelays</c> → <c>DSP_SetSpatialDelay</c>: sets the delay of output channel <paramref name="channel"/> (0 left,
    /// 1 right) of <c>dsp_spatial</c> from a distance to the nearest wall in game units (0…1200 maps to tap 0…full delay).
    /// </summary>
    public void SetSpatialDelay(int channel, double inches)
    {
        const double wallTraceLength = 100.0 * 12.0;
        double value = -((((inches / wallTraceLength) - 1.0) * 2.0) + 1.0);
        lock (_lock)
        {
            Spatial.Modulate(channel, 0, (float)value);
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

            // A timed preset that ran out puts back the one before it (only when nothing new was set and no crossfade runs).
            if (_playerCvar == _playerApplied && !Player.IsCrossfading && Player.HasExpired)
            {
                _playerCvar = Player.OneShotPrevious;
            }

            if (_roomCvar == _roomApplied && !Room.IsCrossfading && Room.HasExpired)
            {
                _roomCvar = Room.OneShotPrevious;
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

            Apply(Water, ref _waterApplied, _waterCvar);
            Apply(_auditionWater, ref _auditionApplied, _waterCvar);
            Apply(Player, ref _playerApplied, _playerCvar);
            Apply(FacingAway, ref _facingAwayApplied, _facingAwayCvar);
            Apply(Spatial, ref _spatialApplied, _spatialCvar);
            if (_automaticCvar != _automaticApplied && !Automatic.IsCrossfading)
            {
                if (Automatic.SetPreset(_library, _automaticCvar) && _library.Find(_automaticCvar) is { } t)
                {
                    _mix = new DspMixParams(t.MixMin, t.MixMax, t.DbMin, t.DbMixDrop);
                }

                _automaticApplied = _automaticCvar;
            }
        }
    }

    private void Apply(DspChannel channel, ref int applied, int cvar)
    {
        if (cvar != applied && !channel.IsCrossfading)
        {
            channel.SetPreset(_library!, cvar);
            applied = cvar;
        }
    }

    /// <summary>
    /// Volume factors of a channel for the facing ("dry"), room ("wet") and facing-away buses (<c>MIX_ScaleChannelVolume</c>).
    /// <paramref name="dspFace"/> is <c>ch-&gt;dspface</c>: 1 when the sound faces the listener (or is not directional), -1 facing away.
    /// </summary>
    public DspSplit Split(double dspMix, double dspFace = 1)
    {
        bool room = RoomActive;
        double volume = Volume;
        double mix = room ? dspMix : 0;
        float wet = room ? (float)Math.Min(mix * volume, 1.0) : 0f;
        if (volume < 1.0)
        {
            mix *= volume;
        }

        double scale = 1;
        if (DirectionalActive)
        {
            const double cone = 0.6;
            scale = Math.Clamp((dspFace + 1.0) / 2.0 / cone, 0, 1);
        }

        return new DspSplit((float)(scale * (1 - mix)), wet, (float)((1 - scale) * (1 - mix)));
    }

    /// <summary>
    /// Processes the facing-away and room buses, adds them to the facing mix in <paramref name="dry"/> (interleaved stereo), then
    /// applies <c>dsp_water</c> (underwater only) and <c>dsp_player</c> to the sum.
    /// </summary>
    internal void Finish(float[] dry, int offset, int frames, float[]? wet, bool wetUsed, float[]? away = null, bool awayUsed = false)
    {
        if (frames <= 0)
        {
            return;
        }

        if (_wetLeft.Length < frames)
        {
            _wetLeft = new float[frames];
            _wetRight = new float[frames];
            _awayLeft = new float[frames];
            _awayRight = new float[frames];
        }

        var wl = _wetLeft.AsSpan(0, frames);
        var wr = _wetRight.AsSpan(0, frames);
        if (DirectionalActive)
        {
            var al = _awayLeft.AsSpan(0, frames);
            var ar = _awayRight.AsSpan(0, frames);
            for (int i = 0; i < frames; i++)
            {
                al[i] = awayUsed && away is not null ? away[i * 2] : 0f;
                ar[i] = awayUsed && away is not null ? away[(i * 2) + 1] : 0f;
            }

            lock (_lock)
            {
                FacingAway.Process(al, ar);
            }

            AddInto(dry, offset, al, ar);
        }

        bool room = RoomActive;
        if (room)
        {
            for (int i = 0; i < frames; i++)
            {
                wl[i] = wetUsed && wet is not null ? wet[i * 2] : 0f;
                wr[i] = wetUsed && wet is not null ? wet[(i * 2) + 1] : 0f;
            }

            lock (_lock)
            {
                RoomChannel.Process(wl, wr);
                if (EnhanceStereo && Spatial.IsActive)
                {
                    Spatial.Process(wl, wr);
                }
            }

            AddInto(dry, offset, wl, wr);
        }

        // Serial, in this order: dsp_water (only underwater), then dsp_player.
        bool water = Read(() => Underwater && !Off && _library is not null && Water.IsActive);
        if (water)
        {
            ApplySerial(Water, dry, offset, wl, wr);
        }

        if (PlayerActive)
        {
            ApplySerial(Player, dry, offset, wl, wr);
        }
    }

    /// <summary>The auditioned files' own block: <c>dsp_water</c> alone, when <see cref="AuditionUnderwater"/> is on.</summary>
    internal void FinishAudition(float[] mix, int frames)
    {
        if (Read(() => AuditionUnderwater && !Off && _library is not null && _auditionWater.IsActive))
        {
            ApplySerial(_auditionWater, mix, 0, _wetLeft.AsSpan(0, frames), _wetRight.AsSpan(0, frames));
        }
    }

    private static void AddInto(float[] mix, int offset, Span<float> left, Span<float> right)
    {
        for (int i = 0; i < left.Length; i++)
        {
            mix[offset + (i * 2)] += left[i];
            mix[offset + (i * 2) + 1] += right[i];
        }
    }

    private void ApplySerial(DspChannel channel, float[] mix, int offset, Span<float> left, Span<float> right)
    {
        for (int i = 0; i < left.Length; i++)
        {
            left[i] = mix[offset + (i * 2)];
            right[i] = mix[offset + (i * 2) + 1];
        }

        lock (_lock)
        {
            channel.Process(left, right);
        }

        for (int i = 0; i < left.Length; i++)
        {
            mix[offset + (i * 2)] = left[i];
            mix[offset + (i * 2) + 1] = right[i];
        }
    }

    private T Read<T>(Func<T> get)
    {
        lock (_lock)
        {
            return get();
        }
    }

    private void Write(Action set)
    {
        lock (_lock)
        {
            set();
        }
    }
}
