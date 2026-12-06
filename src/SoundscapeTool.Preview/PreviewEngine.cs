using System.Collections.Concurrent;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Dsp;
using SoundscapeTool.Audio.Mixing;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Preview;

/// <summary>Which rule produced a sound: the chain of <c>playsoundscape</c> rules from the played soundscape down to the rule itself.</summary>
public sealed record SoundOrigin(IReadOnlyList<KvNode> Chain, string Soundscape, string RuleKey)
{
    public KvNode Rule => Chain[^1];

    public bool Involves(KvNode node) => Chain.Any(n => ReferenceEquals(n, node));
}

public enum PreviewEventKind
{
    SoundscapeStarted,
    LoopStarted,
    LoopReused,
    LoopRestarted,
    LoopRemoved,
    RandomPlayed,
    NotPlayed,
    PositionUnavailable,
    PitchZero,
    EmitRejected,
    MissingFile,
    UnknownSoundscape,
    RecursionLimit,
    NotSimulated,
    DspChanged,
    Stopped,
}

public sealed record PreviewEvent(double Time, PreviewEventKind Kind, string Message, SoundOrigin? Origin = null, string? Wave = null);

/// <summary>A sound the mixer is playing right now.</summary>
public sealed record ActiveSound(
    int VoiceId,
    SoundOrigin Origin,
    string Wave,
    bool FromLoopRule,
    double EngineVolume,
    double TargetVolume,
    int Pitch,
    int SoundLevel,
    int PositionIndex,
    bool Ambient,
    double PositionSeconds,
    double Duration,
    bool FileLoops,
    float Peak,
    bool Audible,
    double Distance = 0,
    double DistanceGain = 1,
    double Wet = 0);

/// <summary>A <c>playrandom</c> rule waiting for its next shot.</summary>
public sealed record ScheduledRandom(SoundOrigin Origin, double NextPlayTime, Interval Time, int WaveCount, bool Ambient, bool RandomPosition, int PositionIndex);

public sealed record PreviewSnapshot(double Time, string? Soundscape, string Listener, IReadOnlyList<ActiveSound> Sounds, IReadOnlyList<ScheduledRandom> Upcoming, DspState Dsp);

/// <summary>
/// Preview-only adjustments (not part of the engine's behaviour): mute, solo, per-layer gain, forced
/// <c>rndwave</c> variant and a global pitch scale. Keys are rule nodes; a nested rule affects everything under it.
/// </summary>
public sealed record PreviewControls(
    IReadOnlySet<KvNode> Muted,
    IReadOnlySet<KvNode> Soloed,
    IReadOnlyDictionary<KvNode, double> LayerGain,
    IReadOnlyDictionary<KvNode, int> ForcedVariant,
    double PitchScale)
{
    public static PreviewControls Empty { get; } = new(
        new HashSet<KvNode>(ReferenceEqualityComparer.Instance),
        new HashSet<KvNode>(ReferenceEqualityComparer.Instance),
        new Dictionary<KvNode, double>(ReferenceEqualityComparer.Instance),
        new Dictionary<KvNode, int>(ReferenceEqualityComparer.Instance),
        1.0);

    public double Factor(SoundOrigin origin)
    {
        double factor = 1;
        bool soloHit = Soloed.Count == 0;
        foreach (var node in origin.Chain)
        {
            if (Muted.Contains(node))
            {
                return 0;
            }

            if (Soloed.Contains(node))
            {
                soloHit = true;
            }

            if (LayerGain.TryGetValue(node, out double g))
            {
                factor *= g;
            }
        }

        return soloHit ? factor : 0;
    }
}

/// <summary>
/// Simulation of <c>C_SoundscapeSystem</c> (<c>game/client/c_soundscape.cpp</c>) driven by the mixer clock:
/// the same rule processing, defaults, random draws, scheduling, loop slot reuse and crossfades, with
/// <see cref="EngineSpatializer"/> standing in for the engine mixer. Runs on the audio thread; public methods
/// only queue commands.
/// </summary>
public sealed class PreviewEngine : IDisposable
{
    /// <summary><c>MAX_SOUNDSCAPE_RECURSION</c>.</summary>
    public const int MaxRecursion = 8;

    private const int EventCapacity = 400;

    private readonly Mixer _mixer;
    private readonly ClipCache _clips;
    private readonly Random _random;
    private readonly object _lock = new();
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly List<LoopSlot> _loops = new();
    private readonly List<RandomEntry> _randoms = new();
    private readonly List<OneShot> _oneShots = new();
    private readonly Queue<PreviewEvent> _events = new();
    private readonly object _controlLock = new();
    private PreviewControls _controls = PreviewControls.Empty;
    private PreviewProgram? _program;
    private ListenerSetup _listener = ListenerSetup.ConsoleCommand();
    private double _time;
    private int _loopId;
    private double _nextRandomTime;

    public PreviewEngine(Mixer mixer, ClipCache clips, int? seed = null)
    {
        _mixer = mixer;
        _clips = clips;
        _random = seed is null ? new Random() : new Random(seed.Value);
        _mixer.Tick += OnTick;
    }

    /// <summary>Raised on the audio thread. Handlers must be quick and must not call back into the engine synchronously.</summary>
    public event Action<PreviewEvent>? EventRaised;

    /// <summary><c>soundscape_fadetime</c> (default 3 seconds).</summary>
    public double FadeTime { get; set; } = 3.0;

    public PreviewControls Controls => Volatile.Read(ref _controls);

    /// <summary>Simulated game time in seconds.</summary>
    public double Time
    {
        get
        {
            lock (_lock)
            {
                return _time;
            }
        }
    }

