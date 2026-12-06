using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.Core.Model;

namespace SoundscapeTool.App.ViewModels;

/// <summary>MainViewModel: adding/duplicating/removing soundscapes and rules, view/layout commands, and disposal.</summary>
public sealed partial class MainViewModel
{
    // ---------------------------------------------------------------- soundscape and rule commands

    [RelayCommand]
    private async Task AddSoundscape()
    {
        var item = SelectedSoundscape?.Owner ?? ActiveDocument;
        if (item is null)
        {
            NewFile();
            return;
        }

        if (item.Document.IsReadOnly)
        {
            StatusText = "This file comes from a game archive: use Save As to keep your changes.";
        }

        string? name = await Dialogs.PromptAsync("New soundscape", "Name:", item.Document.Script.UniqueName("new.soundscape"));
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        Soundscape? created = null;
        var after = SelectedSoundscape?.Soundscape;
        FlushText();
        if (item.Document.History.Edit("Add soundscape", () => created = item.Document.Script.AddSoundscape(name.Trim(), after)))
        {
            AfterChange(item, null);
            item.Rebuild(Filter);
            SelectedTreeItem = item.Soundscapes.FirstOrDefault(s => created is not null && ReferenceEquals(s.Soundscape.Node, created.Node));
        }
    }

    /// <summary>Clones a soundscape found in the Reference tab into the active document, under a name that is free there.</summary>
    public void ImportFromReference(Soundscape source)
    {
        var item = SelectedSoundscape?.Owner ?? ActiveDocument;
        if (item is null)
        {
            NewFile();
            item = ActiveDocument;
        }

        if (item is null)
        {
            return;
        }

        if (item.Document.IsReadOnly)
        {
            StatusText = "This file comes from a game archive: use Save As to keep your changes.";
        }

        string name = item.Document.Script.UniqueName(source.Name);
        Soundscape? created = null;
        var after = SelectedSoundscape?.Soundscape;
        FlushText();
        if (item.Document.History.Edit("Insert from reference", () => created = item.Document.Script.ImportSoundscape(source, name, after)))
        {
            AfterChange(item, null);
            item.Rebuild(Filter);
            SelectedTreeItem = item.Soundscapes.FirstOrDefault(s => created is not null && ReferenceEquals(s.Soundscape.Node, created.Node));
            StatusText = $"Inserted \"{name}\" from the reference library.";
        }
    }

    [RelayCommand(CanExecute = nameof(HasSoundscape))]
    private void DuplicateSoundscape()
    {
        if (SelectedSoundscape is not { } s)
        {
            return;
        }

        var item = s.Owner;
        Soundscape? created = null;
        FlushText();
        if (item.Document.History.Edit("Duplicate soundscape", () => created = item.Document.Script.DuplicateSoundscape(s.Soundscape, item.Document.Script.UniqueName(s.Name + "_copy"))))
        {
            item.Rebuild(Filter);
            AfterChange(item, null);
            SelectedTreeItem = item.Soundscapes.FirstOrDefault(x => created is not null && ReferenceEquals(x.Soundscape.Node, created.Node));
        }
    }

    [RelayCommand(CanExecute = nameof(HasSoundscape))]
    private async Task RemoveSoundscape()
    {
        if (SelectedSoundscape is not { } s)
        {
            return;
        }

        if (await Dialogs.AskAsync("Delete soundscape", $"Delete {s.Name}? You can undo this.", "Delete", "Cancel", false) != true)
        {
            return;
        }

        var item = s.Owner;
        int index = item.Soundscapes.IndexOf(s);
        FlushText();
        if (item.Document.History.Edit("Delete soundscape", () => item.Document.Script.RemoveSoundscape(s.Soundscape)))
        {
            item.Rebuild(Filter);
            SelectedTreeItem = item.Soundscapes.Count == 0 ? item : item.Soundscapes[Math.Min(index, item.Soundscapes.Count - 1)];
            AfterChange(item, null);
        }
    }

    [RelayCommand]
    private void AddLooping() => AddRule(RuleKind.Looping);

    [RelayCommand]
    private void AddRandom() => AddRule(RuleKind.Random);

    [RelayCommand]
    private void AddNested() => AddRule(RuleKind.Nested);

