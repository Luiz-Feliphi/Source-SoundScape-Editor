using System.Collections.Concurrent;
using System.Numerics;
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
    SoundMixerChanged,
    FadeTimeSet,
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
    double Wet = 0,
    Vector3? WorldPoint = null,
    string? MixGroup = null,
    double MixVolume = 1);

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
    private Random _random;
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

    /// <summary>The profile of the running soundscape (taken from <see cref="Profile"/> when it starts).</summary>
    private EngineProfile _profile = EngineProfile.EngineSource;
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

    /// <summary>
    /// Deterministic mode: each <see cref="Restart"/> starts the random sequence (intervals, rndwave picks, volumes, pitches, random
    /// positions) from this seed, so a run can be replayed exactly. It is this preview's generator, not the game's random stream.
    /// </summary>
    public int? Seed { get; set; }

    /// <summary><c>soundscape_fadetime</c> (default 3 seconds).</summary>
    public double FadeTime { get; set; } = 3.0;

    /// <summary>Which engine branch to imitate: the keys it reads and how its loops fade. Applies from the next start.</summary>
    public EngineProfile Profile { get; set; } = EngineProfile.EngineSource;

    /// <summary>
    /// Volume change per second of a loop crossfade. The 2013 code uses <c>frametime / soundscape_fadetime</c> (or
    /// frametime when it is 0 or less); Garry's Mod falls back to 3 seconds when the variable is 0 or less.
    /// </summary>
    private double ConvarFadeRate(EngineProfile profile) => FadeTime > 0 ? 1 / FadeTime : profile.CurvedFade ? 1 / 3.0 : 1;

    public PreviewControls Controls => Volatile.Read(ref _controls);

    /// <summary>
    /// Client class of the local player: ambient sounds come from it (<c>EmitAmbientSound</c> uses SOUND_FROM_LOCAL_PLAYER), and
    /// <c>soundmixers.txt</c> rules can match on it. Positioned soundscape sounds come from the world (<c>CWorld</c>).
    /// </summary>
    public string PlayerClassName { get; set; } = "CBasePlayer";

    /// <summary>The player's client class for a game folder (TF2 and HL2 from the 2018 source; Garry's Mod's name is the one its client.dll contains).</summary>
    public static string PlayerClassForGame(string? folder) => folder?.ToLowerInvariant() switch
    {
        "tf" => "CTFPlayer",
        "hl2" or "episodic" or "ep2" or "lostcoast" => "CHL2_Player",
        "hl2mp" => "CHL2MP_Player",
        "garrysmod" => "CGMOD_Player",
        "cstrike" => "CCSPlayer",
        "dod" => "CDODPlayer",
        _ => "CBasePlayer",
    };

    /// <summary>The game's <c>scripts/soundmixers.txt</c>, or null when it has none (every sound then plays at mixer volume 1).</summary>
    /// <summary>
    /// A file auditioned next to the preview (Asset Browser): it joins the mix groups and feeds the duckers like any game sound,
    /// so e.g. a weapon sound ducks the ambience. Treated as a world sound on CHAN_STATIC at 75 dB — the channel and level a
    /// real emitter would use are not known for a bare file. Pass null to clear.
    /// </summary>
    public void SetExternalSound(Voice? voice, string? wave) => _commands.Enqueue(() =>
    {
        _external = voice;
        _externalWave = voice is null ? null : wave;
        _externalGroups = _externalWave is null ? Array.Empty<int>() : MixGroupsFor(_externalWave, false, SoundLevels.Norm);
    });

    private Voice? _external;
    private string? _externalWave;
    private int[] _externalGroups = Array.Empty<int>();

    public void SetSoundMixers(SoundMixerFile? file) => _commands.Enqueue(() =>
    {
        _soundMixers = file is null ? null : new SoundMixerState(file);
        _mixerName = null;
        _externalGroups = _externalWave is null ? Array.Empty<int>() : MixGroupsFor(_externalWave, false, SoundLevels.Norm);
        foreach (var slot in _loops)
        {
            slot.MixGroups = MixGroupsFor(slot.Wave, slot.IsAmbient, slot.SoundLevel);
        }

        foreach (var shot in _oneShots)
        {
            shot.MixGroups = MixGroupsFor(shot.Wave, shot.IsAmbient, shot.SoundLevel);
        }
    });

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
        if (Seed is int seed)
        {
            _random = new Random(seed);
        }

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
            foreach (var slot in _loops.Where(l => l.PositionIndex >= 0 || l.WorldPoint is not null))
            {
                slot.Position = slot.WorldPoint is { } w ? listener.Place(w) : listener.Slots[slot.PositionIndex];
            }

            foreach (var entry in _randoms.Where(r => r.PositionIndex >= 0 || r.WorldPoint is not null))
            {
                entry.Position = entry.WorldPoint is { } w ? listener.Place(w) : listener.Slots[entry.PositionIndex];
            }

            foreach (var shot in _oneShots.Where(s => s.PositionIndex >= 0 || s.WorldPoint is not null))
            {
                shot.Position = shot.WorldPoint is { } w ? listener.Place(w) : listener.Slots[shot.PositionIndex];
                (shot.BaseLeft, shot.BaseRight) = Gains(shot.Volume, shot.SoundLevel, shot.IsAmbient, shot.Position, shot.Wave, shot.Voice.Clip);
                shot.BaseDspMix = WetShare(shot.MixParams, shot.SoundLevel, shot.IsAmbient, shot.Position, shot.Wave);
            }

            ApplyGains(0); // re-placed sounds keep their obscured gain until the next frame fades it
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
                        v.Loops, v.Peak, controls.Factor(slot.Origin) > 0, Distance(slot.IsAmbient, slot.Position), DistanceGain(slot.SoundLevel, slot.IsAmbient, slot.Position), v.DspMix, slot.WorldPoint, slot.MixGroup, slot.MixVolume));
                }
            }

            foreach (var shot in _oneShots)
            {
                if (!shot.Voice.Finished)
                {
                    var v = shot.Voice;
                    sounds.Add(new ActiveSound(v.Id, shot.Origin, shot.Wave, false, shot.Volume, shot.Volume, shot.Pitch,
                        shot.IsAmbient ? 0 : shot.SoundLevel, shot.PositionIndex, shot.IsAmbient, v.PositionSeconds, v.Clip.Duration,
                        v.Loops, v.Peak, controls.Factor(shot.Origin) > 0, Distance(shot.IsAmbient, shot.Position), DistanceGain(shot.SoundLevel, shot.IsAmbient, shot.Position), v.DspMix, shot.WorldPoint, shot.MixGroup, shot.MixVolume));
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

            UpdateSoundMixer();

            // C_SoundscapeSystem::Update
            UpdateLoopingSounds(frameTime);
            UpdateRandomSounds(_time);
            ApplyGains(frameTime);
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
        _profile = Profile;
        double rate = ConvarFadeRate(_profile);
        foreach (var slot in _loops)
        {
            slot.VolumeTarget = 0;
            slot.BeginFade(rate, _profile.CurvedFade);
        }

        _loopId++;
        _randoms.Clear();
        _nextRandomTime = _time;
        _program = program;
        _listener = listener;
        Raise(PreviewEventKind.SoundscapeStarted, $"Soundscape \"{program.RootName}\" started ({listener.Name}; {_profile.Name}).");

        var parameters = new SubParams(MasterVolume: 1.0, StartingPosition: 0, RecurseLevel: 0, PositionOverride: -1, AmbientPositionOverride: -1, AllowDsp: true, FadeRate: rate, AmbientOrigin: null);
        _wroteDspVolume = false;
        _wroteSoundMixer = false;
        StartSubSoundscape(program.Root, parameters, Array.Empty<KvNode>());

        // StartNewSoundscape: whatever the soundscape did not write goes back to the console variable's default.
        if (!_wroteDspVolume)
        {
            ChangeDsp(_dsp with { Volume = DspState.DefaultVolume }, "dsp_volume", program.Root);
        }

        if (!_wroteSoundMixer && _profile.SoundMixer)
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
            if (key.KeyIs(Keys.Dsp) || key.KeyIs(Keys.DspPlayer) || key.KeyIs(Keys.DspVolume) || (key.KeyIs(Keys.SoundMixer) && _profile.SoundMixer))
            {
                if (p.AllowDsp)
                {
                    ProcessDspKey(key, soundscape, chain);
                }
            }
            else if (key.KeyIs(Keys.FadeTime) && _profile.FadeTimeKey)
            {
                // Garry's Mod: only the top-level soundscape, and only a time above 0; loops added after this key fade in at 1/fadetime.
                double seconds = EngineNumbers.Atof(key.String);
                if (p.RecurseLevel < 1 && seconds > 0)
                {
                    p = p with { FadeRate = 1 / seconds };
                    Raise(PreviewEventKind.FadeTimeSet, FormattableString.Invariant($"fadetime {seconds:0.###} s: the loops that follow fade in over {seconds:0.###} s."), Origin(chain, key, soundscape));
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
    private MapAcoustics? _acoustics;

    /// <summary>The map the listener stands in: occlusion, <c>dsp_spatial</c> wall distances and the <c>dsp 1</c> room detector trace it.</summary>
    public MapAcoustics? Map => _acoustics;

    /// <summary>Loads (or clears with null) the map whose geometry the preview traces against.</summary>
    public void SetMap(MapAcoustics? map) => _commands.Enqueue(() =>
    {
        if (map == _acoustics)
        {
            return;
        }

        if (_acoustics is not null)
        {
            _acoustics.RoomChanged -= OnRoomChanged;
            map?.ContinueAfter(_acoustics);
        }

        _acoustics = map;
        if (map is not null)
        {
            map.RoomChanged += OnRoomChanged;
        }
        else if (_mixer.Dsp is { } bus)
        {
            bus.AutomaticPreset = 0; // no geometry left to have measured a room from
        }

        foreach (var slot in _loops)
        {
            slot.Obscure = new ObscureState();
        }

        Raise(PreviewEventKind.DspChanged, map is null ? "Map unloaded: no occlusion, wall delays or automatic room." : $"Map {map.Name} loaded: {map.Map.BrushCount} brushes traced for occlusion, dsp_spatial and dsp 1.");
    });

    private void OnRoomChanged(int preset, string room) =>
        Raise(PreviewEventKind.DspChanged, $"dsp 1 (automatic): measured {room}; built preset {preset}.");

    private bool _forceAutomaticRoom;
    private bool _ownDspOutdoors;

    /// <summary>The <c>dsp_room</c> in force: the soundscape's, or 1 while the automatic room is forced.</summary>
    private int RoomCvar => _forceAutomaticRoom ? DspBus.AutomaticRoom : _dsp.Room;

    /// <summary>Plays with <c>dsp_room 1</c> whatever the soundscape sets, so the loaded geometry is heard (an override, not engine behaviour).</summary>
    /// <param name="ownDspOutdoors">Under the open sky, play the soundscape's own <c>dsp</c> instead (when it sets one).</param>
    public void ForceAutomaticRoom(bool force, bool ownDspOutdoors = false) => _commands.Enqueue(() =>
    {
        _forceAutomaticRoom = force;
        _ownDspOutdoors = force && ownDspOutdoors;
        PushDsp();
    });

    private void PushDsp()
    {
        if (_mixer.Dsp is { } bus)
        {
            bus.SetCvars(RoomCvar, _dsp.Player);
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
        bool randomPosition = false;
        Vector3? point = null;
        double radius = 0;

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
            else if (key.KeyIs(Keys.Origin) && _profile.OriginKey)
            {
                point = ReadOrigin(key.String);
            }
            else if (key.KeyIs(Keys.Radius) && _profile.Reads(KeyScope.Looping, Keys.Radius))
            {
                radius = EngineNumbers.Atof(key.String);
            }
            else if (key.KeyIs(Keys.Position))
            {
                if (_profile.LoopRandomPosition && string.Equals(key.String, "random", StringComparison.OrdinalIgnoreCase))
                {
                    randomPosition = true;
                }
                else
                {
                    positionIndex = p.StartingPosition + EngineNumbers.KeyValuesInt(key.String);
                }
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

        // Garry's Mod: an ambientoriginoverride from a nesting playsoundscape places sounds that still have no position.
        if (p.AmbientOrigin is { } ambientOrigin && positionIndex < 0)
        {
            point = ambientOrigin;
        }

        if (volume == 0 || wave is null)
        {
            Raise(PreviewEventKind.NotPlayed, wave is null ? "playlooping has no wave: not played." : "playlooping has volume 0 (or none): not played.", origin, wave);
            return;
        }

        if (radius > 0)
        {
            // Garry's Mod client.dll: soundlevel 0 (no engine attenuation or panning); UpdateLoopingSounds then sets the volume from the distance.
            soundLevel = 0;
        }

        if (randomPosition)
        {
            // GenerateRandomSoundPosition, once for the loop.
            AddLoopingSound(wave, false, volume, soundLevel, pitch, RandomSoundPosition(), -1, origin, p.FadeRate, null, radius);
            return;
        }

        if (point is { } at)
        {
            AddLoopingSound(wave, false, volume, soundLevel, pitch, _listener.Place(at), -1, origin, p.FadeRate, at, radius);
            return;
        }

        if (positionIndex < 0)
        {
            AddLoopingSound(wave, true, volume, SoundLevels.Norm, pitch, default, -1, origin, p.FadeRate, null, radius);
            return;
        }

        if (!PositionAvailable(positionIndex))
        {
            Raise(PreviewEventKind.PositionUnavailable, $"Position {positionIndex} is not defined for this listener: loop suppressed.", origin, wave);
            return;
        }

        AddLoopingSound(wave, false, volume, soundLevel, pitch, _listener.Slots[positionIndex], positionIndex, origin, p.FadeRate, null, radius);
    }

    /// <summary>Garry's Mod reads <c>origin</c> like this: split at commas (strtok, so empty parts are skipped), up to three atof values, the rest 0.</summary>
    private static Vector3 ReadOrigin(string? text)
    {
        var parts = (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
        float At(int i) => i < parts.Length ? (float)EngineNumbers.Atof(parts[i]) : 0f;
        return new Vector3(At(0), At(1), At(2));
    }

    /// <summary>GenerateRandomSoundPosition: a random angle on a circle of DEFAULT_SOUND_RADIUS around the listener.</summary>
    private PositionSlot RandomSoundPosition()
    {
        double angle = -180 + (_random.NextDouble() * 360);
        return new PositionSlot(true, ListenerSetup.DefaultSoundRadius, 90 - angle);
    }

    private bool PositionAvailable(int index) => index <= 31 && _listener.IsAvailable(index);

    // ---- ProcessPlayRandom ----------------------------------------------------------------------------------

    private void ProcessPlayRandom(ScriptNode playRandom, SubParams p, SoundOrigin origin)
    {
        // randomsound_t::Init() zeroes everything: volume, pitch, soundlevel and time all default to 0.
        var entry = new RandomEntry(origin) { MasterVolume = p.MasterVolume };
        int positionIndex = -1;
        bool randomPosition = false;
        Vector3? point = null;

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
            else if (key.KeyIs(Keys.Origin) && _profile.OriginKey)
            {
                point = ReadOrigin(key.String);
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

        // Garry's Mod: an ambientoriginoverride places sounds that still have no position, and wins over "random" here.
        if (p.AmbientOrigin is { } ambientOrigin && positionIndex < 0)
        {
            point = ambientOrigin;
            randomPosition = false;
        }

        if (entry.Waves.Count == 0)
        {
            Raise(PreviewEventKind.NotPlayed, "playrandom has no rndwave entries: not played.", origin);
            return;
        }

        if (positionIndex < 0 && !randomPosition && point is null)
        {
            entry.IsAmbient = true;
        }
        else if (randomPosition)
        {
            entry.IsRandomPosition = true;
        }
        else if (point is { } at)
        {
            entry.WorldPoint = at;
            entry.Position = _listener.Place(at);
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
            else if (key.KeyIs(Keys.AmbientOriginOverride) && _profile.AmbientOriginOverride)
            {
                // Unlike the position overrides, Garry's Mod replaces an inherited one.
                sub = sub with { AmbientOrigin = ReadOrigin(key.String) };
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

    private void AddLoopingSound(string wave, bool isAmbient, double volume, int soundLevel, int pitch, PositionSlot position, int positionIndex, SoundOrigin origin,
        double fadeRate, Vector3? worldPoint, double radius = 0)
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
        slot.WorldPoint = worldPoint;
        slot.Radius = radius;
        slot.BeginFade(fadeRate, _profile.CurvedFade);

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

    private static string Describe(LoopSlot s) => (s.IsAmbient
        ? $"playlooping {s.Wave}: volume {s.VolumeTarget:0.###}, pitch {s.Pitch}, ambient (everywhere)."
        : $"playlooping {s.Wave}: volume {s.VolumeTarget:0.###}, pitch {s.Pitch}, soundlevel {s.SoundLevel} dB at position {s.PositionIndex}.")
        + (s.Radius > 0
            ? $" radius {EngineNumbers.Format(s.Radius)}: the volume follows the distance instead (1 within the radius, 1/(1 + 0.5·(d − r)/r) beyond, easing to 0.01 past 100× the radius)."
            : string.Empty);

    private void UpdateLoopingSounds(double frameTime)
    {
        for (int i = _loops.Count - 1; i >= 0; i--)
        {
            var slot = _loops[i];
            if (slot.Radius > 0)
            {
                UpdateRadiusVolume(slot, frameTime);
                UpdateLoopingSound(slot);
                continue;
            }

            if (slot.VolumeCurrent != slot.VolumeTarget)
            {
                // Linear: frametime / soundscape_fadetime (or 1/fadetime for loops after a fadetime key).
                slot.VolumeCurrent = slot.Curved ? CurvedFadeStep(slot, frameTime) : Approach(slot.VolumeTarget, slot.VolumeCurrent, frameTime * slot.FadeRate);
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

    /// <summary>
    /// Garry's Mod's per-frame <c>radius</c> volume (client.dll x64, UpdateLoopingSounds at 0x1801fdc90): the distance from the
    /// player to the loop — to the map origin for an ambient loop — sets the volume at once, 1 within the radius and
    /// 1/(1 + 0.5·(d − r)/r) beyond it; past 100 × r it eases towards 0.01 at 1/s instead. The loop's volume key is overwritten.
    /// </summary>
    public static double RadiusVolume(double current, double distance, double radius, double frameTime)
    {
        if (distance > radius * 100)
        {
            return current + ((0.01 - current) * Math.Min(1, frameTime));
        }

        return distance < radius ? 1 : 1 / (((distance - radius) * 0.5 / radius) + 1);
    }

    private void UpdateRadiusVolume(LoopSlot slot, double frameTime)
    {
        double distance = slot.IsAmbient ? _listener.Place(Vector3.Zero).Distance : slot.Position.Distance;
        slot.VolumeCurrent = slot.VolumeTarget = RadiusVolume(slot.VolumeCurrent, distance, slot.Radius, frameTime);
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

    /// <summary>
    /// Garry's Mod's loop fade: progress t advances by frametime × rate; the volume is start + (target − start) × f with
    /// f = sin(t·π/2) when rising and 1 − cos(t·π/2) when falling; at t ≥ 1 it is the target.
    /// </summary>
    public static double CurvedFadeStep(double start, double target, ref double progress, ref double rate, double frameTime)
    {
        progress += frameTime * rate;
        if (progress >= 1)
        {
            progress = 1;
            rate = 0;
            return target;
        }

        double delta = target - start;
        double f = delta >= 0 ? Math.Sin(progress * Math.PI / 2) : 1 - Math.Cos(progress * Math.PI / 2);
        return start + (delta * f);
    }

    private static double CurvedFadeStep(LoopSlot slot, double frameTime)
    {
        double progress = slot.FadeProgress, rate = slot.FadeRate;
        double volume = CurvedFadeStep(slot.FadeStart, slot.VolumeTarget, ref progress, ref rate, frameTime);
        slot.FadeProgress = progress;
        slot.FadeRate = rate;
        return volume;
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
        slot.MixGroups = MixGroupsFor(slot.Wave, slot.IsAmbient, slot.SoundLevel);
        slot.Voice = _mixer.Play(clip, 0, 0, slot.Pitch * Controls.PitchScale, slot);
    }

    // ---- Sound mixer (snd_dma.cpp MXR_*) --------------------------------------------------------------------

    private SoundMixerState? _soundMixers;
    private string? _mixerName;
    private string? _mixerMissing;
    private readonly List<(int[] Groups, double LastVolume)> _duckInput = new();

    /// <summary>MIX_PaintChannels runs MXR_SetCurrentSoundMixer(snd_soundmixer) before every mix.</summary>
    private void UpdateSoundMixer()
    {
        if (_soundMixers is not { } mixers)
        {
            return;
        }

        if (!mixers.SetCurrent(_dsp.SoundMixer))
        {
            if (_mixerMissing != _dsp.SoundMixer)
            {
                _mixerMissing = _dsp.SoundMixer;
                Raise(PreviewEventKind.SoundMixerChanged, $"snd_soundmixer \"{_dsp.SoundMixer}\" is not in soundmixers.txt: the engine keeps " +
                    (mixers.Current is { } kept ? $"\"{kept.Name}\"." : "no mixer (every group at 1)."));
            }

            return;
        }

        _mixerMissing = null;
        if (mixers.Current is { } current && current.Name != _mixerName)
        {
            _mixerName = current.Name;
            Raise(PreviewEventKind.SoundMixerChanged, $"Sound mixer \"{current.Name}\": {current.GroupVolumes.Count} mix group volume(s) set.");
        }
    }

    /// <summary>MXR_GetMixGroupFromSoundsource, run when a channel starts: soundscape sounds are CHAN_STATIC, ambient ones come from the
    /// local player with SNDLVL_NONE, positioned ones from the world with their own sound level.</summary>
    private int[] MixGroupsFor(string wave, bool ambient, int soundLevel) =>
        _soundMixers?.File.Groups(wave, ambient ? PlayerClassName : "CWorld", SoundMixerFile.ChanStatic, ambient ? 0 : soundLevel) ?? Array.Empty<int>();

    private double MixVolume(int[] groups, out string? group)
    {
        group = null;
        if (_soundMixers is not { } mixers)
        {
            return 1;
        }

        double volume = mixers.Volume(groups, out int used);
        group = used >= 0 ? mixers.File.GroupName(used) : null;
        return volume;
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
        PositionSlot position = r.WorldPoint is { } w ? _listener.Place(w) : r.Position;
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
                position = RandomSoundPosition();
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

        var shot = new OneShot(r.Origin, wave, volume, pitch, soundLevel, r.IsAmbient, position, r.IsRandomPosition ? -1 : r.PositionIndex) { WorldPoint = r.WorldPoint };
        shot.MixParams = _mixer.Dsp?.CurrentMix ?? DspMixParams.Default;
        shot.MixGroups = MixGroupsFor(wave, r.IsAmbient, soundLevel);
        shot.Voice = _mixer.Play(clip, 0, 0, pitch * Controls.PitchScale, shot);
        (shot.BaseLeft, shot.BaseRight) = Gains(volume, soundLevel, r.IsAmbient, position, wave, clip);
        shot.BaseDspMix = WetShare(shot.MixParams, soundLevel, r.IsAmbient, position, wave);
        _oneShots.Add(shot);
        string where = r.IsAmbient ? "ambient" : r.IsRandomPosition ? $"random position ({position.Azimuth:0}°)"
            : r.WorldPoint is { } p ? FormattableString.Invariant($"origin {p.X:0.#}, {p.Y:0.#}, {p.Z:0.#} ({position.Distance:0} units, {position.Azimuth:0}°)")
            : $"position {r.PositionIndex}";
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

    private void ApplyGains(double frameTime)
    {
        var controls = Controls;
        _duckInput.Clear();
        if (_acoustics is not null)
        {
            _acoustics.OutdoorPreset = _ownDspOutdoors && _dsp.Room != DspBus.AutomaticRoom ? _dsp.Room : 0;
            _acoustics.BeginFrame(_time, _listener, _mixer.Dsp);
        }

        SyncTimedPresets();
        foreach (var slot in _loops)
        {
            if (slot.Voice is not { Finished: false } v)
            {
                continue;
            }

            // SND_Spatialize: distance gain × the mix group volume of the current mixer (re-read every mix), then panning.
            slot.MixVolume = MixVolume(slot.MixGroups, out string? group);
            slot.MixGroup = group;
            var (l, r) = Gains(slot.AppliedVolume, slot.SoundLevel, slot.IsAmbient, slot.Position, slot.Wave, v.Clip);
            float f = (float)(controls.Factor(slot.Origin) * slot.MixVolume * Obscured(slot.Obscure, slot.SoundLevel, slot.IsAmbient, slot.Position, slot.Wave, v.Clip, true, frameTime));
            v.TargetLeft = l * f;
            v.TargetRight = r * f;
            v.DspMix = WetShare(slot.MixParams, slot.SoundLevel, slot.IsAmbient, slot.Position, slot.Wave);
            v.DspFace = Facing(slot.IsAmbient, slot.Position, slot.Wave);
            v.Directional = IsDirectional(slot.Wave);
            v.Pitch = slot.Pitch * controls.PitchScale;
            _duckInput.Add((slot.MixGroups, DistanceGain(slot.SoundLevel, slot.IsAmbient, slot.Position) * slot.MixVolume * slot.AppliedVolume));
        }

        foreach (var shot in _oneShots)
        {
            shot.MixVolume = MixVolume(shot.MixGroups, out string? group);
            shot.MixGroup = group;
            float f = (float)(controls.Factor(shot.Origin) * shot.MixVolume * Obscured(shot.Obscure, shot.SoundLevel, shot.IsAmbient, shot.Position, shot.Wave, shot.Voice.Clip, false, frameTime));
            shot.Voice.TargetLeft = shot.BaseLeft * f;
            shot.Voice.TargetRight = shot.BaseRight * f;
            shot.Voice.DspMix = shot.BaseDspMix;
            shot.Voice.DspFace = Facing(shot.IsAmbient, shot.Position, shot.Wave);
            shot.Voice.Directional = IsDirectional(shot.Wave);
            shot.Voice.Pitch = shot.Pitch * controls.PitchScale;
            if (!shot.Voice.Finished)
            {
                _duckInput.Add((shot.MixGroups, DistanceGain(shot.SoundLevel, shot.IsAmbient, shot.Position) * shot.MixVolume * shot.Volume));
            }
        }

        if (_external is { Finished: false })
        {
            _duckInput.Add((_externalGroups, 1.0));
        }

        _acoustics?.EndFrame(_loops.Select(l => l.Obscure).Concat(_oneShots.Select(s => s.Obscure)));

        // MXR_UpdateAllDuckerVolumes (10 Hz on the game clock); the preview has no voice chat, so global voice ducking never blocks it.
        _soundMixers?.UpdateDucking(_time, _duckInput);
    }

    /// <summary>
    /// <c>SND_GetGainObscured</c> (only with a map loaded): attenuated sounds that do not come from the player and are not omni
    /// (<c>@</c>) lose −2.7 dB per hidden extent point. Streamed one-shots, re-traced by the engine, are traced once here.
    /// </summary>
    private double Obscured(ObscureState state, int soundLevel, bool ambient, PositionSlot position, string wave, AudioClip clip, bool looping, double frameTime)
    {
        if (_acoustics is null || ambient || !_listener.Spatialize || soundLevel <= 0 || EngineSpatializer.IsOmni(wave, clip.Channels == 2))
        {
            return 1;
        }

        return _acoustics.ObscuredGain(state, _listener.Origin, _listener.Unplace(position), EngineSpatializer.EffectiveLevel(soundLevel), looping, frameTime);
    }

    /// <summary>
    /// <c>dspface</c> of a directional (<c>&lt;</c>) sound: 1 when its source faces the listener, −1 when it faces away. Soundscape
    /// sounds come from the world entity, whose angles are 0, so the source faces +X.
    /// </summary>
    /// <summary>The wave's leading sound characters include <c>&lt;</c> (CHAR_DIRECTIONAL), whatever else they hold.</summary>
    private static bool IsDirectional(string wave) => wave[..(wave.Length - SoundChars.Skip(wave).Length)].Contains('<');

    private float Facing(bool ambient, PositionSlot position, string wave)
    {
        if (ambient || !_listener.Spatialize || !IsDirectional(wave))
        {
            return 1f;
        }

        var toListener = _listener.Origin - _listener.Unplace(position);
        return toListener == Vector3.Zero ? 1f : Vector3.Normalize(toListener).X;
    }

    /// <summary><c>CheckNewDspPresets</c> may revert a timed (one-shot) preset: keep the soundscape's DSP state in step.</summary>
    private void SyncTimedPresets()
    {
        if (_mixer.Dsp is { } bus && bus.Cvars is var (room, player) && (room != RoomCvar || player != _dsp.Player))
        {
            Raise(PreviewEventKind.DspChanged, $"Timed DSP preset ended: dsp_room {RoomCvar} → {room}, dsp_player {_dsp.Player} → {player} (CheckNewDspPresets).");
            _dsp = _dsp with { Room = _forceAutomaticRoom ? _dsp.Room : room, Player = player };
        }
    }

    /// <param name="FadeRate">Fade-in speed of the loops added with these parameters (Garry's Mod: 1/fadetime).</param>
    /// <param name="AmbientOrigin">Garry's Mod's ambientoriginoverride, inherited by nested soundscapes.</param>
    private readonly record struct SubParams(double MasterVolume, int StartingPosition, int RecurseLevel, int PositionOverride, int AmbientPositionOverride, bool AllowDsp,
        double FadeRate, Vector3? AmbientOrigin);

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

        /// <summary>Mix groups matched when the channel started (<c>ch-&gt;mixgroups</c>), and the last mixer gain and group used.</summary>
        public int[] MixGroups { get; set; } = Array.Empty<int>();

        public double MixVolume { get; set; } = 1;

        public string? MixGroup { get; set; }

        public ObscureState Obscure { get; set; } = new();

        public double VolumeCurrent { get; set; }

        public double VolumeTarget { get; set; }

        /// <summary>Last volume the engine accepted (what is heard).</summary>
        public double AppliedVolume { get; set; }

        /// <summary>A problem with this loop was already reported.</summary>
        public bool Reported { get; set; }

        public int Id { get; set; }

        public Voice? Voice { get; set; }

        public SoundOrigin Origin { get; set; } = null!;

        /// <summary>A fixed point of the map (Garry's Mod origin), re-placed when the listener moves.</summary>
        public Vector3? WorldPoint { get; set; }

        /// <summary>Garry's Mod <c>radius</c>: when above 0 the volume follows the distance (<see cref="RadiusVolume"/>).</summary>
        public double Radius { get; set; }

        // Garry's Mod keeps each loop's own fade: start volume, progress 0..1, speed and curve.
        public double FadeStart { get; set; }

        public double FadeProgress { get; set; }

        public double FadeRate { get; set; }

        public bool Curved { get; set; }

        /// <summary>Starts a fade from the current volume towards <see cref="VolumeTarget"/>.</summary>
        public void BeginFade(double rate, bool curved)
        {
            FadeStart = VolumeCurrent;
            FadeProgress = 0;
            FadeRate = rate;
            Curved = curved;
        }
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

        public Vector3? WorldPoint { get; set; }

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

        public int[] MixGroups { get; set; } = Array.Empty<int>();

        public double MixVolume { get; set; } = 1;

        public string? MixGroup { get; set; }

        public float BaseDspMix { get; set; }

        public ObscureState Obscure { get; } = new();

        public string Wave { get; }

        public double Volume { get; }

        public int Pitch { get; }

        public int SoundLevel { get; }

        public bool IsAmbient { get; }

        public PositionSlot Position { get; set; }

        public int PositionIndex { get; }

        public Vector3? WorldPoint { get; init; }

        public Voice Voice { get; set; } = null!;

        public float BaseLeft { get; set; }

        public float BaseRight { get; set; }
    }
}
