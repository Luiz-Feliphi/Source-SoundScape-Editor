using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Core.Validation;

/// <summary>
/// Checks scripts against what the engine's client soundscape system actually does. Every message states the
/// in-game consequence. File-existence checks live with the asset index, not here.
/// </summary>
public static class SoundscapeValidator
{
    /// <summary>The engine stops following <c>playsoundscape</c> after this many levels (<c>MAX_SOUNDSCAPE_RECURSION</c>).</summary>
    public const int MaxRecursion = 8;

    /// <param name="profile">The engine the file is for; keys another engine reads are reported. Defaults to the engine source.</param>
    public static IReadOnlyList<SoundscapeDiagnostic> Validate(SoundscapeScript script, SoundscapeLibrary? library = null, EngineProfile? profile = null)
    {
        library ??= new SoundscapeLibrary(new[] { script });
        var results = new List<SoundscapeDiagnostic>();
        var ctx = new Context(script, library, results, profile ?? EngineProfile.EngineSource);

        foreach (var kv in script.Document.Diagnostics)
        {
            results.Add(new SoundscapeDiagnostic(
                kv.Severity == KvSeverity.Error ? Severity.Error : Severity.Warning,
                Codes.Syntax, kv.Message + $" ({kv.Code} at {kv.Position})", script, null, null));
        }

        CheckDuplicateNames(ctx);
        foreach (var soundscape in script.Soundscapes)
        {
            CheckSoundscape(ctx, soundscape);
        }

        return results;
    }

    /// <summary>Validates every script of a library together (cross-file nesting and duplicates).</summary>
    public static IReadOnlyList<SoundscapeDiagnostic> ValidateAll(SoundscapeLibrary library) =>
        library.Scripts.SelectMany(s => Validate(s, library)).ToList();

    private sealed record Context(SoundscapeScript Script, SoundscapeLibrary Library, List<SoundscapeDiagnostic> Results, EngineProfile Profile)
    {
        public void Add(Severity severity, string code, string message, Soundscape? soundscape, KvNode? node) =>
            Results.Add(new SoundscapeDiagnostic(severity, code, message, Script, soundscape, node));

        /// <summary>Reports a key some engine reads here but the chosen one does not; returns true when it was reported.</summary>
        public bool NotRead(KeyScope scope, string where, Soundscape s, KvNode key)
        {
            if (Profile.Reads(scope, key.Key))
            {
                return false;
            }

            var readers = EngineProfile.All.Where(p => p.Reads(scope, key.Key)).Select(p => p.Name);
            Add(Severity.Warning, Codes.NotReadByEngine,
                $"\"{key.Key}\" in {where} is read by {string.Join(" and ", readers)}, not by {Profile.Name}; there it is ignored.", s, key);
            return true;
        }
    }

