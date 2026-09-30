# Core track A: global speed limit (plan only, not started)

Status: **in progress** (issue #40, PR 1-2: core + console; UI later). Needed by: the status-bar "Speed limit" chip (DESIGN.md section 4) and queue speed limits (track B).
Owner intent: a global limit alongside the per-download one, per-download takes precedence over global.

## Current state (audit, `src/AvaDM.Core`)
- `SpeedLimiter` (SpeedLimiter.cs, internal): token bucket, 1 s cap, `SetLimit` resets tokens to 0. One per `DownloadHandle` (DownloadHandle.cs:98), shared by all chunk tasks; waited on at Downloader.cs:517, 594, 671.
- Per-download limit: `DownloadOptions.InitialSpeedLimitBytesPerSecond`, merged with `DownloadSettings.DefaultSpeedLimitBytesPerSecond` at start only (Downloader.cs:46), live via `DownloadHandle.SetSpeedLimit` (:162). UI row flyout calls it directly (DownloadRowViewModel.cs:596). Console: `speed <id>`.
- Resumed/queued downloads restart with `options: null`, so they get the default, not the user's per-row value (and `_queuedOptions` is in memory only). This is a pre-existing gap that matters here.
- No tests for `SpeedLimiter` or `SetSpeedLimit`.
- Units: bytes/s (`long?`, null = off); UI edits MB/s, 1 MB = 1,048,576 B.

## Decisions needed from the owner (do not guess)
1. **Precedence meaning.**
   - (a) *Override*: a download with its own limit ignores the global bucket; only downloads without one are throttled by it. Global can then not bound total bandwidth.
   - (b) *Both apply (min)*: the per-download limit is a cap inside the global cap; global always bounds total throughput. "Precedence" is then only a tie-break.
2. Does `DownloadSettings.DefaultSpeedLimitBytesPerSecond` (today a per-download default applied at start) stay, become the global limit, or go away? Migration of the stored `Settings.SpeedLimitBytesPerSecond` value depends on this.
3. Is the global limit persisted and applied live to running downloads (assumed yes), and does the status-bar chip edit it?
4. Fairness between downloads sharing the global bucket: simple first-come token waiting is assumed; fair sharing only if needed.
5. **Status-bar "Speed limit" chip** (redesign): assumed to show the global limit ("Off" or e.g. "5 MB/s") and open an editor for it. Confirm.
6. Settings > Downloads "Limit speed" row: is it the global limit (assumed) or the per-download default?

Answers (owner, 2026-09-30):
1. **(b) Both apply (min).** Per-download is a cap inside the global cap.
2. `DefaultSpeedLimitBytesPerSecond` **becomes the global limit**; the stored `Settings.SpeedLimitBytesPerSecond` key is reinterpreted as global. The merge into per-download options at start (Downloader.cs:46) is removed.
3-6. Plan assumptions accepted: persisted and live; chip and Settings row edit the same value; first-come fairness.

Extra finding: `SpeedLimiter` caps the bucket at 1 s of tokens, so a read larger than the limit can never acquire and loops forever. Fix: clamp a request to bucket capacity.

## Proposed design (pending answers above)
- Manager-owned global `SpeedLimiter`, passed into `Downloader.StartDownload` / `DownloadHandle`; `DownloadManager.SetGlobalSpeedLimit(long?)` + getter + change event for the UI.
- At the three wait sites: wait on the per-download bucket, then (per decision 1) on the global bucket. Avoid consuming tokens from one bucket while blocked on the other (acquire in a fixed order, consider a combined `WaitForTokensAsync` that takes the min delay).
- Persist in the UI-side `DownloadSettingsStore` (core has no persisted settings) under a new `Settings.GlobalSpeedLimitBytesPerSecond` key; `null` = off.
- Fix the related gap: per-download limit chosen by the user survives queueing/resume/restart (persist it with the download, see track B schema changes).
- Check the bucket for reads larger than one second of tokens (audit flagged a possible no-consume path) and reset-to-zero on `SetLimit`.

## Tasks
- [x] A0 issue (enhancement) + owner answers to decisions 1-4
- [x] A1 tests first: `SpeedLimiter` unit tests (rate, live change, large reads), two-bucket precedence tests
- [x] A2 global limiter in core + manager API + event
- [x] A3 persist setting; migrate the old default-limit setting per decision 2
- [x] A4 persist per-download limit across queue/resume/restart (issue #42: nullable `SpeedLimitBytesPerSecond` column on `Downloads`; connections-per-download deliberately stays a global setting)
- [x] A5 console `globalspeed <bytesPerSec|off>` command
- [ ] A6 UI (belongs to redesign Stage 2 status-bar chip and Stage 4 Settings > Downloads "Limit speed")