    /// <summary>
    /// Starts a soundscape like an <c>env_soundscape</c> becoming active: current loops fade out over
    /// <see cref="FadeTime"/> (or are reused when identical), random sounds are replaced.
    /// </summary>
    public void Start(PreviewProgram program, ListenerSetup listener) =>
        _commands.Enqueue(() => StartNewSoundscape(program, listener));

    public void Start(Soundscape soundscape, SoundscapeLibrary? library, ListenerSetup listener) =>
        Start(PreviewProgram.Build(soundscape, library), listener);

    /// <summary>
    /// Starts the program from scratch for a changed listener (distance, positions): every sound of the previous run stops
    /// at once, and loops begin at their full volume. Unlike <see cref="Start(PreviewProgram, ListenerSetup)"/> nothing of
    /// the old run keeps playing next to the new one.
    /// </summary>
    public void Restart(PreviewProgram program, ListenerSetup listener) => _commands.Enqueue(() =>
    {
        StopNow();
        StartNewSoundscape(program, listener);
        foreach (var slot in _loops)
        {
            slot.VolumeCurrent = slot.VolumeTarget;
            UpdateLoopingSound(slot);
        }
    });

    /// <summary>
    /// Moves the sound positions of a running preview (a new distance or direction) without touching the schedule:
    /// waiting random sounds keep their timers and loops keep playing; sounds already playing are re-mixed at once.
    /// Returns false, and does nothing, when the new listener has a different set of positions (or spatialisation):
    /// that changes which sounds exist, so the caller must <see cref="Restart"/> instead.
    /// </summary>
    public bool UpdateListener(ListenerSetup listener)
    {
        if (!_listener.SameLayoutAs(listener))
        {
            return false;
        }

        _commands.Enqueue(() =>
        {
            _listener = listener;
            foreach (var slot in _loops.Where(l => l.PositionIndex >= 0))
            {
                slot.Position = listener.Slots[slot.PositionIndex];
            }

            foreach (var entry in _randoms.Where(r => r.PositionIndex >= 0))
            {
                entry.Position = listener.Slots[entry.PositionIndex];
            }

            foreach (var shot in _oneShots.Where(s => s.PositionIndex >= 0))
            {
                shot.Position = listener.Slots[shot.PositionIndex];
                (shot.BaseLeft, shot.BaseRight) = Gains(shot.Volume, shot.SoundLevel, shot.IsAmbient, shot.Position, shot.Wave, shot.Voice.Clip);
                shot.BaseDspMix = WetShare(shot.MixParams, shot.SoundLevel, shot.IsAmbient, shot.Position, shot.Wave);
            }

            ApplyGains();
        });
        return true;
    }

    /// <summary>Loads every wave the program can play into the cache. Call on a background thread before <see cref="Start(PreviewProgram, ListenerSetup)"/>.</summary>
    public IReadOnlyList<ClipResult> Preload(PreviewProgram program, CancellationToken ct = default)
    {
        var results = new List<ClipResult>();
        foreach (var wave in program.AllWaves())
        {
            ct.ThrowIfCancellationRequested();
            results.Add(_clips.Load(wave));
        }

        return results;
    }

    /// <summary>Stops every sound of this preview immediately (not an engine transition) and resets the clock.</summary>
    public void Stop() => _commands.Enqueue(() =>
    {
        StopNow();
        _time = 0;
    });

    /// <summary>Makes a <c>playrandom</c> rule fire on the next block.</summary>
    public void TriggerRandom(KvNode rule) => _commands.Enqueue(() =>
    {
        foreach (var r in _randoms.Where(r => r.Origin.Involves(rule)))
        {
            r.NextPlayTime = _time;
            _nextRandomTime = _time;
        }
    });

    public void SetMuted(KvNode rule, bool muted) => UpdateControls(c =>
    {
        var set = new HashSet<KvNode>(c.Muted, ReferenceEqualityComparer.Instance);
        _ = muted ? set.Add(rule) : set.Remove(rule);
        return c with { Muted = set };
    });

    public void SetSolo(KvNode rule, bool solo) => UpdateControls(c =>
    {
        var set = new HashSet<KvNode>(c.Soloed, ReferenceEqualityComparer.Instance);
        _ = solo ? set.Add(rule) : set.Remove(rule);
        return c with { Soloed = set };
    });

    public void SetLayerGain(KvNode rule, double gain) => UpdateControls(c =>
    {
        var map = new Dictionary<KvNode, double>(c.LayerGain, ReferenceEqualityComparer.Instance);
        if (Math.Abs(gain - 1) < 1e-9)
        {
            map.Remove(rule);
        }
        else
        {
            map[rule] = Math.Max(0, gain);
        }

        return c with { LayerGain = map };
    });

    /// <summary>Forces a <c>playrandom</c> rule to always pick the wave at <paramref name="index"/> (null = random, as the engine does).</summary>
    public void SetForcedVariant(KvNode rule, int? index) => UpdateControls(c =>
    {
        var map = new Dictionary<KvNode, int>(c.ForcedVariant, ReferenceEqualityComparer.Instance);
        if (index is null)
        {
            map.Remove(rule);
        }
        else
        {
            map[rule] = index.Value;
        }

        return c with { ForcedVariant = map };
    });

    public void SetPitchScale(double scale) => UpdateControls(c => c with { PitchScale = Math.Clamp(scale, 0.25, 4) });

    public void ResetControls() => UpdateControls(_ => PreviewControls.Empty);