    private static void CheckDuplicateNames(Context ctx)
    {
        var seen = new Dictionary<string, Soundscape>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in ctx.Script.Soundscapes)
        {
            if (seen.TryGetValue(s.Name, out var first))
            {
                ctx.Add(Severity.Warning, Codes.DuplicateName,
                    $"\"{s.Name}\" is defined twice in this file; the engine uses the first one (line {first.Node.KeyToken.Position.Line}) and ignores this one.",
                    s, s.Node);
            }
            else
            {
                seen[s.Name] = s;
                var earlier = ctx.Library.Find(s.Name);
                if (earlier is not null && earlier.Script != ctx.Script &&
                    IndexOf(ctx.Library, earlier.Script) < IndexOf(ctx.Library, ctx.Script))
                {
                    ctx.Add(Severity.Warning, Codes.DuplicateName,
                        $"\"{s.Name}\" is already defined in {Path.GetFileName(earlier.Script.Path)}, which loads first; the engine ignores this one.",
                        s, s.Node);
                }
            }
        }
    }

    private static int IndexOf(SoundscapeLibrary library, SoundscapeScript script)
    {
        for (int i = 0; i < library.Scripts.Count; i++)
        {
            if (library.Scripts[i] == script)
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    private static void CheckSoundscape(Context ctx, Soundscape s)
    {
        var rules = s.Rules;
        if (rules.Count == 0)
        {
            ctx.Add(Severity.Info, Codes.EmptySoundscape, $"\"{s.Name}\" has no rules, so it plays nothing.", s, s.Node);
        }

        var first = new Dictionary<string, KvNode>();
        foreach (var c in s.Node.Children.Where(c => c.Kind != KvNodeKind.Stray))
        {
            first.TryAdd(c.Key.ToLowerInvariant(), c);
        }

        foreach (var child in s.Node.Children)
        {
            if (child.Kind == KvNodeKind.Stray)
            {
                continue;
            }

            if (child.KeyIs(Keys.DspSpatial))
            {
                ctx.Add(Severity.Info, Codes.DspSpatial,
                    "dsp_spatial is not read by the Source SDK 2013 client; some later engine branches use it.", s, child);
            }
            else if (IsRuleKey(child.Key) && !child.IsBlock)
            {
                ctx.Add(Severity.Error, Codes.RuleNotBlock,
                    $"\"{child.Key}\" must be a block {{ … }}; as a plain value the engine ignores it.", s, child);
            }
            else if (!Keys.SoundscapeLevel.Contains(child.Key))
            {
                ctx.Add(Severity.Warning, Codes.UnknownKey,
                    $"The engine does not know \"{child.Key}\" in a soundscape and ignores it.", s, child);
            }
            else if (ctx.NotRead(KeyScope.Soundscape, "a soundscape", s, child))
            {
                // reported
            }
            else if (child.KeyIs(Keys.FadeTime))
            {
                if (!(EngineNumbers.Atof(child.Value) > 0))
                {
                    ctx.Add(Severity.Warning, Codes.FadeTime,
                        "fadetime must be more than 0 seconds; otherwise the game keeps soundscape_fadetime (3 s by default).", s, child);
                }
            }
            else if (child.KeyIs(Keys.Dsp) || child.KeyIs(Keys.DspPlayer))
            {
                CheckInteger(ctx, s, child, child.Key);
            }
            else if (child.KeyIs(Keys.DspVolume))
            {
                CheckInteger(ctx, s, child, child.Key);
                double volume = EngineNumbers.Atof(child.Value);
                if (volume is < 0 or > 2)
                {
                    ctx.Add(Severity.Warning, Codes.IntervalSuspicious,
                        $"dsp_volume {EngineNumbers.Format(volume)} is outside 0–2, the range the engine documents for the master DSP volume.", s, child);
                }
            }

            if (Keys.SoundscapeLevel.Contains(child.Key) && !IsRuleKey(child.Key) && !ReferenceEquals(first.GetValueOrDefault(child.Key.ToLowerInvariant()), child))
            {
                ctx.Add(Severity.Info, Codes.IntervalSuspicious,
                    $"\"{child.Key}\" appears more than once; the engine applies them in order, so only the last one stays in effect.", s, child);
            }
        }

        foreach (var rule in rules)
        {
            CheckUnknownKeys(ctx, s, rule);
            switch (rule)
            {
                case LoopingRule loop:
                    CheckLooping(ctx, s, loop);
                    break;
                case RandomRule random:
                    CheckRandom(ctx, s, random);
                    break;
                case NestedRule nested:
                    CheckNested(ctx, s, nested);
                    break;
            }
        }
    }

    private static bool IsRuleKey(string key) =>
        key.Equals(Keys.PlayLooping, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(Keys.PlayRandom, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(Keys.PlaySoundscape, StringComparison.OrdinalIgnoreCase);

    private static void CheckUnknownKeys(Context ctx, Soundscape s, SoundscapeRule rule)
    {
        foreach (var entry in rule.UnknownEntries)
        {
            if (rule is RandomRule && entry.KeyIs(Keys.Wave))
            {
                continue; // reported more specifically below
            }

            ctx.Add(Severity.Warning, Codes.UnknownKey,
                $"The engine does not know \"{entry.Key}\" in {rule.Key} and ignores it.", s, entry);
        }

        var scope = rule.Kind switch { RuleKind.Looping => KeyScope.Looping, RuleKind.Random => KeyScope.Random, _ => KeyScope.Nested };
        foreach (var entry in rule.Node.Children.Where(c => c.Kind != KvNodeKind.Stray && rule.KnownKeys.Contains(c.Key)))
        {
            if (!ctx.NotRead(scope, rule.Key, s, entry) && entry.IsPair &&
                (entry.KeyIs(Keys.Origin) || entry.KeyIs(Keys.AmbientOriginOverride)) && !IsOrigin(entry.Value))
            {
                ctx.Add(Severity.Warning, Codes.OriginFormat,
                    $"{entry.Key} is a point \"x, y, z\" (three numbers separated by commas); missing numbers count as 0.", s, entry);
            }
        }
    }

    /// <summary>The game splits the text at commas and reads up to three numbers (strtok + atof).</summary>
    private static bool IsOrigin(string? text)
    {
        var parts = (text ?? string.Empty).Split(',');
        return parts.Length == 3 && parts.All(p => double.TryParse(p.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _));
    }

    private static void CheckLooping(Context ctx, Soundscape s, LoopingRule loop)
    {
        var waves = loop.WaveEntries.ToList();
        if (waves.Count == 0)
        {
            ctx.Add(Severity.Warning, Codes.LoopWithoutWave, "This looping rule has no wave, so it plays nothing.", s, loop.Node);
        }
        else
        {
            if (waves.Count > 1)
            {
                ctx.Add(Severity.Warning, Codes.LoopMultipleWaves,
                    $"This looping rule has {waves.Count} waves; the engine only plays the last one (\"{waves[^1].Value}\").", s, waves[0]);
            }

            CheckWave(ctx, s, waves[^1]);
        }

        if (loop.Volume is null)
        {
            ctx.Add(Severity.Warning, Codes.LoopSilent,
                "This looping rule has no volume; the engine starts loops at volume 0, so it is silent.", s, loop.Node);
        }
        else
        {
            CheckInterval(ctx, s, Scalars.Last(loop.Node, Keys.Volume)!, "volume");
            if (loop.EffectiveVolume is { Start: 0, Range: 0 })
            {
                ctx.Add(Severity.Warning, Codes.LoopSilent, "Volume 0: the engine does not start this loop.", s, Scalars.Last(loop.Node, Keys.Volume));
            }
        }

        CheckSoundRule(ctx, s, loop, allowRandomPosition: ctx.Profile.LoopRandomPosition);
    }

    private static void CheckRandom(Context ctx, Soundscape s, RandomRule random)
    {
        foreach (var misplaced in random.MisplacedWaves)
        {
            ctx.Add(Severity.Warning, Codes.RandomMisplacedWave,
                "A wave written directly in playrandom is ignored by the engine; put it inside rndwave.", s, misplaced);
        }

        var rnd = random.RndWave;
        if (rnd is null || random.WaveEntries.Count == 0)
        {
            ctx.Add(Severity.Warning, Codes.RandomWithoutWaves,
                "This random rule has no waves in rndwave, so it plays nothing.", s, rnd ?? random.Node);
        }
        else
        {
            foreach (var entry in random.WaveEntries)
            {
                if (entry.IsBlock)
                {
                    ctx.Add(Severity.Warning, Codes.RndWaveBlock,
                        "A block inside rndwave counts as a choice but has no file name; picking it plays nothing.", s, entry);
                }
                else
                {
                    CheckWave(ctx, s, entry);
                }
            }
        }

        if (random.Time is null)
        {
            ctx.Add(Severity.Warning, Codes.RandomTime,
                "No time: the wait is 0, so this rule fires again on every update.", s, random.Node);
        }
        else
        {
            var timeNode = Scalars.Last(random.Node, Keys.Time)!;
            CheckInterval(ctx, s, timeNode, "time");
            if (random.EffectiveTime.Max <= 0)
            {
                ctx.Add(Severity.Warning, Codes.RandomTime,
                    "A time of 0 or less makes this rule fire again on every update.", s, timeNode);
            }
        }

        if (Scalars.Last(random.Node, Keys.Volume) is { } vol)
        {
            CheckInterval(ctx, s, vol, "volume");
        }
        else
        {
            ctx.Add(Severity.Warning, Codes.RandomSilent,
                "No volume: random sounds start at volume 0 in the engine, so this rule is silent.", s, random.Node);
        }

        if (random.Pitch is null)
        {
            ctx.Add(Severity.Warning, Codes.RandomSilent,
                "No pitch: random sounds start at pitch 0 and the engine refuses to play them. Add \"pitch\" \"100\".", s, random.Node);
        }

        CheckSoundRule(ctx, s, random, allowRandomPosition: true);
    }

    private static void CheckSoundRule(Context ctx, Soundscape s, SoundRule rule, bool allowRandomPosition)
    {
        if (Scalars.Last(rule.Node, Keys.Pitch) is { } pitchNode)
        {
            CheckInterval(ctx, s, pitchNode, "pitch");
            var pitch = rule.EffectivePitch;
            if (pitch.Min < 1 || pitch.Max > 255)
            {
                ctx.Add(Severity.Warning, Codes.PitchRange,
                    "Pitch is a percentage the engine stores in 0–255; values outside 1–255 do not play as written.", s, pitchNode);
            }
        }

        if (Scalars.Last(rule.Node, Keys.SoundLevel) is { Value: { } level } levelNode)
        {
            if (SoundLevels.IsNamed(level))
            {
                SoundLevels.FromName(level, out bool known);
                if (!known)
                {
                    ctx.Add(Severity.Warning, Codes.SoundLevelUnknown,
                        $"\"{level}\" is not a sound level the engine knows; it uses SNDLVL_NORM (75 dB) instead.", s, levelNode);
                }
            }
            else
            {
                CheckInterval(ctx, s, levelNode, "soundlevel");
            }
        }

        if (Scalars.Last(rule.Node, Keys.Attenuation) is { } attenuationNode)
        {
            CheckInterval(ctx, s, attenuationNode, "attenuation");
        }

        if (Scalars.Last(rule.Node, Keys.Position) is { Value: { } position } positionNode)
        {
            if (position.Equals("random", StringComparison.OrdinalIgnoreCase))
            {
                if (!allowRandomPosition)
                {
                    ctx.Add(Severity.Warning, Codes.PositionInvalid,
                        "Looping rules do not support position \"random\"; the engine reads it as position 0.", s, positionNode);
                }
            }
            else
            {
                CheckPosition(ctx, s, positionNode);
            }
        }

        CheckEmitBounds(ctx, s, rule);
    }

    /// <summary>
    /// Positioned sounds go through <c>CEngineSoundClient::EmitSoundInternal</c>, which refuses volumes outside 0–1 and
    /// sound levels outside 0–511; levels 256–511 select GoldSrc-compatible attenuation. Ambient sounds
    /// (<c>EmitAmbientSound</c>) ignore the sound level altogether.
    /// </summary>
    private static void CheckEmitBounds(Context ctx, Soundscape s, SoundRule rule)
    {
        var levelNode = rule.Node.Children.LastOrDefault(c => c.IsPair && (c.KeyIs(Keys.SoundLevel) || c.KeyIs(Keys.Attenuation)));
        if (rule.Position is null && !(ctx.Profile.OriginKey && rule.Get(Keys.Origin) is not null))
        {
            bool givenPosition = ctx.Library.FindNesters(s.Name)
                .Any(n => n.Rule.PositionOverride is not null || n.Rule.AmbientPositionOverride is not null);
            if (levelNode is not null && !givenPosition)
            {
                ctx.Add(Severity.Info, Codes.AmbientIgnoresSoundLevel,
                    $"Without a position this sound plays everywhere (EmitAmbientSound), so \"{levelNode.Key}\" has no effect " +
                    "unless a nesting playsoundscape gives it one (ambientpositionoverride / positionoverride).", s, levelNode);
            }

            return;
        }

        var volumeNode = Scalars.Last(rule.Node, Keys.Volume);
        var volume = rule switch
        {
            LoopingRule loop => loop.EffectiveVolume,
            RandomRule random => random.EffectiveVolume,
            _ => default,
        };
        if (volumeNode is not null && volume.Max > 1)
        {
            string effect = rule is LoopingRule
                ? "the loop stops rising once its volume passes 1"
                : "shots drawn above 1 are dropped";
            ctx.Add(Severity.Warning, Codes.EmitBounds,
                $"Positioned sounds are emitted with EmitSound, which refuses volumes above 1: {effect}.", s, volumeNode);
        }

        var level = rule.EffectiveSoundLevel;
        if (levelNode is null)
        {
            return;
        }

        if (level.Min < 0 || level.Max > 511)
        {
            ctx.Add(Severity.Warning, Codes.EmitBounds,
                $"Sound level {level.ToScriptText()} is outside 0–511; EmitSound refuses it and the sound does not play.", s, levelNode);
        }
        else if (level.Max >= 256)
        {
            ctx.Add(Severity.Info, Codes.CompatibilitySoundLevel,
                $"Sound level {level.ToScriptText()} is 256 or more, which the engine reads as GoldSrc-compatible: level minus 256 with a " +
                "linear distance falloff. Small attenuation values (below about 0.1) produce this.", s, levelNode);
        }
    }

    private static void CheckNested(Context ctx, Soundscape s, NestedRule nested)
    {
        var nameNode = Scalars.Last(nested.Node, Keys.Name);
        if (string.IsNullOrEmpty(nested.Name))
        {
            ctx.Add(Severity.Warning, Codes.NestedWithoutName, "This rule has no name, so it nests nothing.", s, nameNode ?? nested.Node);
        }
        else if (ctx.Library.Find(nested.Name) is null)
        {
            ctx.Add(Severity.Error, Codes.NestedUnknown,
                $"No loaded soundscape is called \"{nested.Name}\"; the engine plays nothing here.", s, nameNode);
        }

        if (Scalars.Last(nested.Node, Keys.Volume) is { } volume)
        {
            CheckInterval(ctx, s, volume, "volume");
        }

        foreach (var key in new[] { Keys.Position, Keys.PositionOverride, Keys.AmbientPositionOverride })
        {
            if (Scalars.Last(nested.Node, key) is { } node)
            {
                CheckPosition(ctx, s, node);
            }
        }

        if (Scalars.Last(nested.Node, Keys.SoundLevel) is { } sl)
        {
            ctx.Add(Severity.Info, Codes.NestedSoundLevel, "soundlevel is not supported on playsoundscape; the engine ignores it.", s, sl);
        }

        if (!string.IsNullOrEmpty(nested.Name))
        {
            CheckNesting(ctx, s, nested);
        }
    }

    /// <summary>Follows the nesting chain from this rule, reporting cycles and chains deeper than the engine follows.</summary>
    private static void CheckNesting(Context ctx, Soundscape owner, NestedRule start)
    {
        var path = new List<string> { owner.Name };
        int deepest = 0;
        bool cycle = false;

        void Walk(string name, int depth, HashSet<string> visiting)
        {
            if (cycle)
            {
                return;
            }

            deepest = Math.Max(deepest, depth);
            if (!visiting.Add(name))
            {
                cycle = true;
                path.Add(name);
                return;
            }

            path.Add(name);
            var target = ctx.Library.Find(name);
            if (target is not null && depth <= MaxRecursion)
            {
                foreach (var child in target.Rules.OfType<NestedRule>())
                {
                    if (!string.IsNullOrEmpty(child.Name))
                    {
                        Walk(child.Name, depth + 1, visiting);
                        if (cycle)
                        {
                            return;
                        }
                    }
                }
            }

            path.RemoveAt(path.Count - 1);
            visiting.Remove(name);
        }

        Walk(start.Name!, 1, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { owner.Name });

        var nameNode = Scalars.Last(start.Node, Keys.Name);
        if (cycle)
        {
            ctx.Add(Severity.Error, Codes.NestedCycle,
                "This soundscape nests itself: " + string.Join(" → ", path) +
                $". The engine follows it {MaxRecursion} levels deep, playing the same sounds again at every level.", owner, nameNode);
        }
        else if (deepest > MaxRecursion)
        {
            ctx.Add(Severity.Warning, Codes.NestedTooDeep,
                $"Nesting goes deeper than {MaxRecursion} levels; the engine stops there and the deepest soundscapes do not play.", owner, nameNode);
        }
    }

    private static void CheckWave(Context ctx, Soundscape s, KvNode waveNode)
    {
        string value = waveNode.Value ?? string.Empty;
        if (value.Trim().Length == 0)
        {
            ctx.Add(Severity.Warning, Codes.EmptyWave, "The wave is empty, so nothing plays.", s, waveNode);
            return;
        }

        string path = SoundChars.Skip(value).Replace('\\', '/');
        if (path.StartsWith("sound/", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Add(Severity.Warning, Codes.WavePath,
                $"Wave paths are relative to sound/; the engine will look for \"sound/{path}\".", s, waveNode);
        }
        else if (path.Contains(':') || path.StartsWith('/'))
        {
            ctx.Add(Severity.Warning, Codes.WavePath, "Wave paths must be relative to the game's sound/ folder.", s, waveNode);
        }

        string ext = Path.GetExtension(path);
        if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Add(Severity.Info, Codes.WavePath,
                "Source SDK 2013 plays only .wav and .mp3; .ogg works only in branches that added it (e.g. Garry's Mod).", s, waveNode);
        }
        else if (!ext.Equals(".wav", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Add(Severity.Warning, Codes.WavePath, $"\"{ext}\" is not a format the engine plays (use .wav or .mp3).", s, waveNode);
        }
    }

    private static void CheckPosition(Context ctx, Soundscape s, KvNode node)
    {
        string value = node.Value ?? string.Empty;
        EngineNumbers.ParseFloatPrefix(value, out int consumed);
        if (consumed == 0)
        {
            ctx.Add(Severity.Warning, Codes.PositionInvalid, $"\"{value}\" is not a number; the engine reads position 0.", s, node);
            return;
        }

        int position = EngineNumbers.KeyValuesInt(value);
        if (position < 0 || position > 7)
        {
            ctx.Add(Severity.Warning, Codes.PositionInvalid,
                $"env_soundscape has positions 0–7; position {position} only works if a nesting rule shifts it into that range.", s, node);
        }
    }

    private static void CheckInteger(Context ctx, Soundscape s, KvNode node, string what)
    {
        string value = node.Value ?? string.Empty;
        EngineNumbers.ParseFloatPrefix(value, out int consumed);
        if (consumed == 0)
        {
            ctx.Add(Severity.Warning, Codes.IntervalSuspicious, $"{what} \"{value}\" is not a number; the engine reads 0.", s, node);
        }
    }

    /// <summary>Flags interval text the engine reads differently than a person would expect.</summary>
    private static void CheckInterval(Context ctx, Soundscape s, KvNode node, string what)
    {
        string value = node.Value ?? string.Empty;
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            ctx.Add(Severity.Warning, Codes.IntervalSuspicious, $"{what} is empty; the engine reads 0.", s, node);
            return;
        }

        if (parts.Length > 2)
        {
            ctx.Add(Severity.Warning, Codes.IntervalSuspicious,
                $"{what} \"{value}\" has {parts.Length} numbers; the engine only uses the first two.", s, node);
        }

        foreach (var part in parts.Take(2))
        {
            EngineNumbers.ParseFloatPrefix(part, out int consumed);
            string trimmed = part.Trim();
            if (consumed == 0)
            {
                ctx.Add(Severity.Warning, Codes.IntervalSuspicious, $"{what} \"{part.Trim()}\" is not a number; the engine reads 0.", s, node);
                return;
            }

            if (consumed < part.TrimEnd().Length && trimmed.Contains(' '))
            {
                ctx.Add(Severity.Warning, Codes.IntervalSuspicious,
                    $"{what} \"{value}\": ranges are written with a comma (\"a,b\"); the engine reads only {EngineNumbers.Format(EngineNumbers.Atof(part))}.", s, node);
                return;
            }

            if (consumed < part.TrimEnd().Length)
            {
                ctx.Add(Severity.Warning, Codes.IntervalSuspicious,
                    $"{what} \"{value}\" has extra characters; the engine reads {EngineNumbers.Format(EngineNumbers.Atof(part))}.", s, node);
                return;
            }
        }
    }
}
