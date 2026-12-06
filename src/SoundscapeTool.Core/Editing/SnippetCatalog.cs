using System.Reflection;
using System.Text.Json;

namespace SoundscapeTool.Core.Editing;

/// <summary>A snippet or key suggestion. <paramref name="Body"/> uses <c>\n</c> between lines and <c>$0</c> for the caret.</summary>
public sealed record SnippetDefinition(string Id, string Label, IReadOnlyList<string> Scopes, string Description, string Body);

/// <summary>Suggested values for a key, optionally only inside some blocks.</summary>
public sealed record ValueDefinition(string Key, IReadOnlyList<string> Scopes, IReadOnlyList<Suggestion> Items);

/// <summary>
/// The snippets and value suggestions of the text editor. The built-in set is a JSON file (<c>builtin-snippets.json</c>);
/// every <c>*.json</c> file in the user's snippets folder is read after it. A user snippet with the id of an earlier one
/// replaces it, and <c>"disabled": true</c> removes it. See <c>docs/snippets.md</c>.
/// </summary>
public sealed class SnippetCatalog
{
    public const string FileScope = "file";
    public const string SoundscapeScope = "soundscape";
    public const string AnyScope = "*";

    private readonly Dictionary<string, SnippetDefinition> _snippets = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ValueDefinition> _values = new();

    public IReadOnlyCollection<SnippetDefinition> Snippets => _snippets.Values;

    public IReadOnlyList<ValueDefinition> Values => _values;

    /// <summary>One line per file or entry that could not be read; the rest of the catalog still loads.</summary>
    public List<string> Problems { get; } = new();

    /// <summary>Snippets whose scope includes <paramref name="scope"/> (<see cref="FileScope"/>, <see cref="SoundscapeScope"/> or a block name).</summary>
    public IEnumerable<Suggestion> ForScope(string scope) => _snippets.Values
        .Where(s => s.Scopes.Contains(AnyScope) || s.Scopes.Contains(scope, StringComparer.OrdinalIgnoreCase))
        .Select(s => new Suggestion(s.Label, s.Body, s.Description));

    /// <summary>Values for <paramref name="key"/> that apply in the block <paramref name="scope"/>.</summary>
    public IEnumerable<Suggestion> ForValue(string key, string scope) => _values
        .Where(v => v.Key.Equals(key, StringComparison.OrdinalIgnoreCase) &&
                    (v.Scopes.Count == 0 || v.Scopes.Contains(AnyScope) || v.Scopes.Contains(scope, StringComparer.OrdinalIgnoreCase)))
        .SelectMany(v => v.Items);

    /// <summary>A starting point written to the user's snippets folder the first time it is opened.</summary>
    public const string ExampleFile = """
        {
          // Snippets: "scope" is "file" (outside any block), "soundscape", or a block name such as "playrandom".
          // "body" is one string or a list of lines; $0 marks where the caret ends up.
          // Give a snippet the "id" of a built-in one to replace it, or add "disabled": true to remove it.
          "snippets": [
            {
              "id": "my/ambient-water",
              "label": "water-loop",
              "scope": "soundscape",
              "description": "A quiet looping water sound",
              "body": [
                "\"playlooping\"",
                "{",
                "\t\"volume\"\t\"0.3\"",
                "\t\"pitch\"\t\"100\"",
                "\t\"wave\"\t\"$0\"",
                "}"
              ]
            }
          ],
          // Extra suggestions for the value of a key. "scope" is optional.
          "values": [
            { "key": "volume", "scope": "playlooping", "items": [ { "label": "0.3", "description": "Quiet" } ] }
          ]
        }
        """;

    /// <summary>The built-in catalog.</summary>
    public static SnippetCatalog Builtin()
    {
        var catalog = new SnippetCatalog();
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("builtin-snippets.json")
            ?? throw new InvalidOperationException("builtin-snippets.json is not embedded.");
        using var reader = new StreamReader(stream);
        catalog.AddJson(reader.ReadToEnd(), "built-in snippets");
        return catalog;
    }

