# Snippets and suggestions

The text editor suggests keys, values and ready-made blocks while you type (`Ctrl+Space` opens the list).
All of them come from plain JSON files, so anyone can add their own or share them.

## Where the files go

*Edit → Open snippets folder…* opens the folder (`%AppData%\SoundscapeTool\snippets`, or `data\snippets` next to the
program in the portable version). The first time, it contains `my-snippets.json` as a starting point.
Every `*.json` file in the folder is read, in name order, after the built-in set
([`builtin-snippets.json`](../src/SoundscapeTool.Core/Editing/builtin-snippets.json)). Changes apply the next time the
list opens; no restart. A file with a mistake is skipped and the status bar says which one.

To share snippets, share the file. To use somebody's, drop it in the folder.

## Format

```jsonc
{
  // Comments and trailing commas are allowed.
  "snippets": [
    {
      "id": "my/water-loop",          // optional; reuse a built-in id to replace it
      "label": "water-loop",          // what the list shows and what you type to find it
      "scope": "soundscape",          // where it is offered, see below (default: "soundscape")
      "description": "A quiet looping water sound",
      "body": [                       // one string, or a list of lines
        "\"playlooping\"",
        "{",
        "\t\"volume\"\t\"0.3\"",
        "\t\"wave\"\t\"$0\"",         // $0 = where the caret ends up
        "}"
      ]
    }
  ],
  "values": [
    // Extra suggestions for the value of a key; "scope" is optional.
    { "key": "volume", "scope": "playlooping", "items": [ "0.3", { "label": "0.9", "description": "Loud" } ] }
  ]
}
```

### Scope

| scope | offered |
|---|---|
| `file` | outside any block (a new soundscape) |
| `soundscape` | directly inside a soundscape |
| a block name (`playlooping`, `playrandom`, `rndwave`, `playsoundscape`, …) | inside that block |
| `*` | everywhere |

`scope` can also be a list: `["playlooping", "playrandom"]`.

### Replacing and removing built-in ones

Give a snippet the `id` of a built-in one to replace it (ids of the built-in set are in `builtin-snippets.json`,
such as `soundscape/playrandom`), or turn it off:

```json
{ "snippets": [ { "id": "soundscape/soundmixer", "disabled": true } ] }
```

### Not in the files

Sound paths for `"wave"` (from the selected game's index) and the names of the open soundscapes for
`playsoundscape` → `"name"` are filled in by the program.

## Contributing snippets to the project

Add them to `builtin-snippets.json` in a pull request, keeping one entry per line where possible.
`SnippetCatalogTests` checks that the built-in file loads without problems.
