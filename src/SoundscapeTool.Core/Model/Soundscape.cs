using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Core.Model;

/// <summary>One named soundscape: a top-level block of a soundscape script.</summary>
public sealed class Soundscape : IEquatable<Soundscape>
{
    internal Soundscape(KvNode node, SoundscapeScript script)
    {
        Node = node;
        Script = script;
    }

    public KvNode Node { get; }

    public SoundscapeScript Script { get; }

    public string Name
    {
        get => Node.Key;
        set => Node.Key = value;
    }

    /// <summary>Value of a soundscape-level key (the last occurrence, as the engine reads it).</summary>
    public string? Get(string key) => Scalars.Get(Node, key);

    /// <summary>Sets a soundscape-level key in place; null removes every occurrence.</summary>
    public void Set(string key, string? value) => Scalars.Set(Node, key, value);

    public string? Dsp
    {
        get => Scalars.Get(Node, Keys.Dsp);
        set => Scalars.Set(Node, Keys.Dsp, value);
    }

    public string? DspPlayer
    {
        get => Scalars.Get(Node, Keys.DspPlayer);
        set => Scalars.Set(Node, Keys.DspPlayer, value);
    }

    public string? DspVolume
    {
        get => Scalars.Get(Node, Keys.DspVolume);
        set => Scalars.Set(Node, Keys.DspVolume, value);
    }

    public string? SoundMixer
    {
        get => Scalars.Get(Node, Keys.SoundMixer);
        set => Scalars.Set(Node, Keys.SoundMixer, value);
    }

    public IReadOnlyList<SoundscapeRule> Rules =>
        Node.Children.Select(SoundscapeRule.TryCreate).Where(r => r is not null).Select(r => r!).ToList();

    /// <summary>Entries the engine does not understand at soundscape level (kept as they are).</summary>
    public IEnumerable<KvNode> UnknownEntries =>
        Node.Children.Where(c => c.Kind != KvNodeKind.Stray && !(Keys.SoundscapeLevel.Contains(c.Key) && (c.IsBlock == IsBlockKey(c.Key))));

    /// <summary>Adds a rule with sensible defaults, after the rule at <paramref name="afterIndex"/> (or at the end).</summary>
    public SoundscapeRule AddRule(RuleKind kind, int? afterIndex = null)
    {
        var block = KvNode.NewBlock(SoundscapeRule.KeyFor(kind));
        switch (kind)
        {
            case RuleKind.Looping:
                block.AddChild(KvNode.NewPair(Keys.Volume, "1"));
                block.AddChild(KvNode.NewPair(Keys.Pitch, "100"));
                block.AddChild(KvNode.NewPair(Keys.Wave, string.Empty));
                break;
            case RuleKind.Random:
                block.AddChild(KvNode.NewPair(Keys.Time, "10,20"));
                block.AddChild(KvNode.NewPair(Keys.Volume, "1"));
                block.AddChild(KvNode.NewPair(Keys.Pitch, "100"));
                block.AddChild(KvNode.NewBlock(Keys.RndWave));
                break;
            default:
                block.AddChild(KvNode.NewPair(Keys.Name, string.Empty));
                block.AddChild(KvNode.NewPair(Keys.Volume, "1"));
                break;
        }

        InsertRuleNode(block, afterIndex);
        return SoundscapeRule.TryCreate(block)!;
    }

    public SoundscapeRule DuplicateRule(SoundscapeRule rule)
    {
        var rules = Rules.ToList();
        int index = rules.IndexOf(rule);
        if (index < 0)
        {
            throw new ArgumentException("The rule does not belong to this soundscape.", nameof(rule));
        }

        var copy = rule.Node.Clone();
        InsertRuleNode(copy, index);
        return SoundscapeRule.TryCreate(copy)!;
    }

    /// <summary>Inserts a copy of a rule block (from the clipboard, a preset or another file) after the rule at <paramref name="afterIndex"/>.</summary>
    public SoundscapeRule InsertRule(KvNode block, int? afterIndex = null)
    {
        var copy = block.Clone();
        if (SoundscapeRule.TryCreate(copy) is null)
        {
            throw new ArgumentException($"\"{block.Key}\" is not a rule block.", nameof(block));
        }

        InsertRuleNode(copy, afterIndex);
        return SoundscapeRule.TryCreate(copy)!;
    }

    public bool RemoveRule(SoundscapeRule rule) => Node.RemoveChild(rule.Node);

    /// <summary>Moves a rule to <paramref name="newRuleIndex"/> among the rules (other entries keep their places).</summary>
    public void MoveRule(SoundscapeRule rule, int newRuleIndex)
    {
        var rules = Rules.ToList();
        if (!rules.Contains(rule))
        {
            throw new ArgumentException("The rule does not belong to this soundscape.", nameof(rule));
        }

        rules.Remove(rule);
        newRuleIndex = Math.Clamp(newRuleIndex, 0, rules.Count);
        Node.RemoveChild(rule.Node);
        int childIndex = newRuleIndex < rules.Count ? Node.IndexOf(rules[newRuleIndex].Node) : Node.Children.Count;
        Node.InsertChild(childIndex, rule.Node);
    }

    private void InsertRuleNode(KvNode block, int? afterRuleIndex)
    {
        var rules = Rules;
        int childIndex = afterRuleIndex is { } i && i >= 0 && i < rules.Count
            ? Node.IndexOf(rules[i].Node) + 1
            : Node.Children.Count;
        Node.InsertChild(childIndex, block);
    }

    private static bool IsBlockKey(string key) =>
        key.Equals(Keys.PlayLooping, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(Keys.PlayRandom, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(Keys.PlaySoundscape, StringComparison.OrdinalIgnoreCase);

    public bool Equals(Soundscape? other) => other is not null && ReferenceEquals(Node, other.Node);

    public override bool Equals(object? obj) => obj is Soundscape s && Equals(s);

    public override int GetHashCode() => Node.GetHashCode();

    public override string ToString() => Name;
}
