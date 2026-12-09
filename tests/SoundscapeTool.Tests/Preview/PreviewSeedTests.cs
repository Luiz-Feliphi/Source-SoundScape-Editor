using SoundscapeTool.Audio.Mixing;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Preview;
using SoundscapeTool.Tests.Audio;

namespace SoundscapeTool.Tests.Preview;

/// <summary>Deterministic preview: a seed makes every restart repeat the same random choices.</summary>
public sealed class PreviewSeedTests
{
    private const string Script = """
        "s"
        {
            "playrandom"
            {
                "time" "0.2, 1.5"
                "volume" "0.3, 1"
                "pitch" "80, 120"
                "position" "random"
                "soundlevel" "60, 90"
                "rndwave" { "wave" "a.wav" "wave" "b.wav" "wave" "c.wav" "wave" "d.wav" }
            }
        }
        """;

    private static List<string> Run(int? seed, int engineSeed)
    {
        var mixer = new Mixer(44100);
        var clip = TestWaves.Pcm16(4410);
        var engine = new PreviewEngine(mixer, new ClipCache(_ => clip), seed: engineSeed) { Seed = seed };
        var events = new List<PreviewEvent>();
        engine.EventRaised += events.Add;
        var parsed = SoundscapeScript.Parse(Script);
        engine.Restart(PreviewProgram.Build(parsed.Find("s")!, new SoundscapeLibrary(new[] { parsed })), ListenerSetup.ConsoleCommand());
        var buffer = new float[Mixer.BlockFrames * 2];
        for (int frames = 44100 * 10; frames > 0; frames -= Mixer.BlockFrames)
        {
            mixer.Read(buffer, 0, buffer.Length);
        }

        return events.Where(e => e.Kind == PreviewEventKind.RandomPlayed).Select(e => $"{e.Time:0.000} {e.Message}").ToList();
    }

    [Fact]
    public void The_same_seed_replays_the_same_shots_whatever_the_engine_was_built_with()
    {
        var first = Run(seed: 1234, engineSeed: 1);
        var second = Run(seed: 1234, engineSeed: 99);
        Assert.True(first.Count >= 5);
        Assert.Equal(first, second);
        Assert.NotEqual(first, Run(seed: 4321, engineSeed: 1));
    }
}
