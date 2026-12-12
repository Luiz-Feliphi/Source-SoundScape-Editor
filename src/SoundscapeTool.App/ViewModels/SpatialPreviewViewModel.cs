using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Preview;

namespace SoundscapeTool.App.ViewModels;

/// <summary>How loud the engine makes a sound at a distance, by the gain the ported <c>SND_GetGainFromMult</c> gives.</summary>
public enum AudibleZone
{
    /// <summary>Within 6 dB of full level.</summary>
    Near,

    /// <summary>−6 to −20 dB.</summary>
    Medium,

    /// <summary>−20 dB down to <c>snd_gain_min</c> (−40 dB), where the engine's linear fade-out starts.</summary>
    Far,

    /// <summary>Below <c>snd_gain_min</c>: the engine fades it to its 0.1 % floor.</summary>
    Beyond,

    /// <summary>Sound level 0: no distance attenuation at all.</summary>
    Everywhere,
}

/// <summary>A rule of the selected soundscape that plays at an emitter's position; its sound level can be edited here.</summary>
public sealed partial class SpatialRuleItem : ObservableObject
{
    private readonly MainViewModel _main;

    public SpatialRuleItem(MainViewModel main, SoundRule rule)
    {
        _main = main;
        Rule = rule;
    }

    public SoundRule Rule { get; }

    public string Title => $"{Rule.Key} · " + (Rule is LoopingRule l ? l.Wave ?? "(no wave)" : Rule is RandomRule r ? $"{r.Waves.Count} wave(s)" : string.Empty);

    public string LevelInfo
    {
        get
        {
            var level = Rule.EffectiveSoundLevel;
            return level.IsFixed ? $"{level.Start:0} dB" : $"{level.Min:0}–{level.Max:0} dB";
        }
    }

    /// <summary>The rule's <c>soundlevel</c> as written (number, range or SNDLVL_ name); setting it edits the script (with undo).</summary>
    public string SoundLevel
    {
        get => Rule.SoundLevel ?? string.Empty;
        set
        {
            string? v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (v != Rule.SoundLevel)
            {
                _main.Edit("Sound level", () => Rule.SoundLevel = v);
                OnPropertyChanged();
                OnPropertyChanged(nameof(LevelInfo));
            }
        }
    }
}

/// <summary>One <c>positionN</c> of the soundscape placed on the map: a point in the world the engine plays position N sounds from.</summary>
public sealed partial class SpatialEmitter : ObservableObject
{
    [ObservableProperty]
    private double _x;

    [ObservableProperty]
    private double _y;

    [ObservableProperty]
    private bool _enabled = true;

    public SpatialEmitter(int index, double x, double y)
    {
        Index = index;
        _x = x;
        _y = y;
    }

    public int Index { get; }

    public string Name => $"position{Index}";

    public ObservableCollection<SpatialRuleItem> Rules { get; } = new();

    // Filled in by SpatialPreviewViewModel.Recompute.
    public double Distance { get; set; }

    public double Azimuth { get; set; }

    /// <summary>The sound level the rings and readouts use: the rules' (highest) level here, or the chosen display level.</summary>
    public int SoundLevel { get; set; } = 75;

    public double GainDb { get; set; }

    /// <summary>What the drawn walls take off this sound (0 = nothing in the way), in dB.</summary>
    public double WallDb { get; set; }

    public double Left { get; set; }

    public double Right { get; set; }

    public AudibleZone Zone { get; set; }

    public int Playing { get; set; }

    public string Readout { get; set; } = string.Empty;
}

/// <summary>A sound the engine places at a world point (<c>origin</c>, Garry's Mod), shown where it is.</summary>
public sealed record WorldMarker(Vector3 Point, string Wave, double DistanceGain);

/// <summary>
/// The Spatial Preview: a top-down map of the listener and the soundscape's eight positions. Moving either feeds the Soundscape
/// Preview's listener (the "Spatial map" listener setup), so the running preview is heard from there. Distance and direction go
/// through the same ported engine functions the preview uses (<see cref="EngineSpatializer"/>); nothing here is a separate model.
/// </summary>
public sealed partial class SpatialPreviewViewModel : ObservableObject
{
    public const double DefaultRadius = 256;

    private readonly MainViewModel _main;
    private readonly PreviewViewModel _preview;

    [ObservableProperty]
    private SpatialEmitter? _selectedEmitter;

