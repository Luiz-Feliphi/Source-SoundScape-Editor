using System.Collections.ObjectModel;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Preview;
using SoundscapeTool.SourceFs;
using SoundscapeTool.SourceFs.Installations;
using SoundscapeTool.SourceFs.Maps;

namespace SoundscapeTool.App.ViewModels;

/// <summary>A wall drawn on the map (its two ends), or a roof (two opposite corners).</summary>
public sealed class SpatialWall
{
    public const double Thickness = 16;

    /// <summary>Walls snap to this many units.</summary>
    public const double Grid = 16;

    public double X1 { get; set; }

    public double Y1 { get; set; }

    public double X2 { get; set; }

    public double Y2 { get; set; }

    public bool IsRoof { get; init; }
}

/// <summary>
/// The drawn walls: turned into brushes, they are traced by the same <see cref="MapAcoustics"/> a loaded map is, so occlusion, the
/// <c>dsp_spatial</c> delays and the <c>dsp 1</c> automatic room follow the listener around them. Kept in the settings, not in the script.
/// </summary>
public sealed partial class SpatialPreviewViewModel
{
    private const double EyeHeight = 64;

    private string? _surfacesGame;
    private SurfaceAcoustics? _surfaces;

    public ObservableCollection<SpatialWall> Walls { get; } = new();

    [ObservableProperty]
    private SpatialWall? _selectedWall;

    /// <summary>The Wall tool is on: a drag on the map draws a wall.</summary>
    [ObservableProperty]
    private bool _drawWall;

    /// <summary>The Room tool is on: a drag on the map draws four walls and a roof.</summary>
    [ObservableProperty]
    private bool _drawRoom;

    /// <summary>The Erase tool is on: a click on a wall or roof removes it.</summary>
    [ObservableProperty]
    private bool _eraseWalls;

    /// <summary>With walls drawn, play with <c>dsp_room 1</c> whatever the soundscape sets.</summary>
    [ObservableProperty]
    private bool _automaticRoom = true;

    /// <summary>With <see cref="AutomaticRoom"/>, the soundscape's own <c>dsp</c> plays under the open sky and the walls' reverb under roofs.</summary>
    [ObservableProperty]
    private bool _ownDspOutdoors = true;

    /// <summary>More responsive than the engine: see <see cref="MapAcoustics.Detailed"/>.</summary>
    [ObservableProperty]
    private bool _detailedRooms = true;

    [ObservableProperty]
    private string _surface = "concrete";

    /// <summary>Floor to roof, in units.</summary>
    [ObservableProperty]
    private double _wallHeight = 160;

    /// <summary>Surface property names of the Half-Life 2 surfaceproperties.txt.</summary>
    public IReadOnlyList<string> Surfaces { get; } = new[] { "concrete", "brick", "plaster", "wood", "metal", "tile", "glass", "carpet", "dirt", "grass" };

    public bool IsDrawing => DrawWall || DrawRoom;

    /// <summary>The geometry of the drawn walls, or null when there are none.</summary>
    public MapAcoustics? Acoustics { get; private set; }

    /// <summary>The room the detector hears around the listener, or why it hears none.</summary>
    public string RoomText
    {
        get
        {
            if (Acoustics is not { } acoustics)
            {
                return "Draw a room or a wall, press Play and walk: the walls block sounds and the reverb follows the room you are in.";
            }

            if (_preview.HasMap)
            {
                return $"The map {_preview.MapName} is loaded: it is used instead of the drawn walls (unload it to hear them).";
            }

            if (!IsActive)
            {
                return "The walls are heard with the Spatial map listener: press Use in preview.";
            }

            if (!_main.Audio.HasDspPresets)
            {
                return "The walls block sounds, but no reverb is heard: the active game has no dsp_presets.txt.";
            }

            if (!_preview.IsPlaying || _main.Audio.Dsp is not { } bus)
            {
                return "Press Play to measure the room around the listener.";
            }

            return !bus.AutomaticEnabled ? $"Reverb: the soundscape's own dsp {bus.Cvars.Room} (the walls only block sounds)."
                : acoustics.LastRoom is { } room ? $"Room: {room} (preset {bus.AutomaticPreset})" : "Measuring the room…";
        }
    }

    partial void OnDrawWallChanged(bool value)
    {
        DrawRoom &= !value;
        EraseWalls &= !value;
    }

