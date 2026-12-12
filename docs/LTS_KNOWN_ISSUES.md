# Known issues and limitations — Soundscape Tool 1.1.0

No open P0, P1 or P2 defects. What remains are limitations of the design or of what can be simulated, plus checks
this release has not had. Each item says what to do about it.

## Release verification gaps

| ID | Issue | Impact | Workaround |
|---|---|---|---|
| KI-02 | Not tested on a clean machine (no VM or Windows Sandbox available) | Low: the build is self-contained, and the installed app loaded no module from a system .NET | — |
| KI-03 | The updater requires GitHub's SHA-256 asset `digest` | Present on every release published so far. If a future release lacked it, the app would report no update: it fails safe | Download the new zip from the Releases page |
| KI-04 | Release binaries are not code-signed | Windows SmartScreen may warn on first start | "More info › Run anyway"; or sign the binaries in a later release |

## Behaviour limits (by design or not simulable)

| ID | Limitation | Detail |
|---|---|---|
| KI-10 | The preview is a **local simulation**, not the game playing | The rules are ported from the Source engine code and tested against it, but never compared with the running game by ear or by recording. The "▶ In game" button was tested against Garry's Mod: the game plays the soundscape itself (`playsoundscape`), so that mode is the real engine. |
| KI-11 | Ducking only reacts to soundscape sounds and the file being auditioned | Weapons, voices and other game sounds do not exist in the editor |
| KI-12 | Stereo output only | No surround or HRTF; the engine's 4/5.1-speaker paths are not reproduced |
| KI-13 | Not ported: `dsp_speaker`, presets with `duration > 0`, the `^` (distance-variant) and `#` (dry-mix) wave prefixes | Sounds that use them play without that effect |
| KI-14 | Occlusion, `dsp_spatial` and the `dsp 1` automatic room need a map loaded with "Map…" or walls drawn in the Spatial map | Without either, none of them are simulated (as in the game with no world) |
| KI-19 | Map water is the world's water only | Water that is an entity (for example a moving `func_water_analog`) is not detected; tick Underwater by hand there |
| KI-15 | BSP maps with LZMA-compressed lumps are refused | The message says so; most PC maps are not compressed |
| KI-16 | Ogg Vorbis is not decoded | Reported as unsupported; Source 1 soundscapes use WAV and MP3 |
| KI-17 | Damaged or unsupported audio files are refused, never partially played | Shown in the log and in the reference status |
| KI-18 | UI Automation does not see the soundscapes inside a file row of the tree | Avalonia 11 does not expose TreeView children to UI Automation; the file row itself is named. Screen-reader users can still move through the tree with the arrow keys |

## Operational notes

| ID | Note |
|---|---|
| KI-20 | Memory right after start is about 330 MB, because games are discovered and indexed automatically. A 10-minute stereo file in the audio editor takes about 200 MB more. |
| KI-21 | Heavy effects over long selections take seconds (noise reduction about 26 ms per second of audio). They run in the background; the window stays usable. |
| KI-22 | A damaged `settings.json` or `installations.json` is reset to defaults and kept as `*.bad` next to it |
| KI-23 | Fatal errors are written to `crash.log` in the settings folder: `%APPDATA%\SoundscapeTool`, or `data\` next to the exe in the portable build |
| KI-24 | The update check is anonymous; GitHub allows 60 such requests per hour per IP. Over that limit, the check fails quietly. |
| KI-25 | Avalonia 12 and NAudio 3 are available but not adopted: they are major upgrades, deferred to a feature release |
