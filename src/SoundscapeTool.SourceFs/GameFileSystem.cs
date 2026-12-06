using SoundscapeTool.SourceFs.Archives;

namespace SoundscapeTool.SourceFs;

/// <summary>A found file: which container holds it and where it is in that container.</summary>
public sealed record GameFile(string Path, long Size, IArchive Archive, int MountIndex)
{
    public string? DiskPath => Archive.GetDiskPath(Path);

    /// <summary>Human-readable location: a real path for loose files, <c>pak.vpk › path</c> otherwise.</summary>
    public string Location => DiskPath ?? Archive.FullPath + " › " + Path;

    public Stream Open() => Archive.Open(Path);
}

/// <summary>A container to mount, known before it is opened.</summary>
public sealed record ContainerRef(string FullPath, ArchiveKind Kind)
{
    /// <summary>Cheap change detector (size and time of the file); folders always count as changed.</summary>
    public string Signature => Kind switch
    {
        ArchiveKind.Vpk => VpkArchive.SignatureOf(FullPath),
        ArchiveKind.Gma => GmaArchive.SignatureOf(FullPath),
        _ => "dir:" + FullPath,
    };

    public IArchive? Open() => Kind switch
    {
        ArchiveKind.Vpk => VpkArchive.TryOpen(FullPath),
        ArchiveKind.Gma => GmaArchive.TryOpen(FullPath),
        _ => Directory.Exists(FullPath) ? new DirectoryArchive(FullPath) : null,
    };
}

/// <summary>
/// The engine's <c>GAME</c> path: an ordered list of mounted containers where the first one holding a file wins.
/// </summary>
public sealed class GameFileSystem : IDisposable
{
    private readonly List<IArchive> _archives = new();
    private readonly List<string> _errors = new();

    public IReadOnlyList<IArchive> Archives => _archives;

    /// <summary>Containers that were listed but could not be opened (missing or damaged).</summary>
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>Mounts every <c>GAME</c> search path of a gameinfo, plus Garry's Mod <c>.gma</c> addons when present.</summary>
    public static GameFileSystem FromGameInfo(GameInfo info, string pathId = "game")
    {
        var fs = new GameFileSystem();
        foreach (var container in ResolveContainers(info, pathId))
        {
            fs.TryAdd(container.Open, container.FullPath);
        }

        return fs;
    }

    /// <summary>
    /// The containers <see cref="FromGameInfo"/> would mount, in order, without opening them: existing folders,
    /// the actual <c>_dir.vpk</c>/standalone file of each VPK, and Garry's Mod <c>.gma</c> addons
    /// (which Garry's Mod mounts itself, not through <c>gameinfo.txt</c>; they rank after gameinfo paths here).
    /// </summary>
    public static IReadOnlyList<ContainerRef> ResolveContainers(GameInfo info, string pathId = "game")
    {
        var list = new List<ContainerRef>();
        void Add(ContainerRef c)
        {
            if (!list.Any(x => x.FullPath.Equals(c.FullPath, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(c);
            }
        }

        foreach (var mount in info.ResolveMounts().Where(m => m.HasPathId(pathId)))
        {
            if (mount.IsVpk)
            {
                if (VpkArchive.ResolveFile(mount.FullPath) is { } file)
                {
                    Add(new ContainerRef(file, ArchiveKind.Vpk));
                }
            }
            else if (Directory.Exists(mount.FullPath))
            {
                Add(new ContainerRef(Path.GetFullPath(mount.FullPath), ArchiveKind.Directory));
            }
        }

        string addons = Path.Combine(info.ModDirectory, "addons");
        if (info.SteamAppId == 4000 && Directory.Exists(addons))
        {
            foreach (string gma in Directory.EnumerateFiles(addons, "*.gma").Order(StringComparer.OrdinalIgnoreCase))
            {
                Add(new ContainerRef(Path.GetFullPath(gma), ArchiveKind.Gma));
            }
        }

        return list;
    }

    public void AddMount(string fullPath, bool isVpk)
    {
        if (isVpk)
        {
            TryAdd(() => VpkArchive.TryOpen(fullPath), fullPath);
        }
        else if (Directory.Exists(fullPath))
        {
            Add(new DirectoryArchive(fullPath));
        }
    }

    public void Add(IArchive archive)
    {
        if (!_archives.Any(a => a.FullPath.Equals(archive.FullPath, StringComparison.OrdinalIgnoreCase)))
        {
            _archives.Add(archive);
        }
        else
        {
            archive.Dispose();
        }
    }

    /// <summary>The file the engine would open: the first container that has it.</summary>
    public GameFile? Find(string path)
    {
        string normalized = GamePath.Normalize(path);
        for (int i = 0; i < _archives.Count; i++)
        {
            if (_archives[i].TryGet(normalized, out var entry))
            {
                return new GameFile(entry.Path, entry.Size, _archives[i], i);
            }
        }

        return null;
    }

    /// <summary>Every container that has the file, in search order (the first one wins, the rest are shadowed).</summary>
    public IReadOnlyList<GameFile> FindAll(string path)
    {
        string normalized = GamePath.Normalize(path);
        var results = new List<GameFile>();
        for (int i = 0; i < _archives.Count; i++)
        {
            if (_archives[i].TryGet(normalized, out var entry))
            {
                results.Add(new GameFile(entry.Path, entry.Size, _archives[i], i));
            }
        }

        return results;
    }

    public void Dispose()
    {
        foreach (var a in _archives)
        {
            a.Dispose();
        }

        _archives.Clear();
    }

    private void TryAdd(Func<IArchive?> open, string path)
    {
        try
        {
            if (open() is { } archive)
            {
                Add(archive);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
        {
            _errors.Add($"{path}: {ex.Message}");
        }
    }
}
