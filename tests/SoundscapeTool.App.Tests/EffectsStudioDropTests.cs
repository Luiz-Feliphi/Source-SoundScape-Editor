using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.App.Views;
using SoundscapeTool.Audio.Effects;

namespace SoundscapeTool.App.Tests;

/// <summary>
/// Regression: sounds dragged from the Asset Browser could not be dropped on the Effects Studio (its window had no drop target),
/// so the effects could not be pointed at them. These drive the real window's drop handlers and the processing that follows.
/// </summary>
public sealed class EffectsStudioDropTests
{
    /// <summary>A session whose active game holds sound/ambient/<paramref name="names"/> (real WAV files).</summary>
    private static (MainViewModel Vm, FakeDialogs Dialogs, string SoundDir) Session(params string[] names)
    {
        string mod = AudioEditor2Tests.TempFolder("mod");
        string soundDir = Path.Combine(mod, "sound", "ambient");
        Directory.CreateDirectory(soundDir);
        File.WriteAllText(Path.Combine(mod, "gameinfo.txt"), "\"GameInfo\"\n{\n\t\"game\" \"Drop Mod\"\n\t\"FileSystem\"\n\t{\n\t\t\"SearchPaths\"\n\t\t{\n\t\t\t\"game\" \"|gameinfo_path|.\"\n\t\t}\n\t}\n}\n");
        foreach (string name in names)
        {
            AudioEditor2Tests.WriteWave(Path.Combine(soundDir, name));
        }

        var dialogs = new FakeDialogs();
        var vm = new MainViewModel(dialogs);
        vm.Initialize(Array.Empty<string>(), detectGames: false);
        vm.Game.SetActiveAsync(vm.Game.Add(mod)).Wait();
        return (vm, dialogs, soundDir);
    }

    private static DataTransfer AssetDrag(string soundPath)
    {
        var item = new DataTransferItem();
        item.Set(MainWindow.WaveFormat, soundPath); // exactly what the Asset Browser puts on a drag
        item.SetText(soundPath);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    private static DragEventArgs Raise(Interactive target, RoutedEvent<DragEventArgs> routed, IDataTransfer data)
    {
        var args = new DragEventArgs(routed, data, target, new Point(10, 10), KeyModifiers.None);
        target.RaiseEvent(args);
        return args;
    }

    private static async Task WaitFor(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task A_wave_dragged_from_the_asset_browser_drops_on_the_studio_and_becomes_what_the_effects_process()
    {
        var (vm, _, soundDir) = Session("wind one.wav");
        string original = Path.Combine(soundDir, "wind one.wav");
        byte[] before = File.ReadAllBytes(original);
        var studio = vm.AudioEditor.Studio;
        var window = new EffectsStudioWindow { DataContext = studio };
        window.Show();
        var zone = window.FindControl<Border>("SourcesZone")!;

        var over = Raise(zone, DragDrop.DragOverEvent, AssetDrag("ambient/wind one.wav"));
        Assert.Equal(DragDropEffects.Copy, over.DragEffects); // the window accepts it now
        Assert.Contains("dropok", zone.Classes);
        Raise(zone, DragDrop.DropEvent, AssetDrag("ambient/wind one.wav"));
        await WaitFor(() => vm.AudioEditor.HasClip);

        Assert.DoesNotContain("dropok", zone.Classes); // feedback cleared after the drop
        var source = Assert.Single(studio.Sources);
        Assert.Equal("ambient/wind one.wav", source.Path);
        Assert.True(source.IsGameSound);
        Assert.True(source.IsActive);
        Assert.Equal("wind one.wav", vm.AudioEditor.FileName); // the editor (and so every effect) now has this sound

        float peak = vm.AudioEditor.Clip!.Samples.Max(MathF.Abs);
        studio.SelectedItem = EffectCatalog.Get("amplify");
        studio.Parameters[0].Value = -6;
        await studio.ApplyCommand.ExecuteAsync(null);
        Assert.InRange(vm.AudioEditor.Clip!.Samples.Max(MathF.Abs), peak * 0.48f, peak * 0.52f);

        Assert.Equal(before, File.ReadAllBytes(original)); // the asset itself is never written, moved or renamed
        window.Close();
        await AudioEditor2Tests.SettleAsync(studio);
    }

    [AvaloniaFact]
    public async Task Unsupported_assets_show_the_invalid_state_and_are_refused()
    {
        var (vm, _, _) = Session();
        var studio = vm.AudioEditor.Studio;
        var window = new EffectsStudioWindow { DataContext = studio };
        window.Show();
        var zone = window.FindControl<Border>("SourcesZone")!;

        var over = Raise(zone, DragDrop.DragOverEvent, AssetDrag("ambient/readme.txt"));
        Assert.Equal(DragDropEffects.None, over.DragEffects);
        Assert.Contains("dropbad", zone.Classes);
        Raise(zone, DragDrop.DragLeaveEvent, AssetDrag("ambient/readme.txt"));
        Assert.DoesNotContain("dropbad", zone.Classes);

        Assert.Equal(0, await studio.AddSourcesAsync(new[] { ("ambient/readme.txt", true), (Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid() + ".wav"), false) }));
        Assert.Empty(studio.Sources);
        Assert.Contains("readme.txt", studio.Status);
        Assert.False(vm.AudioEditor.HasClip);
        window.Close();
        await AudioEditor2Tests.SettleAsync(studio);
    }

    [AvaloniaFact]
    public async Task Several_waves_insert_where_dropped_reorder_remove_and_switch_the_processed_sound()
    {
        var (vm, _, soundDir) = Session("a.wav", "b.wav", "c.wav");
        string file = AudioEditor2Tests.WriteWave(Path.Combine(AudioEditor2Tests.TempFolder("pasta ç"), "disco d.wav"));
        var studio = vm.AudioEditor.Studio;

        Assert.Equal(2, await studio.AddSourcesAsync(new[] { ("ambient/a.wav", true), ("ambient/c.wav", true) }));
        Assert.Equal(1, await studio.AddSourcesAsync(new[] { ("ambient/b.wav", true) }, index: 1)); // the insertion line's position
        Assert.Equal(1, await studio.AddSourcesAsync(new[] { (file, false), ("ambient/a.wav", true) })); // duplicates are skipped
        Assert.Equal(new[] { "a.wav", "b.wav", "c.wav", "disco d.wav" }, studio.Sources.Select(s => s.Name));
        Assert.True(studio.Sources[0].IsActive); // the first drop loaded into the empty editor

        studio.MoveSource(studio.Sources[3], 0); // drag the last above the first
        studio.MoveSourceDownCommand.Execute(studio.Sources[1]);
        Assert.Equal(new[] { "disco d.wav", "b.wav", "a.wav", "c.wav" }, studio.Sources.Select(s => s.Name));

        studio.SetDropIndex(2);
        Assert.True(studio.Sources[2].InsertBefore);
        studio.SetDropIndex(4);
        Assert.True(studio.InsertAtEnd);
        studio.SetDropIndex(null);
        Assert.DoesNotContain(studio.Sources, s => s.InsertBefore);

        await studio.UseSourceCommand.ExecuteAsync(studio.Sources[0]);
        Assert.Equal("disco d.wav", vm.AudioEditor.FileName);
        Assert.Equal(new[] { true, false, false, false }, studio.Sources.Select(s => s.IsActive));

        studio.RemoveSourceCommand.Execute(studio.Sources[3]);
        Assert.Equal(3, studio.Sources.Count);
        Assert.True(File.Exists(Path.Combine(soundDir, "c.wav"))); // removing from the list never touches the file
        await AudioEditor2Tests.SettleAsync(studio);
    }

    [AvaloniaFact]
    public async Task Switching_sources_asks_before_discarding_edits()
    {
        var (vm, dialogs, _) = Session("a.wav", "b.wav");
        var studio = vm.AudioEditor.Studio;
        await studio.AddSourcesAsync(new[] { ("ambient/a.wav", true), ("ambient/b.wav", true) });
        studio.SelectedItem = EffectCatalog.Get("amplify");
        await studio.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.AudioEditor.CanUndo);

        dialogs.AskAnswer = false;
        Assert.False(await studio.UseSourceAsync(studio.Sources[1]));
        Assert.Equal("a.wav", vm.AudioEditor.FileName); // kept, edits intact
        Assert.True(vm.AudioEditor.CanUndo);
        Assert.True(studio.Sources[0].IsActive);

        dialogs.AskAnswer = true;
        Assert.True(await studio.UseSourceAsync(studio.Sources[1]));
        Assert.Equal("b.wav", vm.AudioEditor.FileName);
        await AudioEditor2Tests.SettleAsync(studio);
    }

