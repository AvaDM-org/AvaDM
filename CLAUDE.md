# AvaDM

Cross-platform (Linux/Windows, macOS later) open-source download manager in C#/.NET — a modern alternative to XDM/IDM/FDM. Name = **Ava**lonia + **DM**.

## Structure

- `src/AvaDM.Core` — download engine and persistence. `Downloader.cs` is the transfer engine; `DownloadManager.cs` is the UI-agnostic orchestration layer.
- `src/AvaDM.Console` — Terminal.Gui console harness for exercising multiple downloads and their controls during development; predates the Avalonia UI and is kept as a lightweight way to drive the engine directly.
- `src/AvaDM.UI` — Avalonia desktop UI (the primary, user-facing app). Runs on Linux/Windows now; macOS is untested but not expected to need engine-level changes.
- `test/AvaDM.Core.Tests` — xUnit tests for the core engine (`DownloadManagerTests`, `SpeedTrackerTests`).
- `test/AvaDM.UI.Tests` — xUnit tests for UI view-model logic (currently `DownloadColumnsViewModelTests`).

## Current engine

The core targets `net10.0` and exposes a live `DownloadHandle` for each transfer. A `DownloadManager` owns a small SQLite index and delegates transfer work to `Downloader`.

### HTTP transfer mechanism

1. Send `HEAD` and require `Content-Length`; inspect `Accept-Ranges: bytes`.
2. For range-capable servers, split the file into concurrent ranges (five by default, configurable through `DownloadSettings` or `DownloadOptions`).
3. Pre-allocate `<destination>.avadm`, open one shared handle with `File.OpenHandle`, and write each response with `RandomAccess.WriteAsync` at explicit offsets. This avoids a shared `FileStream` cursor and permits non-overlapping chunk tasks to write safely.
4. Send each range request with `HttpCompletionOption.ResponseHeadersRead` and stream response bytes directly to disk.
5. If the server does not support ranges, fall back to one sequential whole-file request. This path is not resumable.
6. On success, truncate the footer and move the working file to the final destination. Failed, cancelled, or paused work retains the `.avadm` working file.

### Pause, resume, retry, and throttling

- `DownloadHandle.Pause()`/`Resume()` use a cooperative async pause gate shared by all chunk tasks.
- The `.avadm` file contains a binary footer with the source URI, total size, chunk ranges, statuses, and byte counts. The footer is checkpointed about every five seconds and once more when a run stops.
- A later process can resume by adding the same URL and destination with `--resume` (or the equivalent `ConflictResolution.Resume`). The footer is checked against the fresh URL/size and file length; missing, corrupt, stale, or mismatched data causes a safe fresh start rather than an exception. A completed indexed download is not resumed.
- Polly retries transient connection errors, I/O errors, inactivity timeouts, HTTP 408/429/5xx responses, with exponential backoff and jitter. Defaults to five retries; configurable via `DownloadSettings.DefaultMaxRetryAttempts` and `DefaultRetryBaseDelay`. The resilience pipeline (`ChunkResiliencePipelineFactory`) is retry-only - no fixed per-execution timeout - and is built fresh per download from current settings, so changes take effect on the next download started.
- Timeouts are stall-based, not attempt-duration-based: `Downloader`'s `SendWithStallWatchdogAsync`/`ReadWithStallWatchdogAsync` wrap the connect/headers phase and every body read in a `CancellationTokenSource` that's reset (`CancelAfter`) on every byte received, converting only genuine inactivity - never outer cancellation - into `TimeoutRejectedException` for Polly to retry. `DownloadSettings.DefaultInactivityTimeout` (default 30s) is how long an attempt can go without receiving anything, not a cap on its total duration - a slow-but-steady transfer runs as long as it takes. This matters most for a non-resumable whole-file download (no `Content-Length`, or no Range support): a retry there always restarts from byte 0, so a flat attempt-duration timeout shorter than the real transfer time would make it fail identically forever instead of ever completing. `DownloadManager`'s auto-retry (`DefaultAutoRetryAttempts`) doesn't fully help a repeatedly-failing whole-file download either - unlike a ranged chunk's footer-based resume, each automatic retry there is also a full restart from byte 0.
- A per-download token-bucket speed limiter is shared by all of that download's chunks, so a limit applies to aggregate throughput rather than once per chunk. It can be changed while running.