    public IReadOnlyList<PreviewEvent> RecentEvents()
    {
        lock (_lock)
        {
            return _events.ToArray();
        }
    }

    public PreviewSnapshot Snapshot()
    {
        lock (_lock)
        {
            var controls = Controls;
            var sounds = new List<ActiveSound>();
            foreach (var slot in _loops)
            {
                if (slot.Voice is { Finished: false } v)
                {
                    sounds.Add(new ActiveSound(v.Id, slot.Origin, slot.Wave, true, slot.AppliedVolume, slot.VolumeTarget, slot.Pitch,
                        slot.IsAmbient ? 0 : slot.SoundLevel, slot.PositionIndex, slot.IsAmbient, v.PositionSeconds, v.Clip.Duration,
                        v.Loops, v.Peak, controls.Factor(slot.Origin) > 0, Distance(slot.IsAmbient, slot.Position), DistanceGain(slot.SoundLevel, slot.IsAmbient, slot.Position), v.DspMix));
                }
            }

            foreach (var shot in _oneShots)
            {
                if (!shot.Voice.Finished)
                {
                    var v = shot.Voice;
                    sounds.Add(new ActiveSound(v.Id, shot.Origin, shot.Wave, false, shot.Volume, shot.Volume, shot.Pitch,
                        shot.IsAmbient ? 0 : shot.SoundLevel, shot.PositionIndex, shot.IsAmbient, v.PositionSeconds, v.Clip.Duration,
                        v.Loops, v.Peak, controls.Factor(shot.Origin) > 0, Distance(shot.IsAmbient, shot.Position), DistanceGain(shot.SoundLevel, shot.IsAmbient, shot.Position), v.DspMix));
                }
            }

            var upcoming = _randoms
                .Select(r => new ScheduledRandom(r.Origin, r.NextPlayTime, r.Time, r.Waves.Count, r.IsAmbient, r.IsRandomPosition, r.PositionIndex))
                .OrderBy(r => r.NextPlayTime)
                .ToList();
            return new PreviewSnapshot(_time, _program?.RootName, _listener.Name, sounds, upcoming, _dsp);
        }
    }

    public void Dispose()
    {
        _mixer.Tick -= OnTick;
        lock (_lock)
        {
            StopNow();
        }
    }

    private void UpdateControls(Func<PreviewControls, PreviewControls> change)
    {
        lock (_controlLock)
        {
            Volatile.Write(ref _controls, change(_controls));
        }
    }

    private void OnTick(double frameTime)
    {
        lock (_lock)
        {
            while (_commands.TryDequeue(out var command))
            {
                command();
            }

            // C_SoundscapeSystem::Update
            UpdateLoopingSounds(frameTime);
            UpdateRandomSounds(_time);
            ApplyGains();
            _oneShots.RemoveAll(s => s.Voice.Finished);
            _time += frameTime;
        }
    }

    private void Raise(PreviewEventKind kind, string message, SoundOrigin? origin = null, string? wave = null)
    {
        var e = new PreviewEvent(_time, kind, message, origin, wave);
        if (_events.Count >= EventCapacity)
        {
            _events.Dequeue();
        }

        _events.Enqueue(e);
        EventRaised?.Invoke(e);
    }

    private void StopNow()
    {
        // A fresh preview starts from the console variables' defaults; switching soundscapes while playing keeps them.
        _dsp = DspState.Default;
        PushDsp();

        foreach (var slot in _loops)
        {
            StopVoice(slot);
        }

        foreach (var shot in _oneShots)
        {
            _mixer.Stop(shot.Voice);
        }

        bool any = _loops.Count + _oneShots.Count + _randoms.Count > 0 || _program is not null;
        _loops.Clear();
        _oneShots.Clear();
        _randoms.Clear();
        _program = null;
        if (any)
        {
            Raise(PreviewEventKind.Stopped, "Preview stopped.");
        }
    }

    // ---- StartNewSoundscape / StartSubSoundscape ------------------------------------------------------------

    private void StartNewSoundscape(PreviewProgram program, ListenerSetup listener)
    {
        foreach (var slot in _loops)
        {
            slot.VolumeTarget = 0;
        }

        _loopId++;
        _randoms.Clear();
        _nextRandomTime = _time;
        _program = program;
        _listener = listener;
        Raise(PreviewEventKind.SoundscapeStarted, $"Soundscape \"{program.RootName}\" started ({listener.Name}).");

        var parameters = new SubParams(MasterVolume: 1.0, StartingPosition: 0, RecurseLevel: 0, PositionOverride: -1, AmbientPositionOverride: -1, AllowDsp: true);
        _wroteDspVolume = false;
        _wroteSoundMixer = false;
        StartSubSoundscape(program.Root, parameters, Array.Empty<KvNode>());

        // StartNewSoundscape: whatever the soundscape did not write goes back to the console variable's default.
        if (!_wroteDspVolume)
        {
            ChangeDsp(_dsp with { Volume = DspState.DefaultVolume }, "dsp_volume", program.Root);
        }

        if (!_wroteSoundMixer)
        {
            ChangeDsp(_dsp with { SoundMixer = DspState.DefaultSoundMixer }, "snd_soundmixer", program.Root);
        }
    }

