using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.App.Views;
using SoundscapeTool.Audio;
using SoundscapeTool.Audio.Decoding;
using SoundscapeTool.Audio.Editing;

namespace SoundscapeTool.App.Tests;

public sealed class AudioEditorTests
{
    /// <summary>A tiny game folder: gameinfo.txt, an empty sound folder.</summary>
    private static string MakeGame()
    {
        string root = Path.Combine(Path.GetTempPath(), "sstool-uitest-files", "game-" + Guid.NewGuid().ToString("N"));
        string mod = Path.Combine(root, "mymod");
        Directory.CreateDirectory(Path.Combine(mod, "sound"));
        File.WriteAllText(Path.Combine(mod, "gameinfo.txt"), "\"GameInfo\"\n{\n\t\"game\" \"My Mod\"\n\t\"FileSystem\"\n\t{\n\t\t\"SearchPaths\"\n\t\t{\n\t\t\t\"game\" \"|gameinfo_path|.\"\n\t\t}\n\t}\n}\n");
        return mod;
    }

    private static (MainWindow Window, MainViewModel Vm, FakeDialogs Dialogs, string Mod) Open(bool withGame = true)
    {
        var window = new MainWindow();
        var dialogs = new FakeDialogs();
        var vm = new MainViewModel(dialogs);
        window.DataContext = vm;
        window.Show();
        vm.Initialize(Array.Empty<string>(), detectGames: false);
        string mod = MakeGame();
        if (!withGame)
        {
            // Installations are stored in the shared test home: make sure none is left active by another test.
            vm.Game.SetActiveAsync(null).Wait();
        }
        else
        {
            var game = vm.Game.Add(mod);
            vm.Game.SetActiveAsync(game).Wait();
        }

        return (window, vm, dialogs, mod);
    }

    private static AudioClip Recording(int seconds = 6, int rate = 8000)
    {
        // Three tones with silence between them: 0.5–1.5 s, 2.5–3.5 s, 4.5–5.5 s.
        var samples = new float[seconds * rate];
        foreach (int start in new[] { 4000, 20000, 36000 })
        {
            for (int i = start; i < start + rate; i++)
            {
                samples[i] = 0.6f * MathF.Sin(i * 0.2f);
            }
        }

        return new AudioClip(samples, 1, rate, -1, "test", true);
    }

    [AvaloniaFact]
    public void The_underwater_ambience_comes_from_the_game_sound_scripts()
    {
        var (window, vm, _, mod) = Open();
        Directory.CreateDirectory(Path.Combine(mod, "scripts"));
        File.WriteAllText(Path.Combine(mod, "scripts", "game_sounds_manifest.txt"),
            "\"game_sounds_manifest\"\n{\n\t\"precache_file\" \"scripts/game_sounds_world.txt\"\n\t\"precache_file\" \"scripts/game_sounds_player.txt\"\n}\n");
        File.WriteAllText(Path.Combine(mod, "scripts", "game_sounds_world.txt"), "\"World.Thing\" { \"wave\" \"a.wav\" }\n");
        File.WriteAllText(Path.Combine(mod, "scripts", "game_sounds_player.txt"),
            "\"Player.AmbientUnderWater\"\n{\n\t\"channel\" \"CHAN_STATIC\"\n\t\"volume\" \"0.22\"\n\t\"wave\" \"ambient/water/underwater.wav\"\n}\n");

        var sound = vm.Game.ReadGameSound("Player.AmbientUnderWater");
        Assert.NotNull(sound);
        Assert.Equal("ambient/water/underwater.wav", sound!.Wave);
        Assert.Equal(0.22f, sound.Volume, 3);
        Assert.Null(vm.Game.ReadGameSound("Player.Nothing"));

        // rndwave and a volume range: the first wave, the middle of the range.
        var nested = Services.GameSound.From(SoundscapeTool.KeyValues.KvDocument.Parse(
            "\"X\" { \"volume\" \"0.2,0.4\" \"rndwave\" { \"wave\" \"b.wav\" \"wave\" \"c.wav\" } }").Entries[0]);
        Assert.Equal("b.wav", nested!.Wave);
        Assert.Equal(0.3f, nested.Volume, 3);
        window.Close();
    }

