# Contributing

Thanks for helping. Bug reports with a soundscape file that shows the problem are the most useful contribution.

Contributions are accepted under the project licence, the GNU AGPL version 3 or later.

## Ground rules

- **Behaviour must come from evidence.** Anything about how the engine reads a soundscape must cite the engine code,
  the Valve wiki or a test in a real game. Add or update the matching row in
  `docs/reverse-engineering/audio-playback.md` or `behavior-matrix.md`, and say whether it is proven or a hypothesis.
- **Never lose data.** Parsing and editing must keep comments, formatting, duplicate keys, conditionals and unknown
  entries. The corpus round-trip tests in `tests/SoundscapeTool.Tests/KeyValues` must stay green.
- **Keep layers apart.** No UI types outside `SoundscapeTool.App`. No audio code in the model. No file system
  access in the parser.
- **Do not copy code or assets** from proprietary tools (including XBLAH's Modding Tool) or from engine source code,
  including the `nillerusr/source-engine` repository the project reads as a behaviour reference. Re-implement the
  behaviour in your own code and describe it in the docs.
- Don't block the UI thread. Long work (indexing, decoding, searching) runs on worker threads.

## Workflow

```powershell
dotnet build SoundscapeTool.sln     # warnings are errors
dotnet test SoundscapeTool.sln
```

1. Fork and create a branch.
2. Add a test that fails without your change: unit tests in `tests/SoundscapeTool.Tests`, UI behaviour in
   `tests/SoundscapeTool.App.Tests` (headless Avalonia).
3. Keep the build free of warnings, and write commit messages that explain *why*.
4. Open a pull request that describes what changed and how you checked it (including in-game checks for preview
   behaviour).

## Adding test files

`tests/corpus` holds real soundscape scripts. Add a new file only if it shows something the corpus does not cover yet
(a new syntax, a new key, a game-specific behaviour). Say where it comes from, and make sure it may be redistributed.
