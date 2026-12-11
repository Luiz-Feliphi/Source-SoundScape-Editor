using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;
using SoundscapeTool.Preview;

namespace SoundscapeTool.App.ViewModels;

public sealed record ListenerPreset(string Id, string Label, string Description);

/// <summary>An engine profile to simulate, or null for "follow the active game".</summary>
public sealed record ProfileChoice(string Label, EngineProfile? Profile, string Description);

/// <summary>A sound playing now (one row of the Active sounds list).</summary>
public sealed partial class ActiveSoundItem : ObservableObject
{
    public ActiveSoundItem(int voiceId) => VoiceId = voiceId;

    public int VoiceId { get; }

    [ObservableProperty]
    private string _wave = string.Empty;

    [ObservableProperty]
    private string _source = string.Empty;

    [ObservableProperty]
    private string _details = string.Empty;

    [ObservableProperty]
    private double _volume;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private double _meter;

    [ObservableProperty]
    private IBrush _brush = Palette.Loop;

    [ObservableProperty]
    private double _opacity = 1;
}

public sealed record TimelineSegment(int VoiceId, KvNode Lane, double Start, double End, IBrush Brush, string Wave, bool Loop, double Volume);

public sealed record TimelineMarker(KvNode Lane, double Time, IBrush Brush);

/// <summary>What the timeline control draws: the last <see cref="Window"/> seconds and the next random shots.</summary>
public sealed class TimelineModel
{
    public double Now { get; set; }

    public double Window { get; set; } = 30;

    public IReadOnlyList<(KvNode Lane, string Label, IBrush Brush)> Lanes { get; set; } = Array.Empty<(KvNode, string, IBrush)>();

    public IReadOnlyList<TimelineSegment> Segments { get; set; } = Array.Empty<TimelineSegment>();

    public IReadOnlyList<TimelineMarker> Upcoming { get; set; } = Array.Empty<TimelineMarker>();
}

/// <summary>Transport, listener setup, active sounds, timeline and event log of the soundscape preview.</summary>
public sealed partial class PreviewViewModel : ObservableObject, IDisposable
{
    public const string ModeDescription =
        "Local simulation of the engine's soundscape rules (C_SoundscapeSystem): timing, random choices, fades, volume, pitch, " +
        "sound levels and 4-speaker panning as in the Source code. Room and player DSP are rendered from the game's dsp_presets.txt (see \"Game state\" for what is not ported); sound mixer groups and their ducking are applied from the game's soundmixers.txt. Occlusion, dsp_spatial wall delays and the dsp 1 automatic room " +
        "are traced only when a map (.bsp) is loaded with \"Map…\". Not simulated: Doppler and the real entity positions of your map. This is not the game playing the sound.";

    private readonly MainViewModel _main;
    private readonly AudioService _audio;
    private readonly DispatcherTimer _timer;
    private readonly ConcurrentQueue<PreviewEvent> _pendingEvents = new();
    private readonly Dictionary<int, ActiveSoundItem> _activeById = new();
    private readonly Dictionary<int, TimelineSegment> _openSegments = new();
    private readonly List<TimelineSegment> _closedSegments = new();
    private PreviewEngine? _subscribed;
    private CancellationTokenSource? _startCts;
    private DispatcherTimer? _liveTimer;
    private DispatcherTimer? _listenerTimer;
    private double _lastTime = -1;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private string _status = "Select a soundscape and press Play.";

    [ObservableProperty]
    private string _playingName = string.Empty;

    [ObservableProperty]
    private string _clock = "0:00.0";

    [ObservableProperty]
    private ListenerPreset _selectedPreset;

    [ObservableProperty]
    private double _distance = 128;

    [ObservableProperty]
    private int _onlyPosition;

    [ObservableProperty]
    private double _masterVolume;

    [ObservableProperty]
    private double _pitchScale = 1.0;

    /// <summary>The listener is underwater: the game's dsp_water preset runs over the whole mix (before dsp_player).</summary>
    [ObservableProperty]
    private bool _underwater;

    partial void OnUnderwaterChanged(bool value)
    {
        if (_main.Audio.Dsp is { } dsp)
        {
            dsp.Underwater = value;
        }

        if (value && !_main.Audio.HasDspPresets)
        {
            Status = "Underwater is not heard: the active game has no dsp_presets.txt, so dsp_water cannot be rendered.";
        }

        SyncUnderwaterAmbience();
    }

