namespace SoundscapeTool.KeyValues;

/// <summary>Kinds of significant tokens in a KeyValues text.</summary>
public enum KvTokenKind
{
    String,
    OpenBrace,
    CloseBrace,
    Conditional,
    EndOfFile,
}

/// <summary>
/// A significant token plus the whitespace and comments that precede it ("leading trivia").
/// Writing <see cref="LeadingTrivia"/> followed by <see cref="RawText"/> for every token reproduces the source exactly.
/// </summary>
public sealed class KvToken
{
    public KvToken(KvTokenKind kind, string text, bool quoted, string leadingTrivia, KvPosition position, bool unterminated = false)
    {
        Kind = kind;
        Text = text;
        Quoted = quoted;
        LeadingTrivia = leadingTrivia;
        Position = position;
        Unterminated = unterminated;
    }

    public KvTokenKind Kind { get; }

    /// <summary>Logical text: the content of a string without its quotes, or the symbol itself.</summary>
    public string Text { get; set; }

    /// <summary>Whether the string was written between double quotes.</summary>
    public bool Quoted { get; set; }

    /// <summary>Whitespace and comments that appear before the token.</summary>
    public string LeadingTrivia { get; set; }

    /// <summary>Where the token started in the source (1-based). Default for tokens created by edits.</summary>
    public KvPosition Position { get; }

    /// <summary>A quoted string that reached the end of the file without its closing quote.</summary>
    public bool Unterminated { get; }

    /// <summary>The text exactly as it is written back out.</summary>
    public string RawText => Kind switch
    {
        KvTokenKind.String when Quoted => Unterminated ? "\"" + Text : "\"" + Text + "\"",
        KvTokenKind.String => Text,
        KvTokenKind.OpenBrace => "{",
        KvTokenKind.CloseBrace => "}",
        KvTokenKind.Conditional => "[" + Text + "]",
        _ => string.Empty,
    };

    public static KvToken NewString(string text, string leadingTrivia, bool quoted = true) =>
        new(KvTokenKind.String, text, quoted, leadingTrivia, default);

    public static KvToken NewSymbol(KvTokenKind kind, string leadingTrivia) =>
        new(kind, kind == KvTokenKind.OpenBrace ? "{" : "}", false, leadingTrivia, default);

    public override string ToString() => LeadingTrivia + RawText;
}

/// <summary>1-based line and column, plus the 0-based character offset.</summary>
public readonly record struct KvPosition(int Line, int Column, int Offset)
{
    public bool IsKnown => Line > 0;

    public override string ToString() => IsKnown ? $"{Line}:{Column}" : "?";
}