### Queues and schedules

Plan, decisions and work log: `docs/redesign-v2/core-queues-scheduler.md` (issue #44). Core only so far - no UI for queues yet (the Scheduler screen comes with the UI redesign), and the console harness has no queue commands yet.

- **Model** — `QueueRecord` in a `Queues` table (schema `PRAGMA user_version` 3; a `<db>.bak-v<old>` backup is written before migrating an existing database); every download has a `QueueId`. The "Main queue" (`QueueRecord.MainQueueId`) is always on, has no schedule and can't be deleted; downloads with no explicit queue go there. `QueueOrder` is per queue.
- **Admission** (`DownloadManager.CanStart`, under `_admissionLock`) — a download starts only if the global cap (`DefaultMaxConcurrentDownloads`) has room, its queue is enabled and open, and the queue's own `MaxConcurrent` has room. Across queues the priority is start-now requests, then queue list order, then position in the queue. `AddDownloadAsync(..., queueId, startNow)`/`StartNowAsync` bypass the queue's cap and open/enabled state but never the global cap. A queue has no speed limit of its own (only per-download and global).
- **Schedules** — `QueueSchedule` is pure local-time recurrence (repeat days, start, optional stop; overnight windows; DST gaps shift later, overlaps use the first occurrence). `DownloadManager.StartScheduling()` (called at launch by the app and the console) runs a loop that calls the public, level-triggered `EvaluateSchedulesAsync()` at the next open/close or at least every minute, so sleep and clock jumps self-correct; a UI should also call it after a system resume. At the stop time, or when a queue is disabled, its running downloads go back to the queue (progress kept; start-now downloads exempt). With no stop time a queue opens at its start time on each repeat day and closes once it has nothing left. Launching inside a window starts waiting downloads late; a window missed while closed is skipped.
- **Queue finished** — `DownloadManager.QueueFinished` (args carry the `QueueRecord`, so the host reads `WhenFinished`) fires once when a download of a queue ends and nothing of it is Running/Pending or Queued in an open queue (completed/failed/cancelled/paused don't block; a failed download waits for auto-retries). Run-based: an idle queue never fires. Pausing doesn't trigger a check; a stop-time requeue does. Core only raises it; the host runs the countdown and OS action.
- **Run-once queues** — `QueueRecord.RunOnceDate` (+ start, optional stop; schema version 2) is a queue with a single dated run; it replaces the old per-download `Scheduled` state (`DownloadState.Scheduled` is a retired raw value, migrated to Queued). `ScheduleDownloadAsync` creates one per call (named `Scheduled: <file>`) and adds the download to it; `EvaluateSchedulesAsync` deletes it once its run has passed and nothing in it is unfinished (finished downloads move to Main). The UI shows them in a "One-time" group (Scheduler, later).
- **Deleting a queue** — `DeleteQueueAsync(id, QueueDeleteMode)`: move downloads to Main (default), remove them from the list, or remove them and delete their files.
- **Not done yet** — the Quit/Shut down/Sleep action with its countdown (host/UI side of B4), console commands (B6, not needed for now), and all UI (B7).

### Persistence and conflict handling

- SQLite stores one record per `(Uri, DestinationPath)` in the platform data directory by default (`%LocalAppData%/AvaDM/avadm.db` on Windows and the corresponding .NET local-application-data directory elsewhere). The path is configurable with `DownloadSettings.RepositoryPath`.
- `DownloadManager` updates aggregate progress periodically and always records the terminal state. It supports multiple independent active handles, but does not yet automatically rehydrate/start persisted downloads on application startup.
- Each row also records `StartedAtUtc` (last start/resume), `CompletedAtUtc`, `ConnectionCount` (chunks of the final run) and `ActiveMilliseconds` (schema version 3; plan and decisions in `docs/redesign-v2/core-finish-time-persistence.md`, issue #58). `DownloadHandle.ActiveTime` counts only time spent Running; each run's value is added to the row when it ends, so `DownloadRecord.Took` is summed active transfer time across resumes and `AverageSpeedBytesPerSecond` derives from it. A resume keeps it, an overwrite resets it; rows completed by older builds have no finish time and both are null. Core only - the detail panel UI is not built yet.
- Adding an existing `(URL, destination)` without a resolution is rejected with a conflict. Callers must explicitly choose resume, overwrite, or a different destination (`--resume`, `--overwrite`, or `--rename <path>`).

### Public UI-facing surface

`DownloadHandle` provides:

- aggregate state (`Pending`, `Running`, `Paused`, `Completed`, `Failed`, `Cancelled`), bytes, total size, average speed, destination, and completion task;
- per-chunk snapshots (`ChunkProgress`) and `ProgressChanged`, `ChunksChanged`, and informational `LogMessage` events;
- `Pause`, `Resume`, `Cancel`, and `SetSpeedLimit` controls.

`DownloadManager` provides conflict checking/resolution, starting downloads, persisted records, and lookup of a live handle for downloads in the current process.

## Desktop UI (AvaDM.UI)

Avalonia 12 + CommunityToolkit.Mvvm. No DI container — `App.axaml.cs` hand-wires the object graph (settings, `HttpClient`, `DownloadManager`, view models) once in `OnFrameworkInitializationCompleted`, mirroring `AvaDM.Console/Program.cs`'s style. `MainWindow` has no persistent nav chrome: `MainWindowViewModel` swaps a single `ContentControl` between the two page view models, each carrying its own way back/forward.

- **Downloads page** (`DownloadListViewModel`/`DownloadRowViewModel`) — a file-explorer-style table (redesigned in issue #19; sketch in `docs/redesign/`). Two toolbar bars: bar 1 has a debounced text search, an advanced-add `+` button, a quick-add link box (clipboard-paste icon inside, start button after — reuses `AddDownloadViewModel`'s submit, so a bad URL or a conflict opens the advanced dialog), a selection trash icon, and the settings gear (the advanced-add dialog also has "Import list from clipboard/file" buttons that open `BulkImportViewModel`: one link per line via `BulkImportParser`, per-link checkboxes, one shared editable save folder, each ticked link added through `DownloadManager.AddDownloadAsync` so the queue decides what starts); bar 2 is the column header. Columns (`DownloadColumnsViewModel`/`DownloadColumnViewModel`, `DownloadColumnId`): Name pinned, plus optional Type/Size/Created/Speed/Progress %/Progress size/Status — show/hide + reorder via header right-click or drag, resize via an edge grip, sort by clicking a header. Column order/visibility/sort persist as JSON under `UiPreferencesRepository.DownloadListLayoutKey`; widths don't. Rows are full-bleed, multi-selectable (click/Ctrl/Shift/checkbox/select-all → `SelectedDownloads`); the trash icon or Delete removes the whole selection via `BulkRemoveConfirmationViewModel` (lists the names, one "delete files" toggle). Each row: a fixed-width strip of the 5 action icons (pause/resume/cancel/open-folder/remove) after the name/path, the aggregate progress bar (a `SegmentedProgressBar` — one uneven-fill segment per connection; **no row expansion any more**) for active rows only, and one `DownloadCellViewModel` per visible column. Right-click a row for open file / open folder / copy link / remove-selection. A row with no live handle for this process shows as a derived **Interrupted** status; downloads are not yet auto-resumed on startup, see Roadmap. Cancel/Remove/bulk-remove go through confirmation overlays; non-terminal `DownloadHandle.LogMessage` events surface as toasts. A 1-second reconciliation poll keeps the list in sync with downloads started/finished elsewhere.
- **Settings page** (`SettingsViewModel`) — staged edits over the shared `DownloadSettings` (download dir, connection count — "Connections per download", still `DefaultChunkCount` in code — retries, speed limit, repository path), plus UI-only preferences: appearance (dark/light), window-closing behavior (minimize to tray vs. close), completed-item double-click action, start-with-system (autostart), and a log-folder shortcut.
- **Tray icon** (`TrayIconService`) — click to show/hide the main window; native context menu lists in-progress downloads with live progress text and inline pause/resume, plus Exit. When "minimize to tray" is enabled, closing the main window hides it instead of exiting; the tray menu's own Exit always does a real shutdown.
- **Preferences persistence** (`UiPreferencesRepository`) — a small Dapper/`Microsoft.Data.Sqlite` key-value table in the *same* SQLite file as the download index, for UI-only prefs (theme, close-to-tray, double-click action). Start-with-system is the one exception: it isn't mirrored here, because the actual source of truth is the OS's own autostart entry (see below).
- **Autostart** (`AutoStartService`) — enables/disables login autostart via each OS's native mechanism directly (Windows `HKCU\...\Run` registry value, Linux `~/.config/autostart/*.desktop`, macOS `~/Library/LaunchAgents/*.plist`), reading that entry back live rather than trusting a cached flag. The registered launch command passes `--minimized`; `App.axaml.cs` hides the main window immediately after it opens when that flag is present, so a login-triggered launch starts hidden in the tray. `Program.cs` also handles a headless `--unregister-autostart` flag used by the Windows uninstaller (see Packaging below) to clear the Run entry on uninstall. The path it writes comes from `AppPaths.LaunchExecutablePath`, **not** `Environment.ProcessPath` — under an AppImage the latter is inside the throwaway `/tmp/.mount_*` FUSE mount, so an entry built from it fails at the next login with "Could not find the program …"; `AppPaths` returns the `APPIMAGE` file instead (same reason `UpdateService` does). Both this and the desktop shortcut expose `RefreshIfStale()`, called once from `App.axaml.cs` at startup: if an *already-enabled* entry doesn't match what this build would write (moved portable build, new AppImage location, an entry written by an older build with the mount-path bug), it's rewritten in place. It never creates an entry the user didn't ask for.
- **Linux desktop shortcut** (`DesktopShortcutService`) — separate from `AutoStartService`: writes/removes `~/.local/share/applications/avadm.desktop` (a normal, non-`--minimized` launch) so AvaDM shows up in the applications menu. Only relevant for the plain tar.gz portable Linux build; the `.deb` and AppImage packages install their own equivalent entry at package-install/integration time. Exposed as a Linux-only "Desktop Shortcut" card in Settings. Same `AppPaths` rules as autostart for `Exec=`, and `Icon=` points at a copy of the bundled logo installed to `$XDG_DATA_HOME/icons/hicolor/256x256/apps/avadm.png` (the icon shipped next to the executable is inside the AppImage mount, so it would go stale exactly like the exec path).
- **Auto-update** (`UpdateService`, `UpdateChannelDetector`) — checks `GET /repos/AvaDM-org/AvaDM/releases/latest` (silently on startup if Settings > Updates > "Check Automatically" is on, the default; always on demand via "Check for Updates") and, when the running build is older, offers to apply it. The card also shows the running build's version (`UpdateService.CurrentVersionDisplay`, the same normalized value the update comparison uses) - a self-update changes nothing else visible about the install, and release assets keep their download-time filename, so an AppImage/portable file on disk still carries the version it was *first* downloaded as. Always a *full* replacement of the previous build, never a binary diff. `UpdateChannelDetector` identifies which of release.yml's six distribution formats produced the running build (Windows: an Inno Setup uninstall registry key at a fixed AppId vs. its absence, checked in **both** HKCU and HKLM since only the hive distinguishes a per-user install from a Program Files one; Linux: the `APPIMAGE` env var, then a dpkg file-list check, then portable tar.gz as the fallback; macOS: always the one `.dmg` channel) purely from OS-native signals - release.yml doesn't need to know anything about this. For channels AvaDM's process fully owns its install location (both Windows channels, Linux portable, AppImage), `UpdateService` downloads the matching asset, verifies it against the release's `SHA256SUMS.txt`, and replaces files in place - same-directory atomic renames on Linux/AppImage (safe even while the old file is still open/running), a generated wait-then-`robocopy` PowerShell script on Windows portable (Windows won't let a running exe be overwritten directly), and a silent re-run of the Inno installer - then relaunches and exits. Three details are load-bearing and easy to regress:
    - **The AppImage's real path is `APPIMAGE`, not `Environment.ProcessPath`** — the latter points inside the read-only FUSE mount the AppImage runtime unpacks itself into, so writing there fails with `Read-only file system`.
    - **The relaunch must wait for this process to exit** before starting the new build (a detached `sh` waiter on Linux, `Wait-Process` in the Windows portable script). `SingleInstanceService` holds an exclusive lock for the whole process lifetime, so a replacement started too early loses that lock, treats itself as a duplicate launch, and exits — leaving nothing running once the old process then exits too.
    - **The Windows installer channel needs a relaunch handshake and an explicit privilege flag.** setup.iss's normal `[Run]` launch entry carries `skipifsilent` and so never fires on a silent update; a second `[Run]` entry gated on `/AVADMRELAUNCH=1` (passed by `UpdateService`, `runasoriginaluser` so an elevated update doesn't relaunch AvaDM as admin) covers that. And because `PrivilegesRequired=lowest` means Setup never elevates on its own, `UpdateService` passes `/ALLUSERS` for a per-machine install and `/CURRENTUSER` otherwise. Because the update never touches anything outside that install directory, and `DownloadSettings.RepositoryPath`'s database lives in the OS's per-user app-data directory instead (see below), an update can't lose downloads, history, or settings. For channels it doesn't own (the `.deb`, dpkg-tracked; the `.dmg`'s drag-installed `.app`), it defers to that platform's own update convention instead of mutating files outside its control - opening the package manager/release page for the `.deb`, or downloading and mounting the new `.dmg` in Finder for a manual drag-to-Applications.
- **Crash handling** — `AppLogging` (Serilog rolling file log, see `LogDirectoryHint`/`OpenLogFolderCommand` in Settings) and `CrashReporter` (opens a pre-filled GitHub "new issue" page and reveals the log file) are wired as global exception handlers in `Program.cs` (`AppDomain`/`TaskScheduler`) and `App.axaml.cs` (`Dispatcher.UIThread.UnhandledException`).

## UI work

Before changing any view, style, control or theme, read DESIGN.md.
Use only the tokens, control styles and layout metrics it defines. Never hard-code colors, font sizes,
spacing or corner radii in AXAML; reference resource keys. Check every UI change in both built-in themes
and with the glass effect off. If DESIGN.md does not cover a case, extend it in the same commit.


## Console harness

The console app uses Terminal.Gui 2.x rather than the old hand-rolled cursor-positioning panel. It displays aggregate and per-chunk progress, logs, and an interactive command field. Supported commands include:

- `start <url> [destPath] [chunkCount] [--resume|--overwrite|--rename <path>]`
- `pause <id>`, `resume <id>`, `cancel <id>`
- `speed <id> <bytesPerSec|off>`
- `setpath <dir>`, `status [id]`, and `quit`/`exit`

## Packaging & CI

- `.github/workflows/release.yml` — the only workflow, by design (free-tier Actions minutes are limited, so there's no separate build-on-every-push CI). Fires only on version tags (`vX.Y.Z`). Builds all platforms in parallel and publishes a **draft** GitHub Release with every artifact attached (`gh release create ... --draft`); nothing is published live without a human clicking publish. Cut a release with `git tag vX.Y.Z && git push origin vX.Y.Z`.
  - **Windows** — self-contained single-file `win-x64` publish. Two artifacts: a portable zip of the publish output, and an installer built by **Inno Setup** (`packaging/windows/setup.iss`, installed via `choco install innosetup` on the runner — not preinstalled on current `windows-latest` images). The installer lets the user pick the install directory (`PrivilegesRequired=lowest` + default dir page, no forced admin/Program Files) and has an unchecked "create a desktop shortcut" task; its `[UninstallRun]` invokes the installed exe with `--unregister-autostart` before removing files, so uninstalling also clears any `HKCU\...\Run` entry `AutoStartService` wrote.
  - **Linux** — self-contained single-file `linux-x64` publish, packaged three ways: a portable tar.gz, an AppImage (`packaging/linux/avadm.desktop.template` + the published output as the AppDir, built with `appimagetool`), and a `.deb` (`packaging/linux/debian/` control template + postinst/postrm that refresh the desktop/icon caches, built with `dpkg-deb`).
  - **macOS** — self-contained single-file publish for both `osx-x64` and `osx-arm64` (two separate builds, not a universal binary), wrapped into a minimal `.app` bundle (`packaging/macos/Info.plist.template`, using the `avadm-logo.icns` asset) and then a `.dmg` via `hdiutil`. Unsigned/not notarized by default (no Apple Developer account yet) — users need to right-click → Open the first time to bypass Gatekeeper.
  - `AvaDM.UI.csproj` sets `InvariantGlobalization=true` so self-contained builds don't need the system's `libicu` (version-fragile across Linux distros, and AppImage has no apt to pull it from); the UI has no localized text yet, so the only user-visible effect is number/date formatting always using invariant (roughly en-US-like) conventions rather than the OS locale's.
  - The `publish-release` job also generates `SHA256SUMS.txt` over every artifact and publishes it alongside them - `UpdateService` (see Desktop UI above) downloads and checks it before applying a self-update.

## Roadmap (not yet implemented — don't assume these exist)

- Automatic startup recovery/rehydration of persisted downloads (currently they show as "Interrupted" until manually restarted) and a first-class persisted queue.
- Retry-with-resume within a partially written chunk, dynamic chunk tuning, ETag/Last-Modified revalidation, and richer server/protocol support.
- Code signing: Windows installer/exe signing (needs a code-signing cert) and macOS notarization (needs a paid Apple Developer account) — both currently ship unsigned.
- Automated end-to-end coverage for network failures, disk errors, malformed resume data, and application restart scenarios — `test/AvaDM.Core.Tests` currently covers `DownloadManager` and `SpeedTracker` at a narrower scope.

## Working an issue in AvaDM-org/AvaDM

**Never develop on `master`.** All work happens on a branch and lands through a PR — no direct commits to `master`, ever, even for a one-line fix.

**When unsure, don't decide.** If a design choice, a naming call, an API shape, or the scope of a change is ambiguous, research it and ask the user. Don't guess and move on.

**Everything gets an issue first.** Before any code change — bug, feature, refactor, doc fix, chore — open a GitHub issue in `AvaDM-org/AvaDM` with `gh issue create` so there's a tracked record. Use a label that fits (`bug`, `enhancement`, `documentation`, …). The issue comes before the branch; the branch and PR both reference it.

1. Open the issue (see above), then branch off up-to-date `master` as `<type>/<issue-number>-<short-slug>` (e.g. `fix/10-download-bar-jitter`), `<type>` matching the commit prefix below.
2. Develop and test on that branch. Commit with Conventional Commits (`fix(core): ...`, `feat(ui): ...`, `test(core): ...`), **one small commit per logical step** — never a single big catch-all commit. Build and run the tests before each commit. Add the change to `CHANGELOG.md` under the current next-release section (see below).
3. Open a PR against `master` with `gh pr create`, referencing the issue (e.g. "Fixes #10").
4. **Wait for the user to test.** Do not tag, or merge on your own initiative. The user tests the branch and tells you when it's good and whether to merge.
5. Once the user confirms, `git push` any final commits, merge the PR into `master` (the user merges via the GitHub UI unless they explicitly ask this session to merge), then fast-forward local `master`: `git fetch && git checkout master && git merge --ff-only origin/master`.

### Changelog and releasing

- A release usually bundles **several merged PRs**. The changelog section for the next release is opened as `## [X.Y.Z] - Unreleased` as soon as the first change since the last tag lands, and every PR after that adds its entry there. Ask the user for the target version when opening the section if it isn't obvious.
- Merging a PR **never** triggers a release — `release.yml` only fires on a `vX.Y.Z` tag push.
- **Only when the user explicitly asks to cut the release:** open a tiny `chore/release-X.Y.Z` branch that swaps that section's `Unreleased` for the date, PR it, merge it, fast-forward `master`, then `git tag vX.Y.Z && git push origin vX.Y.Z` on that merged commit. The tag must point at a commit already on `master` that contains its own dated changelog section, or the release build fails.

## Notes

- Target platforms: Linux (Fedora) primary, Windows primary, macOS secondary via Avalonia.
- Full design doc: `docs/AvaDM-project-description.md`.
