using Avalonia.Media;
using SoundscapeTool.Core.Engine;
using SoundscapeTool.Core.Model;
using SoundscapeTool.Core.References;

namespace SoundscapeTool.App.ViewModels;

/// <summary>Plain-language readings of values as the engine interprets them (see docs/engine-behavior.md).</summary>
public static class Describe
{
    public static readonly IReadOnlyList<string> Positions = Enumerable.Range(0, 8).Select(i => i.ToString()).ToList();

    public static readonly IReadOnlyList<string> PositionsWithRandom = Positions.Prepend("random").ToList();

    /// <summary>The standard room types of <c>scripts/dsp_presets.txt</c> (same list as env_sound's room types).</summary>
    public static readonly IReadOnlyList<string> DspNames = new[]
    {
        "Normal (off)", "Generic", "Metal Small", "Metal Medium", "Metal Large", "Tunnel Small", "Tunnel Medium",
        "Tunnel Large", "Chamber Small", "Chamber Medium", "Chamber Large", "Bright Small", "Bright Medium",
        "Bright Large", "Water 1", "Water 2", "Water 3", "Concrete Small", "Concrete Medium", "Concrete Large",
        "Big 1", "Big 2", "Big 3", "Cavern Small", "Cavern Medium", "Cavern Large", "Weirdo 1", "Weirdo 2", "Weirdo 3",
    };

    public static readonly IReadOnlyList<string> DspPresets = Enumerable.Range(0, DspNames.Count).Select(i => i.ToString()).ToList();

    public static string Range(Interval i, string unit = "") =>
        i.IsFixed ? EngineNumbers.Format(i.Start) + unit : $"{EngineNumbers.Format(i.Min)}–{EngineNumbers.Format(i.Max)}{unit}";

    private static string Reads(string? text, Interval i)
    {
        string canonical = i.ToScriptText();
        return text is not null && !string.Equals(text.Replace(" ", string.Empty), canonical, StringComparison.Ordinal) && i != default
            ? $" (the engine reads \"{canonical}\")"
            : string.Empty;
    }

    public static string Volume(string? v, string context)
    {
        if (v is null)
        {
            return context switch
            {
                "loop" => "Not set: volume 0, so the engine does not start this loop.",
                "random" => "Not set: volume 0, so every shot is silent.",
                _ => "Not set: 1.",
            };
        }

        var i = Interval.Read(v);
        string text = i.IsFixed ? $"Volume {Range(i)}" : $"Random volume {Range(i)} ({(context == "random" ? "every shot" : "drawn once")})";
        if (i.Max > 1 && context != "nested")
        {
            text += ". Above 1 is clipped for ambient sounds and refused for positioned ones.";
        }

        return text + Reads(v, i);
    }

    public static string Pitch(string? v, int defaultPitch)
    {
        if (v is null)
        {
            return defaultPitch == 0
                ? "Not set: pitch 0, which the engine refuses to play."
                : "Not set: 100 (plays as recorded).";
        }

        var i = Interval.Read(v);
        string text = i.IsFixed ? $"{(int)i.Start}% speed" : $"{(int)i.Min}–{(int)i.Max}% (whole numbers)";
        if ((int)i.Min <= 0)
        {
            text += ". Pitch 0 is never played.";
        }
        else if (i.Max > 255)
        {
            text += ". Above 255 is outside what the engine accepts.";
        }

        return text + Reads(v, i);
    }

    public static string Time(string? v)
    {
        if (v is null)
        {
            return "Not set: 0 seconds, so a shot fires on every frame.";
        }

        var i = Interval.Read(v);
        if (i.Max <= 0)
        {
            return "0 seconds: a shot fires on every frame." + Reads(v, i);
        }

        return $"Every {Range(i, " s")}; the first shot after {Range(new Interval(i.Start / 2, i.Range / 2), " s")}." + Reads(v, i);
    }

    public static string Position(string? v, bool allowRandom)
    {
        if (v is null)
        {
            return "Not set: plays everywhere (ambient, no direction), unless a nesting playsoundscape overrides it.";
        }

        if (v.Equals("random", StringComparison.OrdinalIgnoreCase))
        {
            return allowRandom
                ? "A new random point on a 36-unit circle around the listener for every shot."
                : "Loops do not support \"random\": the engine reads position 0.";
        }

        int p = EngineNumbers.KeyValuesInt(v);
        return p switch
        {
            < 0 => "Negative: treated as no position (ambient).",
            > 7 => $"Position {p}: env_soundscape only has position0–7, so this sound is suppressed unless an offset brings it into range.",
            _ => $"Comes from the entity named in position{p} of the env_soundscape; silent if that position is not set.",
        };
    }

