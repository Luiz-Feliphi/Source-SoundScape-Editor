# LTS test results — Soundscape Tool 1.0.8

Run on 2026-12-09, Windows 11 Pro (10.0.26300), .NET SDK 10.0.404, Release configuration unless noted.
A test listed as PASS was executed and its output observed. **NOT VERIFIED means it was not executed.**

## 1. Automated suite

Command: `dotnet test SoundscapeTool.sln -c Release`. It was run on the final tree, and also inside `build/publish.ps1`.

| Assembly | Executed | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| `SoundscapeTool.Tests` (core, KeyValues, SourceFs, audio, preview) | 712 | 712 | 0 | 0 |
| `SoundscapeTool.App.Tests` (headless Avalonia UI, view models, services) | 103 | 103 | 0 | 0 |
| **Total** | **815** | **815** | **0** | **0** |

Last output:

```
Aprovado!  – Com falha: 0, Aprovado: 712, Ignorado: 0, Total: 712 - SoundscapeTool.Tests.dll (net10.0)
Aprovado!  – Com falha: 0, Aprovado: 103, Ignorado: 0, Total: 103 - SoundscapeTool.App.Tests.dll (net10.0)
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
| TEST-REL-07 | Machine-specific paths in `src/` | None | No user, OneDrive or development paths; the Steam root is found at run time | PASS |

## 4. NOT VERIFIED

| ID | Check | Why it was not run | How to run it |
|---|---|---|---|
| NV-01 | Installer build, install and uninstall | Inno Setup 6 is not installed on the audit machine | Install Inno Setup 6, run `publish.ps1`, then install, start and uninstall |
| NV-02 | Install on a clean Windows machine | No clean VM available | A fresh Windows 10/11 VM with no .NET installed: unzip, start, create, save, reopen |
| NV-03 | In-app update end to end (check, download, hash, apply, relaunch) | Needs a published release newer than the build | Publish 1.0.8; update a 1.0.7 install from Help › Check for updates |
| NV-04 | That GitHub release assets carry a `digest` | GitHub API rate limit for this IP; `gh` not installed | `gh api repos/<owner>/<repo>/releases/latest --jq '.assets[].digest'` |
| NV-05 | Hands-on pass over every menu, button, slider, context menu, shortcut, drag and drop from Explorer and the Asset Browser, and continuous resizing | Headless tests cover part of it; no human pass | Use the checklist below |
| NV-06 | Endurance: 2 hours or more with preview playing and editing | Not run | Watch memory in Task Manager; expect a flat working set |
| NV-07 | Audio output by ear: glitches, device change, sample-rate change | No listening in this audit | Play long soundscapes; unplug or switch the output device |
| NV-08 | Preview against the running game; the "▶ In game" button | No game running | Start the game on a local map; record the same soundscape in game and in the preview |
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
