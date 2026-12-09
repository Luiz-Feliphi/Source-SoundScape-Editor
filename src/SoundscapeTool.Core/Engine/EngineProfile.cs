using SoundscapeTool.Core.Model;

namespace SoundscapeTool.Core.Engine;

/// <summary>Where a key is written: in the soundscape itself or inside one kind of rule.</summary>
public enum KeyScope
{
    Soundscape,
    Looping,
    Random,
    Nested,
}

/// <summary>
/// What one engine branch's client soundscape code reads, and the behaviour that differs between branches.
/// The key lists are the strings each handler compares (<c>Q_strcasecmp</c>), taken from the game's own <c>client.dll</c>
/// where <see cref="Verified"/> is true; see docs/engine-behavior.md for the addresses.
/// </summary>
public sealed class EngineProfile
{
    private readonly Dictionary<KeyScope, HashSet<string>> _keys;

    private EngineProfile(string id, string name, string evidence, bool verified, string[] soundscape, string[] looping, string[] random, string[] nested)
    {
        Id = id;
        Name = name;
        Evidence = evidence;
        Verified = verified;
        _keys = new()
        {
            [KeyScope.Soundscape] = Set(soundscape),
            [KeyScope.Looping] = Set(looping),
            [KeyScope.Random] = Set(random),
            [KeyScope.Nested] = Set(nested),
        };
    }

    public string Id { get; }

    public string Name { get; }

    /// <summary>Where the key lists and behaviour come from.</summary>
    public string Evidence { get; }

    /// <summary>True when the lists were read from this game's binary, false when they come from source code of another build.</summary>
    public bool Verified { get; }

    /// <summary><c>fadetime</c> in the top-level soundscape sets how fast its loops fade in (Garry's Mod).</summary>
    public bool FadeTimeKey => Reads(KeyScope.Soundscape, Keys.FadeTime);

    /// <summary>Loops fade along a quarter sine/cosine instead of a straight line (Garry's Mod).</summary>
    public bool CurvedFade { get; private init; }

    /// <summary><c>soundmixer</c> sets <c>snd_soundmixer</c>.</summary>
    public bool SoundMixer => Reads(KeyScope.Soundscape, Keys.SoundMixer);

    /// <summary><c>origin "x, y, z"</c> places a loop or random sound at a fixed point of the map (Garry's Mod).</summary>
    public bool OriginKey => Reads(KeyScope.Looping, Keys.Origin);

    /// <summary><c>position "random"</c> is honoured on loops too, not only on random sounds (Garry's Mod).</summary>
    public bool LoopRandomPosition { get; private init; }

    /// <summary><c>ambientoriginoverride</c> on <c>playsoundscape</c> (Garry's Mod).</summary>
    public bool AmbientOriginOverride => Reads(KeyScope.Nested, Keys.AmbientOriginOverride);

    public bool Reads(KeyScope scope, string key) => _keys[scope].Contains(key);

    public IReadOnlySet<string> KeysOf(KeyScope scope) => _keys[scope];

    public override string ToString() => Name;

    /// <summary>Team Fortress 2's client (Source SDK 2013 multiplayer); HL2, HL2:DM, CS:S and DoD:S share this code.</summary>
    public static readonly EngineProfile Source2013 = new(
        "source2013",
        "Source SDK 2013 (TF2, HL2, CS:S, DoD:S)",
        "Key comparisons in Team Fortress 2's bin/x64/client.dll (\"Soundmixer\" is compared at 0x180224809, in the same handler). Fades are linear (soundscape_fadetime).",
        verified: true,
        new[] { Keys.Dsp, Keys.DspPlayer, Keys.SoundMixer, Keys.DspVolume, Keys.PlayLooping, Keys.PlayRandom, Keys.PlaySoundscape },
        new[] { Keys.Volume, Keys.Pitch, Keys.Wave, Keys.Position, Keys.Attenuation, Keys.SoundLevel, Keys.SuppressOnRestore },
        new[] { Keys.Volume, Keys.Pitch, Keys.Attenuation, Keys.SoundLevel, Keys.Time, Keys.RndWave, Keys.Position, Keys.SuppressOnRestore },
        new[] { Keys.Volume, Keys.Position, Keys.PositionOverride, Keys.AmbientPositionOverride, Keys.Name, Keys.SoundLevel });

    /// <summary>Garry's Mod's client: the 2013 code plus fadetime, origin, radius and ambientoriginoverride, and curved fades.</summary>
    public static readonly EngineProfile GarrysMod = new(
        "garrysmod",
        "Garry's Mod",
        "Key comparisons and fade code in Garry's Mod's bin/win64/client.dll.",
        verified: true,
        new[] { Keys.Dsp, Keys.DspPlayer, Keys.FadeTime, Keys.SoundMixer, Keys.DspVolume, Keys.PlayLooping, Keys.PlayRandom, Keys.PlaySoundscape },
        new[] { Keys.Volume, Keys.Pitch, Keys.Wave, Keys.Origin, Keys.Position, Keys.Attenuation, Keys.SoundLevel, Keys.SuppressOnRestore, Keys.Radius },
        new[] { Keys.Volume, Keys.Pitch, Keys.Attenuation, Keys.SoundLevel, Keys.Time, Keys.RndWave, Keys.Position, Keys.Origin, Keys.SuppressOnRestore },
        new[] { Keys.Volume, Keys.Position, Keys.PositionOverride, Keys.AmbientPositionOverride, Keys.AmbientOriginOverride, Keys.Name, Keys.SoundLevel })
    {
        CurvedFade = true,
        LoopRandomPosition = true,
    };

    /// <summary>The leaked engine source (nillerusr/source-engine, game/client/c_soundscape.cpp), with the Valve wiki's fadetime.</summary>
    public static readonly EngineProfile EngineSource = new(
        "engine-source",
        "Engine source (c_soundscape.cpp, later branches)",
        "game/client/c_soundscape.cpp of nillerusr/source-engine, plus fadetime from the Valve wiki (tested there in Portal 2). Not checked against a shipped game: later branches (Portal 2, L4D2, CS:GO) are not installed here.",
        verified: false,
        new[] { Keys.Dsp, Keys.DspPlayer, Keys.FadeTime, Keys.SoundMixer, Keys.DspVolume, Keys.PlayLooping, Keys.PlayRandom, Keys.PlaySoundscape },
        new[] { Keys.Volume, Keys.Pitch, Keys.Wave, Keys.Position, Keys.Attenuation, Keys.SoundLevel, Keys.SuppressOnRestore },
        new[] { Keys.Volume, Keys.Pitch, Keys.Attenuation, Keys.SoundLevel, Keys.Time, Keys.RndWave, Keys.Position, Keys.SuppressOnRestore },
        new[] { Keys.Volume, Keys.Position, Keys.PositionOverride, Keys.AmbientPositionOverride, Keys.Name, Keys.SoundLevel });

    public static IReadOnlyList<EngineProfile> All { get; } = new[] { Source2013, GarrysMod, EngineSource };

    /// <summary>The profile for a game's content folder name (garrysmod, tf, hl2…); unknown folders get Source 2013.</summary>
    public static EngineProfile ForGameFolder(string? folder) => folder?.ToLowerInvariant() switch
    {
        "garrysmod" => GarrysMod,
        "portal2" or "left4dead" or "left4dead2" or "csgo" or "swarm" => EngineSource,
        _ => Source2013,
    };

    public static EngineProfile? Find(string? id) => All.FirstOrDefault(p => p.Id == id);

    private static HashSet<string> Set(string[] keys) => new(keys, StringComparer.OrdinalIgnoreCase);
}
