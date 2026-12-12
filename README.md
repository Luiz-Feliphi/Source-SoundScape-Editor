<p align="center"><img width="128" height="128" style="text-align:center" alt="SoundScapeEditor-logo" src="https://github.com/user-attachments/assets/f0a24457-1aca-4fee-add6-456b8d28019f" /></p>

# Soundscape Tool

A free, open-source (AGPL-3.0-or-later) desktop editor for **Source Engine soundscapes** (`scripts/soundscapes_*.txt`). Open, edit,
check and listen to soundscapes for Half-Life 2, Team Fortress 2, Garry's Mod, Counter-Strike: Source, Portal and
other Source games and mods.
<img width="1912" height="1027" alt="image" src="https://github.com/user-attachments/assets/8bca3684-1f89-499b-83e7-18fe179882bb" />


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

## Release notes

Each version below is separate. The full LTS notes, with compatibility and installation details, are in
[docs/LTS_RELEASE_NOTES.md](docs/LTS_RELEASE_NOTES.md); the audit is in [docs/LTS_RELEASE_AUDIT.md](docs/LTS_RELEASE_AUDIT.md).
Status of 1.1.1: **release candidate** for LTS (hands-on and by-ear checks still pending).

### 1.1.3

#### Added
- **Compare two rules at once.** Click a rule, Ctrl+click another and press Compare: no need to copy one first.
- **Erase tool in the Spatial map.** With "Erase" on, each click removes the wall under it, or the roof of the room clicked inside.

### 1.1.2

