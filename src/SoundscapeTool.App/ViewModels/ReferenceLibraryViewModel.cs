using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.App.ViewModels;

/// <summary>One soundscape found while browsing a folder of scripts in the Reference tab.</summary>
public sealed class ReferenceEntry
{
    public ReferenceEntry(string fileName, Soundscape soundscape)
    {
        FileName = fileName;
        Soundscape = soundscape;
    }

    public string FileName { get; }

    public Soundscape Soundscape { get; }

    public string Name => Soundscape.Name;

    public string Summary => SoundscapeItem.SummaryOf(Soundscape);
}

/// <summary>
/// Browses a folder of soundscape scripts you point it at — a game's own <c>scripts</c> folder, a mod's, or this
/// project's own <c>tests/corpus</c> when running from a source checkout — so real rule combinations can be found and
/// copied into the document you are editing. Nobody's script files are bundled inside the application itself; you
/// choose the folder, and only files inside it are ever read.
/// </summary>
public sealed partial class ReferenceLibraryViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly IDialogs _dialogs;
    private List<ReferenceEntry> _all = new();

    [ObservableProperty]
    private string? _folderPath;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ReferenceEntry? _selectedEntry;

    [ObservableProperty]
    private string _status = "Choose a folder of soundscape scripts to browse.";

    public ReferenceLibraryViewModel(MainViewModel main, IDialogs dialogs)
    {
        _main = main;
        _dialogs = dialogs;
        string? saved = main.Settings.ReferenceLibraryFolder;
        if (saved is not null && Directory.Exists(saved))
        {
            _ = LoadAsync(saved);
        }
    }

    public ObservableCollection<ReferenceEntry> Entries { get; } = new();

    public bool HasSelection => SelectedEntry is not null;

    [RelayCommand]
    private async Task ChooseFolder()
    {
        string? folder = await _dialogs.OpenFolderAsync("Choose a folder of soundscape scripts");
        if (folder is not null)
        {
            await LoadAsync(folder);
        }
    }

    private async Task LoadAsync(string folder)
    {
        FolderPath = folder;
        _main.Settings.ReferenceLibraryFolder = folder;
        Status = "Reading…";
        var (entries, problems) = await Task.Run(() => Read(folder));
        _all = entries;
        ApplyFilter();
        Status = entries.Count == 0
            ? $"No soundscape scripts (soundscapes_*.txt) found in {folder}."
            : $"{entries.Count} soundscape(s) in {Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar))}" +
              (problems == 0 ? string.Empty : $" ({problems} file(s) could not be read)");
    }

    private static (List<ReferenceEntry> Entries, int Problems) Read(string folder)
    {
        var entries = new List<ReferenceEntry>();
        int problems = 0;
        var files = Directory.EnumerateFiles(folder, "*.txt")
            .Where(f => SoundscapeScript.IsScriptFileName(Path.GetFileName(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            try
            {
                var script = SoundscapeScript.Load(file);
                string name = Path.GetFileName(file);
                foreach (var s in script.Soundscapes)
                {
                    entries.Add(new ReferenceEntry(name, s));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems++;
            }
        }

        return (entries, problems);
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        Entries.Clear();
        string query = SearchText.Trim();
        foreach (var e in _all.Where(e => query.Length == 0 ||
                     e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     e.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            Entries.Add(e);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Insert()
    {
        if (SelectedEntry is { } entry)
        {
            _main.ImportFromReference(entry.Soundscape);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task CopyText()
    {
        if (SelectedEntry is { } entry)
        {
            var doc = KvDocument.Empty();
            doc.Root.InsertChild(0, entry.Soundscape.Node.Clone());
            await _dialogs.SetClipboardAsync(doc.ToText());
        }
    }

    partial void OnSelectedEntryChanged(ReferenceEntry? value)
    {
        InsertCommand.NotifyCanExecuteChanged();
        CopyTextCommand.NotifyCanExecuteChanged();
    }
}
