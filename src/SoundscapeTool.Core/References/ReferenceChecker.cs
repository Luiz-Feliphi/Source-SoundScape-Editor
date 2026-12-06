using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;
using SoundscapeTool.SourceFs.Indexing;

namespace SoundscapeTool.Core.References;

public enum ReferenceStatus
{
    /// <summary>The active installation has exactly one copy.</summary>
    Found,

    /// <summary>The active installation has it in more than one container; the first one plays, the rest are shadowed.</summary>
    Duplicate,

    /// <summary>Not in the active installation, but another registered installation has it.</summary>
    FoundInOtherInstallation,

    Missing,

    /// <summary>The extension is not one the active game can play.</summary>
    UnsupportedFormat,

    /// <summary>Empty, absolute, or escaping the <c>sound/</c> folder.</summary>
    InvalidPath,
}

/// <summary>The result of resolving one <c>wave</c> value.</summary>
public sealed record WaveReference(
    string Value,
    string GamePath,
    ReferenceStatus Status,
    IReadOnlyList<AssetEntry> Matches,
    IReadOnlyList<AssetEntry> OtherInstallationMatches,
    KvNode? Node = null)
{
    /// <summary>The copy the engine would play (first in search order), if any.</summary>
    public AssetEntry? Effective => Matches.Count > 0 ? Matches[0] : null;

    public bool IsPlayable => Status is ReferenceStatus.Found or ReferenceStatus.Duplicate;
}

/// <summary>Resolves soundscape waves against an asset index the way the engine opens them.</summary>
public sealed class ReferenceChecker
{
    private readonly AssetIndex? _active;
    private readonly IReadOnlyList<AssetIndex> _others;

    public ReferenceChecker(AssetIndex? active, IEnumerable<AssetIndex>? others = null)
    {
        _active = active;
        _others = (others ?? Array.Empty<AssetIndex>()).Where(o => !ReferenceEquals(o, active)).ToList();
    }

    public WaveReference Check(string value, KvNode? node = null)
    {
        string stripped = SoundChars.Skip(value ?? string.Empty).Trim();
        string gamePath = SoundChars.ToSoundPath(stripped);

        if (!IsValidRelative(stripped))
        {
            return new WaveReference(value ?? string.Empty, gamePath, ReferenceStatus.InvalidPath, Array.Empty<AssetEntry>(), Array.Empty<AssetEntry>(), node);
        }

        string ext = Path.GetExtension(stripped).ToLowerInvariant();
        bool supported = ext is ".wav" or ".mp3" || (ext == ".ogg" && (_active?.Installation.SupportsOgg ?? false));

        var matches = _active?.Lookup(gamePath) ?? Array.Empty<AssetEntry>();
        var others = matches.Count == 0
            ? _others.SelectMany(o => o.Lookup(gamePath)).ToList()
            : (IReadOnlyList<AssetEntry>)Array.Empty<AssetEntry>();

        ReferenceStatus status = !supported ? ReferenceStatus.UnsupportedFormat
            : matches.Count > 1 ? ReferenceStatus.Duplicate
            : matches.Count == 1 ? ReferenceStatus.Found
            : others.Count > 0 ? ReferenceStatus.FoundInOtherInstallation
            : ReferenceStatus.Missing;

        return new WaveReference(value ?? string.Empty, gamePath, status, matches, others, node);
    }

    /// <summary>Every wave a soundscape uses: the last <c>wave</c> of each loop and every <c>rndwave</c> entry.</summary>
    public IReadOnlyList<WaveReference> CheckSoundscape(Soundscape soundscape)
    {
        var results = new List<WaveReference>();
        foreach (var rule in soundscape.Rules)
        {
            switch (rule)
            {
                case LoopingRule loop when loop.WaveEntries.LastOrDefault() is { } wave:
                    results.Add(Check(wave.Value ?? string.Empty, wave));
                    break;
                case RandomRule random:
                    foreach (var entry in random.WaveEntries.Where(e => e.IsPair))
                    {
                        results.Add(Check(entry.Value ?? string.Empty, entry));
                    }

                    break;
            }
        }

        return results;
    }

    public IReadOnlyList<WaveReference> CheckScript(SoundscapeScript script) =>
        script.Soundscapes.SelectMany(CheckSoundscape).ToList();

    private static bool IsValidRelative(string path)
    {
        if (path.Length == 0 || Path.IsPathRooted(path) || path.Contains(':'))
        {
            return false;
        }

        string normalized = path.Replace('\\', '/');
        if (normalized.Split('/').Any(part => part == ".."))
        {
            return false;
        }

        return normalized.IndexOfAny(Path.GetInvalidPathChars()) < 0 && !normalized.EndsWith('/');
    }
}
