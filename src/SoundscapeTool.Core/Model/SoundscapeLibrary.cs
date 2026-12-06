namespace SoundscapeTool.Core.Model;

/// <summary>
/// All soundscape scripts of a game or mod, in the order the manifest loads them. Name lookup matches the engine's
/// <c>FindSoundscapeByName</c>: case-insensitive, first definition wins.
/// </summary>
public sealed class SoundscapeLibrary
{
    private readonly List<SoundscapeScript> _scripts = new();

    public SoundscapeLibrary()
    {
    }

    public SoundscapeLibrary(IEnumerable<SoundscapeScript> scripts) => _scripts.AddRange(scripts);

    public IReadOnlyList<SoundscapeScript> Scripts => _scripts;

    public void Add(SoundscapeScript script)
    {
        if (!_scripts.Contains(script))
        {
            _scripts.Add(script);
        }
    }

    public bool Remove(SoundscapeScript script) => _scripts.Remove(script);

    public IEnumerable<Soundscape> AllSoundscapes => _scripts.SelectMany(s => s.Soundscapes);

    public Soundscape? Find(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        foreach (var script in _scripts)
        {
            if (script.Find(name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Rules (in any loaded script) that nest the given soundscape by name.</summary>
    public IEnumerable<(Soundscape Owner, NestedRule Rule)> FindNesters(string name) =>
        AllSoundscapes.SelectMany(s => s.Rules.OfType<NestedRule>()
            .Where(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
            .Select(r => (s, r)));
}