    /// <summary>The built-in catalog plus every <c>*.json</c> file of <paramref name="userFolder"/> (name order).</summary>
    public static SnippetCatalog Load(string? userFolder)
    {
        var catalog = Builtin();
        if (userFolder is not null && Directory.Exists(userFolder))
        {
            foreach (string file in Directory.EnumerateFiles(userFolder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    catalog.AddJson(File.ReadAllText(file), Path.GetFileName(file));
                }
                catch (IOException ex)
                {
                    catalog.Problems.Add($"{Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }

        return catalog;
    }

    /// <summary>A value that changes whenever a file of the folder is added, removed or edited.</summary>
    public static string Signature(string? userFolder) => userFolder is null || !Directory.Exists(userFolder)
        ? string.Empty
        : string.Join('|', Directory.EnumerateFiles(userFolder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f => $"{f}:{File.GetLastWriteTimeUtc(f).Ticks}:{new FileInfo(f).Length}"));

    /// <summary>Adds the definitions of one JSON document; problems are recorded in <see cref="Problems"/> instead of thrown.</summary>
    public void AddJson(string json, string source)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                Problems.Add($"{source}: the file must contain a JSON object.");
                return;
            }

            if (doc.RootElement.TryGetProperty("snippets", out var snippets) && snippets.ValueKind == JsonValueKind.Array)
            {
                int n = 0;
                foreach (var item in snippets.EnumerateArray())
                {
                    AddSnippet(item, source, ++n);
                }
            }

            if (doc.RootElement.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array)
            {
                int n = 0;
                foreach (var item in values.EnumerateArray())
                {
                    AddValues(item, source, ++n);
                }
            }
        }
        catch (JsonException ex)
        {
            Problems.Add($"{source}: invalid JSON ({ex.Message})");
        }
    }

    private void AddSnippet(JsonElement item, string source, int n)
    {
        string? label = Text(item, "label");
        string? id = Text(item, "id") ?? (label is null ? null : $"{string.Join(",", Scopes(item))}/{label}");
        if (id is null)
        {
            Problems.Add($"{source}: snippet {n} has no \"label\".");
            return;
        }

        if (item.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True)
        {
            _snippets.Remove(id);
            return;
        }

        string? body = Body(item);
        if (label is null || body is null)
        {
            Problems.Add($"{source}: snippet \"{id}\" needs a \"label\" and a \"body\".");
            return;
        }

        _snippets[id] = new SnippetDefinition(id, label, Scopes(item), Text(item, "description") ?? string.Empty, body);
    }

    private void AddValues(JsonElement item, string source, int n)
    {
        string? key = Text(item, "key");
        if (key is null || !item.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            Problems.Add($"{source}: values entry {n} needs a \"key\" and a list of \"items\".");
            return;
        }

        var list = new List<Suggestion>();
        foreach (var entry in items.EnumerateArray())
        {
            string? label = entry.ValueKind == JsonValueKind.String ? entry.GetString() : Text(entry, "label");
            if (label is null)
            {
                Problems.Add($"{source}: an item of \"{key}\" has no \"label\".");
                continue;
            }

            list.Add(entry.ValueKind == JsonValueKind.String
                ? new Suggestion(label, label, string.Empty)
                : new Suggestion(label, Text(entry, "insert") ?? label, Text(entry, "description") ?? string.Empty));
        }

        _values.Add(new ValueDefinition(key, ScopeList(item), list));
    }

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Body(JsonElement item)
    {
        if (!item.TryGetProperty("body", out var body))
        {
            return null;
        }

        return body.ValueKind switch
        {
            JsonValueKind.String => body.GetString(),
            JsonValueKind.Array => string.Join("\n", body.EnumerateArray().Select(l => l.GetString() ?? string.Empty)),
            _ => null,
        };
    }

    private static IReadOnlyList<string> Scopes(JsonElement item)
    {
        var scopes = ScopeList(item);
        return scopes.Count == 0 ? new[] { SoundscapeScope } : scopes;
    }

    private static IReadOnlyList<string> ScopeList(JsonElement item)
    {
        if (!item.TryGetProperty("scope", out var scope))
        {
            return Array.Empty<string>();
        }

        return scope.ValueKind switch
        {
            JsonValueKind.String => new[] { scope.GetString()!.ToLowerInvariant() },
            JsonValueKind.Array => scope.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.String).Select(s => s.GetString()!.ToLowerInvariant()).ToList(),
            _ => Array.Empty<string>(),
        };
    }
}
