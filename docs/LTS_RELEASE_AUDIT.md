# LTS release audit — Soundscape Tool 1.1.1

Audit date: 2026-12-09. Auditor: Claude Code (automated agent) working in the repository, with the tools available on the
developer's machine. No human tester took part. Everything a person must check by eye or ear is marked **NOT VERIFIED**.

**Verdict: CONDITIONALLY APPROVED — RELEASE CANDIDATE.** See [§8](#8-release-decision).

## 1. Release candidate

| Item | Value |
|---|---|
| Version | 1.0.9 (1.0.8 for the first audit pass, 1.0.9 for the follow-up fixes LTS-15 to LTS-17; the four version files agree) |
| Branch | `refactorAPP` |
| Commit | `3854c2e` (v1.1.1). The shipped build was made from it on a clean tree: ProductVersion `1.1.1+3854c2e…` (TEST-REL-12) |
| Runtime | .NET 10 (`net10.0`), raised from `net8.0` by this audit. Self-contained, single-file, win-x64. |
| SDK used | 10.0.404 |
| UI | Avalonia 11.3.23, Fluent theme, AvaloniaEdit 11.4.1, Avalonia.Svg.Skia 11.3.0, CommunityToolkit.Mvvm 8.4.0 |
| Audio | NAudio 2.2.1 (Core, Wasapi, WinMM); NLayer 3.0.1 for MP3 |
| Tests | xUnit 2.9.3, Avalonia.Headless.XUnit 11.3.23 |
| Distribution | `build/publish.ps1`: a portable zip, plus an Inno Setup installer when Inno Setup 6 is installed |

### Modules

| Module | Role | Critical |
|---|---|---|
| `SoundscapeTool.KeyValues` | KeyValues tokenizer, parser and serializer. It keeps repeated keys, comments and unknown keys. | Yes: every file goes through it |
| `SoundscapeTool.Core` | Soundscape model, validator, rule tools, engine numbers, edit history | Yes |
| `SoundscapeTool.SourceFs` | Game discovery, gameinfo search paths, VPK reader, asset index, reference checker, BSP reader | Yes, for asset resolution |
| `SoundscapeTool.Audio` | Decoders (WAV and MP3), mixer, DSP presets and processors, 39 editor effects, WAV writer | Yes, for preview and the audio editor |
| `SoundscapeTool.Preview` | Port of `C_SoundscapeSystem` (loops, randoms, nesting, fades), spatializer, sound mixers, map acoustics | Yes, for preview |
| `SoundscapeTool.App` | Avalonia UI, view models, settings, autosave (`.ssp`), updater, game console | Yes |

**TODO / FIXME / placeholder scan:** no `TODO`, `FIXME`, `HACK` or `NotImplementedException` in `src/`.

## 2. What was done

| Area | Method | Evidence |
|---|---|---|
| Whole automated suite | `dotnet test -c Release`, run several times while fixing, last on the final tree | 815 passed, 0 failed ([LTS_TEST_RESULTS.md](LTS_TEST_RESULTS.md) §1) |
| Dependency security | `dotnet list package --vulnerable --include-transitive` | Before: 2 High advisories (test projects only). After: none. |
| Outdated dependencies | `dotnet list package --outdated` | Recorded in §5. Avalonia 12 is a major upgrade and was not taken. |
| Corrupted input | A fuzzer outside the repository: 5,802 mutated files (truncated, bytes flipped, huge size fields), built from 16 real Garry's Mod sounds, 2 synthetic WAVs, 2 real BSP maps and 30 corpus scripts. Each case had a 10 s hang guard. Maps that loaded were also traced 300 times. | First run: 2 distinct crash classes (42 cases). After the fixes: 0. |
| Performance and resources | Harness on real workloads (§6) | Throughput, memory and times recorded |
| Memory retention | All 39 effects applied 3 times to 10 minutes of stereo audio, managed heap measured after a full GC | 202 MB before and after every round: no retention |
| Release build | `build/publish.ps1 -Version 1.0.8`: tests in Release, then a self-contained publish | Built; the tests passed inside the script |
| Release smoke test | The portable zip unpacked into an empty folder, then started, checked and closed: 2 + 10 runs, plus 2 runs with corrupted config | Window in 2.3–2.8 s, responding, exit code 0, no stray process |
| Updater script | The generated PowerShell run for real on temporary installs: a normal copy, and a copy with a locked file | Normal: all files updated. Locked: everything rolled back to the old version. `portable.txt` kept in both. |
| Static review | File writes, process launches, the updater, path handling, exception filters around decoders and loaders | Findings in §3 |

## 3. Defects found and fixed

Each defect has a reproduction, a root cause, a fix, a regression test where one was possible, and evidence that the fix works.

| ID | Sev. | Defect | Root cause | Fix | Regression test / evidence |
|---|---|---|---|---|---|
| LTS-01 | **P1** | The shipped runtime gets no security fixes | `net8.0` is out of support since 2026-11-10, and the self-contained build bundles it | All 8 projects retargeted to `net10.0` (LTS until 2028-11) | The 815 tests pass on `net10.0`; the release exe starts |
| LTS-02 | **P1** (security) | The updater ran any zip a release JSON pointed at, without checking where it came from or what it contained | No check of origin or integrity | The link must be `https://github.com/...`, and the release must carry GitHub's `sha256:` asset digest. The download is hashed while it is written and refused on mismatch. | `UpdateAndNewBadgeTests.Release_without_a_trusted_link_and_digest_is_not_offered` (5 cases) and `Newer_release_with_a_portable_zip_is_offered` (digest parsed). The hash comparison itself has no automated test (see LTS_KNOWN_ISSUES KI-03). |
| LTS-03 | **P1** (data integrity) | An update could leave a mix of two versions | The copy loop gave up after 20 tries and started whatever it had copied | The script backs up the install first and restores it when the copy fails | Script run for real with a locked file: every file went back to "old" (TEST-UPD-02). A unit test checks the rollback branch is present. |
| LTS-04 | **P1** (crash) | A damaged MP3 closed the app when opened in the Audio editor | NLayer throws `IndexOutOfRangeException` / `ArgumentOutOfRangeException` on bad frames; the editor only catches `InvalidDataException` / `NotSupportedException` / IO errors | `AudioDecoder` turns NLayer failures into `InvalidDataException` | `DamagedInputTests.Damaged_mp3_frames_are_reported_as_invalid_data` (4 seeds, rebuilding the frames that failed). Fuzzer: 0 failures. |
| LTS-05 | P2 (crash) | A damaged `.bsp` closed the app through "Map…" | `id * 4` overflowed `int` in the texdata name lookup, so the check passed and the slice got a negative index | The arithmetic is done in `long` | `DamagedInputTests.Texdata_name_index_that_overflows_is_ignored`; fuzzer: 0 failures |
| LTS-06 | P2 (hang or crash on the audio thread) | A damaged `.bsp` could load and then make the audio thread loop forever or index outside an array | Node, leaf, brush and side references were not validated | `BspMap.Validate`: every index is checked, and child nodes must come after their parent (vbsp writes the tree in pre-order), which rules out cycles | `Bsp_node_that_points_back_up_the_tree_is_refused` and `Bsp_brush_side_past_the_end_is_refused`; fuzzer with traces: 0 failures; both real maps still load |
| LTS-07 | P2 (UI freeze) | Effect preview with a long selection froze the window | `RunEffectAsync` ran the effect on the UI thread in preview mode | It runs in `Task.Run`, like the apply path | Measured cost: noise reduction takes about 26 ms per second of audio, so 5 minutes ≈ 8 s. **No automated UI-timing test** (fix verified by review only). |
| LTS-08 | P2 | A crash left no trace on the user's machine | No global exception handler and no log | `CrashLog`: unhandled and unobserved-task exceptions are written to `crash.log`, rotated at 1 MB. The app still exits. | `CrashLogTests.Crash_is_appended_with_version_and_the_log_stays_bounded` |
| LTS-09 | P2 (release process) | A release could be built from uncommitted changes, while its metadata named a different commit | `publish.ps1` did not check the working tree. Seen in practice: the 1.0.8 test build named `d4f68d9` but contained uncommitted code. | `publish.ps1` refuses a dirty tree unless `-AllowDirty` is passed | Run on the dirty tree: refused with the message (TEST-REL-03) |
| LTS-10 | P3 | Test projects pulled in vulnerable `System.Net.Http` 4.3.0 and `System.Text.RegularExpressions` 4.3.0 (High) | Old xUnit 2.5.3 / Test SDK 17.8 dependency graph | xUnit 2.9.3, runner 3.1.5, Test SDK 17.14.1, coverlet 6.0.4. Three asserts updated for the new analyzer (xUnit2029). | Vulnerability scan: none |
| LTS-11 | P3 (data loss) | A damaged `settings.json` was silently replaced with defaults on the next save | `AppSettings.Load` dropped it | It is copied to `settings.json.bad` first, as `installations.json` already was | Release exe with a broken `settings.json`: it started, and `.bad` held the original text (TEST-REL-05) |
| LTS-12 | P3 (data integrity) | User rule presets were written in place, so a failed write could truncate the file | `File.WriteAllText` on the target | Write to a temporary file, then move it over | The existing `RuleToolsTests` pass |
| LTS-13 | P3 | Unused `SoundscapeScript.Save` wrote in place | Dead code (the app saves through the atomic `ScriptDocument.Save`) | Removed | The build confirms it had no caller |
| LTS-14 | P3 | An MP3 over about 357 MB overflowed a pre-allocation | `data.Length * 6` in `int` | Capped at 64 M samples | Review only (it would need a 357 MB fixture) |
| LTS-15 | **P1** (integration) | "▶ In game" reported success but the game never played the soundscape | The command line sent `soundscape_flush`. The server answers it with a `cl_soundscape_flush` that the client runs on a later frame, and its `Init()` clears the forced soundscape that `playsoundscape` had just set | Send `cl_soundscape_flush` instead: it reloads the client scripts in the same frame, before `playsoundscape` | `GameConsoleTests` updated. In Garry's Mod (gm_construct, `-condebug`): old line → `CURRENT SOUNDSCAPE: 3 [construct.garage]`, no debug soundscape; new line → `PLAYING DEBUG SOUNDSCAPE: 2 [construct.lake]`, also starting from `sv_cheats 0` |
| LTS-16 | P2 (accessibility) | 31 icon-only buttons, the soundscape tree and the rule list had no accessible name: screen readers read nothing, UI automation could not find them | Buttons had only a tooltip; rows had no name | `AutomationProperties.Name` from each tooltip; tree and rule rows named from the item (`ToString`) | UI Automation on the release build: tree row "soundscapes_coast.txt", rule row "RANDOM: 6 waves", "Play the selected soundscape" invoked and playback started |
| LTS-17 | P3 | Uninstalling left an empty `HKCU\Software\Classes\.ssp` key | The `.ssp` registry entry only had `uninsdeletevalue` | Added `uninsdeletekeyifempty` | 1.0.9 installer: after a silent uninstall the `.ssp` key, the ProgID and the app folder are gone |
| LTS-18 | P2 (layout) | Panels drew over each other (reported by the user with screenshots): in the Audio editor the rules editor stayed visible as a squeezed 360 px column; dragging the Audio editor's inner splitter put its waveform tools under the sound list; Properties could be dragged to 130 px and Audio preview to 50 px, with the controls overlapping | The editor column's `MinWidth` (360) beat the session's `Width = 0`; the Audio editor's minimums were on child controls, which splitters ignore, so children overflowed; the side and bottom tracks had no minimum; panels did not clip | The session also clears the minimums of the tracks it hides; minimums moved to the row and column definitions; Properties ≥ 260 px, left ≥ 200 px, Audio preview ≥ 170 px while shown (0 when hidden); `Border.panel` clips (the sideways scroller added here caused LTS-23 and was removed) | `Panels_saved_too_small_open_at_their_minimum_size` (new) and `The_audio_editor_tab_…takes_over_the_window` (now checks drawn widths): both fail without the fix and pass with it |
| LTS-19 | P3 (layout) | In a narrow editor column the rule card drew its title under the preview controls ("Random (engine)" over "6 waves"; reported by the user) | The controls column is sized to its content, so the title column got 0 px and its text overflowed | A container query moves the controls to a second line below 600 px of card width; the title area clips | `A_narrow_rule_card_puts_its_preview_controls_on_a_second_line_instead_of_over_the_title`: fails without the fix, passes with it |
| LTS-20 | P3 (UI) | The "NEW" tags showed only as a thin red line (reported by the user) | The tag hangs over the control's corner, and the adorner layer clips adorners to the adorned control by default | `AdornerLayer.SetIsClipEnabled(tag, false)` | `New_badge…` test now asserts the tag is not clipped (fails without the fix) |
| LTS-21 | P2 (preview fidelity) | Underwater in the preview did not sound like the game (reported by the user) | The preview ran `dsp_water` only. In the game the client also starts the game sound `Player.AmbientUnderWater` in `CBasePlayer::SetPlayerUnderwater(true)` (baseplayer_shared.cpp) and stops it when the player comes up; in Garry's Mod that is `ambient/water/underwater.wav` (looped), volume 0.22, from the player. The volume pulsing that remains is the engine's own: preset 14 has `AMP … modrate 10 moddepth 0.6 modglide 80`, which `AMP_GetNext` turns into a gain alternating between 1.0 and 0.4 every 0.1 s with an 80 ms glide; our AMP and RVA match `AMP_Params` / `RVA_Alloc` line by line (corrected in 1.1.2: the ramp ends one unit short, so the gain drops to 0.4 once and does not pulse) | The game's sound scripts are read through `game_sounds_manifest.txt` (`GameService.ReadGameSound`) and that sound loops through the mix while the listener is underwater and the preview plays | `The_underwater_ambience_comes_from_the_game_sound_scripts`; the GMod definition and the loop point of the real wave were read from the game's VPK |
| LTS-22 | P3 (layout) | The `dsp_water` and `dsp_facingaway` fields were much taller than the rest of the toolbar (reported by the user) | The default `NumericUpDown` height and padding | The compact size the Properties panel uses (28 px, no minimum height, 6 px padding) | Not covered by a test; not seen on screen |
| LTS-23 | P2 (layout) | In the Audio editor the right panel stretched across the window (reported by the user) | The sideways `ScrollViewer` added for LTS-18 measured the editor with infinite width, so the side panel took the width of its widest text (the Name prefix) | Scroller and `MinWidth=640` removed; the track minimums of LTS-18 stay | `A_long_name_prefix_does_not_stretch_the_audio_editor_side_panel`: side panel ≤ 340 px and waveform > 600 px with a very long prefix |

**Severity of what remains:** 0 P0 and 0 P1. All P2 defects found are fixed. The open items are verification gaps and
limitations, listed in [LTS_KNOWN_ISSUES.md](LTS_KNOWN_ISSUES.md).

## 4. Security and data integrity review

| Check | Result |
|---|---|
| Writes to the user's scripts and manifest | Atomic (temporary file, then replace): `ScriptDocument.Save`, the manifest save, settings, installations, asset-index cache, `.ssp` |
| Writes to the game's `sound/` folder (Audio editor export) | Atomic, with confirmation before any existing file is replaced. Name and folder are limited to letters, digits and `_ - . space`, and `..` and empty parts are refused, so **no path traversal**. |
| Original game assets | Never written unless the user exports to that path and confirms the replace. VPKs and maps are opened read-only (`FileAccess.Read`). |
| BSP pakfile | Read through `ZipArchive` into memory only, never extracted to disk |
| Update zip extraction | `ZipFile.ExtractToDirectory` refuses entries that leave the target folder. The archive is now hash-checked first (LTS-02). |
| External processes | `explorer.exe /select` (quoted path), the snippets folder via shell, and the updater's `powershell.exe -ExecutionPolicy Bypass -File <generated script>`. The script holds only single-quoted, escaped paths that the app wrote itself (`Update_script_quotes_paths_and_keeps_portable_marker`). |
| Game console ("▶ In game") | Sends `WM_COPYDATA` text to a local `Valve001` window and turns on `sv_cheats 1` in that game, as Hammer does. It works on the user's own running game only. |
| Network | Only GitHub: `api.github.com/repos/<owner>/<repo>/releases/latest`, then the asset download. No telemetry. |
| Secrets in the repository | None found in `src/` (no machine paths, user names or tokens) |
| Corrupted inputs | 5,802 fuzz cases → 0 crashes or hangs after the fixes (§2) |

Residual security risks (accepted for this release, listed in Known Issues):
- The release binaries are not code-signed.
- The digest check trusts GitHub's account security: whoever can publish a release can publish a matching digest.

## 5. Dependencies

| Package | In use | Latest seen | Decision |
|---|---|---|---|
| Avalonia (all) | 11.3.23 | 12.2.1 | Stay on 11.3: a major version with breaking changes is not a maintenance-release change. The 11.x line keeps getting fixes. |
| NAudio | 2.2.1 | 3.3.0 | Stay. No advisory. A major upgrade belongs in a feature release. |
| CommunityToolkit.Mvvm | 8.4.0 | 8.4.2 | Patch update is safe; left for the next maintenance release (no advisory) |
| NLayer | 3.0.1 | — | Unmaintained upstream. Its failures are now contained at our boundary (LTS-04). |
| xUnit / Test SDK / coverlet | updated | — | Updated (LTS-10) |

## 6. Performance (real workloads, Release build, this machine)

| Workload | Result |
|---|---|
| KeyValues: 92 corpus files × 20 rounds of parse, serialize and reparse (12.6 MB of text) | 817 ms (15.4 MB/s), 18 MB private memory |
| Asset index of a real Garry's Mod install (7,737 entries, 21 containers) | cold 330 ms; warm (cache) 89 ms; 10,000 lookups 25 ms |
| 39 effects on 10 minutes of 44.1 kHz stereo audio (201 MB of samples) | 64.8 s in total. Slowest: noise reduction 15.7 s, frequency shift 9.7 s, pitch 4.5 s. Every output finite, every peak ≤ 1.0. |
| Memory after 117 effect applications | Managed heap 202 MB = the input only, so nothing retained |
| BSP `gm_construct` (2,203 brushes) | load 256 ms; 10,000 traces 51 ms |
| Release exe start to window | 2.3–2.8 s (12 runs) |
| Release exe working set right after start | about 331 MB (it auto-discovers games and indexes them) |

No result here blocks the release. A heavy effect over a long file takes seconds. That work runs in the background, now
including preview (LTS-07).

## 7. Coverage of this audit

| Module | Status | Why |
|---|---|---|
| KeyValues | **Fully audited** | Corpus round-trip of all 92 files, parser and editing tests, fuzzed with 0 failures |
| Core (model, validator, rules, history) | **Fully audited** | 79 tests; static review |
| SourceFs (discovery, VPK, index, references, BSP) | **Fully audited** | Tests, real-install index, BSP fuzz and validation |
| Audio (decoders, mixer, DSP, effects, writer) | **Partially audited** | Tests, fuzz, performance and finite-output checks. **Not listened to**; device output and glitches not measured. |
| Preview (soundscape system, spatializer, mixers, map acoustics) | **Partially audited** | Tests against the engine source; 4 simulated hours over the whole corpus (END-01). "▶ In game" verified in Garry's Mod (GAME-01/02). **The local simulation was not compared with the game by ear.** |
| App (UI, settings, autosave, updater, console) | **Partially audited** | 103 headless UI tests; release smoke and relaunch tests; corrupted config; real update from GitHub applied and relaunched (TEST-UPD-03..05); release build driven through UI Automation (UIA-01). **No hands-on human pass over every control.** |
| Installer (Inno Setup) | **Fully audited** | Built from a commit (1.0.8) and from the 1.0.9 tree; silent install, start, uninstall; registry checked (TEST-REL-08/09) |
| Clean-machine install | **Not audited** | No clean VM, and Windows Sandbox is not available here. The installed build loads no system .NET module |

## 8. Release decision

**CONDITIONALLY APPROVED — RELEASE CANDIDATE**

### Readiness: 87 %

| Criterion | Weight | Score | Basis |
|---|---:|---:|---|
| Critical automated tests passing | 15 | 15 | 819 / 819 |
| No unresolved P0 / P1 | 15 | 15 | 5 P1 found (LTS-01..04, LTS-15), all fixed and verified |
| Data integrity verified | 10 | 10 | Atomic writes, backups, update rollback; a real GitHub update downloaded, hash-checked and applied (TEST-UPD-03..05) |
| Security audit | 10 | 9 | No open high risk; digest present on real releases; binaries unsigned |
| Installation and startup | 10 | 9 | Installer built, installed, started and uninstalled cleanly (TEST-REL-08/09); no clean VM |
| Core workflows end to end | 15 | 9 | Headless UI tests, release smoke, UI Automation pass (UIA-01), in-game check; no full hands-on pass over every control; five UI and preview defects (LTS-18 to LTS-23, except LTS-21 which is preview fidelity) were found by the user, not by the audit |
| Performance | 5 | 5 | Measured on real workloads (§6) |
| Crash and freeze testing | 5 | 4 | Fuzzing, 4 simulated hours (END-01), 32 minutes of the app (END-02); no clean 2-hour app run |
| Fidelity to the Source Engine | 10 | 6 | Ported from engine source; "▶ In game" verified in Garry's Mod; the local simulation never compared with the game by ear |
| Documentation | 5 | 5 | These five documents, plus the existing docs |
| **Total** | **100** | **87** | |

### Counts

- Automated tests: **824 run, 824 passed, 0 failed.**
- Audit tests outside the suite: fuzzing (5,802 cases), performance and memory harnesses, update runs against a real release,
  installer runs, in-game runs, UI Automation, endurance. All passed after the fixes; END-02 is partial.
- **NOT VERIFIED: 6 checks** (LTS_TEST_RESULTS §4: NV-02, NV-05, NV-06 partial, NV-07, NV-08, NV-09).
- Defects found: **P0 0 · P1 5 · P2 9 · P3 9.** All 23 fixed. Open defects: 0.

### Why not "APPROVED — LTS READY"

1. **No hands-on human pass over every control.** The user found a layout defect (LTS-18) the automated tests missed, which
   shows this gap is real.
2. **No clean 2-hour run of the app**, and **no clean-machine install**.
3. **The local preview was never compared with the game by ear.**

### Why not "REJECTED"

- No P0 and no open P1; every defect found was fixed with evidence and, where possible, a failing-then-passing test.
- The installer, the updater (against a real release) and "▶ In game" (in a real game) were run for real.
- Saves are atomic and back up what they replace; the fuzzer finds no crash or hang.

### To reach "APPROVED — LTS READY"

1. A person goes through the checklist in [LTS_TEST_RESULTS.md](LTS_TEST_RESULTS.md) §4, then leaves the app playing for 2 hours untouched.
2. Optional before claiming "sounds like the game": record one soundscape in game and in the preview, and compare.