    partial void OnDrawRoomChanged(bool value)
    {
        DrawWall &= !value;
        EraseWalls &= !value;
    }

    partial void OnEraseWallsChanged(bool value)
    {
        DrawWall &= !value;
        DrawRoom &= !value;
    }

    partial void OnSelectedWallChanged(SpatialWall? value) => Changed?.Invoke();

    partial void OnSurfaceChanged(string value) => RebuildWalls();

    partial void OnWallHeightChanged(double value) => RebuildWalls();

    partial void OnDetailedRoomsChanged(bool value) => RebuildWalls();

    partial void OnAutomaticRoomChanged(bool value) => OnReverbChanged();

    partial void OnOwnDspOutdoorsChanged(bool value) => OnReverbChanged();

    private void OnReverbChanged()
    {
        _preview.PushGeometry();
        SaveWalls();
    }

    /// <summary>Ends a drag of the Wall or Room tool between two points of the map (a click without a drag draws nothing).</summary>
    public void FinishDrawing(double x1, double y1, double x2, double y2)
    {
        if (DrawRoom && x1 != x2 && y1 != y2)
        {
            Walls.Add(new SpatialWall { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, IsRoof = true });
            Walls.Add(new SpatialWall { X1 = x1, Y1 = y1, X2 = x2, Y2 = y1 });
            Walls.Add(new SpatialWall { X1 = x2, Y1 = y1, X2 = x2, Y2 = y2 });
            Walls.Add(new SpatialWall { X1 = x2, Y1 = y2, X2 = x1, Y2 = y2 });
            Walls.Add(new SpatialWall { X1 = x1, Y1 = y2, X2 = x1, Y2 = y1 });
        }
        else if (DrawWall && (x1 != x2 || y1 != y2))
        {
            SelectedWall = new SpatialWall { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };
            Walls.Add(SelectedWall);
        }

        RebuildWalls();
    }

    [RelayCommand]
    private void RemoveWall()
    {
        if (SelectedWall is { } wall)
        {
            Walls.Remove(wall);
            SelectedWall = null;
            RebuildWalls();
        }
    }

    [RelayCommand]
    private void ClearWalls()
    {
        Walls.Clear();
        SelectedWall = null;
        RebuildWalls();
    }

    /// <summary>The walls changed: saves them and rebuilds.</summary>
    public void RebuildWalls()
    {
        SaveWalls();
        BuildWalls();
    }

    private void SaveWalls()
    {
        _main.Settings.SpatialWalls = new WallLayout(Walls.Select(w => new WallLine(w.X1, w.Y1, w.X2, w.Y2, w.IsRoof)).ToList(),
            Surface, WallHeight, AutomaticRoom, OwnDspOutdoors, DetailedRooms);
        _main.Settings.Save();
    }

    /// <summary>The walls of the last run. The settings file may have been edited by hand: what makes no sense is left out.</summary>
    private void RestoreWalls()
    {
        if (_main.Settings.SpatialWalls is not { } saved)
        {
            return;
        }

        // Straight into the fields: setting the properties would rebuild and save once for each.
#pragma warning disable MVVMTK0034
        _surface = saved.Surface is { } surface && Surfaces.Contains(surface) ? surface : _surface;
        _wallHeight = Math.Clamp(saved.Height, 96, 1024);
        _automaticRoom = saved.AutomaticRoom;
        _ownDspOutdoors = saved.OwnDspOutdoors;
        _detailedRooms = saved.DetailedRooms;
#pragma warning restore MVVMTK0034
        const double far = 16384;
        foreach (var w in (saved.Walls ?? Array.Empty<WallLine>()).Where(w => w is not null).Take(1000))
        {
            if (new[] { w.X1, w.Y1, w.X2, w.Y2 }.All(v => Math.Abs(v) <= far))
            {
                Walls.Add(new SpatialWall { X1 = w.X1, Y1 = w.Y1, X2 = w.X2, Y2 = w.Y2, IsRoof = w.IsRoof });
            }
        }

        BuildWalls();
    }

    /// <summary>The active game may have changed: its surfaces are read when walls are drawn.</summary>
    public void OnGameChanged()
    {
        if (Acoustics is not null)
        {
            LoadSurfaces();
        }
    }

