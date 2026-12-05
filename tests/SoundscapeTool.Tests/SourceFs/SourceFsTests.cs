using System.Text;
using SoundscapeTool.SourceFs;
using SoundscapeTool.SourceFs.Archives;
using SoundscapeTool.SourceFs.Indexing;
using SoundscapeTool.SourceFs.Installations;

namespace SoundscapeTool.Tests.SourceFs;

public class SourceFsTests
{
    private static byte[] B(string s) => Encoding.ASCII.GetBytes(s);

    private static string ReadAll(Stream s)
    {
        using (s)
        {
            return new StreamReader(s).ReadToEnd();
        }
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 3)]
    [InlineData(1, 0)]
    [InlineData(0, 2)]
    public void VpkReadsEmbeddedSplitAndPreloadedData(int version, int preload)
    {
        using var game = new FakeGame();

        // Header-less (pre-v1) directories are the whole file, so they cannot carry embedded data.
        bool emb = version > 0;
        string dir = game.Vpk("mod/pak01", new[]
        {
            ("sound/ambient/a.wav", B("RIFF-embedded-a"), emb),
            ("sound/ambient/b.wav", B("RIFF-archive-b"), false),
            ("scripts/soundscapes_x.txt", B("\"x\" {}"), emb),
            ("readme", B("no extension"), emb),
        }, version, preload: preload);

        using var vpk = VpkArchive.TryOpen(dir)!;
        Assert.Equal(version, vpk.Version);
        Assert.Equal(4, vpk.Count);
        Assert.Equal("RIFF-embedded-a", ReadAll(vpk.Open("SOUND\\Ambient\\a.wav")));
        Assert.Equal("RIFF-archive-b", ReadAll(vpk.Open("sound/ambient/b.wav")));
        Assert.Equal("no extension", ReadAll(vpk.Open("readme")));
        Assert.Equal(new[] { "sound/ambient/a.wav", "sound/ambient/b.wav" }, vpk.Enumerate("sound").Select(e => e.Path).Order());
        Assert.True(vpk.TryGet("sound/ambient/b.wav", out var e));
        Assert.Equal(14, e.Size);
    }

    [Fact]
    public void VpkOpensByAnyNameLikeTheEngine()
    {
        using var game = new FakeGame();
        string dir = game.Vpk("mod/pak01", new[] { ("sound/a.wav", B("x"), true) });
        Assert.NotNull(VpkArchive.TryOpen(dir));
        Assert.NotNull(VpkArchive.TryOpen(Path.Combine(game.Root, "mod", "pak01.vpk")));

        string single = game.Vpk("mod/standalone", new[] { ("sound/s.wav", B("solo"), true) }, standalone: true);
        using var standalone = VpkArchive.TryOpen(single)!;
        Assert.False(standalone.UsesDirFile);
        Assert.Equal("solo", ReadAll(standalone.Open("sound/s.wav")));

        Assert.Null(VpkArchive.TryOpen(Path.Combine(game.Root, "mod", "missing.vpk")));
    }

    [Fact]
    public void GmaListsAndReadsFiles()
    {
        using var game = new FakeGame();
        string path = game.Gma("addons/test.gma", new[] { ("sound/gm/one.wav", B("111")), ("sound/gm/two.wav", B("22222")) }, "My Addon");
        using var gma = GmaArchive.TryOpen(path)!;
        Assert.Equal("My Addon", gma.Title);
        Assert.Equal("22222", ReadAll(gma.Open("sound/gm/two.wav")));
        Assert.Equal(2, gma.Enumerate("sound/").Count());
    }

    [Fact]
    public void SearchPathsFollowEngineRules()
    {
        using var game = new FakeGame();
        string gi = game.GameInfo("mod", """
            game+mod			mod/custom/*
            game_lv				mod/lowviolence.vpk
            game+mod			mod/pak01.vpk
            game				|all_source_engine_paths|hl2/hl2_sound_misc.vpk
            mod+mod_write		|gameinfo_path|.
            game+game_write		mod
            game				|all_source_engine_paths|hl2
            platform			platform
            """);
        game.File("mod/custom/zeta/sound/z.wav", "z");
        game.File("mod/custom/alpha/sound/a.wav", "a");
        game.Vpk("mod/custom/beta", new[] { ("sound/b.wav", B("b"), false) });
        game.File("mod/custom/.hidden/x.txt", "x");
        game.File("mod/custom/notes.txt", "not mountable");

        var info = GameInfo.Load(gi);
        Assert.Equal("Fake Game", info.Game);
        Assert.Equal(243750, info.SteamAppId);

        var mounts = info.ResolveMounts();
        string R(string p) => Path.Combine(game.Root, p.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(new[]
        {
            R("mod/custom/alpha"),
            R("mod/custom/beta_dir.vpk"), // beta_000.vpk is dropped in favour of the _dir
            R("mod/custom/zeta"),
            R("mod/pak01.vpk"),
            R("hl2/hl2_sound_misc.vpk"),
            R("mod"), // mod+mod_write via |gameinfo_path|.
            R("mod"), // game+game_write: same folder, separate search path
            R("hl2"),
            R("platform"),
        }, mounts.Select(m => m.FullPath));
        Assert.DoesNotContain(mounts, m => m.FullPath.Contains("lowviolence"));
        Assert.True(mounts[5].HasPathId("mod_write"));
        Assert.Equal(new[] { "game", "game_write" }, mounts[6].PathIds);
    }

    [Fact]
    public void FirstContainerWinsAndShadowsTheRest()
    {
        using var game = new FakeGame();
        string gi = game.GameInfo("mod", """
            game	mod/custom/*
            game	mod/pak01.vpk
            game	mod
            game	|all_source_engine_paths|hl2
            """);
        game.File("mod/custom/override/sound/ambient/wind.wav", "custom");
        game.Vpk("mod/pak01", new[] { ("sound/ambient/wind.wav", B("vpk"), true), ("sound/ambient/drip.wav", B("drip"), false) });
        game.File("hl2/sound/ambient/wind.wav", "base");
        game.File("hl2/sound/ambient/only_base.wav", "base-only");

        using var fs = GameFileSystem.FromGameInfo(GameInfo.Load(gi));
        var wind = fs.FindAll("sound/ambient/WIND.wav");
        Assert.Equal(3, wind.Count);
        Assert.Equal("custom", ReadAll(wind[0].Open()));
        Assert.Equal("drip", ReadAll(fs.Find("sound\\ambient\\drip.wav")!.Open()));
        Assert.EndsWith("only_base.wav", fs.Find("sound/ambient/only_base.wav")!.DiskPath);
        Assert.Null(fs.Find("sound/ambient/none.wav"));
        Assert.Null(fs.Find("sound/../gameinfo.txt"));
    }

    [Fact]
    public void GarrysModMountsGmaAddons()
    {
        using var game = new FakeGame();
        string gi = game.GameInfo("garrysmod", "game	garrysmod", appId: 4000);
        game.Gma("garrysmod/addons/pack.gma", new[] { ("sound/pack/p.wav", B("gma")) });
        using var fs = GameFileSystem.FromGameInfo(GameInfo.Load(gi));
        Assert.Equal("gma", ReadAll(fs.Find("sound/pack/p.wav")!.Open()));
    }

    [Fact]
    public void IndexFindsSoundsAndReusesCachedVpks()
    {
        using var game = new FakeGame();
        string gi = game.GameInfo("mod", """
            game	mod/pak01.vpk
            game	mod
            """);
        game.Vpk("mod/pak01", new[] { ("sound/ambient/a.wav", B("a"), true), ("materials/x.vmt", B("m"), true) });
        game.File("mod/sound/ambient/a.wav", "loose a");
        game.File("mod/sound/ambient/b.mp3", "b");
        string cache = Path.Combine(game.Root, "cache");

        var inst = GameInstallation.FromPath(gi);
        var index = AssetIndex.Build(inst, cache);
        Assert.Equal(3, index.Entries.Count); // only sound/ is indexed
        Assert.Equal(2, index.DistinctCount);
        Assert.Equal(0, index.ReusedContainers);
        Assert.Equal(2, index.Lookup("sound/ambient/a.wav").Count);
        Assert.Equal(ArchiveKind.Vpk, index.Lookup("sound/ambient/a.wav")[0].ContainerKind);
        Assert.Equal("ambient/b.mp3", index.Lookup("sound/ambient/b.mp3")[0].SoundPath);

        game.File("mod/sound/ambient/c.wav", "new");
        var again = AssetIndex.Build(inst, cache);
        Assert.Equal(1, again.ReusedContainers); // the VPK came from the cache
        Assert.Single(again.Lookup("sound/ambient/c.wav")); // the folder was re-scanned

        Assert.Equal(new[] { "sound/ambient/a.wav" }, again.Search("amb A.wav").Select(e => e.Path));
        Assert.Single(again.Search(null, extension: ".mp3"));
        Assert.Equal(3, again.Search("", includeShadowed: true, folderPrefix: "sound/ambient").Count() - 1);
        Assert.Equal("a", ReadAll(AssetIndex.Open(again.Lookup("sound/ambient/a.wav")[0])));
    }

    [Fact]
    public void InstallationStoreRoundTrips()
    {
        using var game = new FakeGame();
        string gi = game.GameInfo("mod", "game	mod");
        string file = Path.Combine(game.Root, "settings", "installations.json");
        var store = InstallationStore.Load(file);
        var added = store.Add(GameInstallation.FromPath(Path.Combine(game.Root, "mod")));
        Assert.Same(added, store.Add(GameInstallation.FromPath(gi)));
        added.Name = "Renamed";
        store.Save();

        var loaded = InstallationStore.Load(file);
        var only = Assert.Single(loaded.Installations);
        Assert.Equal("Renamed", only.Name);
        Assert.Equal(added.Id, only.Id);
        Assert.True(loaded.Remove(only.Id));
    }

    [Fact]
    public void SteamDiscoveryReadsLibrariesAndManifests()
    {
        using var game = new FakeGame();
        string lib2 = Path.Combine(game.Root, "lib2");
        game.File("steam/steamapps/libraryfolders.vdf", $$"""
            "libraryfolders"
            {
            	"0" { "path" "{{game.Root.Replace("\\", "\\\\")}}\\steam" }
            	"1" { "path" "{{lib2.Replace("\\", "\\\\")}}" }
            }
            """);
        game.GameInfo("steam/steamapps/common/Half-Life 2/hl2", "game	hl2", appId: 220, name: "Half-Life 2");
        game.GameInfo("lib2/steamapps/common/Source SDK Base 2013 Singleplayer/hl2", "game	hl2", appId: 243730, name: "SDK");
        game.File("lib2/steamapps/appmanifest_243730.acf", "\"AppState\" { \"installdir\" \"Source SDK Base 2013 Singleplayer\" }");
        game.GameInfo("steam/steamapps/sourcemods/mymod", "game	|gameinfo_path|.", appId: 243730, name: "My Mod");

        var found = SteamDiscovery.FindInstallations(Path.Combine(game.Root, "steam"));
        Assert.Equal(new[] { "Half-Life 2", "My Mod", "SDK" }, found.Select(f => f.Name).Order());
        var mod = found.Single(f => f.Source == "sourcemod");
        Assert.EndsWith("Source SDK Base 2013 Singleplayer", mod.BaseDirectory);
    }
}
