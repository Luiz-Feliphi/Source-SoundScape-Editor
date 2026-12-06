using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using SoundscapeTool.Core.Editing;

namespace SoundscapeTool.App.Controls;

/// <summary>Code-editor behaviour for the script text view: colours, completion, snippets, pairing, indenting and folding.</summary>
public sealed class ScriptEditorAssist
{
    private readonly TextEditor _editor;
    private readonly Func<CompletionContext, IReadOnlyList<Suggestion>> _suggest;
    private readonly FoldingManager _folding;
    private CompletionWindow? _completion;

    public ScriptEditorAssist(TextEditor editor, Func<CompletionContext, IReadOnlyList<Suggestion>> suggest)
    {
        _editor = editor;
        _suggest = suggest;

        var area = editor.TextArea;
        area.SelectionBrush = new SolidColorBrush(Color.Parse("#664C6A99"));
        area.SelectionForeground = null; // keep the syntax colours inside the selection
        area.SelectionBorder = null;
        area.SelectionCornerRadius = 2;
        editor.Options.HighlightCurrentLine = true;
        area.TextView.CurrentLineBackground = new SolidColorBrush(Color.Parse("#0EFFFFFF"));
        area.TextView.CurrentLineBorder = new Pen(Brushes.Transparent);

        _folding = FoldingManager.Install(area);
        editor.TextChanged += (_, _) => UpdateFoldings();

        area.TextEntering += OnTextEntering;
        area.TextEntered += OnTextEntered;
        area.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>The suggestions currently on screen (empty when the list is closed).</summary>
    public IReadOnlyList<string> OpenSuggestions =>
        _completion?.CompletionList.CompletionData.Select(d => d.Text).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

    /// <param name="requested">False when opened by typing rather than by Ctrl+Space.</param>
    public void ShowCompletion(bool requested = true)
    {
        _completion?.Close();
        if (_editor.IsReadOnly || ScriptCompletion.Analyze(_editor.Document.Text, _editor.CaretOffset) is not { } context)
        {
            return;
        }

        // Typing alone opens the list only once there is something to complete.
        if (!requested && context.Prefix.Length == 0 && !context.Quoted)
        {
            return;
        }

        var items = _suggest(context);
        if (items.Count == 0 || (!requested && items.Count == 1 && items[0].Label.Equals(context.Prefix, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var window = new CompletionWindow(_editor.TextArea) { MinWidth = context.Key == "wave" ? 460 : 280 };
        window.StartOffset = context.Start;
        window.CompletionList.IsFiltering = false; // the list is rebuilt on every keystroke instead
        foreach (var item in items)
        {
            window.CompletionList.CompletionData.Add(new Item(item, context));
        }

        window.CompletionList.SelectedItem = window.CompletionList.CompletionData[0];
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_completion, window))
            {
                _completion = null;
            }
        };
        _completion = window;
        window.Show();
    }

    /// <summary>Comments the selected lines with <c>//</c>, or uncomments them when all are commented.</summary>
    public void ToggleComment()
    {
        var document = _editor.Document;
        int first = document.GetLineByOffset(_editor.SelectionStart).LineNumber;
        int last = document.GetLineByOffset(_editor.SelectionStart + Math.Max(0, _editor.SelectionLength - 1)).LineNumber;
        var lines = Enumerable.Range(first, last - first + 1).Select(document.GetLineByNumber).ToList();
        bool uncomment = lines.All(l => document.GetText(l).TrimStart() is var t && (t.Length == 0 || t.StartsWith("//", StringComparison.Ordinal)));
        using (document.RunUpdate())
        {
            foreach (var line in lines)
            {
                string text = document.GetText(line);
                int indent = text.Length - text.TrimStart().Length;
                if (indent == text.Length)
                {
                    continue;
                }

                if (uncomment)
                {
                    document.Remove(line.Offset + indent, text.AsSpan(indent).StartsWith("// ") ? 3 : 2);
                }
                else
                {
                    document.Insert(line.Offset + indent, "// ");
                }
            }
        }
    }

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        if (e.Text is not ("\"" or "}") || _editor.IsReadOnly || _editor.SelectionLength > 0)
        {
            return;
        }

        int caret = _editor.CaretOffset;
        if (caret < _editor.Document.TextLength && _editor.Document.GetCharAt(caret) == e.Text[0])
        {
            // Step over the closing character that is already there.
            _completion?.Close();
            _editor.CaretOffset = caret + 1;
            e.Handled = true;
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (e.Text is not { Length: > 0 } text || _editor.IsReadOnly)
        {
            return;
        }

        if (text is "\n" or "\r\n")
        {
            IndentNewLine();
            return;
        }

        var document = _editor.Document;
        int caret = _editor.CaretOffset;
        char next = caret < document.TextLength ? document.GetCharAt(caret) : '\0';
        bool roomAfter = next == '\0' || char.IsWhiteSpace(next) || next == '}';
        var line = document.GetLineByOffset(caret);
        string before = document.GetText(line.Offset, caret - line.Offset);
        if (text == "\"" && roomAfter && before.Count(c => c == '"') % 2 == 1)
        {
            document.Insert(caret, "\"");
            _editor.CaretOffset = caret;
        }
        else if (text == "{" && roomAfter)
        {
            document.Insert(caret, "}");
            _editor.CaretOffset = caret;
        }
        else if (text == "}" && before.Trim() == "}" && before.EndsWith("\t}", StringComparison.Ordinal))
        {
            document.Remove(caret - 2, 1);
        }

        if (text == "\"" || char.IsLetterOrDigit(text[0]) || text[0] is '_' or '/' or '.')
        {
            ShowCompletion(requested: false);
        }
        else
        {
            _completion?.Close();
        }
    }

    /// <summary>The editor already copied the previous line's indentation; add a level after "{" and open up "{}".</summary>
    private void IndentNewLine()
    {
        var document = _editor.Document;
        int caret = _editor.CaretOffset;
        var line = document.GetLineByOffset(caret);
        if (line.PreviousLine is not { } previous || !document.GetText(previous).TrimEnd().EndsWith('{'))
        {
            return;
        }

        string indent = document.GetText(line.Offset, caret - line.Offset);
        bool closes = caret < document.TextLength && document.GetCharAt(caret) == '}';
        string newline = TextUtilities.GetNewLineFromDocument(document, line.LineNumber);
        document.Insert(caret, closes ? "\t" + newline + indent : "\t");
        _editor.CaretOffset = caret + 1;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (control && e.Key == Key.Space)
        {
            ShowCompletion();
            e.Handled = true;
        }
        else if (control && e.Key is Key.OemQuestion or Key.Divide or Key.AbntC1 && !_editor.IsReadOnly)
        {
            ToggleComment();
            e.Handled = true;
        }
        else if (e.Key == Key.Back && !control && !_editor.IsReadOnly && _editor.SelectionLength == 0)
        {
            var document = _editor.Document;
            int caret = _editor.CaretOffset;
            if (caret > 0 && caret < document.TextLength &&
                (document.GetCharAt(caret - 1), document.GetCharAt(caret)) is ('"', '"') or ('{', '}'))
            {
                // Remove the empty pair together: drop the closer here, Backspace removes the opener.
                document.Remove(caret, 1);
            }
        }
    }

    private void UpdateFoldings() => _folding.UpdateFoldings(
        ScriptCompletion.Blocks(_editor.Document.Text).Select(b => new NewFolding(b.Start, b.End) { Name = "{ … }" }), -1);

    private sealed class Item : ICompletionData
    {
        private readonly Suggestion _suggestion;
        private readonly CompletionContext _context;

        public Item(Suggestion suggestion, CompletionContext context)
        {
            _suggestion = suggestion;
            _context = context;
        }

        public IImage? Image => null;

        public string Text => _suggestion.Label;

        public object Content => _suggestion.Label;

        public object Description => _suggestion.Description;

        public double Priority => 0;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            var document = textArea.Document;
            int start = completionSegment.Offset;
            int end = completionSegment.EndOffset;
            bool quoteAhead = end < document.TextLength && document.GetCharAt(end) == '"';
            string insert = _suggestion.Insert;
            if (_context.Key is null)
            {
                // A key replaces its quotes too, and takes the indentation of its line.
                if (_context.Quoted && quoteAhead)
                {
                    end++;
                }

                var line = document.GetLineByOffset(start);
                string before = document.GetText(line.Offset, start - line.Offset);
                string indent = before[..(before.Length - before.TrimStart().Length)];
                insert = insert.Replace("\n", TextUtilities.GetNewLineFromDocument(document, line.LineNumber) + indent);
            }
            else if (!_context.Quoted)
            {
                insert = "\"" + insert + "\"";
            }
            else if (!quoteAhead)
            {
                insert += "\"";
            }

            int caret = insert.IndexOf("$0", StringComparison.Ordinal);
            if (caret >= 0)
            {
                insert = insert.Remove(caret, 2);
            }
            else
            {
                // After a value, leave the caret past the closing quote.
                caret = insert.Length + (_context.Key is not null && _context.Quoted && quoteAhead ? 1 : 0);
            }

            document.Replace(start, end - start, insert);
            textArea.Caret.Offset = start + caret;
        }
    }
}