    /// <summary>The game's <c>ProcessDSP</c>, <c>ProcessDSPPlayer</c>, <c>ProcessSoundMixer</c> and <c>ProcessDSPVolume</c>; only the top-level soundscape reaches them.</summary>
    private void ProcessDspKey(ScriptNode key, ScriptNode soundscape, IReadOnlyList<KvNode> chain)
    {
        var origin = Origin(chain, key, soundscape);
        if (key.KeyIs(Keys.Dsp))
        {
            ChangeDsp(_dsp with { Room = EngineNumbers.Atoi(key.String) }, "dsp_room", soundscape, origin);
        }
        else if (key.KeyIs(Keys.DspPlayer))
        {
            ChangeDsp(_dsp with { Player = EngineNumbers.Atoi(key.String) }, "dsp_player", soundscape, origin);
        }
        else if (key.KeyIs(Keys.DspVolume))
        {
            // The game writes it even when the text is not a number (GetFloat gives 0).
            _wroteDspVolume = true;
            ChangeDsp(_dsp with { Volume = EngineNumbers.Atof(key.String) }, "dsp_volume", soundscape, origin);
        }
        else
        {
            _wroteSoundMixer = true;
            ChangeDsp(_dsp with { SoundMixer = key.String ?? string.Empty }, "snd_soundmixer", soundscape, origin);
        }
    }

    private void ChangeDsp(DspState next, string variable, ScriptNode soundscape, SoundOrigin? origin = null)
    {
        if (next == _dsp)
        {
            return;
        }

        string change = variable switch
        {
            "dsp_room" => $"dsp_room {_dsp.Room} → {next.Room}",
            "dsp_player" => $"dsp_player {_dsp.Player} → {next.Player}",
            "dsp_volume" => FormattableString.Invariant($"dsp_volume {_dsp.Volume:0.###} → {next.Volume:0.###}"),
            _ => $"snd_soundmixer \"{_dsp.SoundMixer}\" → \"{next.SoundMixer}\"",
        };
        _dsp = next;
        PushDsp();
        Raise(PreviewEventKind.DspChanged, origin is null ? $"{change} (reverted: \"{soundscape.Key}\" does not set it)" : change, origin);
    }

    private void StartSubSoundscape(ScriptNode soundscape, SubParams p, IReadOnlyList<KvNode> chain)
    {
        foreach (var key in soundscape.Children)
        {
            if (key.KeyIs(Keys.Dsp) || key.KeyIs(Keys.DspPlayer) || key.KeyIs(Keys.SoundMixer) || key.KeyIs(Keys.DspVolume))
            {
                if (p.AllowDsp)
                {
                    ProcessDspKey(key, soundscape, chain);
                }
            }
            else if (key.KeyIs(Keys.PlayLooping))
            {
                ProcessPlayLooping(key, p, Origin(chain, key, soundscape));
            }
            else if (key.KeyIs(Keys.PlayRandom))
            {
                ProcessPlayRandom(key, p, Origin(chain, key, soundscape));
            }
            else if (key.KeyIs(Keys.PlaySoundscape))
            {
                ProcessPlaySoundscape(key, p, chain.Append(key.Source).ToArray(), soundscape);
            }
        }
    }

    private static SoundOrigin Origin(IReadOnlyList<KvNode> chain, ScriptNode rule, ScriptNode soundscape) =>
        new(chain.Append(rule.Source).ToArray(), soundscape.Key, rule.Key);

    private DspState _dsp = DspState.Default;

    /// <summary>Writes the console variables the soundscape set to the mixer's DSP stage.</summary>
    private void PushDsp()
    {
        if (_mixer.Dsp is { } bus)
        {
            bus.SetCvars(_dsp.Room, _dsp.Player);
            bus.Volume = _dsp.Volume;
        }
    }
    private bool _wroteDspVolume;
    private bool _wroteSoundMixer;

    private double RandomInterval(Interval interval) => interval.Sample(_random);

    // ---- ProcessPlayLooping ---------------------------------------------------------------------------------

    private void ProcessPlayLooping(ScriptNode ambient, SubParams p, SoundOrigin origin)
    {
        double volume = 0;
        int soundLevel = SoundLevels.FromAttenuation(SoundLevels.AttnNorm);
        string? wave = null;
        int pitch = 100;
        int positionIndex = -1;

        foreach (var key in ambient.Children)
        {
            if (key.KeyIs(Keys.Volume))
            {
                volume = p.MasterVolume * RandomInterval(Interval.Read(key.String));
            }
            else if (key.KeyIs(Keys.Pitch))
            {
                pitch = (int)RandomInterval(Interval.Read(key.String));
            }
            else if (key.KeyIs(Keys.Wave))
            {
                wave = key.String;
            }
            else if (key.KeyIs(Keys.Position))
            {
                positionIndex = p.StartingPosition + EngineNumbers.KeyValuesInt(key.String);
            }
            else if (key.KeyIs(Keys.Attenuation))
            {
                soundLevel = SoundLevels.FromAttenuation(RandomInterval(Interval.Read(key.String)));
            }
            else if (key.KeyIs(Keys.SoundLevel))
            {
                soundLevel = SoundLevels.IsNamed(key.String)
                    ? SoundLevels.FromName(key.String, out _)
                    : (int)RandomInterval(Interval.Read(key.String));
            }
        }

        if (positionIndex < 0)
        {
            positionIndex = p.AmbientPositionOverride;
        }
        else if (p.PositionOverride >= 0)
        {
            positionIndex = p.PositionOverride;
        }

        if (volume == 0 || wave is null)
        {
            Raise(PreviewEventKind.NotPlayed, wave is null ? "playlooping has no wave: not played." : "playlooping has volume 0 (or none): not played.", origin, wave);
            return;
        }

        if (positionIndex < 0)
        {
            AddLoopingSound(wave, true, volume, SoundLevels.Norm, pitch, default, -1, origin);
            return;
        }

        if (!PositionAvailable(positionIndex))
        {
            Raise(PreviewEventKind.PositionUnavailable, $"Position {positionIndex} is not defined for this listener: loop suppressed.", origin, wave);
            return;
        }

        AddLoopingSound(wave, false, volume, soundLevel, pitch, _listener.Slots[positionIndex], positionIndex, origin);
    }

