# LTS release audit — Soundscape Tool 1.0.8

Audit date: 2026-12-09. Auditor: Claude Code (automated agent) working in the repository, with the tools available on the
developer's machine. No human tester took part. Everything a person must check by eye or ear is marked **NOT VERIFIED**.

**Verdict: CONDITIONALLY APPROVED — RELEASE CANDIDATE.** See [§8](#8-release-decision).

## 1. Release candidate

| Item | Value |
|---|---|
| Version | 1.0.8 (raised from 1.0.7 by this audit; the four version files agree) |
| Branch | `refactorAPP` |
| Base commit | `d4f68d9` (".gitignore"), above `72fe6b9` (v1.0.7). The audit changes are not committed yet. |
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
| Preview (soundscape system, spatializer, mixers, map acoustics) | **Partially audited** | Tests against the engine source. **Not compared with the running game.** |
| App (UI, settings, autosave, updater, console) | **Partially audited** | 103 headless UI tests, release smoke and relaunch tests, corrupted-config test, updater script run for real. **No hands-on human pass over every control.** No real update against a GitHub release, no installer. |
| Installer (Inno Setup) | **Not audited** | Inno Setup 6 is not installed on the audit machine |
| Clean-machine install | **Not audited** | No clean VM was available |

## 8. Release decision

**CONDITIONALLY APPROVED — RELEASE CANDIDATE**

### Readiness: 79 %

| Criterion | Weight | Score | Basis |
|---|---:|---:|---|
| Critical automated tests passing | 15 | 15 | 815 / 815 |
| No unresolved P0 / P1 | 15 | 15 | 4 P1 found, 4 fixed and verified |
| Data integrity verified | 10 | 9 | Atomic writes, backups and update rollback verified; a real update not run end to end |
| Security audit | 10 | 8 | No open high risk; binaries unsigned; digest presence on real releases not confirmed |
| Installation and startup | 10 | 5 | Portable zip verified; installer and clean-machine install not run |
| Core workflows end to end | 15 | 8 | Headless UI tests plus release smoke; no hands-on human pass over every control |
| Performance | 5 | 5 | Measured on real workloads (§6) |
| Crash and freeze testing | 5 | 4 | Fuzzing and 12 launches; no endurance run of several hours |
| Fidelity to the Source Engine | 10 | 5 | Ported from engine source and tested; never compared with the running game by ear or recording |
| Documentation | 5 | 5 | These five documents, plus the existing docs |
| **Total** | **100** | **79** | |

### Counts

- Automated tests: **815 run, 815 passed, 0 failed.**
- Audit tests run outside the suite: fuzzing (5,802 cases), performance and memory harnesses, 2 update-script runs and 14 release-exe runs. All passed after the fixes.
- **NOT VERIFIED: 9 checks** (LTS_TEST_RESULTS §4).
- Defects found: **P0 0 · P1 4 · P2 5 · P3 5.** All 14 fixed. Open defects: 0. Open limitations: see Known Issues.

### Why not "APPROVED — LTS READY"

1. **The final build is not from a commit yet.** The audit fixes must be committed, and `publish.ps1` (which now refuses a dirty tree) run again, so the shipped binary matches a recorded commit.
2. **The installer was not built or tested** (Inno Setup is missing), and the app was **not installed on a clean machine**.
3. **The updater was not run end to end** against a real GitHub release. It now **refuses** a release without GitHub's SHA-256 digest. Confirm the next release asset shows a `digest` in the API before relying on in-app updates.
4. **No hands-on human pass** over every control, drag and drop from Explorer, resizing, or a session of several hours.
5. **Preview fidelity was never compared with the running game**, by ear or by recording. "Correct" in the audio docs means "matches the engine source".

### Why not "REJECTED"

- No P0 and no open P1.
- Every defect found was fixed with evidence.
- 815 / 815 tests pass.
- The fuzzer finds no crash or hang.
- Saves are atomic and back up what they replace.
- The release build starts, persists its settings and exits cleanly.

### To reach "APPROVED — LTS READY"

1. Commit, then run `./build/publish.ps1 -Version 1.0.8` on the clean tree.
2. Install Inno Setup 6 and build the installer. Install it on a clean Windows VM: start, create a soundscape, save, reopen, uninstall.
3. Publish the release, check that the API shows a `digest` on the portable zip, and update a 1.0.7 install from inside the app.
4. Do a hands-on pass with the checklist in [LTS_TEST_RESULTS.md](LTS_TEST_RESULTS.md) §4, and run the app for at least 2 hours with preview playing.
5. Optional for LTS, required before claiming "plays like the game": record one soundscape in game and in the preview, and compare.
