using System.Text;

namespace SoundscapeTool.KeyValues;

/// <summary>
/// Splits KeyValues text into tokens, attaching whitespace and comments to the following token.
/// Follows the Source engine reader: <c>//</c> starts a line comment, strings may be quoted or bare, and
/// <c>[...]</c> is a platform conditional. Escape sequences are not interpreted, matching how soundscape
/// scripts are loaded by the engine.
/// </summary>
internal sealed class KvLexer
{
    private readonly string _text;
    private int _pos;
    private int _line = 1;
    private int _lineStart;

    public KvLexer(string text) => _text = text;

    public List<KvDiagnostic> Diagnostics { get; } = new();

    public List<KvToken> Tokenize()
    {
        var tokens = new List<KvToken>();
        while (true)
        {
            var token = Next();
            tokens.Add(token);
            if (token.Kind == KvTokenKind.EndOfFile)
            {
                return tokens;
            }
        }
    }

    private KvToken Next()
    {
        int triviaStart = _pos;
        SkipTrivia();
        string trivia = _text[triviaStart.._pos];
        var position = new KvPosition(_line, _pos - _lineStart + 1, _pos);

        if (_pos >= _text.Length)
        {
            return new KvToken(KvTokenKind.EndOfFile, string.Empty, false, trivia, position);
        }

        char c = _text[_pos];
        switch (c)
        {
            case '{':
                _pos++;
                return new KvToken(KvTokenKind.OpenBrace, "{", false, trivia, position);
            case '}':
                _pos++;
                return new KvToken(KvTokenKind.CloseBrace, "}", false, trivia, position);
            case '"':
                return ReadQuoted(trivia, position);
            case '[':
                return ReadConditional(trivia, position);
            default:
                return ReadBare(trivia, position);
        }
    }

    private void SkipTrivia()
    {
        while (_pos < _text.Length)
        {
            char c = _text[_pos];
            if (c == '\n')
            {
                _pos++;
                _line++;
                _lineStart = _pos;
            }
            else if (char.IsWhiteSpace(c))
            {
                _pos++;
            }
            else if (c == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '/')
            {
                while (_pos < _text.Length && _text[_pos] != '\n')
                {
                    _pos++;
                }
            }
            else
            {
                return;
            }
        }
    }

    private KvToken ReadQuoted(string trivia, KvPosition position)
    {
        _pos++; // opening quote
        var sb = new StringBuilder();
        while (_pos < _text.Length && _text[_pos] != '"')
        {
            char c = _text[_pos];
            if (c == '\n')
            {
                _line++;
                _lineStart = _pos + 1;
            }

            sb.Append(c);
            _pos++;
        }

        if (_pos >= _text.Length)
        {
            Diagnostics.Add(new KvDiagnostic(KvSeverity.Error, KvCodes.UnterminatedString,
                "A quoted string has no closing quote before the end of the file.", position));
            return new KvToken(KvTokenKind.String, sb.ToString(), true, trivia, position, unterminated: true);
        }

        _pos++; // closing quote
        return new KvToken(KvTokenKind.String, sb.ToString(), true, trivia, position);
    }

    private KvToken ReadConditional(string trivia, KvPosition position)
    {
        int start = _pos + 1;
        int end = _text.IndexOf(']', start);
        int newline = _text.IndexOf('\n', start);
        if (end < 0 || (newline >= 0 && newline < end))
        {
            Diagnostics.Add(new KvDiagnostic(KvSeverity.Error, KvCodes.UnterminatedConditional,
                "A conditional such as [$WIN32] has no closing bracket on its line.", position));
            return ReadBare(trivia, position);
        }

        _pos = end + 1;
        return new KvToken(KvTokenKind.Conditional, _text[start..end], false, trivia, position);
    }

    private KvToken ReadBare(string trivia, KvPosition position)
    {
        int start = _pos;
        while (_pos < _text.Length)
        {
            char c = _text[_pos];
            if (char.IsWhiteSpace(c) || c is '"' or '{' or '}')
            {
                break;
            }

            _pos++;
        }

        if (_pos == start)
        {
            _pos++; // never stall on an unexpected character
        }

        return new KvToken(KvTokenKind.String, _text[start.._pos], false, trivia, position);
    }
}
