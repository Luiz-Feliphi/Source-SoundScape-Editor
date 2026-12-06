namespace SoundscapeTool.Core.Engine;

/// <summary>
/// The engine's <c>interval_t</c>: a start and a (possibly negative) range. Read from text exactly like
/// <c>ReadInterval</c> in <c>game/shared/interval.cpp</c>: split on commas, <c>atof</c> the first two parts.
/// </summary>
public readonly record struct Interval(double Start, double Range)
{
    public double Min => Math.Min(Start, Start + Range);

    public double Max => Math.Max(Start, Start + Range);

    public bool IsFixed => Range == 0;

    public static Interval Fixed(double value) => new(value, 0);

    public static Interval FromBounds(double first, double second) => new(first, second - first);

    /// <summary>Engine-exact parse. Empty strings between commas are skipped, as <c>strtok</c> does.</summary>
    public static Interval Read(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return default;
        }

        // The engine copies into a 128-byte buffer first.
        if (text.Length > 127)
        {
            text = text[..127];
        }

        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return default;
        }

        double start = EngineNumbers.Atof(parts[0]);
        double range = parts.Length > 1 ? EngineNumbers.Atof(parts[1]) - start : 0;
        return new Interval(start, range);
    }

    /// <summary><c>RandomInterval</c>: <c>start + RandomFloat(0, range)</c>, or <c>start</c> when the range is 0.</summary>
    public double Sample(Random random) => Range == 0 ? Start : Start + random.NextDouble() * Range;

    /// <summary>Text as it would be written in a script: <c>a</c> or <c>a,b</c>.</summary>
    public string ToScriptText() =>
        Range == 0 ? EngineNumbers.Format(Start) : EngineNumbers.Format(Start) + "," + EngineNumbers.Format(Start + Range);

    public override string ToString() => ToScriptText();
}
