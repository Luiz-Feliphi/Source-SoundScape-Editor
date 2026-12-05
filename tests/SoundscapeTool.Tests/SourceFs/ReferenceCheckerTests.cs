using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.References;
using SoundscapeTool.SourceFs.Indexing;
using SoundscapeTool.SourceFs.Installations;

namespace SoundscapeTool.Tests.SourceFs;

public class ReferenceCheckerTests : IDisposable
{
    private readonly FakeGame _game = new();
    private readonly AssetIndex _active;
    private readonly AssetIndex _other;

    public ReferenceCheckerTests()
    {
        string gi = _game.GameInfo("mod", "game	mod/custom/*\ngame	mod");
        _game.File("mod/sound/ambient/found.wav", "1");
        _game.File("mod/sound/ambient/dupe.wav", "1");
        _game.File("mod/custom/x/sound/ambient/dupe.wav", "2");
        _game.File("mod/sound/ambient/song.ogg", "o");
        string gi2 = _game.GameInfo("other", "game	other", appId: 4000, name: "Other");
        _game.File("other/sound/ambient/elsewhere.wav", "e");

        _active = AssetIndex.Build(GameInstallation.FromPath(gi));
        _other = AssetIndex.Build(GameInstallation.FromPath(gi2));
    }

    public void Dispose() => _game.Dispose();

    [Theory]
    [InlineData("ambient/found.wav", ReferenceStatus.Found)]
    [InlineData("*AMBIENT\\Found.wav", ReferenceStatus.Found)]
    [InlineData("ambient/dupe.wav", ReferenceStatus.Duplicate)]
    [InlineData("ambient/elsewhere.wav", ReferenceStatus.FoundInOtherInstallation)]
    [InlineData("ambient/none.wav", ReferenceStatus.Missing)]
    [InlineData("ambient/song.ogg", ReferenceStatus.UnsupportedFormat)]
    [InlineData("ambient/doc.txt", ReferenceStatus.UnsupportedFormat)]
    [InlineData("", ReferenceStatus.InvalidPath)]
    [InlineData("C:/sounds/x.wav", ReferenceStatus.InvalidPath)]
    [InlineData("../maps/x.wav", ReferenceStatus.InvalidPath)]
    public void ClassifiesReferences(string value, ReferenceStatus expected)
    {
        var checker = new ReferenceChecker(_active, new[] { _other });
        Assert.Equal(expected, checker.Check(value).Status);
    }

    [Fact]
    public void DuplicateReportsTheCopyThatPlays()
    {
        var r = new ReferenceChecker(_active).Check("ambient/dupe.wav");
        Assert.Equal(2, r.Matches.Count);
        Assert.Contains($"custom{Path.DirectorySeparatorChar}x", r.Effective!.ContainerPath);
    }

    [Fact]
    public void OggIsPlayableInGarrysMod()
    {
        _game.File("other/sound/ambient/song.ogg", "o");
        var gmod = AssetIndex.Build(_other.Installation);
        Assert.Equal(ReferenceStatus.Found, new ReferenceChecker(gmod).Check("ambient/song.ogg").Status);
    }

    [Fact]
    public void ChecksWhatTheEngineWouldPlay()
    {
        var script = SoundscapeScript.Parse("""
            "s"
            {
            	"playlooping" { "volume" "1" "wave" "ambient/none.wav" "wave" "ambient/found.wav" }
            	"playrandom" { "time" "1" "rndwave" { "wave" "ambient/dupe.wav" "wave" "ambient/none.wav" } }
            }
            """);
        var refs = new ReferenceChecker(_active).CheckScript(script);
        Assert.Equal(new[] { ReferenceStatus.Found, ReferenceStatus.Duplicate, ReferenceStatus.Missing }, refs.Select(r => r.Status));
        Assert.All(refs, r => Assert.NotNull(r.Node));
    }
}
