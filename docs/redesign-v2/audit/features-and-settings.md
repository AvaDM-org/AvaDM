# Audit: features and settings vs DESIGN.md (Stage 0)

Source: read-only sub-agent; paths under `src/`. Answers DESIGN.md section 12 Q1 and Q4. Two facts change the design: core already has a **Scheduled** state plus queue reordering, and "Max concurrent downloads" defaults to **10**, not 1.

## A. In code, not in DESIGN.md (with proposed placement)

**Top bar (AvaDM.UI/Views/DownloadListView.axaml)**
- :79 search: debounced 250 ms (DownloadListViewModel.cs:24), matches file name **or URL** (:569). Keep the URL match.
- :83 "+" advanced-add: dropped by design (Add download replaces it).
- :90-110 quick-add link box (clipboard icon inside, Enter starts, play button; QuickAdd at DownloadListViewModel.cs:247): dropped by design; keep clipboard icon + Add download + paste shortcut.
- :112-118 "Resume all interrupted downloads" (only when an Interrupted row exists; DownloadListViewModel.cs:148, :207): place as a status-bar chip/banner "N interrupted. Resume all".
- :120-126 bulk trash icon: covered by selection-mode Remove.

**Shortcuts**: Delete on list = bulk remove (DownloadListView.axaml:215), keep. Enter in quick-add. Nothing else; no drag-and-drop code exists. Ctrl K, Ctrl+Enter, Esc, paste-anywhere are all new.

**Header context menu**: Move left/right and Show columns (:157-166 Name, :193-202 others); resize grips :49-59, :187; widths not persisted; order/visibility/sort persisted (UiPreferencesRepository.cs:32). Columns (DownloadColumnsViewModel.cs:26-36): Name, Type, Size, Created, Speed, Progress %, Progress size, Status. Defaults today: Name, Size, Progress %, Speed, Created; sort Created desc. Design default Name, Size, Status, Speed, Added, so Progress % merges into the Status cell; Type and Progress size stay optional.

**Row (DownloadRowView.axaml)**
- Context menu :22-36: Open file, Open containing folder, Copy download link, Move up/down in queue, Cancel schedule, Remove. Adopt all (design left this undrawn).
- Clock icon + "Scheduled for yyyy-MM-dd HH:mm" tooltip (:56-62).
- Inline red LastError (:74): goes to status cell line 2.
- Per-download speed-limit flyout in the Speed cell (:151-193; Unlimited checkbox + MB/s, live) and "limit X/s"/"no limit" text (DownloadRowViewModel.cs:201): place in detail panel + row context menu "Speed limit…".
- Action strip :83-111.
- Row statuses (DownloadRowViewModel.cs:29-40): Pending, Queued, Running, Paused, Completed, Failed, Cancelled, **Interrupted** (derived: Pending/Running/Paused record with no live handle, :347-352), **Scheduled**. QueuedPaused shows as Paused (:362). Design lists five: add Interrupted (Warn, Resume action), Scheduled, Cancelled.
- Double-click opens a completed row; Resume also retries a Failed row (:390-392).

**Dialogs**
- Add download: file name (= "Save as"), Browse (-> folder icon), Import clipboard/file buttons (-> "Import list" menu), **"Schedule for later" checkbox + date/time picker (:65-71, ScheduleDownloadAsync)** - real today, so DESIGN.md section 9's "needs real core support" is wrong for date/time scheduling; propose a third Start segment "Schedule…". Connections is a free-text box with "Default (N)" placeholder (:93); speed limit via SpeedLimitEditor. **Conflict panel** (:108-123: Resume / Overwrite / Rename & retry; DownloadManager.cs:10-22): inline warning block above footer. Inline errors: invalid URL, invalid file name, date must be in the future.
- Bulk import: Select all/none (:27-28), Save to + Browse (:63), per-item error, duplicate names get " (2)" (BulkImportViewModel.cs:179); added with no options/conflict choice.
- Remove confirmation (RemoveConfirmationView.axaml:28; bulk :41): "Also delete the downloaded file from disk" checkbox, warning that removing an active download cancels it. **Answers Q8: delete-files confirmation exists.** Design's "Remove keeps files" must become Remove… with a checkbox, or split Remove / Delete files.
- Cancel confirmation (CancelConfirmationView.axaml:18-49): "Keep Downloading" / "Cancel Download". No confirmation for Cancel schedule (DownloadListViewModel.cs:325).

**Settings (SettingsView.axaml)**
- Back button (:13), GitHub logo link (:25) -> About page.
- **"Save Settings" / "Back to Downloads" (:469-476)**: Downloads fields are staged and persisted only on Save (SettingsViewModel.cs:573-642). Design says apply immediately - a behavior change to decide (see owner questions). Validation to keep: directory required, delay/timeout > 0, concurrency >= 1. Saving also runs EnforceConcurrencyLimitAsync + AdmitQueuedDownloadsAsync (:624-629); keep on live apply.
- **Repository path (:155-160) is not persisted** (DownloadSettingsStore.cs:12 excludes it; it locates the DB) so editing has no effect after restart. Storage page field is not functional without a bootstrap file, or make it read-only.
- Log folder: read-only path + Open (:163-174, SettingsViewModel.cs:316) -> Storage page.
- Applications-menu Add **and Remove** (Linux only, :423-456): design shows Add only; add Remove state.
- "Auto-resume on startup" (:318-339, pref AutoResumeDownloadsOnStartup, core default false, DownloadSettings.cs:103) = design's "Resume unfinished downloads" switch. Backed.
- Update UI (:375, :397-419) - see update-flow.md. Update Cancel has no confirmation.
- Start with System (:289-303; starts minimized, --minimized, App.axaml.cs:98). Theme Dark/Light pair (:190-204, key ThemeVariant).

