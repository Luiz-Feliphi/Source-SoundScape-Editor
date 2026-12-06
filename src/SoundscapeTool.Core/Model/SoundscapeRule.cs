using SoundscapeTool.Core.Engine;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Core.Model;

public enum RuleKind
{
    Looping,
    Random,
    Nested,
}

/// <summary>
/// A <c>playlooping</c>, <c>playrandom</c> or <c>playsoundscape</c> block. Properties read and write the underlying
/// KeyValues node directly; unknown keys and comments inside the block are never touched.
/// </summary>
public abstract class SoundscapeRule : IEquatable<SoundscapeRule>
{
    protected SoundscapeRule(KvNode node) => Node = node;

    public KvNode Node { get; }

    public abstract RuleKind Kind { get; }

    public string Key => Node.Key;

    public static string KeyFor(RuleKind kind) => kind switch
    {
        RuleKind.Looping => Keys.PlayLooping,
        RuleKind.Random => Keys.PlayRandom,
        _ => Keys.PlaySoundscape,
    };

    public static SoundscapeRule? TryCreate(KvNode node)
    {
        if (!node.IsBlock)
        {
            return null;
        }

        if (node.KeyIs(Keys.PlayLooping))
        {
            return new LoopingRule(node);
        }

        if (node.KeyIs(Keys.PlayRandom))
        {
            return new RandomRule(node);
        }

        return node.KeyIs(Keys.PlaySoundscape) ? new NestedRule(node) : null;
    }

    /// <summary>Keys this kind of rule understands; anything else is ignored by the engine.</summary>
    public IReadOnlySet<string> KnownKeys => Kind switch
    {
        RuleKind.Looping => Keys.Looping,
        RuleKind.Random => Keys.Random,
        _ => Keys.Nested,
    };

    public IEnumerable<KvNode> UnknownEntries => Node.Children.Where(c => c.Kind != KvNodeKind.Stray && !KnownKeys.Contains(c.Key));

    public string? Volume
    {
        get => Scalars.Get(Node, Keys.Volume);
        set => Scalars.Set(Node, Keys.Volume, value);
    }

    public string? Position
    {
        get => Scalars.Get(Node, Keys.Position);
        set => Scalars.Set(Node, Keys.Position, value);
    }

    public string? Get(string key) => Scalars.Get(Node, key);

    public void Set(string key, string? value) => Scalars.Set(Node, key, value);

    public bool Equals(SoundscapeRule? other) => other is not null && ReferenceEquals(Node, other.Node);

    public override bool Equals(object? obj) => obj is SoundscapeRule r && Equals(r);

    public override int GetHashCode() => Node.GetHashCode();
}

/// <summary>Shared by looping and random rules: pitch, sound level, attenuation, restore flag.</summary>
public abstract class SoundRule : SoundscapeRule
{
    protected SoundRule(KvNode node) : base(node)
    {
    }

    public string? Pitch
    {
        get => Scalars.Get(Node, Keys.Pitch);
        set => Scalars.Set(Node, Keys.Pitch, value);
    }

    public string? SoundLevel
    {
        get => Scalars.Get(Node, Keys.SoundLevel);
        set => Scalars.Set(Node, Keys.SoundLevel, value);
    }

    public string? Attenuation
    {
        get => Scalars.Get(Node, Keys.Attenuation);
        set => Scalars.Set(Node, Keys.Attenuation, value);
    }

    public bool SuppressOnRestore
    {
        get => EngineNumbers.Atoi(Scalars.Get(Node, Keys.SuppressOnRestore)) != 0;
        set => Scalars.Set(Node, Keys.SuppressOnRestore, value ? "1" : null);
    }

    /// <summary>
    /// The engine's effective sound level: <c>attenuation</c> and <c>soundlevel</c> are applied in order, the later
    /// one winning. Named levels are fixed; numeric ones are intervals.
    /// </summary>
    public Interval EffectiveSoundLevel
    {
        get
        {
            var level = DefaultSoundLevel;
            foreach (var child in Node.Children.Where(c => c.IsPair))
            {
                if (child.KeyIs(Keys.Attenuation))
                {
                    var atten = Interval.Read(child.Value);
                    int start = SoundLevels.FromAttenuation(atten.Start);
                    level = new Interval(start, SoundLevels.FromAttenuation(atten.Start + atten.Range) - start);
                }
                else if (child.KeyIs(Keys.SoundLevel) && child.Value is { } v)
                {
                    level = SoundLevels.IsNamed(v) ? Interval.Fixed(SoundLevels.FromName(v, out _)) : Interval.Read(v);
                }
            }

            return level;
        }
    }

