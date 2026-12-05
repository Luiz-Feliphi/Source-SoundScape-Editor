using System.Text;

namespace SoundscapeTool.Tests.SourceFs;

/// <summary>Builds a throwaway Source game layout on disk (gameinfo, folders, VPKs, GMAs) for tests.</summary>
public sealed class FakeGame : IDisposable
{
    public FakeGame()
    {
        Root = Path.Combine(Path.GetTempPath(), "sstool-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>The engine base directory (where the executable would be).</summary>
    public string Root { get; }

    public string File(string relative, string content) => File(relative, Encoding.UTF8.GetBytes(content));

    public string File(string relative, byte[] content)
    {
        string full = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, content);
        return full;
    }

    public string GameInfo(string modFolder, string searchPaths, int appId = 243750, string name = "Fake Game") =>
        File($"{modFolder}/gameinfo.txt", $$"""
            "GameInfo"
            {
            	game	"{{name}}"
            	FileSystem
            	{
            		SteamAppId	{{appId}}
            		SearchPaths
            		{
            {{searchPaths}}
            		}
            	}
            }
            """);

    /// <summary>
    /// Writes a VPK. Files with <c>embedded</c> set live after the tree in the _dir file; others go to _000.vpk.
    /// The first <paramref name="preload"/> bytes of each file are stored in the tree as preload data.
    /// </summary>
    public string Vpk(string relativeBase, IReadOnlyList<(string Path, byte[] Data, bool Embedded)> files, int version = 2, bool standalone = false, int preload = 0)
    {
        var tree = new MemoryStream();
        var embedded = new MemoryStream();
        var archive0 = new MemoryStream();
        var w = new BinaryWriter(tree);

        foreach (var byExt in files.GroupBy(f => Ext(f.Path)))
        {
            WriteZ(w, byExt.Key);
            foreach (var byDir in byExt.GroupBy(f => Dir(f.Path)))
            {
                WriteZ(w, byDir.Key);
                foreach (var f in byDir)
                {
                    WriteZ(w, Name(f.Path));
                    int pre = Math.Min(preload, f.Data.Length);
                    byte[] rest = f.Data[pre..];
                    var target = f.Embedded ? embedded : archive0;
                    w.Write(0u); // CRC (not checked by the reader)
                    w.Write((ushort)pre);
                    if (rest.Length > 0 || pre == 0)
                    {
                        w.Write(f.Embedded ? (ushort)0x7FFF : (ushort)0);
                        w.Write((uint)target.Length);
                        w.Write((uint)rest.Length);
                        target.Write(rest);
                    }

                    w.Write((ushort)0xFFFF);
                    w.Write(f.Data, 0, pre);
                }

                WriteZ(w, string.Empty);
            }

            WriteZ(w, string.Empty);
        }

        WriteZ(w, string.Empty);

        var output = new MemoryStream();
        var ow = new BinaryWriter(output);
        if (version > 0)
        {
            ow.Write(0x55AA1234u);
            ow.Write(version);
            ow.Write((int)tree.Length);
            if (version == 2)
            {
                ow.Write((int)embedded.Length);
                ow.Write(0);
                ow.Write(0);
                ow.Write(0);
            }
        }

        ow.Write(tree.ToArray());
        ow.Write(embedded.ToArray());

        string dirFile = File(relativeBase + (standalone ? ".vpk" : "_dir.vpk"), output.ToArray());
        if (archive0.Length > 0)
        {
            File(relativeBase + "_000.vpk", archive0.ToArray());
        }

        return dirFile;
    }

    public string Gma(string relative, IReadOnlyList<(string Path, byte[] Data)> files, string title = "addon")
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("GMAD"));
        w.Write((byte)3);
        w.Write(0UL);
        w.Write(0UL);
        WriteZ(w, string.Empty); // no required content
        WriteZ(w, title);
        WriteZ(w, "{}");
        WriteZ(w, "author");
        w.Write(1);
        uint n = 1;
        foreach (var f in files)
        {
            w.Write(n++);
            WriteZ(w, f.Path);
            w.Write((long)f.Data.Length);
            w.Write(0u);
        }

        w.Write(0u);
        foreach (var f in files)
        {
            w.Write(f.Data);
        }

        w.Write(0u); // trailing CRC
        return File(relative, ms.ToArray());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Ext(string p) => Path.GetExtension(p).TrimStart('.') is { Length: > 0 } e ? e : " ";

    private static string Dir(string p) => Path.GetDirectoryName(p)?.Replace('\\', '/') is { Length: > 0 } d ? d : " ";

    private static string Name(string p) => Path.GetFileNameWithoutExtension(p);

    private static void WriteZ(BinaryWriter w, string s)
    {
        w.Write(Encoding.UTF8.GetBytes(s));
        w.Write((byte)0);
    }
}
