# Changelog

All notable changes to AvaDM are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

Each released version below has a matching `vX.Y.Z` git tag. `.github/workflows/release.yml` reads
the section for the tag it is building and uses it as the GitHub Release notes, so **a release will
fail fast if its version has no section here**. Add the entry before pushing the tag.

## [0.4.6] - Unreleased

### Added

- Proxy settings, in Settings > Network. AvaDM can follow your system's proxy, use an HTTP or SOCKS5 proxy you enter
  (with a login if it needs one), or connect directly. The choice covers downloads, link checks and updates, and applies
  without a restart (#151).

### Changed

- On Linux, AvaDM now follows the proxy set in your desktop's network settings. It used to look only at the proxy
  environment variables. Choose **No proxy** in Settings > Network to keep connecting directly (#151).
- On Linux and macOS, AvaDM's database can only be read by your own user account (#151).

## [0.4.5] - 2026-12-22

### Added

- Two new built-in themes: **Cherry dark** (red) and **Grape dark** (purple) (#144).
- A theme designer in Settings > Appearance. Start from a ready-made palette or any theme, click a part of the live preview
  to change its colour, undo freely, and get a warning when text would be hard to read. Your themes can also be
  duplicated, exported and removed from their card's menu (#144).

### Changed

- The details of a running download show one progress bar for the whole file, with each connection filling its own part,
  instead of a row of separate small bars (#124).

### Fixed

- A download whose size the server doesn't give is no longer corrupted when the connection drops and AvaDM retries it.
  The retry used to add the whole file after the part already saved. Progress also no longer counts the dropped part
  twice (#105).
- A server that says it supports resuming but then sends the whole file to every connection no longer produces a broken
  file marked Completed: AvaDM starts over with a single connection. An empty answer is retried with the usual delay and
  limit instead of being requested again endlessly (#106).
- Files without an extension, such as `LICENSE`, are saved where you asked instead of inside new folders of the same
  name, and can be opened from the list again (#108).
- Two links with the same file name no longer write to the same file, and a file already in the folder is no longer
  replaced without asking. Add download asks what to do and offers a free name; Import downloads uses the free name,
  such as `file (2).zip`, by itself (#107).
- Automatic retries of a failed download now wait before each attempt, from 5 seconds up to 5 minutes, instead of all
  being used up at once. A short network outage no longer ends a download, and its row shows when the next try is
  (#113).
- A server that accepts the connection but never answers no longer leaves a download at Running forever. The first
  request now has the same timeout and retries as the rest of the download (#114).
- Downloads from servers that refuse the usual size check (HEAD) can now be resumed and use several connections, when
  the server supports it. They used to run as one connection of unknown size, even when Add download said the link
  supports resume (#115).
- A low speed limit no longer makes AvaDM think the server stopped sending, which dropped working connections and used
  up retries (#116).
- A disk or database error, such as a full or unplugged drive, no longer closes AvaDM and stops every download. It is
  shown as a message, and Add download and Import downloads stay open so you can try again (#117).
- Copy link and Copy folder path work again when AvaDM was started minimized, for example at login (#126).
- A queue set to Sleep when finished no longer also quits AvaDM: it is still running when the computer wakes up (#127).
- Linux: when started from another program that is an AppImage, AvaDM no longer takes that program's file for its own,
  which an update would have replaced (#128).
- Windows portable: updating works when the folder's path has non-English letters or characters such as `$` (#129).
- An update that can't be checked against the release's checksums is no longer installed (#130).
- AvaDM stays smooth with thousands of downloads. With 3,000 in the list the window used to stall every second, and
  sorting with a row selected or removing many rows at once could freeze it for over half a minute. Rows are now
  reused instead of drawn from scratch on every sort (#138).
- The arrow in the column header shows only on the column the list is sorted by (#138).

## [0.4.4] - 2026-12-08

### Fixed

- Add download and Import downloads now show and use the file's real name when the link doesn't end in it - the name
  the server sends (`Content-Disposition`) or the one at the end of a redirect - instead of a name guessed from the
  link such as `get` or `download`. A name you typed yourself is never replaced (#98).

## [0.4.3] - 2026-12-07

### Added

- The log (Settings > Storage > Open log folder) now records how each run ends: why AvaDM quit (tray Exit, closing the
  window, logout or shutdown, a queue's when-finished action, an update restart), termination signals, and a final
  "exited cleanly" line, so a log that stops before it shows the app died on the way out. The startup line now has the
  full version, the install type, the desktop session and the launch arguments, and crash reports carry the full version
  too (#91).
### Changed

- AvaDM is open source again, under the GPL-3.0 license: the source, issues and releases all live in
  [AvaDM-org/AvaDM](https://github.com/AvaDM-org/AvaDM) (#87).
- Version numbers restart below 1.0: every part shifts one place to the right, so the release after 4.2.2 is 0.4.3.
  The old releases were removed; their code is still in the git history. **A 4.x install does not offer 0.4.3 as an
  update** (it only offers a higher version number, and apt/dpkg see a downgrade too): install 0.4.3 by hand once.

### Fixed

- A queue's "when finished" action (quit, sleep, shut down) never ran if the queue also held a download that an earlier session had left
  Interrupted: that row was still counted as running, so the queue never counted as finished (#80). The check now looks at what is
  actually transferring. It also no longer fires in the gap between two automatic retries of a failed download, or while a sibling download is still saving its final state.
- When the action does run, the log (Settings > Storage > Open log folder) now records the command and, if the OS refuses it, the exit
  code and message.
- Quitting on Linux no longer logs a fatal "task was canceled" error and opens a crash report (#85). It came from the tray
  icon's DBus watcher being cancelled on shutdown. Cancelled-task exceptions anywhere (UI thread, unhandled, unobserved)
  are now treated as normal and never open the GitHub issue page; one that ends the app is still recorded in the log.
- On Linux (X11), AvaDM crashed whenever the session ended: logging out, rebooting, or shutting down to install updates
  (#89). Avalonia's session-management code used its connection to the session manager after freeing it; updated
  Avalonia to 12.1.6, which fixes it.
- A download from a server that rejects the size check (HEAD) no longer "completes" as a tiny truncated file with a
  progress of billions of percent: the size is treated as unknown, and a server sending more or less than the size it
  reported fails the download instead of silently cutting the file (#94).

## Earlier versions (old numbering)

The entries below are the releases made before the renumbering, under their original version numbers. Their releases
and tags no longer exist.

## [4.2.2] - 2026-10-05

### Added

- Ctrl+V on the Downloads page (when no text field has focus and no dialog is open) adds the links on the clipboard, like
  dropping them: one link opens Add download, several open Import downloads (#78).
- Import downloads has the same Start options as Add download: Start now or Add to queue, with the queue picker, Run once
  presets and "Pick date and time…". A Run once time puts all the links in one one-time queue (named after the first file,
  "+ N more"). Advanced options sets the number of connections for every link in the batch (#78).

### Changed

- The source code now lives in a private repository. Releases are published to `AvaDM-org/AvaDM`, the same address as
  before, so updates and download links keep working (#75).

## [4.2.1] - 2026-10-02

### Fixed

- On Windows 11 the top bar buttons, search field, filter and sort menus and the whole Settings sidebar ignored left-clicks, and
  clicking them repeatedly maximized the window (#69). Windows treated everything in those title-bar areas as the caption; the
  controls are now marked as interactive.

## [4.2.0] - 2026-10-02

### Added

- Settings, About & updates: "Include pre-release versions" (#70). With it on, the update check offers the newest release by
  version, stable or pre-release, so a build can be tried through the updater before it is released. Off by default.
- Release builds accept tags like `v4.2.0-rc.1` (also `-beta.N`, `-alpha.N`): the same artifacts, published as a pre-release. Stable tags
  are built exactly as before.

## [4.1.0] - 2026-10-02

### Changed

- The countdown before a finished queue quits AvaDM, sleeps or shuts down (#66) is now a small window in the
  bottom-right corner of the screen instead of a toast over the list. It shows a draining ring and the
  time left, with "Shut down now" (or "Sleep now" / "Quit now") and Cancel, and Esc cancels it. While it runs the
  status bar has a matching chip with its own Cancel, and the tray menu and tooltip show the time left. A download
  that starts or resumes during the countdown cancels it.

### Added

- Settings, Downloads, Queues: set how long that countdown lasts (5 to 600 seconds, 30 by default).

### Fixed

- Dragging several selected buttons or links from a web page onto the window now finds all their
  links (#64). Browsers put only the visible labels in the plain-text part of a multi-selection, so
  nothing was found; the HTML part is now read too, picking up `href` and any other attribute that holds
  a link.

## [4.0.0] - 2026-10-01

### Added

- The Settings sidebar has a footer with the running version and icon links to GitHub, support (heart) and the
  website.

- The Glass effect setting is now a 0–100% slider instead of an on/off switch (#61), so the window can be
  anything from solid to the theme's full glass. An existing on/off choice carries over as 100% or 0%.

- Tooltips throughout the app (#60): column headers explain sorting, moving and resizing; file names,
  folders, links, hosts, status details and errors show their full value on hover; filters, the speed
  limit chip and the detail panel buttons say what they do. Long tips wrap instead of overflowing.

- A global speed limit that bounds all downloads combined. It applies on top of any per-download
  limit (the tighter one wins), takes effect immediately on running downloads, and is also
  available from the console harness as `globalspeed <bytesPerSec|off>`.

- A download's own speed limit is now saved with the download, so it survives being queued,
  scheduled, resumed, or the app restarting. Queued and scheduled rows can have their limit edited
  from the Speed column too.

- The download database now has named queues under the hood: a `Queues` table with a built-in
  "Main queue", and every download belongs to a queue. Existing downloads all move to Main, and a
  backup of the database (`avadm.db.bak-v0`) is written next to it before the upgrade. Nothing
  changes in how downloads behave yet; this is groundwork for scheduled queues (#44).

- Queues now control when downloads start: each queue can cap how many of its downloads run at
  once, on top of the global limit, and a disabled queue holds its downloads back. Queued
  downloads can be moved between queues, reordered within their own queue, or started right away
  regardless of their queue's cap (the global limit still applies). Not visible in the app yet;
  the Scheduler screen comes later (#44).

- Queues can now have a schedule: repeat days, a start time and an optional stop time, in your
  local time (overnight windows and daylight-saving changes included). A queue only starts
  downloads inside its window. At the stop time running downloads go back to the queue, keep their
  progress, and continue at the next run. With no stop time a queue starts at its start time and
  runs until it has nothing left. Starting AvaDM inside a window starts the waiting downloads late;
  a window that passed while AvaDM was closed is skipped. Disabling a queue also stops its running
  downloads. Not visible in the app yet (#44).

- Deleting a queue can now move its downloads to the Main queue (the default), remove them from
  the list while keeping their files, or remove them and delete their files too (#44).

- Queues now announce when they are finished, so a "when finished" action (quit, shut down, sleep)
  can run after a countdown. A queue counts as finished when a download of it just ended and none of
  it is running or waiting for a free slot; completed, failed, cancelled, paused and scheduled
  downloads don't hold it back, and a failed one waits for its automatic retries. Core only: the
  action itself arrives with the Scheduler screen (#44).

- A download scheduled for later now waits in its own one-time queue instead of a special state:
  the queue starts it at that date and time and is removed again once its run is over and
  nothing in it is unfinished. Downloads scheduled by an earlier version are converted
  automatically (the database is backed up as `avadm.db.bak-v1` first). Until the Scheduler
  screen arrives such a download shows as plain "Queued", and the "Cancel schedule" menu item is
  gone: use Remove instead (#44).

- Downloads now remember when they last started and finished, how long they actually spent
  transferring (pauses, queue waits and gaps between sessions excluded, summed across resumes) and
  how many connections the final run used. The database moves to schema version 3 (a
  `.bak-v2` backup is written first). Downloads finished by older builds have no such data. The detail panel shows it for finished downloads.

- A new look for the whole app (UI redesign v2, #38). Two built-in themes, Dark glass and Frost, defined
  as small JSON files you can also write yourself and import from Settings > Appearance (or by dropping
  the file on the window); an optional glass effect that falls back to a solid look when your system
  can't blur; the Figtree font; and one icon set. The main window has a top bar with search and
  Status / Type / Sort menus with counts, 52 px rows with a status cell for every state, a bulk-action
  toolbar, a detail panel (General, Progress, Connections; finished downloads show how long they took
  and their average speed), and a status bar with the total speed, a **Speed limit** chip that applies
  at once, an "N interrupted · Resume all" chip, and the counts.

- Add download shows what the link is ("name · size · Supports resume", or why it can't be used), how
  much space is free, and lets you start now, add to a named queue, or pick a Run once time (in an hour,
  tonight, tomorrow morning, or any date and time). Import downloads checks every link and marks dead
  ones ("Link expired (404)").

- A Scheduler window to create queues, set repeat days, a start and stop time, a cap and what happens
  when a queue finishes; one-time queues are listed in their own group. When a queue finishes, AvaDM
  can quit, sleep or shut down the computer after a 30 second countdown you can cancel.

- Drag a link, text with links, or a .txt / .metalink file onto the window to add it; nothing starts
  until you confirm.

### Changed

- Settings > "Total Speed Limit" (formerly "Speed Limit") now sets the global limit. A value saved under the old meaning (a
  default applied to each new download) is now a cap on all downloads together, and is no longer
  copied into each download's own limit.

- Settings moved to five pages (General, Downloads, Appearance, Storage, About & updates) and **apply
  immediately**: there is no Save button any more, and an invalid value is shown next to its field.
  Update settings now live on About & updates, with one card for every update step.

- **Remove** and **Delete files** are now separate actions: Remove only takes a download out of the
  list and keeps its files; Delete files asks first and removes them from disk.

- Cancelling a download is explained honestly: it discards the partial file, so a cancelled download
  can only be restarted, not resumed.

- The quick-add box in the top bar is gone: use the clipboard button, Add download, or drop a link on
  the window. The "Progress %" column is now part of the Status column, and "Created" is called "Added".

### Fixed

- Select all froze the window on long lists (about 10 s for 3,000 downloads) because each row was selected one at a time; it is now a single step (about 20 ms).

- Esc clears the download selection.

- Choosing an option in the Status, Type or Sort dropdown, or in the queue picker, closed the menu without applying the choice.

- Column header titles had no padding inside their hover highlight; the text still lines up with the row cells but the highlight now has room around it.

- The tick in a checked checkbox sat off-centre; it is now centred in the box.

- A speed limit lower than the read size (for example a few KB/s) could stall a download
  forever instead of throttling it.

## [3.1.0] - 2026-09-24

### Added

- **Bulk import of download links.** ([#32](https://github.com/AvaDM-org/AvaDM/issues/32))
  - The advanced-add dialog has two new buttons, **"Import list from clipboard"** and **"Import
    list from file"**. Each reads one link per line (blank lines and `#` comments are ignored,
    duplicates collapse) and opens an import dialog listing the links found, each with a checkbox.
  - The dialog has an editable **Save to** folder (pre-filled with the default download folder, or
    whatever was typed in the advanced dialog) with a Browse button. **Start** adds every ticked link
    the same way the quick-add box does, so the download queue decides which start now and which wait.
  - Links that can't be added (e.g. already in your downloads for that folder) stay in the list with
    the reason, so you can untick them or change the folder and retry.

### Fixed

- **Settings weren't remembered between sessions.** ([#35](https://github.com/AvaDM-org/AvaDM/issues/35))
  Download folder, connections per download, speed limit, retries, retry delay, inactivity timeout,
  auto-retry attempts and **Max concurrent downloads** reset to their defaults every launch. Pressing
  **Save** on the Settings page now stores them, and they're restored at startup. The repository path
  stays per-session, and its box now shows the actual path as an editable value instead of a
  placeholder.
- **The window froze while several downloads were running.** The per-connection progress bar
  rebuilt all of its segment controls on every progress update, which pinned the UI thread once a
  batch of downloads (e.g. from a bulk import) was active. It now only rebuilds when the
  connection layout changes.

## [3.0.0] - 2026-09-14

### Added

- **A download queue with a configurable concurrency limit.** ([#25](https://github.com/AvaDM-org/AvaDM/issues/25))
  - New Settings field **"Max concurrent downloads"** (default 10, next to Connections per
    download). A download added beyond the limit is persisted as **Queued** instead of starting
    immediately, and starts automatically once a slot frees up - a running download finishing,
    failing, or being cancelled, or a running download being **paused** (pausing frees its slot
    for a queued download to start).
  - Queued rows can be reordered via their right-click menu's **"Move up in queue"/"Move down in
    queue"**.
  - New Settings toggle **"Automatically resume downloads on startup"** (off by default):
    resumes every download left running, paused, or queued the last time AvaDM closed. Whether
    on or off, a new toolbar **"Resume downloads"** button always resumes all of them at once on
    demand.
  - Lowering **"Max concurrent downloads"** below what's currently running re-queues the excess
    downloads (most recently started first) so they pick back up on their own once room exists
    again, rather than requiring a manual resume.
  - A queued download can now be paused too, holding it back until explicitly resumed - it's
    skipped when its turn comes up rather than needing to be removed from the queue.
- **Scheduled downloads: start a download automatically at a future date/time.** ([#26](https://github.com/AvaDM-org/AvaDM/issues/26))
  - The Add Download dialog's new **"Schedule for later"** toggle reveals a date/time picker (in
    local time). Submitting with a time set schedules the download instead of starting or
    queueing it immediately.
  - A scheduled download shows a clock icon and **Scheduled** status until its time arrives, at
    which point it hands off into the download queue from #25 exactly like a normal add - so the
    concurrency limit is always honored, even if the queue is already full when the schedule
    comes due.
  - Right-click a scheduled row for **"Cancel schedule"** - removes it outright, with no
    confirmation prompt, since nothing has been downloaded yet.
  - A pending schedule survives an app restart and fires at (or immediately after, if the time
    already passed while AvaDM was closed) the originally chosen moment.

## [2.1.0] - 2026-09-12

### Added

- **A toast notification now surfaces when the automatic startup check finds a new AvaDM version**,
  instead of the user having to notice the Settings page or the tray menu. ([#19](https://github.com/AvaDM-org/AvaDM/issues/19))
  - Its "Update now" button jumps to Settings and starts the update immediately, exactly as
    clicking Update Now there would.
  - The Settings page's update section now shows a progress bar for the download itself, with
    pause/resume/cancel controls (no open-folder/remove, unlike a download row - the update asset
    is a throwaway staging file). Cancelling deletes the partially-downloaded file immediately,
    without a confirmation prompt.
- **A "back to downloads" button on the Settings page**, next to the page title, using the same
  bundled svg icon set as the rest of the UI. ([#19](https://github.com/AvaDM-org/AvaDM/issues/19))

### Changed

- **Downloads-page and Add-Download icons now use a bundled svg icon set instead of OS/emoji
  glyphs.** ([#19](https://github.com/AvaDM-org/AvaDM/issues/19))
  - Pause, resume, cancel, open-folder, and remove in each download row; advanced-add, quick-add
  start, quick-add clipboard-paste, bulk-remove, and settings in the toolbar; the toast dismiss
  button; and the Add Download advanced-options disclosure indicator are now drawn from
  `Assets/svg/*.svg`-sourced vector icons instead of plain-text Unicode glyphs, which rendered
  inconsistently (or not at all) depending on the OS and installed fonts.

## [2.0.0] - 2026-09-03

The Downloads page has been rebuilt as a file-explorer-style table — a large enough change to
the primary screen to warrant a major version bump.

### Changed

- **The Downloads page is now a file-explorer-style table.** ([#19](https://github.com/AvaDM-org/AvaDM/issues/19))
  - **Two toolbar bars.** The top one has the search box, a `+` button for the full Add Download
    dialog, a quick-add link box (with a clipboard-paste button inside it and a start button) that
    downloads a pasted link straight to the default folder, a trash button that appears when
    downloads are selected, and the settings gear. The second bar is the column header.
  - **Chosen columns.** Name (always shown) plus Type, Size, Created, Speed, Progress %, Progress
    size, and Status. Right-click the header to show/hide columns or move them; drag a header, or
    the grip on its edge, to reorder or resize; click a header to sort, click again to reverse.
    Your column choice and sort survive a restart.
  - **Select and bulk-remove.** A checkbox on every row plus click / Ctrl+click / Shift+click
    selection and a header select-all. The trash button or the Delete key removes everything
    selected at once, through one dialog that lists the files and has a single "also delete the
    files from disk" option.
  - **Right-click a download** for open file, open containing folder, copy download link, and
    remove.
  - **One progress bar per download, no expander.** Instead of expanding a row to see each
    connection, the single progress bar now fills unevenly — each connection fills its own part of
    it. The row shows the bar only while the download is active.
  - **The per-download speed limit moved into the Speed column** (it used to live in the expanded
    row): for a running download the Speed cell shows the current speed and the active limit, and
    clicking it opens the limit editor.
  - The old All/Active/Completed/Failed filter tabs are gone; sort and search replace them.
- **The Add Download form now has a separate "File name" field.** Typing a link fills it in with
  the name derived from the URL (the same name the engine would have used), and it stays editable,
  so the file can be saved under a different name than the link's without renaming it afterwards.
  "Save to" is now just the destination folder.
- **"Chunks" is now called "Connections" everywhere it's shown** (matching the term other
  download managers use): the per-connection rows in an expanded download ("Connection 1",
  "Connection 2", …) and that row's show/hide tooltip, the Add Download advanced options, and
  "Connections per download" in Settings. The Add Download field's placeholder now names the
  actual default it falls back to instead of just saying "Default".

## [1.3.1] - 2026-09-03

### Fixed

- **A login-started (autostart) instance left a blank, content-less window** on Linux - just a
  titlebar and frame with the desktop showing through, whose close button did nothing (only the
  tray menu's Exit could get rid of it), exactly the symptom [1.2.2](#122---2026-08-31) and the
  first attempt at this fix both failed to solve. The `--minimized` login launch showed the main
  window and then hid it again immediately; on Linux an Avalonia window hidden before it has ever
  rendered comes back from a later `Show()` permanently unpainted and unresponsive. A `--minimized`
  launch now never shows the window at all, so the first time it opens (from the tray) is a genuine
  first paint.

- **AvaDM running blocked the system from logging out, rebooting, or shutting down**, with the
  desktop reporting "Logout canceled by ''". With "minimize to tray" enabled (the default), the
  window's close handler cancelled *every* close request - including the one the OS session
  manager sends each window on logout. It now only redirects a genuine user close to the tray and
  lets a shutdown close the window normally.

## [1.3.0] - 2026-08-31

### Added

- **Downloads from servers that don't report a size now work instead of crashing.** A missing
  `Content-Length` header used to throw and surface as a startup crash log (#7). AvaDM now falls
  back to a single, non-resumable stream and shows the size as "???" - with an indeterminate
  progress bar instead of one stuck at 0% - until the download finishes, at which point the real
  size fills in.

### Fixed

- **A slow-but-steady download could be killed and restarted from scratch over and over, never
  completing**, if its total transfer time happened to exceed the retry timeout. That timeout used
  to bound an entire attempt's duration rather than how long it went quiet, which is fatal to a
  non-resumable download (the case above, or a server that doesn't support Range requests): every
  retry there restarts from byte 0, so it would hit the same wall at the same point forever. It's
  now a genuine inactivity timeout, reset on every byte received, so only an actually-stalled
  connection gets retried.

### Changed

- Settings > "Per-attempt timeout" is renamed to "Inactivity timeout" to match the fix above -
  `DownloadSettings.DefaultPerAttemptTimeout` is renamed to `DefaultInactivityTimeout`.

## [1.2.2] - 2026-08-31

### Fixed

- **A minimized autostart launch (or the tray icon's hide/show) could leave the main window a
  blank, inert taskbar/dock entry on Linux and macOS**, with nothing ever drawn once it came back
  from `Show()` - the only way to get rid of it was closing it from that entry's own menu. This
  works around an underlying Avalonia rendering bug
  ([AvaloniaUI/Avalonia#2994](https://github.com/AvaloniaUI/Avalonia/issues/2994),
  [#18148](https://github.com/AvaloniaUI/Avalonia/issues/18148)) by toggling `ShowInTaskbar`
  alongside every `Hide()`/`Show()` pair (autostart, the tray icon's manual toggle, and
  close-to-tray). Windows already hides the taskbar entry on its own, so the extra toggle is a
  no-op there.

## [1.2.1] - 2026-08-22

Fixes the download progress bar jitter reported in #10, plus two related consistency bugs found
along the way.

### Fixed

- **Chunk progress bars visually jittered back and forth during a download.** The chunk row's
  layout had the progress bar sharing width with an auto-sized speed-text column; since the
  formatted speed string's length genuinely varies ("-", "45.2 KB/s", "1.2 MB/s", ...), every such
  change resized that column and visually squeezed or expanded the bar next to it, indistinguishable
  from the bar's own value moving even though it never did. The speed column is now a fixed width.
- **Resuming a download briefly wiped its progress to zero before snapping back.** A freshly
  started handle is returned before its own HEAD request/`.avadm`-footer read has finished, so a
  resumed row could get attached to a still-zero, chunk-less handle and momentarily show 0%/no
  chunks before the real (already-substantial) progress arrived and corrected it.
- **A download that failed and auto-retried could leave its row permanently stuck**, showing the
  stale failed state indefinitely while the replacement download kept running invisibly in the
  background - and a user resuming that stuck row could end up racing a second handle against the
  first on the same `.avadm` file. The row now re-syncs once its handle reaches any terminal state,
  and starting a new attempt for an id that already has an active handle now cancels the old one
  first.
- **Concurrent chunk-download threads could report progress to the UI out of order**, occasionally
  delivering a smaller, stale byte total after a larger one had already gone out.

## [1.2.0] - 2026-08-21

Shows which version you are running.

### Added

- **Settings > Updates now shows the running build's version**, so it's clear which version you're
  on after a self-update (nothing else about the install changes visibly, and an AppImage or
  portable build keeps whatever filename it was originally downloaded under).

## [1.1.2] - 2026-08-21

Fixes login autostart and the Linux applications-menu shortcut for AppImage builds.

### Fixed

- **The autostart entry and the Linux applications-menu shortcut pointed into a temporary AppImage
  mount.** Both were written from `Environment.ProcessPath`, which for an AppImage is a path inside
  the `/tmp/.mount_*` FUSE mount that exists only while that process runs. After a reboot the
  desktop reported `Could not find the program '/tmp/.mount_.../usr/bin/AvaDM.UI'`, the shortcut
  did nothing, and AvaDM did not start at login. Both entries now point at the real `.AppImage`
  file (the same `APPIMAGE` resolution the updater already used), and the menu shortcut's icon is
  installed to `~/.local/share/icons/hicolor/256x256/apps/avadm.png` instead of being referenced
  inside that same temporary mount.
- **Existing broken entries repair themselves.** At startup AvaDM rewrites an autostart entry or
  menu shortcut that no longer matches where it actually lives — which also covers a portable build
  that was moved or an AppImage that was replaced at a new path. Entries the user turned off stay
  off.

## [1.1.1] - 2026-08-21

Repairs the auto-updater, which was broken or incomplete on four of the six distribution channels.

### Fixed

- **AppImage updates failed with `Read-only file system`.** The updater resolved its own location
  via `Environment.ProcessPath`, which for an AppImage points inside the temporary read-only FUSE
  mount the AppImage runtime unpacks itself into, rather than at the `.AppImage` file on disk. It
  now uses the `APPIMAGE` environment variable.
- **Linux portable (tar.gz) updates always failed.** The downloaded archive is gzipped, but was
  handed to a reader that only accepts an uncompressed tar stream, so extraction threw
  `EndOfStreamException` before anything was installed.
- **Linux updates left no running app.** The replacement build was launched while the old process
  still held the single-instance lock, so it treated itself as a duplicate launch and exited — and
  then the old process exited too. The relaunch now waits for the old process to terminate first.
- **Windows per-machine installs were treated as portable.** Channel detection only looked in
  `HKCU`; an installation into Program Files records itself in `HKLM`, so those builds were routed
  down the portable path and tried to overwrite Program Files without elevation.
- **The Windows installer never restarted AvaDM after a silent update.** The installer's launch
  entry is skipped during silent runs, so an update ended with the app closed and nothing to
  reopen it.
- **The Windows installer could not elevate for a per-machine update**, causing the update to fail
  on file copy. It is now told explicitly whether to request administrator rights.
- Update staging files are cleaned up when an update fails, instead of being left behind next to
  the application.

### Changed

- An update now fails with an explanatory message when the install directory is not writable,
  rather than exiting the app and never returning.
- Update *checks* time out after 30 seconds. Previously a hung request could leave "Check for
  Updates" disabled for the rest of the session. Update *downloads* remain unbounded.
- Skipped checksum verification (a release with no `SHA256SUMS.txt` entry for an asset) is now
  recorded in the log instead of passing silently.

### Known issues

- Because the bugs above live in the *shipped* updater, **1.1.0 users on the AppImage and Linux
  portable channels cannot reach this release through in-app update** and need to download it
  manually, once. Windows installer users may find the app does not reopen after updating;
  relaunching it manually completes the update. Later releases update normally on every channel.

## [1.1.0] - 2026-08-21

### Added

- Single-instance enforcement: launching AvaDM while it is already running now brings the existing
  window to the front instead of doing nothing.
- A GitHub link in Settings.

## [1.0.0] - 2026-08-21

First release.

### Added

- Segmented, multi-connection HTTP download engine with pause, resume, cancel, retry with
  exponential backoff, and per-download speed limiting.
- Resumable downloads across restarts via an `.avadm` working-file footer, and a SQLite index of
  download records.
- Avalonia desktop UI: downloads list with status filters, debounced search, per-chunk progress,
  and a settings page.
- System tray icon with per-download progress and inline pause/resume, plus optional
  minimize-to-tray.
- Start-with-system autostart and a Linux desktop shortcut.
- In-app auto-update against GitHub Releases, with SHA-256 verification of downloaded assets.
- Crash reporting and rolling file logs.
- Packaging for six formats: Windows installer and portable zip, Linux tar.gz, AppImage and `.deb`,
  and macOS `.dmg` (x64 and arm64).

[Unreleased]: https://github.com/AvaDM-org/AvaDM/compare/v2.0.0...HEAD
[2.0.0]: https://github.com/AvaDM-org/AvaDM/compare/v1.3.1...v2.0.0
[1.3.1]: https://github.com/AvaDM-org/AvaDM/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/AvaDM-org/AvaDM/compare/v1.2.2...v1.3.0
[1.2.2]: https://github.com/AvaDM-org/AvaDM/compare/v1.2.1...v1.2.2
[1.2.1]: https://github.com/AvaDM-org/AvaDM/compare/v1.2.0...v1.2.1
[1.2.0]: https://github.com/AvaDM-org/AvaDM/compare/v1.1.2...v1.2.0
[1.1.2]: https://github.com/AvaDM-org/AvaDM/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/AvaDM-org/AvaDM/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/AvaDM-org/AvaDM/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/AvaDM-org/AvaDM/releases/tag/v1.0.0