#### Added
- **Walls in the Spatial map.** Draw walls and roofed rooms, then walk the listener among them: the walls block sounds and stop
  the listener, and the reverb (the engine's `dsp 1` automatic room) follows the room you are in; outdoors the soundscape's own `dsp` plays. Surface and
  height can be set, and the walls come back the next time. "Detailed rooms" makes sizes and surfaces easier to hear than in the
  engine; turn it off for exactly the engine.
- **Assets tab: Underwater button.** Hear the sounds played from the Assets tab through the game's `dsp_water` preset.
- **Assets tab: Hide addon sounds** (Garry's Mod only). Leaves out the sounds of the `addons` folder.

#### Fixed
- Underwater no longer pulses: `dsp_water` 14 drops the volume once and keeps it there (1.1.1 had it alternating).
- Sounds played from the Assets tab or the Audio editor no longer get the underwater and player effects of the preview.
- An edit followed at once by Stop no longer starts the preview again.
- An invalid path in a `gameinfo.txt` is skipped instead of failing the whole game.

### 1.1.1

#### Added
- **Underwater sounds like the game.** Besides `dsp_water`, the preview now plays the game's `Player.AmbientUnderWater`
  (read from its sound scripts) while the listener is underwater, as the game client does. The volume pulsing of
  `dsp_water` 14 is the engine's own (its AMP stage alternates the gain 10 times a second).
- **Better "Find sounds".** Loudness is measured as 10 ms RMS with hysteresis, so a sound that hovers near the threshold is no
  longer chopped; cuts follow the attack and the tail and land on zero crossings; "Split sounds that touch" separates sounds
  with little or no silence between them; "Auto threshold" sets the silence level from the recording's own noise floor.

#### Fixed
- The Audio editor's right panel no longer stretches across the window.
- The `dsp_water` and `dsp_facingaway` fields have the compact toolbar height.

### 1.1.0

1.1.0 starts the 1.1 line: it gathers the 1.0.9 features (map-driven listener and underwater, working "▶ In game") with these fixes.

#### Fixed
- In a narrow editor column, a rule card no longer draws its title under the preview controls: they move to a second line.
- The "NEW" tags on recent features are fully visible again (they were clipped to a thin red line).

### 1.0.9

#### Added
- With a map loaded, selecting a soundscape puts the listener at that map's `env_soundscape` for it (where a player
  stands to hear it in the game). Loading a map with a soundscape selected does the same. If the map has none, the listener stays.
- Underwater follows the map: with a map loaded, it turns on when the listener is inside the map's water, slime or
  moveable water (`MASK_WATER`, as the game's `AudioStateIsUnderwater` tests the view point). The `dsp_water` preset is
  now editable (default 14). Turning Underwater on in a game without `dsp_presets.txt` now says why nothing changes.

#### Fixed
- **"▶ In game" now really plays the soundscape in the game.** It used to send `soundscape_flush`, whose reload reached
  the client one frame later and cancelled the soundscape just forced. It now sends `cl_soundscape_flush`. Checked in Garry's Mod.
- Icon buttons, the soundscape tree and the rule list now have names for screen readers and UI automation.
- Uninstalling no longer leaves an empty `.ssp` registry key.
- Panels no longer draw over each other when made small: Properties, Audio preview and the Audio editor keep a minimum size, and the Audio editor scrolls sideways when narrow. Opening the Audio editor now really hides the rules editor.

### 1.0.8 (LTS audit)

#### Platform
- Runs on **.NET 10 (LTS, supported until November 2028)**. Earlier builds bundled .NET 8, which went out of support on 2026-11-10.

#### Security
- In-app updates only download from `github.com` over HTTPS. Each download is checked against the SHA-256 digest GitHub
  publishes for it, and a file that does not match is never installed.
- An update that fails part-way now restores the previous version instead of leaving a mix of files.

#### Fixed
- Opening a damaged MP3 in the Audio editor closed the application. It is now reported as "not a playable MP3 file".
- Loading a damaged `.bsp` with "Map…" could close the application or freeze the preview. Damaged maps are now refused with a message.
- Previewing an effect over a long selection froze the window. It now runs in the background.
- A damaged `settings.json` was silently discarded. It is now kept as `settings.json.bad`.
- Saved rule presets are written atomically.
- Very large MP3 files (over 357 MB) could fail to open.

#### Added
- `crash.log` in the settings folder records any fatal error, with the version and the Windows build.

#### Build and release
- `build/publish.ps1` refuses to build from uncommitted changes (`-AllowDirty` for local tests only).
- Test dependencies updated (xUnit 2.9.3). The vulnerable transitive packages are gone.

### 1.0.7

- **Map acoustics in the preview.** "Map…" loads a `.bsp`; occlusion, the `dsp_spatial` wall delays and the `dsp 1`
  automatic room are traced against the map's brushes.
- **dsp_facingaway** setting; stereo `<` waves crossfade between their front and rear takes, as the engine does.
- Sound mixers (`soundmixers.txt`), every DSP processor of the engine, a seed for replayable previews, and "▶ In game".

### 1.0.6

- "NEW" tags on recently added features, and an in-app updater (Help › Check for updates).

### 1.0.5

- Effects Studio: waves can be dropped into its Sources list, which is wired to the Audio editor.

### 1.0.4

- Audio editor: Effects Studio, volume envelope, time stretch and pitch shift, Spatial Preview.

## Pull request: `refactorAPP` → `main`

This branch takes `main` from 1.0.2 to **1.1.1** (11 commits, 112 files, +13,562 / −420 lines).

**What it adds**
- Audio editor and Effects Studio (1.0.4–1.0.5); better automatic "Find sounds" (1.1.1).
- Preview closer to the engine without opening the game: map acoustics from the `.bsp` (occlusion, `dsp_spatial`,
  automatic room), listener at the map's `env_soundscape`, underwater from the map's water with the game's
  `Player.AmbientUnderWater`, sound mixers, `dsp_facingaway`, every engine DSP processor, replayable seed.
- "▶ In game" to hear the soundscape in the running game (checked in Garry's Mod).
- In-app updater, checked against GitHub's SHA-256 digests; .NET 10 (LTS).

**LTS audit fixes** — 23 defects found and fixed (P0 0 · P1 5 · P2 9 · P3 9): crashes on damaged MP3 and `.bsp` files,
UI freezes on long effect previews, lost settings, an updater that could leave a half-installed app, overlapping
panels, accessibility names, and the "In game" command that never played.

**How it was checked**
- 824 automated tests pass (716 core + 108 UI); fuzzing over 5,802 damaged files; performance and memory runs.
- The 1.1.1 build was made from `3854c2e` on a clean tree, installed over 1.1.0, started and closed without errors.

**Not verified yet** — a hands-on pass over every control, a 2-hour untouched run of the final build, and comparing the
preview with the game by ear. Details in [docs/LTS_TEST_RESULTS.md](docs/LTS_TEST_RESULTS.md).

## Building from source

Requires the .NET 10 SDK (LTS, supported until November 2028).

```powershell
dotnet build SoundscapeTool.sln
dotnet test SoundscapeTool.sln
dotnet run --project src/SoundscapeTool.App
./build/publish.ps1 -Version 1.1.3     # portable zip (+ installer when Inno Setup 6 is installed) in artifacts/; refuses uncommitted changes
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
