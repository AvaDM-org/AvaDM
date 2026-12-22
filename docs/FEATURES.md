# AvaDM feature list

Every feature AvaDM has as of **0.4.3 (unreleased)**, by area, covering both what the user sees and how it works underneath.
Only shipped behaviour is listed. Planned work is under [Not yet implemented](#not-yet-implemented) at the end.

Contents:
[Download engine](#1-download-engine) ·
[Resume and recovery](#2-resume-persistence-and-recovery) ·
[Retries and timeouts](#3-retries-and-timeouts) ·
[Speed limits](#4-speed-limits) ·
[Queues and admission](#5-queues-and-admission) ·
[Schedules](#6-schedules-and-run-once-queues) ·
[Queue finished actions](#7-queue-finished-actions) ·
[Main window](#8-main-window) ·
[Downloads list](#9-downloads-list) ·
[Detail panel](#10-detail-panel) ·
[Status bar](#11-status-bar) ·
[Adding downloads](#12-adding-downloads) ·
[Drag and drop, clipboard](#13-drag-and-drop-and-clipboard) ·
[Scheduler window](#14-scheduler-window) ·
[Confirmations and toasts](#15-dialogs-confirmations-and-toasts) ·
[Settings](#16-settings) ·
[Theming](#17-theming-and-visual-design) ·
[Tray](#18-system-tray) ·
[Desktop integration](#19-desktop-integration) ·
[Auto-update](#20-auto-update) ·
[Logging and crashes](#21-logging-and-crash-reporting) ·
[Packaging](#22-packaging-and-distribution) ·
[Console harness](#23-console-harness) ·
[Developer tooling](#24-developer-tooling-and-tests)

---

## 1. Download engine

- **Multi-connection (segmented) HTTP/HTTPS downloads.** A `HEAD` request reads `Content-Length` and `Accept-Ranges: bytes`. If the
  server supports ranges, the file is split into concurrent byte ranges: 5 connections by default, 1 to 64, set globally in
  Settings or per download in Add download.
- **Direct-to-disk streaming.** Each range is requested with `ResponseHeadersRead` and written straight to disk as it arrives.
  There is no in-memory buffering of the whole file.
- **Pre-allocated working file.** The download is written into a pre-sized `<destination>.avadm` file through one shared
  `File.OpenHandle`, using `RandomAccess.WriteAsync` at explicit offsets. There's no shared stream cursor, so all connections
  can write in parallel safely.
- **Atomic finish.** On success the resume footer is truncated and the working file is moved to its final name. A failed,
  paused or interrupted download keeps its `.avadm` file. A cancelled one deletes it.
- **Single-stream fallback.** Servers without range support, or without a `Content-Length`, are downloaded as one sequential
  stream. Unknown size shows as "???" with an indeterminate bar, and the real size fills in when the download finishes.
  This path can't be resumed.
- **File naming.** The name comes from the URL's last path segment, falling back to `download`. It can be changed before
  starting (Save as). If the destination is a folder, the derived name is appended.
- **Live handles.** Each transfer exposes a `DownloadHandle` with aggregate state (Pending, Running, Paused, Completed, Failed,
  Cancelled), bytes, total size, speed, active time, per-connection snapshots, a completion task and events
  (`ProgressChanged`, `ChunksChanged`, `LogMessage`). Controls are Pause, Resume, Cancel and SetSpeedLimit.
- **Cooperative pause.** One async pause gate is shared by all of a download's connections, so they pause and resume together.
- **Speed tracking.** A smoothed current speed and an ETA ("1m 12s left") per download, plus a summed total speed.
- **Ordered progress.** Progress from concurrent connections is reported in order, so a stale, smaller byte count is never
  shown after a larger one.
- **Several independent downloads** run at once in the same process.

## 2. Resume, persistence and recovery

- **Resume across restarts.** The `.avadm` file ends in a binary footer holding the source URI, total size, chunk ranges, each
  chunk's status and bytes done. It is checkpointed about every 5 seconds and once more when a run stops.
- **Safe resume validation.** On resume the footer is checked against a fresh `HEAD` (URL, size) and against the file length.
  Missing, corrupt, stale or mismatched data starts the download fresh instead of failing.
- **SQLite download index.** One record per `(URL, destination)` in `avadm.db`, stored in the per-user local app-data
  directory (`%LocalAppData%/AvaDM` on Windows, the .NET equivalent elsewhere). Progress is written periodically and the final
  state is always recorded.
- **Schema migrations with backups.** The database carries `PRAGMA user_version` (currently 3). A `<db>.bak-v<old>` copy is
  written before each migration. Old `Scheduled` rows were converted into run-once queues.
- **Per-download history.** Each row records when it last started, when it finished, how many connections the final run used,
  and the total time actually spent transferring. Pauses, queue waits and gaps between sessions aren't counted, and the time
  is summed across resumes. This produces "Took" and "Average speed". An overwrite resets them.
- **Saved per-download speed limit.** A download keeps its own limit when it is queued, scheduled, resumed or the app restarts.
- **Conflict handling.** Adding an existing `(URL, destination)` pair is refused until the user picks Resume, Overwrite or Rename.
  A completed download is never resumed.
- **Interrupted downloads.** A download that was active when AvaDM closed shows as *Interrupted* ("Not running in this
  session"). You can resume it from its row, with "Resume all" in the status bar, or automatically at launch (Settings >
  General > Resume interrupted downloads).
- **Update-safe data.** The database, settings and themes live outside the install directory, so updating or reinstalling
  never loses downloads, history or preferences.

## 3. Retries and timeouts

- **Per-chunk retries (Polly).** Exponential backoff with jitter on transient connection errors, I/O errors, stalls, and HTTP
  408, 429 and 5xx responses. Default 5 retries (0 to 20) with a 1 s first delay, both configurable. The retry pipeline is
  built fresh for each download from the current settings.
- **Stall-based inactivity timeout.** A watchdog around the connect/headers phase and around every body read resets on each
  byte received. Only real silence (default 30 s) counts as a timeout. A slow but steady transfer runs as long as it takes,
  and cancelling it yourself is never counted as a timeout.
- **Automatic resume of failed downloads.** A failed download is resumed up to N times (default 10, 0 to 100, 0 turns it off).
  A resumable download continues from its footer. A manual resume, cancel or remove resets the count.
- **Retry / Restart actions.** Retry on a failed row resumes it. Restart on a cancelled row starts a fresh download of the same
  link.
- **Duplicate-handle guard.** Starting a new attempt for a download that already has a live handle cancels the old handle
  first, so two handles never write the same `.avadm` file.

## 4. Speed limits

- **Per-download limit.** One token bucket shared by all of a download's connections, so it caps the download's total
  throughput, not each connection. It can be set in Add download > Advanced options ("Limit this download") or changed live
  with "Speed limit…" in the row menu or from the Speed cell. It can also be edited on queued and scheduled rows.
- **Global (total) limit.** One shared limiter for all downloads combined. It applies immediately to running downloads and is
  saved. Set it from the status-bar chip popover or from Settings > Downloads > "Limit total speed" (both control the same
  value), in MB/s from 0.1 to 10000.
- **The tighter limit wins.** The two limits stack, so a per-download limit can only be lower than the total.
- **Limited indicator.** A gauge icon appears next to the speed of a download that is being held back, with a tooltip saying
  which limit applies.
- **Low limits work.** A limit below the read size (a few KB/s) throttles the download instead of stalling it.

## 5. Queues and admission

- **Named queues.** Each queue has a name, an on/off switch, an optional per-queue cap (`MaxConcurrent`), a schedule, a
  when-finished action and a sort order. Every download belongs to exactly one queue.
- **Main queue.** Always on, no schedule, can't be deleted. Downloads with no explicit queue go here. It shows a "Default"
  badge in the Scheduler.
- **Global concurrency cap.** "Simultaneous downloads", default 10, range 1 to 100. A download added past the cap waits as
  *Queued* ("Waiting for a free slot") and starts automatically when a slot frees up: when a download finishes, fails or is
  cancelled, or when one is paused.
- **Admission rules.** A download starts only if the global cap has room, its queue is enabled and open, and the queue's own cap
  has room. Priority order is: Start now requests first, then the queue's position in the list, then the download's position
  in its queue.
- **Start now.** Starts a queued download immediately, ignoring its queue's cap and open/enabled state. The global cap still
  applies.
- **Reordering.** Move up / Move down in queue, from the row menu.
- **Moving between queues.** Supported by the core and used by the Add download / Import queue picker and by "Cancel schedule"
  (which moves the download to Main).
- **On hold.** Pausing a queued download holds it ("On hold in <queue>") until you resume it. It's skipped when its turn comes.
- **Lowering the cap re-queues the extras.** The most recently started downloads go back to the queue, keep their progress and
  pick up again when there's room.
- **Deleting a queue** gives three choices: move its downloads to Main (default), remove them from the list, or remove them and
  delete their files.

## 6. Schedules and run-once queues

- **Weekly schedules.** Repeat days (any of Mon to Sun, with Every day / Weekdays / Weekends shortcuts), a start time and an
  optional stop time, all in local time. Overnight windows work. On a DST gap the time moves later; on a DST overlap the first
  occurrence is used.
- **Stop time.** At the stop time (or when a queue is turned off) its running downloads go back to the queue with their progress
  kept, and continue at the next run. Downloads started with Start now are left running.
- **No stop time.** The queue opens at its start time on each repeat day and closes once it has nothing left.
- **Self-correcting scheduler loop.** `StartScheduling()` at launch re-evaluates at the next open/close time and at least once a
  minute, so sleep, resume and clock jumps sort themselves out. Launching inside a window starts the waiting downloads late. A
  window that passed completely while AvaDM was closed is skipped.
- **Run-once (one-time) queues.** A queue with one dated run (date, start, optional stop), named `Scheduled: <file>`, or
  `Scheduled: <first file> + N more` for a batch. It deletes itself once its run has passed and nothing in it is unfinished, and
  any finished downloads move to Main.
- **Run once presets.** "In 1 hour", "Tonight" (01:00), "Tomorrow morning" (08:00), each showing its date and time, plus "Pick
  date and time…": a month calendar with previous/next month, hour and minute steppers, a summary line and Set. Past days are
  disabled.
- **Scheduled status.** Rows waiting for a start time show a clock icon and "Starts Oct 2, 01:00".
- **Cancel schedule.** In the row menu. Moves the download to the Main queue.
- **Next run line.** Shown in the Scheduler editor and under the queue picker.

## 7. Queue finished actions

- **When finished, per queue:** Do nothing, Quit AvaDM, Sleep, or Shut down.
- **Finish detection.** The action fires once, when a download of the queue ends and nothing in that queue is still running,
  pending, or queued in an open queue. Completed, failed, cancelled and paused downloads don't hold it back. A failed download
  waits for its automatic retries first. An idle queue never fires.
- **Cancellable countdown.** The action never runs immediately. The countdown is 30 s by default (5 to 600 s, set in Settings >
  Downloads > Queues). It's shown in three places at once:
  - **Countdown window.** A small frameless, always-on-top window at the bottom-right of the screen the main window is on (the
    primary screen when AvaDM is in the tray), clear of the taskbar. It doesn't take focus. It shows a draining Warn ring with
    the seconds left, "Shutting down in 28 s" / "Going to sleep in…" / "Quitting AvaDM in…", "<Queue> finished · N downloads
    completed", an "…now" button, a primary Cancel button and an "Esc to cancel" hint. It has no close button.
  - **Status-bar chip.** A Warn chip ("Shutting down in 0:28") with its own Cancel segment.
  - **Tray.** The first menu item ("Shutting down in 0:28 · Cancel") and the tray tooltip.
- **Countdown rules.** Cancelling in any one place cancels all three, and only skips this run (the queue keeps its setting). A
  download starting or resuming during the countdown cancels it. Quitting during the countdown runs no action.
- **OS actions.** Windows uses `SetSuspendState` and `shutdown /s /t 0`. macOS uses `pmset sleepnow`. Linux uses
  `systemctl suspend` and `systemctl poweroff`. Failures are logged.

## 8. Main window

- **Borderless glass window.** A transparent, frameless window whose shell paints the theme's `Glass` token, with rounded corners
  and a hairline edge. The top bar doubles as the title bar (drag to move), with custom minimize, maximize and close controls
  and resize grips on the edges. `AVADM_SYSTEM_DECORATIONS=1` switches back to the OS title bar. Windows 11 caption hit-testing
  is fixed, so title-bar controls still receive clicks.
- **Layout.** Top bar (64 px), column header (36), virtualized list, a closable detail panel (176) and a status bar (32). It has
  three tonal levels: the list on the base colour, the bars a step lighter (`Bar`) and the panels a step darker (`Panel`).
- **Top bar.** Search field (250 px, search icon, "Ctrl K" hint), then the Status, Type and Sort dropdowns, the clipboard button,
  the primary **Add download** button, Settings, and the window controls.
- **Selection toolbar.** When rows are ticked, the top bar changes to: a mixed checkbox, "N selected", Resume, Pause, Open folder,
  Remove, Clear selection, Add download and Settings. Resume and Pause are dimmed when nothing selected can use them.
- **Pages.** A single content area switches between Downloads and Settings, with a back button on Settings.
- **Keyboard shortcuts.** Ctrl+K focuses search. Ctrl+V adds the links on the clipboard (when no text field has focus and no
  dialog is open). Esc clears the selection. Delete removes the selection. In dialogs, Esc cancels and Enter / Ctrl+Enter
  confirms. Steppers respond to the arrow keys.
- **Single instance.** Launching AvaDM again brings the running window to the front and shows "AvaDM is already running." The
  lock is an exclusive OS file lock with a named-pipe hand-off, and it survives crashes.
- **Start minimized.** With `--minimized` (used by autostart) the window is never shown, so the first time it opens from the tray
  is its first paint. This works around Avalonia's hide-before-render bug on Linux.
- **Proper shutdown handling.** Closing the window either hides to the tray or quits (a setting). A logout, reboot or OS shutdown
  always closes normally and is never blocked.

## 9. Downloads list

- **Columns.** Name is pinned. The others are Type, Size, Status, Speed, Added and Progress size. You can show or hide them and
  move them (Move left/right, Show columns) from the header right-click menu, or reorder them by dragging. Every column,
  including Name, can be resized from a grip on its right edge (Name's minimum is 220 px, the others 48 px), and the table
  scrolls horizontally instead of squeezing. Column order, visibility and sort are saved; widths aren't.
- **Sorting.** Click a header to sort and click again to reverse; the active header shows an arrow. The Sort menu (Newest first
  by default, Name, Size, Status, Speed) always matches the header. Status sorts as Running, Paused, Queued, Failed, Completed.
- **Status filter.** All, Running, Paused, Queued, Failed, Completed, plus Interrupted and Cancelled while any exist. Each item has
  a coloured dot and a live count.
- **Type filter.** All, Video, Audio, Archive, Disk image, Document, Other, worked out from the file extension, with live counts.
- **Search.** Debounced at 250 ms. Matches file names and URLs. The search box and both filters must all match.
- **Rows.** Fixed 52 px rows, virtualized so long lists stay fast. Each row has a 34 px file tile showing the extension, the name
  in bold with **middle truncation** (the last 14 characters stay visible, so extensions and part numbers aren't cut), and the
  folder path underneath (end-truncated, `~`-shortened).
- **Display statuses**, each with a word and an icon or bar, never colour alone:
  - Running: an accent bar with a percentage, "Running" and the time left.
  - Starting: an indeterminate bar.
  - Paused: a grey bar, in Warn colour.
  - On hold in <queue>.
  - Queued: "Waiting for a free slot".
  - Queued with a start time: a clock icon and "Starts …".
  - Interrupted: Warn colour, "Not running in this session".
  - Failed: Bad colour, with the reason.
  - Cancelled: "Progress discarded".
  - Completed: Ok colour, with a check.
- **Segmented progress bar.** While a download runs, the bar fills unevenly: each connection fills its own share of the file.
- **Speed cell.** The current speed with the "limited" gauge icon, or an em dash when not running. Clicking it edits the
  per-download limit.
- **Hover/selection row actions** (28 px icon buttons, per status). Running: Pause, Cancel, Open folder. Paused: Resume, Cancel,
  Open folder. On hold: Resume, Cancel. Queued: Start now, Cancel. Interrupted: Resume. Failed: Retry, Remove. Cancelled:
  Restart, Remove. Completed: Open folder, Remove.
- **Row context menu** (only the items that apply): Start now, Pause / Resume, Open file, Open containing folder, Copy download
  link, Speed limit…, Move up / Move down in queue, Cancel schedule, then Remove (Del) and Delete files… (shown in red).
- **Multi-select.** Click, Ctrl+click, Shift+click, row checkboxes and a header select-all. Selecting all is one step, so it
  stays instant even with thousands of rows.
- **Double-click.** On a finished download, opens the file or its folder (a setting).
- **Reconciliation poll.** A 1-second poll keeps the list, statuses and queue names in sync with downloads started or finished
  by the queue or scheduler.
- **Download log toasts.** Non-final engine messages (retries, warnings) appear as toasts.
- **Empty state** for a new install and for filters that match nothing.

## 10. Detail panel

- **Bottom panel** for the selected download. It can be closed, and has three tabs:
  - **General.** A 64 px file tile, the title, a path line (folder icon, path, copy button, source host) and a progress bar.
    Stats for a running download: Downloaded, Speed, Remaining, Connections, Added, Speed limit. For a completed one: Size,
    Average speed, Took, Connections, Added. An action column on the right: Pause/Resume, Cancel, Open file, Open folder,
    Remove.
  - **Progress.** A segment map with one bar per connection, sized to its share of the file, plus Progress, Downloaded, Speed,
    Remaining and Status.
  - **Connections.** A live list of each connection with its range, bytes and speed, while the download runs.
- **Selection summary** when several rows are selected: Total size, Status, Location and Added, with Open folder, Remove from
  list and Delete files actions.

## 11. Status bar

- **Total download speed** (the sum of all running downloads).
- **Speed limit chip.** Shows "Speed limit: Off", or "Speed limit: 5 MB/s" highlighted in the accent colour. It opens a popover
  with a switch and a MB/s field; changes apply right away.
- **Scheduler chip.** Opens the Scheduler window.
- **"N interrupted · Resume all" chip.** Shown while there are interrupted downloads.
- **Countdown chip** while a queue-finished countdown runs.
- **Counts.** "1 running · 1 paused · 1 queued · …", or "3 of 8 selected" in selection mode.

## 12. Adding downloads

### Add download (single link)

- **Link field** with a paste button inside it.
- **Link probe.** A `HEAD` request, falling back to a one-byte ranged GET for servers that refuse HEAD, with a 10 s limit. The
  check line shows "name · size · Supports resume", or the problem: "Link expired (404)", "Server answered 403 (Forbidden)",
  "Couldn't reach the server".
- **Save as.** The file name, pre-filled from the link and editable.
- **Save to.** A folder field with a folder-picker icon inside it and the free disk space shown as a hint.
- **Start options.** A Start now / Add to queue switch. Add to queue shows the queue picker (named queues with their schedules,
  plus the Run once presets and "Pick date and time…"; it opens upward), the next-run line and "Manage queues…".
- **Advanced options** (collapsed): a Connections stepper and a "Limit this download" switch with a MB/s field.
- **Conflict panel.** When the download already exists, an inline warning offers Resume, Overwrite or Rename & retry.
- **Import list menu** in the header: From clipboard, or From file….
- The primary button reads "Start download" or "Add to queue".

### Import downloads (several links)

- Opened from the clipboard, a file, a drop or Ctrl+V. The header says "Found N links in your clipboard / file / drop".
- **List parsing.** One link per line. Blank lines and `#` comments are skipped, only absolute http(s) links are kept, and
  duplicates are merged.
- **Per-link probe.** Each row shows a checkbox, the file name (middle-truncated), the host, and the size or an error. Dead links
  are unticked, disabled and marked in red.
- "X of N selected", with Select all and Select none.
- The same Save to field and Start block as Add download. A named queue receives every ticked link, and a Run once choice puts
  the whole batch into one one-time queue.
- **Advanced options.** One "Connections per download" value for the whole batch.
- Links that can't be added (for example, already in your downloads for that folder) stay in the list with the reason, so you
  can untick them or change the folder and try again.
- The primary button reads "Start N downloads" or "Add N to queue".

## 13. Drag and drop and clipboard

- **Drop target: the whole window.** Accepts links, text containing links, `text/uri-list`, HTML fragments (links are read from
  `href`, `data-url`, `formaction`, `onclick` and other attributes, so a multi-selection of buttons works), and list files
  (`.txt`, `.list`, `.lst`, `.metalink`, `.meta4`, `.xml`, `.url`).
- **Drop overlay.** The content blurs behind a scrim with a dashed accent border, a large icon, "Drop to add download", an
  "N links found" pill and "Release to review them before anything starts". If no link is found, the overlay turns Warn: "No
  link found in this item".
- **Nothing starts without confirmation.** One link opens Add download, several open Import downloads.
- **Theme files.** Dropping a `.json` theme imports it.
- **Clipboard.** The clipboard button and Ctrl+V do the same thing as a drop.

## 14. Scheduler window

- A separate modal window, opened from "Manage queues…" or the status-bar Scheduler chip.
- **Queue list.** A *Queues* group (Main queue marked "Always on" with a Default badge; each user queue has an on/off switch) and
  a *One-time* group ("Fri, Oct 2 · 01:00 · 1 download"). A **New queue** button sits at the bottom.
- **Editor.**
  - Queue name.
  - Runs: Weekly or Once.
  - For Weekly, day chips with Every day / Weekdays / Weekends shortcuts. For Once, a date.
  - Start at.
  - Stop at: a switch and a time.
  - Cap this queue at: a switch and a stepper.
  - When finished: Do nothing / Quit AvaDM / Sleep / Shut down.
  - A Next run line.
  - The Main queue shows only its cap and when-finished action.
- **Applies as you edit**, after a short pause. Invalid input is shown inline.
- **Footer.** Delete queue (red, with the three-way choice for its downloads) and Done. Esc closes the window.

## 15. Dialogs, confirmations and toasts

- **Shared dialog shell.** Modal over a blurred scrim. A title with a close button, a footer with a hint on the left and buttons
  on the right (Cancel first, primary last). Esc and Enter / Ctrl+Enter work, and focus is kept inside the dialog.
- **Cancel download.** "Keep downloading" or "Cancel download". It explains that the partial file is discarded, so the download
  can only be restarted afterwards.
- **Remove.** Takes downloads out of the list and keeps their files. With several selected, it lists their names.
- **Delete files….** "Delete N files from disk? This can't be undone." Works for one file or many.
- **Delete queue.** Move the downloads to Main, remove them from the list, or remove them and delete their files.
- **Toasts.** Bottom-right of the window. Used for the update notice (with an **Update now** button, never auto-dismissed),
  "already running", file-open failures and download log messages.
- **Tooltips everywhere.** Any text that can be cut off shows its full value on hover (names, full paths, links, errors, queue
  names, probe lines). Column headers explain sort, move and resize. Filters, chips, panel buttons and switches explain what
  they do. Long tips wrap at 360 px.

## 16. Settings

There's no Save button: everything applies at once. Fields are checked individually, and an invalid value is shown inline and
not applied. The page has a sidebar with six pages and a footer showing the version plus GitHub, support and website links.

- **General**
  - Launch when I log in. This reads the OS autostart entry directly and starts AvaDM minimized to the tray.
  - Resume interrupted downloads at launch.
  - Applications menu shortcut, Linux only: Add to / Remove from applications menu.
  - Close the window: Minimize to tray or Quit AvaDM.
  - Double-click a finished download: Open file or Open folder.
- **Downloads**
  - Download folder, with a folder picker.
  - Connections per download (1 to 64).
  - Simultaneous downloads (1 to 100). Changing it re-admits queued downloads.
  - Limit total speed: a switch and a MB/s field.
  - Retry attempts (0 to 20).
  - Delay before the first retry, in seconds; decimals are allowed.
  - Give up after no data for, in seconds.
  - Automatically resume failed downloads (0 to 100).
  - Queues: Countdown before the finished action (5 to 600 s).
- **Network**
  - Connection: System (follow the system's proxy, the default), HTTP, SOCKS5, or No proxy (connect directly and bypass the
    system's proxy). It covers downloads, link checks and updates, and applies to new connections without a restart.
  - Proxy server, for HTTP and SOCKS5: address, port, and an optional user name and password.
  - If the proxy can't be reached, downloads fail instead of connecting directly. A refused login isn't retried.
- **Appearance**
  - Theme cards, each with a live preview drawn from that theme's own colours.
  - New theme and Import theme… (or drop a `.json` file). Each card's menu has Edit, Duplicate, Export and, for your own
    themes, Remove.
  - A theme designer: quick palettes from one accent, a colour picker, a clickable live preview, undo and redo, and
    readability warnings. Nothing changes until you save.
  - Glass effect slider from 0 to 100%.
  - A contrast warning for imported themes that fail 4.5:1.
- **Storage** (read-only, each with Open folder): the Repository path (the database), the Log folder and the Themes folder.
- **About & updates**
  - The update card (see [Auto-update](#20-auto-update)).
  - Check for updates on launch.
  - Include pre-release versions.
  - Check for updates now.
  - The running version.
  - Links to the project page, the website and support.
- **Persistence.** Download settings are saved by the core. UI preferences (theme, glass, close behaviour, double-click action,
  update options, auto-resume, list layout) are saved in a small key-value table in the same SQLite file.

## 17. Theming and visual design

- **Four built-in themes:** Dark glass (the default), Frost (light), Cherry dark (red) and Grape dark (purple). Switching is instant, with no restart.
- **Themes are JSON** colour tokens in `#AARRGGBB` format: `formatVersion`, `id`, `name`, `variant`, `solidFallback.Glass` and
  about 22 tokens (Glass, Edge, Fg/Fg2/Fg3, Hair, Line, LineStrong, Field, Surface, Sel, Hover, Bar, Panel, Track, Accent,
  OnAccent, Ok, Warn, Bad, Menu, Scrim). Themes can't contain code.
- **User themes.** Themes you design or import are kept in `<data>/themes/`. A missing or unreadable token falls back to Dark glass for
  that token.
- **Glass effect with automatic solid fallback.** It uses the OS's acrylic or blur where available. When the system reports no
  transparency, or the slider is at 0, the window switches to the theme's opaque fallback colour and square corners. The slider
  blends evenly between solid and the theme's full glass, so text contrast still holds at every setting.
- **One accent, colour with meaning.** The theme's accent (teal in Dark glass) for actions, running and selection; green for completed; amber for paused or
  warnings; red for failed or destructive.
- **Typography.** Figtree is embedded (weights 400 to 700, OFL licence). Numbers use tabular figures so columns don't jitter.
  Uppercase section headings use letter spacing.
- **One icon set.** 1.8-stroke outline icons on a 24 px grid.
- **Design system.** Fixed spacing steps, corner radii and control heights (`Themes/Metrics.axaml`). One control theme per
  component: buttons (primary, secondary, danger, text, icon), text fields, search, dropdown trigger, menus, stepper, segmented
  control, switch, checkbox (with a mixed state), progress bar, file tile, theme card, day chip, popover, queue item and
  tooltip.
- **Popovers and menus** sit on an opaque `SolidGlass` layer under the translucent `Menu` colour, because Avalonia has no
  backdrop blur. Only the dialog and drop scrims blur the content beneath them.
- **Accessibility.** Status is always shown as text or an icon, not just colour. Fg2 and Fg3 contrast is 4.5:1 or better and
  covered by a test. Every icon button has an accessible name. Focus rings show on every control. Everything can be reached by
  keyboard.
- **Formatting.** Sizes like "365.5 MB", speeds like "2.8 MB/s", time left like "1m 12s", and dates like "Today, 22:59" /
  "Sep 24, 14:50" in 24-hour time.

## 18. System tray

- Click the icon to show or hide the main window.
- **Native menu.**
  - The countdown item, while a countdown runs.
  - Open AvaDM.
  - "Update available: X", when an update exists.
  - Each download in progress as a submenu with live progress and Pause / Resume, or "No downloads in progress".
  - Exit, which always fully quits.
- The tooltip shows the countdown while one runs.
- **Minimize to tray.** Closing the window hides it instead of quitting. Taskbar visibility is switched along with it to avoid a
  Linux and macOS rendering bug.
- **Lifecycle.** The process outlives its windows (`OnExplicitShutdown`) and has a single shutdown path. Quitting cancels the
  tray's DBus watcher cleanly without reporting a crash.

## 19. Desktop integration

- **Login autostart** using each OS's own mechanism: the `HKCU\…\Run` registry value on Windows,
  `~/.config/autostart/*.desktop` on Linux, and `~/Library/LaunchAgents/*.plist` on macOS. The real entry is read back each time
  instead of trusting a saved flag.
- **Linux applications-menu shortcut** (for the portable tar.gz): `~/.local/share/applications/avadm.desktop`, with the icon
  installed to `~/.local/share/icons/hicolor/256x256/apps/`.
- **AppImage-safe paths.** Autostart entries and shortcuts point at the real `.AppImage` file (`APPIMAGE`), not the temporary
  mount it runs from.
- **Self-repair at startup.** An enabled entry that no longer matches this build (a moved portable build, a new AppImage
  location, an entry from an older broken build) is rewritten. Entries are never created unless you asked for them.
- **Open file / open containing folder** through the OS's file handler and file manager.
- **Free disk space** check for the chosen folder.
- **Uninstall cleanup.** The Windows uninstaller runs `--unregister-autostart` to remove the Run entry.

## 20. Auto-update

- **Update check** against GitHub Releases on the `AvaDM-org/AvaDM` repo, silently at launch (can be turned off) or with
  Check now. Checks time out after 30 s.
- **Pre-release channel (opt-in).** The highest SemVer version wins, stable or pre-release (`0.4.4-rc.1` < `0.4.4`), and the
  update card and toast mark pre-releases.
- **Update toast** after a startup check finds an update. "Update now" opens Settings and starts the download.
- **One update card**, driven by a single state: Available, Checking, Up to date, Check failed, Downloading (bytes, speed and ETA,
  with Pause/Resume and Cancel), Paused, Verifying, Installing, Restarting, Finish manually, Cancelled and Failed (with Try again
  and Dismiss).
- **Detects how AvaDM was installed** from OS signals alone:
  - Windows: Inno Setup keys in HKCU or HKLM, or portable if neither exists.
  - Linux: `APPIMAGE`, then dpkg's file list, otherwise the tar.gz.
  - macOS: always the `.dmg`.
- **Full replacement updates, checked against `SHA256SUMS.txt`:**
  - Linux portable and AppImage: atomic same-folder renames, so the running file is safe to replace.
  - Windows portable: a generated PowerShell script waits for AvaDM to exit, then `robocopy`s the new files.
  - Windows installer: a silent re-run with `/ALLUSERS` or `/CURRENTUSER` and a relaunch hand-off (`/AVADMRELAUNCH=1`,
    run as the original user).
  - `.deb`: opens the release page or package manager.
  - `.dmg`: downloads and mounts the new image so you can drag it into Applications.
- **Safe relaunch.** The new build waits for the old process to exit, so the single-instance lock is never lost. If the
  install folder isn't writable, the update fails with an explanation. Leftover staging files are cleaned up after a failed
  update.

## 21. Logging and crash reporting

- **Rolling file log** (Serilog). The log folder is shown in Settings > Storage with Open folder.
- **Global exception handlers** on the AppDomain, the TaskScheduler and the UI thread.
- **Crash reporter.** Opens a pre-filled GitHub "new issue" page on the public tracker and shows the log file in the file
  manager.
- Cancelled tasks are treated as normal and are never reported as crashes.
- A skipped checksum check (an asset missing from SHA256SUMS) is logged.

## 22. Packaging and distribution

- **Six formats**, each self-contained and single-file (no .NET install needed):
  - Windows: an Inno Setup installer (you choose the folder, no forced admin rights, optional desktop shortcut) and a portable
    zip.
  - Linux: a portable tar.gz, an AppImage, and a `.deb` (refreshes the desktop and icon caches on install).
  - macOS: a `.dmg` with a `.app`, built separately for x64 and arm64 (unsigned).
- **No ICU dependency** (`InvariantGlobalization`), so it runs on any Linux distro. Numbers and dates use invariant formatting.
- **Release workflow.** Triggered by a `vX.Y.Z` tag. Builds every platform in parallel and creates a draft release in
  `AvaDM-org/AvaDM`, published by hand. The release notes come from CHANGELOG.md. It also produces `SHA256SUMS.txt`.
- **Pre-release tags** (`-rc.N`, `-beta.N`, `-alpha.N`) are published as GitHub pre-releases. The `.deb` uses `~rc.N` so a
  pre-release sorts before its final release.
- **Open source.** GPL-3.0; source, issues and releases all live in the public `AvaDM-org/AvaDM` repo. Version numbers
  restarted at 0.4.3 (the old 4.2.2 line shifted one place right); older releases were removed and live on in git history.

## 23. Console harness

A Terminal.Gui 2.x app that drives the engine directly. It shows overall and per-connection progress, logs and a command field.
It has a scheduler loop, and its commands are:

- `start <url> [dest] [chunks] [--resume|--overwrite|--rename <path>]`
- `pause`, `resume`, `cancel <id>`
- `speed <id> <bytesPerSec|off>`
- `globalspeed <bytesPerSec|off>`
- `setpath <dir>`
- `status [id]`
- `help`
- `quit` / `exit`

## 24. Developer tooling and tests

- **Debug-only UI harness** (not compiled into Release builds):
  - `--gallery`: every control and state, plus a contrast report.
  - `--demo --data <dir>`: one row per status plus real downloads from a throttled local server.
  - Scripted views: `--theme`, `--no-glass`, `--size`, `--select`, `--search`, `--dialog`, `--show`, `--page settings
    --spage N`, `--scheduler --queue N`, `--drop`, `--update N`, `--focus`, `--empty` and `--many N`.
  - `--shot out.png [--delay]`: renders the window to a PNG and exits.
- **Tests.**
  - `AvaDM.Core.Tests` (xUnit): DownloadManager and SpeedTracker.
  - `AvaDM.UI.Tests`: column layout, display statuses and formatting, theme parsing, contrast and keeping the static
    dictionaries in sync with the JSON, `LinkProbe`, `LinkExtractor` and queue text.
  - Release-script tests (`test-release-version.sh`, `test-release-workflow.py`) run the workflow's shell steps against a fixture
    repo.

---

## Not yet implemented

- Re-adding saved downloads automatically at startup (they show as Interrupted until resumed, or until auto-resume runs them).
- Resuming from inside a partly written chunk on retry, adjusting connection counts on the fly, and checking ETag /
  Last-Modified.
- Protocols other than HTTP(S): no FTP, BitTorrent or magnet links, no metalink mirrors or checksums. Metalink files are only
  read for their links.
- File names from `Content-Disposition`.
- A browser extension or link capture from the browser.
- Upload speed, a speed limit per queue, a download folder per queue, and fair sharing of the total limit between downloads.
- Code signing (Windows) and notarization (macOS).
- Localization.
- Queue commands in the console harness.
