namespace SoundscapeTool.SourceFs.Archives;

/// <summary>A loose folder search path (e.g. <c>hl2/</c> or <c>garrysmod/addons/myaddon/</c>).</summary>
public sealed class DirectoryArchive : IArchive
{
    public DirectoryArchive(string fullPath) => FullPath = Path.GetFullPath(fullPath);

    public ArchiveKind Kind => ArchiveKind.Directory;

    public string FullPath { get; }

    /// <summary>Folders can change at any time, so the signature includes the time of the scan and always differs.</summary>
    public string Signature => "dir:" + FullPath + ":" + Directory.Exists(FullPath);

    public IEnumerable<ArchiveEntry> Enumerate(string? prefix = null)
    {
        string folder = GamePath.NormalizeFolder(prefix);
        string root = folder.Length == 0 ? FullPath : Path.Combine(FullPath, folder.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(root))
        {
            yield break;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
            ReturnSpecialDirectories = false,
        };

        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            string rel = Path.GetRelativePath(FullPath, file.FullName);
            yield return new ArchiveEntry(GamePath.Normalize(rel), file.Length);
        }
    }

    public bool TryGet(string path, out ArchiveEntry entry)
    {
        string? disk = GetDiskPath(path);
        if (disk is not null)
        {
            entry = new ArchiveEntry(GamePath.Normalize(path), new FileInfo(disk).Length);
            return true;
        }

        entry = default;
        return false;
    }

    public Stream Open(string path) =>
        File.OpenRead(GetDiskPath(path) ?? throw new FileNotFoundException("Not in " + FullPath, path));

    /// <summary>Windows file names are case-insensitive, which matches the engine on Windows.</summary>
    public string? GetDiskPath(string path)
    {
        string rel = GamePath.Normalize(path);
        if (rel.Length == 0 || rel.Contains("../", StringComparison.Ordinal) || rel.StartsWith("..", StringComparison.Ordinal))
        {
            return null;
        }

        string full = Path.Combine(FullPath, rel.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(full) ? full : null;
    }

    public void Dispose()
    {
    }

    public override string ToString() => FullPath;
}
