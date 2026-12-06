using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Editing;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.References;
using SoundscapeTool.Core.Validation;
using SoundscapeTool.KeyValues;
using SoundscapeTool.Preview;
using SoundscapeTool.SourceFs.Indexing;

namespace SoundscapeTool.App.ViewModels;

public enum EditorView
{
    Visual,
    Text,
    Split,
}

public sealed class DiagnosticItem
{
    public DiagnosticItem(ScriptDocument document, Severity severity, string code, string message, Soundscape? soundscape, KvNode? node)
    {
        Document = document;
        Severity = severity;
        Code = code;
        Message = message;
        Soundscape = soundscape;
        Node = node;
    }

    public ScriptDocument Document { get; }

    public Severity Severity { get; }

    public string Code { get; }

    public string Message { get; }

    public Soundscape? Soundscape { get; }

    public KvNode? Node { get; }

    public string Where => $"{Document.FileName}{(Soundscape is null ? string.Empty : " › " + Soundscape.Name)}";

    public string SeverityText => Severity.ToString().ToUpperInvariant();

    public IBrush Brush => Severity switch
    {
        Severity.Error => Palette.Error,
        Severity.Warning => Palette.Warning,
        _ => Palette.Info,
    };
}

/// <summary>The window's state: open files, selection, editing (visual and text), validation, preview and assets.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherTimer _validateTimer;
    private readonly DispatcherTimer _textTimer;
    private ReferenceChecker _checker;
    private string? _lastGameId;
    private string? _pendingText;
    private bool _applyingText;

    [ObservableProperty]
    private object? _selectedTreeItem;

    [ObservableProperty]
    private SoundscapeItem? _selectedSoundscape;

    [ObservableProperty]
    private RuleViewModel? _selectedRule;

    [ObservableProperty]
    private EditorViewModel? _editor;

    [ObservableProperty]
    private string _filter = string.Empty;

    [ObservableProperty]
    private string _statusText = "Ready.";

    [ObservableProperty]
    private EditorView _view = EditorView.Visual;

    [ObservableProperty]
    private bool _showLeft = true;

    [ObservableProperty]
    private bool _showRight = true;

    [ObservableProperty]
    private bool _showBottom = true;

    [ObservableProperty]
    private bool _showErrors = true;

    [ObservableProperty]
    private bool _showWarnings = true;

    [ObservableProperty]
    private bool _showInfos;

    [ObservableProperty]
    private int _leftTab;

    [ObservableProperty]
    private int _bottomTab;

    public MainViewModel(IDialogs dialogs)
    {
        Dialogs = dialogs;
        Settings = AppSettings.Load();
        Game = new GameService();
        Audio = new AudioService(path => Game.ReadFile(path));
        Preview = new PreviewViewModel(this, Audio, Settings);
        Assets = new AssetBrowserViewModel(this, Game, Audio);
        AudioEditor = new AudioEditorViewModel(this);
        ReferenceLibrary = new ReferenceLibraryViewModel(this, dialogs);
        _checker = Game.CreateChecker();
        _validateTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => Validate());
        _textTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => ApplyPendingText());
        Game.Changed += () => Dispatcher.UIThread.Post(OnGameChanged);
    }

    /// <summary>Raised when the text editor must show new text (file switched or the model changed).</summary>
    public event Action<string>? TextReplaced;

    /// <summary>Raised when the window should restore the default panel sizes.</summary>
    public event Action? LayoutResetRequested;

    public IDialogs Dialogs { get; }

    public AppSettings Settings { get; }

    public GameService Game { get; }

    public AudioService Audio { get; }

    public PreviewViewModel Preview { get; }

    public AudioEditorViewModel AudioEditor { get; }

    public AssetBrowserViewModel Assets { get; }

    public ReferenceLibraryViewModel ReferenceLibrary { get; }

    public SoundscapeLibrary Library { get; } = new();

    public ObservableCollection<DocumentItem> Documents { get; } = new();

    public ObservableCollection<RuleViewModel> Rules { get; } = new();

    public ObservableCollection<DiagnosticItem> Diagnostics { get; } = new();

    public ObservableCollection<string> RecentFiles { get; } = new();

    private List<DiagnosticItem> _allDiagnostics = new();

    public DocumentItem? ActiveDocument { get; private set; }

    public string WindowTitle => ActiveDocument is null
        ? "Soundscape Tool"
        : $"{(ActiveDocument.Document.IsDirty ? "● " : string.Empty)}{ActiveDocument.Document.FileName} — Soundscape Tool";

    public bool IsVisualVisible => View != EditorView.Text;

    public bool IsTextVisible => View != EditorView.Visual;

    public bool IsViewVisual => View == EditorView.Visual;

    public bool IsViewText => View == EditorView.Text;

    public bool IsViewSplit => View == EditorView.Split;

    public bool HasEditor => Editor is not null;

    public bool HasErrors => ErrorCount > 0;

    public bool HasWarnings => WarningCount > 0;

    public bool HasSoundscape => SelectedSoundscape is not null;

    public bool HasRule => SelectedRule is not null;

    /// <summary>A soundscape is open but has no rules yet: the list shows the "add your first rule" cards.</summary>
    public bool HasNoRules => SelectedSoundscape is not null && Rules.Count == 0;

    public string SoundscapeTitle => SelectedSoundscape?.Name ?? "No soundscape selected";

    public string SoundscapeSubtitle => SelectedSoundscape is null
        ? "Open a soundscape file or create a new one."
        : $"{SelectedSoundscape.Owner.Document.FileName} · {SelectedSoundscape.Summary}" +
          (SelectedSoundscape.Soundscape.Dsp is { } dsp ? $" · dsp {dsp}" : string.Empty);

    public int ErrorCount => _allDiagnostics.Count(d => d.Severity == Severity.Error);

    public int WarningCount => _allDiagnostics.Count(d => d.Severity == Severity.Warning);

    public int InfoCount => _allDiagnostics.Count(d => d.Severity == Severity.Info);

    public string GameStatus => Game.Status;

    public string UndoText => ActiveDocument?.Document.History.UndoLabel is { } l ? "Undo " + l : "Undo";

    public string RedoText => ActiveDocument?.Document.History.RedoLabel is { } l ? "Redo " + l : "Redo";

    // ---------------------------------------------------------------- start-up

    /// <param name="detectGames">Look for Steam games when none is registered (first run).</param>
    public void Initialize(IReadOnlyList<string> args, bool detectGames = true)
    {
        foreach (var r in Settings.RecentFiles)
        {
            RecentFiles.Add(r);
        }

        Assets.ReloadInstallations();
        var active = Settings.ActiveInstallationId is { } id ? Game.Store.Find(id) : null;
        active ??= Game.Installations.FirstOrDefault(i => i.Exists);
        if (Game.Installations.Count == 0 && detectGames)
        {
            Game.Detect();
            Assets.ReloadInstallations();
            active = Game.Installations.FirstOrDefault(i => i.Exists);
        }

        if (active is not null)
        {
            Assets.SelectedInstallation = Assets.Installations.FirstOrDefault(i => i.Installation.Id == active.Id);
        }

        var files = args.Where(File.Exists).ToList();
        if (files.Count == 0)
        {
            files = Settings.OpenFiles.Where(File.Exists).ToList();
        }

        foreach (var f in files)
        {
            OpenPath(f, select: false);
        }

        if (Documents.Count == 0)
        {
            AddDocument(ScriptDocument.New());
        }

        SelectFirstSoundscape(Documents[0]);
    }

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
        var target = selectIndex is { } idx && idx >= 0 && idx < Rules.Count ? Rules[idx] : null;
        if (ReferenceEquals(target, SelectedRule))
        {
            BuildEditor();
        }
        else
        {
            SelectedRule = target;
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
            foreach (var d in SoundscapeValidator.Validate(doc.Script, Library))
            {
                all.Add(new DiagnosticItem(doc, d.Severity, d.Code, d.Message, d.Soundscape, d.Node));
            }

            if (Game.ActiveIndex is not null)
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

    // ---------------------------------------------------------------- game

    private void OnGameChanged()
    {
        if (Game.Active?.Id != _lastGameId)
        {
            _lastGameId = Game.Active?.Id;
            Audio.Clips.Clear();
            Audio.SetDspPresets(Game.ReadDspPresets());
        }

        _checker = Game.CreateChecker();
        Assets.OnGameChanged();
        AudioEditor.OnGameChanged();
        OnPropertyChanged(nameof(GameStatus));
        ApplyReferences();
        ScheduleValidate();
        LoadGameScriptsCommand.NotifyCanExecuteChanged();
    }

    // ---------------------------------------------------------------- preview hooks

    public void RefreshRuleControls() => RebuildRules(SelectedRule?.Index);

    public void UpdateRuleActivity(PreviewSnapshot snap)
    {
        foreach (var r in Rules)
        {
            double level = 0;
            bool active = false;
            foreach (var s in snap.Sounds)
            {
                if (s.Origin.Involves(r.Rule.Node))
                {
                    active = true;
                    level = Math.Max(level, s.Audible ? s.EngineVolume : 0);
                }
            }

            r.IsActive = active;
            r.Level = level;
        }
    }

    public IReadOnlyList<(KvNode Lane, string Label, IBrush Brush)> TimelineLanes()
    {
        var soundscape = Library.Find(Preview.PlayingName) ?? SelectedSoundscape?.Soundscape;
        if (soundscape is null)
        {
            return Array.Empty<(KvNode, string, IBrush)>();
        }

        return soundscape.Rules.Select(r => (r.Node, $"{r.Key} · {RuleViewModel.TitleOf(r)}", r switch
        {
            LoopingRule => Palette.Loop,
            RandomRule => Palette.Random,
            _ => Palette.Nested,
        })).ToList();
    }

    public void UseWave(string soundPath)
    {
        switch (Editor?.Rule)
        {
            case LoopingRule when Editor.WaveField is { } field:
                field.Assign(soundPath);
                StatusText = "Wave set to " + soundPath;
                break;
            case RandomRule:
                AddWaveToSelectedRandom(soundPath);
                StatusText = "Added " + soundPath;
                break;
            default:
                StatusText = "Select a playlooping or playrandom rule to use this sound.";
                break;
        }
    }

    /// <summary>
    /// A sound dropped on the rule list: asks what it should become (a new loop, a new random rule, another wave of the
    /// random rule it was dropped on, or the wave of the loop it was dropped on) and does it as one undo step.
    /// </summary>
    public async Task DropWaveOnRulesAsync(string wave, RuleViewModel? target)
    {
        if (SelectedSoundscape is not { } s)
        {
            StatusText = "Select a soundscape first, then drop the sound on its rules.";
            return;
        }

        var choices = new List<DialogChoice>();
        if (target?.Rule is RandomRule)
        {
            choices.Add(new DialogChoice("add", $"Add to \"{target.Title}\"", "Another possible sound of this playrandom rule (rndwave)."));
        }

        if (target?.Rule is LoopingRule)
        {
            choices.Add(new DialogChoice("replace", $"Replace the wave of \"{target.Title}\"", "Keeps this playlooping rule's volume, pitch and position."));
        }

        choices.Add(new DialogChoice("loop", "New loop (playlooping)", "Plays this sound continuously."));
        choices.Add(new DialogChoice("random", "New random rule (playrandom)", "Plays this sound now and then, at random intervals."));

        string? choice = await Dialogs.ChooseAsync("Use this sound", wave, choices);
        if (choice is null)
        {
            return;
        }

        int after = target?.Index ?? SelectedRule?.Index ?? Rules.Count - 1;
        switch (choice)
        {
            case "add" when target?.Rule is RandomRule random:
                Edit("Add wave", () => random.AddWave(wave));
                RebuildRules(target.Index);
                break;
            case "replace" when target?.Rule is LoopingRule loop:
                Edit("Change wave", () => loop.Wave = wave);
                RebuildRules(target.Index);
                break;
            case "loop":
                Edit("Add playlooping", () => ((LoopingRule)s.Soundscape.AddRule(RuleKind.Looping, after)).Wave = wave);
                RebuildRules(Math.Min(after + 1, Rules.Count - 1));
                break;
            case "random":
                Edit("Add playrandom", () => ((RandomRule)s.Soundscape.AddRule(RuleKind.Random, after)).AddWave(wave));
                RebuildRules(Math.Min(after + 1, Rules.Count - 1));
                break;
        }
    }

    public void AddWaveToSelectedRandom(string soundPath)
    {
        if (Editor?.Rule is RandomRule random)
        {
            Edit("Add wave", () => random.AddWave(soundPath));
        }
    }

    /// <summary>Selects a nesting rule in the soundscape that contains it, in whichever open file that is.</summary>
    public bool GoToRule(Soundscape owner, SoundscapeRule rule)
    {
        var document = Documents.FirstOrDefault(d => ReferenceEquals(d.Document.Script, owner.Script));
        if (document is null)
        {
            StatusText = $"The file of \"{owner.Name}\" is no longer open.";
            return false;
        }

        if (!string.IsNullOrEmpty(Filter))
        {
            Filter = string.Empty;
        }

        var item = document.Soundscapes.FirstOrDefault(s => ReferenceEquals(s.Soundscape.Node, owner.Node));
        if (item is null)
        {
            return false;
        }

        SelectedTreeItem = item;
        SelectedRule = Rules.FirstOrDefault(r => ReferenceEquals(r.Rule.Node, rule.Node)) ?? SelectedRule;
        return true;
    }

    /// <summary>The rules, in every open file, that nest the soundscape <paramref name="name"/>.</summary>
    public IReadOnlyList<UsedByItem> FindUsers(string name) => Library.FindNesters(name)
        .Select(n =>
        {
            var file = Documents.FirstOrDefault(d => ReferenceEquals(d.Document.Script, n.Owner.Script))?.Document.FileName ?? "?";
            int index = n.Owner.Rules.ToList().IndexOf(n.Rule) + 1;
            string volume = n.Rule.Get(Keys.Volume) is { } v ? $" · volume {v}" : string.Empty;
            return new UsedByItem(this, n.Owner, n.Rule, n.Owner.Name, $"{file} · rule {index}{volume}");
        })
        .ToList();

    /// <summary>Selects the soundscape the engine would find for a name (first loaded file wins).</summary>
    public bool GoToSoundscape(string? name)
    {
        var target = Library.Find(name);
        var item = target is null ? null : Documents.FirstOrDefault(d => ReferenceEquals(d.Document.Script, target.Script));
        if (target is null || item is null)
        {
            StatusText = $"No open file defines \"{name}\".";
            return false;
        }

        if (!string.IsNullOrEmpty(Filter))
        {
            Filter = string.Empty;
        }

        SelectedTreeItem = item.Soundscapes.FirstOrDefault(s => ReferenceEquals(s.Soundscape.Node, target.Node));
        return true;
    }

    public void ShowAssets()
    {
        ShowLeft = true;
        LeftTab = 1;
        Dialogs.ShowAssets();
    }

    // ---------------------------------------------------------------- file commands

    [RelayCommand]
    private void NewFile()
    {
        var item = AddDocument(ScriptDocument.New());
        SelectFirstSoundscape(item);
    }

    [RelayCommand]
    private async Task OpenFile()
    {
        foreach (var path in await Dialogs.OpenFilesAsync("Open soundscape files"))
        {
            OpenPath(path);
        }
    }

    [RelayCommand]
    private async Task OpenFolder()
    {
        string? folder = await Dialogs.OpenFolderAsync("Open every soundscape file of a folder");
        if (folder is null)
        {
            return;
        }

        var files = Directory.EnumerateFiles(folder, "*.txt").Where(f => SoundscapeScript.IsScriptFileName(Path.GetFileName(f))).OrderBy(f => f).ToList();
        foreach (var f in files)
        {
            OpenPath(f, select: false);
        }

        StatusText = $"Opened {files.Count} soundscape file(s) from {folder}";
        if (Documents.LastOrDefault() is { } last)
        {
            SelectFirstSoundscape(last);
        }
    }

    [RelayCommand]
    private void OpenRecent(string? path)
    {
        if (path is not null)
        {
            OpenPath(path);
        }
    }

    /// <summary>Opens the scripts the game loads (manifest order), so nested soundscapes resolve like in game.</summary>
    [RelayCommand(CanExecute = nameof(HasActiveGame))]
    private async Task LoadGameScripts()
    {
        if (Game.Active is not { } game)
        {
            return;
        }

        string? map = await Dialogs.PromptAsync("Load game soundscapes",
            "Map name (optional): also loads scripts/soundscapes_<map>.txt like the engine does.", string.Empty);
        if (map is null)
        {
            return;
        }

        try
        {
            var scripts = await Task.Run(() => Game.LoadGameScripts(game, map.Trim()));
            int added = 0;
            foreach (var s in scripts)
            {
                bool open = Documents.Any(d => d.Document.Path is { } p && s.DiskPath is not null && string.Equals(Path.GetFullPath(p), Path.GetFullPath(s.DiskPath), StringComparison.OrdinalIgnoreCase));
                if (!open)
                {
                    AddDocument(ScriptDocument.FromText(s.Text, s.DiskPath, s.Location));
                    added++;
                }
            }

            StatusText = $"{game.Name}: {scripts.Count} script(s) in the manifest, {added} opened.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await Dialogs.ShowMessageAsync("Load game soundscapes", ex.Message);
        }
    }

    /// <summary>
    /// Adds every soundscape script of a <c>scripts</c> folder to its <c>soundscapes_manifest.txt</c> (creating it when
    /// needed), so the engine loads them. Existing entries, their order and comments are kept; nothing is removed.
    /// </summary>
    [RelayCommand]
    private async Task RebuildManifest()
    {
        string? folder = ActiveDocument?.Document.Path is { } p ? Path.GetDirectoryName(p) : null;
        if (folder is null || !Path.GetFileName(folder).Equals("scripts", StringComparison.OrdinalIgnoreCase))
        {
            folder = await Dialogs.OpenFolderAsync("Choose the scripts folder of your game or mod");
            if (folder is null)
            {
                return;
            }
        }

        string manifestPath = Path.Combine(folder, SoundscapeManifest.FileName);
        try
        {
            var manifest = File.Exists(manifestPath) ? SoundscapeManifest.Parse(await File.ReadAllTextAsync(manifestPath)) : SoundscapeManifest.New();
            var scripts = Directory.EnumerateFiles(folder, "*.txt")
                .Where(f => SoundscapeScript.IsScriptFileName(Path.GetFileName(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Select(SoundscapeManifest.GamePathFor)
                .ToList();
            var added = manifest.AddMissing(scripts);
            var notHere = manifest.Missing(gp => File.Exists(Path.Combine(folder, Path.GetFileName(gp))));
            string missingNote = notHere.Count == 0
                ? string.Empty
                : "\n\nListed but not in this folder (they may come from a VPK or another search path, so they were kept):\n  " +
                  string.Join("\n  ", notHere);

            if (added.Count == 0)
            {
                await Dialogs.ShowMessageAsync("Rebuild manifest", $"{manifestPath} already lists every soundscape script of the folder." + missingNote);
                return;
            }

            string verb = File.Exists(manifestPath) ? "Add" : "Create the manifest with";
            bool? ok = await Dialogs.AskAsync("Rebuild manifest",
                $"{verb} {added.Count} script(s) in {manifestPath}?\n\n  " + string.Join("\n  ", added) + missingNote, "Save", "Cancel", false);
            if (ok != true)
            {
                return;
            }

            string temp = manifestPath + ".tmp";
            await File.WriteAllTextAsync(temp, manifest.ToText(), new System.Text.UTF8Encoding(false));
            File.Move(temp, manifestPath, overwrite: true);
            StatusText = $"Manifest saved: {added.Count} script(s) added.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync("Rebuild manifest", ex.Message);
        }
    }

    private bool HasActiveGame() => Game.Active is not null;

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private async Task Save() => await SaveDocument(ActiveDocument, saveAs: false);

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private async Task SaveAs() => await SaveDocument(ActiveDocument, saveAs: true);

    [RelayCommand]
    private async Task SaveAll()
    {
        foreach (var d in Documents.Where(d => d.Document.IsDirty).ToList())
        {
            if (!await SaveDocument(d, saveAs: false))
            {
                return;
            }
        }
    }

    private bool HasDocument() => ActiveDocument is not null;

    private async Task<bool> SaveDocument(DocumentItem? item, bool saveAs)
    {
        if (item is null)
        {
            return false;
        }

        FlushText();
        var doc = item.Document;
        string? path = doc.Path;
        if (saveAs || path is null || doc.IsReadOnly)
        {
            path = await Dialogs.SaveFileAsync("Save soundscape file", doc.FileName);
            if (path is null)
            {
                return false;
            }
        }

        try
        {
            doc.Save(path);
            AddRecent(path);
            item.RefreshTitle();
            OnPropertyChanged(nameof(WindowTitle));
            StatusText = "Saved " + path;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync("Save", $"Could not save {path}:\n{ex.Message}");
            return false;
        }
    }

    [RelayCommand]
    private async Task CloseFile(DocumentItem? item)
    {
        item ??= ActiveDocument;
        if (item is null || !await ConfirmDiscard(item))
        {
            return;
        }

        Documents.Remove(item);
        Library.Remove(item.Document.Script);
        if (ReferenceEquals(item, ActiveDocument))
        {
            ActiveDocument = null;
            SelectedSoundscape = null;
            if (Documents.FirstOrDefault() is { } next)
            {
                SelectFirstSoundscape(next);
            }
            else
            {
                TextReplaced?.Invoke(string.Empty);
                OnPropertyChanged(nameof(WindowTitle));
            }
        }

        ScheduleValidate();
    }

    private async Task<bool> ConfirmDiscard(DocumentItem item)
    {
        FlushText();
        if (!item.Document.IsDirty)
        {
            return true;
        }

        var answer = await Dialogs.AskAsync("Unsaved changes", $"Save changes to {item.Document.FileName}?", "Save", "Don't save", allowCancel: true);
        return answer switch
        {
            true => await SaveDocument(item, saveAs: false),
            false => true,
            null => false,
        };
    }

    /// <summary>Asks about every unsaved file; false cancels closing the window.</summary>
    public async Task<bool> ConfirmExitAsync()
    {
        foreach (var d in Documents.ToList())
        {
            if (!await ConfirmDiscard(d))
            {
                return false;
            }
        }

        return true;
    }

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
        }
        else if (e.PropertyName == nameof(Editor))
        {
            OnPropertyChanged(nameof(HasEditor));
        }
        else if (e.PropertyName == nameof(SelectedSoundscape))
        {
            DuplicateSoundscapeCommand.NotifyCanExecuteChanged();
            RemoveSoundscapeCommand.NotifyCanExecuteChanged();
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
