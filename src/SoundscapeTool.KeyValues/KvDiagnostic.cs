namespace SoundscapeTool.KeyValues;

public enum KvSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>A problem found while reading KeyValues text, with the position it refers to.</summary>
public sealed record KvDiagnostic(KvSeverity Severity, string Code, string Message, KvPosition Position)
{
    public override string ToString() => $"{Position} {Severity} {Code}: {Message}";
}

/// <summary>Stable diagnostic codes for syntax problems.</summary>
public static class KvCodes
{
    public const string UnterminatedString = "KV001";
    public const string UnexpectedCloseBrace = "KV002";
    public const string MissingCloseBrace = "KV003";
    public const string MissingValue = "KV004";
    public const string UnexpectedOpenBrace = "KV005";
    public const string UnterminatedConditional = "KV006";
}