    private bool PositionAvailable(int index) => index <= 31 && _listener.IsAvailable(index);

    // ---- ProcessPlayRandom ----------------------------------------------------------------------------------

    private void ProcessPlayRandom(ScriptNode playRandom, SubParams p, SoundOrigin origin)
    {
        // randomsound_t::Init() zeroes everything: volume, pitch, soundlevel and time all default to 0.
        var entry = new RandomEntry(origin) { MasterVolume = p.MasterVolume };
        int positionIndex = -1;
        bool randomPosition = false;

        foreach (var key in playRandom.Children)
        {
            if (key.KeyIs(Keys.Volume))
            {
                entry.Volume = Interval.Read(key.String);
            }
            else if (key.KeyIs(Keys.Pitch))
            {
                entry.Pitch = Interval.Read(key.String);
            }
            else if (key.KeyIs(Keys.Attenuation))
            {
                var atten = Interval.Read(key.String);
                int start = SoundLevels.FromAttenuation(atten.Start);
                entry.SoundLevel = new Interval(start, SoundLevels.FromAttenuation(atten.Start + atten.Range) - start);
            }
            else if (key.KeyIs(Keys.SoundLevel))
            {
                entry.SoundLevel = SoundLevels.IsNamed(key.String)
                    ? Interval.Fixed(SoundLevels.FromName(key.String, out _))
                    : Interval.Read(key.String);
            }
            else if (key.KeyIs(Keys.Time))
            {
                entry.Time = Interval.Read(key.String);
            }
            else if (key.KeyIs(Keys.RndWave))
            {
                // Every child counts, whatever its key.
                entry.Waves = key.Children;
            }
            else if (key.KeyIs(Keys.Position))
            {
                if (string.Equals(key.String, "random", StringComparison.OrdinalIgnoreCase))
                {
                    randomPosition = true;
                }
                else
                {
                    positionIndex = p.StartingPosition + EngineNumbers.KeyValuesInt(key.String);
                }
            }
        }

        if (positionIndex < 0)
        {
            positionIndex = p.AmbientPositionOverride;
        }
        else if (p.PositionOverride >= 0)
        {
            positionIndex = p.PositionOverride;
            randomPosition = false;
        }

        if (entry.Waves.Count == 0)
        {
            Raise(PreviewEventKind.NotPlayed, "playrandom has no rndwave entries: not played.", origin);
            return;
        }

        if (positionIndex < 0 && !randomPosition)
        {
            entry.IsAmbient = true;
        }
        else if (randomPosition)
        {
            entry.IsRandomPosition = true;
        }
        else
        {
            if (!PositionAvailable(positionIndex))
            {
                Raise(PreviewEventKind.PositionUnavailable, $"Position {positionIndex} is not defined for this listener: random sounds suppressed.", origin);
                return;
            }

            entry.Position = _listener.Slots[positionIndex];
            entry.PositionIndex = positionIndex;
        }

        // AddRandomSound
        entry.NextPlayTime = _time + (0.5 * RandomInterval(entry.Time));
        _randoms.Add(entry);
    }

    // ---- ProcessPlaySoundscape ------------------------------------------------------------------------------

    private void ProcessPlaySoundscape(ScriptNode play, SubParams pin, IReadOnlyList<KvNode> chain, ScriptNode owner)
    {
        var sub = pin with { AllowDsp = false, RecurseLevel = pin.RecurseLevel + 1 };
        var origin = new SoundOrigin(chain, owner.Key, play.Key);
        if (sub.RecurseLevel > MaxRecursion)
        {
            Raise(PreviewEventKind.RecursionLimit, "Soundscape recursion overrun (more than 8 nested levels).", origin);
            return;
        }

        string? name = null;
        foreach (var key in play.Children)
        {
            if (key.KeyIs(Keys.Volume))
            {
                sub = sub with { MasterVolume = pin.MasterVolume * RandomInterval(Interval.Read(key.String)) };
            }
            else if (key.KeyIs(Keys.Position))
            {
                sub = sub with { StartingPosition = pin.StartingPosition + EngineNumbers.KeyValuesInt(key.String) };
            }
            else if (key.KeyIs(Keys.PositionOverride))
            {
                if (pin.PositionOverride < 0)
                {
                    int value = pin.StartingPosition + EngineNumbers.KeyValuesInt(key.String);
                    sub = sub with { PositionOverride = value, AmbientPositionOverride = value };
                }
            }
            else if (key.KeyIs(Keys.AmbientPositionOverride))
            {
                if (pin.AmbientPositionOverride < 0)
                {
                    sub = sub with { AmbientPositionOverride = pin.StartingPosition + EngineNumbers.KeyValuesInt(key.String) };
                }
            }
            else if (key.KeyIs(Keys.Name))
            {
                name = key.String;
            }
        }

        if (name is null)
        {
            Raise(PreviewEventKind.NotPlayed, "playsoundscape has no name: nothing played.", origin);
            return;
        }

        var target = _program?.Find(name);
        if (target is null)
        {
            Raise(PreviewEventKind.UnknownSoundscape, $"Trying to play unknown soundscape \"{name}\".", origin);
            return;
        }

        StartSubSoundscape(target, sub, chain);
    }

    // ---- Looping sounds -------------------------------------------------------------------------------------

