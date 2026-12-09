# Soundscape Tool

A free, open-source (AGPL-3.0-or-later) desktop editor for **Source Engine soundscapes** (`scripts/soundscapes_*.txt`). Open, edit,
check and listen to soundscapes for Half-Life 2, Team Fortress 2, Garry's Mod, Counter-Strike: Source, Portal and
other Source games and mods.

## Features

**Editing that never loses data**
- Lossless KeyValues parser: comments, formatting, duplicate keys (every `wave` of an `rndwave`), `[$WIN32]`-style
  conditionals and unknown entries are kept exactly as they were. Unchanged files are written back byte for byte.
- Visual editor for `playlooping`, `playrandom`, `playsoundscape` and soundscape settings (`dsp`, `dsp_player`,
  `dsp_volume`, `soundmixer`). Every field explains how the engine will read the value, for example *"Not set: pitch
  0, which the engine refuses to play."*
- Text editor with syntax colouring, synchronised with the visual editor, plus a side-by-side view.
- Add, duplicate, reorder and delete soundscapes and rules. Undo and redo cover everything, including typing in the
  text editor. Saves are atomic.

**Finding the sounds**
- Detects Steam games automatically, or add any folder that contains a `gameinfo.txt`.
- Follows the game's `gameinfo.txt` search paths, including VPK archives (and Garry's Mod addons), in engine order.
- The sound index is cached and updated incrementally, so searching tens of thousands of files is instant.
- Asset Browser: folders, search, extension filter, play, copy path, show in Explorer. Drag a file onto a wave field, or onto
  the rule list and pick which rule should use it.
- A soundscape shows where it is used as a nested one (`playsoundscape`), with a click to go there.
- **Reference** tab: point it at any folder of soundscape scripts (a game's own, a mod's, or this project's own
  `tests/corpus` when built from source) to search real rule combinations and clone one into the open file, or copy it
  as text. Nothing is bundled with the application; only the folder you choose is ever read.
- Reference checks for every wave: found, missing, found only in another installed game, duplicated (shows which
  copy the engine uses), unsupported format, invalid path.

**Validation**
- About 30 checks based on the engine source, such as a loop without a volume (never starts), random pitch 0
  (refused), a position outside 0–7, nesting cycles and depth over 8, a sound level on an ambient sound (ignored),
  volumes that positioned sounds refuse, and GoldSrc-compatibility sound levels (256 and up). Double-click a problem
  to jump to it.

**Preview**
- Plays a soundscape the way `C_SoundscapeSystem` schedules it: first random shot after half a wait, a new wait and
  `rndwave` choice per shot, values drawn once or per shot as the engine does, 3-second fades, loop reuse when
  switching soundscapes, nested soundscapes with volume, position offsets and overrides, the 8-level recursion limit,
  and the engine's sound-level-to-gain curve and 4-speaker panning.
- Listener setups: *Console* (like the `playsoundscape` command), *All positions*, *Only one position*,
  *No positions*, and *Flat mix*.
- Mute, solo, per-rule gain, forcing one `rndwave` variant, firing a shot now, pitch scale, live update while editing,
  following the selection, a timeline, active and upcoming sounds, and an event log explaining what the simulated
  engine did and why.
- Plays the game's DSP room effects, read from the game's own `scripts/dsp_presets.txt` (delays, reverb, diffusion, filters,
  amplifier, LFO, envelope follower and modulated delay).
- Decodes PCM 8/16/24/32-bit, float, MS-ADPCM, IMA-ADPCM and MP3, and honours the `cue`/`smpl` loop points that
  make a WAV loop in game.

**Audio editor**
- Open a long recording (drop a file, drag a sound from the Asset Browser, or use *Open sound*) and see its waveform.
  The mouse wheel scrolls, Ctrl + wheel zooms at the pointer, and the middle button pans.
- Select areas to cut into separate sounds, or split automatically on silence.
- GoldWave-style loop question: a sound marked as a loop is saved with the `cue` and `smpl` markers the engine reads, so a
  `playlooping` rule repeats it from the loop start to the end of the file.
- Name each sound, choose or create its folder inside the game's `sound/` directory, and save 16-bit WAV files
  (optionally mono). Existing files are only replaced after you confirm.
- Editing: cut, copy, paste, delete, trim, split, duplicate, repeat, join, silence, fades, amplify, normalize, balance,
  reverse, and a drawn **volume envelope** (envelope tool). *Change speed*, *Change tempo* and *Change pitch* are separate
  operations. Every edit is undoable.