**Tray (TrayIconService.cs:134-175)**: Open AvaDM, "Update available: X" (when applicable), separator, per-running-download submenus (Pause/Resume, header "name - NN% (Status)", refreshed every 400 ms), "No downloads in progress", Exit. Left click toggles window. Not in design; native menu, unchanged.

**Toasts**: host MainWindow.axaml:34-66 (message, optional action, dismiss). Used for "AvaDM is already running." (App.axaml.cs:116), update-available, row messages ("Couldn't open ... moved or deleted", DownloadRowViewModel.cs:613/628/637), non-error handle log messages (:515). Design draws only the update toast: add generic info/error toasts in the same style.

**Other**: core QueueOrder, MoveQueuedDownloadUp/Down, PauseQueuedDownloadAsync (QueuedPaused), auto-retry counter; SingleInstanceService.

## B. In DESIGN.md without backing
- Status/Type filters: none (only text search, DownloadListViewModel.cs:467). Needs filter state + counts. Type = Extension sort column only; no categories.
- Sort menu: sorting only via headers (Columns.SortColumnId, :541); default Created desc = "Newest first". Design status order (Running, Paused, Queued, Failed, Completed) differs from DownloadDisplayStatus enum order -> custom comparer.
- Queued: state exists; no "Waiting for a free slot" text.
- Ctrl K, paste-anywhere, dialog Esc/Enter/Ctrl+Enter: none.
- Status bar: none. Aggregate download speed = sum over running rows. **Upload speed: no core support, drop it.** "Speed limit: Off" chip: default limit editable in settings but there is no global live limiter (only per-handle).
- Detail panel/tabs/connections: none. ChunkProgress (Index, Start, End, BytesDownloaded, Status, Speed) on DownloadHandle.Chunks exists live. Missing: Average speed and Took (no finish time stored; record has CreatedAt/LastModifiedAt), Connections for finished downloads (chunk count not persisted). Host derivable from URL.
- "Added": exists as Created (local, yyyy-MM-dd HH:mm; DownloadRowViewModel.cs:310); needs relative-date formatter.
- Delete files: backed (RemoveDownloadAsync(id, deleteFile), DownloadManager.cs:527).
- Simultaneous downloads: backed (DefaultMaxConcurrentDownloads), **default 10** (DownloadSettings.cs:89), design says 1 -> fix doc; range 1-100.
- Storage page: none; fields on main Settings page (see repository-path caveat).
- Theme import/cards/Glass effect: not in code; only Dark/Light ThemeVariant.
- Probe line in Add download: Downloader does HEAD/Accept-Ranges internally (Downloader.cs:114) but no public probe API, no free-disk-space helper.
- Drag-and-drop: nothing exists.
- Import preview per-link host/size/error: needs a per-link probe that doesn't exist.
- Named queues / Add to queue: only a single global queue (deferred anyway).
- Start now on a queued row: no API (queued rows have Pause, Cancel, move up/down). Retry = Resume on Failed.

## C. Q1 and setting units
**Auto-retry failed downloads** (DownloadSettings.cs:66-79, DownloadManager.cs:813-835): number of times DownloadManager automatically resumes a download after the whole download ends Failed; consecutive automatic resumes per download, not per-chunk attempts. Counter resets on manual resume, cancel, remove (DownloadManager.cs:203, :550, :606, :632). Plain count, default 10, 0 disables, field 0-100, stored as Settings.AutoRetryAttempts. Resumable downloads continue from the .avadm footer; non-resumable restart from byte 0. **Label: "Automatically resume failed downloads", helper "Times AvaDM automatically resumes a download that has failed. 0 turns it off."** (Design's "Retry failed downloads automatically" is acceptable if the unit is stated.)

| Setting | Meaning / unit | Default | UI |
|---|---|---|---|
| Connections per download (DefaultChunkCount, DownloadSettings.cs:24) | parallel range chunks; per-download override blank = default | 5 | 1-64 |
| Retry attempts (DefaultMaxRetryAttempts :46) | retries of a failed chunk/whole-file attempt (connection/IO errors, stalls, 408/429/5xx) | 5 | 0-20 |
| Delay before retrying (DefaultRetryBaseDelay :52) | seconds before the **first** retry, then exponential backoff + jitter | 1 s | decimal, > 0 |
| Give up after no data for (DefaultInactivityTimeout :64) | seconds with zero bytes; reset per byte, not a total cap | 30 s | decimal, > 0 |
| Speed limit (DefaultSpeedLimitBytesPerSecond :31) | stored bytes/s (long?, null = off); UI edits MB/s with 1 MB = 1,048,576 B (DownloadRowViewModel.cs:183) | off | min 0.1, max 10000 MB/s |
| Per-download limit | same unit, live via SetSpeedLimit | | |

Design labels/defaults for Retry attempts and Give up after are correct; only Simultaneous downloads (10 vs 1) mismatches.