    public static string SoundLevel(string? v, SoundRule rule)
    {
        string prefix;
        if (v is null)
        {
            prefix = rule is LoopingRule ? "Not set: 75 dB (SNDLVL_NORM)." : "Not set: 0, no distance attenuation (heard at the same level everywhere).";
        }
        else if (SoundLevels.IsNamed(v))
        {
            int level = SoundLevels.FromName(v, out bool known);
            prefix = known ? $"{level} dB." : $"Unknown name: the engine uses {level} dB.";
        }
        else
        {
            var i = Interval.Read(v);
            prefix = $"{Range(i, " dB")}{(i.IsFixed ? string.Empty : " (drawn per sound)")}.";
            if (i.Max > 511 || i.Min < 0)
            {
                prefix += " Outside 0–511: positioned sounds are refused.";
            }
            else if (i.Max >= 256)
            {
                prefix += " 256 or more selects GoldSrc-compatible linear falloff (level − 256).";
            }
        }

        if (rule.Position is null)
        {
            prefix += " This rule has no position, so the sound level has no effect.";
        }

        return prefix;
    }

    public static string Attenuation(string? v)
    {
        if (v is null)
        {
            return "Not set.";
        }

        var i = Interval.Read(v);
        int a = SoundLevels.FromAttenuation(i.Min);
        int b = SoundLevels.FromAttenuation(i.Max);
        string level = a == b ? $"{a} dB" : $"{Math.Min(a, b)}–{Math.Max(a, b)} dB";
        string text = $"Equivalent to soundlevel {level}.";
        if (Math.Max(a, b) >= 256)
        {
            text += " That is 256 or more: GoldSrc-compatible linear falloff.";
        }

        return text + Reads(v, i);
    }

    public static string Override(string? v, bool all)
    {
        if (v is null)
        {
            return "Not set.";
        }

        int p = EngineNumbers.KeyValuesInt(v);
        return all
            ? $"Every sound of the nested soundscape comes from position {p} (unless an outer playsoundscape already set an override)."
            : $"Sounds without a position come from position {p} instead of everywhere.";
    }

    public static string Name(MainViewModel main, Soundscape soundscape, string? v)
    {
        if (string.IsNullOrWhiteSpace(v))
        {
            return "A soundscape needs a name.";
        }

        var first = main.Library.Find(v);
        if (first is not null && !ReferenceEquals(first.Node, soundscape.Node))
        {
            return $"Another soundscape with this name is loaded first ({first.Script.Path ?? "unsaved file"}); the engine uses that one.";
        }

        int nesters = main.Library.FindNesters(v).Count();
        return nesters == 0 ? "Not nested by any loaded soundscape." : $"Nested by {nesters} rule(s) in the loaded files.";
    }

    public static string NestedName(MainViewModel main, string? v)
    {
        if (string.IsNullOrWhiteSpace(v))
        {
            return "Not set: nothing is played.";
        }

        var found = main.Library.Find(v);
        return found is null
            ? "No loaded soundscape has this name, so nothing plays (open the file that defines it)."
            : $"Defined in {(found.Script.Path is { } p ? System.IO.Path.GetFileName(p) : "an unsaved file")} with {found.Rules.Count} rule(s).";
    }

    /// <summary>The console variables the soundscape wrote, as the game would hold them.</summary>
    public static string GameState(SoundscapeTool.Preview.DspState s, bool hasPresets, IReadOnlyList<string> notPorted)
    {
        string room = s.Room == 0 ? "off" : s.Room > 0 && s.Room < DspNames.Count ? $"{s.Room} {DspNames[s.Room]}" : s.Room.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string player = s.Player == 0 ? "off" : s.Player > 0 && s.Player < DspNames.Count ? $"{s.Player} {DspNames[s.Player]}" : s.Player.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string render = !hasPresets ? "no dsp_presets.txt in this game: effects not rendered"
            : s.Room == 1 ? "dsp 1 is the automatic room: it needs the map's geometry, so no room effect here"
            : notPorted.Count > 0 ? "rendered; not ported: " + string.Join(", ", notPorted)
            : "rendered";
        return $"dsp_room {room} · dsp_player {player} · dsp_volume {EngineNumbers.Format(s.Volume)} · snd_soundmixer {s.SoundMixer} — {render}";
    }