- **Effects Studio**: 39 effects (dynamics, echo/delay/reverb with room presets, modulation, filters and EQ, distortion,
  noise reduction and restoration, creative effects), each with presets, before/after listening, a live preview, a graph
  measured from the effect's own processing, and **effect chains**. See [docs/audio-editor-2.md](docs/audio-editor-2.md).
- **Spatial Preview**: a top-down map to walk the listener (W/A/S/D) around the soundscape's eight positions, with the
  engine's distance rings; the running preview is heard from there.
- Files can be opened from Explorer with spaces and accents in their names; a second launch passes its files to the
  open window. Progress files (`.ssp`) also open by drag-and-drop.

### What the preview is (and is not)

The preview is a **local simulation of the soundscape rules**, ported from the engine source. It is not the game
playing the sound. The DSP room effects are a port of the engine's DSP code and have not been compared by ear with the
game; some processors (pitch shifter, chorus, envelope and a few modulations) are not ported yet and pass the sound
through. It does **not** simulate occlusion, Doppler, sound mixer groups, or the real positions of the `env_soundscape`
targets in your map: positions are placed around the listener at a distance you choose. To hear the final result, test
in game. The status bar of the preview says this.

## Download and install

- **Portable**: unzip `SoundscapeTool-<version>-win-x64-portable.zip` anywhere and run `SoundscapeTool.exe`. Settings
  and caches stay in the `data` folder beside it.
- **Installer**: `SoundscapeTool-<version>-setup.exe` installs for the current user (no administrator rights needed).
  Settings go to `%AppData%\SoundscapeTool` and caches to `%LocalAppData%\SoundscapeTool\cache`.

Requires Windows 10 or 11 (x64). The .NET runtime is included.

## Quick start

1. Open the **Assets** tab. Games are detected on first start. Otherwise use **⋯ › Add game folder…** and choose
   the folder with `gameinfo.txt` (e.g. `…\GarrysMod\garrysmod`).
2. **File › Open** a soundscape file, or **File › Load game soundscapes…** to open every script the game loads
   (manifest order, optionally plus `soundscapes_<map>.txt`), so nested soundscapes resolve as in game.
3. Select a soundscape and press **F5** to listen. Select a rule to edit it on the right.
4. **Ctrl+S** to save. Files that come from a VPK are saved with **Save as**.

| Shortcut | Action |
|---|---|
| Ctrl+N / Ctrl+O / Ctrl+S / Ctrl+Shift+S | New, open, save, save as |
| Ctrl+Z / Ctrl+Y | Undo, redo |
| F5 / Shift+F5 / Ctrl+F5 | Play–pause, stop, restart the preview |

## Building from source

Requires the .NET 10 SDK (LTS, supported until November 2028).

```powershell
dotnet build SoundscapeTool.sln
dotnet test SoundscapeTool.sln
dotnet run --project src/SoundscapeTool.App
./build/publish.ps1 -Version 1.0.8     # portable zip (+ installer when Inno Setup 6 is installed) in artifacts/; refuses uncommitted changes
```

Set `SSTOOL_AUDIO_TESTS=1` to also run the test that plays through the real audio device. Set
`SOUNDSCAPETOOL_HOME=<folder>` to keep settings in a folder of your choice.

## Project layout

| Project | Responsibility |
|---|---|
| `SoundscapeTool.KeyValues` | Lossless KeyValues tokenizer, parser, writer and editing API |
| `SoundscapeTool.Core` | Soundscape model, engine number parsing, validation, reference checks, undo history |
| `SoundscapeTool.SourceFs` | `gameinfo.txt`, search paths, VPK and GMA archives, Steam discovery, sound index |
| `SoundscapeTool.Audio` | WAV/ADPCM/MP3 decoding, mixer with resampling and loop points, audio output |
| `SoundscapeTool.Preview` | The soundscape scheduler and spatialisation ported from the engine, clip cache |
| `SoundscapeTool.App` | Avalonia user interface (MVVM) |
| `tests/` | Unit tests, a real-world corpus of soundscape files, and headless UI tests |

How the engine reads soundscapes, and every behaviour that was ported, is documented in
[`docs/engine-behavior.md`](docs/engine-behavior.md). The platform choice is explained in
[`docs/architecture-decisions.md`](docs/architecture-decisions.md).

## Licence

Copyright (C) 2026 Soundscape Tool contributors.

Soundscape Tool is free software: you can redistribute it and/or modify it under the terms of the GNU Affero General
Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any
later version. It is distributed without any warranty; see [`LICENSE`](LICENSE) for the full text. Third-party components and credits are in
[`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md). The soundscape files in `tests/corpus` belong to their authors
and are only used as test data.

Not affiliated with Valve Corporation. Source Engine and the game names are trademarks of their owners.
