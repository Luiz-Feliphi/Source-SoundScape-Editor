using SoundscapeTool.KeyValues;

namespace SoundscapeTool.SourceFs;

/// <summary>One <c>SearchPaths</c> line of a <c>gameinfo.txt</c>, e.g. <c>game+mod  tf/custom/*</c>.</summary>
public sealed record SearchPathEntry(IReadOnlyList<string> PathIds, string Location)
{
    public bool HasPathId(string id) => PathIds.Any(p => p.Equals(id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A container mounted by a search path, in engine order.</summary>
public sealed record Mount(string FullPath, bool IsVpk, IReadOnlyList<string> PathIds, string Origin)
{
    public bool HasPathId(string id) => PathIds.Any(p => p.Equals(id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// A parsed <c>gameinfo.txt</c>. <see cref="ResolveMounts"/> reproduces <c>FileSystem_LoadSearchPaths</c>
/// (<c>public/filesystem_init.cpp</c>) for an English, non-low-violence, non-HD client.
/// </summary>
public sealed class GameInfo
{
    public const string GameInfoPathToken = "|gameinfo_path|";
    public const string AllSourceEnginePathsToken = "|all_source_engine_paths|";

    private GameInfo(string path, KvDocument document)
    {
        FilePath = Path.GetFullPath(path);
        ModDirectory = Path.GetDirectoryName(FilePath)!;
        BaseDirectory = Path.GetDirectoryName(ModDirectory) ?? ModDirectory;
        Document = document;

        var root = document.Entries.FirstOrDefault(e => e.IsBlock);
        Game = root?.Find("game")?.Value ?? Path.GetFileName(ModDirectory);
        var fs = root?.Find("FileSystem");
        SteamAppId = int.TryParse(fs?.Find("SteamAppId")?.Value, out int id) ? id : null;

        var searchPaths = fs?.Find("SearchPaths");
        if (searchPaths is not null)
        {
            foreach (var entry in searchPaths.Children.Where(c => c.IsPair))
            {
                var ids = entry.Key.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                SearchPaths.Add(new SearchPathEntry(ids, entry.Value ?? string.Empty));
            }
        }
    }

    /// <summary>Full path of <c>gameinfo.txt</c>.</summary>
    public string FilePath { get; }

    /// <summary>The folder that holds <c>gameinfo.txt</c> (the engine's MOD directory).</summary>
    public string ModDirectory { get; }

    /// <summary>
    /// Where the engine executable lives; every search path without <c>|gameinfo_path|</c> is relative to it.
    /// For Steam games this is the parent of the mod folder (e.g. <c>common/Team Fortress 2</c>).
    /// </summary>
    public string BaseDirectory { get; set; }

    public KvDocument Document { get; }

    public string Game { get; }

    public int? SteamAppId { get; }

    public List<SearchPathEntry> SearchPaths { get; } = new();

    public static GameInfo Load(string gameInfoPath) => new(gameInfoPath, KvDocument.Parse(File.ReadAllText(gameInfoPath)));

    public static GameInfo Parse(string gameInfoPath, string text) => new(gameInfoPath, KvDocument.Parse(text));

    /// <summary>Every container the engine would mount, in search order, with the path IDs it is mounted under.</summary>
    public IReadOnlyList<Mount> ResolveMounts()
    {
        var mounts = new List<Mount>();
        foreach (var sp in SearchPaths)
        {
            // game_lv / game_hd only mount in low-violence / HD builds.
            var ids = sp.PathIds
                .Where(id => !id.Equals("game_lv", StringComparison.OrdinalIgnoreCase) &&
                             !id.Equals("game_hd", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (ids.Count == 0)
            {
                continue;
            }

            foreach (string location in ExpandLocation(sp.Location))
            {
                bool isVpk = location.Contains(".vpk", StringComparison.OrdinalIgnoreCase);
                if (!mounts.Any(m => m.FullPath.Equals(location, StringComparison.OrdinalIgnoreCase) && m.PathIds.SequenceEqual(ids, StringComparer.OrdinalIgnoreCase)))
                {
                    mounts.Add(new Mount(location, isVpk, ids, sp.Location));
                }
            }
        }

        return mounts;
    }

    /// <summary>Absolute locations for one search path value (tokens, wildcards and <c>_dir.vpk</c> collapsing).</summary>
    public IReadOnlyList<string> ExpandLocation(string value)
    {
        if (value.Contains('\0'))
        {
            return Array.Empty<string>(); // no path can hold it: Path.GetFullPath throws, and the game's other paths would be lost
        }

        string location = value;
        string baseDir = BaseDirectory;
        if (location.StartsWith(GameInfoPathToken, StringComparison.OrdinalIgnoreCase))
        {
            location = location[GameInfoPathToken.Length..];
            baseDir = ModDirectory;
        }
        else if (location.StartsWith(AllSourceEnginePathsToken, StringComparison.OrdinalIgnoreCase))
        {
            // In Steam installs, earlier engine content is mapped into the same base folder: use the path as-is.
            location = location[AllSourceEnginePathsToken.Length..];
        }

        string absolute = Path.GetFullPath(Path.Combine(baseDir, location.Replace('/', Path.DirectorySeparatorChar)))
            .TrimEnd(Path.DirectorySeparatorChar);

        if (!location.Contains('*') && !location.Contains('?'))
        {
            return new[] { absolute };
        }

        string? parent = Path.GetDirectoryName(absolute);
        string pattern = Path.GetFileName(absolute);
        if (parent is null || !Directory.Exists(parent))
        {
            return Array.Empty<string>();
        }

        // Only folders and VPKs are mountable.
        var found = new List<string>();
        foreach (var entry in new DirectoryInfo(parent).EnumerateFileSystemInfos(pattern))
        {
            if (entry.Name.StartsWith('.'))
            {
                continue;
            }

            if (entry is DirectoryInfo || entry.Name.Contains(".vpk", StringComparison.OrdinalIgnoreCase))
            {
                found.Add(Path.Combine(parent, entry.Name));
            }
        }

        // Alphabetical (case-insensitive) puts xxx_000.vpk just before xxx_dir.vpk; drop the numbered parts.
        found.Sort(StringComparer.OrdinalIgnoreCase);
        for (int idx = found.Count - 1; idx > 0;)
        {
            string current = found[idx];
            idx--;
            int dirAt = current.IndexOf("_dir.vpk", StringComparison.OrdinalIgnoreCase);
            if (dirAt < 0)
            {
                continue;
            }

            string stem = current[..dirAt];
            while (idx >= 0 && found[idx].StartsWith(stem, StringComparison.OrdinalIgnoreCase))
            {
                found.RemoveAt(idx);
                idx--;
            }
        }

        return found;
    }
}
