using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SoundscapeTool.App.Controls;
using SoundscapeTool.App.Services;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.App.Views;
using SoundscapeTool.Audio.Mixing;
using SoundscapeTool.Preview;
using SoundscapeTool.SourceFs.Installations;

namespace SoundscapeTool.App.Tests;

/// <summary>Regressions of the drawn walls and of Stop. No test here opens the audio device.</summary>
public sealed class SpatialWallBugTests
{
    private static MainViewModel NewSession(params string[] files)
    {
        var vm = new MainViewModel(new FakeDialogs());
        vm.Initialize(files, detectGames: false);
        vm.Preview.MasterVolume = 0;
        vm.Preview.Spatial.ClearWallsCommand.Execute(null); // walls are saved: another test may have left some
        return vm;
    }

    /// <summary>A preview engine whose blocks the test mixes itself, in place of the audio device's.</summary>
    private static (PreviewEngine Engine, Action Mix) FakeDevice(MainViewModel vm)
    {
        byte[] wave = File.ReadAllBytes(AudioEditor2Tests.WriteWave(Path.Combine(AudioEditor2Tests.TempFolder(), "a.wav"), 44100));
        var mixer = new Mixer(44100);
        var engine = new PreviewEngine(mixer, new ClipCache(_ => wave), seed: 1);
        typeof(AudioService).GetProperty(nameof(AudioService.Engine))!.SetValue(vm.Audio, engine);
        var buffer = new float[Mixer.BlockFrames * 2];
        return (engine, () =>
        {
            for (int i = 0; i < 20; i++)
            {
                mixer.Read(buffer, 0, buffer.Length);
            }
        });
    }

    /// <summary>The Spatial map window with the listener in the middle, one selected wall and the mouse.</summary>
    private sealed class MapRig : IDisposable
    {
        private readonly SpatialPreviewWindow _window;
        private readonly SpatialMapControl _control;
        private IPointer? _pointer;

        public MapRig(bool room = false)
        {
            Vm = NewSession();
            Map.ResetListenerCommand.Execute(null);
            Map.UnitsPerPixel = 2;
            Map.Follow = true;
            Map.DrawWall = !room;
            Map.DrawRoom = room;
            Map.FinishDrawing(-128, 64, 128, 160);
            Map.DrawWall = Map.DrawRoom = false;
            Map.SelectedWall = Map.Walls[0]; // the wall, or the room's roof

            _window = new SpatialPreviewWindow { DataContext = Map };
            _window.Show();
            Dispatcher.UIThread.RunJobs();
            _control = _window.FindControl<SpatialMapControl>("MapControl")!;
            _window.AddHandler(InputElement.PointerPressedEvent, (_, e) => _pointer = e.Pointer, RoutingStrategies.Tunnel);
        }

        public MainViewModel Vm { get; }

        public SpatialPreviewViewModel Map => Vm.Preview.Spatial;

        public SpatialWall Wall => Map.Walls[0];

        public (double, double, double, double) Ends => (Wall.X1, Wall.Y1, Wall.X2, Wall.Y2);

        public (double, double, double, double) SavedEnds => Vm.Settings.SpatialWalls!.Walls![0] is var w ? (w.X1, w.Y1, w.X2, w.Y2) : default;

        private Point At(double x, double y) =>
            _control.TranslatePoint(new Point((_control.Bounds.Width / 2) + (x / 2), (_control.Bounds.Height / 2) - (y / 2)), _window)!.Value;

        public void Press(double x, double y) => _window.MouseDown(At(x, y), MouseButton.Left);

        public void Move(double x, double y) => _window.MouseMove(At(x, y));

        public void Release(double x, double y) => _window.MouseUp(At(x, y), MouseButton.Left);

        /// <summary>What Alt+Tab does: the window loses the mouse while the button is down.</summary>
        public void LoseMouse()
        {
            Assert.NotNull(_pointer?.Captured);
            _pointer!.Capture(null);
        }

        public void Dispose()
        {
            Map.ClearWallsCommand.Execute(null);
            _window.Close();
            Vm.Dispose();
        }
    }

    // ---------------------------------------------------------------- bug 3: Stop

    private const string Script = """
        "wall.bugs"
        {
            "playlooping" { "volume" "1" "position" "0" "wave" "a.wav" }
        }
        """;

