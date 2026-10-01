# Core track C: persist finish time and connection count (plan only, not started)

Status: **planned, no code**. Owner decision (DESIGN.md 13.6 #5): persist these so the detail panel can show Took, Average speed and Connections for finished downloads.

## Current state
`DownloadRecord` has Id, Uri, DestinationPath, State, TotalBytes, BytesDownloaded, CreatedAt, LastModifiedAt, QueueOrder, SpeedLimitBytesPerSecond, QueueId (`DownloadRepository.cs`; `ScheduledStartAtUtc` was dropped from the record in #54). No start/finish time and no chunk count. Older columns use idempotent `MigrateXColumnAsync` ALTERs; the schema is now versioned (`PRAGMA user_version` = 2, backup `<db>.bak-v<old>` before migrating), so these columns should be a version 3 step following `MigrateToRunOnceQueuesAsync`. New columns must be added to the private `DownloadRow` and `ToRecord`.

## Needed
- Columns: `StartedAtUtc`, `CompletedAtUtc` (nullable TEXT, ISO "O"), `ConnectionCount` (nullable INT).
- Derived in UI: Took = Completed - Started; Average speed = TotalBytes / Took.
- Written when the terminal Completed state is recorded (must follow the ordering rules from the `download-queue-feature` notes: persist before/with the terminal write, do not let a late progress write clobber it).

## Open questions (owner)
1. **Took** = wall-clock from first start to completion, or active transfer time excluding pauses and time spent queued? (Average speed follows from it.)
2. Downloads that finish with resumed sessions: does `StartedAtUtc` mean the first ever start or the last resume?
3. Existing completed rows have no values: hide those stats for old rows (assumed), or backfill an estimate?
4. Connections for a finished download: the number used in the final run, or the configured chunk count?

## Tasks
- [ ] C0 issue + answers
- [ ] C1 tests: migration on current schema, values written on completion, unchanged for old rows
- [ ] C2 migration + record/row mapping + write on completion
- [ ] C3 expose on `DownloadRecord`; UI use belongs to redesign Stage 2 detail panel
