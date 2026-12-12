using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundscapeTool.App.Services;
using SoundscapeTool.SourceFs.Archives;
using SoundscapeTool.SourceFs.Indexing;
using SoundscapeTool.SourceFs.Installations;

namespace SoundscapeTool.App.ViewModels;

/// <summary>A folder or a sound file in the Asset Browser.</summary>
public sealed class AssetItem
{
    private AssetItem(string name, string folderPath, AssetEntry? entry, int count)
    {
        Name = name;
        FolderPath = folderPath;
        Entry = entry;
        Count = count;
    }

    public string Name { get; }

    /// <summary>Game path of the folder (with trailing slash) for folders.</summary>
    public string FolderPath { get; }

    public AssetEntry? Entry { get; }

    public int Count { get; }

    public bool IsFolder => Entry is null;

    public string SoundPath => Entry?.SoundPath ?? string.Empty;

    public string Detail => Entry is null
        ? $"{Count:N0} file{(Count == 1 ? string.Empty : "s")}"
        : $"{FormatSize(Entry.Size)} · {(Entry.DiskPath is null ? System.IO.Path.GetFileName(Entry.ContainerPath) : "loose file")}";

    public string Icon => IsFolder ? "IconFolder" : "IconFile";

    public static AssetItem Folder(string name, string path, int count) => new(name, path, null, count);

    public static AssetItem File(AssetEntry entry, bool showPath) => new(showPath ? entry.SoundPath : entry.FileName, entry.Folder + "/", entry, 0);

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1 << 20 => $"{bytes / 1048576.0:0.0} MB",
        >= 1 << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };
}

public sealed class InstallationItem
{
    public InstallationItem(GameInstallation installation) => Installation = installation;

    public GameInstallation Installation { get; }

    public string Name => Installation.Name;

    public string Path => Installation.ModDirectory;

    public string Detail => Installation.Exists ? $"{Installation.Source} · {Installation.ModDirectory}" : "Missing: " + Installation.GameInfoPath;
}

/// <summary>Installations and the sounds of the active one: folders, search, filters, playback and copy/locate.</summary>
public sealed partial class AssetBrowserViewModel : ObservableObject
{
    private const int MaxResults = 3000;
    private readonly MainViewModel _main;
    private readonly GameService _game;
    private readonly AudioService _audio;
    private CancellationTokenSource? _searchCts;
    private bool _suppressActivate;

    [ObservableProperty]
    private InstallationItem? _selectedInstallation;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _extension = "All";

    [ObservableProperty]
    private string _currentFolder = AssetIndex.SoundFolder;

    [ObservableProperty]
    private AssetItem? _selectedItem;

    [ObservableProperty]
    private string _resultInfo = string.Empty;

    [ObservableProperty]
    private string _details = string.Empty;

    [ObservableProperty]
    private bool _includeShadowed;

    /// <summary>Hides sounds packed in a VPK/GMA, showing only loose files under the game's own <c>sound/</c> folder.</summary>
    [ObservableProperty]
    private bool _onlyLooseFiles;

    /// <summary>Garry's Mod: hides the sounds that come from the addons folder.</summary>
    [ObservableProperty]
    private bool _hideAddons;

    /// <summary>Sounds played from here are heard through the game's dsp_water preset.</summary>
    [ObservableProperty]
    private bool _underwater;

    partial void OnUnderwaterChanged(bool value) => _audio.FilesUnderwater = value;

    public AssetBrowserViewModel(MainViewModel main, GameService game, AudioService audio)
    {
        _main = main;
        _game = game;
        _audio = audio;
    }

    public ObservableCollection<InstallationItem> Installations { get; } = new();

    public ObservableCollection<AssetItem> Items { get; } = new();

    public ObservableCollection<string> Breadcrumbs { get; } = new();

    public IReadOnlyList<string> Extensions { get; } = new[] { "All", ".wav", ".mp3", ".ogg" };

    public string Status => _game.Status;

    public bool IsIndexing => _game.IsIndexing;

    public bool HasGame => _game.Active is not null;