    private void AddLoopingSound(string wave, bool isAmbient, double volume, int soundLevel, int pitch, PositionSlot position, int positionIndex, SoundOrigin origin)
    {
        LoopSlot? slot = null;
        bool forceUpdate = false;
        for (int i = _loops.Count - 1; i >= 0; i--)
        {
            var s = _loops[i];
            if (s.Id != _loopId && s.Pitch == pitch && string.Equals(s.Wave, wave, StringComparison.OrdinalIgnoreCase))
            {
                if (isAmbient && s.IsAmbient)
                {
                    slot = s;
                    break;
                }

                if (isAmbient == s.IsAmbient)
                {
                    slot = s;
                    if (!SamePlace(s.Position, position))
                    {
                        // Different place: the engine stops the old sound at once and restarts it.
                        StopVoice(s);
                        forceUpdate = true;
                    }

                    break;
                }
            }
        }

        bool reused = slot is not null;
        if (slot is null)
        {
            slot = new LoopSlot { VolumeCurrent = isAmbient ? 0.0 : 0.05 };
            slot.AppliedVolume = slot.VolumeCurrent;
            _loops.Add(slot);
        }

        slot.Wave = wave;
        slot.VolumeTarget = volume;
        slot.Pitch = pitch;
        slot.Id = _loopId;
        slot.IsAmbient = isAmbient;
        slot.Position = position;
        slot.PositionIndex = positionIndex;
        slot.SoundLevel = soundLevel;
        slot.Origin = origin;

        if (!reused)
        {
            // Ambient loops start at volume 0, positional ones at 0.05 ("non-ambients at 0 volume are culled").
            Raise(PreviewEventKind.LoopStarted, Describe(slot), origin, wave);
            if (Accepts(slot, slot.VolumeCurrent))
            {
                StartLoopVoice(slot, report: true);
            }
        }
        else
        {
            if (forceUpdate)
            {
                UpdateLoopingSound(slot);
            }

            Raise(PreviewEventKind.LoopReused, $"Reusing the playing loop (fading {slot.VolumeCurrent:0.##} → {volume:0.##}). {Describe(slot)}", origin, wave);
        }
    }

    private static bool SamePlace(PositionSlot a, PositionSlot b) =>
        Math.Abs(a.Distance - b.Distance) < 0.1 && Math.Abs(a.Azimuth - b.Azimuth) < 0.01;

    private static string Describe(LoopSlot s) => s.IsAmbient
        ? $"playlooping {s.Wave}: volume {s.VolumeTarget:0.###}, pitch {s.Pitch}, ambient (everywhere)."
        : $"playlooping {s.Wave}: volume {s.VolumeTarget:0.###}, pitch {s.Pitch}, soundlevel {s.SoundLevel} dB at position {s.PositionIndex}.";

    private void UpdateLoopingSounds(double frameTime)
    {
        double amount = FadeTime > 0 ? frameTime / FadeTime : frameTime;
        for (int i = _loops.Count - 1; i >= 0; i--)
        {
            var slot = _loops[i];
            if (slot.VolumeCurrent != slot.VolumeTarget)
            {
                slot.VolumeCurrent = Approach(slot.VolumeTarget, slot.VolumeCurrent, amount);
                if (slot.VolumeTarget == 0 && slot.VolumeCurrent == 0)
                {
                    StopVoice(slot);
                    _loops.RemoveAt(i);
                    Raise(PreviewEventKind.LoopRemoved, $"Loop {slot.Wave} faded out.", slot.Origin, slot.Wave);
                }
                else
                {
                    UpdateLoopingSound(slot);
                }
            }
        }
    }

    /// <summary>UpdateLoopingSound: send the new volume; the engine (re)starts the sound if it is not playing.</summary>
    private void UpdateLoopingSound(LoopSlot slot)
    {
        if (!Accepts(slot, slot.VolumeCurrent))
        {
            return;
        }

        slot.AppliedVolume = slot.VolumeCurrent;
        if (slot.Voice is null || slot.Voice.Finished)
        {
            // SND_CHANGE_VOL on a sound that is no longer playing starts it again.
            bool had = slot.Voice is not null;
            StartLoopVoice(slot, report: !had && !slot.Reported);
            if (had && slot.Voice is not null)
            {
                Raise(PreviewEventKind.LoopRestarted, $"{slot.Wave} has no loop point and had ended; the volume change restarted it (engine behaviour).", slot.Origin, slot.Wave);
            }
        }
    }

    /// <summary>
    /// <c>CEngineSoundClient::EmitSoundInternal</c> refuses positioned sounds whose volume is outside 0–1, pitch outside
    /// 0–255 or sound level outside 0–511. Ambient loops go through <c>EmitAmbientSound</c>, which has no such check.
    /// </summary>
    private bool Accepts(LoopSlot slot, double volume)
    {
        if (slot.IsAmbient || EmitRejection(volume, slot.SoundLevel, slot.Pitch) is not { } reason)
        {
            return true;
        }

        if (!slot.Reported)
        {
            slot.Reported = true;
            Raise(PreviewEventKind.EmitRejected, $"{slot.Wave}: {reason} The engine refuses this update; the loop keeps its last accepted volume.", slot.Origin, slot.Wave);
        }

        return false;
    }

    private static string? EmitRejection(double volume, int soundLevel, int pitch)
    {
        if (volume < 0 || volume > 1)
        {
            return $"volume {volume:0.###} is outside 0–1 (\"EmitSound: volume out of bounds\").";
        }

        if (soundLevel < 0 || soundLevel > EngineSpatializer.MaxSoundLevel)
        {
            return $"soundlevel {soundLevel} is outside 0–511 (\"EmitSound: soundlevel out of bounds\").";
        }

        if (pitch < 0 || pitch > 255)
        {
            return $"pitch {pitch} is outside 0–255 (\"EmitSound: pitch out of bounds\").";
        }

        return null;
    }

