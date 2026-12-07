using SoundscapeTool.Core.Model;

namespace SoundscapeTool.Core.Editing;

/// <summary>A key and value copied from a rule.</summary>
public sealed record RuleProperty(string Key, string Value);

/// <summary>What pasting properties did: keys written, and keys refused because the target rule does not read them.</summary>
public sealed record PasteResult(IReadOnlyList<string> Applied, IReadOnlyList<string> Refused);

/// <summary>Copying, pasting and comparing the properties of rules, following what each rule type actually reads.</summary>
public static class RuleTools
{
    /// <summary>Keys that say what a rule plays rather than how: never copied as a "property".</summary>
    public static readonly IReadOnlySet<string> IdentityKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Keys.Wave, Keys.RndWave, Keys.Name };

    /// <summary>The set scalar properties of a rule (the last value of each key, as the engine reads it), optionally only <paramref name="keys"/>.</summary>
    public static IReadOnlyList<RuleProperty> Copy(SoundscapeRule rule, IEnumerable<string>? keys = null)
    {
        var wanted = keys is null ? null : new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        return rule.KnownKeys
            .Where(k => !IdentityKeys.Contains(k) && (wanted is null || wanted.Contains(k)))
            .Select(k => (Key: k, Value: rule.Get(k)))
            .Where(p => p.Value is not null)
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => new RuleProperty(p.Key, p.Value!))
            .ToList();
    }

    /// <summary>Writes the properties the target reads; the others are refused (reported, never written as dead keys).</summary>
    public static PasteResult Paste(SoundscapeRule target, IEnumerable<RuleProperty> properties)
    {
        var applied = new List<string>();
        var refused = new List<string>();
        foreach (var p in properties)
        {
            if (target.KnownKeys.Contains(p.Key) && !IdentityKeys.Contains(p.Key))
            {
                target.Set(p.Key, p.Value);
                applied.Add(p.Key);
            }
            else
            {
                refused.Add(p.Key);
            }
        }

        return new PasteResult(applied, refused);
    }

    /// <summary>The differences between two rules, one line each; empty when they are the same.</summary>
    public static IReadOnlyList<string> Compare(SoundscapeRule a, SoundscapeRule b)
    {
        var lines = new List<string>();
        if (!a.Key.Equals(b.Key, StringComparison.OrdinalIgnoreCase))
        {
            lines.Add($"type: {a.Key} ≠ {b.Key}");
        }

        foreach (string key in a.KnownKeys.Union(b.KnownKeys, StringComparer.OrdinalIgnoreCase)
                     .Where(k => !k.Equals(Keys.RndWave, StringComparison.OrdinalIgnoreCase) && !k.Equals(Keys.Wave, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            string? va = a.KnownKeys.Contains(key) ? a.Get(key) : null;
            string? vb = b.KnownKeys.Contains(key) ? b.Get(key) : null;
            if (!string.Equals(va, vb, StringComparison.Ordinal))
            {
                lines.Add($"{key}: {Show(a, key, va)} ≠ {Show(b, key, vb)}");
            }
        }

        var wa = Waves(a);
        var wb = Waves(b);
        var onlyA = wa.Except(wb, StringComparer.OrdinalIgnoreCase).ToList();
        var onlyB = wb.Except(wa, StringComparer.OrdinalIgnoreCase).ToList();
        if (onlyA.Count > 0)
        {
            lines.Add("waves only in the first: " + string.Join(", ", onlyA));
        }

        if (onlyB.Count > 0)
        {
            lines.Add("waves only in the second: " + string.Join(", ", onlyB));
        }

        string ua = string.Join("\n", a.UnknownEntries.Select(n => n.ToString()));
        string ub = string.Join("\n", b.UnknownEntries.Select(n => n.ToString()));
        if (ua != ub)
        {
            lines.Add("other entries (kept as they are) differ");
        }

        return lines;
    }

    private static string Show(SoundscapeRule rule, string key, string? value) =>
        value is not null ? $"\"{value}\"" : rule.KnownKeys.Contains(key) ? "(not set)" : $"(not read by {rule.Key})";

    private static IReadOnlyList<string> Waves(SoundscapeRule rule) => rule switch
    {
        LoopingRule l => l.Wave is { Length: > 0 } w ? new[] { w } : Array.Empty<string>(),
        RandomRule r => r.Waves,
        _ => Array.Empty<string>(),
    };
}
