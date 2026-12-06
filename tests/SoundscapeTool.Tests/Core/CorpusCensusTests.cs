using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;
using Xunit.Abstractions;

namespace SoundscapeTool.Tests.Core;

/// <summary>
/// The property model is checked against every real file in tests/corpus: every key the corpus uses on a rule must be
/// either modelled (and shown in the properties panel) or a key the model knowingly keeps as an unknown entry.
/// A new corpus file with a new key fails here, so the docs (docs/soundscape-format.md) and the panel get updated.
/// </summary>
public sealed class CorpusCensusTests
{
    private readonly ITestOutputHelper _output;

    public CorpusCensusTests(ITestOutputHelper output) => _output = output;

    /// <summary>Keys seen in the corpus that the engine does not read on that rule; kept verbatim, shown under Advanced.</summary>
    private static readonly Dictionary<string, string[]> KnownUnknowns = new()
    {
        ["playlooping"] = Array.Empty<string>(),
        ["playrandom"] = new[] { "wave" }, // 6× in the corpus: the engine only reads rndwave; the validator warns (RandomMisplacedWave)
        ["playsoundscape"] = Array.Empty<string>(),
    };

    [Fact]
    public void Every_rule_key_in_the_corpus_is_modelled_or_knowingly_kept()
    {
        var keys = new SortedDictionary<string, SortedDictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        var unknown = new SortedDictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        var soundscapeKeys = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int files = 0, soundscapes = 0, rules = 0;
        foreach (string file in Corpus.Files)
        {
            files++;
            var script = SoundscapeScript.Load(file);
            foreach (var s in script.Soundscapes)
            {
                soundscapes++;
                foreach (var child in s.Node.Children.Where(c => c.Kind != KvNodeKind.Stray))
                {
                    soundscapeKeys[child.Key] = soundscapeKeys.GetValueOrDefault(child.Key) + 1;
                }

                foreach (var rule in s.Rules)
                {
                    rules++;
                    var counts = keys.TryGetValue(rule.Key, out var c) ? c : keys[rule.Key] = new(StringComparer.OrdinalIgnoreCase);
                    foreach (var child in rule.Node.Children.Where(n => n.Kind != KvNodeKind.Stray))
                    {
                        counts[child.Key] = counts.GetValueOrDefault(child.Key) + 1;
                    }

                    foreach (var u in rule.UnknownEntries)
                    {
                        (unknown.TryGetValue(rule.Key, out var set) ? set : unknown[rule.Key] = new(StringComparer.OrdinalIgnoreCase)).Add(u.Key);
                    }
                }
            }
        }

        _output.WriteLine($"{files} files, {soundscapes} soundscapes, {rules} rules");
        _output.WriteLine("soundscape keys: " + string.Join(", ", soundscapeKeys.Select(k => $"{k.Key}={k.Value}")));
        foreach (var (rule, counts) in keys)
        {
            _output.WriteLine($"{rule}: " + string.Join(", ", counts.Select(k => $"{k.Key}={k.Value}")));
        }

        foreach (var (rule, set) in unknown)
        {
            _output.WriteLine($"{rule} unknown: " + string.Join(", ", set));
            Assert.Equal(KnownUnknowns.GetValueOrDefault(rule.ToLowerInvariant()) ?? Array.Empty<string>(), set.ToArray());
        }
    }
}