    private static double Approach(double target, double value, double speed)
    {
        double delta = target - value;
        if (delta > speed)
        {
            return value + speed;
        }

        if (delta < -speed)
        {
            return value - speed;
        }

        return target;
    }

    private void StartLoopVoice(LoopSlot slot, bool report)
    {
        if (slot.Pitch == 0)
        {
            if (report && !slot.Reported)
            {
                slot.Reported = true;
                Raise(PreviewEventKind.PitchZero, $"{slot.Wave}: pitch 0, the engine ignores the sound.", slot.Origin, slot.Wave);
            }

            return;
        }

        var clip = GetClip(slot.Wave, slot.Origin, report && !slot.Reported);
        if (clip is null)
        {
            slot.Reported = true;
            return;
        }

        if (slot.Pitch < 0)
        {
            return;
        }

        slot.MixParams = _mixer.Dsp?.CurrentMix ?? DspMixParams.Default;
        slot.Voice = _mixer.Play(clip, 0, 0, slot.Pitch * Controls.PitchScale, slot);
    }

    private void StopVoice(LoopSlot slot)
    {
        if (slot.Voice is not null)
        {
            _mixer.Stop(slot.Voice);
            slot.Voice = null;
        }
    }

    private AudioClip? GetClip(string wave, SoundOrigin origin, bool report)
    {
        if (!_clips.TryGet(wave, out var result))
        {
            result = _clips.Load(wave);
        }

        if (result.Clip is null && report)
        {
            Raise(PreviewEventKind.MissingFile, $"{result.SoundPath}: {result.Error}", origin, wave);
        }

        return result.Clip;
    }

    // ---- Random sounds --------------------------------------------------------------------------------------

    private void UpdateRandomSounds(double gameTime)
    {
        if (gameTime < _nextRandomTime)
        {
            return;
        }

        _nextRandomTime = gameTime + 3600;
        for (int i = _randoms.Count - 1; i >= 0; i--)
        {
            var r = _randoms[i];
            if (gameTime >= r.NextPlayTime)
            {
                PlayRandomSound(r);
                r.NextPlayTime = gameTime + RandomInterval(r.Time);
            }

            if (r.NextPlayTime < _nextRandomTime)
            {
                _nextRandomTime = r.NextPlayTime;
            }
        }
    }

    private void PlayRandomSound(RandomEntry r)
    {
        int waveId = _random.Next(r.Waves.Count);
        if (Controls.ForcedVariant.TryGetValue(r.Origin.Rule, out int forced) && forced >= 0 && forced < r.Waves.Count)
        {
            waveId = forced;
        }

        string wave = r.Waves[waveId].String;
        double volume = r.MasterVolume * RandomInterval(r.Volume);
        int soundLevel = 0;
        PositionSlot position = r.Position;
        int pitch;
        if (r.IsAmbient)
        {
            pitch = (int)RandomInterval(r.Pitch);
        }
        else
        {
            soundLevel = (int)RandomInterval(r.SoundLevel);
            pitch = (int)RandomInterval(r.Pitch);
            if (r.IsRandomPosition)
            {
                // GenerateRandomSoundPosition: a random angle on a circle of DEFAULT_SOUND_RADIUS around the listener.
                double angle = -180 + (_random.NextDouble() * 360);
                position = new PositionSlot(true, ListenerSetup.DefaultSoundRadius, 90 - angle);
            }
        }

        if (!r.IsAmbient && EmitRejection(volume, soundLevel, pitch) is { } reason)
        {
            Raise(PreviewEventKind.EmitRejected, $"{wave}: {reason} The engine drops this sound.", r.Origin, wave);
            return;
        }

        if (pitch == 0)
        {
            Raise(PreviewEventKind.PitchZero, $"{wave}: pitch 0 (no \"pitch\" key in playrandom?), the engine ignores the sound.", r.Origin, wave);
            return;
        }

        var clip = GetClip(wave, r.Origin, report: true);
        if (clip is null || pitch < 0)
        {
            return;
        }

        var shot = new OneShot(r.Origin, wave, volume, pitch, soundLevel, r.IsAmbient, position, r.IsRandomPosition ? -1 : r.PositionIndex);
        shot.MixParams = _mixer.Dsp?.CurrentMix ?? DspMixParams.Default;
        shot.Voice = _mixer.Play(clip, 0, 0, pitch * Controls.PitchScale, shot);
        (shot.BaseLeft, shot.BaseRight) = Gains(volume, soundLevel, r.IsAmbient, position, wave, clip);
        shot.BaseDspMix = WetShare(shot.MixParams, soundLevel, r.IsAmbient, position, wave);
        _oneShots.Add(shot);
        string where = r.IsAmbient ? "ambient" : r.IsRandomPosition ? $"random position ({position.Azimuth:0}°)" : $"position {r.PositionIndex}";
        Raise(PreviewEventKind.RandomPlayed, $"{wave}: volume {volume:0.###}, pitch {pitch}, {(r.IsAmbient ? string.Empty : $"soundlevel {soundLevel} dB, ")}{where}.", r.Origin, wave);
    }

    // ---- Gains ----------------------------------------------------------------------------------------------

