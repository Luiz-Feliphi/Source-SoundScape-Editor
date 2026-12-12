using System.Globalization;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.SourceFs.Maps;

/// <summary>
/// The <c>audioreflectivity</c> of each surface property in <c>scripts/surfaceproperties*.txt</c> (vphysics' surface data), with
/// <c>"base"</c> inheritance and <c>"default"</c> filling in what an entry does not set. Later files override earlier ones key by key.
/// </summary>
public sealed class SurfaceProperties
{
    /// <summary><c>DAS_REFLECTIVITY_NORM</c>: used when no surface data is found.</summary>
    public const double NormalReflectivity = 0.5;

    private readonly Dictionary<string, (string? Base, double? Reflectivity)> _entries = new(StringComparer.OrdinalIgnoreCase);

    public static SurfaceProperties Parse(IEnumerable<string> texts)
    {
        var props = new SurfaceProperties();
        foreach (string text in texts)
        {
            foreach (var entry in KvDocument.Parse(text).Entries.Where(e => e.IsBlock))
            {
                props._entries.TryGetValue(entry.Key, out var old);
                string? baseName = entry.Find("base")?.Value ?? old.Base;
                double? reflectivity = old.Reflectivity;
                if (entry.Find("audioreflectivity")?.Value is { } r && double.TryParse(r, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                {
                    reflectivity = v;
                }

                props._entries[entry.Key] = (baseName, reflectivity);
            }
        }

        return props;
    }

    /// <summary>
    /// Loads the files listed by <c>scripts/surfaceproperties_manifest.txt</c> through <paramref name="readText"/> (game path → text).
    /// </summary>
    public static SurfaceProperties Load(Func<string, string?> readText)
    {
        var texts = new List<string>();
        if (readText("scripts/surfaceproperties_manifest.txt") is { } manifest)
        {
            foreach (var root in KvDocument.Parse(manifest).Entries.Where(e => e.IsBlock))
            {
                foreach (var file in root.FindAll("file"))
                {
                    if (file.Value is { } path && readText(path) is { } text)
                    {
                        texts.Add(text);
                    }
                }
            }
        }
        else if (readText("scripts/surfaceproperties.txt") is { } single)
        {
            texts.Add(single);
        }

        return Parse(texts);
    }

    public bool Contains(string name) => _entries.ContainsKey(name);

    /// <summary>Audio reflectivity of a surface property (unknown names and a missing value fall back to <c>"default"</c>).</summary>
    public double AudioReflectivity(string? name)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? current = string.IsNullOrEmpty(name) || !_entries.ContainsKey(name) ? "default" : name;
        while (current is not null && seen.Add(current) && _entries.TryGetValue(current, out var e))
        {
            if (e.Reflectivity is { } r)
            {
                return r;
            }

            current = e.Base ?? (string.Equals(current, "default", StringComparison.OrdinalIgnoreCase) ? null : "default");
        }

        return NormalReflectivity;
    }
}

/// <summary>
/// Material → audio reflectivity, the way the collision map gets a brush side's surface property: the material's
/// <c>$surfaceprop</c> (following a <c>patch</c> material's <c>include</c>), or <c>"default"</c> without one.
/// </summary>
public sealed class SurfaceAcoustics
{
    private readonly Func<string, string?> _readText;
    private readonly SurfaceProperties _props;
    private readonly Dictionary<string, double> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="readText">Game path (e.g. <c>materials/concrete/x.vmt</c>) → text, or null when missing.</param>
    public SurfaceAcoustics(Func<string, string?> readText, SurfaceProperties props)
    {
        _readText = readText;
        _props = props;
    }

    public SurfaceProperties Properties => _props;

    public double Reflectivity(string? material)
    {
        if (string.IsNullOrEmpty(material))
        {
            return _props.AudioReflectivity(null);
        }

        lock (_cache)
        {
            if (!_cache.TryGetValue(material, out double r))
            {
                r = _props.AudioReflectivity(SurfaceProp("materials/" + material.Replace('\\', '/') + ".vmt", 0));
                _cache[material] = r;
            }

            return r;
        }
    }

    private string? SurfaceProp(string vmtPath, int depth)
    {
        if (depth > 4 || _readText(vmtPath) is not { } text)
        {
            return null;
        }

        var shader = KvDocument.Parse(text).Entries.FirstOrDefault(e => e.IsBlock);
        if (shader is null)
        {
            return null;
        }

        if (shader.Find("$surfaceprop")?.Value is { } own)
        {
            return own;
        }

        if (shader.KeyIs("patch"))
        {
            foreach (string block in new[] { "replace", "insert" })
            {
                if (shader.Find(block)?.Find("$surfaceprop")?.Value is { } patched)
                {
                    return patched;
                }
            }

            if (shader.Find("include")?.Value is { } include)
            {
                return SurfaceProp(include.Replace('\\', '/'), depth + 1);
            }
        }

        return null;
    }
}
