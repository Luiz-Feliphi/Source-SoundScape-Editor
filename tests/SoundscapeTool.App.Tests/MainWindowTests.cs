using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using SoundscapeTool.App;
using SoundscapeTool.App.Services;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.App.Views;
using SoundscapeTool.Core.Model;

[assembly: AvaloniaTestApplication(typeof(SoundscapeTool.App.Tests.TestAppBuilder))]

// One application for the whole run. Per-test isolation resets the dispatcher and the font manager between tests, and a
// render queued by a window still open then fails ("fonts:SystemFonts" not found) inside whichever test happens to be ending.
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]

namespace SoundscapeTool.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        // Keep settings, installations and caches out of the user profile.
        string home = Path.Combine(Path.GetTempPath(), "sstool-uitests-" + Environment.ProcessId);
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("SOUNDSCAPETOOL_HOME", home);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(home, recursive: true);
                Directory.Delete(Path.Combine(Path.GetTempPath(), "sstool-uitest-files"), recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: a file may still be open.
            }
        };
        return AppBuilder.Configure<SoundscapeApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}

/// <summary>Answers dialogs without user interaction.</summary>
internal sealed class FakeDialogs : IDialogs
{
    public string? PromptAnswer { get; set; }

    public bool? AskAnswer { get; set; } = true;

    public string? SavePath { get; set; }

    public List<string> Messages { get; } = new();

    public (int Offset, int Length)? Revealed { get; private set; }

    public Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool allowMultiple = true, string? startingFolder = null) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    public string? OpenFolderAnswer { get; set; }

    public Task<string?> OpenFolderAsync(string title) => Task.FromResult(OpenFolderAnswer);

    public string? ChoiceAnswer { get; set; }

    public List<string> ChoicesOffered { get; } = new();

    public Task<string?> ChooseAsync(string title, string message, IReadOnlyList<DialogChoice> choices)
    {
        ChoicesOffered.Clear();
        ChoicesOffered.AddRange(choices.Select(c => c.Id));
        return Task.FromResult(ChoiceAnswer);
    }

    public Task<string?> SaveFileAsync(string title, string suggestedName) => Task.FromResult(SavePath);

    public Task<bool?> AskAsync(string title, string message, string yes, string no, bool allowCancel)
    {
        LastMessage = message;
        return Task.FromResult(AskAnswer);
    }

    public Task<string?> PromptAsync(string title, string message, string initial) => Task.FromResult<string?>(PromptAnswer ?? initial);

    public Task ShowMessageAsync(string title, string message)
    {
        Messages.Add(message);
        LastMessage = message;
        return Task.CompletedTask;
    }

    public string Clipboard { get; private set; } = string.Empty;

    /// <summary>The text of the last AskAsync or ShowMessageAsync.</summary>
    public string LastMessage { get; private set; } = string.Empty;

    public Task SetClipboardAsync(string text)
    {
        Clipboard = text;
        return Task.CompletedTask;
    }

    public void RevealInText(int offset, int length) => Revealed = (offset, length);

    public void ShowAssets()
    {
    }
}

public sealed class MainWindowTests
{
    private const string Sample = """
        // test file
        "test.one"
        {
            "dsp" "1"
            "playlooping"
            {
                "volume" "0.5"
                "wave" "ambient/a.wav"
            }
            "playrandom"
            {
                "time" "5,10"
                "volume" "0.4,0.6"
                "pitch" "100"
                "rndwave"
                {
                    "wave" "ambient/b1.wav"
                    "wave" "ambient/b2.wav"
                    "wave" "ambient/b3.wav"
                }
                "mystery" "kept"
            }
        }
        "test.two"
        {
            "playsoundscape"
            {
                "name" "test.one"
                "volume" "0.5"
            }
        }
        """;

