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

    public string Where => $"{Document.FileName}{(Soundscape is null ? string.Empty : " › " + Soundscape.Name)}{RuleLabel}";

    /// <summary>" › rule 3 (playrandom)" when the problem is inside a rule.</summary>
    private string RuleLabel
    {
        get
        {
            if (Soundscape is null || Node is null)
            {
                return string.Empty;
            }

            var rules = Soundscape.Rules;
            for (int i = 0; i < rules.Count; i++)
            {
                for (var n = Node; n is not null; n = n.Parent)
                {
                    if (ReferenceEquals(n, rules[i].Node))
                    {
                        return $" › rule {i + 1} ({rules[i].Key})";
                    }
                }
            }

            return string.Empty;
        }
    }

    public string SeverityText => Severity.ToString().ToUpperInvariant();

    public IBrush Brush => Severity switch
    {
        Severity.Error => Palette.Error,
        Severity.Warning => Palette.Warning,
        _ => Palette.Info,
    };
}

/// <summary>
/// The window's state: open files, selection, editing (visual and text), validation, preview and assets.
/// Split by responsibility across several files (see MainViewModel.*.cs): this one holds the fields, properties,
/// constructor and start-up; documents/editing, text sync and validation, game and preview hooks, file commands,
/// and soundscape/rule commands are each a separate partial file.
/// </summary>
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

    // The soundscape preview keeps playing across tabs (browse Assets while listening); only the Audio editor's own clip stops.
    partial void OnLeftTabChanged(int value) => AudioEditor.Stop();

    [ObservableProperty]
    private int _bottomTab;

    public MainViewModel(IDialogs dialogs)
    {
        Dialogs = dialogs;
        SelectedRules.CollectionChanged += (_, _) => CompareWithCopiedCommand.NotifyCanExecuteChanged();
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
        LoadPresets();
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

        // Files on the command line (Explorer double-click, "Open with") are opened once the window is shown, so problems can be
        // reported in a dialog; with none, the scripts open last time come back.
        StartupFiles = LaunchArguments.Classify(args);
        StartupProgressPath = StartupFiles.FirstOrDefault(f => f.Kind == LaunchKind.Progress)?.Path;
        var scripts = StartupFiles.Where(f => f.Kind == LaunchKind.Script).Select(f => f.Path).ToList();
        foreach (var f in StartupFiles.Count == 0 ? Settings.OpenFiles.Where(File.Exists) : scripts)
        {
            OpenPath(f, select: false);
        }

        if (Documents.Count == 0)
        {
            AddDocument(ScriptDocument.New());
        }

        SelectFirstSoundscape(Documents[0]);
    }
}
