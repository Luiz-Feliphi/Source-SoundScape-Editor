# LTS maintenance plan — Soundscape Tool 1.0.x

## Support policy

| Item | Policy |
|---|---|
| LTS line | **1.0.x**, once 1.0.8 (or a later 1.0.x) passes the open checks in LTS_RELEASE_AUDIT §8 |
| Support window | Until the .NET 10 runtime goes out of support (**November 2028**), or 12 months after the next LTS line ships, whichever comes first |
| What a 1.0.x release may contain | Bug fixes, security fixes, dependency patch updates, and compatibility fixes for new Source games. No new features, no UI redesign, no file-format changes. |
| Versioning | `MAJOR.MINOR.PATCH`. Every commit that ships raises PATCH, in four places: `SoundscapeTool.App.csproj` `<Version>`, `build/installer.iss`, `build/publish.ps1` (default and example), `README.md`. Features go to 1.1+. |
| Release source | Always a committed, tagged tree. `publish.ps1` refuses uncommitted changes. Tag `v1.0.N` on the commit the zip was built from. |

## Dependency updates

| Kind | When | Rule |
|---|---|---|
| .NET 10 runtime (bundled) | Every monthly Patch Tuesday servicing release | Rebuild and republish when a servicing release has a security fix. The SDK pulls in the latest runtime pack. |
| Security advisory on any package | Within 7 days | Run `dotnet list package --vulnerable --include-transitive` before every release; it must be empty |
| Patch and minor versions (Avalonia 11.3.x, CommunityToolkit 8.4.x) | Each maintenance release | Take them if the full suite passes |
| Major versions (Avalonia 12, NAudio 3) | Not in 1.0.x | Evaluate for 1.1 |
| NLayer (unmaintained) | — | Keep it contained: every MP3 failure becomes `InvalidDataException` (`DamagedInputTests`). Replace it if an advisory appears. |
| Runtime end of life | 6 months before .NET 10 support ends (May 2028) | Plan the move to the next .NET LTS |

## Security patches

1. Reproduce the issue with a test, privately if it can be exploited.
2. Fix it on `main`, then release a PATCH version. Note it in the release notes without exploit details.
3. Updater rules that must stay in place:
   - downloads only from `github.com` over HTTPS;
   - a SHA-256 digest is required and checked;
   - the old install is backed up and restored on failure.

   `UpdateAndNewBadgeTests` guards these rules. Never relax them to "make an update work".
4. Consider code signing (KI-04) for the binaries.

## Regression testing before every release

1. `dotnet test SoundscapeTool.sln -c Release` passes in full (815 or more tests). No skipped tests without a written reason.
2. `dotnet list package --vulnerable --include-transitive` is empty.
3. Run the fuzz harness (the method in LTS_TEST_RESULTS §2) against the decoders, BSP and KV after changing any of them. Turn every new failure into a test in `DamagedInputTests`.
4. Run `./build/publish.ps1 -Version 1.0.N` on a clean tree.
5. Smoke test the zip: start it from an empty folder, then close it; start it again (settings kept); start it with a broken `settings.json` (it starts, `.bad` is kept).
6. Do the hands-on checklist (LTS_TEST_RESULTS §4, NV-05) for the areas the release touched.
7. After publishing: check that the release asset has a `digest`, and update the previous version from inside the app.

Every bug fixed in 1.0.x gets a regression test in the same commit.

## Backup and recovery

| Data | Where | Protection |
|---|---|---|
| Soundscape scripts and manifest | User's files | Atomic save (temporary file, then replace). `.ssp` autosave restores unsaved work after a crash. |
| Exported sounds in `sound/` | Game folder | Atomic write; confirmation before replacing an existing file |
| `settings.json`, `installations.json` | `%APPDATA%\SoundscapeTool` or `data\` | Atomic save; a damaged file is kept as `*.bad` and defaults are used |
| Asset index cache | `cache\` | Disposable; rebuilt when missing or out of date |
| Installation during an update | Install folder | Backed up to the update work folder; restored when the copy fails |
| Crash information | `crash.log` (1 MB, one `.old`) | Ask users for it in bug reports |

Users should keep their mod folders in version control. The editor never writes outside the paths the user chooses,
except its own settings, cache and update folders.

## Issue triage

Severity follows the audit scale:
- **P0** (data loss, security, crash in an essential workflow): fix in a PATCH release within days.
- **P1** (core feature broken): next PATCH release.
- **P2 / P3:** batched into maintenance releases.

Ask for `crash.log`, the version from Help › About, the game, and the soundscape file.
