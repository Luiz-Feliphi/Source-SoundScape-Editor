using System.Buffers.Binary;
using System.Text;

namespace SoundscapeTool.SourceFs.Archives;

/// <summary>
/// Read-only Valve Pak (VPK) reader for version 1, version 2 and header-less directories, following
/// <c>vpklib/packedstore.cpp</c>: tree of extension → folder → name, each entry with a CRC, preload bytes and
/// one or more parts ended by <c>0xFFFF</c>. File number <c>0x7FFF</c> means data embedded after the tree.
/// </summary>
public sealed class VpkArchive : IArchive
{
    public const uint HeaderMarker = 0x55AA1234;
    private const ushort EmbeddedInDir = 0x7FFF;
    private const ushort PartsEnd = 0xFFFF;

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly string _baseName;
    private readonly long _embeddedBase;

    private VpkArchive(string fullPath, string baseName, bool usesDirFile)
    {
        FullPath = fullPath;
        _baseName = baseName;
        UsesDirFile = usesDirFile;
        Signature = SignatureOf(fullPath);

        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        var header = new byte[12];
        int headerRead = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        int treeStart;
        int treeSize;
        uint marker = headerRead >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(header) : 0;
        if (marker == HeaderMarker && headerRead >= 12)
        {
            Version = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            treeSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
            treeStart = Version switch
            {
                1 => 12,
                2 => 28,
                _ => throw new InvalidDataException($"Unknown VPK version {Version} in {fullPath}"),
            };
        }
        else
        {
            Version = 0;
            treeStart = 0;
            treeSize = checked((int)fs.Length);
        }

        if (treeSize < 0 || treeStart + (long)treeSize > fs.Length)
        {
            throw new InvalidDataException("VPK directory is truncated: " + fullPath);
        }

        // Only the header and the tree are read; preload bytes live inside the tree.
        var tree = new byte[treeSize];
        fs.Seek(treeStart, SeekOrigin.Begin);
        fs.ReadExactly(tree);
        _embeddedBase = treeStart + treeSize;
        ReadTree(tree);
    }

    public ArchiveKind Kind => ArchiveKind.Vpk;

    /// <summary>The <c>_dir.vpk</c> (or standalone <c>.vpk</c>) that was opened.</summary>
    public string FullPath { get; }

    public string Signature { get; }

    public int Version { get; }

    public bool UsesDirFile { get; }

    public int Count => _entries.Count;

