# Soundscape Tool 1.1.1 — release notes (LTS candidate)

Status: **release candidate** (see [LTS_RELEASE_AUDIT.md](LTS_RELEASE_AUDIT.md)).

## Highlights since 1.0.6

- **Map acoustics in the preview.** "Map…" loads a `.bsp`. The preview then traces occlusion, the `dsp_spatial` wall delays
  and the `dsp 1` automatic room against the map's brushes, and the listener starts at `info_player_start`.
- **dsp_facingaway** setting. Stereo `<` waves crossfade between their front and rear takes, as the engine does.
- Sound mixers (`soundmixers.txt`), every DSP processor of the engine, a seed for replayable previews, and "▶ In game".

## Changes in 1.1.1

### Added
- **Underwater sounds like the game.** Besides `dsp_water`, the preview now plays the game's `Player.AmbientUnderWater`
  (read from its sound scripts) while the listener is underwater, as the game client does. The volume pulsing of
  `dsp_water` 14 is the engine's own (its AMP stage alternates the gain 10 times a second).
- **Better "Find sounds".** Loudness is measured as 10 ms RMS with hysteresis, so a sound that hovers near the threshold is no
  longer chopped; cuts follow the attack and the tail and land on zero crossings; "Split sounds that touch" separates sounds
  with little or no silence between them; "Auto threshold" sets the silence level from the recording's own noise floor.

### Fixed
- The Audio editor's right panel no longer stretches across the window.
- The `dsp_water` and `dsp_facingaway` fields have the compact toolbar height.

## Changes in 1.1.0

1.1.0 starts the 1.1 line: it gathers the 1.0.9 features (map-driven listener and underwater, working "▶ In game") with these fixes.

### Fixed
- In a narrow editor column, a rule card no longer draws its title under the preview controls: they move to a second line.
- The "NEW" tags on recent features are fully visible again (they were clipped to a thin red line).

## Changes in 1.0.9

### Added
- With a map loaded, selecting a soundscape puts the listener at that map's `env_soundscape` for it (where a player
  stands to hear it in the game). Loading a map with a soundscape selected does the same. If the map has none, the listener stays.
- Underwater follows the map: with a map loaded, it turns on when the listener is inside the map's water, slime or
  moveable water (`MASK_WATER`, as the game's `AudioStateIsUnderwater` tests the view point). The `dsp_water` preset is
  now editable (default 14). Turning Underwater on in a game without `dsp_presets.txt` now says why nothing changes.

### Fixed
- **"▶ In game" now really plays the soundscape in the game.** It used to send `soundscape_flush`, whose reload reached
  the client one frame later and cancelled the soundscape just forced. It now sends `cl_soundscape_flush`. Checked in Garry's Mod.
- Icon buttons, the soundscape tree and the rule list now have names for screen readers and UI automation.
- Uninstalling no longer leaves an empty `.ssp` registry key.
- Panels no longer draw over each other when made small: Properties, Audio preview and the Audio editor keep a minimum size, and the Audio editor scrolls sideways when narrow. Opening the Audio editor now really hides the rules editor.

## Changes in 1.0.8 (LTS audit)

### Platform
- Runs on **.NET 10 (LTS, supported until November 2028)**. Earlier builds bundled .NET 8, which went out of support on 2026-11-10.

### Security
- In-app updates only download from `github.com` over HTTPS. Each download is checked against the SHA-256 digest GitHub
  publishes for it, and a file that does not match is never installed.
- An update that fails part-way now restores the previous version instead of leaving a mix of files.

### Fixed
- Opening a damaged MP3 in the Audio editor closed the application. It is now reported as "not a playable MP3 file".
- Loading a damaged `.bsp` with "Map…" could close the application or freeze the preview. Damaged maps are now refused with a message.
- Previewing an effect over a long selection froze the window. It now runs in the background.
- A damaged `settings.json` was silently discarded. It is now kept as `settings.json.bad`.
- Saved rule presets are written atomically.
- Very large MP3 files (over 357 MB) could fail to open.

### Added
- `crash.log` in the settings folder records any fatal error, with the version and the Windows build.

### Build and release
- `build/publish.ps1` refuses to build from uncommitted changes (`-AllowDirty` for local tests only).
- Test dependencies updated (xUnit 2.9.3). The vulnerable transitive packages are gone.

## Compatibility

| | |
|---|---|
| OS | Windows 10/11 x64. The build includes the .NET runtime, so nothing needs installing. |
| Games | Any Source game or mod found by its `gameinfo.txt`: Steam libraries, `sourcemods`, or a folder added by hand. Tested with Garry's Mod installs and the 92-file soundscape corpus (HL2, episodes, TF2, CS:S, DoD:S, Portal, GMod and others). |
| Files | Soundscape scripts are read and written losslessly: repeated keys, comments, unknown keys and order are kept. Settings and session files (`.ssp`) from 1.0.x open unchanged. |
| Audio | WAV (PCM 8/16/24/32, float, MS-ADPCM, IMA-ADPCM) and MP3. Ogg is not supported. |

## Installation

- **Portable:** unzip `SoundscapeTool-1.1.0-win-x64-portable.zip` anywhere and run `SoundscapeTool.exe`. Settings stay in `data\`
  next to it. Delete `portable.txt` to keep them in `%APPDATA%\SoundscapeTool` instead.
- **Installer:** `SoundscapeTool-1.1.0-setup.exe`. Per-user install, no administrator rights; it registers `.ssp` files and a Start Menu shortcut. Tested: silent install, start, silent uninstall with nothing left behind.
- **Update from 1.0.x:** Help › Check for updates, or replace the files. `portable.txt` and `data\` are kept.

## Known limitations

Summary (details in [LTS_KNOWN_ISSUES.md](LTS_KNOWN_ISSUES.md)):
- The preview is a local simulation ported from the engine source. It was not compared with the running game by ear; "▶ In game" plays the real thing.
- Stereo output only.
- Some engine DSP paths are not ported: `dsp_speaker`, timed presets, and the `^` and `#` wave prefixes.
- The binaries are not code-signed.
