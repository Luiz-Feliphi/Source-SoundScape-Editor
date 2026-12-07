using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Editing;
using SoundscapeTool.Core.References;
using SoundscapeTool.Core.Validation;
using SoundscapeTool.KeyValues;
using SoundscapeTool.SourceFs.Indexing;

namespace SoundscapeTool.App.ViewModels;

/// <summary>MainViewModel: syncing the text editor with the model, snippets, and running validation and diagnostics.</summary>
public sealed partial class MainViewModel
{
    // ---------------------------------------------------------------- text editor sync

    /// <summary>Called by the text editor on every change; applied after a short pause as one undo step per burst.</summary>
    public void OnEditorTextChanged(string text)
    {
        if (_applyingText || ActiveDocument is null)
        {
            return;
        }

        _pendingText = text;
        _textTimer.Stop();
        _textTimer.Start();
    }

    private void ApplyPendingText()
    {
        _textTimer.Stop();
        if (_pendingText is not { } text || ActiveDocument is not { } item)
        {
            return;
        }

        _pendingText = null;
        _applyingText = true;
        try
        {
            if (item.Document.History.ReplaceText("Edit text", text, "text"))
            {
                AfterChange(item, SelectedRule?.Index);
            }
        }
        finally
        {
            _applyingText = false;
        }
    }

    /// <summary>Applies text typed but not yet applied (before switching files, saving or editing visually).</summary>
    public void FlushText()
    {
        if (_pendingText is not null)
        {
            ApplyPendingText();
        }
    }

    private void PushText()
    {
        if (ActiveDocument is { } item)
        {
            TextReplaced?.Invoke(item.Document.Script.ToText());
        }
    }

    /// <summary>Suggestions for the text editor, using the selected game's sounds and the open soundscapes.</summary>
    public IReadOnlyList<Suggestion> Complete(CompletionContext context) => ScriptCompletion.Suggest(
        context,
        CurrentSnippets(),
        query => Game.ActiveIndex?.Search(query, folderPrefix: AssetIndex.SoundFolder)
            .Where(e => e.Extension is ".wav" or ".mp3").Select(e => e.SoundPath) ?? Enumerable.Empty<string>(),
        AllSoundscapeNames());

    private SnippetCatalog? _snippets;
    private string _snippetSignature = "?";

    /// <summary>Built-in snippets plus the community's JSON files; reloaded by itself when those files change.</summary>
    private SnippetCatalog CurrentSnippets()
    {
        string signature = SnippetCatalog.Signature(AppPaths.SnippetsDirectory);
        if (_snippets is null || signature != _snippetSignature)
        {
            _snippets = SnippetCatalog.Load(AppPaths.SnippetsDirectory);
            _snippetSignature = signature;
            if (_snippets.Problems.Count > 0)
            {
                StatusText = "Snippets: " + _snippets.Problems[0] + (_snippets.Problems.Count > 1 ? $" (+{_snippets.Problems.Count - 1} more)" : string.Empty);
            }
        }

        return _snippets;
    }

    /// <summary>Opens the folder where snippet files go, creating it with an example the first time.</summary>
    [RelayCommand]
    private void OpenSnippetsFolder()
    {
        string folder = AppPaths.SnippetsDirectory;
        Directory.CreateDirectory(folder);
        string example = Path.Combine(folder, "my-snippets.json");
        if (Directory.GetFiles(folder, "*.json").Length == 0)
        {
            File.WriteAllText(example, SnippetCatalog.ExampleFile);
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText = $"Snippets folder: {folder}";
        }
    }

    private void RevealNode(ScriptDocument doc, KvNode node)
    {
        // While typed text is being applied the rules are re-selected; moving the caret then would disrupt typing.
        if (_applyingText)
        {
            return;
        }

        int offset = doc.Script.Document.OffsetOf(node);
        if (offset >= 0)
        {
            Dialogs.RevealInText(offset, node.Key.Length);
        }
    }

    // ---------------------------------------------------------------- validation

    private void ScheduleValidate()
    {
        _validateTimer.Stop();
        _validateTimer.Start();
    }

    /// <summary>Runs validation immediately instead of after the edit pause.</summary>
    public void ValidateNow() => Validate();

    private void Validate()
    {
        _validateTimer.Stop();
        var all = new List<DiagnosticItem>();
        foreach (var item in Documents)
        {
            var doc = item.Document;
            foreach (var d in SoundscapeValidator.Validate(doc.Script, Library, Preview.ActiveProfile))
            {
                all.Add(new DiagnosticItem(doc, d.Severity, d.Code, d.Message, d.Soundscape, d.Node));
            }

            if (Game.ActiveIndex is null)
            {
                // Unverified is not the same as missing: say so once per file instead of guessing.
                if (doc.Script.Soundscapes.Any(s => s.Rules.Any(r => r is not SoundscapeTool.Core.Model.NestedRule)))
                {
                    all.Add(new DiagnosticItem(doc, Severity.Info, "REF", "Wave references were not checked: choose a game in the Assets tab to find missing files.", null, null));
                }
            }
            else
            {
                foreach (var s in doc.Script.Soundscapes)
                {
                    foreach (var r in _checker.CheckSoundscape(s).Where(r => !r.IsPlayable))
                    {
                        var (text, _) = Describe.Reference(r);
                        var severity = r.Status is ReferenceStatus.Missing or ReferenceStatus.InvalidPath ? Severity.Error : Severity.Warning;
                        all.Add(new DiagnosticItem(doc, severity, "REF", $"{r.Value}: {text}", s, r.Node));
                    }
                }
            }
        }

        _allDiagnostics = all.OrderByDescending(d => d.Severity).ToList();
        FilterDiagnostics();
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(InfoCount));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(HasWarnings));
        ApplyRuleAnnotations();
    }

    private void FilterDiagnostics()
    {
        Diagnostics.Clear();
        foreach (var d in _allDiagnostics.Where(d => d.Severity switch
                 {
                     Severity.Error => ShowErrors,
                     Severity.Warning => ShowWarnings,
                     _ => ShowInfos,
                 }).Take(2000))
        {
            Diagnostics.Add(d);
        }
    }

    /// <summary>Selects the soundscape and rule of a diagnostic and shows its line in the text editor.</summary>
    [RelayCommand]
    private void GoToDiagnostic(DiagnosticItem? d)
    {
        if (d is null)
        {
            return;
        }

        var item = Documents.FirstOrDefault(x => ReferenceEquals(x.Document, d.Document));
        if (item is null)
        {
            return;
        }

        if (!string.IsNullOrEmpty(Filter))
        {
            Filter = string.Empty;
        }

        var soundscapeItem = d.Soundscape is null ? null : item.Soundscapes.FirstOrDefault(s => ReferenceEquals(s.Soundscape.Node, d.Soundscape.Node));
        SelectedTreeItem = (object?)soundscapeItem ?? item;
        if (d.Node is { } node)
        {
            var rule = Rules.FirstOrDefault(r => IsWithin(node, r.Rule.Node));
            SelectedRule = rule;
            if (View == EditorView.Visual)
            {
                View = EditorView.Split;
            }

            RevealNode(d.Document, node);
        }
    }

    private static bool IsWithin(KvNode node, KvNode ancestor)
    {
        for (var n = node; n is not null; n = n.Parent)
        {
            if (ReferenceEquals(n, ancestor))
            {
                return true;
            }
        }

        return false;
    }
}
