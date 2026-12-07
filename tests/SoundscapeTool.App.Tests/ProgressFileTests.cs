using System.IO.Compression;
using Avalonia.Headless.XUnit;
using SoundscapeTool.App.Services;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.Audio;

namespace SoundscapeTool.App.Tests;

public sealed class ProgressFileTests
{
    private const string Script = """
        "test.one"
        {
            "playlooping"
            {
                "volume" "0.5"
                "wave" "ambient/a.wav"
            }
            "playlooping"
            {
                "volume" "0.3"
                "wave" "ambient/b.wav"
            }
        }
        """;

    private static string TempFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sstool-uitest-files", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static MainViewModel NewSession(FakeDialogs dialogs, params string[] files)
    {
        var vm = new MainViewModel(dialogs);
        vm.Initialize(files, detectGames: false);
        return vm;
    }

    [AvaloniaFact]
    public async Task A_progress_file_brings_back_unsaved_text_the_selection_and_the_audio_editor_work()
    {
        string dir = TempFolder();
        string script = Path.Combine(dir, "soundscapes_test.txt");
        File.WriteAllText(script, Script);
        string ssp = Path.Combine(dir, "SoundScapeProgress.ssp");

        var dialogs = new FakeDialogs { SavePath = ssp };
        var vm = NewSession(dialogs, script);
        vm.SelectedRule = vm.Rules[1];
        vm.DuplicateRuleCommand.Execute(null);
        Assert.True(vm.ActiveDocument!.Document.IsDirty);
        string editedText = vm.ActiveDocument.Document.Script.ToText();

        var samples = Enumerable.Range(0, 2000).Select(i => MathF.Sin(i * 0.01f) * 0.987654f).ToArray();
        vm.AudioEditor.LoadClip(new AudioClip(samples, 1, 22050, -1, "test", true), "my.wav");
        vm.AudioEditor.SetSelection(100, 400);
        vm.AudioEditor.AddAsSoundCommand.Execute(null);
        vm.AudioEditor.DestinationFolder = "custom/test";

        await vm.SaveProgressAsCommand.ExecuteAsync(null);
        Assert.True(File.Exists(ssp));
        Assert.Equal(ssp, vm.ProgressPath);

        var restored = NewSession(new FakeDialogs());
        Assert.True(await restored.LoadProgressAsync(ssp));

        var doc = Assert.Single(restored.Documents).Document;
        Assert.Equal(script, doc.Path);
        Assert.True(doc.IsDirty);
        Assert.Equal(editedText, doc.Script.ToText());
        Assert.Equal(2, restored.SelectedRule?.Index);

        var editor = restored.AudioEditor;
        Assert.Equal("my.wav", editor.FileName);
        Assert.Equal(samples, editor.Clip!.Samples); // stored as float: no loss
        Assert.Equal("custom/test", editor.DestinationFolder);
        var segment = Assert.Single(editor.Segments);
        Assert.Equal((100, 400), (segment.Start, segment.End));
        Assert.Equal(ssp, restored.ProgressPath);
    }

    [AvaloniaFact]
    public async Task A_progress_file_without_its_sound_restores_the_rest_and_says_the_audio_was_not_identified()
    {
        string dir = TempFolder();
        string script = Path.Combine(dir, "soundscapes_test.txt");
        File.WriteAllText(script, Script);
        string ssp = Path.Combine(dir, "broken.ssp");

        var vm = NewSession(new FakeDialogs { SavePath = ssp }, script);
        vm.AudioEditor.LoadClip(new AudioClip(new float[200], 1, 22050, -1, "test", true), "gone.wav");
        await vm.SaveProgressAsCommand.ExecuteAsync(null);
        using (var zip = ZipFile.Open(ssp, ZipArchiveMode.Update))
        {
            zip.GetEntry("audio.bin")!.Delete();
        }

        var dialogs = new FakeDialogs();
        var restored = NewSession(dialogs);
        Assert.True(await restored.LoadProgressAsync(ssp));

        Assert.Equal(script, Assert.Single(restored.Documents).Document.Path);
        Assert.Null(restored.AudioEditor.Clip);
        Assert.Contains(dialogs.Messages, m => m.Contains("not identified", StringComparison.Ordinal) && m.Contains("gone.wav", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task A_progress_file_given_on_the_command_line_is_kept_for_loading_not_opened_as_a_script()
    {
        string dir = TempFolder();
        string script = Path.Combine(dir, "soundscapes_test.txt");
        File.WriteAllText(script, Script);
        string ssp = Path.Combine(dir, "Opened.SSP");
        await NewSession(new FakeDialogs { SavePath = ssp }, script).SaveProgressAsCommand.ExecuteAsync(null);

        var vm = NewSession(new FakeDialogs(), ssp);

        Assert.Equal(ssp, vm.StartupProgressPath);
        Assert.DoesNotContain(vm.Documents, d => string.Equals(d.Document.Path, ssp, StringComparison.OrdinalIgnoreCase));
        Assert.True(await vm.LoadProgressAsync(vm.StartupProgressPath!));
        Assert.Equal(script, Assert.Single(vm.Documents).Document.Path);
    }

    [AvaloniaFact]
    public async Task Autosave_writes_the_automatic_file_only_while_there_is_unsaved_work()
    {
        File.Delete(MainViewModel.AutosavePath);
        var vm = NewSession(new FakeDialogs());

        await vm.AutosaveAsync();
        Assert.False(File.Exists(MainViewModel.AutosavePath));

        vm.AudioEditor.LoadClip(new AudioClip(new float[100], 1, 22050, -1, "test", true), "a.wav");
        await vm.AutosaveAsync();
        Assert.True(File.Exists(MainViewModel.AutosavePath));

        File.Delete(MainViewModel.AutosavePath);
    }
}
