using System.Text.Json;
using Avalonia.Headless.XUnit;
using SoundscapeTool.App.Services;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Effects;
using SoundscapeTool.Preview;

namespace SoundscapeTool.App.Tests;

/// <summary>Launch arguments, single-instance forwarding, .ssp compatibility, the Spatial Preview and the Effects Studio wiring.</summary>
public sealed class AudioEditor2Tests
{
    internal static string TempFolder(string name = "")
    {
        string dir = Path.Combine(Path.GetTempPath(), "sstool-uitest-files", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    internal static string WriteWave(string path, int frames = 4410)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(36 + (frames * 2)); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(44100); w.Write(88200); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(frames * 2);
            for (int i = 0; i < frames; i++)
            {
                w.Write((short)(Math.Sin(i * 0.06) * 8000));
            }
        }

        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    /// <summary>
    /// Waits for the Effects Studio's graph measurement: a continuation left running after the test would post to the next
    /// test's (reset) dispatcher and break it.
    /// </summary>
    internal static async Task SettleAsync(EffectsStudioViewModel studio)
    {
        await studio.GraphReady;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    private static MainViewModel NewSession(FakeDialogs? dialogs = null)
    {
        var vm = new MainViewModel(dialogs ?? new FakeDialogs());
        vm.Initialize(Array.Empty<string>(), detectGames: false);
        return vm;
    }

    // ---------------------------------------------------------------- launch arguments

    [Fact]
    public void Launch_arguments_keep_spaces_and_unicode_and_say_what_each_file_is()
    {
        string dir = TempFolder("pasta com espaço ünï");
        string script = Path.Combine(dir, "soundscapes_ação teste.txt");
        File.WriteAllText(script, "\"a\" {}");
        string ssp = Path.Combine(dir, "minha sessão.ssp");
        File.WriteAllText(ssp, "x");
        string wav = WriteWave(Path.Combine(dir, "vento forte.wav"));
        string other = Path.Combine(dir, "mapa.bsp");
        File.WriteAllText(other, "x");

        var items = LaunchArguments.Classify(new[] { script, $"\"{ssp}\"", wav, other, Path.Combine(dir, "sumiu.txt"), dir, "--verbose", script });

        Assert.Equal(new[] { LaunchKind.Script, LaunchKind.Progress, LaunchKind.Audio, LaunchKind.Unsupported, LaunchKind.Missing, LaunchKind.Missing },
            items.Select(i => i.Kind));
        Assert.Equal(script, items[0].Path); // whole: no splitting at spaces, accents intact
        Assert.Equal(ssp, items[1].Path);    // stray quotes removed
        Assert.Contains(".bsp", items[3].Problem);
        Assert.Contains("not found", items[4].Problem);
        Assert.Contains("folder", items[5].Problem);
    }

    [Fact]
    public void Relative_arguments_resolve_against_the_launching_folder()
    {
        string dir = TempFolder();
        File.WriteAllText(Path.Combine(dir, "soundscapes_x.txt"), "\"a\" {}");
        var item = Assert.Single(LaunchArguments.Classify(new[] { "soundscapes_x.txt" }, dir));
        Assert.Equal(LaunchKind.Script, item.Kind);
        Assert.Equal(Path.Combine(dir, "soundscapes_x.txt"), item.Path);
    }

    [Fact]
    public async Task A_forwarded_launch_crosses_the_pipe_as_an_array()
    {
        var sent = new ForwardedLaunch(@"C:\Pasta Com Espaço", new[] { @"C:\a b\ç ã.ssp", "two words.txt" });
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(sent);
        using var stream = new MemoryStream();
        stream.Write(BitConverter.GetBytes(json.Length));
        stream.Write(json);
        stream.Position = 0;

        var received = await SingleInstance.ReadAsync(stream, CancellationToken.None);

        Assert.NotNull(received);
        Assert.Equal(sent.WorkingDirectory, received!.WorkingDirectory);
        Assert.Equal(sent.Args, received.Args);
    }

    [Fact]
    public async Task An_oversized_pipe_message_is_refused()
    {
        using var stream = new MemoryStream(BitConverter.GetBytes(int.MaxValue));
        Assert.Null(await SingleInstance.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task A_second_instance_forwards_to_the_first_over_the_pipe()
    {
        string id = "SoundscapeToolTest" + Guid.NewGuid().ToString("N");
        using var first = SingleInstance.Acquire(Array.Empty<string>(), id);
        Assert.NotNull(first);
        var got = new TaskCompletionSource<ForwardedLaunch>();
        first!.Received += l => got.TrySetResult(l);

        var second = SingleInstance.Acquire(new[] { @"C:\x y\ã.ssp" }, id);

        Assert.Null(second); // it handed over and should exit
        var launch = await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { @"C:\x y\ã.ssp" }, launch.Args);
    }

    [AvaloniaFact]
    public async Task Opening_launch_files_reports_missing_and_unsupported_files_and_loads_the_sound()
    {
        string dir = TempFolder();
        string wav = WriteWave(Path.Combine(dir, "som 1.wav"));
        string script = Path.Combine(dir, "soundscapes_t.txt");
        File.WriteAllText(script, "\"t.one\" { \"dsp\" \"1\" }");
        var dialogs = new FakeDialogs();
        var vm = NewSession(dialogs);

        var problems = await vm.OpenLaunchFilesAsync(LaunchArguments.Classify(new[] { script, wav, Path.Combine(dir, "nope.wav"), Path.Combine(dir, "x.vmf") }));

        Assert.Equal(2, problems.Count);
        Assert.Contains(vm.Documents, d => d.Document.Path == script);
        Assert.Equal("som_1", vm.AudioEditor.BaseName); // the file with a space opened; the name for the game is made safe
        Assert.Equal(MainViewModel.AudioEditorTabIndex, vm.LeftTab);
        Assert.Contains("nope.wav", dialogs.Messages[^1]);
    }

    // ---------------------------------------------------------------- .ssp

    [Fact]
    public void A_version_1_progress_file_without_an_envelope_still_loads()
    {
        // The audio JSON as v1.0.2 wrote it: no "Envelope" property.
        const string Old = """{"FileName":"a.wav","BaseName":"a","DestinationFolder":"","Mono":false,"ThresholdDb":-40,"MinSilence":0.3,"MinSound":0.1,"SourceHadLoopPoint":false,"Segments":[],"SelectedSegment":-1,"SelectionStart":0,"SelectionEnd":0,"Cursor":0}""";
        var audio = JsonSerializer.Deserialize<ProgressAudio>(Old);
        Assert.NotNull(audio);
        Assert.Null(audio!.Envelope);
    }

    [AvaloniaFact]
    public void The_volume_envelope_survives_a_progress_file()
    {
        string ssp = Path.Combine(TempFolder(), "env.ssp");
        var vm = NewSession();
        var samples = Enumerable.Range(0, 4000).Select(i => MathF.Sin(i * 0.05f) * 0.5f).ToArray();
        vm.AudioEditor.LoadClip(new AudioClip(samples, 1, 22050, -1, "t", true), "e.wav");
        vm.AudioEditor.SetEnvelopePoint(0, 1);
        vm.AudioEditor.SetEnvelopePoint(3000, 0.25);

        var state = new ProgressState(ProgressFile.CurrentVersion, DateTime.Now, Array.Empty<ProgressDocument>(), -1, null, -1, 2, vm.AudioEditor.ToProgress());
        ProgressFile.Save(ssp, state, vm.AudioEditor.Clip);
        var loaded = ProgressFile.Load(ssp, out var clip);

        var other = NewSession();
        other.AudioEditor.LoadProgress(loaded.Audio!, clip!);
        Assert.Equal(new[] { (0, 1.0), (3000, 0.25) }, other.AudioEditor.Envelope.Select(p => (p.Frame, p.Gain)));
    }

    // ---------------------------------------------------------------- Spatial Preview

    [Theory]
    [InlineData(75)]
    [InlineData(90)]
    [InlineData(140)]
    public void The_spatial_rings_are_where_the_engine_gain_reaches_each_level(int soundLevel)
    {
        foreach (double db in new[] { -6.0, -20, -40 })
        {
            double r = SpatialPreviewViewModel.RadiusFor(soundLevel, db);
            Assert.InRange(SpatialPreviewViewModel.GainDb(soundLevel, r), db - 0.05, db + 0.05);
            Assert.True(SpatialPreviewViewModel.GainDb(soundLevel, r * 0.9) > db);
        }

        Assert.True(SpatialPreviewViewModel.RadiusFor(soundLevel + 10, -20) > SpatialPreviewViewModel.RadiusFor(soundLevel, -20));
    }

    [Fact]
    public void Sound_level_zero_has_no_ring()
    {
        Assert.True(double.IsPositiveInfinity(SpatialPreviewViewModel.RadiusFor(0, -20)));
        Assert.Equal(AudibleZone.Everywhere, SpatialPreviewViewModel.ZoneOf(0, 5000));
    }

    [AvaloniaFact]
    public void The_spatial_map_drives_the_preview_listener_and_places_positions()
    {
        var vm = NewSession();
        var map = vm.Preview.Spatial;
        map.UseInPreviewCommand.Execute(null);
        Assert.True(map.IsActive);
        Assert.Equal(PreviewViewModel.SpatialPresetId, vm.Preview.SelectedPreset.Id);

        // Position 0 straight ahead (yaw 0 faces +X) at 512 units; position 1 unset.
        map.ResetListenerCommand.Execute(null);
        map.SelectedEmitter = map.Emitters[0];
        map.PlaceAheadCommand.Execute("512");
        map.ToggleEmitterCommand.Execute(map.Emitters[1]);
        var slots = map.Slots().ToList();

        Assert.True(slots[0].Available);
        Assert.Equal(512, slots[0].Distance, 1);
        Assert.Equal(0, slots[0].Azimuth, 1);
        Assert.False(slots[1].Available);
        Assert.Equal(EngineSpatializer.Gain(75, 512), Math.Pow(10, map.Emitters[0].GainDb / 20), 6);

        // Walking forward 256 units halves the distance; turning left (+yaw) puts it on the right.
        map.Walk(256, 0);
        Assert.Equal(256, map.Slots().First().Distance, 1);
        map.Turn(90);
        Assert.True(map.Slots().First().Azimuth > 45);
    }

    [AvaloniaFact]
    public void Drawn_walls_block_the_sound_and_the_listener_until_they_are_removed()
    {
        var vm = NewSession();
        var map = vm.Preview.Spatial;
        map.UseInPreviewCommand.Execute(null);
        map.ResetListenerCommand.Execute(null);
        map.MoveEmitter(map.Emitters[0], 512, 0);
        Assert.Equal(0, map.Emitters[0].WallDb);

        map.DrawRoom = true;
        map.FinishDrawing(0, 0, 0, 0); // a click without a drag
        Assert.Empty(map.Walls);
        map.FinishDrawing(-128, -128, 128, 128);
        Assert.Equal(5, map.Walls.Count); // four walls and the roof
        Assert.Equal(3 * -2.70, map.Emitters[0].WallDb, 2); // the engine's loss with every extent point hidden
        Assert.Contains("walls", map.Emitters[0].Readout);

        for (int i = 0; i < 20; i++)
        {
            map.Walk(16, 0);
        }

        Assert.Equal(96, map.ListenerX); // the wall's face is at 120; the body stops 16 units or more before it
        map.Turn(45);
        for (int i = 0; i < 4; i++)
        {
            map.Walk(16, 0);
        }

        Assert.InRange(map.ListenerX, 96, 119); // slides along the wall, never through it
        Assert.True(map.ListenerY > 32);
        map.SetListener(96, 0);

        map.SelectedWall = map.Walls.Single(w => !w.IsRoof && w.X1 == 128 && w.X2 == 128);
        map.RemoveWallCommand.Execute(null);
        map.Turn(-45);
        map.Walk(64, 0);
        Assert.Equal(160, map.ListenerX);
        Assert.Equal(0, map.Emitters[0].WallDb);

        map.DrawWall = true;
        Assert.False(map.DrawRoom);

        // Almost along a slanted wall: steps are whole units, and rounding one must not end inside the wall and out the other side.
        map.ClearWallsCommand.Execute(null);
        map.FinishDrawing(-8000, -1832, 8000, 1832);
        for (int start = 20; start < 40; start++)
        {
            map.SetListener(-7000, -1603 - start);
            map.FaceTowards(map.ListenerX + (1000 * Math.Cos(13 * Math.PI / 180)), map.ListenerY + (1000 * Math.Sin(13 * Math.PI / 180)));
            while (map.ListenerX < 7000)
            {
                double x = map.ListenerX;
                map.Walk(16, 0);
                Assert.True(map.ListenerY < map.ListenerX * 0.229, $"crossed the wall at ({map.ListenerX}, {map.ListenerY}) from {start}");
                if (map.ListenerX == x)
                {
                    break;
                }
            }
        }

        map.ResetListenerCommand.Execute(null);
        map.ClearWallsCommand.Execute(null);
        Assert.Null(map.Acoustics);
    }

    [AvaloniaFact]
    public void Drawn_walls_and_their_settings_come_back_in_the_next_session()
    {
        var map = NewSession().Preview.Spatial;
        map.ClearWallsCommand.Execute(null);
        map.DrawRoom = true;
        map.FinishDrawing(-128, -64, 128, 64);
        map.Surface = "carpet";
        map.WallHeight = 256;
        map.OwnDspOutdoors = false;
        map.DetailedRooms = false;

        var next = NewSession().Preview.Spatial;
        Assert.Equal(map.Walls.Select(w => (w.X1, w.Y1, w.X2, w.Y2, w.IsRoof)), next.Walls.Select(w => (w.X1, w.Y1, w.X2, w.Y2, w.IsRoof)));
        Assert.NotNull(next.Acoustics);
        Assert.Equal(("carpet", 256.0, true, false, false), (next.Surface, next.WallHeight, next.AutomaticRoom, next.OwnDspOutdoors, next.DetailedRooms));
        next.ClearWallsCommand.Execute(null);
        Assert.Empty(NewSession().Preview.Spatial.Walls);

        // A settings file edited by hand must not stop the application.
        var settings = AppSettings.Load();
        settings.SpatialWalls = new WallLayout(new[] { null!, new WallLine(1e300, 0, 0, 0, false), new WallLine(0, 0, 64, 0, false) }, "lava", -5, true, true, true);
        settings.Save();
        var damaged = NewSession().Preview.Spatial;
        Assert.Single(damaged.Walls);
        Assert.Equal(("concrete", 96.0), (damaged.Surface, damaged.WallHeight));
        settings.SpatialWalls = null;
        settings.Save();
    }

    // ---------------------------------------------------------------- Effects Studio and envelope

    [AvaloniaFact]
    public async Task Applying_an_effect_from_the_studio_changes_the_sound_and_undoes()
    {
        var vm = NewSession();
        var samples = Enumerable.Range(0, 22050).Select(i => MathF.Sin(i * 0.05f) * 0.5f).ToArray();
        vm.AudioEditor.LoadClip(new AudioClip(samples, 1, 22050, -1, "t", true), "s.wav");
        var studio = vm.AudioEditor.Studio;
        studio.SelectedItem = EffectCatalog.Get("amplify");
        studio.Parameters[0].Value = -6;

        await studio.ApplyCommand.ExecuteAsync(null);

        Assert.InRange(vm.AudioEditor.Clip!.Samples.Max(MathF.Abs), 0.24f, 0.26f);
        vm.AudioEditor.UndoCommand.Execute(null);
        Assert.InRange(vm.AudioEditor.Clip!.Samples.Max(MathF.Abs), 0.49f, 0.51f);
        await SettleAsync(studio);
    }

    [AvaloniaFact]
    public async Task The_envelope_is_heard_and_applied_as_one_undo_step()
    {
        var vm = NewSession();
        vm.AudioEditor.LoadClip(new AudioClip(Enumerable.Repeat(0.5f, 1000).ToArray(), 1, 22050, -1, "t", true), "d.wav");
        vm.AudioEditor.SetEnvelopePoint(0, 1);
        vm.AudioEditor.SetEnvelopePoint(999, 0);
        Assert.Equal(0.5, vm.AudioEditor.EnvelopeGainAt(500), 2);

        await vm.AudioEditor.ApplyEnvelopeCommand.ExecuteAsync(null);

        Assert.Empty(vm.AudioEditor.Envelope);
        Assert.InRange(vm.AudioEditor.Clip!.Samples[500], 0.24f, 0.26f);
        Assert.InRange(vm.AudioEditor.Clip.Samples[999], -0.001f, 0.001f);
        vm.AudioEditor.UndoCommand.Execute(null);
        Assert.Equal(0.5f, vm.AudioEditor.Clip!.Samples[999]);
    }
}

/// <summary>The new windows load their XAML and bind against real view models (catches binding and resource mistakes).</summary>
public sealed class AudioEditor2WindowTests
{
    [AvaloniaFact]
    public async Task The_effects_studio_and_spatial_windows_open_and_render()
    {
        var vm = new MainViewModel(new FakeDialogs());
        vm.Initialize(Array.Empty<string>(), detectGames: false);
        var samples = Enumerable.Range(0, 8000).Select(i => MathF.Sin(i * 0.05f) * 0.5f).ToArray();
        vm.AudioEditor.LoadClip(new AudioClip(samples, 2, 22050, -1, "t", true), "w.wav");

        var studio = new SoundscapeTool.App.Views.EffectsStudioWindow { DataContext = vm.AudioEditor.Studio };
        studio.Show();
        foreach (var effect in EffectCatalog.All)
        {
            vm.AudioEditor.Studio.SelectedItem = effect; // every parameter panel and graph kind
        }

        var spatial = new SoundscapeTool.App.Views.SpatialPreviewWindow { DataContext = vm.Preview.Spatial };
        spatial.Show();
        vm.Preview.Spatial.DrawRoom = true;
        vm.Preview.Spatial.FinishDrawing(-256, -256, 256, 256);
        vm.Preview.Spatial.SelectedWall = vm.Preview.Spatial.Walls[1];
        vm.Preview.Spatial.Walk(64, 0);

        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.True(studio.IsVisible);
        Assert.True(spatial.IsVisible);

        // With a real mouse: one click on a room's floor must not carry its roof away, only a second drag does.
        var map = vm.Preview.Spatial;
        var control = Avalonia.Controls.ControlExtensions.FindControl<SoundscapeTool.App.Controls.SpatialMapControl>(spatial, "MapControl")!;
        map.DrawRoom = false;
        map.SelectedWall = null;
        map.SetListener(0, 0);
        map.Follow = true;
        map.UnitsPerPixel = 2;
        var floor = Avalonia.VisualExtensions.TranslatePoint(control, new Avalonia.Point((control.Bounds.Width / 2) - 40, (control.Bounds.Height / 2) - 60), spatial)!.Value;
        var roof = map.Walls.Single(w => w.IsRoof);
        void DragFloor()
        {
            Avalonia.Headless.HeadlessWindowExtensions.MouseDown(spatial, floor, Avalonia.Input.MouseButton.Left);
            Avalonia.Headless.HeadlessWindowExtensions.MouseMove(spatial, floor + new Avalonia.Point(64, 0));
            Avalonia.Headless.HeadlessWindowExtensions.MouseUp(spatial, floor + new Avalonia.Point(64, 0), Avalonia.Input.MouseButton.Left);
        }

        DragFloor();
        Assert.Same(roof, map.SelectedWall);
        Assert.Equal(-256, roof.X1);
        DragFloor();
        Assert.Equal(-128, roof.X1);
        await AudioEditor2Tests.SettleAsync(vm.AudioEditor.Studio);
        Assert.NotNull(vm.AudioEditor.Studio.Graph);
        studio.Close();
        vm.Preview.Spatial.ClearWallsCommand.Execute(null); // they are saved, and other tests start without walls
        spatial.Close();
    }
}