    [AvaloniaFact]
    public void A_long_name_prefix_does_not_stretch_the_audio_editor_side_panel()
    {
        var (window, vm, _, _) = Open(withGame: false);
        window.Width = 1480;
        var tabs = window.FindControl<TabControl>("LeftTabs")!;
        tabs.SelectedIndex = 2;
        vm.AudioEditor.LoadClip(Recording(), "long.wav");
        vm.AudioEditor.BaseName = string.Concat(Enumerable.Repeat("hehehe_aaaaugh_pizza_laugh_", 12));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // The waveform keeps most of the width; the sounds/save panel stays at its own width (340 by default).
        var wave = window.FindControl<Control>("Waveform")!;
        var inner = wave.GetVisualAncestors().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 3 && g.ColumnDefinitions[2].MinWidth == 260);
        Assert.True(inner.ColumnDefinitions[2].ActualWidth <= 341, $"side panel {inner.ColumnDefinitions[2].ActualWidth}");
        Assert.True(inner.ColumnDefinitions[0].ActualWidth > 600, $"waveform {inner.ColumnDefinitions[0].ActualWidth}");
        Assert.True(inner.Bounds.Width <= window.Bounds.Width, $"editor {inner.Bounds.Width} wider than the window {window.Bounds.Width}");
        window.Close();
    }

    [AvaloniaFact]
    public void The_audio_editor_tab_sits_after_assets_and_takes_over_the_window()
    {
        var (window, vm, _, _) = Open(withGame: false);
        var tabs = window.FindControl<TabControl>("LeftTabs")!;
        Assert.Equal(new[] { "Soundscapes", "Assets", "Audio editor", "Reference" }, tabs.Items.OfType<TabItem>().Select(t => t.Header?.ToString()));

        var grid = window.FindControl<Grid>("BodyGrid")!;
        double before = grid.ColumnDefinitions[0].Width.Value;
        Assert.True(vm.ShowRight); // Properties panel starts visible, to prove the session hides it even though it was on.

        tabs.SelectedIndex = 2;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // The Audio editor is its own session: it takes the room of the rules, Properties and Audio preview panels.
        Assert.Equal(GridUnitType.Star, grid.ColumnDefinitions[0].Width.GridUnitType);
        Assert.Equal(0, grid.ColumnDefinitions[1].Width.Value);
        Assert.Equal(0, grid.ColumnDefinitions[2].Width.Value);
        Assert.Equal(0, grid.ColumnDefinitions[3].Width.Value);
        Assert.Equal(0, grid.ColumnDefinitions[4].Width.Value);
        // What is drawn, not only what is declared: a minimum width used to keep the editor squeezed beside the audio editor.
        window.UpdateLayout();
        Assert.Equal(0, grid.ColumnDefinitions[2].ActualWidth);
        Assert.Equal(0, grid.ColumnDefinitions[4].ActualWidth);

        tabs.SelectedIndex = 0;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, grid.ColumnDefinitions[0].Width.Value);
        Assert.Equal(GridUnitType.Star, grid.ColumnDefinitions[2].Width.GridUnitType);
        Assert.True(vm.ShowRight); // Restored: the panel was on before the session and still is after.
        Assert.True(grid.ColumnDefinitions[4].Width.Value >= 1);
        window.Close();
    }

    /// <summary>
    /// A manual splitter drag that never got persisted to Settings (no hide, no window close yet) must still survive
    /// a round trip through the Audio editor: entering the session must snapshot the live width, not fall back to a
    /// stale Settings value (regression test for the Properties panel shrinking back to its old width after a visit
    /// to the Audio editor, even though the user had just resized it wider in the same session).
    /// </summary>
    [AvaloniaFact]
    public void A_live_splitter_resize_survives_a_round_trip_even_if_settings_was_stale()
    {
        var (window, vm, _, _) = Open(withGame: false);
        var tabs = window.FindControl<TabControl>("LeftTabs")!;
        var grid = window.FindControl<Grid>("BodyGrid")!;

        vm.Settings.RightPanelWidth = 50; // stale: as if loaded at startup before any resize this session
        grid.ColumnDefinitions[4].Width = new GridLength(420); // the user just dragged the splitter wider

        tabs.SelectedIndex = 2;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        tabs.SelectedIndex = 0;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(420, grid.ColumnDefinitions[4].Width.Value);
        window.Close();
    }

    /// <summary>
    /// Closing the app while the Audio editor tab is active must not persist the Properties column's collapsed
    /// (zero) width as the user's real preference: that corrupted the setting permanently (regression test for a
    /// reported bug where the Properties panel stayed collapsed after every later visit to the Audio editor).
    /// </summary>
    [AvaloniaFact]
    public void Closing_during_the_audio_editor_session_does_not_corrupt_the_right_panel_width()
    {
        var (window, vm, _, _) = Open(withGame: false);
        var tabs = window.FindControl<TabControl>("LeftTabs")!;
        double before = vm.Settings.RightPanelWidth;

        tabs.SelectedIndex = 2;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(before, vm.Settings.RightPanelWidth);
    }

    [AvaloniaFact]
    public void Add_as_sound_and_add_as_loop_add_the_selection_directly_and_can_be_undone()
    {
        var (window, vm, _, _) = Open();
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");
        Assert.Equal("long", editor.BaseName);

        editor.SetSelection(4000, 12000);
        editor.AddAsLoopCommand.Execute(null);
        var loop = Assert.Single(editor.Segments);
        Assert.True(loop.IsLoop);
        Assert.Equal("long_01", loop.Name);
        Assert.Equal(0, loop.LoopStart);

        editor.SetSelection(20000, 28000);
        editor.AddAsSoundCommand.Execute(null);
        Assert.False(editor.Segments[1].IsLoop);
        Assert.Equal("long_02", editor.Segments[1].Name);

        editor.UndoCommand.Execute(null);
        Assert.Single(editor.Segments);
        editor.RedoCommand.Execute(null);
        Assert.Equal(2, editor.Segments.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Cut_and_paste_restore_the_audio_move_the_sounds_and_undo_redo_has_many_levels()
    {
        var (window, vm, _, _) = Open();
        var editor = vm.AudioEditor;
        var original = Recording();
        float[] before = (float[])original.Samples.Clone();
        editor.LoadClip(original, "long.wav");
        var later = editor.AddSegment(new FrameRange(20000, 28000), "later");
        later.IsLoop = true;
        later.LoopStart = 1000;

        editor.SetSelection(4000, 12000);
        await editor.CutCommand.ExecuteAsync(null);
        Assert.Equal(40000, editor.Clip!.FrameCount);
        Assert.False(editor.HasSelection);
        Assert.Equal(4000, editor.Cursor);
        Assert.Equal((12000, 20000, 1000), (later.Start, later.End, later.LoopStart)); // the sound after the cut moves with its audio

        await editor.PasteCommand.ExecuteAsync(null);
        Assert.Equal(before, editor.Clip!.Samples);
        Assert.Equal((4000, 12000), (editor.SelectionStart, editor.SelectionEnd));
        Assert.Equal((20000, 28000), (editor.Segments[0].Start, editor.Segments[0].End));

        editor.UndoCommand.Execute(null); // undo the paste
        Assert.Equal(40000, editor.Clip!.FrameCount);
        editor.UndoCommand.Execute(null); // undo the cut
        Assert.Equal(before, editor.Clip!.Samples);
        Assert.Equal(20000, editor.Segments[0].Start);
        Assert.False(editor.CanUndo);
        editor.RedoCommand.Execute(null);
        editor.RedoCommand.Execute(null);
        Assert.Equal(before, editor.Clip!.Samples);
        Assert.False(editor.CanRedo);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Delete_removes_sounds_inside_the_selection_and_trim_keeps_only_the_selection()
    {
        var (window, vm, _, _) = Open();
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");
        editor.AddSegment(new FrameRange(4000, 12000), "gone");
        editor.AddSegment(new FrameRange(36000, 44000), "kept");

        editor.SetSelection(2000, 14000);
        await editor.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(36000, editor.Clip!.FrameCount);
        var kept = Assert.Single(editor.Segments);
        Assert.Equal((24000, 32000), (kept.Start, kept.End));

        editor.SetSelection(20000, 34000);
        await editor.TrimCommand.ExecuteAsync(null);
        Assert.Equal(14000, editor.Clip!.FrameCount);
        Assert.Equal((4000, 12000), (kept.Start, kept.End));
        Assert.Equal((0, 14000), (editor.SelectionStart, editor.SelectionEnd));
        window.Close();
    }

    [AvaloniaFact]
    public void Split_divides_the_recording_or_the_sound_under_the_cursor_without_losing_audio()
    {
        var (window, vm, _, _) = Open();
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");

        editor.Cursor = 24000;
        editor.SplitCommand.Execute(null);
        Assert.Equal(new[] { (0, 24000), (24000, 48000) }, editor.Segments.Select(s => (s.Start, s.End)));

        editor.SetSelection(4000, 12000);
        editor.SplitCommand.Execute(null);
        Assert.Equal(new[] { (0, 4000), (4000, 12000), (12000, 24000), (24000, 48000) }, editor.Segments.Select(s => (s.Start, s.End)));
        Assert.Equal(48000, editor.Clip!.FrameCount);

        editor.UndoCommand.Execute(null);
        Assert.Equal(2, editor.Segments.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Pasting_audio_of_another_sample_rate_is_refused()
    {
        var (window, vm, _, _) = Open();
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "a.wav");
        editor.SetSelection(0, 1000);
        editor.CopyCommand.Execute(null);

        editor.LoadClip(Recording(rate: 16000), "b.wav");
        await editor.PasteCommand.ExecuteAsync(null);
        Assert.Equal(96000, editor.Clip!.FrameCount);
        Assert.Contains("resampling", editor.Status);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Effects_change_only_the_selection_and_mono_stereo_conversion_can_be_undone()
    {
        var (window, vm, _, _) = Open();
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");
        editor.SetSelection(4000, 12000);
        await editor.SilenceSelectionCommand.ExecuteAsync(null);
        Assert.All(editor.Clip!.Samples.Skip(4000).Take(8000), s => Assert.Equal(0f, s));
        Assert.NotEqual(0f, editor.Clip.Samples[20100]);
        Assert.Equal(48000, editor.Clip.FrameCount);

        await editor.MakeStereoCommand.ExecuteAsync(null);
        Assert.Equal(2, editor.Clip!.Channels);
        Assert.Equal(48000, editor.Clip.FrameCount);
        await editor.MakeMonoCommand.ExecuteAsync(null);
        Assert.Equal(1, editor.Clip!.Channels);
        editor.UndoCommand.Execute(null);
        Assert.Equal(2, editor.Clip!.Channels);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_loop_crossfade_keeps_length_and_loop_point_and_save_adds_a_rule_to_the_soundscape()
    {
        var (window, vm, _, mod) = Open();
        vm.NewFileCommand.Execute(null);
        var soundscape = vm.SelectedSoundscape!.Soundscape;
        int rules = soundscape.Rules.Count();

        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");
        editor.SetSelection(4000, 12000);
        editor.AddAsLoopCommand.Execute(null);
        var loop = editor.SelectedSegment!;
        loop.LoopStart = 2000;
        loop.CrossfadeMs = 100;

        await editor.SaveToSoundscapeCommand.ExecuteAsync(null);

        string path = Path.Combine(mod, "sound", "custom", "long_01.wav");
        var saved = AudioDecoder.Decode(File.ReadAllBytes(path), path);
        Assert.Equal(8000, saved.FrameCount);
        Assert.Equal(2000, saved.LoopStart);
        Assert.Equal(rules + 1, soundscape.Rules.Count());
        Assert.Contains(soundscape.Rules.OfType<SoundscapeTool.Core.Model.LoopingRule>(), r => r.Wave == "custom/long_01.wav");
        Assert.Contains("custom/long_01.wav", Assert.Single(editor.ExportHistory));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Keyboard_shortcuts_edit_the_audio_only_inside_the_audio_editor()
    {
        var (window, vm, _, _) = Open();
        var tabs = window.FindControl<TabControl>("LeftTabs")!;
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");
        editor.SetSelection(4000, 12000);

        // Outside the session the key does nothing to the audio.
        window.KeyPress(Avalonia.Input.Key.Delete, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Delete, null);
        await Settle(editor);
        Assert.Equal(48000, editor.Clip!.FrameCount);

        tabs.SelectedIndex = 2;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.KeyPress(Avalonia.Input.Key.Delete, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Delete, null);
        await Settle(editor);
        Assert.Equal(40000, editor.Clip!.FrameCount);

        window.KeyPress(Avalonia.Input.Key.Z, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.Z, "z");
        await Settle(editor);
        Assert.Equal(48000, editor.Clip!.FrameCount);
        window.Close();
    }

    private static async Task Settle(AudioEditorViewModel editor)
    {
        for (int i = 0; i < 200 && (editor.IsBusy || i < 2); i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Finding_sounds_splits_the_recording_on_silence()
    {
        var (window, vm, _, _) = Open();
        vm.AudioEditor.LoadClip(Recording(), "long.wav");
        vm.AudioEditor.FindSoundsCommand.Execute(null);
        Assert.Equal(3, vm.AudioEditor.Segments.Count);
        Assert.All(vm.AudioEditor.Segments, s => Assert.False(s.IsLoop));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Exporting_writes_wave_files_in_the_chosen_folder_with_the_loop_point()
    {
        var (window, vm, _, mod) = Open();
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");
        editor.DestinationFolder = "custom/ambience";
        var hum = editor.AddSegment(new FrameRange(4000, 12000), "hum");
        hum.IsLoop = true;
        hum.LoopStart = 2000;
        var click = editor.AddSegment(new FrameRange(20000, 22000), "click");
        click.Folder = "custom/clicks";

        var written = await editor.ExportAsync(editor.Segments.ToList());

        Assert.Equal(new[] { "custom/ambience/hum.wav", "custom/clicks/click.wav" }, written);
        string humPath = Path.Combine(mod, "sound", "custom", "ambience", "hum.wav");
        string clickPath = Path.Combine(mod, "sound", "custom", "clicks", "click.wav");
        var humClip = AudioDecoder.Decode(File.ReadAllBytes(humPath), humPath);
        Assert.Equal(8000, humClip.FrameCount);
        Assert.Equal(2000, humClip.LoopStart);
        Assert.True(humClip.EngineSupported);
        var clickClip = AudioDecoder.Decode(File.ReadAllBytes(clickPath), clickPath);
        Assert.Equal(2000, clickClip.FrameCount);
        Assert.False(clickClip.HasLoopPoint);
        Assert.Empty(Directory.GetFiles(Path.Combine(mod, "sound"), "*.tmp", SearchOption.AllDirectories));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Existing_files_are_only_replaced_when_the_user_agrees()
    {
        var (window, vm, dialogs, mod) = Open();
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");
        editor.DestinationFolder = "custom";
        editor.AddSegment(new FrameRange(4000, 8000), "keep");
        string path = Path.Combine(mod, "sound", "custom", "keep.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "old");

        dialogs.AskAnswer = false;
        Assert.Empty(await editor.ExportAsync(editor.Segments.ToList()));
        Assert.Equal("old", File.ReadAllText(path));

        dialogs.AskAnswer = true;
        Assert.Single(await editor.ExportAsync(editor.Segments.ToList()));
        Assert.NotEqual("old", File.ReadAllText(path));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Invalid_names_folders_and_duplicates_are_refused_and_nothing_is_written()
    {
        var (window, vm, _, mod) = Open();
        var editor = vm.AudioEditor;
        editor.LoadClip(Recording(), "long.wav");
        var a = editor.AddSegment(new FrameRange(0, 1000), "a/b");
        Assert.True(a.HasProblem);
        a.Name = "ok";
        Assert.False(a.HasProblem);

        a.Folder = "../escape";
        Assert.Equal("The folder is not valid.", a.Problem);
        Assert.Null(a.SoundPath);
        Assert.Empty(await editor.ExportAsync(editor.Segments.ToList()));

        a.Folder = string.Empty;
        var b = editor.AddSegment(new FrameRange(2000, 3000), "OK");
        Assert.Equal("Another sound is saved to the same file.", b.Problem);
        Assert.Empty(await editor.ExportAsync(editor.Segments.ToList()));
        Assert.Empty(Directory.GetFiles(Path.Combine(mod, "sound"), "*", SearchOption.AllDirectories));

        Assert.Equal(string.Empty, AudioEditorViewModel.NormalizeFolder("  "));
        Assert.Equal("a/b", AudioEditorViewModel.NormalizeFolder("\\a\\b/"));
        Assert.Null(AudioEditorViewModel.NormalizeFolder("a/../b"));
        Assert.Null(AudioEditorViewModel.NormalizeFolder("a//b"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_new_folder_is_created_inside_the_sound_folder()
    {
        var (window, vm, dialogs, mod) = Open();
        vm.AudioEditor.LoadClip(Recording(), "long.wav");
        dialogs.PromptAnswer = "my/new folder";
        await vm.AudioEditor.CreateFolderCommand.ExecuteAsync(null);
        Assert.True(Directory.Exists(Path.Combine(mod, "sound", "my", "new folder")));
        Assert.Equal("my/new folder", vm.AudioEditor.DestinationFolder);
        Assert.Contains("my/new folder", vm.AudioEditor.FolderSuggestions);

        dialogs.PromptAnswer = "..";
        await vm.AudioEditor.CreateFolderCommand.ExecuteAsync(null);
        Assert.Equal("my/new folder", vm.AudioEditor.DestinationFolder);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Without_a_game_nothing_is_exported()
    {
        var (window, vm, _, _) = Open(withGame: false);
        vm.AudioEditor.LoadClip(Recording(), "long.wav");
        vm.AudioEditor.AddSegment(new FrameRange(0, 1000), "x");
        Assert.Empty(await vm.AudioEditor.ExportAsync(vm.AudioEditor.Segments.ToList()));
        Assert.Contains("game", vm.AudioEditor.Status);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_sound_file_can_be_opened_and_a_bad_file_is_reported()
    {
        var (window, vm, _, mod) = Open();
        string wav = Path.Combine(mod, "source.wav");
        var clip = Recording();
        File.WriteAllBytes(wav, WaveWriter.Write(clip.Samples, 1, clip.SampleRate, loopStartFrame: 100));
        await vm.AudioEditor.OpenFileAsync(wav);
        Assert.True(vm.AudioEditor.HasClip);
        Assert.Equal("source.wav", vm.AudioEditor.FileName);
        Assert.Contains("loop point", vm.AudioEditor.Info);

        string bad = Path.Combine(mod, "bad.wav");
        File.WriteAllText(bad, "not audio");
        await vm.AudioEditor.OpenFileAsync(bad);
        Assert.Contains("Could not open", vm.AudioEditor.Status);
        Assert.Equal("source.wav", vm.AudioEditor.FileName);
        window.Close();
    }

    [AvaloniaFact]
    public void The_wave_control_scrolls_with_the_wheel_and_selection_follows_the_view_model()
    {
        var (window, vm, _, _) = Open();
        var tabs = window.FindControl<TabControl>("LeftTabs")!;
        tabs.SelectedIndex = 2;
        vm.AudioEditor.LoadClip(Recording(60), "long.wav");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var wave = window.FindControl<SoundscapeTool.App.Controls.WaveformControl>("Waveform")!;
        wave.Viewport.Resize(600);
        wave.ZoomFit();
        wave.ZoomIn();
        wave.ZoomIn();
        double fit = wave.Viewport.MaxFramesPerPixel;
        Assert.True(wave.Viewport.FramesPerPixel < fit);

        wave.ScrollTo(20000);
        Assert.Equal(20000, wave.Viewport.StartFrame);

        vm.AudioEditor.SetSelection(9000, 5000);
        Assert.Equal((5000, 9000), (vm.AudioEditor.SelectionStart, vm.AudioEditor.SelectionEnd));
        wave.ZoomToSelection();
        Assert.True(wave.Viewport.StartFrame <= 5000 && wave.Viewport.EndFrame >= 9000);
        window.Close();
    }
}
