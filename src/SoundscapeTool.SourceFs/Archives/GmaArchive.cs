using System.Text;

namespace SoundscapeTool.SourceFs.Archives;

/// <summary>
/// Read-only Garry's Mod addon (<c>.gma</c>, "GMAD") reader. Layout: magic, version byte, SteamID (8), timestamp (8),
/// required-content strings (version &gt; 1) ended by an empty string, name, description, author, addon version (4),
/// then file records (number ≠ 0, name, size (8), CRC (4)) ended by number 0, then the file data in order.
/// </summary>
public sealed class GmaArchive : IArchive
{
    private readonly Dictionary<string, (long Offset, long Size)> _entries = new(StringComparer.Ordinal);

    private GmaArchive(string fullPath)
    {
        FullPath = fullPath;
        Signature = SignatureOf(fullPath);

        using var fs = File.OpenRead(fullPath);
        using var reader = new BinaryReader(fs, Encoding.UTF8);
        if (new string(reader.ReadChars(4)) != "GMAD")
        {
            throw new InvalidDataException("Not a GMA file: " + fullPath);
        }

        byte version = reader.ReadByte();
        reader.ReadUInt64(); // SteamID
        reader.ReadUInt64(); // timestamp
        if (version > 1)
        {
            while (ReadString(reader).Length > 0)
            {
            }
        }

        Title = ReadString(reader);
        ReadString(reader); // description (JSON)
        ReadString(reader); // author
        reader.ReadInt32(); // addon version

        var files = new List<(string Name, long Size)>();
        while (reader.ReadUInt32() != 0)
        {
            string name = ReadString(reader);
            long size = reader.ReadInt64();
            reader.ReadUInt32(); // CRC
            files.Add((name, size));
        }

        long offset = fs.Position;
        foreach (var (name, size) in files)
        {
            _entries.TryAdd(GamePath.Normalize(name), (offset, size));
            offset += size;
        }
    }

    public ArchiveKind Kind => ArchiveKind.Gma;

    public string FullPath { get; }

    public string Signature { get; }

    public string Title { get; } = string.Empty;

    public static string SignatureOf(string file)
    {
        var info = new FileInfo(file);
        return $"gma:{info.FullName}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }

    public static GmaArchive? TryOpen(string path) => File.Exists(path) ? new GmaArchive(Path.GetFullPath(path)) : null;

    public IEnumerable<ArchiveEntry> Enumerate(string? prefix = null)
    {
        string folder = GamePath.NormalizeFolder(prefix);
        return _entries
            .Where(e => folder.Length == 0 || e.Key.StartsWith(folder, StringComparison.Ordinal))
            .Select(e => new ArchiveEntry(e.Key, e.Value.Size));
    }

    public bool TryGet(string path, out ArchiveEntry entry)
    {
        string key = GamePath.Normalize(path);
        if (_entries.TryGetValue(key, out var e))
        {
            entry = new ArchiveEntry(key, e.Size);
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

        var buffer = new byte[e.Size];
        using var fs = File.OpenRead(FullPath);
        fs.Seek(e.Offset, SeekOrigin.Begin);
        fs.ReadExactly(buffer);
        return new MemoryStream(buffer, writable: false);
    }

    public string? GetDiskPath(string path) => null;

    public void Dispose()
    {
    }

    public override string ToString() => FullPath;

    private static string ReadString(BinaryReader reader)
    {
        var bytes = new List<byte>();
        byte b;
        while ((b = reader.ReadByte()) != 0)
        {
            bytes.Add(b);
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
