using System.Text.Json;
using SoundscapeTool.SourceFs.Archives;
using SoundscapeTool.SourceFs.Installations;

namespace SoundscapeTool.SourceFs.Indexing;

/// <summary>One sound file in one container.</summary>
public sealed record AssetEntry(
    string Path,
    long Size,
    string ContainerPath,
    ArchiveKind ContainerKind,
    int MountIndex,
    string InstallationId,
    string InstallationName)
{
    /// <summary>The path as written in a soundscape (relative to <c>sound/</c>).</summary>
    public string SoundPath => Path.StartsWith("sound/", StringComparison.Ordinal) ? Path[6..] : Path;

    public string FileName => System.IO.Path.GetFileName(Path);

    public string Extension => System.IO.Path.GetExtension(Path);

    public string Folder => System.IO.Path.GetDirectoryName(Path)?.Replace('\\', '/') ?? string.Empty;

    /// <summary>Absolute path for loose files; null for files inside a VPK or GMA.</summary>
    public string? DiskPath => ContainerKind == ArchiveKind.Directory
        ? System.IO.Path.Combine(ContainerPath, Path.Replace('/', System.IO.Path.DirectorySeparatorChar))
        : null;

    public string Location => DiskPath ?? ContainerPath + " › " + Path;
}

/// <summary>
/// The sound files of one installation, in engine search order. Lookups are O(1); text search is a linear scan
/// over a few tens of thousands of short strings, which takes milliseconds.
/// </summary>
public sealed class AssetIndex
{
    public const int CacheVersion = 1;
    public const string SoundFolder = "sound/";

    private readonly Dictionary<string, List<AssetEntry>> _byPath = new(StringComparer.Ordinal);
    private readonly List<AssetEntry> _all = new();

    private AssetIndex(GameInstallation installation)
    {
        Installation = installation;
    }

    public GameInstallation Installation { get; }

    /// <summary>Every entry, including shadowed copies, in mount order.</summary>
    public IReadOnlyList<AssetEntry> Entries => _all;

    /// <summary>The copy the engine plays for each distinct path.</summary>
    public IEnumerable<AssetEntry> Effective => _byPath.Values.Select(l => l[0]);

    public int DistinctCount => _byPath.Count;

    public IReadOnlyList<string> Containers { get; private set; } = Array.Empty<string>();

    public IReadOnlyList<string> Errors { get; private set; } = Array.Empty<string>();

    public DateTime BuiltAtUtc { get; private set; }

    /// <summary>How many containers were read from the cache instead of being scanned.</summary>
    public int ReusedContainers { get; private set; }

    /// <summary>All copies of a game path (e.g. <c>sound/ambient/a.wav</c>), first = the one the engine uses.</summary>
    public IReadOnlyList<AssetEntry> Lookup(string gamePath) =>
        _byPath.TryGetValue(GamePath.Normalize(gamePath), out var list) ? list : Array.Empty<AssetEntry>();