    // Player.AmbientUnderWater plays while the listener is underwater and the preview runs, as the client does in game.
    private void SyncUnderwaterAmbience()
    {
        if (!_main.Audio.SetUnderwaterAmbience(Underwater && IsPlaying) && Underwater && IsPlaying)
        {
            Status = _main.Audio.UnderwaterSound is null
                ? "The active game's sound scripts define no Player.AmbientUnderWater: only dsp_water is heard."
                : $"Player.AmbientUnderWater could not be played: {_main.Audio.UnderwaterSound.Wave} was not found.";
        }
    }

    /// <summary>The <c>dsp_water</c> console variable (game default 14): the preset run over the whole mix while underwater.</summary>
    [ObservableProperty]
    private int _waterPreset = 14;

    partial void OnWaterPresetChanged(int value)
    {
        if (_main.Audio.Dsp is { } dsp)
        {
            dsp.WaterPreset = value;
        }
    }

    /// <summary>
    /// With a map loaded, Underwater follows the listener as in the game: <c>AudioStateIsUnderwater</c> tests the view point
    /// against <c>MASK_WATER</c> (water, slime or a moveable water volume).
    /// </summary>
    private void FollowMapWater()
    {
        if (_map is not null)
        {
            Underwater = (_map.Map.PointContents(new((float)ListenerX, (float)ListenerY, (float)ListenerZ)) & SoundscapeTool.SourceFs.Maps.BspMap.MaskWater) != 0;
        }
    }

    /// <summary>The <c>dsp_facingaway</c> console variable (game default 0): the preset run on directional (<c>&lt;</c>) sounds that face away.</summary>
    [ObservableProperty]
    private int _facingAway;

    partial void OnFacingAwayChanged(int value)
    {
        if (_main.Audio.Dsp is { } dsp)
        {
            dsp.FacingAwayPreset = value;
        }
    }

    /// <summary>Optional whole number: with it, every Play repeats the same random choices (replayable runs).</summary>
    [ObservableProperty]
    private string _seed = string.Empty;

    [ObservableProperty]
    private bool _liveUpdate;

    [ObservableProperty]
    private bool _followSelection;

    [ObservableProperty]
    private string _gameState = string.Empty;

    [ObservableProperty]
    private string _deviceText = "Audio device opens on first play.";

    [ObservableProperty]
    private TimelineModel _timeline = new();

    [ObservableProperty]
    private int _timelineVersion;

