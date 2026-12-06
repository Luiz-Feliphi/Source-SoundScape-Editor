using SoundscapeTool.Core.Editing;
using SoundscapeTool.Core.Model;

namespace SoundscapeTool.Tests.Core;

public class EditHistoryTests
{
    private const string Text = "// keep me\n\"s\"\n{\n\t\"dsp\"\t\"1\"\n}\n";

    [Fact]
    public void UndoRestoresExactText()
    {
        var script = SoundscapeScript.Parse(Text);
        var history = new EditHistory(script);
        Assert.True(history.Edit("Add rule", () => script.Soundscapes[0].AddRule(RuleKind.Random)));
        Assert.NotEqual(Text, script.ToText());
        string edited = script.ToText();

        Assert.True(history.Undo());
        Assert.Equal(Text, script.ToText());
        Assert.True(history.Redo());
        Assert.Equal(edited, script.ToText());
    }

    [Fact]
    public void NoOpEditsAreNotRecorded()
    {
        var script = SoundscapeScript.Parse(Text);
        var history = new EditHistory(script);
        Assert.False(history.Edit("Nothing", () => script.Soundscapes[0].Dsp = "1"));
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void TypingMergesIntoOneStep()
    {
        var script = SoundscapeScript.Parse(Text);
        var history = new EditHistory(script);
        foreach (var v in new[] { "2", "23", "2" })
        {
            history.Edit("Change dsp", () => script.Soundscapes[0].Dsp = v, mergeKey: "dsp");
        }

        history.Undo();
        Assert.Equal(Text, script.ToText());
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void NewEditClearsRedo()
    {
        var script = SoundscapeScript.Parse(Text);
        var history = new EditHistory(script);
        history.Edit("a", () => script.Soundscapes[0].Dsp = "2");
        history.Undo();
        Assert.True(history.CanRedo);
        history.Edit("b", () => script.Soundscapes[0].Dsp = "3");
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void DirtyTracksTheSavePoint()
    {
        var script = SoundscapeScript.Parse(Text);
        var history = new EditHistory(script);
        Assert.False(history.IsDirty);
        history.Edit("a", () => script.Soundscapes[0].Dsp = "2");
        Assert.True(history.IsDirty);
        history.MarkSaved();
        Assert.False(history.IsDirty);
        history.Undo();
        Assert.True(history.IsDirty);
        history.Redo();
        Assert.False(history.IsDirty);
    }

    [Fact]
    public void TextEditsAreUndoableAndRaiseReplaced()
    {
        var script = SoundscapeScript.Parse(Text);
        var history = new EditHistory(script);
        int replaced = 0;
        script.DocumentReplaced += (_, _) => replaced++;

        history.ReplaceText("Text edit", Text.Replace("\"1\"", "\"5\""));
        Assert.Equal("5", script.Soundscapes[0].Dsp);
        history.Undo();
        Assert.Equal("1", script.Soundscapes[0].Dsp);
        Assert.Equal(2, replaced);
    }

    [Fact]
    public void CapacityDropsOldestSteps()
    {
        var script = SoundscapeScript.Parse(Text);
        var history = new EditHistory(script, capacity: 3);
        for (int i = 2; i < 8; i++)
        {
            int v = i;
            history.Edit("e", () => script.Soundscapes[0].Dsp = v.ToString());
        }

        int undos = 0;
        while (history.Undo())
        {
            undos++;
        }

        Assert.Equal(3, undos);
        Assert.Equal("4", script.Soundscapes[0].Dsp);
    }
}