    /// <summary>
    /// Builds the index. Containers whose signature (size + modification time) matches the cache are reused;
    /// loose folders are always re-scanned (only their <c>sound/</c> subfolder).
    /// </summary>
    public static AssetIndex Build(GameInstallation installation, string? cacheDirectory = null, CancellationToken cancellationToken = default)
    {
        var index = new AssetIndex(installation);
        var cache = cacheDirectory is null ? null : LoadCache(CachePath(cacheDirectory, installation));
        var newCache = new CacheFile { Version = CacheVersion, GameInfoPath = installation.GameInfoPath };
        var errors = new List<string>();
        var containers = new List<string>();

        var refs = GameFileSystem.ResolveContainers(installation.LoadGameInfo());
        for (int i = 0; i < refs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var container = refs[i];
            containers.Add(container.FullPath);
            string signature = container.Signature;
            List<CachedEntry> entries;
            var cached = container.Kind == ArchiveKind.Directory
                ? null
                : cache?.Containers.FirstOrDefault(c => c.Path == container.FullPath && c.Signature == signature);
            if (cached is not null)
            {
                entries = cached.Entries;
                index.ReusedContainers++;
            }
            else
            {
                try
                {
                    using var archive = container.Open();
                    entries = archive?.Enumerate(SoundFolder).Select(e => new CachedEntry { P = e.Path, S = e.Size }).ToList() ?? new List<CachedEntry>();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException)
                {
                    errors.Add($"{container.FullPath}: {ex.Message}");
                    entries = new List<CachedEntry>();
                }
            }

            newCache.Containers.Add(new CachedContainer { Path = container.FullPath, Kind = container.Kind, Signature = signature, Entries = entries });
            foreach (var e in entries)
            {
                index.AddEntry(new AssetEntry(e.P, e.S, container.FullPath, container.Kind, i, installation.Id, installation.Name));
            }
        }

        index.Containers = containers;
        index.Errors = errors;
        index.BuiltAtUtc = DateTime.UtcNow;

        if (cacheDirectory is not null)
        {
            SaveCache(CachePath(cacheDirectory, installation), newCache);
        }

        return index;
    }

    /// <summary>
    /// Case-insensitive search. Every space-separated term must appear in the path. Shadowed copies are skipped
    /// unless <paramref name="includeShadowed"/> is set.
    /// </summary>
    public IEnumerable<AssetEntry> Search(string? text, string? extension = null, string? folderPrefix = null, bool includeShadowed = false)
    {
        var terms = (text ?? string.Empty).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? folder = folderPrefix is null ? null : GamePath.NormalizeFolder(folderPrefix);
        IEnumerable<AssetEntry> source = includeShadowed ? _all : Effective;
        foreach (var e in source)
        {
            if (extension is not null && !e.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (folder is not null && !e.Path.StartsWith(folder, StringComparison.Ordinal))
            {
                continue;
            }

            bool match = true;
            foreach (string t in terms)
            {
                if (!e.Path.Contains(t, StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                yield return e;
            }
        }
    }

    /// <summary>Opens an entry's bytes (loose file, VPK or GMA).</summary>
    public static Stream Open(AssetEntry entry)
    {
        if (entry.DiskPath is { } disk)
        {
            return File.OpenRead(disk);
        }

        IArchive? archive = entry.ContainerKind switch
        {
            ArchiveKind.Vpk => VpkArchive.TryOpen(entry.ContainerPath),
            ArchiveKind.Gma => GmaArchive.TryOpen(entry.ContainerPath),
            _ => null,
        };
        using (archive)
        {
            return archive?.Open(entry.Path) ?? throw new FileNotFoundException("Container is gone", entry.ContainerPath);
        }
    }

    public static string CachePath(string cacheDirectory, GameInstallation installation) =>
        Path.Combine(cacheDirectory, $"index-{installation.Id}.json");

    private void AddEntry(AssetEntry entry)
    {
        _all.Add(entry);
        if (!_byPath.TryGetValue(entry.Path, out var list))
        {
            list = new List<AssetEntry>(1);
            _byPath[entry.Path] = list;
        }

        list.Add(entry);
    }

    private static CacheFile? LoadCache(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var cache = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(path));
            return cache?.Version == CacheVersion ? cache : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private static void SaveCache(string path, CacheFile cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(cache));
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
            // The cache is only an optimisation.
        }
    }

    private sealed class CacheFile
    {
        public int Version { get; set; }

        public string GameInfoPath { get; set; } = string.Empty;

        public List<CachedContainer> Containers { get; set; } = new();
    }

    private sealed class CachedContainer
    {
        public string Path { get; set; } = string.Empty;

        public ArchiveKind Kind { get; set; }

        public string Signature { get; set; } = string.Empty;

        public List<CachedEntry> Entries { get; set; } = new();
    }

    private sealed class CachedEntry
    {
        public string P { get; set; } = string.Empty;

        public long S { get; set; }
    }
}
