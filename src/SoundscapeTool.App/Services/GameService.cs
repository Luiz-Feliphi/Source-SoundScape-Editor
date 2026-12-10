using System.Collections.Concurrent;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.References;
using SoundscapeTool.KeyValues;
using SoundscapeTool.SourceFs;
using SoundscapeTool.SourceFs.Indexing;
using SoundscapeTool.SourceFs.Installations;

namespace SoundscapeTool.App.Services;

/// <summary>A soundscape script found through a game's search paths.</summary>
/// <param name="GamePath">Path inside the game filesystem, e.g. <c>scripts/soundscapes_2fort.txt</c>.</param>
/// <param name="DiskPath">The loose file on disk, or null when it lives inside a VPK (read-only).</param>
public sealed record GameScript(string GamePath, string Text, string? DiskPath, string Location);

/// <summary>
/// Game installations, the active one, and their sound indexes (built on a background thread, cached on disk).
/// Events are raised on worker threads.
/// </summary>
public sealed class GameService
{
    /// <summary><c>SOUNDSCAPE_MANIFEST_FILE</c>.</summary>
    public const string ManifestPath = SoundscapeManifest.GamePath;

    private readonly ConcurrentDictionary<string, AssetIndex> _indices = new();
    private readonly object _buildLock = new();
    private CancellationTokenSource? _buildCts;

    public GameService()
    {
        Store = InstallationStore.Load(AppPaths.InstallationsFile);
    }

    public event Action? Changed;

    public InstallationStore Store { get; }

    public IReadOnlyList<GameInstallation> Installations => Store.Installations;

    public GameInstallation? Active { get; private set; }

    public AssetIndex? ActiveIndex => Active is not null && _indices.TryGetValue(Active.Id, out var index) ? index : null;

    public IEnumerable<AssetIndex> Indices => _indices.Values;

    public string Status { get; private set; } = "No game selected.";

    public bool IsIndexing { get; private set; }

    /// <summary>Adds every Steam installation found (keeps the ones already registered).</summary>
    public int Detect()
    {
        int added = 0;
        foreach (var found in SteamDiscovery.FindInstallations())
        {
            if (Store.Find(found.Id) is null)
            {
                Store.Add(found);
                added++;
            }
        }

        Store.Save();
        Changed?.Invoke();
        return added;
    }

    /// <summary>Registers a game from a folder containing <c>gameinfo.txt</c> (or the file itself).</summary>
    public GameInstallation Add(string path)
    {
        var installation = GameInstallation.FromPath(path);
        Store.Add(installation);
        Store.Save();
        Changed?.Invoke();
        return installation;
    }

    public void Remove(GameInstallation installation)
    {
        Store.Remove(installation.Id);
        Store.Save();
        _indices.TryRemove(installation.Id, out _);
        if (Active?.Id == installation.Id)
        {
            Active = null;
            Status = "No game selected.";
        }

        Changed?.Invoke();
    }

    public void SaveStore() => Store.Save();

    /// <summary>Scans the active game again (after sounds were written to its folder).</summary>
    public void Reindex()
    {
        if (Active is { } active)
        {
            _ = SetActiveAsync(active, forceRebuild: true);
        }
    }

    /// <summary>Makes a game active and (re)builds indexes in the background: the active one first, then the others.</summary>
    public Task SetActiveAsync(GameInstallation? installation, bool forceRebuild = false)
    {
        Active = installation;
        Changed?.Invoke();
        if (installation is null)
        {
            Status = "No game selected.";
            Changed?.Invoke();
            return Task.CompletedTask;
        }

        CancellationTokenSource cts;
        lock (_buildLock)
        {
            _buildCts?.Cancel();
            _buildCts = cts = new CancellationTokenSource();
        }

        var order = new List<GameInstallation> { installation };
        order.AddRange(Installations.Where(i => i.Id != installation.Id && i.Exists));
        return Task.Run(() => BuildAll(order, forceRebuild, cts.Token), cts.Token);
    }