    /// <summary>Game units are inches: 12 per foot, about 39.37 per metre.</summary>
    public static string DistanceUnits(double units, bool console)
    {
        string text = $"{EngineNumbers.Format(Math.Round(units, 1))} u = {units / 12:0.#} ft = {units / 39.3701:0.#} m";
        return console ? text + $" · radius {units / Math.Sqrt(2):0.#}" : text;
    }

    /// <summary>What distance does to one playing sound: where it is, how much level it loses, how much goes to the room effect.</summary>
    public static string Distance(SoundscapeTool.Preview.ActiveSound s)
    {
        if (s.Ambient)
        {
            return " · ambient (no distance)" + Wet(s);
        }

        double db = s.DistanceGain > 0 ? 20 * Math.Log10(s.DistanceGain) : double.NegativeInfinity;
        string loss = double.IsNegativeInfinity(db) ? "silent at this distance" : $"{db:0.#} dB";
        return $" · {EngineNumbers.Format(Math.Round(s.Distance))} u ({s.Distance / 12:0.#} ft) · distance {loss}" + Wet(s);
    }

    private static string Wet(SoundscapeTool.Preview.ActiveSound s) => (s.Wet > 0 ? $" · room {s.Wet:P0}" : string.Empty) + Mix(s);

    /// <summary>The soundmixers.txt group whose volume the current mixer applies to this sound.</summary>
    private static string Mix(SoundscapeTool.Preview.ActiveSound s) =>
        s.MixGroup is { } g ? $" · mix group {g} ×{s.MixVolume:0.##}" : s.MixVolume != 1 ? $" · mixer ×{s.MixVolume:0.##}" : string.Empty;

    public static string Dsp(string? v)
    {
        if (v is null)
        {
            return "Not set: the room effect is not changed.";
        }

        int preset = EngineNumbers.KeyValuesInt(v);
        string name = preset >= 0 && preset < DspNames.Count ? $" · {DspNames[preset]}" : " (not one of the standard presets; a game may define more)";
        return $"Room preset {preset}{name}. Written to dsp_room; the preview renders it with the game's dsp_presets.txt. Ignored when set from a nested soundscape. 1 is the automatic room (needs map geometry).";
    }

    public static string Wave(string? v)
    {
        if (string.IsNullOrEmpty(v))
        {
            return "Not set: nothing plays.";
        }

        string chars = new(v.TakeWhile(c => SoundChars.All.Contains(c)).ToArray());
        string path = SoundChars.ToSoundPath(v);
        string text = path;
        if (chars.Length > 0)
        {
            var notes = new List<string>();
            if (chars.Contains('*'))
            {
                notes.Add("* streamed");
            }

            if (chars.Contains('#'))
            {
                notes.Add("# dry (no DSP)");
            }

            if (chars.Contains('@'))
            {
                notes.Add("@ omni-directional");
            }

            if (chars.Contains(')'))
            {
                notes.Add(") spatial stereo");
            }

            if (chars.Contains('^'))
            {
                notes.Add("^ distance variant");
            }

            if (chars.Contains('<') || chars.Contains('>'))
            {
                notes.Add("< > directional/doppler");
            }

            text += notes.Count > 0 ? "  ·  " + string.Join(", ", notes) : string.Empty;
        }

        return text;
    }

    public static (string Text, IBrush? Brush) Reference(WaveReference r) => r.Status switch
    {
        ReferenceStatus.Found => ($"Found · {r.Effective?.Location}", Palette.Ok),
        ReferenceStatus.Duplicate => ($"Found ({r.Matches.Count} copies; the first in search order plays) · {r.Effective?.Location}", Palette.Ok),
        ReferenceStatus.FoundInOtherInstallation => ($"Not in the active game; found in {string.Join(", ", r.OtherInstallationMatches.Select(m => m.InstallationName).Distinct())}", Palette.Warning),
        ReferenceStatus.Missing => ("Not found in the active game", Palette.Error),
        ReferenceStatus.UnsupportedFormat => ("Format not played by this game", Palette.Warning),
        ReferenceStatus.InvalidPath => ("Invalid path", Palette.Error),
        _ => (r.Status.ToString(), Palette.Muted),
    };
}