    [AvaloniaFact]
    public async Task The_list_survives_closing_and_reopening_the_studio()
    {
        var (vm, _, _) = Session("a.wav");
        var studio = vm.AudioEditor.Studio;
        var first = new EffectsStudioWindow { DataContext = studio };
        first.Show();
        Raise(first, DragDrop.DropEvent, AssetDrag("ambient/a.wav"));
        await WaitFor(() => vm.AudioEditor.HasClip);
        first.Close();

        var second = new EffectsStudioWindow { DataContext = studio };
        second.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(second.FindControl<ListBox>("SourcesList")!.Items);
        second.Close();
        await AudioEditor2Tests.SettleAsync(studio);
    }

    [AvaloniaFact]
    public async Task Apply_and_preview_without_a_sound_say_so_instead_of_claiming_success()
    {
        var (vm, _, _) = Session();
        var studio = vm.AudioEditor.Studio;

        await studio.ApplyCommand.ExecuteAsync(null);
        Assert.StartsWith("Nothing to apply", studio.Status);
        studio.AddToChainCommand.Execute(null);
        await studio.ApplyChainCommand.ExecuteAsync(null);
        Assert.StartsWith("Nothing to apply", studio.Status);
        studio.PlayOriginalCommand.Execute(null);
        Assert.StartsWith("Nothing to play", studio.Status);
        await studio.PreviewCommand.ExecuteAsync(null);
        Assert.StartsWith("Nothing to preview", studio.Status);
        await AudioEditor2Tests.SettleAsync(studio);
    }

    [AvaloniaFact]
    public async Task Ctrl_Z_in_the_studio_window_undoes_its_apply()
    {
        var (vm, _, _) = Session("a.wav");
        var studio = vm.AudioEditor.Studio;
        var window = new EffectsStudioWindow { DataContext = studio };
        window.Show();
        await studio.AddSourcesAsync(new[] { ("ambient/a.wav", true) });
        float peak = vm.AudioEditor.Clip!.Samples.Max(MathF.Abs);
        studio.SelectedItem = EffectCatalog.Get("amplify");
        studio.Parameters[0].Value = -6;
        await studio.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.AudioEditor.Clip!.Samples.Max(MathF.Abs) < peak * 0.6f);

        window.Focus();
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Z, Avalonia.Input.RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(peak, vm.AudioEditor.Clip!.Samples.Max(MathF.Abs), 3);
        window.Close();
        await AudioEditor2Tests.SettleAsync(studio);
    }
}
