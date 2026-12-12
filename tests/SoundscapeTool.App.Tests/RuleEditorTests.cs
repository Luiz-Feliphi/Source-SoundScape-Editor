using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.App.Views;
using SoundscapeTool.Core.Model;

namespace SoundscapeTool.App.Tests;

/// <summary>The rule editor's tools: filter, problem badges, copy/paste of rules and properties, compare, presets, waves.</summary>
public sealed class RuleEditorTests
{
    private const string Sample = """
        "test.one"
        {
            "playlooping"
            {
                // the hum
                "volume" "0.5"
                "pitch" "90"
                "soundlevel" "SNDLVL_70dB"
                "custom_key" "kept"
                "wave" "ambient/hum.wav"
            }
            "playrandom"
            {
                "time" "5,10"
                "volume" "0.3,0.6"
                "pitch" "100"
                "position" "random"
                "rndwave"
                {
                    "wave" "ambient/a.wav"
                    // second one
                    "wave" "ambient/b.wav"
                    "wave" "ambient/c.wav"
                }
            }
            "playsoundscape"
            {
                "name" "test.missing"
                "volume" "1"
            }
        }
        """;

    [AvaloniaFact]
    public void The_engine_profile_decides_which_keys_the_editor_offers()
    {
        var (window, vm, _) = Open();
        try
        {
            static string[] Keys(MainViewModel m) => m.Editor!.Fields.Select(f => f.Key).ToArray();

            vm.SelectedRule = vm.Rules[0];
            Assert.DoesNotContain("origin", Keys(vm)); // no game: engine-source profile
            vm.SelectedRule = null;
            Assert.Equal(new[] { "Identity", "Transitions", "DSP", "Sound mixer" }, vm.Editor!.Groups.Select(g => g.Title));
            Assert.Contains("1.0", vm.Editor.Fields.Single(f => f.Key == "fadetime").QuickValues!);

            vm.Preview.SelectedProfile = vm.Preview.Profiles.Single(p => p.Profile?.Id == "source2013");
            Assert.Equal(new[] { "Identity", "DSP", "Sound mixer" }, vm.Editor!.Groups.Select(g => g.Title)); // TF2/CS:S: no fadetime

            vm.Preview.SelectedProfile = vm.Preview.Profiles.Single(p => p.Profile?.Id == "garrysmod");
            Assert.True(vm.Preview.ShowListenerOrigin);
            Assert.Equal(new[] { "Identity", "Transitions", "DSP", "Sound mixer" }, vm.Editor!.Groups.Select(g => g.Title));
            vm.SelectedRule = vm.Rules[0];
            Assert.Contains("origin", Keys(vm));
            Assert.Contains("radius", Keys(vm));
            vm.SelectedRule = vm.Rules[2];
            Assert.Contains("ambientoriginoverride", Keys(vm));
        }
        finally
        {
            vm.Preview.SelectedProfile = vm.Preview.Profiles[0];
            window.Close();
        }
    }

