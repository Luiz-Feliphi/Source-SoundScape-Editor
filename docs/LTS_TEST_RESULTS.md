# LTS test results — Soundscape Tool 1.0.9

Run on 2026-12-09, Windows 11 Pro (10.0.26300), .NET SDK 10.0.404, Release configuration unless noted.
A test listed as PASS was executed and its output observed. **NOT VERIFIED means it was not executed.**

## 1. Automated suite

Command: `dotnet test SoundscapeTool.sln -c Release`. It was run on the final tree, and also inside `build/publish.ps1`.

| Assembly | Executed | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| `SoundscapeTool.Tests` (core, KeyValues, SourceFs, audio, preview) | 713 | 713 | 0 | 0 |
| `SoundscapeTool.App.Tests` (headless Avalonia UI, view models, services) | 106 | 106 | 0 | 0 |
| **Total** | **819** | **819** | **0** | **0** |

Last output:

```
Aprovado!  – Com falha: 0, Aprovado: 713, Ignorado: 0, Total: 713 - SoundscapeTool.Tests.dll (net10.0)
Aprovado!  – Com falha: 0, Aprovado: 106, Ignorado: 0, Total: 106 - SoundscapeTool.App.Tests.dll (net10.0)
```

### Coverage by area (test methods; a theory counts once)

| Area | Files (test methods) |
|---|---|
| KeyValues parser, editing, corpus round-trip (92 real files) | KvParserTests (11), KvEditingTests (10), KvCorpusTests (5), CorpusCensusTests (1) |
| Model, validator, rule tools, completion, history, manifest | ModelTests (12), ValidatorTests (35), RuleToolsTests (5), ScriptCompletionTests (8), EditHistoryTests (7), ManifestTests (4), EngineTests (7) |
| Source filesystem, references | SourceFsTests (9), ReferenceCheckerTests (4) |
| Audio decoding, mixer, DSP, effects, editing | AudioTests (16), DspTests (29), EffectStudioDspTests (16), ClipEditingEffectsTests (9), EditingTests (6), MixerDeviceBufferTests (1), **DamagedInputTests (4, new)** |
| Soundscape preview engine | PreviewTests (40), EngineProfileTests (15), MapAcousticsTests (17), SoundMixerTests (7), PreviewSeedTests (1) |
| UI and app services | MainWindowTests (22), AudioEditorTests (19), AudioEditor2Tests (14), RuleEditorTests (10), WaveformViewportTests (8), EffectsStudioDropTests (7), UpdateAndNewBadgeTests (5), ProgressFileTests (4), GameConsoleTests (2), MapSpawnTests (2), **CrashLogTests (1, new)** |

### Regression tests added by this audit

| Test | Defect | Status |
|---|---|---|
| `DamagedInputTests.Damaged_mp3_frames_are_reported_as_invalid_data` (seeds 0–3) | LTS-04 | PASS |
| `DamagedInputTests.Texdata_name_index_that_overflows_is_ignored` | LTS-05 | PASS |
| `DamagedInputTests.Bsp_node_that_points_back_up_the_tree_is_refused` | LTS-06 | PASS |
| `DamagedInputTests.Bsp_brush_side_past_the_end_is_refused` | LTS-06 | PASS |
| `UpdateAndNewBadgeTests.Release_without_a_trusted_link_and_digest_is_not_offered` (5 cases) | LTS-02 | PASS |
| `UpdateAndNewBadgeTests.Newer_release_with_a_portable_zip_is_offered` (now checks the digest) | LTS-02 | PASS |
| `UpdateAndNewBadgeTests.Update_script_quotes_paths_and_keeps_portable_marker` (now checks the rollback branch) | LTS-03 | PASS |
| `CrashLogTests.Crash_is_appended_with_version_and_the_log_stays_bounded` | LTS-08 | PASS |

The MP3 test reproduces the original failure. With the same synthetic frames, NLayer alone threw
`IndexOutOfRangeException` 240 times and `ArgumentOutOfRangeException` 60 times in 300 seeds, starting at seed 0.
The BSP tests were not run against the code before the fix (no mutation check): they rebuild the conditions the
fuzzer found.

## 2. Audit tests outside the suite