    private (float Left, float Right) Gains(double volume, int soundLevel, bool ambient, PositionSlot position, string wave, AudioClip clip)
    {
        if (ambient || !_listener.Spatialize)
        {
            // EmitAmbientSound: SNDLVL_NONE from the local player.
            return EngineSpatializer.Compute(volume, 0, 0, 0, fromPlayer: true, omni: false);
        }

        return EngineSpatializer.Compute(volume, soundLevel, position.Distance, position.Azimuth, fromPlayer: false,
            omni: EngineSpatializer.IsOmni(wave, clip.Channels == 2));
    }

    /// <summary>Distance from the listener in game units; ambient sounds come from the player, 12 units away.</summary>
    private double Distance(bool ambient, PositionSlot position) => ambient || !_listener.Spatialize ? 12 : position.Distance;

    /// <summary>The distance attenuation alone (before the speaker panning), 0–1.</summary>
    private double DistanceGain(int soundLevel, bool ambient, PositionSlot position) =>
        ambient || !_listener.Spatialize ? 1 : EngineSpatializer.Gain(soundLevel, position.Distance);

    /// <summary><c>SND_GetDspMix</c> for a sound: ambient sounds come from the player (12 units away, level 0).</summary>
    private float WetShare(DspMixParams mix, int soundLevel, bool ambient, PositionSlot position, string wave)
    {
        if (_mixer.Dsp is null)
        {
            return 0;
        }

        bool fromPlayer = ambient || !_listener.Spatialize;
        double distance = fromPlayer ? 12 : position.Distance;
        int level = fromPlayer ? 0 : EngineSpatializer.EffectiveLevel(soundLevel);
        return (float)DspBus.GetDspMix(mix, distance, level, dopplerWave: wave[..(wave.Length - SoundChars.Skip(wave).Length)].Contains('>'));
    }

    private void ApplyGains()
    {
        var controls = Controls;
        foreach (var slot in _loops)
        {
            if (slot.Voice is not { Finished: false } v)
            {
                continue;
            }

            var (l, r) = Gains(slot.AppliedVolume, slot.SoundLevel, slot.IsAmbient, slot.Position, slot.Wave, v.Clip);
            float f = (float)controls.Factor(slot.Origin);
            v.TargetLeft = l * f;
            v.TargetRight = r * f;
            v.DspMix = WetShare(slot.MixParams, slot.SoundLevel, slot.IsAmbient, slot.Position, slot.Wave);
            v.Pitch = slot.Pitch * controls.PitchScale;
        }

        foreach (var shot in _oneShots)
        {
            float f = (float)controls.Factor(shot.Origin);
            shot.Voice.TargetLeft = shot.BaseLeft * f;
            shot.Voice.TargetRight = shot.BaseRight * f;
            shot.Voice.DspMix = shot.BaseDspMix;
            shot.Voice.Pitch = shot.Pitch * controls.PitchScale;
        }
    }

    private readonly record struct SubParams(double MasterVolume, int StartingPosition, int RecurseLevel, int PositionOverride, int AmbientPositionOverride, bool AllowDsp);

    private sealed class LoopSlot
    {
        public string Wave { get; set; } = string.Empty;

        public bool IsAmbient { get; set; }

        public int Pitch { get; set; }

        public int SoundLevel { get; set; }

        public PositionSlot Position { get; set; }

        /// <summary>The wet/dry range the room preset had when this sound started (<c>pchannel-&gt;dsp_mix_min/max</c>).</summary>
        public DspMixParams MixParams { get; set; } = DspMixParams.Default;

        public int PositionIndex { get; set; } = -1;

        public double VolumeCurrent { get; set; }

        public double VolumeTarget { get; set; }

        /// <summary>Last volume the engine accepted (what is heard).</summary>
        public double AppliedVolume { get; set; }

        /// <summary>A problem with this loop was already reported.</summary>
        public bool Reported { get; set; }

        public int Id { get; set; }

        public Voice? Voice { get; set; }

        public SoundOrigin Origin { get; set; } = null!;
    }

    private sealed class RandomEntry
    {
        public RandomEntry(SoundOrigin origin) => Origin = origin;

        public SoundOrigin Origin { get; }

        public Interval Time { get; set; }

        public Interval Volume { get; set; }

        public Interval Pitch { get; set; }

        public Interval SoundLevel { get; set; }

        public double MasterVolume { get; set; }

        public IReadOnlyList<ScriptNode> Waves { get; set; } = Array.Empty<ScriptNode>();

        public bool IsAmbient { get; set; }

        public bool IsRandomPosition { get; set; }

        public PositionSlot Position { get; set; }

        public int PositionIndex { get; set; } = -1;

        public double NextPlayTime { get; set; }
    }

    private sealed class OneShot
    {
        public OneShot(SoundOrigin origin, string wave, double volume, int pitch, int soundLevel, bool isAmbient, PositionSlot position, int positionIndex)
        {
            Origin = origin;
            Wave = wave;
            Volume = volume;
            Pitch = pitch;
            SoundLevel = soundLevel;
            IsAmbient = isAmbient;
            Position = position;
            PositionIndex = positionIndex;
        }

        public SoundOrigin Origin { get; }

        public DspMixParams MixParams { get; set; } = DspMixParams.Default;

        public float BaseDspMix { get; set; }

        public string Wave { get; }

        public double Volume { get; }

        public int Pitch { get; }

        public int SoundLevel { get; }

        public bool IsAmbient { get; }

        public PositionSlot Position { get; set; }

        public int PositionIndex { get; }

        public Voice Voice { get; set; } = null!;

        public float BaseLeft { get; set; }

        public float BaseRight { get; set; }
    }
}