    /// <summary>New brushes for the preview (the detector measures the room again).</summary>
    private void BuildWalls()
    {
        if (Walls.Count == 0 && Acoustics is null)
        {
            Changed?.Invoke();
            return;
        }

        LoadSurfaces();
        Acoustics = Walls.Count == 0 ? null : new MapAcoustics(BspMap.FromBoxes(Brushes().ToList()), "drawn walls", _surfaces) { Detailed = DetailedRooms };
        _preview.PushGeometry();
        Recompute();
    }

    private IEnumerable<BoxBrush> Brushes()
    {
        float floor = (float)(_preview.ListenerZ - EyeHeight);
        float top = floor + (float)WallHeight;
        const float slab = (float)SpatialWall.Thickness;
        const float far = 16384; // half the size of a Source map
        yield return new BoxBrush(new(-far, 0), new(far, 0), 2 * far, floor - slab, floor, Surface);
        foreach (var w in Walls)
        {
            if (w.IsRoof)
            {
                // Out to the outer faces of the walls it was drawn with.
                float x1 = (float)Math.Min(w.X1, w.X2) - (slab / 2);
                float x2 = (float)Math.Max(w.X1, w.X2) + (slab / 2);
                float y = (float)((w.Y1 + w.Y2) / 2);
                yield return new BoxBrush(new(x1, y), new(x2, y), (float)Math.Abs(w.Y2 - w.Y1) + slab, top, top + slab, Surface);
            }
            else
            {
                yield return new BoxBrush(new((float)w.X1, (float)w.Y1), new((float)w.X2, (float)w.Y2), slab, floor, top + slab, Surface);
            }
        }
    }

    /// <summary>Reads the active game's surface reflectivities in the background (once per game), then rebuilds with them.</summary>
    private async void LoadSurfaces()
    {
        var game = _main.Game.Active;
        if (game?.Id == _surfacesGame)
        {
            return;
        }

        _surfacesGame = game?.Id;
        _surfaces = null;
        if (game is null)
        {
            return;
        }

        SurfaceAcoustics surfaces;
        try
        {
            surfaces = await Task.Run(() => ReadSurfaces(game));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return; // every surface keeps the engine's fallback reflectivity
        }

        if (_surfacesGame == game.Id)
        {
            _surfaces = surfaces;
            BuildWalls();
        }
    }

    private SurfaceAcoustics ReadSurfaces(GameInstallation game)
    {
        using var fs = GameFileSystem.FromGameInfo(game.LoadGameInfo());
        string? Read(string path)
        {
            // A wall's "material" is the surface property itself.
            if (path.StartsWith("materials/", StringComparison.Ordinal))
            {
                return $"wall {{ \"$surfaceprop\" \"{Path.GetFileNameWithoutExtension(path)}\" }}";
            }

            if (fs.Find(path) is not { } file)
            {
                return null;
            }

            using var reader = new StreamReader(file.Open());
            return reader.ReadToEnd();
        }

        var surfaces = new SurfaceAcoustics(Read, SurfaceProperties.Load(Read));
        foreach (string surface in Surfaces)
        {
            surfaces.Reflectivity(surface); // cached now: the audio thread must not read files
        }

        return surfaces;
    }

    /// <summary>The walls between the listener and an emitter, as the engine's obscured gain in dB.</summary>
    private double WallLoss(SpatialEmitter e)
    {
        if (Acoustics is not { } acoustics || _preview.HasMap || e.Zone == AudibleZone.Everywhere)
        {
            return 0;
        }

        double gain = acoustics.ObscuredGain(new ObscureState(), At(ListenerX, ListenerY), At(e.X, e.Y), EngineSpatializer.EffectiveLevel(e.SoundLevel), looping: true, frameTime: 0);
        return 20 * Math.Log10(gain);
    }

    /// <summary>A drawn wall stops a step (a listener dropped inside a wall may walk out).</summary>
    private bool Blocked(double dx, double dy)
    {
        double length = Math.Sqrt((dx * dx) + (dy * dy));
        if (Acoustics is not { } acoustics || _preview.HasMap || length < 0.01)
        {
            return false;
        }

        const double bodyRadius = 16; // half the player hull
        double reach = (length + bodyRadius) / length;
        var tr = acoustics.Map.Trace(At(ListenerX, ListenerY), At(ListenerX + (dx * reach), ListenerY + (dy * reach)));
        return tr.DidHit && !tr.StartSolid;
    }

    private Vector3 At(double x, double y) => new((float)x, (float)y, (float)_preview.ListenerZ);
}