    private static MainViewModel NewScriptSession()
    {
        string path = Path.Combine(AudioEditor2Tests.TempFolder(), "soundscapes_bugs.txt");
        File.WriteAllText(path, Script);
        return NewSession(path);
    }

    [AvaloniaFact]
    public void The_Erase_tool_removes_each_wall_clicked_and_only_that_one()
    {
        using var rig = new MapRig(room: true); // roof, then four walls: y 64 to 160, x -128 to 128
        var map = rig.Map;
        map.SelectedWall = null;
        map.DrawWall = true;
        map.EraseWalls = true;
        Assert.False(map.DrawWall);

        rig.Press(0, 0); // the floor outside the room
        rig.Release(0, 0);
        Assert.Equal(5, map.Walls.Count);

        rig.Press(0, 64); // the bottom wall
        rig.Release(0, 64);
        Assert.Equal(4, map.Walls.Count);
        Assert.DoesNotContain(map.Walls, w => !w.IsRoof && w.Y1 == 64 && w.Y2 == 64);
        Assert.Equal(4, rig.Vm.Settings.SpatialWalls!.Walls!.Count);

        rig.Press(0, 112); // inside: the roof
        rig.Release(0, 112);
        Assert.Equal(3, map.Walls.Count);
        Assert.DoesNotContain(map.Walls, w => w.IsRoof);

        map.EraseWalls = false;
        rig.Press(-128, 112); // tool off: a click selects
        rig.Release(-128, 112);
        Assert.Equal(3, map.Walls.Count);
        Assert.NotNull(map.SelectedWall);
    }

    [AvaloniaFact]
    public void Stop_puts_out_the_lights_of_the_rules_and_of_the_emitters()
    {
        using var vm = NewScriptSession();
        var (engine, mix) = FakeDevice(vm);
        var program = PreviewProgram.Build(vm.SelectedSoundscape!.Soundscape, vm.Library);
        engine.Preload(program);
        engine.Start(program, ListenerSetup.AllPositions(128));
        mix();
        vm.Preview.IsPlaying = true;
        vm.Preview.Spatial.Update(engine.Snapshot());
        vm.UpdateRuleActivity(engine.Snapshot());
        Assert.True(vm.Rules[0].IsActive);
        Assert.Equal(1, vm.Preview.Spatial.Emitters[0].Playing);

        vm.Preview.StopCommand.Execute(null);

        Assert.NotEmpty(engine.Snapshot().Sounds); // the device is paused: its last state still lists the sound
        Assert.False(vm.Rules[0].IsActive);
        Assert.Equal(0, vm.Rules[0].Level);
        Assert.All(vm.Preview.Spatial.Emitters, e => Assert.Equal(0, e.Playing));
        Assert.Empty(vm.Preview.Spatial.WorldMarkers);
        Assert.Empty(vm.Preview.ActiveSounds);
    }

    [AvaloniaFact]
    public async Task Stop_right_after_an_edit_does_not_start_playing_again()
    {
        using var vm = NewScriptSession();
        FakeDevice(vm);
        vm.Preview.LiveUpdate = true;
        vm.Preview.IsPlaying = true;
        vm.Preview.OnScriptEdited(); // waits 350 ms before the new rules are played
        vm.Preview.StopCommand.Execute(null);
        for (int i = 0; i < 16; i++)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal("Stopped.", vm.Preview.Status);
        Assert.False(vm.Preview.IsPlaying);
    }

    // ---------------------------------------------------------------- bug 4: a wall dragged down to nothing

    [AvaloniaTheory]
    [InlineData(-128, 64, 128, 160)] // end 1 onto end 2
    [InlineData(128, 160, -128, 64)] // end 2 onto end 1
    public void Dragging_one_end_of_a_wall_onto_the_other_does_not_make_it_vanish(double x, double y, double toX, double toY)
    {
        using var rig = new MapRig();
        var before = rig.Ends;
        rig.Press(x, y);
        rig.Move(toX, toY);
        Assert.Equal(before, rig.Ends);

        rig.Move(toX + 32, toY); // and the drag goes on
        rig.Release(toX + 32, toY);
        Assert.NotEqual(before, rig.Ends);
        Assert.Equal(rig.Ends, rig.SavedEnds);
    }

    [AvaloniaFact]
    public void A_roof_cannot_be_dragged_flat_in_either_direction()
    {
        using var rig = new MapRig(room: true);
        var before = rig.Ends;
        rig.Press(128, 160);
        rig.Move(-128, 160);
        Assert.Equal(before, rig.Ends);
        rig.Move(128, 64);
        Assert.Equal(before, rig.Ends);
        rig.Release(128, 64);
    }

