using SoundscapeTool.Core.Model;
using SoundscapeTool.KeyValues;

namespace SoundscapeTool.Core.Validation;

public enum Severity
{
    Info,
    Warning,
    Error,
}

/// <summary>A validation finding that the editor can navigate to (script, soundscape, node and position).</summary>
public sealed record SoundscapeDiagnostic(
    Severity Severity,
    string Code,
    string Message,
    SoundscapeScript Script,
    Soundscape? Soundscape,
    KvNode? Node)
{
    public KvPosition Position => Node?.KeyToken.Position ?? default;

    public override string ToString() =>
        $"{System.IO.Path.GetFileName(Script.Path) ?? "(unsaved)"}:{Position} {Severity} {Code}: {Message}";
}

/// <summary>Stable codes so tests, filters and documentation can refer to each check.</summary>
public static class Codes
{
    public const string Syntax = "SS000";
    public const string DuplicateName = "SS001";
    public const string NestedWithoutName = "SS002";
    public const string NestedUnknown = "SS003";
    public const string NestedCycle = "SS004";
    public const string NestedTooDeep = "SS005";
    public const string LoopWithoutWave = "SS006";
    public const string LoopMultipleWaves = "SS007";
    public const string LoopSilent = "SS008";
    public const string RandomWithoutWaves = "SS009";
    public const string RandomMisplacedWave = "SS010";
    public const string UnknownKey = "SS011";
    public const string IntervalSuspicious = "SS012";
    public const string SoundLevelUnknown = "SS013";
    public const string PositionInvalid = "SS014";
    public const string NestedSoundLevel = "SS015";
    public const string DspSpatial = "SS016";
    public const string EmptyWave = "SS017";
    public const string WavePath = "SS018";
    public const string PitchRange = "SS019";
    public const string RndWaveBlock = "SS020";
    public const string RandomTime = "SS021";
    public const string EmptySoundscape = "SS022";
    public const string RuleNotBlock = "SS023";
    public const string RandomSilent = "SS024";
    public const string EmitBounds = "SS025";
    public const string CompatibilitySoundLevel = "SS026";
    public const string AmbientIgnoresSoundLevel = "SS027";
    public const string NotReadByEngine = "SS028";
    public const string OriginFormat = "SS029";
    public const string FadeTime = "SS030";
}
