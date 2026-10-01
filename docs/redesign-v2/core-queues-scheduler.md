# Core track B: named queues + recurring scheduler (core done, UI pending)

Status: **in progress** (tracking issue #44; all decisions answered below). The core is implemented and merged to `master`: B1-B4 (see "Work log"). Left: B7 (the UI, including the finished-queue countdown and OS actions) and B6 (console commands, not needed for now). No UI yet, by design: the owner will test through the UI redesign. Owner wants the UX of the Scheduler board (`docs/design-files/scheduler-*.png`, DESIGN.md section 9 "Scheduler"). The sections "Current state" and "Gaps to close in core" below are the pre-implementation audit, kept for history; the work log and as-built notes are the truth.

## Target (from the mockup)
- Scheduler window: queue list on the left (name, summary like "Mon-Fri · 01:00 to 07:00", on/off switch, "Default" badge on Main queue, "New queue"), editor on the right, "Delete queue".
- Per queue: name; repeat days (chips + Every day / Weekdays / Weekends); start time; stop time ("Downloads still running at 07:00 pause and continue at the next run"); simultaneous downloads; ~~optional speed limit~~ (dropped, see answer 9); when the queue finishes: do nothing / quit AvaDM / shut down; "Next run: Wed, Sep 30 at 01:00 · 3 downloads waiting".
- Add download: "Add to queue" with queue picker, next run time and "Manage queues…" (DESIGN.md section 5).

## Current state (audit, `src/AvaDM.Core`)
- `DownloadState` (persisted as raw int, append only): Pending, Running, Paused, Completed, Failed, Cancelled, Queued, QueuedPaused, Scheduled.
- One queue = rows with `State == Queued`, ordered by global `Downloads.QueueOrder`. No queue id anywhere.
- Admission: single `_admissionLock` + `DefaultMaxConcurrentDownloads` (default 10) vs `RunningHandleCount()`; `TryStartHandleAsync` (DownloadManager.cs:356-378), `AdmitQueuedDownloadsAsync` (:390-433), `EnforceConcurrencyLimitAsync` (:451-503).
- Per-download schedule: `ScheduleDownloadAsync` writes a `Scheduled` row (`ScheduledStartAtUtc`), `DownloadScheduler` runs one capped `Task.Delay` loop per id (injectable `TimeProvider`), on due promotes Scheduled -> Queued and runs admission. Re-armed lazily on the first manager call after startup; past-due fires immediately. Nothing runs while the process is not running (tray keeps it alive when close-to-tray is on).
- Core is UTC-only; the UI converts local -> UTC once at add time.
- Schema: `Downloads` table plus idempotent `MigrateXColumnAsync` ALTERs via `pragma_table_info`; no `user_version`, no transactions. `DownloadRecord` mapped from `SELECT *` into a private row type.
- Queued/scheduled `DownloadOptions` are in memory only (lost on restart).
- Tests: DownloadManagerTests (queue, pause-frees-slot, enforce limit, schedule, rehydration, reorder), DownloadSchedulerTests (fake TimeProvider).
- Known hazards: the three races in memory note "download-queue-feature" (register handle under the admission lock; persist Running before creating the handle; await `_pendingFinalizations` before writing a different state over a stopped handle). Reorder is two non-atomic UPDATEs outside the lock. Fire-and-forget `_ = AdmitQueuedDownloadsAsync()` swallows errors. `GetAllAsync` orders by CreatedAt. No "queue finished" event.

## Gaps to close in core
1. `Queues` table (id, name, enabled, is_default, days mask, start time, stop time, max concurrent, when-finished action, created order) + `Downloads.QueueId`; `PRAGMA user_version` migration with a default "Main queue" backfill of all existing rows.
2. Order-within-queue (`QueueOrder` scoped per queue) and a move-between-queues operation.
3. Per-queue admission (limit and lock per queue, or global cap + per-queue cap; see questions), with `_activeHandles` knowing each handle's queue.
4. Recurrence engine in **local time** with `TimeZoneInfo` and DST handling; one process-wide wake loop computing next open/close per queue; survive wall-clock jumps and sleep/resume (not one long `Task.Delay`).
5. Queue open/close semantics (stop time: pause running downloads in that queue and return them to the queue for the next run, following the `_pendingFinalizations` rule).
6. Queue finished event -> when-finished action; quit/shutdown executed by the UI/host through a callback (core must not shut the machine down itself).
7. Persisted per-download options (no per-queue speed limit, see answer 9).
8. Eager initialization: the scheduler must start at app launch, not on the first manager call.
9. Decide the fate of the one-shot per-download `Scheduled` state.

## Decisions needed from the owner (do not guess)
1. **One-shot "Schedule for later"** (date/time picker today): keep alongside queues, fold into queues (a queue with no repeat days = run once?), or remove? Affects the Add download dialog.
2. **Concurrency model:** is "Simultaneous downloads" per queue only (a global cap then is the sum), or is there also a global cap (Settings > Downloads, today default 10, and design default 1)? Can several queues run at the same time?
3. **The Main queue:** always on, no schedule (runs whenever a slot is free), not deletable, receives "Start now" downloads? Is "Start now" outside any queue?
4. **What "Add to queue" does when the queue is closed** (off-schedule): downloads wait until next run. What does a manually started "Start now" inside a closed queue do?
5. **Stop time behavior:** confirm design text: running downloads pause at stop time and continue at next run. Do they free slots for other open queues?
6. **When-finished action:** scope (queue became empty vs every item completed or failed), and whether shutdown is offered on all three OSes (Linux `systemctl poweroff`, Windows `shutdown`, macOS) with a cancellable countdown.
7. **Process lifetime:** recurrence only works while AvaDM is running. Acceptable (tray keeps it alive), or should the app offer an OS-level wake/autostart hint in the Scheduler UI?
8. **Missed runs:** if the app was closed at the start time, run late on next launch within the window, or skip?
9. **Per-queue settings overlap:** queue speed limit vs global vs per-download (depends on track A decision 1).
10. **Sort order within a queue and cross-queue moves** in the UI (context menu "Move to queue" is assumed; drag and drop is not).

## Work log (resume here)

All merged to `master` on 2026-10-01 (PRs #45, #47, #49, #51, #53, #55, in that order). Merged branches are kept on the remote:

| Step | Issue | PR | Branch |
|---|---|---|---|
| B0 decisions doc | #44 | #45 | `docs/44-queues-scheduler-decisions` |
| B1 data model | #46 | #47 | `feat/46-queues-schema` |
| B2 per-queue admission | #48 | #49 | `feat/48-per-queue-admission` |
| B3a recurrence + open/close | #50 | #51 | `feat/50-queue-schedule` |
| B4 queue-finished event (core) | #52 | #53 | `feat/52-queue-finished-event` |
| B3b run-once queues | #54 | #55 | `feat/54-run-once-queues` |

- [x] B0 issue + owner answers (all of 1-14 answered above)
- [x] B1 `Queues` table, `Downloads.QueueId`, `PRAGMA user_version` = 1 migration (transactional, `VACUUM INTO` backup `<db>.bak-v0` first), queue CRUD. Persisted per-download options turned out to be done already in #42 (speed limit); `ChunkCount` stays a global setting.
- [x] B2 admission = global cap + queue cap + queue enabled/open; priority start-now, then queue list order, then position; `MoveToQueueAsync`, `StartNowAsync`, queue create/update/delete (delete modes: move to Main / remove from list / remove and delete files); per-queue `QueueOrder`; atomic reorder under the admission lock.
- [x] B3a `QueueSchedule` (pure local-time recurrence, DST) + `DownloadManager.StartScheduling()` loop and public `EvaluateSchedulesAsync()`; stop time / disable requeues running downloads (start-now exempt); no-stop-time queues close when out of work; late start inside a window, passed windows skipped. Scheduling is started at launch in `App.axaml.cs` and the console `Program.cs`.
- [x] B3b (#54) `Scheduled` folded into run-once queues (decisions in answer 11 below): `QueueRecord.RunOnceDate` (schema v2, `<db>.bak-v1` backup), `ScheduleDownloadAsync` = create a run-once queue + `AddDownloadAsync` into it, `DownloadScheduler`/`CancelScheduledDownloadAsync`/`Downloads.ScheduledStartAtUtc` use removed (`DownloadState.Scheduled` stays as a retired raw value, migrated to Queued). The Add dialog still calls `ScheduleDownloadAsync`; UI status wording for these rows waits for B7.
- [x] B4 (core, #52) `DownloadManager.QueueFinished` event. Semantics (owner, 2026-10-01): run-based (a download of the queue started since the last event; an idle queue never fires); only Running/Pending downloads and Queued ones in an open queue hold it back (Completed, Failed and Cancelled don't, nor Paused ones); a Failed download waits for its auto-retries; the Main queue behaves like any other; stop-time/cap requeues are not a download ending, but a stop-time requeue re-checks the queue. Still for the UI/host (B7): the cancellable countdown (Settings, default 1 minute) and the OS commands below (answer 14).
- [x] ~~B5 Per-queue speed limit~~ dropped (answer 9)
- [ ] B6 console commands (`queue add/list/delete/update`, `start-now`, `move`) so the core can be driven without the UI. Owner 2026-10-01: not needed for now.
- [ ] B7 UI: Scheduler window, Add download Start now / Schedule / Add to queue, status wording (answer 12), queue column and "Move to queue" menu item (redesign stages 2-3). Call `EvaluateSchedulesAsync()` after a system resume.

### As-built notes worth knowing
- Main queue id is the fixed `QueueRecord.MainQueueId` (`00000000-0000-0000-0000-000000000001`); always enabled, no schedule, not deletable (enforced in the repository).
- `DownloadHandle`s are mapped to their queue in `_handleQueues`, written before the handle enters `_activeHandles` and removed with it, all under `_admissionLock`. The three races in memory note "download-queue-feature" are still guarded (register under the lock, persist `Running` before creating the handle, await `_pendingFinalizations` before writing another state); `RequeueRunningAsync` is the shared "stop and put back" helper.
- A running download moved into a full queue keeps running and may exceed that queue's cap until something finishes. "Start now" requests are in memory only.
- Schedules are level-triggered: state is recomputed from the clock on every wake (at most every minute), so sleep and clock jumps self-correct. Tests drive it with `FakeTimeProvider` and call `EvaluateSchedulesAsync()` directly.
- Running tests: `dotnet test` does not work under the .NET 10 SDK here; use `dotnet run --project test/AvaDM.Core.Tests` (and `test/AvaDM.UI.Tests`). Optional filter: `-- --filter-class "*QueueScheduleTests"`.
- The owner's real database was migrated to schema 1 during development (backup `avadm.db.bak-v0` next to it in `~/.local/share/AvaDM/`).

## Open risks
Two-bucket limiter starvation; recurring timers vs system sleep; DST; migrating live user databases (back up before migrating, test on a copy); unobserved fire-and-forget admission exceptions; reorder atomicity.

## Questions carried from the Stage 0 audit
11. The Add download dialog's Start control (Start now / Add to queue / Schedule…) depends on answers 1, 3 and 4 above; UI is not built until they are settled.
12. Status-bar counts ("1 queued") and the Queued row text "Waiting for a free slot" assume a queued download waits on a slot; with closed queues it may instead wait for the next run ("Starts Wed 01:00"). Confirm the wording per case.
13. "Start now" on a queued row needs a new manager call; confirm it bypasses the queue's limit or just moves to the front.

Answers (owner, 2026-09-30):
1. **Fold into queues.** Remove `Scheduled`; "run once at X" is a queue with no repeat days. Existing `Scheduled` rows need a migration (into a run-once queue).
2. **Global cap plus per-queue cap.** Several queues can run at once; each has its own "Simultaneous downloads", and the Settings global cap is a ceiling that is never exceeded.
3. **Main queue is always on, no schedule, not deletable.** Downloads with no explicit queue go to Main. "Start now" bypasses the queue's open/closed state but still counts against the global cap.
4. Follows from 3: "Add to queue" on a closed queue waits for its next run; "Start now" ignores the schedule.
5. **Stop time:** running downloads pause and return to the queue for the next run; their slots free up for other open queues.
8. **Missed runs:** late start if AvaDM launches inside an open window; a window that fully passed is skipped.

6. **When-finished action** fires when every item in the queue is completed or failed. Actions (final): do nothing, quit AvaDM, shut down, sleep (lock was considered and dropped), on all three OSes (Linux, Windows, macOS). Always preceded by a **cancellable countdown**; the duration is configurable in Settings, default 1 minute. Core raises the event; the UI/host runs the OS action (core never powers off the machine).
7. **Process lifetime:** acceptable as is (recurrence only works while AvaDM runs; the tray keeps it alive). No OS wake/autostart hint required.
9. **No per-queue speed limit.** Only the per-download and global limits (track A: both apply, lowest wins) stay. Queue schema and B5 drop the speed limit.
10. **No drag and drop** for queue ordering or cross-queue moves; use the context menu ("Move to queue", Move up/down). Note: PLAN.md Stage 5 "drag-and-drop overlay" (dropping links/files onto the window to add downloads) and issue #1 are a separate feature and unaffected.

11. **Add download dialog has three ways to add.** *Start now*: adds to the Main queue and starts it immediately (Main has no schedule). *Schedule*: the user schedules the download for later. *Add to queue*: pick an existing queue or create one, scheduled or not; the download follows that queue's rules. **Decided (owner, 2026-10-01):** Schedule is backed by an auto-created run-once queue, visible in the Scheduler list in its own "One-time" group (a run-once queue is one with `RunOnceDate`). One run-once queue per Schedule action (bulk import scheduled together shares one). It is deleted once its run has passed (start time passed, and the stop time if it has one) and nothing in it is unfinished (Pending/Running/Queued/QueuedPaused/Paused keep it, closed, until finished or removed); finished downloads move to Main. Same fields as other queues (date + start, optional stop, when-finished, max concurrent). Existing `Scheduled` rows migrated to one run-once queue each at their saved local time (a past time starts late). Times are stored to the minute (rounded down); date and repeat days are mutually exclusive. A run-once queue's start however long ago still opens it on first look (a missed run isn't skipped, unlike recurring queues).
12. **Queued row status depends on why it waits:** "Waiting for a free slot" (queue open but full), "Starts Wed 01:00" (queue closed), "Queue is off" (queue disabled). The status-bar "1 queued" counts all three.
13. **"Start now" on a queued row starts immediately**, ignoring the queue's schedule and its own cap, but still counting against the global cap (if that is full it is next in line).

14. **Stop time is optional.** With a stop time, the window closes then (running downloads go back to the queue). With none, the queue opens at its start time on each repeat day and closes once it has nothing left to do; a download added after that waits for the next start. Repeat days require a start time; start and stop can't be equal.

OS commands for B4 (proposed, verify on each OS when built): Quit = normal shutdown path; Shut down = Linux `systemctl poweroff`, Windows `shutdown /s /t 0`, macOS `osascript -e 'tell app "System Events" to shut down'`; Sleep = Linux `systemctl suspend`, Windows `rundll32 powrprof.dll,SetSuspendState 0,1,0` (may hibernate instead if hibernation is enabled), macOS `pmset sleepnow`.