    /// <summary>
    /// Opens a VPK the way the engine does: strip <c>.vpk</c> and <c>_dir</c>, open <c>name_dir.vpk</c>,
    /// otherwise fall back to a standalone <c>name.vpk</c>. Returns null if neither exists.
    /// </summary>
    public static VpkArchive? TryOpen(string path)
    {
        string? file = ResolveFile(path);
        if (file is null)
        {
            return null;
        }

        bool usesDir = file.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase);
        return new VpkArchive(file, usesDir ? file[..^8] : file[..^4], usesDir);
    }

    /// <summary>Size and modification time of the directory file; changes whenever the VPK is rebuilt.</summary>
    public static string SignatureOf(string file)
    {
        var info = new FileInfo(file);
        return $"vpk:{info.FullName}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }

    /// <summary>The file <see cref="TryOpen"/> would read for a search path, without parsing it.</summary>
    public static string? ResolveFile(string path)
    {
        string full = Path.GetFullPath(path);
        string baseName = full;
        if (baseName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
        {
            baseName = baseName[..^4];
        }

        if (baseName.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
        {
            baseName = baseName[..^4];
        }

        string dir = baseName + "_dir.vpk";
        if (File.Exists(dir))
        {
            return dir;
        }

        string single = baseName + ".vpk";
        return File.Exists(single) ? single : null;
    }

    public IEnumerable<ArchiveEntry> Enumerate(string? prefix = null)
    {
        string folder = GamePath.NormalizeFolder(prefix);
        foreach (var (path, e) in _entries)
        {
            if (folder.Length == 0 || path.StartsWith(folder, StringComparison.Ordinal))
            {
                yield return new ArchiveEntry(path, e.TotalSize);
            }
        }
    }

    public bool TryGet(string path, out ArchiveEntry entry)
    {
        string key = GamePath.Normalize(path);
        if (_entries.TryGetValue(key, out var e))
        {
            entry = new ArchiveEntry(key, e.TotalSize);
            return true;
        }

        entry = default;
        return false;
    }

    public Stream Open(string path)
    {
        string key = GamePath.Normalize(path);
        if (!_entries.TryGetValue(key, out var e))
        {
            throw new FileNotFoundException("Not in " + FullPath, path);
        }

        var buffer = new byte[e.TotalSize];
        e.Preload.CopyTo(buffer, 0);
        int at = e.Preload.Length;
        foreach (var part in e.Parts)
        {
            string file = part.FileNumber == EmbeddedInDir ? FullPath : $"{_baseName}_{part.FileNumber:D3}.vpk";
            long offset = part.FileNumber == EmbeddedInDir ? _embeddedBase + part.Offset : part.Offset;
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
            fs.Seek(offset, SeekOrigin.Begin);
            fs.ReadExactly(buffer, at, (int)part.Size);
            at += (int)part.Size;
        }

        return new MemoryStream(buffer, writable: false);
    }

    public string? GetDiskPath(string path) => null;

    public void Dispose()
    {
    }

    public override string ToString() => FullPath;

    private void ReadTree(byte[] treeBytes)
    {
        ReadOnlySpan<byte> tree = treeBytes;
        int pos = 0;
        while (true)
        {
            string ext = ReadString(tree, ref pos);
            if (ext.Length == 0)
            {
                break;
            }

            while (true)
            {
                string folder = ReadString(tree, ref pos);
                if (folder.Length == 0)
                {
                    break;
                }

                while (true)
                {
                    string name = ReadString(tree, ref pos);
                    if (name.Length == 0)
                    {
                        break;
                    }

                    // CRC (4) and preload size (2), then parts until the terminator.
                    if (pos + 6 > tree.Length)
                    {
                        throw new InvalidDataException("VPK entry is truncated: " + FullPath);
                    }

                    ushort preloadSize = BinaryPrimitives.ReadUInt16LittleEndian(tree[(pos + 4)..]);
                    pos += 6;
                    var parts = new List<Part>(1);
                    while (true)
                    {
                        ushort number = BinaryPrimitives.ReadUInt16LittleEndian(tree[pos..]);
                        pos += 2;
                        if (number == PartsEnd)
                        {
                            break;
                        }

                        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(tree[pos..]);
                        uint size = BinaryPrimitives.ReadUInt32LittleEndian(tree[(pos + 4)..]);
                        pos += 8;
                        parts.Add(new Part(number, offset, size));
                    }

                    byte[] preload = tree.Slice(pos, preloadSize).ToArray();
                    pos += preloadSize;

                    string full = Compose(folder, name, ext);
                    _entries.TryAdd(full, new Entry(preload, parts.ToArray()));
                }
            }
        }
    }

    private static string Compose(string folder, string name, string ext)
    {
        // A single space stands for "none" in VPK trees.
        string dir = folder == " " ? string.Empty : folder + "/";
        string file = name == " " ? string.Empty : name;
        string extension = ext == " " ? string.Empty : "." + ext;
        return GamePath.Normalize(dir + file + extension);
    }

    private static string ReadString(ReadOnlySpan<byte> span, ref int pos)
    {
        int end = span[pos..].IndexOf((byte)0);
        if (end < 0)
        {
            throw new InvalidDataException("Unterminated string in VPK directory.");
        }

        string s = Encoding.UTF8.GetString(span.Slice(pos, end));
        pos += end + 1;
        return s;
    }

    private readonly record struct Part(ushort FileNumber, uint Offset, uint Size);

    private sealed record Entry(byte[] Preload, Part[] Parts)
    {
        public long TotalSize { get; } = Preload.Length + Parts.Sum(p => (long)p.Size);
    }
}