    /// <summary>
    /// Pitch the engine uses. Loops start from <c>PITCH_NORM</c> (100); random sounds are zero-initialised
    /// (<c>randomsound_t::Init</c>), and the engine refuses to play a sound with pitch 0.
    /// </summary>
    public Interval EffectivePitch => Pitch is not null ? Interval.Read(Pitch) : Interval.Fixed(DefaultPitch);

    /// <summary>Pitch without a <c>pitch</c> key: 100 for loops, 0 (silent) for random sounds.</summary>
    protected abstract double DefaultPitch { get; }

    /// <summary>Sound level without keys: <c>ATTN_TO_SNDLVL(ATTN_NORM)</c> = 75 for loops, 0 (<c>SNDLVL_NONE</c>) for random sounds.</summary>
    protected abstract Interval DefaultSoundLevel { get; }
}

/// <summary><c>playlooping</c>: one wave that plays for as long as the soundscape is active.</summary>
public sealed class LoopingRule : SoundRule
{
    internal LoopingRule(KvNode node) : base(node)
    {
    }

    public override RuleKind Kind => RuleKind.Looping;

    protected override double DefaultPitch => 100;

    protected override Interval DefaultSoundLevel => Interval.Fixed(SoundLevels.FromAttenuation(SoundLevels.AttnNorm));

    /// <summary>Every <c>wave</c> key; the engine plays the last one.</summary>
    public IEnumerable<KvNode> WaveEntries => Node.FindAll(Keys.Wave).Where(n => n.IsPair);

    public string? Wave
    {
        get => Scalars.Get(Node, Keys.Wave);
        set => Scalars.Set(Node, Keys.Wave, value);
    }

    /// <summary>Without a <c>volume</c> key the engine's volume stays 0 and the loop never starts.</summary>
    public Interval EffectiveVolume => Volume is null ? Interval.Fixed(0) : Interval.Read(Volume);
}

/// <summary><c>playrandom</c>: fires one wave from <c>rndwave</c> after a random wait, over and over.</summary>
public sealed class RandomRule : SoundRule
{
    internal RandomRule(KvNode node) : base(node)
    {
    }

    public override RuleKind Kind => RuleKind.Random;

    protected override double DefaultPitch => 0;

    protected override Interval DefaultSoundLevel => default;

    public string? Time
    {
        get => Scalars.Get(Node, Keys.Time);
        set => Scalars.Set(Node, Keys.Time, value);
    }

    /// <summary>The <c>rndwave</c> block the engine uses (the last one).</summary>
    public KvNode? RndWave => Node.FindAll(Keys.RndWave).LastOrDefault(n => n.IsBlock);

    /// <summary>Entries the engine picks from: every child of <c>rndwave</c>, whatever its key.</summary>
    public IReadOnlyList<KvNode> WaveEntries => RndWave?.Children.Where(c => c.Kind != KvNodeKind.Stray).ToList() ?? new List<KvNode>();

    public IReadOnlyList<string> Waves => WaveEntries.Select(w => w.Value ?? string.Empty).ToList();

    /// <summary><c>wave</c> keys written directly in the block; the engine ignores them.</summary>
    public IEnumerable<KvNode> MisplacedWaves => Node.FindAll(Keys.Wave);

    public KvNode AddWave(string path, int? index = null)
    {
        var rnd = RndWave;
        if (rnd is null)
        {
            rnd = KvNode.NewBlock(Keys.RndWave);
            Node.AddChild(rnd);
        }

        var entry = KvNode.NewPair(Keys.Wave, path);
        rnd.InsertChild(index ?? rnd.Children.Count, entry);
        return entry;
    }

    public bool RemoveWave(KvNode entry) => RndWave?.RemoveChild(entry) ?? false;

    public Interval EffectiveVolume => Interval.Read(Volume);

    public Interval EffectiveTime => Interval.Read(Time);
}

/// <summary><c>playsoundscape</c>: plays another soundscape inside this one.</summary>
public sealed class NestedRule : SoundscapeRule
{
    internal NestedRule(KvNode node) : base(node)
    {
    }

    public override RuleKind Kind => RuleKind.Nested;

    public string? Name
    {
        get => Scalars.Get(Node, Keys.Name);
        set => Scalars.Set(Node, Keys.Name, value);
    }

    public string? PositionOverride
    {
        get => Scalars.Get(Node, Keys.PositionOverride);
        set => Scalars.Set(Node, Keys.PositionOverride, value);
    }

    public string? AmbientPositionOverride
    {
        get => Scalars.Get(Node, Keys.AmbientPositionOverride);
        set => Scalars.Set(Node, Keys.AmbientPositionOverride, value);
    }

    /// <summary>Volume multiplier; without the key the nested soundscape inherits the parent's volume (×1).</summary>
    public Interval EffectiveVolume => Volume is null ? Interval.Fixed(1) : Interval.Read(Volume);
}