    private void BuildAll(List<GameInstallation> order, bool force, CancellationToken ct)
    {
        IsIndexing = true;
        try
        {
            for (int i = 0; i < order.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var installation = order[i];
                bool isActive = i == 0;
                if (!force && _indices.ContainsKey(installation.Id))
                {
                    continue;
                }

                Status = isActive ? $"Indexing {installation.Name}…" : $"Indexing {installation.Name} (for cross-game checks)…";
                Changed?.Invoke();
                try
                {
                    if (force && isActive)
                    {
                        string cache = AssetIndex.CachePath(AppPaths.CacheDirectory, installation);
                        if (File.Exists(cache))
                        {
                            File.Delete(cache);
                        }
                    }

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var index = AssetIndex.Build(installation, AppPaths.CacheDirectory, ct);
                    _indices[installation.Id] = index;
                    if (isActive)
                    {
                        Status = $"{installation.Name}: {index.DistinctCount:N0} sounds in {index.Containers.Count} search paths ({sw.ElapsedMilliseconds} ms)" +
                                 (index.Errors.Count > 0 ? $", {index.Errors.Count} problem(s)" : string.Empty);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
                {
                    if (isActive)
                    {
                        Status = $"{installation.Name}: could not index ({ex.Message})";
                    }
                }

                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // A newer request replaced this one.
        }
        finally
        {
            IsIndexing = false;
            Changed?.Invoke();
        }
    }

    public ReferenceChecker CreateChecker() => new(ActiveIndex, _indices.Values.Where(i => !ReferenceEquals(i, ActiveIndex)));

    /// <summary>Bytes of a game path in the active game (the preview only uses the active game, like the engine).</summary>
    public byte[]? ReadFile(string gamePath)
    {
        var index = ActiveIndex;
        var entry = index?.Lookup(gamePath).FirstOrDefault();
        if (entry is null)
        {
            return null;
        }

        using var stream = AssetIndex.Open(entry);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>
    /// The scripts the client loads (<c>C_SoundscapeSystem::Init</c>): every <c>file</c> of the manifest, in order, plus
    /// <c>scripts/soundscapes_&lt;map&gt;.txt</c> when a map name is given and it is not listed.
    /// </summary>
    public IReadOnlyList<GameScript> LoadGameScripts(GameInstallation installation, string? mapName = null)
    {
        using var fs = GameFileSystem.FromGameInfo(installation.LoadGameInfo());
        var result = new List<GameScript>();
        var manifest = fs.Find(ManifestPath) ?? throw new FileNotFoundException($"{ManifestPath} was not found in {installation.Name}.");
        var files = SoundscapeManifest.Parse(ReadText(manifest)).Files.ToList();

        if (!string.IsNullOrWhiteSpace(mapName))
        {
            string mapFile = $"scripts/soundscapes_{mapName}.txt";
            if (!files.Contains(mapFile, StringComparer.OrdinalIgnoreCase))
            {
                files.Add(mapFile);
            }
        }

        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var found = fs.Find(file.Replace('\\', '/'));
            if (found is not null)
            {
                result.Add(new GameScript(file, ReadText(found), found.DiskPath, found.Location));
            }
        }

        return result;
    }

    /// <summary>The active game's <c>scripts/dsp_presets.txt</c> (the room effect presets), or null when it has none.</summary>
    public string? ReadDspPresets() => ReadScript("scripts/dsp_presets.txt");

    /// <summary>
    /// A game sound (an entry of the sound scripts listed in <c>scripts/game_sounds_manifest.txt</c>) of the active game:
    /// its first wave and its volume, or null when no script defines it.
    /// </summary>
    public GameSound? ReadGameSound(string name)
    {
        if (Active is null)
        {
            return null;
        }

        try
        {
            using var fs = GameFileSystem.FromGameInfo(Active.LoadGameInfo());
            if (fs.Find("scripts/game_sounds_manifest.txt") is not { } manifest)
            {
                return null;
            }

            foreach (var listed in KvDocument.Parse(ReadText(manifest)).Entries.SelectMany(e => e.Children))
            {
                if (listed.Value is not { } path || fs.Find(path.Replace('\\', '/')) is not { } file)
                {
                    continue;
                }

                var entry = KvDocument.Parse(ReadText(file)).Entries.FirstOrDefault(e => e.KeyIs(name));
                if (entry is not null)
                {
                    return GameSound.From(entry);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>A text file of the active game through its search paths (folders and VPKs), or null when it has none.</summary>
    public string? ReadScript(string path)
    {
        if (Active is null)
        {
            return null;
        }

        try
        {
            using var fs = GameFileSystem.FromGameInfo(Active.LoadGameInfo());
            return fs.Find(path) is { } file ? ReadText(file) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ReadText(GameFile file)
    {
        using var stream = file.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
