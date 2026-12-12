using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Core.Editing;

/// <summary>A named rule to insert: <see cref="Rule"/> is a detached rule block (playlooping, playrandom or playsoundscape).</summary>
public sealed record RulePreset(string Name, string Description, KvNode Rule, bool IsBuiltin)
{
    public string Kind => Rule.Key;
}

/// <summary>
/// Rule presets. The built-in ones use the values found most often in the corpus of real soundscapes
/// (tests/corpus, see docs/soundscape-format.md); user presets are saved as KeyValues in one file:
/// <c>"Preset name" { "description" "…" "playlooping" { … } }</c>.
/// </summary>
public static class RulePresets
{
    private const string BuiltinText = """
        "Ambient loop"
        {
            "description"   "Room tone everywhere around the player (no position). Most common loop: pitch 100."
            "playlooping" { "volume" "0.5" "pitch" "100" "wave" "" }
        }
        "Mechanical loop"
        {
            "description"   "A machine at an env_soundscape position, carrying like SNDLVL_70dB (the most common positioned loop level)."
            "playlooping" { "volume" "0.7" "pitch" "100" "position" "0" "soundlevel" "SNDLVL_70dB" "wave" "" }
        }
        "Interior ambience"
        {
            "description"   "Quiet indoor bed without position, for a soundscape that sets an indoor DSP."
            "playlooping" { "volume" "0.3" "pitch" "100" "wave" "" }
        }
        "Exterior ambience"
        {
            "description"   "Wind or birds around the listener: random position, far-carrying SNDLVL_140dB, 10–20 s apart."
            "playrandom" { "time" "10,20" "volume" "0.3,0.5" "pitch" "90,110" "position" "random" "soundlevel" "SNDLVL_140dB" "rndwave" { } }
        }
        "Environmental random"
        {
            "description"   "Occasional nearby one-shots (creaks, drips) at a random position, 5–15 s apart."
            "playrandom" { "time" "5,15" "volume" "0.4,0.7" "pitch" "95,105" "position" "random" "soundlevel" "SNDLVL_75dB" "rndwave" { } }
        }
        "Distant sound"
        {
            "description"   "Far-away events (gunfire, thunder): quiet, rare, from a random position with SNDLVL_140dB."
            "playrandom" { "time" "15,40" "volume" "0.2,0.4" "pitch" "90,110" "position" "random" "soundlevel" "SNDLVL_140dB" "rndwave" { } }
        }
        """;

    public static IReadOnlyList<RulePreset> Builtin { get; } = Parse(BuiltinText, builtin: true);

    /// <summary>The user's presets in <paramref name="path"/> (none when the file is missing or unreadable).</summary>
    public static IReadOnlyList<RulePreset> LoadUser(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path), builtin: false) : Array.Empty<RulePreset>();
        }
        catch (IOException)
        {
            return Array.Empty<RulePreset>();
        }
    }

    /// <summary>Adds (or replaces, by name) a user preset holding a copy of <paramref name="rule"/>.</summary>
    public static void SaveUser(string path, string name, string description, SoundscapeRule rule)
    {
        var doc = File.Exists(path) ? KvDocument.Parse(File.ReadAllText(path)) : KvDocument.Empty();
        foreach (var old in doc.Root.FindAll(name).ToList())
        {
            doc.Root.RemoveChild(old);
        }

        var block = KvNode.NewBlock(name);
        block.AddChild(KvNode.NewPair("description", description));
        block.AddChild(rule.Node.Clone());
        doc.Root.AddChild(block);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Temporary file, then replace: a failed write never leaves the user's presets half-written.
        string temp = path + ".tmp";
        File.WriteAllText(temp, KvFormatter.Format(doc));
        File.Move(temp, path, overwrite: true);
    }

    public static IReadOnlyList<RulePreset> Parse(string text, bool builtin) =>
        KvDocument.Parse(text).Root.Children
            .Where(c => c.IsBlock)
            .Select(c => (Block: c, Rule: c.Children.FirstOrDefault(r => r.IsBlock && SoundscapeRule.TryCreate(r) is not null)))
            .Where(p => p.Rule is not null)
            .Select(p => new RulePreset(p.Block.Key, p.Block.Find("description")?.Value ?? string.Empty, p.Rule!, builtin))
            .ToList();
}