    /// <summary>Keeps the listener in the middle of the map.</summary>
    [ObservableProperty]
    private bool _follow = true;

    /// <summary>Sound level for positions with no rule (and the default of the rings).</summary>
    [ObservableProperty]
    private double _displayLevel = 75;

    /// <summary>World units per pixel at the current zoom.</summary>
    [ObservableProperty]
    private double _unitsPerPixel = 2;

    public SpatialPreviewViewModel(MainViewModel main, PreviewViewModel preview)
    {
        _main = main;
        _preview = preview;
        for (int i = 0; i < ListenerSetup.MaxPositions; i++)
        {
            Emitters.Add(NewEmitter(i));
        }

        _selectedEmitter = Emitters[0];
        _preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PreviewViewModel.ListenerX) or nameof(PreviewViewModel.ListenerY) or nameof(PreviewViewModel.ListenerYaw))
            {
                Recompute();
            }
            else if (e.PropertyName is nameof(PreviewViewModel.ListenerZ) && Acoustics is not null)
            {
                BuildWalls(); // the floor lies under the listener
            }
        };
        RestoreWalls();
        Recompute();
    }

    public ObservableCollection<SpatialEmitter> Emitters { get; } = new();

    public IReadOnlyList<WorldMarker> WorldMarkers { get; private set; } = Array.Empty<WorldMarker>();

    /// <summary>Something on the map changed: the control redraws.</summary>
    public event Action? Changed;

    public double ListenerX => _preview.ListenerX;

    public double ListenerY => _preview.ListenerY;

    public double ListenerYaw => _preview.ListenerYaw;

    /// <summary>True when the Soundscape Preview uses this map as its listener.</summary>
    public bool IsActive => _preview.SelectedPreset.Id == PreviewViewModel.SpatialPresetId;

    public string ListenerText => string.Create(CultureInfo.InvariantCulture,
        $"Listener ({ListenerX:0}, {ListenerY:0}) · facing {ListenerYaw:0}°");

    public string SelectedText => SelectedEmitter is { } e ? e.Readout : "Click an emitter to inspect it.";

    public string EngineNote =>
        "Gain by distance and left/right panning come from the engine port (SND_GetGainFromMult, SpatializeChannel), the same the preview " +
        "plays with. Drawn walls are traced like a map's brushes: occlusion (SND_GetGainObscured) and the dsp 1 automatic room " +
        "(DAS_CheckNewRoomDSP). Like the engine, sound does not bend around corners. Height is flat (Z of the listener is kept).";

    private static SpatialEmitter NewEmitter(int i)
    {
        double angle = i * Math.PI / 4;
        return new SpatialEmitter(i, Math.Round(DefaultRadius * Math.Cos(angle)), Math.Round(DefaultRadius * Math.Sin(angle)));
    }

    // ---------------------------------------------------------------- engine numbers

    /// <summary>The engine's gain for <paramref name="soundLevel"/> at <paramref name="distance"/> units, in dB.</summary>
    public static double GainDb(int soundLevel, double distance) => 20 * Math.Log10(Math.Max(1e-6, EngineSpatializer.Gain(soundLevel, distance)));

    public static AudibleZone ZoneOf(int soundLevel, double distance)
    {
        if (EngineSpatializer.DistMult(EngineSpatializer.EffectiveLevel(soundLevel)) == 0)
        {
            return AudibleZone.Everywhere;
        }

        double db = GainDb(soundLevel, distance);
        return db >= -6 ? AudibleZone.Near : db >= -20 ? AudibleZone.Medium : db >= -40 ? AudibleZone.Far : AudibleZone.Beyond;
    }

    /// <summary>
    /// The distance at which the engine's gain for <paramref name="soundLevel"/> falls to <paramref name="db"/> (bisection on the
    /// ported gain function, which falls with distance). Infinity when it never does (sound level 0).
    /// </summary>
    public static double RadiusFor(int soundLevel, double db)
    {
        double target = Math.Pow(10, db / 20);
        if (EngineSpatializer.DistMult(EngineSpatializer.EffectiveLevel(soundLevel)) == 0)
        {
            return double.PositiveInfinity;
        }

        double lo = 0, hi = 1_000_000;
        if (EngineSpatializer.Gain(soundLevel, hi) > target)
        {
            return double.PositiveInfinity;
        }

        for (int i = 0; i < 60; i++)
        {
            double mid = (lo + hi) / 2;
            if (EngineSpatializer.Gain(soundLevel, mid) > target)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return (lo + hi) / 2;
    }

    /// <summary>Distance and direction of every emitter from the listener, and what the engine makes of them.</summary>
    public void Recompute()
    {
        var listener = ListenerSetup.NoPositions().At(new Vector3((float)ListenerX, (float)ListenerY, (float)_preview.ListenerZ), ListenerYaw);
        foreach (var e in Emitters)
        {
            var place = listener.Place(new Vector3((float)e.X, (float)e.Y, (float)_preview.ListenerZ));
            e.Distance = place.Distance;
            e.Azimuth = place.Azimuth;
            e.SoundLevel = e.Rules.Count > 0 ? e.Rules.Max(r => (int)Math.Round(r.Rule.EffectiveSoundLevel.Max)) : (int)DisplayLevel;
            e.GainDb = GainDb(e.SoundLevel, e.Distance);
            (float l, float r) = EngineSpatializer.Compute(1, e.SoundLevel, e.Distance, e.Azimuth, fromPlayer: false, omni: false);
            e.Left = l;
            e.Right = r;
            e.Zone = ZoneOf(e.SoundLevel, e.Distance);
            e.WallDb = WallLoss(e);
            string side = Math.Abs(e.Azimuth) < 15 ? "in front" : Math.Abs(e.Azimuth) > 165 ? "behind" : e.Azimuth > 0 ? $"{e.Azimuth:0}° right" : $"{-e.Azimuth:0}° left";
            string where = FormattableString.Invariant($"{e.Name}{(e.Enabled ? string.Empty : " (unset in the map)")} at ({e.X:0}, {e.Y:0}) · {e.Distance:0} u ({e.Distance / 39.37:0.#} m), {side}");
            string level = FormattableString.Invariant($"level {e.SoundLevel} dB{(e.Rules.Count == 0 ? " (display level: no rule uses this position)" : string.Empty)}");
            string gain = e.Zone == AudibleZone.Everywhere ? "no attenuation (sound level 0)"
                : FormattableString.Invariant($"distance gain {e.GainDb:0.#} dB ({e.Zone.ToString().ToLowerInvariant()})");
            string pan = FormattableString.Invariant($"L {e.Left:0.00} / R {e.Right:0.00}") + (e.Playing > 0 ? $" · {e.Playing} playing" : string.Empty);
            string walls = e.WallDb < -0.01 ? FormattableString.Invariant($" · walls {e.WallDb:0.#} dB") : string.Empty;
            e.Readout = $"{where} · {level} · {gain}{walls} · {pan}";
        }

        OnPropertyChanged(nameof(ListenerText));
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(ListenerX));
        OnPropertyChanged(nameof(ListenerY));
        OnPropertyChanged(nameof(ListenerYaw));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(RoomText));
        Changed?.Invoke();
    }

    /// <summary>The listener's positions as the engine's eight position slots, for the "Spatial map" listener setup.</summary>
    public IEnumerable<PositionSlot> Slots()
    {
        var listener = ListenerSetup.NoPositions().At(new Vector3((float)ListenerX, (float)ListenerY, (float)_preview.ListenerZ), ListenerYaw);
        return Emitters.Select(e => e.Enabled
            ? listener.Place(new Vector3((float)e.X, (float)e.Y, (float)_preview.ListenerZ))
            : default);
    }

    // ---------------------------------------------------------------- the selected soundscape and the running preview

    /// <summary>Which rules of the selected soundscape play at each position (only top-level rules; nested soundscapes are not followed).</summary>
    public void RefreshRules()
    {
        foreach (var e in Emitters)
        {
            e.Rules.Clear();
        }

        if (_main.SelectedSoundscape?.Soundscape is { } soundscape)
        {
            foreach (var rule in soundscape.Rules.OfType<SoundRule>())
            {
                if (rule.Position is { } p && int.TryParse(p.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                    && index >= 0 && index < Emitters.Count)
                {
                    Emitters[index].Rules.Add(new SpatialRuleItem(_main, rule));
                }
            }
        }

        Recompute();
    }

    /// <summary>The preview's latest state: what plays at each position, and world-point sounds.</summary>
    public void Update(PreviewSnapshot? snapshot)
    {
        foreach (var e in Emitters)
        {
            e.Playing = snapshot?.Sounds.Count(s => !s.Ambient && s.PositionIndex == e.Index) ?? 0;
        }

        WorldMarkers = snapshot?.Sounds.Where(s => s.WorldPoint is not null).Select(s => new WorldMarker(s.WorldPoint!.Value, s.Wave, s.DistanceGain)).ToList()
            ?? (IReadOnlyList<WorldMarker>)Array.Empty<WorldMarker>();
        Recompute();
    }

    // ---------------------------------------------------------------- moving things (every change reaches the preview)

    public void SetListener(double x, double y)
    {
        _preview.ListenerX = Math.Round(x);
        _preview.ListenerY = Math.Round(y);
    }

    /// <summary>Walks relative to the facing direction (W/S forward/back, A/D strafe).</summary>
    public void Walk(double forward, double right)
    {
        double yaw = ListenerYaw * Math.PI / 180;
        double dx = (forward * Math.Cos(yaw)) + (right * Math.Sin(yaw));
        double dy = (forward * Math.Sin(yaw)) - (right * Math.Cos(yaw));

        // The step really taken, which is whole units: rounded after the test below, it could end inside a wall walked along.
        dx = Math.Round(ListenerX + dx) - ListenerX;
        dy = Math.Round(ListenerY + dy) - ListenerY;
        if (Blocked(dx, dy))
        {
            // Slide along the wall.
            if (!Blocked(dx, 0))
            {
                dy = 0;
            }
            else if (!Blocked(0, dy))
            {
                dx = 0;
            }
            else
            {
                return;
            }
        }

        SetListener(ListenerX + dx, ListenerY + dy);
    }

    public void Turn(double degrees) => _preview.ListenerYaw = Normalize(ListenerYaw + degrees);

    public void FaceTowards(double x, double y) =>
        _preview.ListenerYaw = Normalize(Math.Round(Math.Atan2(y - ListenerY, x - ListenerX) * 180 / Math.PI));

    public void MoveEmitter(SpatialEmitter emitter, double x, double y)
    {
        emitter.X = Math.Round(x);
        emitter.Y = Math.Round(y);
        LayoutChanged();
    }

    partial void OnSelectedEmitterChanged(SpatialEmitter? value) => OnPropertyChanged(nameof(SelectedText));

    partial void OnDisplayLevelChanged(double value) => Recompute();

    partial void OnUnitsPerPixelChanged(double value) => Changed?.Invoke();

    partial void OnFollowChanged(bool value) => Changed?.Invoke();

    /// <summary>Use this map as the Soundscape Preview's listener (switches its listener setup to "Spatial map").</summary>
    [RelayCommand]
    private void UseInPreview()
    {
        _preview.SelectedPreset = _preview.Presets.First(p => p.Id == PreviewViewModel.SpatialPresetId);
        Recompute();
    }

    [RelayCommand]
    private void ToggleEmitter(SpatialEmitter? emitter)
    {
        if (emitter is not null)
        {
            emitter.Enabled = !emitter.Enabled;
            LayoutChanged(layout: true);
        }
    }

    [RelayCommand]
    private void ResetListener()
    {
        SetListener(0, 0);
        _preview.ListenerYaw = 0;
    }

    [RelayCommand]
    private void ResetEmitters()
    {
        foreach (var e in Emitters)
        {
            var d = NewEmitter(e.Index);
            e.X = d.X;
            e.Y = d.Y;
            e.Enabled = true;
        }

        LayoutChanged(layout: true);
    }

    /// <summary>Puts the selected emitter at a distance straight ahead of the listener.</summary>
    [RelayCommand]
    private void PlaceAhead(string? distance)
    {
        if (SelectedEmitter is { } e && double.TryParse(distance, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
        {
            double yaw = ListenerYaw * Math.PI / 180;
            MoveEmitter(e, ListenerX + (d * Math.Cos(yaw)), ListenerY + (d * Math.Sin(yaw)));
        }
    }

    [RelayCommand]
    private void ZoomIn() => UnitsPerPixel = Math.Max(0.1, UnitsPerPixel / 1.4);

    [RelayCommand]
    private void ZoomOut() => UnitsPerPixel = Math.Min(200, UnitsPerPixel * 1.4);

    private void LayoutChanged(bool layout = false)
    {
        Recompute();
        _preview.OnSpatialMapChanged(layout);
    }

    private static double Normalize(double degrees)
    {
        degrees %= 360;
        return degrees > 180 ? degrees - 360 : degrees <= -180 ? degrees + 360 : degrees;
    }
}