    public PreviewViewModel(MainViewModel main, AudioService audio, AppSettings settings)
    {
        _main = main;
        _audio = audio;
        Presets = new[]
        {
            new ListenerPreset("console", "Console (playsoundscape)", "Like the playsoundscape console command: positions 0–2 around you, position 3 and up unset."),
            new ListenerPreset("all", "All positions set", "Every position 0–7 is set, each at the chosen distance and its own direction."),
            new ListenerPreset("only", "Only one position", "Only the chosen position is set; sounds at other positions are silent."),
            new ListenerPreset("none", "No positions", "No position is set: only ambient sounds play."),
            new ListenerPreset("flat", "Flat mix", "Every sound centred at full level: hear the material without distance or panning."),
            new ListenerPreset(SpatialPresetId, "Spatial map", "Positions 0–7 and the listener where you put them on the Spatial Preview map (each position can be unset there)."),
        };
        _selectedPreset = Presets.FirstOrDefault(p => p.Id == settings.ListenerPreset) ?? Presets[0];
        Profiles = new[] { new ProfileChoice("Auto (from game)", null, "Uses the profile of the active game's folder: garrysmod → Garry's Mod, portal2/csgo/left4dead → engine source, anything else → Source 2013.") }
            .Concat(EngineProfile.All.Select(p => new ProfileChoice(p.Name, p, p.Evidence))).ToList();
        _selectedProfile = Profiles.FirstOrDefault(c => c.Profile?.Id == settings.EngineProfile) ?? Profiles[0];
        _distance = settings.ListenerDistance;
        _onlyPosition = Math.Clamp(settings.ListenerPosition, 0, 7);
        _masterVolume = settings.MasterVolume;
        _liveUpdate = settings.LiveUpdate;
        _followSelection = settings.FollowSelection;
        _audio.MasterVolume = (float)_masterVolume;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => Poll());
        Spatial = new SpatialPreviewViewModel(main, this);
    }

    public const string SpatialPresetId = "spatial";

    /// <summary>The Spatial Preview map; with the "Spatial map" setup it is the listener of the preview.</summary>
    public SpatialPreviewViewModel Spatial { get; }

    /// <summary>An emitter moved (or was set/unset on the map): the running preview follows.</summary>
    public void OnSpatialMapChanged(bool layout)
    {
        if (SelectedPreset.Id == SpatialPresetId)
        {
            RestartIfPlaying();
        }
    }

    public IReadOnlyList<ListenerPreset> Presets { get; }

    public IReadOnlyList<int> PositionChoices { get; } = Enumerable.Range(0, 8).ToList();

    public IReadOnlyList<ProfileChoice> Profiles { get; }

    [ObservableProperty]
    private ProfileChoice _selectedProfile;

    // Listener place in the map: only Garry's Mod sounds can be given as a world point (origin, ambientoriginoverride).
    [ObservableProperty]
    private double _listenerX;

    [ObservableProperty]
    private double _listenerY;

    [ObservableProperty]
    private double _listenerZ;

    [ObservableProperty]
    private double _listenerYaw;

    /// <summary>The engine branch the validator, the editor and the simulation follow.</summary>
    public EngineProfile ActiveProfile => SelectedProfile.Profile
        ?? (_main.Game.Active is { } game ? EngineProfile.ForGameFolder(Path.GetFileName(game.ModDirectory)) : EngineProfile.EngineSource);

    public string ProfileInfo => (ActiveProfile.Verified ? "verified · " : "not verified · ") + ActiveProfile.Name;

    public bool ShowListenerOrigin => ActiveProfile.OriginKey || SelectedPreset.Id == SpatialPresetId || HasMap;

    private MapAcoustics? _map;

    /// <summary>The loaded map's file name, or empty: with a map the preview traces occlusion, dsp_spatial walls and the dsp 1 room.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMap), nameof(ShowListenerOrigin))]
    private string _mapName = string.Empty;

    public bool HasMap => MapName.Length > 0;

    [RelayCommand]
    private async Task LoadMapAsync()
    {
        string? maps = _main.Game.Active is { } g ? Path.Combine(g.ModDirectory, "maps") : null;
        var files = await _main.Dialogs.OpenFilesAsync("Open a map (.bsp) for occlusion and room DSP", allowMultiple: false,
            startingFolder: maps is not null && Directory.Exists(maps) ? maps : null);
        if (files.Count == 0)
        {
            return;
        }

        Status = "Loading map " + Path.GetFileName(files[0]) + "…";
        MapAcoustics map;
        System.Numerics.Vector3? spawn;
        try
        {
            (map, spawn) = await Task.Run(() => LoadMap(files[0]));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Status = "Map not loaded.";
            await _main.Dialogs.ShowMessageAsync("Map", $"Could not load {Path.GetFileName(files[0])}: {ex.Message}");
            return;
        }

        _map = map;
        MapName = map.Name;
        PushGeometry();
        FollowMapWater();
        if (MoveToSoundscape(_main.SelectedSoundscape?.Soundscape?.Name))
        {
            Status = $"Map {map.Name}: {map.Map.BrushCount} brushes · listener at the env_soundscape of {_main.SelectedSoundscape!.Soundscape.Name}";
            return;
        }

        if (spawn is { } s)
        {
            // Eye height of a standing player (VEC_VIEW, 64 units above the origin of info_player_start).
            ListenerX = s.X;
            ListenerY = s.Y;
            ListenerZ = s.Z + 64;
        }

        Status = $"Map {map.Name}: {map.Map.BrushCount} brushes" + (spawn is null ? " · set the listener position" : " · listener at the player start");
    }

    [RelayCommand]
    private void UnloadMap()
    {
        _map = null;
        MapName = string.Empty;
        PushGeometry();
    }

    /// <summary>What the preview traces: the loaded map or, with the "Spatial map" setup, the walls drawn on it.</summary>
    private MapAcoustics? Geometry => _map ?? (SelectedPreset.Id == SpatialPresetId ? Spatial.Acoustics : null);

    /// <summary>Hands the geometry to the running preview; drawn walls can also force <c>dsp_room 1</c>.</summary>
    public void PushGeometry()
    {
        if (_audio.Engine is { } engine)
        {
            engine.SetMap(Geometry);
            engine.ForceAutomaticRoom(_map is null && Geometry is not null && Spatial.AutomaticRoom, Spatial.OwnDspOutdoors);
        }
    }

    /// <summary>Reads the BSP and resolves every material's audio reflectivity now, so the audio thread never touches the disk.</summary>
    private (MapAcoustics Map, System.Numerics.Vector3? Spawn) LoadMap(string path)
    {
        var bsp = SoundscapeTool.SourceFs.Maps.BspMap.Load(path);
        using var fs = _main.Game.Active is { } game ? SoundscapeTool.SourceFs.GameFileSystem.FromGameInfo(game.LoadGameInfo()) : null;
        var texts = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string? Read(string p)
        {
            if (!texts.TryGetValue(p, out var text))
            {
                if (bsp.ReadPacked(p) is { } packed)
                {
                    text = System.Text.Encoding.UTF8.GetString(packed);
                }
                else if (fs?.Find(p) is { } file)
                {
                    using var reader = new StreamReader(file.Open());
                    text = reader.ReadToEnd();
                }

                texts[p] = text;
            }

            return text;
        }

        var surfaces = new SoundscapeTool.SourceFs.Maps.SurfaceAcoustics(Read, SoundscapeTool.SourceFs.Maps.SurfaceProperties.Load(Read));
        foreach (var material in bsp.Materials)
        {
            surfaces.Reflectivity(material);
        }

        return (new MapAcoustics(bsp, Path.GetFileNameWithoutExtension(path), surfaces), SpawnPoint(bsp.Entities));
    }

    /// <summary>The origin of the first <c>info_player_start</c> (or other player spawn) in a BSP's entity lump, or null.</summary>
    public static System.Numerics.Vector3? SpawnPoint(string entities)
    {
        System.Numerics.Vector3? fallback = null;
        foreach (var (cls, _, origin) in EntityOrigins(entities))
        {
            if (cls.Equals("info_player_start", StringComparison.OrdinalIgnoreCase))
            {
                return origin;
            }

            if (cls.StartsWith("info_player_", StringComparison.OrdinalIgnoreCase))
            {
                fallback ??= origin;
            }
        }

        return fallback;
    }

    /// <summary>
    /// The origin of the first env_soundscape (or _triggerable / _proxy) whose "soundscape" key names this soundscape, or
    /// null: where a player stands to hear it in that map.
    /// </summary>
    public static System.Numerics.Vector3? SoundscapeOrigin(string entities, string soundscape)
    {
        foreach (var (cls, block, origin) in EntityOrigins(entities))
        {
            if (cls.StartsWith("env_soundscape", StringComparison.OrdinalIgnoreCase)
                && string.Equals(KeyValue(block, "soundscape"), soundscape, StringComparison.OrdinalIgnoreCase))
            {
                return origin;
            }
        }

        return null;
    }

    private static string KeyValue(string block, string key) =>
        System.Text.RegularExpressions.Regex.Match(block, $"\"{key}\"\\s+\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;

    /// <summary>Every entity of a BSP entity lump that has a valid origin: its classname, its text and the origin.</summary>
    private static IEnumerable<(string Class, string Block, System.Numerics.Vector3 Origin)> EntityOrigins(string entities)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        const System.Globalization.NumberStyles num = System.Globalization.NumberStyles.Float;
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(entities, @"\{[^{}]*\}"))
        {
            string block = match.Value;
            var origin = KeyValue(block, "origin").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (origin.Length == 3 && float.TryParse(origin[0], num, inv, out float x) && float.TryParse(origin[1], num, inv, out float y)
                && float.TryParse(origin[2], num, inv, out float z))
            {
                yield return (KeyValue(block, "classname"), block, new(x, y, z));
            }
        }
    }

    /// <summary>With a map loaded, puts the listener where the map's env_soundscape for this soundscape stands. False if there is none.</summary>
    private bool MoveToSoundscape(string? soundscape)
    {
        if (_map is null || soundscape is null || SoundscapeOrigin(_map.Map.Entities, soundscape) is not { } at)
        {
            return false;
        }

        ListenerX = at.X;
        ListenerY = at.Y;
        ListenerZ = at.Z;
        return true;
    }

    /// <summary>The game or the choice changed: everything that depends on the profile follows.</summary>
    public void OnProfileChanged()
    {
        Spatial.OnGameChanged();
        OnPropertyChanged(nameof(ActiveProfile));
        OnPropertyChanged(nameof(ProfileInfo));
        OnPropertyChanged(nameof(ShowListenerOrigin));
    }

    partial void OnSelectedProfileChanged(ProfileChoice value)
    {
        _main.Settings.EngineProfile = value.Profile?.Id;
        OnProfileChanged();
        _main.OnProfileChanged();
        if (IsPlaying)
        {
            _ = StartAsync(_main.Library.Find(PlayingName), restart: false, fresh: true);
        }
    }

    partial void OnListenerXChanged(double value)
    {
        FollowMapWater();
        RestartIfPlaying();
    }

    partial void OnListenerYChanged(double value)
    {
        FollowMapWater();
        RestartIfPlaying();
    }

    partial void OnListenerZChanged(double value)
    {
        FollowMapWater();
        RestartIfPlaying();
    }

    partial void OnListenerYawChanged(double value) => RestartIfPlaying();

    /// <summary>The distance in other units, and what the console command's radius would be.</summary>
    public string DistanceInfo => Describe.DistanceUnits(Distance, SelectedPreset.Id == "console");

    public bool ShowDistance => SelectedPreset.Id is "all" or "only" or "console";

    public bool ShowOnlyPosition => SelectedPreset.Id == "only";

    public string Mode => ModeDescription;

    public ObservableCollection<ActiveSoundItem> ActiveSounds { get; } = new();

    public ObservableCollection<string> Upcoming { get; } = new();

    public ObservableCollection<EventItem> Events { get; } = new();

    public PreviewControls CurrentControls => _audio.Engine?.Controls ?? PreviewControls.Empty;

    public ListenerSetup BuildListener() => (SelectedPreset.Id switch
    {
        "all" => ListenerSetup.AllPositions(Distance),
        "only" => ListenerSetup.OnlyPosition(OnlyPosition, Distance),
        "none" => ListenerSetup.NoPositions(),
        "flat" => ListenerSetup.Flat(),
        SpatialPresetId => ListenerSetup.Custom("Spatial map", Spatial.Slots()),
        _ => ListenerSetup.ConsoleCommand(Distance / Math.Sqrt(2)),
    }).At(new System.Numerics.Vector3((float)ListenerX, (float)ListenerY, (float)ListenerZ), ListenerYaw);

    partial void OnSelectedPresetChanged(ListenerPreset value)
    {
        OnPropertyChanged(nameof(ShowDistance));
        OnPropertyChanged(nameof(DistanceInfo));
        OnPropertyChanged(nameof(ShowOnlyPosition));
        _main.Settings.ListenerPreset = value.Id;
        OnPropertyChanged(nameof(ShowListenerOrigin));
        Spatial?.Recompute();
        if (Spatial?.Acoustics is not null)
        {
            PushGeometry();
        }

        RestartIfPlaying();
    }

    partial void OnDistanceChanged(double value)
    {
        _main.Settings.ListenerDistance = value;
        OnPropertyChanged(nameof(DistanceInfo));
        RestartIfPlaying();
    }

    partial void OnOnlyPositionChanged(int value)
    {
        _main.Settings.ListenerPosition = value;
        RestartIfPlaying();
    }

    partial void OnMasterVolumeChanged(double value)
    {
        _audio.MasterVolume = (float)value;
        _main.Settings.MasterVolume = value;
    }

    partial void OnPitchScaleChanged(double value) => Engine()?.SetPitchScale(value);

    // ---- Native engine preview: the running game plays the soundscape itself -------------------------------------

    /// <summary>Asks a running Source game (a local map) to reload its soundscape scripts and play the selected soundscape.</summary>
    [RelayCommand]
    private void PlayInGame()
    {
        if (_main.SelectedSoundscape is not { } selected)
        {
            Status = "In game: select a soundscape first.";
            return;
        }

        string note = _main.ActiveDocument?.Document.IsDirty == true ? " The file has unsaved changes: the game reads the saved file." : string.Empty;
        SendToGame(GameConsole.PlayCommands(selected.Name), $"In game: asked to play \"{selected.Name}\".{note} The game must have the script in its scripts folder and manifest, and run a local map (sv_cheats).");
    }

    [RelayCommand]
    private void StopInGame() => SendToGame(GameConsole.StopCommands, "In game: asked to stop the soundscape.");

    private void SendToGame(string commands, string done)
    {
        var windows = GameConsole.FindWindows();
        if (windows.Count == 0)
        {
            Status = "In game: no running Source game window was found (start the game and load a map).";
            return;
        }

        var target = windows[0];
        Status = GameConsole.Send(target, commands) ? $"{done} ({target.Title})" : $"In game: \"{target.Title}\" did not accept the commands.";
    }

    partial void OnLiveUpdateChanged(bool value) => _main.Settings.LiveUpdate = value;

    partial void OnFollowSelectionChanged(bool value) => _main.Settings.FollowSelection = value;

    private PreviewEngine? Engine()
    {
        if (!_audio.EnsureOpen())
        {
            Status = _audio.Error ?? "No audio output.";
            return null;
        }

        var engine = _audio.Engine!;
        if (!ReferenceEquals(engine, _subscribed))
        {
            engine.EventRaised += e => _pendingEvents.Enqueue(e);
            _subscribed = engine;
            DeviceText = _audio.DeviceDescription;
        }

        return engine;
    }

    [RelayCommand]
    private Task Play() => IsPaused ? ResumeAsync() : StartAsync(_main.SelectedSoundscape?.Soundscape, restart: false);

    [RelayCommand]
    private void Pause()
    {
        if (!IsPlaying)
        {
            return;
        }

        _audio.Pause();
        IsPaused = true;
        Status = "Paused.";
    }

    [RelayCommand]
    private void Stop()
    {
        _startCts?.Cancel();
        _audio.Engine?.Stop();
        _audio.Pause(); // otherwise the device keeps pulling silent samples, and the mixer clock keeps ticking
        IsPlaying = false;
        IsPaused = false;
        SyncUnderwaterAmbience();
        _timer.Stop();
        Poll();

        // The paused device has not run the stop yet: the snapshot still lists the sounds.
        Spatial.Update(null);
        foreach (var rule in _main.Rules)
        {
            rule.IsActive = false;
            rule.Level = 0;
        }

        ActiveSounds.Clear();
        _activeById.Clear();
        Upcoming.Clear();
        Clock = "0:00.0";
        _lastTime = -1;
        Status = "Stopped.";
    }

    [RelayCommand]
    private Task Restart()
    {
        var target = _main.SelectedSoundscape?.Soundscape;
        _audio.Engine?.Stop();
        return StartAsync(target, restart: true);
    }

    [RelayCommand]
    private void ResetControls()
    {
        Engine()?.ResetControls();
        PitchScale = 1.0;
        _main.RefreshRuleControls();
    }

    [RelayCommand]
    private void TriggerRule(RuleViewModel? rule)
    {
        if (rule?.Rule is RandomRule && IsPlaying)
        {
            Engine()?.TriggerRandom(rule.Rule.Node);
        }
    }

    [RelayCommand]
    private void ClearLog() => Events.Clear();

    private Task ResumeAsync()
    {
        _audio.Resume();
        IsPaused = false;
        Status = "Playing " + PlayingName;
        _timer.Start();
        return Task.CompletedTask;
    }

    /// <summary>Starts (or switches to) a soundscape. Files are decoded in the background first.</summary>
    public async Task StartAsync(Soundscape? soundscape, bool restart, bool fresh = false)
    {
        if (soundscape is null)
        {
            Status = "Select a soundscape first.";
            return;
        }

        var engine = Engine();
        if (engine is null)
        {
            return;
        }

        _startCts?.Cancel();
        var cts = _startCts = new CancellationTokenSource();
        var program = PreviewProgram.Build(soundscape, _main.Library);
        var listener = BuildListener();
        Status = $"Loading sounds for {soundscape.Name}…";
        IReadOnlyList<ClipResult> loaded;
        try
        {
            loaded = await Task.Run(() => engine.Preload(program, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested)
        {
            return;
        }

        if (restart)
        {
            ResetTimeline();
        }

        engine.SetPitchScale(PitchScale);
        if (_main.Audio.Dsp is { } bus)
        {
            bus.Underwater = Underwater;
            bus.WaterPreset = WaterPreset;
            bus.FacingAwayPreset = FacingAway;
        }

        engine.Seed = int.TryParse(Seed, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int seed) ? seed : null;
        engine.Profile = ActiveProfile;
        if (engine.Map != Geometry)
        {
            PushGeometry();
        }

        if (fresh)
        {
            engine.Restart(program, listener);
        }
        else
        {
            engine.Start(program, listener);
        }

        _audio.Resume();
        IsPlaying = true;
        IsPaused = false;
        SyncUnderwaterAmbience();
        PlayingName = soundscape.Name;
        int missing = loaded.Count(r => !r.Ok);
        Status = $"Playing {soundscape.Name} · {listener.Name}{(_map is null && Geometry is not null ? " with drawn walls" : string.Empty)} · {ActiveProfile.Name}" + (missing > 0 ? $" · {missing} file(s) could not be loaded (see log)" : string.Empty);
        _timer.Start();
    }

    /// <summary>Called after an edit: restarts the scheduler with the new rules (the engine keeps matching loops).</summary>
    public void OnScriptEdited()
    {
        Spatial.RefreshRules();
        if (!IsPlaying || !LiveUpdate)
        {
            return;
        }

        _liveTimer?.Stop();
        _liveTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Background, (sender, args) =>
        {
            ((DispatcherTimer)sender!).Stop();
            if (IsPlaying)
            {
                _ = StartAsync(_main.Library.Find(PlayingName) ?? _main.SelectedSoundscape?.Soundscape, restart: false);
            }
        });
        _liveTimer.Start();
    }

    public void OnSelectionChanged(Soundscape? soundscape)
    {
        Spatial.RefreshRules();
        if (_map is not null && soundscape is not null)
        {
            Status = MoveToSoundscape(soundscape.Name)
                ? $"Listener at the env_soundscape of {soundscape.Name} in {MapName}."
                : $"{MapName} has no env_soundscape for {soundscape.Name}; the listener stays where it is.";
        }

        if (!(IsPlaying || IsPaused) || (soundscape is not null && string.Equals(soundscape.Name, PlayingName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        // Follow on: switch like walking into another env_soundscape. Otherwise (or a file, not a soundscape, picked): stop.
        if (FollowSelection && soundscape is not null && !IsPaused)
        {
            _ = StartAsync(soundscape, restart: false);
        }
        else
        {
            Stop();
        }
    }

    /// <summary>
    /// The listener changed (preset, distance, position): start over with the new setup instead of switching soundscapes,
    /// which would let the old sounds fade out and finish next to the new ones. Waits for the value to settle.
    /// </summary>
    private void RestartIfPlaying()
    {
        if (!IsPlaying)
        {
            return;
        }

        // A new distance or direction is applied to the running sounds at once: waiting random sounds keep their timers.
        if (Engine() is { } running && running.UpdateListener(BuildListener()))
        {
            _listenerTimer?.Stop();
            return;
        }

        _listenerTimer?.Stop();
        _listenerTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (sender, args) =>
        {
            ((DispatcherTimer)sender!).Stop();
            if (IsPlaying)
            {
                _ = StartAsync(_main.Library.Find(PlayingName), restart: false, fresh: true);
            }
        });
        _listenerTimer.Start();
    }

    public void SetMuted(KvNode rule, bool muted) => Engine()?.SetMuted(rule, muted);

    public void SetSolo(KvNode rule, bool solo) => Engine()?.SetSolo(rule, solo);

    public void SetLayerGain(KvNode rule, double gain) => Engine()?.SetLayerGain(rule, gain);

    public void SetForcedVariant(KvNode rule, int? index) => Engine()?.SetForcedVariant(rule, index);

    private void ResetTimeline()
    {
        _openSegments.Clear();
        _closedSegments.Clear();
        _lastTime = -1;
    }

    private void Poll()
    {
        while (_pendingEvents.TryDequeue(out var e))
        {
            Events.Insert(0, new EventItem(e));
            if (Events.Count > 300)
            {
                Events.RemoveAt(Events.Count - 1);
            }
        }

        var engine = _audio.Engine;
        if (engine is null)
        {
            return;
        }

        var snap = engine.Snapshot();
        Spatial.Update(snap);
        if (snap.Time < _lastTime)
        {
            ResetTimeline();
        }

        _lastTime = snap.Time;
        GameState = Describe.GameState(snap.Dsp, _audio.HasDspPresets, _audio.Dsp?.Notes ?? Array.Empty<string>());
        Clock = TimeSpan.FromSeconds(snap.Time).ToString(snap.Time >= 3600 ? @"h\:mm\:ss\.f" : @"m\:ss\.f");

        // Active sounds list.
        var seen = new HashSet<int>();
        foreach (var s in snap.Sounds)
        {
            seen.Add(s.VoiceId);
            if (!_activeById.TryGetValue(s.VoiceId, out var item))
            {
                item = new ActiveSoundItem(s.VoiceId);
                _activeById[s.VoiceId] = item;
                ActiveSounds.Add(item);
            }

            item.Wave = s.Wave;
            item.Source = string.Join(" › ", s.Origin.Chain.Count > 1 ? new[] { s.Origin.Soundscape, s.Origin.RuleKey } : new[] { s.Origin.RuleKey }) +
                          (s.Ambient ? " · ambient" : $" · position {s.PositionIndex}");
            item.Details = $"vol {s.EngineVolume:0.00}" + (s.FromLoopRule && Math.Abs(s.TargetVolume - s.EngineVolume) > 0.005 ? $" → {s.TargetVolume:0.00}" : string.Empty) +
                           $" · pitch {s.Pitch}" + (s.Ambient ? string.Empty : $" · {s.SoundLevel} dB") + (s.FileLoops ? " · looped file" : string.Empty) + Describe.Distance(s);
            item.Volume = s.EngineVolume;
            item.Progress = s.Duration > 0 ? (s.PositionSeconds % s.Duration) / s.Duration : 0;
            item.Meter = Math.Min(1, s.Peak);
            item.Brush = s.FromLoopRule ? Palette.Loop : Palette.Random;
            item.Opacity = s.Audible ? 1 : 0.45;

            var lane = s.Origin.Chain[0];
            if (_openSegments.TryGetValue(s.VoiceId, out var seg))
            {
                _openSegments[s.VoiceId] = seg with { End = snap.Time, Volume = s.EngineVolume };
            }
            else
            {
                _openSegments[s.VoiceId] = new TimelineSegment(s.VoiceId, lane, Math.Max(0, snap.Time - s.PositionSeconds), snap.Time,
                    s.FromLoopRule ? Palette.Loop : Palette.Random, s.Wave, s.FromLoopRule, s.EngineVolume);
            }
        }

        foreach (var id in _activeById.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            ActiveSounds.Remove(_activeById[id]);
            _activeById.Remove(id);
        }

        foreach (var id in _openSegments.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _closedSegments.Add(_openSegments[id]);
            _openSegments.Remove(id);
        }

        double window = Timeline.Window;
        _closedSegments.RemoveAll(seg => seg.End < snap.Time - window);

        Upcoming.Clear();
        foreach (var u in snap.Upcoming.OrderBy(u => u.NextPlayTime).Take(12))
        {
            Upcoming.Add($"in {Math.Max(0, u.NextPlayTime - snap.Time):0.0} s · {u.Origin.Soundscape} › {u.Origin.RuleKey} ({u.WaveCount} wave{(u.WaveCount == 1 ? string.Empty : "s")})");
        }

        _main.UpdateRuleActivity(snap);
        Timeline = new TimelineModel
        {
            Now = snap.Time,
            Window = window,
            Lanes = _main.TimelineLanes(),
            Segments = _closedSegments.Concat(_openSegments.Values).ToList(),
            Upcoming = snap.Upcoming.Select(u => new TimelineMarker(u.Origin.Chain[0], u.NextPlayTime, Palette.Random)).ToList(),
        };
    }

    public void Dispose()
    {
        _timer.Stop();
        _startCts?.Cancel();
    }
}

public sealed class EventItem
{
    public EventItem(PreviewEvent e)
    {
        Time = TimeSpan.FromSeconds(e.Time).ToString(@"m\:ss\.f");
        Kind = e.Kind.ToString();
        Message = e.Message;
        Brush = e.Kind switch
        {
            PreviewEventKind.MissingFile or PreviewEventKind.UnknownSoundscape or PreviewEventKind.RecursionLimit or PreviewEventKind.EmitRejected => Palette.Error,
            PreviewEventKind.NotPlayed or PreviewEventKind.PositionUnavailable or PreviewEventKind.PitchZero or PreviewEventKind.NotSimulated => Palette.Warning,
            PreviewEventKind.DspChanged or PreviewEventKind.SoundMixerChanged => Palette.Nested,
            PreviewEventKind.RandomPlayed => Palette.Random,
            PreviewEventKind.LoopStarted or PreviewEventKind.LoopReused or PreviewEventKind.LoopRestarted => Palette.Loop,
            _ => Palette.Muted,
        };
    }

    public string Time { get; }

    public string Kind { get; }

    public string Message { get; }

    public IBrush Brush { get; }
}
