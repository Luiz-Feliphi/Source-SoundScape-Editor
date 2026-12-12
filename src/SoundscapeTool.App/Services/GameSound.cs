using System.Globalization;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.App.Services;

/// <summary>One sound script entry, reduced to what the preview plays: the first wave and the volume.</summary>
public sealed record GameSound(string Wave, float Volume)
{
    /// <summary>Reads an entry such as <c>"Player.AmbientUnderWater" { "volume" "0.22" "wave" "ambient/water/underwater.wav" }</c>.</summary>
    public static GameSound? From(KvNode entry)
    {
        string? wave = FirstWave(entry);
        return wave is null ? null : new GameSound(wave, ParseVolume(entry.Find("volume")?.Value));
    }

    private static string? FirstWave(KvNode node)
    {
        foreach (var child in node.Children)
        {
            if (child.KeyIs("wave") && !string.IsNullOrWhiteSpace(child.Value))
            {
                return child.Value;
            }

            if (child.Children.Count > 0 && FirstWave(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    // shortcut: a "min,max" range plays at its middle instead of a random pick per play; fine for one looping sound.
    private static float ParseVolume(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("VOL_NORM", StringComparison.OrdinalIgnoreCase))
        {
            return 1f;
        }

        var parts = text.Split(',');
        var values = parts.Select(p => float.TryParse(p.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 1f).ToArray();
        return Math.Clamp(values.Average(), 0f, 1f);
    }
}