    /// <summary>The active game's dsp_presets.txt was read: underwater can be heard.</summary>
    public bool CanSimulateUnderwater => _audio.HasDspPresets;

    /// <summary>The active game's addons folder, or null: only Garry's Mod mounts one.</summary>
    private string? AddonsFolder => _game.Active is { SteamAppId: 4000 } g && System.IO.Path.Combine(g.ModDirectory, "addons") is var path && Directory.Exists(path)
        ? path + System.IO.Path.DirectorySeparatorChar : null;

    public bool HasAddons => AddonsFolder is not null;

    /// <summary>The latest listing or search (completes when <see cref="Items"/> is filled).</summary>
    public Task RefreshTask { get; private set; } = Task.CompletedTask;

    /// <summary>Re-reads the installation list (after detect, add or remove).</summary>
    public void ReloadInstallations()
    {
        _suppressActivate = true;
        Installations.Clear();
        foreach (var i in _game.Installations)
        {
            Installations.Add(new InstallationItem(i));
        }

        SelectedInstallation = Installations.FirstOrDefault(i => i.Installation.Id == _game.Active?.Id);
        _suppressActivate = false;
    }

    /// <summary>Called on the UI thread whenever the game service reports progress.</summary>
    public void OnGameChanged()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsIndexing));
        OnPropertyChanged(nameof(HasGame));
        OnPropertyChanged(nameof(HasAddons));
        OnPropertyChanged(nameof(CanSimulateUnderwater));
        Refresh();
    }

    partial void OnSelectedInstallationChanged(InstallationItem? value)
    {
        if (_suppressActivate)
        {
            return;
        }

        _main.Settings.ActiveInstallationId = value?.Installation.Id;
        CurrentFolder = AssetIndex.SoundFolder;
        _ = _game.SetActiveAsync(value?.Installation);
    }

    partial void OnSearchTextChanged(string value) => Refresh();

    partial void OnExtensionChanged(string value) => Refresh();

    partial void OnIncludeShadowedChanged(bool value) => Refresh();

    partial void OnOnlyLooseFilesChanged(bool value) => Refresh();

    partial void OnHideAddonsChanged(bool value) => Refresh();

    partial void OnCurrentFolderChanged(string value)
    {
        Breadcrumbs.Clear();
        string acc = string.Empty;
        foreach (var part in value.TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            acc += part + "/";
            Breadcrumbs.Add(acc);
        }

        Refresh();
    }

    partial void OnSelectedItemChanged(AssetItem? value)
    {
        if (value?.Entry is not { } e)
        {
            Details = value is null ? string.Empty : $"{value.FolderPath}\n{value.Detail}";
            return;
        }

        var copies = _game.ActiveIndex?.Lookup(e.Path) ?? Array.Empty<AssetEntry>();
        var lines = new List<string>
        {
            e.SoundPath,
            $"{AssetItem.FormatSize(e.Size)} · {e.Extension} · {e.InstallationName}",
            e.Location,
        };
        if (copies.Count > 1)
        {
            lines.Add($"{copies.Count} copies in search order (the first one is used):");
            lines.AddRange(copies.Select((c, i) => $"  {i + 1}. {c.Location}"));
        }

        var others = _game.Indices.Where(i => !ReferenceEquals(i, _game.ActiveIndex)).SelectMany(i => i.Lookup(e.Path)).Select(c => c.InstallationName).Distinct().ToList();
        if (others.Count > 0)
        {
            lines.Add("Also in: " + string.Join(", ", others));
        }

        Details = string.Join("\n", lines);
    }

    /// <summary>Lists the current folder, or searches the whole index when there is search text (on a worker thread).</summary>
    public void Refresh()
    {
        _searchCts?.Cancel();
        var index = _game.ActiveIndex;
        if (index is null)
        {
            Items.Clear();
            ResultInfo = _game.Active is null ? "Choose or add a game above." : "Indexing…";
            RefreshTask = Task.CompletedTask;
            return;
        }

        var cts = _searchCts = new CancellationTokenSource();
        string text = SearchText.Trim();
        string? ext = Extension == "All" ? null : Extension;
        string folder = CurrentFolder;
        bool shadowed = IncludeShadowed;
        bool onlyLoose = OnlyLooseFiles;
        string? hidden = HideAddons ? AddonsFolder : null;

        // With the addons hidden, a game sound an addon replaces is still listed: its own copy is among the shadowed ones.
        IEnumerable<AssetEntry> Search(string? query, string searchFolder)
        {
            var found = index.Search(query, ext, searchFolder, shadowed || hidden is not null).Where(e => !onlyLoose || e.ContainerKind == ArchiveKind.Directory);
            if (hidden is null)
            {
                return found;
            }

            found = found.Where(e => !e.ContainerPath.StartsWith(hidden, StringComparison.OrdinalIgnoreCase));
            return shadowed ? found : found.DistinctBy(e => e.Path);
        }

        RefreshTask = Task.Run(() =>
        {
            var result = new List<AssetItem>();
            int total;
            if (text.Length > 0)
            {
                var matches = Search(text, AssetIndex.SoundFolder).Take(MaxResults + 1).ToList();
                total = matches.Count;
                result.AddRange(matches.Take(MaxResults).OrderBy(m => m.Path, StringComparer.Ordinal).Select(m => AssetItem.File(m, showPath: true)));
            }
            else
            {
                var folders = new Dictionary<string, int>(StringComparer.Ordinal);
                var files = new List<AssetEntry>();
                foreach (var e in Search(null, folder))
                {
                    if (cts.IsCancellationRequested)
                    {
                        break; // superseded by a newer search; the continuation discards this result
                    }

                    string rest = e.Path[folder.Length..];
                    int slash = rest.IndexOf('/');
                    if (slash >= 0)
                    {
                        string name = rest[..slash];
                        folders[name] = folders.TryGetValue(name, out int c) ? c + 1 : 1;
                    }
                    else
                    {
                        files.Add(e);
                    }
                }

                result.AddRange(folders.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Select(f => AssetItem.Folder(f.Key, folder + f.Key + "/", f.Value)));
                result.AddRange(files.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).Select(f => AssetItem.File(f, showPath: false)));
                total = result.Count;
            }

            return (result, total);
        }, cts.Token).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && !cts.IsCancellationRequested)
            {
                var (result, total) = t.Result;
                Items.Clear();
                foreach (var item in result)
                {
                    Items.Add(item);
                }

                ResultInfo = text.Length > 0
                    ? total > MaxResults ? $"First {MaxResults:N0} matches (refine the search)" : $"{total:N0} match{(total == 1 ? string.Empty : "es")}"
                    : $"{result.Count(r => r.IsFolder)} folders · {result.Count(r => !r.IsFolder)} files";
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    [RelayCommand]
    private void Open(AssetItem? item)
    {
        item ??= SelectedItem;
        if (item is null)
        {
            return;
        }

        if (item.IsFolder)
        {
            SearchText = string.Empty;
            CurrentFolder = item.FolderPath;
        }
        else
        {
            PlayWave(item.SoundPath);
        }
    }

    [RelayCommand]
    private void GoTo(string? folder)
    {
        if (!string.IsNullOrEmpty(folder))
        {
            SearchText = string.Empty;
            CurrentFolder = folder;
        }
    }

    [RelayCommand]
    private void Up()
    {
        string trimmed = CurrentFolder.TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        if (slash > 0 && CurrentFolder != AssetIndex.SoundFolder)
        {
            CurrentFolder = trimmed[..(slash + 1)];
        }
    }

    [RelayCommand]
    private void Play()
    {
        if (SelectedItem is { IsFolder: false } item)
        {
            PlayWave(item.SoundPath);
        }
    }

    [RelayCommand]
    private void StopPlayback() => _audio.StopFile();

    public void PlayWave(string wave)
    {
        var result = _audio.PlayFile(wave);
        _main.StatusText = result.Ok
            ? $"Playing {result.SoundPath} ({result.Clip!.Duration:0.0} s, {result.Clip.SampleRate} Hz, {result.Clip.Channels} ch, {result.Clip.Format})" +
              (result.Clip.HasLoopPoint ? " · has a loop point" : string.Empty)
            : $"Cannot play {wave}: {result.Error ?? _audio.Error}";
    }

    [RelayCommand]
    private async Task CopyPath()
    {
        if (SelectedItem is { IsFolder: false } item)
        {
            await _main.Dialogs.SetClipboardAsync(item.SoundPath);
            _main.StatusText = "Copied " + item.SoundPath;
        }
    }

    [RelayCommand]
    private async Task CopyFullPath()
    {
        if (SelectedItem?.Entry is { } e)
        {
            await _main.Dialogs.SetClipboardAsync(e.Location);
            _main.StatusText = "Copied " + e.Location;
        }
    }

    [RelayCommand]
    private void ShowInExplorer()
    {
        if (SelectedItem?.Entry is not { } e)
        {
            return;
        }

        string target = e.DiskPath ?? e.ContainerPath;
        if (OperatingSystem.IsWindows() && (File.Exists(target) || Directory.Exists(target)))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = false });
        }
        else
        {
            _main.StatusText = "Not on disk: " + target;
        }
    }

    [RelayCommand]
    private void UseAsWave()
    {
        if (SelectedItem is { IsFolder: false } item)
        {
            _main.UseWave(item.SoundPath);
        }
    }

    /// <summary>Shows a wave of a soundscape in the browser (its folder, with the file selected).</summary>
    public void Locate(string wave)
    {
        string path = Core.Engine.SoundChars.ToSoundPath(wave).ToLowerInvariant();
        var entry = _game.ActiveIndex?.Lookup(path).FirstOrDefault();
        _main.ShowAssets();
        if (entry is null)
        {
            SearchText = System.IO.Path.GetFileNameWithoutExtension(path);
            _main.StatusText = $"{path} is not in the active game; searching for similar names.";
            return;
        }

        SearchText = string.Empty;
        CurrentFolder = entry.Folder + "/";
        Refresh();
        RefreshTask = RefreshTask.ContinueWith(
            _ => SelectedItem = Items.FirstOrDefault(i => i.Entry?.Path == entry.Path),
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    [RelayCommand]
    private void Detect()
    {
        int added = _game.Detect();
        ReloadInstallations();
        _main.StatusText = added == 0 ? "No new Steam games found." : $"Added {added} game(s).";
        if (SelectedInstallation is null && Installations.Count > 0)
        {
            SelectedInstallation = Installations[0];
        }
    }

    [RelayCommand]
    private async Task AddGame()
    {
        string? folder = await _main.Dialogs.OpenFolderAsync("Choose the game folder that contains gameinfo.txt");
        if (folder is null)
        {
            return;
        }

        try
        {
            var installation = _game.Add(folder);
            ReloadInstallations();
            SelectedInstallation = Installations.FirstOrDefault(i => i.Installation.Id == installation.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            await _main.Dialogs.ShowMessageAsync("Add game", ex.Message);
        }
    }

    [RelayCommand]
    private async Task RemoveGame()
    {
        if (SelectedInstallation is not { } item)
        {
            return;
        }

        if (await _main.Dialogs.AskAsync("Remove game", $"Remove {item.Name} from the list? Files on disk are not touched.", "Remove", "Cancel", false) == true)
        {
            _game.Remove(item.Installation);
            ReloadInstallations();
        }
    }

    [RelayCommand]
    private async Task RenameGame()
    {
        if (SelectedInstallation is not { } item)
        {
            return;
        }

        string? name = await _main.Dialogs.PromptAsync("Rename game", "Display name:", item.Name);
        if (!string.IsNullOrWhiteSpace(name))
        {
            item.Installation.Name = name.Trim();
            _game.SaveStore();
            ReloadInstallations();
        }
    }

    [RelayCommand]
    private void Reindex()
    {
        if (_game.Active is { } active)
        {
            _ = _game.SetActiveAsync(active, forceRebuild: true);
        }
    }
}
