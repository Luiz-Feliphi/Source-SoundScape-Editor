using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Editing;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.App.ViewModels;

/// <summary>MainViewModel: opening, closing and switching documents, and running edits through undo/redo.</summary>
public sealed partial class MainViewModel
{
    // ---------------------------------------------------------------- documents

    private DocumentItem AddDocument(ScriptDocument document)
    {
        var item = new DocumentItem(document);
        Documents.Add(item);
        Library.Add(document.Script);
        document.History.Changed += (_, _) => OnHistoryChanged(item);
        ScheduleValidate();
        return item;
    }

    private void OnHistoryChanged(DocumentItem item)
    {
        item.RefreshTitle();
        if (ReferenceEquals(item, ActiveDocument))
        {
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(UndoText));
            OnPropertyChanged(nameof(RedoText));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
        }
    }

    public DocumentItem? OpenPath(string path, bool select = true)
    {
        var existing = Documents.FirstOrDefault(d => d.Document.Path is { } p && string.Equals(Path.GetFullPath(p), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (select)
            {
                SelectFirstSoundscape(existing);
            }

            return existing;
        }

        try
        {
            var item = AddDocument(ScriptDocument.Open(path));
            AddRecent(path);
            if (select)
            {
                SelectFirstSoundscape(item);
            }

            StatusText = $"Opened {path}";
            return item;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Cannot open {path}: {ex.Message}";
            return null;
        }
    }

    private void AddRecent(string path)
    {
        Settings.AddRecent(path);
        RecentFiles.Clear();
        foreach (var r in Settings.RecentFiles)
        {
            RecentFiles.Add(r);
        }
    }

    private void SelectFirstSoundscape(DocumentItem item)
    {
        SetActiveDocument(item);
        if (item.Soundscapes.FirstOrDefault() is { } first)
        {
            SelectedTreeItem = first;
        }
        else
        {
            SelectedTreeItem = item;
        }
    }

    private void SetActiveDocument(DocumentItem? item)
    {
        if (ReferenceEquals(item, ActiveDocument))
        {
            return;
        }

        FlushText();
        ActiveDocument = item;
        OnPropertyChanged(nameof(ActiveDocument));
        OnHistoryChanged(item ?? Documents.FirstOrDefault()!);
        OnPropertyChanged(nameof(WindowTitle));
        PushText();
        SaveCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedTreeItemChanged(object? value)
    {
        switch (value)
        {
            case SoundscapeItem s:
                SetActiveDocument(s.Owner);
                SelectedSoundscape = s;
                break;
            case DocumentItem d:
                SetActiveDocument(d);
                SelectedSoundscape = null;
                break;
        }
    }

    partial void OnSelectedSoundscapeChanged(SoundscapeItem? value)
    {
        RebuildRules(null);
        OnPropertyChanged(nameof(HasSoundscape));
        OnPropertyChanged(nameof(SoundscapeTitle));
        OnPropertyChanged(nameof(SoundscapeSubtitle));
        Preview.OnSelectionChanged(value?.Soundscape);
        if (value is not null && IsTextVisible)
        {
            RevealNode(value.Owner.Document, value.Soundscape.Node);
        }
    }

    partial void OnSelectedRuleChanged(RuleViewModel? value)
    {
        BuildEditor();
        OnPropertyChanged(nameof(HasRule));
        if (value is not null && IsTextVisible && SelectedSoundscape is { } s)
        {
            RevealNode(s.Owner.Document, value.Rule.Node);
        }
    }

    partial void OnFilterChanged(string value)
    {
        foreach (var d in Documents)
        {
            d.Rebuild(value);
        }
    }

    partial void OnViewChanged(EditorView value)
    {
        OnPropertyChanged(nameof(IsVisualVisible));
        OnPropertyChanged(nameof(IsTextVisible));
        OnPropertyChanged(nameof(IsViewVisual));
        OnPropertyChanged(nameof(IsViewText));
        OnPropertyChanged(nameof(IsViewSplit));
        if (value == EditorView.Visual)
        {
            FlushText();
        }
        else
        {
            PushText();
        }
    }

    partial void OnShowErrorsChanged(bool value) => FilterDiagnostics();

    partial void OnShowWarningsChanged(bool value) => FilterDiagnostics();

    partial void OnShowInfosChanged(bool value) => FilterDiagnostics();

    private void RebuildRules(int? selectIndex)
    {
        var picked = SelectedRules.OfType<RuleViewModel>().Select(r => r.Rule.Node).ToList();
        Rules.Clear();
        if (SelectedSoundscape is { } s)
        {
            int i = 0;
            foreach (var rule in s.Soundscape.Rules)
            {
                Rules.Add(new RuleViewModel(rule, i++, Preview));
            }
        }

        OnPropertyChanged(nameof(HasNoRules));
        ApplyRuleAnnotations();
        var target = selectIndex is { } idx && idx >= 0 && idx < Rules.Count ? Rules[idx] : null;
        if (ReferenceEquals(target, SelectedRule))
        {
            BuildEditor();
        }
        else
        {
            SelectedRule = target;
        }

        // Clearing the list left only one rule selected: pick the others again (Ctrl+click), in their order.
        if (picked.Count > 1 && target is not null)
        {
            foreach (var node in picked)
            {
                if (Rules.FirstOrDefault(r => ReferenceEquals(r.Rule.Node, node)) is { } rule && !SelectedRules.Contains(rule))
                {
                    SelectedRules.Add(rule);
                }
            }
        }
    }

    private void BuildEditor()
    {
        if (SelectedSoundscape is not { } s)
        {
            Editor = null;
            return;
        }

        Editor = SelectedRule is { } r ? EditorViewModel.ForRule(this, s.Soundscape, r.Rule) : EditorViewModel.ForSoundscape(this, s.Soundscape);
        ApplyReferences();
    }

    private void ApplyReferences() => Editor?.ApplyReferences(v => Game.ActiveIndex is null ? null : _checker.Check(v));

    public IReadOnlyList<string> AllSoundscapeNames() =>
        Library.AllSoundscapes.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    // ---------------------------------------------------------------- editing

    /// <summary>Runs an edit on the active document through its undo history, then refreshes everything that shows it.</summary>
    public void Edit(string label, Action action, string? mergeKey = null)
    {
        var item = SelectedSoundscape?.Owner ?? ActiveDocument;
        if (item is null)
        {
            return;
        }

        FlushText();
        if (item.Document.History.Edit(label, action, mergeKey))
        {
            AfterChange(item, keepRuleIndex: SelectedRule?.Index);
        }
    }

    private void AfterChange(DocumentItem item, int? keepRuleIndex)
    {
        var doc = item.Document;
        if (doc.ConsumeReplaced())
        {
            RebuildDocument(item, keepRuleIndex);
        }
        else
        {
            if (SelectedSoundscape is { } s && ReferenceEquals(s.Owner, item))
            {
                var rules = s.Soundscape.Rules;
                if (rules.Count != Rules.Count || rules.Where((r, i) => !ReferenceEquals(r.Node, Rules[i].Rule.Node)).Any())
                {
                    RebuildRules(keepRuleIndex);
                }
                else
                {
                    foreach (var r in Rules)
                    {
                        r.Refresh();
                    }

                    Editor?.Refresh();
                    ApplyReferences();
                }
            }

            item.RefreshTitle();
        }

        OnPropertyChanged(nameof(SoundscapeTitle));
        OnPropertyChanged(nameof(SoundscapeSubtitle));
        if (ReferenceEquals(item, ActiveDocument) && !_applyingText)
        {
            PushText();
        }

        ScheduleValidate();
        Preview.OnScriptEdited();
    }

    /// <summary>After undo, redo or text editing the tree is new: rebuild wrappers and restore the selection by name and index.</summary>
    private void RebuildDocument(DocumentItem item, int? keepRuleIndex)
    {
        string? name = SelectedSoundscape is { } s && ReferenceEquals(s.Owner, item) ? s.Name : null;
        int soundscapeIndex = SelectedSoundscape is { } s2 && ReferenceEquals(s2.Owner, item) ? item.Soundscapes.IndexOf(s2) : -1;
        item.Rebuild(Filter);
        item.RefreshTitle();
        if (soundscapeIndex < 0 && name is null)
        {
            return;
        }

        var target = item.Soundscapes.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal))
                     ?? (soundscapeIndex >= 0 && soundscapeIndex < item.Soundscapes.Count ? item.Soundscapes[soundscapeIndex] : item.Soundscapes.LastOrDefault());
        SelectedTreeItem = (object?)target ?? item;
        if (!ReferenceEquals(SelectedSoundscape, target))
        {
            SelectedSoundscape = target;
        }

        RebuildRules(keepRuleIndex);
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (ActiveDocument is { } item)
        {
            FlushText();
            if (item.Document.History.Undo())
            {
                AfterChange(item, SelectedRule?.Index);
            }
        }
    }

    private bool CanUndo() => ActiveDocument?.Document.History.CanUndo == true;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (ActiveDocument is { } item && item.Document.History.Redo())
        {
            AfterChange(item, SelectedRule?.Index);
        }
    }

    private bool CanRedo() => ActiveDocument?.Document.History.CanRedo == true;
}