    // ---------------------------------------------------------------- bug 5: the mouse lost in the middle of a drag

    [AvaloniaFact]
    public void Losing_the_mouse_in_the_middle_of_a_drag_lets_go_of_the_wall_and_keeps_what_was_moved()
    {
        using var rig = new MapRig();
        var geometry = rig.Map.Acoustics;
        rig.Press(0, 112);
        rig.Move(64, 112);
        Assert.Equal((-64.0, 64.0, 192.0, 160.0), rig.Ends);

        rig.LoseMouse();
        rig.Move(128, 200);
        Assert.Equal((-64.0, 64.0, 192.0, 160.0), rig.Ends); // no longer stuck to the pointer
        Assert.Equal(rig.Ends, rig.SavedEnds);
        Assert.NotSame(geometry, rig.Map.Acoustics); // heard where it is drawn
    }

    [AvaloniaFact]
    public void Losing_the_mouse_while_drawing_draws_nothing()
    {
        using var rig = new MapRig();
        rig.Map.DrawRoom = true;
        rig.Press(-200, -64);
        rig.Move(-64, -200);
        rig.LoseMouse();
        rig.Release(-64, -200);
        Assert.Single(rig.Map.Walls);
    }

    // ---------------------------------------------------------------- bug 6: the same geometry handed over again

    [AvaloniaFact]
    public void Reverb_options_reach_the_preview_without_loading_the_same_walls_again()
    {
        using var vm = NewSession();
        var (engine, mix) = FakeDevice(vm);
        var log = new List<string>();
        engine.EventRaised += e => log.Add(e.Message);
        var map = vm.Preview.Spatial;
        map.UseInPreviewCommand.Execute(null);

        map.DrawWall = true;
        map.FinishDrawing(-128, 64, 128, 64);
        mix();
        Assert.Single(log, m => m.Contains("loaded:"));
        Assert.Same(map.Acoustics, engine.Map);

        map.AutomaticRoom = !map.AutomaticRoom;
        map.OwnDspOutdoors = !map.OwnDspOutdoors;
        map.AutomaticRoom = !map.AutomaticRoom;
        map.OwnDspOutdoors = !map.OwnDspOutdoors;
        mix();
        Assert.Single(log, m => m.Contains("loaded:"));

        map.WallHeight += 32; // a real change is loaded
        mix();
        Assert.Equal(2, log.Count(m => m.Contains("loaded:")));
        Assert.Same(map.Acoustics, engine.Map);

        map.WallHeight -= 32;
        map.ClearWallsCommand.Execute(null);
        vm.Preview.PushGeometry(); // nothing to unload the second time
        mix();
        Assert.Single(log, m => m.Contains("unloaded"));
        Assert.Null(engine.Map);
    }

    // ---------------------------------------------------------------- bug 7: an invalid path in gameinfo.txt

    [AvaloniaFact]
    public async Task An_invalid_path_in_gameinfo_neither_closes_the_program_nor_loses_the_games_other_folders()
    {
        string mod = AudioEditor2Tests.TempFolder("mod");
        File.WriteAllText(Path.Combine(mod, "gameinfo.txt"),
            "\"GameInfo\" { \"game\" \"Bad\" \"FileSystem\" { \"SearchPaths\" { \"game\" \"bad\0path\" \"game\" \"bad\0path/*\" \"game\" \"|gameinfo_path|.\" } } }");
        Directory.CreateDirectory(Path.Combine(mod, "scripts"));
        File.WriteAllText(Path.Combine(mod, "scripts", "dsp_presets.txt"), "// presets");

        using var vm = NewSession();
        await vm.Game.SetActiveAsync(GameInstallation.FromPath(mod));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { Path.TrimEndingDirectorySeparator(mod) }, vm.Game.ActiveIndex!.Containers);
        Assert.Equal("// presets", vm.Game.ReadDspPresets());
        Assert.Null(vm.Game.ReadGameSound("Player.AmbientUnderWater"));

        var map = vm.Preview.Spatial;
        map.DrawWall = true;
        map.FinishDrawing(-128, 64, 128, 64); // reads the game's surfaces in the background
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.NotNull(map.Acoustics);
        map.ClearWallsCommand.Execute(null);
    }
}
