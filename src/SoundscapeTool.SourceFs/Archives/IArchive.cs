namespace SoundscapeTool.SourceFs.Archives;

public enum ArchiveKind
{
    Directory,
    Vpk,
    Gma,
}

/// <summary>One file inside a mounted container.</summary>
/// <param name="Path">Normalized relative path (lowercase, forward slashes), e.g. <c>sound/ambient/wind1.wav</c>.</param>
/// <param name="Size">Size in bytes.</param>
public readonly record struct ArchiveEntry(string Path, long Size);

/// <summary>A mounted container of game files: a loose folder, a VPK or a Garry's Mod addon.</summary>
public interface IArchive : IDisposable
{
    ArchiveKind Kind { get; }

    /// <summary>The folder, <c>_dir.vpk</c> or <c>.gma</c> on disk.</summary>
    string FullPath { get; }

    /// <summary>Files under <paramref name="prefix"/> (a normalized folder such as <c>sound/</c>), or all files.</summary>
    IEnumerable<ArchiveEntry> Enumerate(string? prefix = null);

    bool TryGet(string path, out ArchiveEntry entry);

    Stream Open(string path);

    /// <summary>The real file on disk for loose entries; null for packed ones.</summary>
    string? GetDiskPath(string path);

    /// <summary>A value that changes when the container's content may have changed (used by the index cache).</summary>
    string Signature { get; }
}

public static class GamePath
{
    /// <summary>Engine-style normalization: forward slashes, lowercase, no leading <c>./</c> or slash, no doubled slashes.</summary>
    public static string Normalize(string path)
    {
        var sb = new System.Text.StringBuilder(path.Length);
        char prev = '\0';
        foreach (char ch in path.Trim())
        {
            char c = ch == '\\' ? '/' : char.ToLowerInvariant(ch);
            if (c == '/' && (prev == '/' || sb.Length == 0))
            {
                continue;
            }

            sb.Append(c);
            prev = c;
        }

        string s = sb.ToString();
        while (s.StartsWith("./", StringComparison.Ordinal))
        {
            s = s[2..];
        }

        return s;
    }

    public static string NormalizeFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return string.Empty;
        }

        string n = Normalize(folder).TrimEnd('/');
        return n.Length == 0 ? string.Empty : n + "/";
    }
}
