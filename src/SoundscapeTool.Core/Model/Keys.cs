using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Core.Model;

/// <summary>Script keys understood by the engine's client soundscape system (<c>c_soundscape.cpp</c>).</summary>
public static class Keys
{
    public const string PlayLooping = "playlooping";
    public const string PlayRandom = "playrandom";
    public const string PlaySoundscape = "playsoundscape";
    public const string Dsp = "dsp";
    public const string DspPlayer = "dsp_player";
    public const string DspVolume = "dsp_volume";
    public const string DspSpatial = "dsp_spatial";
    public const string SoundMixer = "soundmixer";
    public const string Volume = "volume";
    public const string Pitch = "pitch";
    public const string Wave = "wave";
    public const string Position = "position";
    public const string Attenuation = "attenuation";
    public const string SoundLevel = "soundlevel";
    public const string SuppressOnRestore = "suppress_on_restore";
    public const string Time = "time";
    public const string RndWave = "rndwave";
    public const string Name = "name";
    public const string PositionOverride = "positionoverride";
    public const string AmbientPositionOverride = "ambientpositionoverride";

    // Garry's Mod only (see EngineProfile.GarrysMod).
    public const string FadeTime = "fadetime";
    public const string Origin = "origin";
    public const string Radius = "radius";
    public const string AmbientOriginOverride = "ambientoriginoverride";

    // Every key some supported engine reads in that place; EngineProfile says which engine reads which.
    public static readonly IReadOnlySet<string> SoundscapeLevel = Set(Dsp, DspPlayer, PlayLooping, PlayRandom, PlaySoundscape, SoundMixer, DspVolume, FadeTime);
    public static readonly IReadOnlySet<string> Looping = Set(Volume, Pitch, Wave, Position, Attenuation, SoundLevel, SuppressOnRestore, Origin, Radius);
    public static readonly IReadOnlySet<string> Random = Set(Volume, Pitch, Attenuation, SoundLevel, Time, RndWave, Position, SuppressOnRestore, Origin);
    public static readonly IReadOnlySet<string> Nested = Set(Volume, Position, PositionOverride, AmbientPositionOverride, Name, SoundLevel, AmbientOriginOverride);

    private static HashSet<string> Set(params string[] keys) => new(keys, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Get/set helpers for scalar keys. The engine processes keys in order, so for a scalar the last one wins.</summary>
internal static class Scalars
{
    public static KvNode? Last(KvNode block, string key) => block.FindAll(key).LastOrDefault(n => n.IsPair);

    public static string? Get(KvNode block, string key) => Last(block, key)?.Value;

    /// <summary>
    /// Sets the effective (last) occurrence, or inserts the key before the first block child so scalars stay together.
    /// A null value removes every occurrence.
    /// </summary>
    public static void Set(KvNode block, string key, string? value)
    {
        if (value is null)
        {
            foreach (var n in block.FindAll(key).Where(n => n.IsPair).ToList())
            {
                block.RemoveChild(n);
            }

            return;
        }

        var existing = Last(block, key);
        if (existing is not null)
        {
            existing.Value = value;
            return;
        }

        int index = block.Children.Count;
        for (int i = 0; i < block.Children.Count; i++)
        {
            if (block.Children[i].IsBlock)
            {
                index = i;
                break;
            }
        }

        block.InsertChild(index, KvNode.NewPair(key, value));
    }
}