These harnesses live outside the repository (in the session scratchpad); they need local game files that cannot be
redistributed.

| ID | Test | Expected | Actual | Status |
|---|---|---|---|---|
| FUZZ-01 | 5,802 mutated inputs (§1 of the audit) through `AudioDecoder.Decode`, `BspMap.Load` (+300 traces when it loads) and `KvDocument.Parse`; 10 s hang guard | Only `InvalidDataException` / `NotSupportedException` for audio, `InvalidDataException` for BSP, never an exception for KV; no hang | Before the fixes: 39 × MP3 `IndexOutOfRangeException`, 3–11 × BSP `ArgumentOutOfRangeException`. After: `runs=5802 distinct-failures=0` | PASS (after fix) |
| PERF-01 | KV parse, serialize and reparse, 92 files × 20 | Lossless, fast | 12.6 MB in 817 ms, 18 MB of memory | PASS |
| PERF-02 | Asset index of a real Garry's Mod install | Indexed with no errors | 7,737 entries, 0 errors, cold 330 ms, warm 89 ms | PASS |
| PERF-03 | 39 effects × 10 min stereo audio | Finite output, no clipping above 1.0, no exception | All finite, max peak 0.95, total 64.8 s | PASS |
| MEM-01 | 39 effects × 3 rounds, heap after a full GC | No growth | 202 MB → 202 → 202 → 202 | PASS |
| PERF-04 | Real BSPs: load plus 10,000 traces | Loads, no error | gm_construct 256 ms + 51 ms; gm_flatgrass 208 ms + 10 ms | PASS |
| TEST-UPD-01 | Update script, normal copy (real PowerShell, temporary install) | New files in place, `portable.txt` kept | a=new, b=new, portable=keep | PASS |
| TEST-UPD-02 | Update script with a locked target file (2 retries) | Install restored to the old version, not mixed | a=old, b=old, portable=keep | PASS |
| TEST-UPD-03 | Real update download: `UpdateService.ParseRelease` on the GitHub API JSON of release v1.0.2 (as if the build were 1.0.1), then `DownloadAsync` | Offered from github.com with a SHA-256; download matches; zip extracted | Offered `v1.0.2`, digest `sha256:ee1dd34ba23e…`, host github.com; hash matched; extracted LICENSE, portable.txt, README.md, SoundscapeTool.exe, THIRD-PARTY-NOTICES.md | PASS |
| TEST-UPD-04 | Same download with a wrong digest | Refused, nothing installed | `InvalidDataException`: "does not match the SHA-256 digest GitHub published for it; it was not installed." | PASS |
| TEST-UPD-05 | Apply that real download with the app's own `BuildScript` over a temporary 1.0.8 portable install holding `data\settings.json` | Files replaced, `portable.txt` and `data\` kept, app started again from the install folder | Exe 1.0.8.0 → 1.0.2.0; `portable.txt` kept; `data\settings.json` unchanged; the updated exe started from the install folder with its window ("untitled-1.txt — Soundscape Tool"), then closed cleanly | PASS |
| END-01 | Preview engine, 4 simulated hours: all 906 corpus soundscapes in turn (30 s each, 481 switches), real Garry's Mod sounds through the real `ClipCache`, mixer pulled block by block | Finite output, bounded voices and memory | 14 s wall time; voices ≤ 12; output always finite; heap 34 → 228 MB, flat over the last hour; that growth is the clip cache (886 decoded clips, 210 MB, under its 768 MB cap) | PASS |
| END-02 | Release build of the app with preview playing (volume 0), sampled every minute: memory, handles, threads, responding, playing | Responding throughout, preview never stops, no runaway growth | 32 minutes, then the window was closed by the user, who also used it during the run (opened a sound in the Audio editor, resized panels). Responding 32/32 samples, playing 32/32. Working set 168–461 MB; the rise followed the user loading audio, and handles stayed 1,100–1,200. Not a clean 2-hour run | PARTIAL |
| END-03 | Final 1.0.9 build playing untouched for 2 hours | 2 hours responding and playing | Stopped after 8 minutes: the window was closed by hand to make room for the hands-on pass (one instance only). 9 / 9 samples responding and playing, working set 126–168 MB, no crash.log. To be run again on the final build | NOT COMPLETED |
| MAP-01 | `SoundscapeOrigin` on the real gm_construct.bsp | Each soundscape of the map is found at its env_soundscape | 19 env_soundscape entities; construct.outside, .inside, .lake and .garage all found | PASS |
| GAME-01 | "▶ In game" against Garry's Mod running gm_construct (windowed, `-condebug`), using the app's `GameConsole` (Valve001 window, WM_COPYDATA) | The game plays the requested soundscape | Before LTS-15: commands accepted, but `cl_soundscape_printdebuginfo` showed only `CURRENT SOUNDSCAPE: 3 [construct.garage]`. After: `PLAYING DEBUG SOUNDSCAPE: 2 [construct.lake]` | PASS (after fix) |
| GAME-02 | Same, starting from `sv_cheats 0` | `sv_cheats 1` in the line enables the cheat commands | `sv_cheats` changed 0 → 1, then `PLAYING DEBUG SOUNDSCAPE: 1 [construct.inside]` | PASS |
| UIA-01 | Release build driven through Windows UI Automation: read the soundscape tree, select a soundscape, invoke "Play the selected soundscape" | Rows and buttons have names; preview starts | Tree row "soundscapes_coast.txt", rule row "RANDOM: 6 waves"; after Play, "Pause" became enabled (preview playing). Before LTS-16, rows had no name and Play could not be found by name | PASS (after fix) |
| DEP-01 | `dotnet list package --vulnerable --include-transitive` | None | None in any project | PASS |

