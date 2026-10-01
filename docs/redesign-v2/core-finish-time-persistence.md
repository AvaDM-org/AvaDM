# Core track C: persist finish time and connection count

Status: **core done** (issue #58); UI use is still Stage 2. Owner decision (DESIGN.md 13.6 #5): persist these so the detail panel can show Took, Average speed and Connections for finished downloads.

## Current state
`DownloadRecord` has Id, Uri, DestinationPath, State, TotalBytes, BytesDownloaded, CreatedAt, LastModifiedAt, QueueOrder, SpeedLimitBytesPerSecond, QueueId (`DownloadRepository.cs`; `ScheduledStartAtUtc` was dropped from the record in #54). No start/finish time and no chunk count. Older columns use idempotent `MigrateXColumnAsync` ALTERs; the schema is now versioned (`PRAGMA user_version` = 2, backup `<db>.bak-v<old>` before migrating), so these columns should be a version 3 step following `MigrateToRunOnceQueuesAsync`. New columns must be added to the private `DownloadRow` and `ToRecord`.

## Needed
- Columns: `StartedAtUtc`, `CompletedAtUtc` (nullable TEXT, ISO "O"), `ConnectionCount` (nullable INT).
- Derived in UI: Took = Completed - Started; Average speed = TotalBytes / Took.
- Written when the terminal Completed state is recorded (must follow the ordering rules from the `download-queue-feature` notes: persist before/with the terminal write, do not let a late progress write clobber it).

## Decisions (owner)
1. **Took** = active transfer time, excluding pauses and queue waits; Average speed = TotalBytes / Took. Needs a fourth column, `ActiveMilliseconds`, summed over runs (`DownloadHandle.ActiveTime` per run, added at each run's end; a run killed with the process isn't counted).
2. `StartedAtUtc` = the **last** start/resume; `CreatedAt` is the first. Cleared on overwrite.
3. Old rows stay null (`DownloadRecord.Took`/`AverageSpeedBytesPerSecond` are null without `CompletedAtUtc`); no backfill.
4. `ConnectionCount` = chunks of the final run (`handle.Chunks.Count`; 1 on the whole-file fallback).

Schema version 3 (`MigrateToFinishTimesAsync`); `MarkStartedAsync` after the Running write, `RecordRunEndedAsync` after the terminal write in `FinalizeDownloadAsync`; a resume keeps the active time, an overwrite resets it.

## Original open questions
1. **Took** = wall-clock from first start to completion, or active transfer time excluding pauses and time spent queued? (Average speed follows from it.)
2. Downloads that finish with resumed sessions: does `StartedAtUtc` mean the first ever start or the last resume?
3. Existing completed rows have no values: hide those stats for old rows (assumed), or backfill an estimate?
4. Connections for a finished download: the number used in the final run, or the configured chunk count?

## Tasks
- [x] C0 issue (#58) + answers
- [x] C1 tests: migration on current schema, values written on completion, unchanged for old rows
- [x] C2 migration + record/row mapping + write on completion
- [x] C3 expose on `DownloadRecord`; UI use belongs to redesign Stage 2 detail panel