    private static (MainWindow Window, MainViewModel Vm, FakeDialogs Dialogs) Open()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sstool-uitest-files", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "soundscapes_rules.txt");
        File.WriteAllText(path, Sample);
        var window = new MainWindow();
        var dialogs = new FakeDialogs();
        var vm = new MainViewModel(dialogs);
        window.DataContext = vm;
        window.Show();
        vm.Initialize(new[] { path }, detectGames: false);
        vm.Game.SetActiveAsync(null).Wait();
        vm.ValidateNow();
        Assert.Equal(3, vm.Rules.Count);
        return (window, vm, dialogs);
    }

    [AvaloniaFact]
    public void The_filter_hides_rules_by_type_text_property_and_problems_without_changing_the_file()
    {
        var (window, vm, _) = Open();
        string before = vm.ActiveDocument!.Document.Script.ToText();

        vm.RuleFilter = "random";
        Assert.Equal(new[] { false, true, false }, vm.Rules.Select(r => r.IsShown));
        Assert.Equal("1 of 3 rules", vm.RuleFilterStatus);

        vm.RuleFilter = "hum";
        Assert.Equal(new[] { true, false, false }, vm.Rules.Select(r => r.IsShown));

        vm.RuleFilter = "has:soundlevel";
        Assert.Equal(new[] { true, false, false }, vm.Rules.Select(r => r.IsShown));

        vm.RuleFilter = "errors"; // the nested rule points at a soundscape nobody defines
        Assert.True(vm.Rules[2].IsShown);
        Assert.Contains("error", vm.Rules[2].ProblemText);

        vm.RuleFilter = string.Empty;
        Assert.All(vm.Rules, r => Assert.True(r.IsShown));
        Assert.Equal(before, vm.ActiveDocument.Document.Script.ToText());
        window.Close();
    }

    [AvaloniaFact]
    public async Task Copy_and_paste_rule_keeps_comments_and_unknown_keys_and_can_be_undone()
    {
        var (window, vm, dialogs) = Open();
        vm.SelectedRule = vm.Rules[0];
        await vm.CopyRuleCommand.ExecuteAsync(null);
        Assert.Contains("custom_key", dialogs.Clipboard);

        vm.SelectedRule = vm.Rules[2];
        vm.PasteRuleCommand.Execute(null);
        Assert.Equal(4, vm.Rules.Count);
        var pasted = Assert.IsType<LoopingRule>(vm.Rules[3].Rule);
        Assert.Equal("kept", pasted.Get("custom_key"));
        Assert.Equal(2, vm.ActiveDocument!.Document.Script.ToText().Split("// the hum").Length - 1);

        vm.UndoCommand.Execute(null);
        Assert.Equal(3, vm.Rules.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Pasting_properties_writes_only_what_the_target_reads_and_says_what_was_refused()
    {
        var (window, vm, _) = Open();
        vm.SelectedRule = vm.Rules[1]; // playrandom: time, volume, pitch, position
        vm.Editor!.CopyAllPropertiesCommand.Execute(null);

        vm.SelectedRule = vm.Rules[2]; // playsoundscape reads volume and position, not time or pitch
        vm.PastePropertiesCommand.Execute(null);
        var nested = (NestedRule)vm.Rules[2].Rule;
        Assert.Equal("0.3,0.6", nested.Volume);
        Assert.Equal("random", nested.Position);
        Assert.Null(nested.Get("time"));
        Assert.Null(nested.Get("pitch"));
        Assert.Contains("Not pasted", vm.StatusText);
        Assert.Contains("time", vm.StatusText);
        Assert.Equal("test.missing", nested.Name); // identity keys are never pasted

        vm.UndoCommand.Execute(null);
        Assert.Equal("1", ((NestedRule)vm.Rules[2].Rule).Volume);
        window.Close();
    }

    [AvaloniaFact]
    public void A_group_copy_takes_only_that_group()
    {
        var (window, vm, _) = Open();
        vm.SelectedRule = vm.Rules[0];
        Assert.Equal(new[] { "Audio", "Spatial", "Behaviour" }, vm.Editor!.Groups.Select(g => g.Title));
        vm.Editor.Groups.Single(g => g.Title == "Spatial").CopyCommand.Execute(null);

        vm.SelectedRule = vm.Rules[1];
        vm.PastePropertiesCommand.Execute(null);
        var random = (RandomRule)vm.Rules[1].Rule;
        Assert.Equal("SNDLVL_70dB", random.SoundLevel);
        Assert.Equal("0.3,0.6", random.Volume); // not in the copied group
        window.Close();
    }

    [AvaloniaFact]
    public async Task Compare_lists_the_differences_and_can_copy_values_across()
    {
        var (window, vm, dialogs) = Open();
        vm.SelectedRule = vm.Rules[0];
        await vm.CopyRuleCommand.ExecuteAsync(null);
        vm.SelectedRule = vm.Rules[1];
        dialogs.AskAnswer = true;
        await vm.CompareWithCopiedCommand.ExecuteAsync(null);

        Assert.Contains("type: playlooping ≠ playrandom", dialogs.LastMessage);
        Assert.Contains("pitch", dialogs.LastMessage);
        Assert.Equal("90", ((RandomRule)vm.Rules[1].Rule).Pitch);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Two_rules_picked_with_Ctrl_click_are_compared_without_copying()
    {
        var (window, vm, dialogs) = Open();
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Classes.Contains("rules"));
        vm.SelectedRule = vm.Rules[0];
        await vm.CopyRuleCommand.ExecuteAsync(null); // a copied rule does not wake the button up
        Assert.False(vm.CompareSelectedCommand.CanExecute(null));

        list.SelectedItem = vm.Rules[0];
        list.Selection.Select(1); // what Ctrl+click does
        for (int i = 0; i < 10; i++) // the game finishes loading and the rule list is rebuilt
        {
            await Task.Delay(30);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal(2, vm.SelectedRules.Count);
        Assert.All(list.GetVisualDescendants().OfType<ListBoxItem>().Take(2), item => Assert.True(item.IsSelected));
        Assert.Same(vm.Rules[0], vm.SelectedRule); // the editor keeps showing the first
        Assert.True(vm.CompareSelectedCommand.CanExecute(null));

        dialogs.AskAnswer = true;
        await vm.CompareSelectedCommand.ExecuteAsync(null);
        Assert.Contains("type: playlooping ≠ playrandom", dialogs.LastMessage);
        Assert.Contains("picked first", dialogs.LastMessage);
        Assert.Equal("90", ((RandomRule)vm.Rules[1].Rule).Pitch);

        list.SelectedItem = vm.Rules[1]; // a plain click leaves one
        Assert.Single(vm.SelectedRules);
        Assert.False(vm.CompareSelectedCommand.CanExecute(null));
        Assert.True(vm.CompareWithCopiedCommand.CanExecute(null)); // the Edit menu's way still works
        window.Close();
    }

    [AvaloniaFact]
    public void A_preset_adds_a_new_rule_and_leaves_the_others_alone()
    {
        var (window, vm, _) = Open();
        Assert.Contains(vm.Presets, p => p.Name == "Distant sound");
        string first = vm.ActiveDocument!.Document.Script.Soundscapes[0].Rules[0].Node.ToString();
        vm.SelectedRule = vm.Rules[0];

        vm.ApplyPresetCommand.Execute(vm.Presets.Single(p => p.Name == "Distant sound"));

        Assert.Equal(4, vm.Rules.Count);
        var added = Assert.IsType<RandomRule>(vm.Rules[1].Rule);
        Assert.Equal("random", added.Position);
        Assert.Equal("15,40", added.Time);
        Assert.Equal(first, vm.Rules[0].Rule.Node.ToString());
        window.Close();
    }

    [AvaloniaFact]
    public void Waves_can_be_reordered_copied_and_pasted_in_one_undo_step_each()
    {
        var (window, vm, _) = Open();
        vm.SelectedRule = vm.Rules[1];
        var editor = vm.Editor!;
        Assert.Equal("Waves · 3 entries", editor.WavesTitle);

        editor.MoveWaveDownCommand.Execute(editor.Waves[0]);
        var random = (RandomRule)vm.Rules[1].Rule;
        Assert.Equal(new[] { "ambient/b.wav", "ambient/a.wav", "ambient/c.wav" }, random.Waves);
        Assert.Contains("// second one", vm.ActiveDocument!.Document.Script.ToText()); // the comment travels with its entry

        vm.Editor!.CopyWavesCommand.Execute(null);
        vm.Editor.PasteWavesCommand.Execute(null);
        Assert.Equal(6, ((RandomRule)vm.Rules[1].Rule).Waves.Count);
        vm.UndoCommand.Execute(null);
        Assert.Equal(3, ((RandomRule)vm.Rules[1].Rule).Waves.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Focus_mode_hides_the_panels_and_brings_them_back_as_they_were()
    {
        var (window, vm, _) = Open();
        vm.ShowBottom = false;
        vm.ToggleFocusModeCommand.Execute(null);
        Assert.False(vm.ShowLeft || vm.ShowRight || vm.ShowBottom);
        vm.ToggleFocusModeCommand.Execute(null);
        Assert.True(vm.ShowLeft && vm.ShowRight);
        Assert.False(vm.ShowBottom);
        window.Close();
    }

    [AvaloniaFact]
    public void Problems_name_the_affected_rule_and_unchecked_references_are_reported_as_unverified()
    {
        var (window, vm, _) = Open();
        vm.ShowInfos = true;
        Assert.Contains(vm.Diagnostics, d => d.Where.Contains("rule 3 (playsoundscape)"));
        Assert.Contains(vm.Diagnostics, d => d.Code == "REF" && d.Message.Contains("not checked"));
        window.Close();
    }
}