    private void AddRule(RuleKind kind)
    {
        if (SelectedSoundscape is not { } s)
        {
            StatusText = "Select a soundscape first.";
            return;
        }

        int after = SelectedRule?.Index ?? Rules.Count - 1;
        Edit("Add " + SoundscapeRule.KeyFor(kind), () => s.Soundscape.AddRule(kind, after));
        RebuildRules(Math.Min(after + 1, Rules.Count - 1));
    }

    [RelayCommand(CanExecute = nameof(HasRule))]
    private void DuplicateRule()
    {
        if (SelectedSoundscape is { } s && SelectedRule is { } r)
        {
            int index = r.Index;
            Edit("Duplicate rule", () => s.Soundscape.DuplicateRule(r.Rule));
            RebuildRules(index + 1);
        }
    }

    [RelayCommand(CanExecute = nameof(HasRule))]
    private void RemoveRule()
    {
        if (SelectedSoundscape is { } s && SelectedRule is { } r)
        {
            int index = r.Index;
            Edit("Delete rule", () => s.Soundscape.RemoveRule(r.Rule));
            RebuildRules(Math.Min(index, Rules.Count - 1));
        }
    }

    [RelayCommand(CanExecute = nameof(HasRule))]
    private void MoveRuleUp() => MoveRule(-1);

    [RelayCommand(CanExecute = nameof(HasRule))]
    private void MoveRuleDown() => MoveRule(1);

    private void MoveRule(int delta)
    {
        if (SelectedSoundscape is not { } s || SelectedRule is not { } r)
        {
            return;
        }

        int target = r.Index + delta;
        if (target < 0 || target >= Rules.Count)
        {
            return;
        }

        Edit("Move rule", () => s.Soundscape.MoveRule(r.Rule, target));
        RebuildRules(target);
    }

    /// <summary>Drag and drop reordering in the rule list.</summary>
    public void MoveRuleTo(RuleViewModel rule, int target)
    {
        if (SelectedSoundscape is { } s && target != rule.Index)
        {
            Edit("Move rule", () => s.Soundscape.MoveRule(rule.Rule, target));
            RebuildRules(Math.Clamp(target, 0, Rules.Count - 1));
        }
    }

    [RelayCommand]
    private void ShowSoundscapeSettings() => SelectedRule = null;

    [RelayCommand]
    private void SetView(string? view) => View = Enum.TryParse<EditorView>(view, out var v) ? v : EditorView.Visual;

    [RelayCommand]
    private void ResetLayout()
    {
        ShowLeft = ShowRight = ShowBottom = true;
        Settings.LeftPanelWidth = 270;
        Settings.RightPanelWidth = 340;
        Settings.BottomPanelHeight = 260;
        LayoutResetRequested?.Invoke();
    }

    [RelayCommand]
    private void PlayPause()
    {
        if (Preview.IsPlaying && !Preview.IsPaused)
        {
            Preview.PauseCommand.Execute(null);
        }
        else
        {
            Preview.PlayCommand.Execute(null);
        }
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(SelectedRule))
        {
            DuplicateRuleCommand.NotifyCanExecuteChanged();
            RemoveRuleCommand.NotifyCanExecuteChanged();
            MoveRuleUpCommand.NotifyCanExecuteChanged();
            MoveRuleDownCommand.NotifyCanExecuteChanged();
            CopyRuleCommand.NotifyCanExecuteChanged();
            CompareWithCopiedCommand.NotifyCanExecuteChanged();
            PastePropertiesCommand.NotifyCanExecuteChanged();
            SaveRuleAsPresetCommand.NotifyCanExecuteChanged();
        }
        else if (e.PropertyName == nameof(Editor))
        {
            OnPropertyChanged(nameof(HasEditor));
        }
        else if (e.PropertyName == nameof(SelectedSoundscape))
        {
            DuplicateSoundscapeCommand.NotifyCanExecuteChanged();
            RemoveSoundscapeCommand.NotifyCanExecuteChanged();
            PasteRuleCommand.NotifyCanExecuteChanged();
        }
    }

    public void Dispose()
    {
        FlushText();
        Settings.OpenFiles = Documents.Select(d => d.Document.Path).Where(p => p is not null && !Documents.First(d => d.Document.Path == p).Document.IsReadOnly).Select(p => p!).ToList();
        Settings.Save();
        Preview.Dispose();
        Audio.Dispose();
    }
}