## 3. Release build tests

| ID | Test | Expected | Actual | Status |
|---|---|---|---|---|
| TEST-REL-01 | `./build/publish.ps1 -Version 1.0.8` | Tests pass, zip produced | 712 + 102 (at that point) passed; `SoundscapeTool-1.0.8-win-x64-portable.zip`, 42.5 MB: exe, LICENSE, README, THIRD-PARTY-NOTICES, portable.txt | PASS |
| TEST-REL-02 | Version metadata of the exe | 1.0.8 | FileVersion 1.0.8.0, ProductVersion 1.0.8+<commit> | PASS |
| TEST-REL-03 | `publish.ps1` on a dirty tree | Refuses | "The working tree has uncommitted changes…" | PASS |
| TEST-REL-04 | Start the release exe from an empty folder; check; close; run again (2 runs) | Window, responding, exit 0, settings in `data\` | Window in 2.8 s and 2.4 s, responding, exit 0; `data\settings.json`, `installations.json`, `cache\index-*.json` created | PASS |
| TEST-REL-05 | Start with a broken `settings.json` and `installations.json` | Starts; damaged files kept | Started and responded, exit 0; `installations.json.bad` kept; after LTS-11, `settings.json.bad` holds the original text | PASS |
| TEST-REL-06 | Open and close 10 times in a row | All clean | 10 / 10: window in 2.3–2.6 s, responding, exit 0, no stray process | PASS |
| TEST-REL-08 | 1.0.8 installer (Inno Setup 6.7.3), built by `publish.ps1` from commit `08985df`: silent per-user install, start, uninstall | Installs, starts with a file argument, uninstalls cleanly | Install exit 0; uninstall entry, `.ssp` association and Start Menu shortcut created; started with `soundscapes_coast.txt` in 5.9 s and responded; no module loaded from `Program Files\dotnet` (self-contained); exit 0; uninstall exit 0 removed the folder, the uninstall entry, the ProgID and the shortcut. An empty `.ssp` key stayed (LTS-17) | PASS with LTS-17 |
| TEST-REL-09 | 1.0.9 installer: install, then uninstall | No registry residue | Install exit 0, version 1.0.9; uninstall exit 0; `.ssp` key, ProgID and app folder gone | PASS |
| TEST-REL-10 | Final 1.0.9 build: `publish.ps1 -Version 1.0.9` on a clean tree at `c4dc6c7`, then install, start, uninstall | Tests pass in the script; installs, starts, uninstalls with nothing left | 713 + 105 passed; ProductVersion `1.0.9+c4dc6c7…`; install exit 0; window in 2.9 s, responding, exit 0; uninstall exit 0, no `.ssp` key, no app folder | PASS |
| TEST-REL-11 | Final 1.1.0 build: `publish.ps1 -Version 1.1.0` on a clean tree at `65ad40d`, then install and start | Tests pass in the script; installs and starts | 713 + 106 passed; ProductVersion `1.1.0+65ad40d…`; install exit 0; Start Menu shortcut; window in 2.9 s, responding, exit 0. Left installed for the hands-on pass | PASS |
| TEST-REL-12 | Final 1.1.1 build: `publish.ps1 -Version 1.1.1` on a clean tree at `3854c2e`, then upgrade the installed 1.1.0 and start | Tests pass in the script; the upgrade replaces 1.1.0; starts | 716 + 108 passed; ProductVersion `1.1.1+3854c2e…`; setup 43.1 MB, portable zip 42.5 MB; silent upgrade exit 0, installed exe now 1.1.1; window in 2.7 s, responding, closed cleanly, no crash.log; the user's settings were not written (isolated home). Left installed for the hands-on pass | PASS |
| TEST-REL-07 | Machine-specific paths in `src/` | None | No user, OneDrive or development paths; the Steam root is found at run time | PASS |

## 4. NOT VERIFIED

| ID | Check | Why it was not run | How to run it |
|---|---|---|---|
| NV-01 | ~~Installer build, install and uninstall~~ | **Now verified:** TEST-REL-08, TEST-REL-09 | — |
| NV-02 | Install on a clean Windows machine | Windows Sandbox is not available on this machine and there is no VM. **Partly covered:** the installed app loaded no module from a system .NET (TEST-REL-08) | A fresh Windows 10/11 VM with no .NET installed: install, start, create, save, reopen |
| NV-03 | ~~In-app update end to end~~ | **Now verified** against the real v1.0.2 release: TEST-UPD-03 to 05. Not run: the "Check for updates" click itself in the UI, because no release newer than this build exists | After publishing 1.0.9, update a 1.0.8 install from Help › Check for updates |
| NV-04 | ~~GitHub release assets carry a `digest`~~ | **Now verified:** v1.0.2, v1.0.0 and the beta release all carry `sha256:` digests on github.com assets | — |
| NV-05 | Hands-on pass over every menu, button, slider, context menu, shortcut, drag and drop from Explorer and the Asset Browser, and continuous resizing | Headless tests cover part of it; no human pass | Use the checklist below |
| NV-06 | Endurance: 2 hours or more with preview playing and editing | **Partly run:** END-01 (4 simulated hours, engine) and END-02 (32 minutes, app, with the user interacting). No clean 2-hour run of the app | Leave the app playing for 2 hours untouched; expect a flat working set |
| NV-07 | Audio output by ear: glitches, device change, sample-rate change | No listening in this audit | Play long soundscapes; unplug or switch the output device |
| NV-08 | Preview compared with the running game by ear or recording | Not done. **The "▶ In game" button is now verified** (GAME-01, GAME-02) | Record the same soundscape in game and in the preview and compare |
| NV-09 | LTS-07 (preview off the UI thread) measured in the UI | There is no UI-timing harness | Select 5 minutes or more, turn on Preview, apply Noise reduction: the window must keep responding |

### Hands-on checklist for NV-05

1. File: New, Open (several files), Save, Save As, Recent files, reopen after restart; autosave and `.ssp` restore after killing the process.
2. Editor: add, remove, duplicate and reorder rules; edit every property type; undo and redo 20 or more steps; switch between the text and visual editors with unknown keys present.
3. Diagnostics: click each one to jump to its element.
4. Asset Browser: filter, search, play, copy path, open folder, drag onto a wave field.
5. Audio editor: open WAV and MP3 (also from Explorer by drag and drop); select, zoom, scroll; every effect with Preview on and off; Apply; chain; export into `sound/`, including the replace prompt.
6. Effects Studio: drop sources from the Asset Browser and from Explorer; reorder and remove them; Before/After; Update in chain; Preview chain.
7. Preview: Play, Pause, Stop, Restart; mute, solo, gain; Seed; Map…; dsp_facingaway; Spatial map; Follow; Live.
8. Window: resize continuously, hide and restore panels, restore the layout; close with unsaved changes.
