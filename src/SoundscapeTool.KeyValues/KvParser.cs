namespace SoundscapeTool.KeyValues;

/// <summary>
/// Builds a <see cref="KvNode"/> tree from tokens. Every token ends up in the tree, so malformed input still
/// round-trips; problems are reported as diagnostics instead of exceptions.
/// </summary>
internal sealed class KvParser
{
    private readonly List<KvToken> _tokens;
    private int _index;

    public KvParser(List<KvToken> tokens) => _tokens = tokens;

    public List<KvDiagnostic> Diagnostics { get; } = new();

    private KvToken Peek => _tokens[_index];

    private KvToken Take() => _tokens[_index++];

    public KvNode ParseDocument()
    {
        var root = KvNode.CreateRoot();
        ParseEntries(root, isRoot: true);
        root.CloseBrace = Take(); // end-of-file token: carries the trailing trivia
        return root;
    }

    private void ParseEntries(KvNode parent, bool isRoot)
    {
        while (true)
        {
            var token = Peek;
            switch (token.Kind)
            {
                case KvTokenKind.EndOfFile:
                    if (!isRoot)
                    {
                        Diagnostics.Add(new KvDiagnostic(KvSeverity.Error, KvCodes.MissingCloseBrace,
                            $"The block \"{parent.Key}\" is never closed with '}}'.", parent.OpenBrace!.Position));
                    }

                    return;

                case KvTokenKind.CloseBrace:
                    if (isRoot)
                    {
                        Diagnostics.Add(new KvDiagnostic(KvSeverity.Error, KvCodes.UnexpectedCloseBrace,
                            "This '}' does not close any block.", token.Position));
                        parent.AddParsedChild(KvNode.CreateStray(Take()));
                        continue;
                    }

                    parent.CloseBrace = Take();
                    if (Peek.Kind == KvTokenKind.Conditional)
                    {
                        parent.TrailingConditional = Take();
                    }

                    return;

                case KvTokenKind.OpenBrace:
                {
                    Diagnostics.Add(new KvDiagnostic(KvSeverity.Error, KvCodes.UnexpectedOpenBrace,
                        "A block starts without a key.", token.Position));
                    var keyless = KvNode.CreateBlock(new KvToken(KvTokenKind.String, string.Empty, false, string.Empty, token.Position));
                    keyless.OpenBrace = Take();
                    parent.AddParsedChild(keyless);
                    ParseEntries(keyless, isRoot: false);
                    continue;
                }

                case KvTokenKind.Conditional:
                    parent.AddParsedChild(KvNode.CreateStray(Take()));
                    continue;

                default:
                    parent.AddParsedChild(ParseEntry());
                    continue;
            }
        }
    }

    private KvNode ParseEntry()
    {
        var key = Take();
        KvToken? conditional = Peek.Kind == KvTokenKind.Conditional ? Take() : null;

        switch (Peek.Kind)
        {
            case KvTokenKind.String:
            {
                var pair = KvNode.CreatePair(key);
                pair.Conditional = conditional;
                pair.ValueToken = Take();
                if (Peek.Kind == KvTokenKind.Conditional)
                {
                    pair.TrailingConditional = Take();
                }

                return pair;
            }

            case KvTokenKind.OpenBrace:
            {
                var block = KvNode.CreateBlock(key);
                block.Conditional = conditional;
                block.OpenBrace = Take();
                ParseEntries(block, isRoot: false);
                return block;
            }

            default:
            {
                Diagnostics.Add(new KvDiagnostic(KvSeverity.Error, KvCodes.MissingValue,
                    $"The key \"{key.Text}\" has no value or block.", key.Position));
                var pair = KvNode.CreatePair(key);
                pair.Conditional = conditional;
                return pair;
            }
        }
    }
}