    private static string CorpusFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "tests", "corpus", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException(name);
    }

    /// <summary>Writes a file in a temporary folder so tests can edit and save it.</summary>
    private static string TempCopy(string text, string name = "soundscapes_test.txt")
    {
        string dir = Path.Combine(Path.GetTempPath(), "sstool-uitest-files", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static (MainWindow Window, MainViewModel Vm, FakeDialogs Dialogs) Open(params string[] files)
    {
        var window = new MainWindow();
        var dialogs = new FakeDialogs();
        var vm = new MainViewModel(dialogs);
        window.DataContext = vm;
        window.Show();
        vm.Initialize(files, detectGames: false);
        return (window, vm, dialogs);
    }

    private static TextEditor Editor(MainWindow window) => window.FindControl<TextEditor>("TextEditor")!;

    [AvaloniaFact]
    public void Panels_saved_too_small_open_at_their_minimum_size()
    {
        var window = new MainWindow { Width = 1480, Height = 920 };
        var vm = new MainViewModel(new FakeDialogs());
        vm.Settings.RightPanelWidth = 130; // as saved after dragging Properties almost shut
        vm.Settings.BottomPanelHeight = 50;
        window.DataContext = vm;
        window.Show();
        vm.Initialize(new[] { CorpusFile("soundscapes_coast.txt") }, detectGames: false);
        window.UpdateLayout();

        var body = window.FindControl<Grid>("BodyGrid")!;
        var center = window.FindControl<Grid>("CenterGrid")!;
        Assert.True(body.ColumnDefinitions[4].ActualWidth >= 260, $"Properties {body.ColumnDefinitions[4].ActualWidth}");
        Assert.True(center.RowDefinitions[2].ActualHeight >= 170, $"Audio preview {center.RowDefinitions[2].ActualHeight}");

        vm.ShowRight = false; // hiding must still collapse the panel completely
        window.UpdateLayout();
        Assert.Equal(0, body.ColumnDefinitions[4].ActualWidth);
        window.Close();
    }

    [AvaloniaFact]
    public void A_narrow_rule_card_puts_its_preview_controls_on_a_second_line_instead_of_over_the_title()
    {
        var window = new MainWindow { Width = 1480, Height = 920 };
        var vm = new MainViewModel(new FakeDialogs());
        window.DataContext = vm;
        window.Show();
        vm.Initialize(new[] { TempCopy(Sample) }, detectGames: false);
        window.UpdateLayout();

        Avalonia.Controls.StackPanel Controls() => window.GetVisualDescendants().OfType<Avalonia.Controls.StackPanel>()
            .First(p => p.Classes.Contains("ruleControls") && p.DataContext is RuleViewModel { IsRandom: true });
        bool Overlap()
        {
            var controls = Controls();
            var info = ((Avalonia.Controls.Grid)controls.Parent!).Children.OfType<Avalonia.Controls.StackPanel>().Single(c => Avalonia.Controls.Grid.GetColumn(c) == 2 && !c.Classes.Contains("ruleControls"));
            var a = info.Bounds;
            var b = controls.Bounds;
            Assert.True(a.Width > 100, $"the title has {a.Width} px left");
            return a.Intersects(b);
        }

        Assert.Equal(0, Avalonia.Controls.Grid.GetRow(Controls())); // wide: one line
        Assert.False(Overlap());

        window.Width = 1000; // the window's minimum: the editor column is squeezed between the side panels
        vm.Settings.LeftPanelWidth = 300;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Equal(1, Avalonia.Controls.Grid.GetRow(Controls()));
        Assert.False(Overlap());
        window.Close();
    }

    [AvaloniaFact]
    public void Window_opens_a_corpus_file_and_shows_its_rules()
    {
        string path = CorpusFile("soundscapes_2fort.txt");
        var (window, vm, _) = Open(path);

        Assert.Single(vm.Documents);
        Assert.NotNull(vm.SelectedSoundscape);
        var expected = SoundscapeScript.Load(path).Soundscapes[0];
        Assert.Equal(expected.Name, vm.SelectedSoundscape!.Name);
        Assert.Equal(expected.Rules.Count, vm.Rules.Count);
        Assert.NotNull(vm.Editor);
        Assert.Equal(File.ReadAllText(path), Editor(window).Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Editing_a_field_updates_the_text_and_undo_restores_it()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        vm.SelectedRule = vm.Rules[0];
        var volume = vm.Editor!.Fields.Single(f => f.Key == "volume");
        Assert.Equal("0.5", volume.Text);

        volume.Text = "0.33";
        Assert.Contains("\"volume\" \"0.33\"", Editor(window).Text);
        Assert.True(vm.ActiveDocument!.Document.IsDirty);
        Assert.Contains("// test file", Editor(window).Text);

        vm.UndoCommand.Execute(null);
        Assert.Equal(Sample, Editor(window).Text);
        Assert.False(vm.ActiveDocument.Document.IsDirty);
        Assert.Equal("test.one", vm.SelectedSoundscape!.Name);
        Assert.Equal(0, vm.SelectedRule!.Index);
        Assert.Equal("0.5", vm.Editor!.Fields.Single(f => f.Key == "volume").Text);

        vm.RedoCommand.Execute(null);
        Assert.Contains("\"volume\" \"0.33\"", Editor(window).Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Typing_in_the_text_editor_rebuilds_the_visual_editor()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        Assert.Equal(2, vm.Rules.Count);

        string nl = Sample.Contains("\r\n") ? "\r\n" : "\n";
        string anchor = "\"mystery\" \"kept\"" + nl + "    }";
        Assert.Contains(anchor, Sample);
        string edited = Sample.Replace(anchor, anchor + nl + "    \"playlooping\"" + nl + "    {" + nl + "        \"volume\" \"1\"" + nl + "        \"wave\" \"ambient/c.wav\"" + nl + "    }");
        Editor(window).Document.Text = edited;
        vm.FlushText();

        Assert.Equal(3, vm.Rules.Count);
        Assert.Equal("c.wav", vm.Rules[2].Title);
        Assert.Equal(edited, vm.ActiveDocument!.Document.Script.ToText());

        vm.UndoCommand.Execute(null);
        Assert.Equal(2, vm.Rules.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Rule_commands_add_duplicate_move_and_delete()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        vm.SelectedRule = vm.Rules[1];

        vm.AddLoopingCommand.Execute(null);
        Assert.Equal(3, vm.Rules.Count);
        Assert.Equal("LOOP", vm.SelectedRule!.Kind);
        Assert.Equal(2, vm.SelectedRule.Index);

        vm.MoveRuleUpCommand.Execute(null);
        Assert.Equal(1, vm.SelectedRule!.Index);
        Assert.Equal("RANDOM", vm.Rules[2].Kind);

        vm.DuplicateRuleCommand.Execute(null);
        Assert.Equal(4, vm.Rules.Count);

        vm.RemoveRuleCommand.Execute(null);
        Assert.Equal(3, vm.Rules.Count);
        Assert.Equal("RANDOM", vm.SelectedRule!.Kind); // the next rule is selected after a delete
        vm.SelectedRule = vm.Rules[1];
        vm.RemoveRuleCommand.Execute(null);
        Assert.Equal(2, vm.Rules.Count);
        Assert.Equal(new[] { "LOOP", "RANDOM" }, vm.Rules.Select(r => r.Kind));

        // Everything outside the rules, including the comment and the unknown key, is still there.
        string text = Editor(window).Text;
        Assert.Contains("// test file", text);
        Assert.Contains("\"mystery\" \"kept\"", text);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(text, "\"wave\" \"ambient/b\\d.wav\"").Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Rndwave_entries_keep_every_duplicate_key_and_can_be_edited()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        vm.SelectedRule = vm.Rules[1];
        var editor = vm.Editor!;
        Assert.Equal(3, editor.Waves.Count);
        Assert.Contains(editor.Unknown, u => u.Contains("mystery"));

        editor.Waves[1].Text = "ambient/changed.wav";
        Assert.Contains("\"wave\" \"ambient/b1.wav\"", Editor(window).Text);
        Assert.Contains("\"wave\" \"ambient/changed.wav\"", Editor(window).Text);
        Assert.Contains("\"wave\" \"ambient/b3.wav\"", Editor(window).Text);

        vm.AddWaveToSelectedRandom("ambient/new.wav");
        Assert.Equal(4, vm.Editor!.Waves.Count);

        vm.Editor.RemoveWaveCommand.Execute(vm.Editor.Waves[0]);
        Assert.DoesNotContain("b1.wav", Editor(window).Text);
        Assert.Equal(3, vm.Editor.Waves.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Number_fields_follow_their_sliders_and_can_become_a_random_range()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        vm.SelectedRule = vm.Rules[0];
        var volume = vm.Editor!.Fields.Single(f => f.Key == "volume");

        // The text drives the sliders...
        Assert.True(volume.ShowSliders);
        Assert.Equal(0.5, volume.Min);
        Assert.False(volume.IsRangeMode);

        // ...and the sliders write the file.
        volume.Min = 0.25;
        Assert.Equal("0.25", volume.Text);
        Assert.Contains("\"volume\" \"0.25\"", Editor(window).Text);

        volume.IsRangeMode = true;
        Assert.Equal("0.25,0.25", volume.Text);
        volume.Max = 0.9;
        Assert.Equal("0.25,0.9", volume.Text);
        volume.Min = 0.95; // the range never inverts
        Assert.Equal("0.95,0.95", volume.Text);

        // Typing a range moves the sliders; text the sliders cannot read leaves them hidden.
        volume.Text = "0.4,0.8";
        Assert.True(volume.IsRangeMode);
        Assert.Equal((0.4, 0.8), (volume.Min, volume.Max));
        volume.Text = "SOMETHING";
        Assert.False(volume.ShowSliders);

        volume.ApplyQuickCommand.Execute("0.75");
        Assert.True(volume.ShowSliders);
        Assert.False(volume.IsRangeMode);
        Assert.Equal(0.75, volume.Min);
        window.Close();
    }

    [AvaloniaFact]
    public void Properties_are_grouped_and_an_empty_soundscape_offers_the_first_rule()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        vm.SelectedRule = vm.Rules[0];
        var titles = vm.Editor!.Groups.Select(g => g.Title).ToList();
        Assert.Equal(new[] { "Audio", "Spatial", "Behaviour" }, titles);
        Assert.Equal(vm.Editor.Fields.Count, vm.Editor.Groups.Sum(g => g.Fields.Count));
        Assert.Equal("Audio", vm.Editor.Fields.Single(f => f.Key == "pitch").Group);
        Assert.Equal("Audio", vm.Editor.Fields.Single(f => f.Key == "wave").Group);

        Assert.False(vm.HasNoRules);
        while (vm.Rules.Count > 0)
        {
            vm.SelectedRule = vm.Rules[0];
            vm.RemoveRuleCommand.Execute(null);
        }

        Assert.True(vm.HasNoRules);
        vm.AddRandomCommand.Execute(null);
        Assert.False(vm.HasNoRules);
        Assert.Equal("Timing", vm.Editor!.Fields.Single(f => f.Key == "time").Group);
        Assert.Equal(RuleKind.Random, vm.SelectedRule!.Rule.Kind);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_sound_dropped_on_the_rules_asks_what_it_should_become()
    {
        var (window, vm, dialogs) = Open(TempCopy(Sample));
        string text() => Editor(window).Text;

        // On a random rule: offered to join its rndwave list.
        dialogs.ChoiceAnswer = "add";
        await vm.DropWaveOnRulesAsync("ambient/new.wav", vm.Rules[1]);
        Assert.Equal(new[] { "add", "loop", "random" }, dialogs.ChoicesOffered);
        Assert.Contains("\"ambient/new.wav\"", text());
        Assert.Equal(2, vm.Rules.Count);

        // On a loop: offered to replace its wave, keeping the other keys.
        dialogs.ChoiceAnswer = "replace";
        await vm.DropWaveOnRulesAsync("ambient/replaced.wav", vm.Rules[0]);
        Assert.Equal(new[] { "replace", "loop", "random" }, dialogs.ChoicesOffered);
        Assert.DoesNotContain("ambient/a.wav", text());
        Assert.Contains("\"ambient/replaced.wav\"", text());
        Assert.Contains("\"volume\" \"0.5\"", text());

        // Anywhere else: a new rule after the selected one.
        dialogs.ChoiceAnswer = "loop";
        await vm.DropWaveOnRulesAsync("ambient/loop.wav", null);
        Assert.Equal(new[] { "loop", "random" }, dialogs.ChoicesOffered);
        Assert.Equal(3, vm.Rules.Count);
        // It lands right after the selected rule and becomes the selection.
        Assert.Equal("ambient/loop.wav", ((LoopingRule)vm.SelectedRule!.Rule).Wave);
        Assert.Equal(1, vm.SelectedRule.Index);

        dialogs.ChoiceAnswer = "random";
        await vm.DropWaveOnRulesAsync("ambient/rnd.wav", null);
        Assert.Equal(4, vm.Rules.Count);
        Assert.Equal(new[] { "ambient/rnd.wav" }, ((RandomRule)vm.SelectedRule!.Rule).Waves);
        Assert.Equal(2, vm.SelectedRule.Index);

        // Cancelling changes nothing; one undo reverts one drop.
        dialogs.ChoiceAnswer = null;
        await vm.DropWaveOnRulesAsync("ambient/none.wav", null);
        Assert.DoesNotContain("none.wav", text());
        vm.UndoCommand.Execute(null);
        Assert.Equal(3, vm.Rules.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void A_soundscape_lists_the_rules_that_nest_it_and_each_one_can_be_opened()
    {
        var (window, vm, _) = Open(TempCopy(Sample));
        Assert.Equal("test.one", vm.SelectedSoundscape!.Name);
        Assert.Null(vm.SelectedRule);

        var user = Assert.Single(vm.Editor!.UsedBy);
        Assert.Equal("test.two", user.Title);
        Assert.Contains("rule 1", user.Detail);
        Assert.Contains("volume 0.5", user.Detail);
        Assert.True(vm.Editor.HasUsedBy);

        user.GoCommand.Execute(null);
        Assert.Equal("test.two", vm.SelectedSoundscape!.Name);
        Assert.IsType<NestedRule>(vm.SelectedRule!.Rule);
        Assert.Equal("test.one", ((NestedRule)vm.SelectedRule.Rule).Name);

        // A soundscape nobody nests says so; a rule's own panel has no such list.
        vm.SelectedRule = null;
        Assert.True(vm.Editor!.HasNoUsers);
        Assert.False(vm.Editor.ShowUsedBy && vm.Editor.HasUsedBy);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Save_writes_the_text_and_clears_the_dirty_flag()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        vm.SelectedRule = vm.Rules[0];
        vm.Editor!.Fields.Single(f => f.Key == "volume").Text = "0.75";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.ActiveDocument!.Document.IsDirty);
        int at = Sample.IndexOf("\"volume\" \"0.5\"", StringComparison.Ordinal);
        string expected = Sample[..at] + "\"volume\" \"0.75\"" + Sample[(at + "\"volume\" \"0.5\"".Length)..];
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
        window.Close();
    }

    [AvaloniaFact]
    public void Each_editor_view_gets_the_whole_editor_area()
    {
        var (window, vm, _) = Open(TempCopy(Sample));
        var columns = window.FindControl<Grid>("EditorGrid")!.ColumnDefinitions;

        vm.View = EditorView.Text;
        Assert.Equal(0, columns[0].Width.Value);
        Assert.True(columns[2].Width.IsStar);

        vm.View = EditorView.Visual;
        Assert.True(columns[0].Width.IsStar);
        Assert.Equal(0, columns[2].Width.Value);

        vm.View = EditorView.Split;
        Assert.True(columns[0].Width.IsStar && columns[2].Width.IsStar);
        window.Close();
    }

    [AvaloniaFact]
    public void Typing_in_the_text_editor_pairs_suggests_and_keeps_the_caret()
    {
        var (window, vm, dialogs) = Open(TempCopy(Sample));
        vm.View = EditorView.Text;
        vm.SelectedRule = vm.Rules[0];
        Dispatcher.UIThread.RunJobs();
        var editor = Editor(window);
        int at = editor.Text.IndexOf("\"volume\"", StringComparison.Ordinal);
        editor.Document.Insert(at, "\n");
        editor.CaretOffset = at;

        editor.TextArea.PerformTextInput("\"");
        Assert.Equal('"', editor.Document.GetCharAt(editor.CaretOffset));
        editor.TextArea.PerformTextInput("p");
        editor.TextArea.PerformTextInput("i");
        Assert.Contains("pitch", window.Assist.OpenSuggestions);

        int caret = editor.CaretOffset;
        var revealed = dialogs.Revealed;
        vm.FlushText();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(caret, editor.CaretOffset);
        Assert.Equal(revealed, dialogs.Revealed);
        window.Close();
    }

    [AvaloniaFact]
    public async Task New_soundscape_is_added_and_selected()
    {
        string path = TempCopy(Sample);
        var (window, vm, dialogs) = Open(path);
        dialogs.PromptAnswer = "test.three";

        await vm.AddSoundscapeCommand.ExecuteAsync(null);

        Assert.Equal("test.three", vm.SelectedSoundscape!.Name);
        Assert.Equal(3, vm.ActiveDocument!.Soundscapes.Count);
        Assert.Contains("\"test.three\"", Editor(window).Text);

        vm.UndoCommand.Execute(null);
        Assert.Equal(2, vm.ActiveDocument.Soundscapes.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Reference_library_lists_a_chosen_folder_and_inserts_a_soundscape()
    {
        string folder = Path.Combine(Path.GetTempPath(), "sstool-uitest-files", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "soundscapes_ref.txt"), Sample);

        string path = TempCopy("\"empty.one\"\n{\n\t\"dsp\"\t\"1\"\n}\n");
        var (window, vm, dialogs) = Open(path);
        dialogs.OpenFolderAnswer = folder;

        await vm.ReferenceLibrary.ChooseFolderCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.ReferenceLibrary.Entries.Count);
        var entry = vm.ReferenceLibrary.Entries.First(e => e.Name == "test.one");
        vm.ReferenceLibrary.SelectedEntry = entry;

        vm.ReferenceLibrary.InsertCommand.Execute(null);

        Assert.Equal(2, vm.ActiveDocument!.Soundscapes.Count);
        var imported = vm.ActiveDocument.Soundscapes[1];
        Assert.Equal("test.one", imported.Name);
        Assert.Same(imported, vm.SelectedSoundscape);
        // The clone is independent: editing the reference's own script must not touch the imported copy.
        Assert.NotSame(entry.Soundscape.Node, imported.Soundscape.Node);
        window.Close();
    }

    [AvaloniaFact]
    public void Problems_list_navigates_to_the_rule()
    {
        string text = Sample.Replace("\"wave\" \"ambient/a.wav\"", string.Empty);
        string path = TempCopy(text);
        var (window, vm, dialogs) = Open(path);
        vm.SelectedRule = vm.Rules[1];
        vm.ValidateNow();

        var problem = vm.Diagnostics.FirstOrDefault(d => d.Code == "SS006");
        Assert.NotNull(problem);

        vm.GoToDiagnosticCommand.Execute(problem);
        Assert.Equal("test.one", vm.SelectedSoundscape!.Name);
        Assert.Equal(0, vm.SelectedRule!.Index);
        Assert.NotNull(dialogs.Revealed);
        var (offset, length) = dialogs.Revealed!.Value;
        Assert.Equal("playlooping", Editor(window).Text.Substring(offset, length));
        window.Close();
    }

    [AvaloniaFact]
    public void Nested_soundscape_names_resolve_through_open_files()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        vm.SelectedTreeItem = vm.ActiveDocument!.Soundscapes[1];
        vm.SelectedRule = vm.Rules[0];

        var name = vm.Editor!.Fields.Single(f => f.Key == "name");
        Assert.Contains("test.one", name.Suggestions);
        Assert.Contains("2 rule(s)", name.Reading);

        Assert.True(vm.Editor.IsNested);
        vm.Editor.OpenNestedCommand.Execute(null);
        Assert.Equal("test.one", vm.SelectedSoundscape!.Name);
        window.Close();
    }

    [AvaloniaFact]
    public void Filter_hides_soundscapes_that_do_not_match()
    {
        string path = TempCopy(Sample);
        var (window, vm, _) = Open(path);
        vm.Filter = "two";
        Assert.Single(vm.ActiveDocument!.Soundscapes);
        Assert.Equal("test.two", vm.ActiveDocument.Soundscapes[0].Name);
        vm.Filter = string.Empty;
        Assert.Equal(2, vm.ActiveDocument.Soundscapes.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Every_corpus_soundscape_and_rule_opens_in_the_editor_without_changing_the_files()
    {
        string folder = Path.GetDirectoryName(CorpusFile("soundscapes_2fort.txt"))!;
        string[] files = Directory.GetFiles(folder, "*.txt").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        var (window, vm, _) = Open(files);
        Assert.Equal(files.Length, vm.Documents.Count);

        int soundscapes = 0, rules = 0;
        foreach (var doc in vm.Documents.ToList())
        {
            foreach (var item in doc.Soundscapes.ToList())
            {
                vm.SelectedTreeItem = item;
                Assert.Equal(item.Soundscape.Rules.Count, vm.Rules.Count);
                Assert.NotNull(vm.Editor);
                soundscapes++;
                foreach (var rule in vm.Rules.ToList())
                {
                    vm.SelectedRule = rule;
                    Assert.NotNull(vm.Editor);
                    Assert.All(vm.Editor!.Fields, f => Assert.False(string.IsNullOrEmpty(f.Reading)));
                    rules++;
                }
            }

            Assert.False(doc.Document.IsDirty);
            Assert.Equal(File.ReadAllText(doc.Document.Path!), doc.Document.Script.ToText());
        }

        vm.ValidateNow();
        Assert.True(soundscapes > 500, $"only {soundscapes} soundscapes");
        Assert.True(rules > 2000, $"only {rules} rules");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Rebuild_manifest_adds_the_scripts_of_the_folder_and_keeps_existing_entries()
    {
        string scripts = Path.Combine(Path.GetTempPath(), "sstool-uitest-files", Guid.NewGuid().ToString("N"), "scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "soundscapes_a.txt"), Sample);
        File.WriteAllText(Path.Combine(scripts, "soundscapes_b.txt"), "\"b.one\"\n{\n}\n");
        File.WriteAllText(Path.Combine(scripts, "notes.txt"), "not a soundscape");
        string manifestPath = Path.Combine(scripts, "soundscapes_manifest.txt");
        File.WriteAllText(manifestPath,
            "// keep me\n\"soundscaples_manifest\"\n{\n\t\"file\"\t\"scripts/soundscapes_a.txt\"\n\t\"file\"\t\"scripts/soundscapes_vpk_only.txt\"\n}\n");

        var (window, vm, dialogs) = Open(Path.Combine(scripts, "soundscapes_a.txt"));
        dialogs.AskAnswer = true;
        await vm.RebuildManifestCommand.ExecuteAsync(null);

        var manifest = SoundscapeManifest.Parse(File.ReadAllText(manifestPath));
        Assert.Equal(new[] { "scripts/soundscapes_a.txt", "scripts/soundscapes_vpk_only.txt", "scripts/soundscapes_b.txt" }, manifest.Files);
        Assert.StartsWith("// keep me", File.ReadAllText(manifestPath));

        // Running it again changes nothing and says so.
        await vm.RebuildManifestCommand.ExecuteAsync(null);
        Assert.Contains("already lists every soundscape script", dialogs.Messages[^1]);
        Assert.Contains("soundscapes_vpk_only.txt", dialogs.Messages[^1]);
        window.Close();
    }

    [AvaloniaFact]
    public void Hiding_panels_and_resetting_the_layout()
    {
        var (window, vm, _) = Open();
        vm.ShowLeft = false;
        vm.ShowRight = false;
        vm.ShowBottom = false;
        var body = window.FindControl<Avalonia.Controls.Grid>("BodyGrid")!;
        Assert.Equal(0, body.ColumnDefinitions[0].Width.Value);
        Assert.Equal(0, body.ColumnDefinitions[4].Width.Value);

        vm.ResetLayoutCommand.Execute(null);
        Assert.True(vm.ShowLeft && vm.ShowRight && vm.ShowBottom);
        Assert.Equal(270, body.ColumnDefinitions[0].Width.Value);
        Assert.Equal(340, body.ColumnDefinitions[4].Width.Value);
        window.Close();
    }
}

/// <summary>Uses a real Steam game when one is installed (Garry's Mod or Team Fortress 2); otherwise passes trivially.</summary>
public sealed class InstalledGameTests
{
    private static SoundscapeTool.SourceFs.Installations.GameInstallation? FindGame()
    {
        try
        {
            return SoundscapeTool.SourceFs.Installations.SteamDiscovery.FindInstallations()
                .FirstOrDefault(i => i.SteamAppId is 4000 or 440 && i.Exists);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [AvaloniaFact]
    public async Task Asset_browser_lists_searches_and_locates_sounds_of_an_installed_game()
    {
        var game = FindGame();
        if (game is null)
        {
            return;
        }

        var window = new SoundscapeTool.App.Views.MainWindow();
        var vm = new MainViewModel(new FakeDialogs());
        window.DataContext = vm;
        window.Show();
        vm.Initialize(Array.Empty<string>(), detectGames: false);
        vm.Game.Store.Add(game);
        vm.Assets.ReloadInstallations();
        vm.Assets.SelectedInstallation = vm.Assets.Installations.Single(i => i.Installation.Id == game.Id);

        // Indexing runs on a worker thread; pump the dispatcher until it is done.
        var until = DateTime.UtcNow.AddMinutes(3);
        while ((vm.Game.ActiveIndex is null || vm.Game.IsIndexing) && DateTime.UtcNow < until)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
        }

        Assert.NotNull(vm.Game.ActiveIndex);
        Assert.True(vm.Game.ActiveIndex!.DistinctCount > 1000);

        vm.Assets.SearchText = "ambient wind";
        await vm.Assets.RefreshTask;
        Assert.NotEmpty(vm.Assets.Items);
        Assert.All(vm.Assets.Items, i => Assert.Contains("wind", i.SoundPath));

        // A wave used by the corpus: the reference checker finds it in the game.
        var entry = vm.Game.ActiveIndex.Search("ambient/").First();
        var reference = vm.Game.CreateChecker().Check(entry.SoundPath);
        Assert.True(reference.IsPlayable);
        var missing = vm.Game.CreateChecker().Check("ambient/this_file_does_not_exist_123.wav");
        Assert.Equal(SoundscapeTool.Core.References.ReferenceStatus.Missing, missing.Status);

        vm.Assets.Locate(entry.SoundPath);
        Assert.Equal(entry.Folder + "/", vm.Assets.CurrentFolder);
        await vm.Assets.RefreshTask;
        Assert.Contains(vm.Assets.Items, i => i.Entry?.Path == entry.Path);
        Assert.Equal(entry.Path, vm.Assets.SelectedItem?.Entry?.Path);

        // The clip cache reads the file through the active game (loose or VPK).
        var clip = vm.Audio.Clips.Load(entry.SoundPath);
        Assert.True(clip.Ok, clip.Error);
        window.Close();
    }

    /// <summary>Plays a soundscape on the real audio device (opt-in: set SSTOOL_AUDIO_TESTS=1).</summary>
    [AvaloniaFact]
    public async Task Preview_plays_stops_and_reports_through_the_view_model()
    {
        var game = FindGame();
        if (game is null || Environment.GetEnvironmentVariable("SSTOOL_AUDIO_TESTS") != "1")
        {
            return;
        }

        var window = new SoundscapeTool.App.Views.MainWindow();
        var vm = new MainViewModel(new FakeDialogs());
        window.DataContext = vm;
        window.Show();
        vm.Game.Store.Add(game);
        await vm.Game.SetActiveAsync(game);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var index = vm.Game.ActiveIndex!;
        var loop = index.Search("ambient/", ".wav").First(e => e.Size > 100_000);
        var shot = index.Search("ambient/", ".wav").First(e => e.Size is > 5_000 and < 100_000);

        string text = $$"""
            "ui.preview"
            {
                "playlooping"
                {
                    "volume" "0.2"
                    "wave" "{{loop.SoundPath}}"
                }
                "playrandom"
                {
                    "time" "0.4,0.6"
                    "volume" "0.2"
                    "pitch" "100"
                    "rndwave"
                    {
                        "wave" "{{shot.SoundPath}}"
                    }
                }
            }
            """;
        string dir = Path.Combine(Path.GetTempPath(), "sstool-uitest-files", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "soundscapes_ui.txt");
        File.WriteAllText(path, text);
        vm.Initialize(new[] { path }, detectGames: false);
        vm.Preview.MasterVolume = 0.15;

        await vm.Preview.StartAsync(vm.SelectedSoundscape!.Soundscape, restart: true);
        Assert.True(vm.Preview.IsPlaying, vm.Preview.Status);
        for (int i = 0; i < 40; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
        }

        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.NotEmpty(vm.Preview.ActiveSounds);
        Assert.Contains(vm.Preview.Events, e => e.Kind == "LoopStarted");
        Assert.Contains(vm.Preview.Events, e => e.Kind == "RandomPlayed");
        // Every playing sound lights up the rule it comes from (a loop file without a loop point may already be over).
        var snapshot = vm.Audio.Engine!.Snapshot();
        Assert.NotEmpty(snapshot.Sounds);
        foreach (var sound in snapshot.Sounds.Where(x => x.PositionSeconds > 0.15))
        {
            Assert.Contains(vm.Rules, r => r.IsActive && sound.Origin.Involves(r.Rule.Node));
        }
        Assert.NotEmpty(vm.Preview.Timeline.Segments);

        // Mute is preview-only: the file text does not change.
        string before = vm.ActiveDocument!.Document.Script.ToText();
        vm.Rules[0].IsMuted = true;
        Assert.Equal(before, vm.ActiveDocument.Document.Script.ToText());

        vm.Preview.StopCommand.Execute(null);
        for (int i = 0; i < 10; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }

        Assert.False(vm.Preview.IsPlaying);
        Assert.Equal(0, vm.Audio.Mixer!.VoiceCount);
        vm.Dispose();
        window.Close();
    }
}
