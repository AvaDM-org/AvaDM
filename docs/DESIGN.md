# AvaDM design guide

The single source of truth for how AvaDM looks and behaves. Read this before touching any view, style, theme or dialog. If a change is not covered here, follow the principles, then add the decision to this file in the same change.

Rules that apply to every UI change:

1. No raw colors, sizes or radii in views. Everything comes from `Themes/` (colors) and `Styles/` (control themes).
2. Reuse a control style before creating a new one. New controls must be added to the component list below.
3. Every icon-only button needs `AutomationProperties.Name`.
4. Verify with the Avalonia MCP screenshot tool in Dark glass and Frost, with long file names, an empty list and a very long list.

## Instructions for Claude Code

Add this to `CLAUDE.md`:

```
## UI work
Before changing any view, style, control or theme, read DESIGN.md.
Use only the tokens, control styles and layout metrics it defines. Never hard-code colors, font sizes,
spacing or corner radii in AXAML; reference resource keys. Check every UI change in both built-in themes
and with the glass effect off. If DESIGN.md does not cover a case, extend it in the same commit.
```

## Status of this document

The mockups (a Claude design canvas called "AvaDM main window") were made in a browser, so widths and blur are approximations of what Avalonia will render. Where something is a proposal rather than something drawn in a mockup, it is marked **(proposed)**. Where the intent is unclear, it is listed under "Open questions" at the end. Anything the codebase can answer (units, existing settings, how notifications are delivered) is for Claude Code to settle by reading the code and then updating this file, not for asking the owner.

**Reconciled with the code on 2026-10-01.** The old Stage 0 addendum has been folded into the sections it belongs to; section 13 now lists only the build gaps. **Where this file and the code disagree, the code wins, and this file must be corrected in the same change.** The mockup canvas now has 46 boards (23 screens in two themes) that match the core's queues, run-once queues, speed limits and download states.

## 1. Principles

1. **One accent, and color means something.** Teal (`Accent`) marks the primary action, the running state, progress and selection. Green (`Ok`) is completed, amber (`Warn`) is paused or a warning, red (`Bad`) is failed or destructive. Nothing else is colored. Never use color as the only signal: status always has a word or icon too.
2. **Structure comes from space, not boxes.** Hairline dividers only. No borders around rows. No box inside a box, except grouped settings and the detail panel.
3. **Show what matters, reveal the rest.** Row actions appear on hover or selection. Details live in the bottom panel. Advanced options are collapsed. Never show every option at once.
4. **The control matches the question.** On/off is a switch, never a pair of buttons. One of a few choices is a segmented control. A number is a stepper. A long list is a dropdown. A path is a text field with a folder icon inside.
5. **Everything is a token.** A theme is nothing but a set of color tokens (section 3). Glass is an effect on top of tokens and must have a solid fallback.
6. **Quiet chrome.** The interface should feel calm: FDM's structure, Apple-style restraint, generous whitespace.

References the owner likes: Free Download Manager (layout, bottom detail panel, bulk toolbar, grouped settings), Telegram Music on macOS (quiet chrome, hover actions, accent only for "now playing"), the Cracker dashboard (minimal, whitespace, one accent on action tiles).

## 2. Screens and their mockup boards

Every screen is drawn twice, Dark glass on the left of the canvas and Frost on the right, so both themes can be compared row by row. The canvas is grouped by flow (Main window, Drag and drop, Add and import, Scheduler and queue finished, Settings, Updates). Light boards use the same file name plus `Light`; the light Main board is the file `Frost`.

| Screen | Dark glass board | Frost board | Notes |
|---|---|---|---|
| Main window, default | Main | Frost | Sorted by status, running download selected, one row hovered |
| Status filter open | Filters | FiltersLight | Dropdown menu with counts |
| Several downloads selected | Selection | SelectionLight | Toolbar switches to bulk actions |
| Completed download selected | Completed | CompletedLight | Detail panel for a finished download, hover actions on another row |
| Every display status | States | StatesLight | One row per status (section 4, status cell) |
| Row context menu | ContextMenu | ContextMenuLight | Menu on a queued row |
| Total speed limit popover | SpeedLimit | SpeedLimitLight | Opened from the status-bar chip |
| Dragging a link over the window | Drop | DropLight | Blurred window plus dashed border |
| Dragging something without a link | DropNoLink | DropNoLinkLight | Same, amber, nothing to import |
| Add download, start now | AddDownload | AddDownloadLight | |
| Add download, queued | AddDownloadScheduled | AddDownloadScheduledLight | "Add to queue", queue shown, advanced options open |
| Add download, queue picker open | QueuePicker | QueuePickerLight | Queues plus "Run once" presets, opens upward |
| Add download, pick date and time | PickDateTime | PickDateTimeLight | Second page of the queue picker: month calendar plus hour and minute steppers, opens upward |
| Import downloads | ImportDownloads | ImportDownloadsLight | From clipboard, file or drop |
| Scheduler window | Scheduler | SchedulerLight | Queues, one-time queues, recurrence, stop time, cap, when-finished action (section 9) |
| Queue finished, countdown, main window open | Countdown | CountdownLight | Countdown window at the screen's bottom-right plus the status-bar chip (section 9) |
| Queue finished, countdown, AvaDM in the tray | CountdownTray | CountdownTrayLight | Same window above a desktop taskbar, no AvaDM window |
| Settings, General | SettingsGeneral | SettingsGeneralLight | |
| Settings, Downloads | SettingsDownloads | SettingsDownloadsLight | |
| Settings, Appearance | SettingsAppearance | SettingsAppearanceLight | The selected theme card follows the board's theme |
| Theme designer | ThemeDesigner | ThemeDesignerLight | Opened from Settings, Appearance (section 7). The accent is selected, so the parts using it are outlined |
| Settings, Storage | SettingsStorage | SettingsStorageLight | Read-only paths with "Open folder" |
| Settings, About & updates | SettingsAbout | SettingsAboutLight | Update download in progress |
| Update available notification | UpdateNotice | UpdateNoticeLight | Toast with "Update now" |

Not drawn: the Progress and Connections tabs of the detail panel, the tray menu (native), the confirmation dialogs (specified in section 4), the other updater states (section 6), empty list and first run, the Type menu, filter empty states.

## 3. Tokens

### Colors

Values are in Avalonia order `#AARRGGBB` (alpha first). The same values are in `dark-glass.theme.json` and `frost.theme.json`.

| Token | Dark glass | Frost | Use |
|---|---|---|---|
| Glass | `#9910151C` | `#9EFFFFFF` | Window background when glass is on |
| Edge | `#1AFFFFFF` | `#BFFFFFFF` | 1px outline around the window |
| Fg | `#FFEEF3F6` | `#FF14212B` | Primary text, values |
| Fg2 | `#CCEEF3F6` | `#CC14212B` | Secondary text, icons, inactive controls |
| Fg3 | `#99EEF3F6` | `#9E14212B` | Helper text, paths, column headers, labels |
| Hair | `#12FFFFFF` | `#1A14212B` | Hairline dividers |
| Line | `#21FFFFFF` | `#2414212B` | Control borders |
| LineStrong | `#57FFFFFF` | `#6114212B` | Unchecked checkbox border, dashed outlines |
| Field | `#0FFFFFFF` | `#B2FFFFFF` | Text field and segmented-control background |
| Surface | `#12FFFFFF` | `#BFFFFFFF` | Buttons, tiles, grouped settings |
| Sel | `#2656BDDC` | `#1F1F7A99` | Selected row, selected list item |
| Hover | `#0DFFFFFF` | `#0A14212B` | Hovered row, hovered menu item |
| Bar | `#09FFFFFF` | `#66FFFFFF` | Top bar and status bar background (a step lighter than the list) |
| Panel | `#4C060A0F` | `#1214212B` | Detail panel, settings navigation and scheduler queue list (a step darker than the list) |
| Track | `#21FFFFFF` | `#1A14212B` | Empty part of a progress bar, switch off state |
| Accent | `#FF56BDDC` | `#FF1F7A99` | Primary action, running, progress, selection |
| OnAccent | `#FF04202A` | `#FFFFFFFF` | Text and icons on Accent |
| Ok | `#FF5FD8A0` | `#FF147A4E` | Completed |
| Warn | `#FFF0B45A` | `#FF9A6100` | Paused, invalid link |
| Bad | `#FFFF8A8A` | `#FFB3261E` | Failed, destructive |
| Menu | `#E61C222B` | `#EBFFFFFF` | Dropdown menus and dialogs |
| Scrim | `#6B080C11` | `#80E2EBF3` | Layer behind dialogs and the drop overlay (dark dim on Dark glass, pale wash on Frost) |

Rules:
- **Bars must be told apart in both themes.** The window has three tonal levels: the list and content area is the base (`Glass`); the top bar and status bar sit one step lighter (`Bar`); the detail panel, settings navigation and scheduler queue list sit one step darker (`Panel`). The column header stays on the base with only a hairline under the top bar. Each bar also keeps its 1px `Hair` divider. On Frost `Panel` is a dark tint, not white, because a white tint over a white glass window is invisible. Any new theme must keep `Panel` visibly darker and `Bar` visibly lighter than `Glass`.
- Contrast for text: `Fg2` and `Fg3` must stay at 4.5:1 or better on the window background. Test with glass on and off.
- The accent on Frost is deliberately darker than on Dark glass so white text stays readable on it.
- The desktop wallpaper drawn in the mockups is only there to show blur. It is not part of the app.

### Typography

Font: Figtree (open license). Embed it as an Avalonia resource, fall back to the system sans-serif. Avalonia has no text-transform, so write uppercase strings in uppercase in the resources, and `LetterSpacing` is in pixels (0.06em at 11px is about 0.66). Use tabular figures for anything numeric (sizes, speeds, percentages, dates) so columns don't jitter; check that `FontFeatures="+tnum"` works with the embedded font.

| Role | Size / weight |
|---|---|
| Page title (settings) | 24 / 700 |
| Drop overlay title | 24 / 700 |
| Dialog title | 18 / 700 |
| Detail panel title | 16 / 700 |
| Download name in a row | 13.5 / 600 |
| Body, controls, buttons | 13 / 500 (primary buttons 700) |
| Row secondary values | 12.5 |
| Helper text, field labels | 12 (labels 600, in `Fg3`) |
| Row path, sub-status | 11.5 |
| Column headers, section headings | 11–12 / 600–700, uppercase, letter-spacing 0.06em |

### Spacing and shape

- Spacing scale (px): 4, 6, 8, 10, 12, 14, 16, 20, 24, 28. Do not use other values.
- Corner radius: 5 (checkbox), 8 (small buttons, segmented inner item, icon button in a row), 9–10 (buttons, fields, dropdown triggers, file tiles), 12 (list boxes, queue items, info bars), 14 (window, grouped settings, menus), 16 (large tiles, theme cards, detail-panel tile), 18 (dialogs).
- Control heights: 36 (buttons, dropdown triggers, search, stepper), 38 (text fields), 32 (segmented item; the framed control is 40 outside), 30 (small text button), 28 (icon button inside a row or panel), 22 (status-bar chip).
- Elevation: window shadow `0 30 80` at 45% black on Dark glass and `0 30 70` at 25% blue-grey (`#28 3C 5A`) on Frost. Menus, toasts and dialogs use the `Menu` color with a shadow of `0 18 50` at 35% black (dialogs `0 30 80` at 50% black) on Dark glass and the same offsets at 22% and 28% blue-grey on Frost. Shadows are not theme tokens: pick the dark or light set from the theme's `variant`. In the mockups the dialog scrim is `Scrim` with a 12px blur, the drop overlay uses 21px, and glass windows, menus and toasts blur what is behind them by 45px. **Avalonia cannot blur what is behind an element** (`BlurEffect` blurs the element it is on). In the app: window glass comes only from the OS (`TransparencyLevelHint`); menus, popovers and toasts use the translucent `Menu` color with no blur; the dialog and drop scrims blur the content layer beneath them with `BlurEffect`, only while the overlay is open (cost on long lists). The window shadow only works in a fully transparent borderless window and many Linux compositors ignore it, so it is optional.
- Motion **(proposed)**: 120–160 ms ease-out for hover, selection and switches; 200 ms for overlays and dialogs; no motion when the OS asks for reduced motion.

### Glass

- Window background is `Glass` with a blur behind it. In Avalonia set `TransparencyLevelHint` to acrylic/blur with a fallback list, then read `ActualTransparencyLevel`: if it comes back as none, switch to the solid look automatically.
- Solid look: replace `Glass` with the theme's `solidFallback.Glass` value. The other translucent tokens sit on top of it and stay valid.
- The user sets the strength with a slider (Settings > Appearance > Glass effect): the window colour is a per-channel blend from `solidFallback.Glass` (0%) to the theme's `Glass` (100%), so it is never more transparent than the theme defines and the Fg2/Fg3 contrast rule still holds. 0% is the solid look. An old on/off setting migrates to 100 / 0. On Linux, blur depends on the compositor, so glass must never be required for the UI to be readable.

## 4. Main window

Metrics come from a 1120 x 740 mockup window. Suggested minimum size **(proposed)**: 900 x 560, where the name column absorbs all shrinking.

```
+--------------------------------------------------------------+
| Top bar (64)                                                 |
| Column headers (36)                                          |
| Download list (fills the rest)                               |
| Detail panel (176, closable)                                 |
| Status bar (32)                                              |
+--------------------------------------------------------------+
```

The top bar doubles as the title bar (extend the client area into the decorations); window controls sit at its right edge.

### Top bar

Padding 0 20, gap 12. Left to right:

1. **Search** field, 250 wide, 36 high, with a search icon and a "Ctrl K" hint **(proposed shortcut)**.
2. Divider (1 x 20).
3. Dropdown triggers: **Status**, **Type**, **Sort**. A trigger shows a `Fg3` label, then the current value in 600 weight, then a chevron. The trigger of an open menu gets an `Accent` border and `Sel` background.
4. Flexible space.
5. **Clipboard** icon button (adds a link from the clipboard), primary **Add download** button, **Settings** icon button, window controls.

Removed from the old design: the "+" button and the inline link field. Adding a link happens through the Add download button, the clipboard icon, pasting a link anywhere in the window **(proposed)**, or dropping one on the window.

**Status menu**: width 232, radius 14, title "Filter by status", items 36 high: All, Running, Paused, Queued, Failed, Completed. Each item has a check slot on the left, a colored dot (hollow for All and Queued), the label, and a right-aligned count. Single-select **(proposed)**. The filter is a view-model feature, not a core query. Mapping from the core's states: **Running** = Pending + Running; **Paused** = Paused + QueuedPaused; **Queued** = Queued (including downloads waiting for a start time); **Failed**; **Completed**. **Interrupted** and **Cancelled** get their own items after Completed, shown only while at least one download is in that state (not drawn). The Type menu follows the same pattern with All, Video, Audio, Archive, Disk image, Document, Other, derived from the file extension **(proposed)**; the core has no categories.

**Sort menu** values: Newest first (default), Name, Size, Status, Speed **(proposed list)**. Status order is Running, Paused, Queued, Failed, Completed. Clicking a column header also sorts, and the active header turns `Fg` with an arrow; the Sort trigger and header always agree.

Filters and search combine (all must match). Show the count of visible items in the status bar when a filter is active **(proposed)**.

### Selection mode

When one or more rows are ticked, the search, filter and sort controls are replaced by:

`[mixed checkbox] N selected | Resume | Pause | Open folder | Remove (Bad text) | ..flexible.. | Clear selection | Add download | Settings`

Resume and Pause are disabled (40% opacity) when nothing in the selection can use them. **Remove** takes the items out of the list and keeps the files. Deleting files is a separate, confirmed action ("Delete files…" in the row menu and in the multi-select detail panel), see "Menus and confirmations". Leaving selection mode restores the normal bar.

### Column header and rows

Column widths (px): checkbox 40, **Name flexible**, Size 84, Status 210, Speed 104, Added 116, actions 96. Header height 36, padding 0 20. List has 12 side padding; each row is 52 high with 1px vertical margin (54 pitch), 8 horizontal padding, radius 10.

Default columns are Name, Size, Status, Speed, Added. The old design also had Progress %, Progress size and Type; keep the existing header context menu (Move left, Move right, Show columns) and offer Type and Progress size there as optional columns. "Created" is now labeled **Added**.

**Name cell**: a 34 x 34 file tile (radius 9) with the extension in 9.5 / 700, then the name (13.5 / 600) with the folder path under it (11.5, `Fg3`). Names truncate in the **middle**: keep the last 14 characters visible so part numbers and extensions never disappear. Long paths truncate at the end.

**Status cell** by display status. The core stores nine `DownloadState` values (Pending, Running, Paused, Completed, Failed, Cancelled, Queued, QueuedPaused, and the retired Scheduled) as raw integers, so new members only go at the end. A one-time scheduled download is now simply a Queued download in a run-once queue. The UI shows these display statuses; the `States` board draws all of them:

| Display status | Core state | Line 1 | Line 2 |
|---|---|---|---|
| Running | Running | 6px bar in `Accent` plus percentage | "Running" (`Accent`, 600) then "1m 12s left" |
| Starting | Pending | indeterminate 6px bar | "Starting…" (`Accent`, 600) |
| Paused | Paused | 6px bar in `Fg3` plus percentage | "Paused" (`Warn`, 600) |
| Paused, on hold | QueuedPaused | "Paused" (`Warn`, 600) | "On hold in Main queue" (the queue's name) |
| Queued | Queued | "Queued" (`Fg2`, 600) | "Waiting for a free slot" |
| Queued, with a start time | Queued in a run-once or timed queue | clock icon plus "Queued" (`Fg2`, 600) | "Starts Oct 2, 01:00", from the queue's date and start time |
| Interrupted | Pending, Running, Paused or Queued with no live handle in this process (derived in the UI, not stored) | alert icon plus "Interrupted" (`Warn`, 600) | "Not running in this session" |
| Failed | Failed | alert icon plus "Failed" (`Bad`, 600) | the reason, e.g. "Connection reset by peer"; while an automatic retry is waiting, "Retrying in 12 s" |
| Cancelled | Cancelled | x icon plus "Cancelled" (`Fg3`, 600) | "Progress discarded" (the core deletes the `.avadm` working file on cancel) |
| Completed | Completed | check icon plus "Completed" (`Ok`, 600) | none |

Speed shows the current speed for running downloads, otherwise an em dash in `Fg3`. When a limit is holding a running download back, a small gauge icon next to the speed has a tooltip ("Limited to 2 MB/s (this download)" or "Limited by the total speed limit") **(proposed, not drawn)**.

**Row states**: default (transparent), hover (`Hover`), selected/focused (`Sel`, drives the detail panel), ticked (`Sel`, multi-select). Checkboxes are always visible in the first column.

**Row actions** (28 x 28 icon buttons on a `Surface` background, right-aligned, visible only on hover or selection):

| Display status | Actions |
|---|---|
| Running, Starting | Pause, Cancel, Open folder |
| Paused | Resume, Cancel, Open folder |
| Paused, on hold | Resume, Cancel |
| Queued (with or without start time) | Start now, Cancel. Start now bypasses the queue's open/enabled state and its cap, never the global cap (`StartNowAsync`) |
| Interrupted | Resume |
| Failed | Retry (this is Resume on a failed row; a manual resume resets the automatic-resume count), Remove |
| Cancelled | Restart (a fresh download of the same link), Remove |
| Completed | Open folder, Remove |

Double-clicking a completed row runs the user's setting (Open file or Open containing folder). Double-clicking any other row opens the detail panel **(proposed)**.

### Detail panel

176 high, top hairline, `Panel` background, closable. Tabs (40 high): General, Progress, Connections; only General is drawn, the others are **(proposed)** to hold the segment map and connection list.

General layout: 64 x 64 tile (radius 16), then a column with title (16 / 700), a path line (folder icon, path, copy button, "·", source host), an 8px progress bar, and a row of stats (label 11 `Fg3`, value 13 / 600, gap 34). A 150-wide action column sits on the right. The core stores start time, finish time, connection count and active time per download, so Took, Average speed and Connections are real for finished downloads. The per-download speed limit is shown as a stat ("Limit: 2 MB/s" or "No limit") and edited from "Speed limit…" in the row menu.

| Variant | Progress bar | Stats | Actions (top to bottom) |
|---|---|---|---|
| Running | one bar for the whole file; each connection fills its own part of it from where that part starts, with no gaps or dividers, `Accent` | Downloaded, Speed, Remaining, Connections, Added | Pause, Cancel (danger), Open folder (text) |
| Completed | full bar in `Ok` | Size, Average speed, Took, Connections, Added | Open file (primary), Open folder, Remove (text) |
| Multiple selected | full bar in `Ok` when all done | Total size, Status, Location, Added | Open folder, Remove from list, Delete files (danger) |

### Status bar

32 high, `Bar` background, top hairline. Left: download speed (the sum of running rows; there is no upload speed, the core does not measure it), then the **Speed limit** chip. The chip reads "Speed limit: Off" in `Fg2`, or "Speed limit: 5 MB/s" with an `Accent` border and `Sel` background while a total limit is on. It opens the **total speed limit popover** (`SpeedLimit` board, 320 wide, opens upward): title "Total speed limit", a switch, a MB/s field, and the line "Applies right away". Next comes a quiet **Scheduler** chip (clock icon, 12px, `Line` border, `Fg2`) that opens the Scheduler window. While some downloads are interrupted, a `Warn` chip "N interrupted · Resume all" follows and runs the existing "Resume all interrupted" action (drawn on the `States` board). While a queue-finished countdown runs, a `Warn` countdown chip joins them (see section 9). Right: counts such as "1 running · 1 paused · 1 queued · 1 failed · 4 completed", or "3 of 8 selected" in selection mode.

### Speed limits

There are two limits and they combine; **the tighter one wins**.

- **Total limit** (status-bar chip and Settings > Downloads > "Limit total speed"): one shared limiter for every download (`DownloadManager.SetGlobalSpeedLimit`), applied live and persisted. Stored in bytes/s, edited in MB/s (1 MB = 1,048,576 bytes, 0.1 to 10000). Tokens are handed out first come, first served; there is no fairness logic, so never promise an even split between downloads.
- **Per-download limit** (Add download > Advanced options > "Limit this download", and "Speed limit…" in the row menu): one token bucket per download, shared by all its connections (it limits the download's speed, not each connection). It is a cap inside the total limit: it can be lower than the total but never raises it. It can be changed while the download runs.
- There is no per-queue speed limit and no per-queue folder.
- The two are named differently everywhere: "Limit total speed" and "Limit this download".

### Menus and confirmations

**Header context menu** (right-click on the column header): Move left, Move right, Show columns (per-column toggles; Name is pinned). Columns can also be dragged, resized by an edge grip, and sorted by clicking. Every column, Name included, has a grip on its right edge: the edge follows the pointer and the columns after it shift. The first drag fixes Name's width (until then it is flexible and absorbs window resizes); Name's minimum is 220 px, the others' 48 px. The table never caps growth at the window width - header and list share one horizontal scroller. Order, visibility and sort are saved as JSON; widths are not.

**Row context menu** (`ContextMenu` board; `Menu` panel, 244 wide, items 36 high; show only items that apply to the row): Start now (queued rows), Pause or Resume, Open file (completed rows), Open containing folder, Copy download link, Speed limit…, Move up in queue and Move down in queue (queued rows only), Cancel schedule (rows waiting for a start time), then a divider, **Remove** (right hint "Del") and **Delete files…** (`Bad`). The Delete key removes the selection.

**Tray menu** (native, unchanged): Open AvaDM; "Update available: X" (only when an update exists); each in-progress download as a submenu with live progress and Pause/Resume; "No downloads in progress" when empty; Exit (a real shutdown).

**Confirmations** use the dialog shell (section 5), 480 wide:
- *Cancel download*: "Keep downloading" and "Cancel download" (danger). Cancelling deletes the `.avadm` working file, so the download cannot be resumed afterwards (only restarted); the dialog says so.
- *Remove*: takes the download out of the list and keeps the files. With several selected, list the names. No delete-files option here (this replaces today's "Also delete the downloaded file" checkbox).
- *Delete files…*: its own dialog, "Delete N files from disk? This can't be undone." with Cancel and "Delete files" (danger), for one or many.
- *Delete queue* (Scheduler): ask what happens to its downloads: Move to Main queue (default), Remove from list, Remove and delete files.

### Tooltips

Audience is non-technical, so anything that is not self-explanatory or can be cut short explains itself on hover. One `ToolTip` theme (`Menu` fill, `Line` border, radius 8, wraps at `WidthTooltipMax` = 360) covers all of it.

- **Truncated text shows its full value**: file names, folders (the full path, not the `~` form), source links (the full address on the host in the detail panel), status details, errors, queue names, probe lines and read-only paths. Only text that can be cut gets one; never repeat a value that is always fully visible.
- **Column headers** say that the column sorts on click, moves by dragging and resizes from its right edge (the Name header only resizes); each resize grip says "Drag to resize this column".
- **Controls that are not obvious** get one plain sentence saying what they do and what stays safe ("The files stay on your computer"): filters, sort, selection toolbar, status-bar chips, detail panel tabs and buttons, queue switches.
- Icon-only buttons keep a short tip that matches their `AutomationProperties.Name`.
- Plain language, no jargon, one or two sentences, no trailing period on a bare label.

### Selection and keyboard

Multi-select with click, Ctrl, Shift, the checkbox or select-all. Delete removes the selection. Search is debounced at 250 ms and matches URLs as well as names. Esc, Enter and Ctrl+Enter work in dialogs.

### Drag and drop

Dragging a link, text containing links, or a `.txt` / `.metalink` file over the window shows an overlay across the whole window: `Scrim` with a 21px blur, a 14px inset, a 2px **dashed** `Accent` border (radius 18), a 76px icon tile, the title "Drop to add download", a hint line, and a pill "N links found" **(count is optional, only if the text can be read during the drag)** with "Release to review them before anything starts".

If nothing usable is found, the same overlay turns `Warn` with "No link found in this item".

Dropping opens the Import downloads dialog (several links) or Add download prefilled (one link). Nothing starts without confirmation.

## 5. Dialogs

Shared shell: modal, `Scrim` with a 12px blur behind, dialog on `Menu` color, radius 18, 1px `Line` border. Padding 24. Title 18 / 700 top-left, close button top-right. Footer (16 24 20, top hairline): a short `Fg3` hint on the left, buttons on the right with Cancel first and the primary action last. **Esc** cancels, **Enter** or **Ctrl+Enter** confirms. Fields are 38 high with 12 horizontal padding; labels are 12 / 600 `Fg3` above the field, with an optional right-aligned hint.

### Add download (540 wide)

Header has an **Import list** menu (from clipboard, from file). Fields, in order:

1. **Link**, with a paste-from-clipboard icon inside. After a link is entered the app probes it and shows a check line: "file name · size · Supports resume". If the probe fails, show the reason in `Bad`.
2. **Save as**, prefilled from the link.
3. **Save to**, the folder path with a **folder icon inside the field** that opens the folder picker, and the free space as the label hint. This replaces the old Browse button, which overflowed the dialog.
4. **Start**: segmented control **Start now / Add to queue**. "Add to queue" shows a **queue picker** (a dropdown, `QueuePicker` board; it opens upward so the dialog does not clip it), the next run time, and a "Manage queues…" link that opens the Scheduler. The picker has two groups:
   - *Queues*: every named queue (Main queue, which is always on, and each user queue), with its schedule as helper text.
   - *Run once*: presets that create a one-time queue for this download: "In 1 hour", "Tonight" (01:00), "Tomorrow morning" (08:00), each with its date and time on the right, and "Pick date and time…" (a second page of the same flyout, `PickDateTime` board: back arrow, month calendar with previous / next month, hour and minute steppers, a summary line and a primary **Set**; days before today are disabled). A run-once queue is named `Scheduled: <file>` and deletes itself once its run has passed and nothing in it is unfinished.
5. **Advanced options** (collapsed by default): Connections stepper (default 5) and "Limit this download" switch with a MB/s field.
6. **Conflict panel** (only when the destination is taken): an inline warning block above the footer that says what is in the way and which free name Rename will use (`file (2).zip`, unless the user types another). Buttons: Resume (only when the same link is already in the list), Overwrite (not while another download is still saving to that file), Rename & retry. Import downloads never asks: it uses the free name.

Primary button says "Start download", or "Add to queue" when the Start control is on queue. The header **Import list** menu replaces the old import buttons. Probe line, free-space hint and per-link "expired (404)" need helpers that do not exist yet (section 13).

### Import downloads (640 wide)

Header shows "Found N links in your clipboard" (or file, or drop). A toolbar row shows "X of N selected" with Select all and Select none. The list box (radius 12) shows one row per link: checkbox, derived file name with middle truncation, host, size or error. Unavailable links are unchecked, disabled, and marked in `Bad` (for example "Link expired (404)"). Below: Save to (same field as above), then the same **Start** block as Add download (`StartOptionsView`: Start now / Add to queue, the queue picker with Run once presets and "Pick date and time…", the next-run line, "Manage queues…"), then collapsed **Advanced options** with one **Connections per download** stepper (default from Settings) that applies to every checked link; there is no per-link connection count or speed limit. A named queue gets every checked link; a Run once choice puts them all in **one** one-time queue (`ScheduleDownloadsAsync`, named `Scheduled: <first file> + N more`). Primary button: "Start N downloads", or "Add N to queue" when the Start control is on queue, counting only the checked links.

## 6. Settings

Layout: left navigation (232 wide, `Panel` background) with a back button and the title "Settings", items: General, Downloads, Network, Appearance, Storage, About & updates. The selected item uses `Sel`. Content area padding is 30 56 24. A page has a 24 / 700 title, a one-line description in `Fg3`, then sections.

A section is an uppercase 12 / 700 `Fg3` heading and a group (radius 14, `Surface`, 1px `Hair` border) of rows. A row (min height 52, padding 8 18, hairline between rows) has a 13.5 / 600 title and an optional 12 `Fg3` description on the left and its control on the right.

**Settings apply immediately** (owner decision). There is no Save button. Today the Downloads fields are staged behind a Save button with validation (directory required, delay and timeout > 0, concurrency >= 1) and, on save, a queue re-admit (`EnforceConcurrencyLimitAsync`, `AdmitQueuedDownloadsAsync`). Live apply must keep both: an invalid value is shown inline and not applied, and the re-admit runs when the concurrency setting changes.

| Page | Setting | Control |
|---|---|---|
| General | Launch when I log in | Switch. Not stored; reads the OS autostart entry live. Starts minimized to tray (`--minimized`), say so in the description |
| General | Resume interrupted downloads | Switch, default off. Description: "Restart downloads that were running when AvaDM closed." Also backs the manual "Resume all interrupted" action (`AutoResumeDownloadsOnStartup`) |
| General | Applications menu shortcut | Linux only. One button that toggles between "Add to applications menu" and "Remove from applications menu" |
| General | Close the window | Segmented: Minimize to tray / Quit AvaDM. Default **Minimize to tray** |
| General | Double-click a finished download | Segmented: Open file / Open folder. Default Open file |
| Downloads | Download folder | Text field, 320 wide, folder icon inside that opens the picker. Default `~/Downloads` |
| Downloads | Connections per download | Stepper, default 5, range 1–64 |
| Downloads | Simultaneous downloads | Stepper, default **10**, range 1–100 |
| Downloads | Limit total speed | Switch plus MB/s field (disabled while off). Description: "Caps all downloads together. A single download can still be limited lower." Default off |
| Downloads | Retry attempts | Stepper, default 5, range 0–20. Description: "Per chunk. Connection errors, stalls and HTTP 408, 429 and 5xx." |
| Downloads | Delay before first retry | Stepper with "s", default 1, decimals allowed, > 0. Later retries back off exponentially with jitter |
| Downloads | Give up after no data for | Stepper with "s", default 30, > 0. Resets on every byte received; it is not a cap on total time |
| Downloads (Queues) | Countdown before the finished action | Stepper, default 30 s, range 5–600 s, suffix " s". Description: "How long AvaDM waits, with a Cancel, before it quits, sleeps or shuts down when a queue finishes." Stored with the download settings (`DownloadSettings.QueueFinishedCountdownSeconds`), applied to the next countdown |
| Downloads | Automatically resume failed downloads | Stepper, default 10, range 0–100, 0 turns it off. Description: "Times AvaDM automatically resumes a download that has failed. 0 turns it off." It is a plain count, not per chunk; a manual resume, cancel or remove resets it. The wait before each one starts at 5 s and doubles, up to 5 min. A resumable download continues from its `.avadm` footer, a non-resumable one restarts from byte 0 |
| Network | Connection | Segmented: System / HTTP / SOCKS5 / No proxy. Default System. The description changes with the choice; No proxy says that it bypasses the system's proxy. HTTP and SOCKS5 take effect once the address is valid, until then the previous choice stays in use and the page says so |
| Network (Proxy server) | Address, Port, User name, Password | Shown for HTTP and SOCKS5 only. Text fields 320 wide, port stepper 1–65535 (default 8080), masked password. Applied after a short pause. The password's description says that it is saved unencrypted |
| Appearance | Theme | Theme cards. "Import theme…" and the primary "New theme" sit on the section's heading line. Each card has a "…" menu: Edit (a built-in theme: Edit a copy), Duplicate, Export, and Remove for the user's own themes, which asks first |
| Appearance | Glass effect | Slider, 0–100%, default 100, with the value shown to its right. 0 is the solid look, 100 is the theme's full `Glass`. Applies live |
| Storage | Repository path | **Read-only** field plus "Open folder". It locates the database itself, so it cannot be saved in it |
| Storage | Log folder | Read-only field plus "Open folder" |
| About & updates | Update card | See "Update flow" |
| About & updates | Check for updates on launch | Switch, default on |
| About & updates | Include pre-release versions | Switch with a helper line, default off. Flipping it re-runs the check; the update card and toast then say "(pre-release)" for a pre-release |
| About & updates | Check now | Button |
| Sidebar footer | Version, GitHub, support, website | Pinned to the bottom of the Settings navigation under a `hairTop` rule: "AvaDM x.y.z" (`helper`) on the left, three 28 x 28 `iconSm ghost` buttons (GitHub, heart, globe; no fill, `Fg2` icon, radius 8; hover `Hover`) on the right, each with a tooltip and `AutomationProperties.Name`. None is colored. Heart opens the repo until a donation page exists; globe opens mazdakparnian.com |
| About & updates | Version | Read-only value |
| About & updates | Project page, Website, Support AvaDM | Three rows, each with a secondary button and a leading icon: "Open GitHub", "Open website" (mazdakparnian.com), "Donate". URLs are constants in one place; the donate URL is not decided yet |

Download settings are persisted by the core (`DownloadSettings`). UI preferences (close to tray, double-click action, check for updates, theme, list layout) live in a key-value table in the same SQLite file. The theme default when nothing is stored is Dark (`App.axaml` sets `RequestedThemeVariant="Dark"`). The stored `ThemeVariant` preference overrides it.

### Update flow

This already works in the app and must keep working. Only its look changes.

1. On startup the app checks for a newer version (when the setting is on).
2. If there is one, the user gets a notification with an **Update now** button.
3. Pressing it starts the update download and takes the user to Settings.
4. The download shows a basic progress bar with Pause / Resume and Cancel buttons.

New look:

- **Notification** (`UpdateNotice` board): a toast at the bottom right of the window, 344 wide, 20px from the right edge and 20px above the status bar, radius 14, `Menu` color (translucent, no backdrop blur in Avalonia). It has a 36px accent icon tile, the title "Update available" (13.5 / 700), a line such as "AvaDM 3.2.0 is ready to download" (12.5, `Fg2`), a close button, and a primary **Update now** button (32 high) aligned right. It is an in-app toast, as today.
- **Settings destination**: Settings > About & updates (`SettingsAbout` board).
- **Update card** at the top of that page: `Surface` fill, radius 14, padding 18. A 44px accent tile, the title "Downloading AvaDM 3.2.0" (14 / 700), a line "12.4 MB of 32.6 MB · 2.1 MB/s · about 10 s left" (12.5, `Fg3`), and on the right **Pause** (becomes **Resume** while paused) and **Cancel** (danger style). Under it an 8px `Accent` progress bar with the percentage at its right end. The card exists only while there is an update to show.
- Only the downloading state is drawn. The updater today is a set of booleans plus free-text status strings in `SettingsViewModel`; it should become one state enum: Idle, Checking (manual), Up to date (manual), Available, Check failed (manual), Downloading, Paused, Verifying, Installing, Restarting, Finish manually, Cancelled, Failed. Every state uses the same `Surface` card (radius 14, padding 18, 44px tile, 14 / 700 title, 12.5 `Fg3` line, buttons right, 8px bar only while transferring). Idle and Up to date need no card.

| State | Title / line | Buttons |
|---|---|---|
| Available | "AvaDM 3.2.0 is available" / "You have 3.1.0 · 32.6 MB" | **Update now** (.deb and unknown channel: **Open release page**) |
| Downloading | as drawn; unknown total: "Downloading…" with an indeterminate bar | Pause, Cancel (danger) |
| Paused | "Download paused" / "12.4 MB of 32.6 MB", bar in `Fg3` | Resume, Cancel |
| Verifying | "Verifying download…" / "Checking the checksum", indeterminate | Cancel |
| Installing | "Installing AvaDM 3.2.0…" / "AvaDM will restart in a moment", full bar | Cancel, disabled once the file swap starts |
| Finish manually | "Finish updating" / the existing instruction text, success tile | Done |
| Failed | danger tile, "Update failed" / the error (2 lines) | Try again, Dismiss |
| Cancelled | back to Available, no message | |

- Per channel: Windows, Linux portable and AppImage download, verify against `SHA256SUMS.txt`, swap files, then relaunch. macOS has no progress or pause (indeterminate bar, Cancel only). The .deb and unknown channels only open the release page.
- A manual check failure is a `Bad` text line next to **Check now**, not a card.
- The view model must add bytes text, speed, ETA and an error field (today only the percent is kept). Keep `InstallUpdateCommand`, `PauseUpdateCommand`, `ResumeUpdateCommand`, `CancelUpdateCommand`, `CheckForUpdatesCommand` and the `UpdateService.ApplyUpdateAsync` contract; the UI layer does not touch the single-instance lock or the relaunch handshake.
- The notice is an **in-app toast**, not an OS notification. It is raised only by the silent startup check, is never auto-dismissed, and "Update now" goes to Settings and starts the download. The native tray item "Update available: X" stays. Generic info and error toasts ("AvaDM is already running.", file-open failures, download log messages) use the same style without the action button.
- The update settings moved from General to About & updates so the whole update story lives on one page.

## 7. Theme system

- A theme is one JSON file (`dark-glass.theme.json` is the reference): `formatVersion`, `id`, `name`, `variant` (Dark or Light, drives Avalonia's `RequestedThemeVariant`), `solidFallback.Glass`, and every token from section 3.
- Built-in themes ship inside the app: Dark glass, Frost, Cherry dark (accent `#EF4765`) and Grape dark (accent `#A583F5`). The last two are Dark glass with the window, panels, menus and text tinted in the accent's hue; the status colors stay the same in every dark theme. Only Dark glass and Frost, the default of each variant, also exist as static axaml. User themes are loaded from a `themes` folder in the app data directory (next to the existing database and logs) **(proposed)**.
- Loading: parse into the same dynamic resources the built-in themes use so switching is instant. A missing or unparsable token falls back to Dark glass for that token. Show a warning in Appearance if `Fg2` or `Fg3` fail 4.5:1 on the theme's own `Glass` or solid fallback.
- Import: "Import theme…" opens a file picker; dropping a `.json` on the Appearance page also works **(proposed)**. Themes never contain code.
- Remember: colors in the files are `#AARRGGBB`.

### Theme designer

Opened by "New theme" (a copy of the current theme) or a card's Edit. It covers the whole Settings page, navigation included, because it needs three columns at the 900 px minimum width.

- **It works on a draft.** This is the one place in Settings with a Save button: the app keeps its own theme until "Save theme", so a half-finished theme can't make the window unreadable, and a new theme leaves no file behind if you back out. Back or Esc with unsaved changes swaps the Save buttons for "Discard changes" / "Keep editing". Ctrl+Z, Ctrl+Y and Ctrl+S work; a drag in the picker is one undo step.
- **Top bar** (`Bar`, 64): back, theme name, Dark / Light, undo, redo, Save theme, window buttons.
- **Left** (`Panel`, 232): *Quick palette*, eight accents that each rebuild every color (`ThemePalette`), then every token under a plain name with its swatch. Translucent colors show over a checkerboard. A warning icon marks a color that is hard to read.
- **Middle**: a small AvaDM window made of the real controls in the draft's colors, scaled to fit. Clicking a part selects its color, clicking again goes to the next color that part uses, and the parts using the selected color are outlined. Below it are the readability warnings; clicking one selects the color to fix.
- **Right** (`Panel`, 264): the selected color. Saturation / brightness square, hue bar, `#RRGGBB` field, opacity slider (not for the solid window), its contrast, "Reset this color", and for the accent "Match other colors to this".
- **Dark / Light rebuilds the palette** from the accent, made lighter or darker as far as it must be to stay readable. Flipping only the variant would leave light text on a light window.
- **Readability warnings**: a text color under 4.5:1 on the solid window, or under 3:1 on any tone over it (bars, panels, selected rows, ...), and text on the accent under 4.5:1. All built-in themes and quick palettes pass; tests cover this.

## 8. Component inventory and Avalonia notes

Style tree **(proposed)**: `Themes/` holds one resource dictionary per theme with the tokens; `Styles/` holds one `ControlTheme` per component below; views contain no inline colors or sizes. Use `DynamicResource` everywhere so a runtime theme change works. Start from Avalonia's Fluent theme and override.

| Component | Spec |
|---|---|
| Button, primary | 36 high, radius 10, `Accent` fill, `OnAccent` text, 700 |
| Button, secondary | 36 high, `Surface` fill, 1px `Line`, `Fg` |
| Button, danger | transparent, 1px `Line`, `Bad` text |
| Button, text | no border or fill, `Fg2`, 600 |
| Icon button | 36 (toolbar) or 28 (rows, panel), radius 10 or 8, `Surface` |
| Text field | 38 high, `Field` fill, 1px `Line`, radius 10; may hold a trailing icon button |
| Search field | 250 x 36, leading icon, "Ctrl K" hint |
| Dropdown trigger | Label in `Fg3`, value 600, chevron |
| Menu | `Menu` fill, radius 14, 6px padding, items 36 high, radius 8 |
| Stepper | 36 high, minus / value / plus, value min-width 44 |
| Segmented control | `Field` frame, 1px `Line` border, radius 11, 3px padding, items 32 high (radius 8), 2px gap, so the frame is **40 high outside**, 2px taller than a text field; selected item has `Surface` fill and a 1px inset `Accent` ring |
| Switch | 38 x 22, knob 16, `Track` off, `Accent` on |
| Checkbox | 16, radius 5, 1.5px `LineStrong`; checked is `Accent` with a check; mixed shows a dash |
| Progress bar | 6px in rows, 8px in the panel, radius half the height, `Track` behind |
| File tile | 34 (rows) or 64 (panel), radius 9 or 16, `Surface`, extension in text |
| Dialog shell | see section 5 |
| Setting row and section | see section 6 |
| Theme card | 236 wide, 8 padding, 128px live preview, radius 16, `Accent` ring when selected, 28 "…" button bottom right |
| Color swatch | 20, radius 5, 1px `LineStrong` (list) or 28, round (quick palette) |
| Color picker | `ColorPlane` (150 high, radius 10) and `HueBar` (16 high, round ends); arrow keys move the handle, Shift for bigger steps |
| Day chip (scheduler) | 56 x 40, radius 10, selected uses `Accent` fill |
| Popover | `Menu` fill, radius 14, 320 wide for the speed popover, opens upward from the status bar and from the queue picker |
| Queue list item (scheduler) | 52 high, radius 12, name plus schedule line, `Sel` when selected, "Default" badge on Main queue |
| Icons | One stroke icon set, 24px grid, 1.8 stroke, rendered at 12–16px; keep to a single set |

Implementation notes:
- **Drop overlay**: place it over the whole window and drive it from window-level `DragDrop.DragEnter` / `DragOver` / `DragLeave`. Apply Avalonia's `BlurEffect` to the content underneath. `Border` cannot draw a dashed line, so use a `Rectangle` with `StrokeDashArray`. If the overlay does not accept the drop itself, `DragLeave` fires whenever the pointer crosses onto it and the overlay flickers, so let the overlay handle the drop or make it non-hit-testable and track enter/leave at window level.
- **Linux drags**: browsers provide links as `text/uri-list` or `text/plain`, and this varies between X11 and Wayland. Accept both and pull URLs out of plain text.
- **List performance**: virtualize the list. Row heights are fixed on purpose.
- **Long names**: middle truncation needs a custom text control (head with ellipsis, fixed tail). Do not use a single `TextTrimming` setting.

## 9. Queues and the Scheduler

The Scheduler is no longer deferred: the core has queues, recurrence, stop times, caps and when-finished actions; only the UI is missing. The `Scheduler` board is a separate window (980 x 640) with the `Bar` background on header and footer and `Panel` behind the queue list.

### Queue model (from the core)

- **Main queue** (`MainQueueId`): the default. Always enabled, no schedule, cannot be deleted or switched off. A download with no explicit queue goes there. Every download belongs to exactly one queue, in a per-queue order (Move up and Move down).
- **Per-queue fields** (`QueueRecord`): name; enabled; repeat days (Mon–Sun flags, plus Weekdays, Weekends, Everyday); start time; optional stop time (overnight windows work); optional `MaxConcurrent` (null means no cap); when-finished action (Do nothing, Quit, Shut down, Sleep); sort order; and a run-once date, which makes it a one-time queue.
- **Not per queue**: speed limit and download folder.
- **Admission order**: a download starts only if the global cap has room, its queue is enabled and open, and the queue's own cap has room. Across queues the order is start-now requests, then queue list order, then position in the queue.
- **Schedule behavior**: with no stop time, the queue opens at its start time on each repeat day and closes once it has nothing left. At the stop time, or when a queue is disabled, its running downloads go back to Queued (progress kept), except ones started with Start now.
- **Deleting a queue**: Move to Main queue (default), Remove from list, or Remove and delete files.
- **When-finished action**: the core only raises the `QueueFinished` event. The countdown and the OS action (quit, sleep, shut down) are host work; see "When-finished countdown" below. Sleep is new compared with the earlier design.

### Run-once queues (replaces the old Scheduled state and "Schedule for later")

"Add to queue" with a run-once preset calls `ScheduleDownloadAsync`, which creates one queue per call, named `Scheduled: <file>`, with a date and a start time, and deletes it once the run has passed and nothing in it is unfinished. The old `Scheduled` state and `ScheduledStartAtUtc` column are retired (a schema migration turned old rows into Queued, and the queue table gained a date column).

**Decision, design side:** run-once queues are **visible** in the Scheduler, in a "One-time" group under the named queues (row: file name, "Fri, Oct 2 · 01:00 · 1 download"). They share the same editor with the Runs control set to Once and a date field instead of day chips. Hiding them would make "Cancel schedule" and "why did this not start" impossible to answer from the UI. The owner can still choose to hide them.

### Window layout

- **Left list** (`Panel`): group *Queues* (Main queue with "Always on" and a Default badge, no switch; each user queue with an on/off switch), group *One-time*. "New queue" button at the bottom.
- **Right editor**: Queue name; **Runs** segmented (Weekly / Once); day chips with Every day, Weekdays and Weekends shortcuts (Weekly) or a date field (Once); **Start at**; optional **Stop at** (switch plus time, hint "Running downloads go back to the queue at this time"); **Cap this queue at** (switch plus stepper, default 2, helper "The global limit of 10 still applies"); **When finished** segmented (Do nothing / Quit AvaDM / Sleep / Shut down); a **Next run** line. Changes apply immediately like the settings pages. Main queue shows only the cap and the when-finished action.
- **Footer** (`Bar`): "Delete queue" (danger) on the left, "Done" on the right.

### Timed starts while AvaDM is closed

Timed starts only happen while the app runs. `StartScheduling()` runs at launch and every evaluation recomputes from the current clock. A recurring queue that is launched inside its window starts waiting downloads late (a start within the previous 24 hours counts as late); a window that fully passed while closed is skipped. A run-once queue whose start passed still runs, unless it has a stop time that has also passed: then it is closed, the download stays Queued until it is moved or removed, and the queue is not deleted while it holds an unfinished download (inferred from the code, untested). The loop wakes at least once a minute so clock jumps and sleep self-correct; the UI should call `EvaluateSchedulesAsync()` after a system resume.


### When-finished countdown

Quit AvaDM, Sleep and Shut down never run instantly. When a queue finishes with one of them selected, AvaDM starts a countdown that the user can cancel. It is **30 s** by default and set in Settings, Downloads, Queues ("Countdown before the finished action", stepper, 5–600 s). "Do nothing" has no countdown. The core only raises `QueueFinished`; the countdown and the OS action live in the host. The old centered toast is dropped: it covered the list and could not be touched.

**Countdown window** (`Countdown` and `CountdownTray` boards). A small separate OS window, not part of the main window, so it works while AvaDM is minimized to the tray or on another desktop:
- 380 wide, `Menu` fill, 1px `Line`, radius 16, padding 14 16 16. Frameless, always on top, no taskbar entry. **Built without the shadow**: like `ShadowWindow` it needs a fully transparent window that many Linux compositors ignore. Without OS transparency the window turns opaque (`SolidGlass`, square corners).
- Position: bottom-right of the work area of the screen the main window is on (the primary screen when AvaDM is in the tray), 16 to 20 px from the edges and clear of the taskbar. It never moves to the middle of the screen.
- Shown without taking focus (`ShowActivated = false`), so typing in another app is not interrupted. **Esc** cancels when the window has focus.
- Top line: a 18 px accent app mark and "AvaDM · Queue finished" (12 / 600, `Fg3`).
- A 48 px ring that drains with a `Warn` stroke (4 px, round cap) over a `Track` ring, with the seconds left inside (15 / 700, tabular figures). Beside it the title "Shutting down in 28 s" (14 / 700) and "Night queue finished · 3 downloads completed" (12.5, `Fg2`). The count is the queue's downloads completed since that queue last finished (or since AvaDM started); with none it reads just "Night queue finished".
- Footer: "Esc to cancel" (12, `Fg3`) on the left. On the right, a secondary button that runs the action at once ("Shut down now", "Sleep now", "Quit now") and the primary **Cancel**, both 32 high (`HeightCountdownButton`). The safe choice is the accent one.
- There is no close button: closing must not be ambiguous. Only the two buttons and Esc end it.
- Copy by action: "Shutting down in N s", "Going to sleep in N s", "Quitting AvaDM in N s".

**Status-bar chip.** While the countdown runs and the main window is open, the status bar also shows a `Warn` chip after the speed-limit chip: a clock icon, "Shutting down in 0:28" (Quit reads "Quitting in 0:28"), and a **Cancel** segment separated by a 1px `Warn` divider. It is the same state as the window, so cancelling in either place cancels both.

**Tray.** While the countdown runs, the native tray menu shows a first item "Shutting down in 0:28 · Cancel" and the tray tooltip says the same. **No separate OS notification** (decided with the owner): the countdown window already appears at the bottom-right of the primary screen when AvaDM is in the tray, and it is the notice. Native notifications would need per-OS code that the app does not have.

**Rules.**
- Cancelling drops the pending action for this run only. The queue's setting stays as chosen.
- If any download starts or resumes while the countdown runs (for example another queue opens), cancel the countdown and do nothing. Built as a once-a-second check for a transferring download that was not transferring when the countdown began.
- If the user quits AvaDM during the countdown, no action runs.
- Do not use the countdown for "Do nothing".
- Sleep and Shut down are the OS actions: use the platform call (Windows `SetSuspendState` and `shutdown`, macOS `pmset`/AppleScript, Linux `systemctl suspend` and `poweroff`) and log failures to the log folder. Quit and Shut down also exit AvaDM; after Sleep it keeps running. The Settings row and the Scheduler hint text state that the countdown exists: "AvaDM counts down first (set in Settings, Downloads), and you can cancel it."

## 9a. Scope and staging

Suggested order for Claude Code:

1. Tokens, theme loading and the two built-in themes.
2. Base control styles (section 8).
3. Main window: top bar, list, selection mode, detail panel, status bar.
4. Add download (with the queue picker) and Import downloads.
5. Settings pages, then the Scheduler window.
6. Drag-and-drop overlay.
7. Glass effect with automatic solid fallback, theme import.

### Existing behavior to preserve

The redesign changes how things look, not what the app does. Before removing or moving any control, check the code and make sure the behavior survives. Known behavior that must remain:

- The update flow in section 6.
- The header context menu on the download list: Move left, Move right, Show columns.
- The double-click action on finished downloads, minimize to tray or quit on close, start with the system, resume on startup, single-instance enforcement.
- Import from clipboard and from a file, per-download connections and speed limit, retry and timeout settings, the conflict panel in Add download, the Linux desktop shortcut (add and remove), the log folder shortcut, toasts for download log messages, the 1-second reconciliation poll, minimize to tray, `--minimized` autostart, and the single-instance lock ("AvaDM is already running" toast).
- Anything else found in the code that these mockups do not show. Add each such item to this file with its place in the new design.

## 10. Copy and formatting

- Sentence case. No exclamation marks. Actions that need more input end with an ellipsis ("Import theme…", "Manage queues…").
- Status words: Running, Starting, Paused, Queued, Interrupted, Failed, Cancelled, Completed.
- Dates: "Today, 22:59", "Yesterday, 20:19", then "Sep 24, 14:50". 24-hour time.
- Sizes with one decimal ("365.5 MB"), speeds like "2.8 MB/s", remaining time like "1m 12s".
- Destructive actions say what they do: "Remove" (from the list), "Delete files" (from disk). Name the speed limits "Limit total speed" and "Limit this download".

## 11. Accessibility

- Visible keyboard focus: 2px `Accent` ring with a 2px offset on every focusable control.
- Everything reachable by keyboard. Dialogs trap focus, focus the first field, return focus on close.
- Icon-only buttons have accessible names. Status is always text as well as color. Switches expose on/off state; the segmented control exposes which item is selected.
- Row icon buttons are 28 px on desktop; keep at least 4px between them.

## 12. Open questions and decisions

Decisions made by the owner (final):

1. Settings apply immediately, validated per field.
2. Remove (keeps files) and Delete files (separate confirmation) are split.
3. Storage > Repository path is read-only with an Open button.
4. Finish time and connection count are persisted (schema v3), so Took, Average speed and Connections are real.
5. The per-download speed limit is a cap inside the global one; the tighter wins (2026-09-30).
6. One-time scheduling is a run-once queue, not a state. No per-queue speed limit.
7. Upload speed is dropped.

Decided by default; the owner can change these:

8. Folder pickers use a folder icon inside the field everywhere; there is no Browse button.
9. The Glass effect setting is new, added by the design.
10. The status filter is single-select.
11. Run-once queues are visible in the Scheduler in a "One-time" group.
12. Shortcuts shown in the mockups (Ctrl K, Ctrl+Enter) are proposals.

Still open or unverified (for Claude Code to check in the code and record here):

13. *Resolved in redesign v2.* The status bar, the speed-limit chip (applied live), and the Remove / Delete files split are built; the core call is still `RemoveDownloadAsync(id, deleteFile)`.
14. *Resolved.* The default is Dark glass: `ThemeManager` applies the stored `ThemeId` at startup (a legacy `ThemeVariant` of `"Light"` maps to Frost). Frost, the Glass setting and imported themes exist.
15. *Decided in v2.* "Pick date and time…" is a second page of the queue picker flyout (month calendar plus hour / minute steppers), now drawn as the `PickDateTime` board. "Cancel schedule" in the row menu moves the download to the Main queue.
16. Not designed yet: Type menu contents, filter empty states, empty list and first run, the Progress and Connections tabs, the confirmation dialogs as boards.
17. Fairness between downloads under a total limit is not implemented; decide if it is wanted.

## 13. Build gaps and conflicts with the code or Avalonia

Status of the design items that once had no backing in the code (redesign v2, see `redesign-v2/PROGRESS.md`):

| Design item | Status |
|---|---|
| Status and Type filters with counts, Sort menu | Built in `DownloadListViewModel`; Type is derived from the extension (`DownloadStatusMap.CategoryOf`); status sort uses a custom rank |
| Probe line in Add download, free-space hint, per-link probe in Import | Built: `LinkProbe` (HEAD, then a one-byte ranged GET) and `DiskSpace` in the UI project; no core change |
| Queue picker, Run once presets, Scheduler window | Built (`SchedulerWindow`); the status bar has a **Scheduler** chip (now in the mockups) so the window is reachable without opening Add download |
| When-finished countdown and OS action | Built host-side: `CountdownViewModel` is the shared state of the countdown window (`CountdownWindow`, placed by `CountdownWindowHost`), the status-bar Warn chip and the tray item/tooltip; `PowerActions` runs the OS call. The OS actions are not tested against a real suspend or power-off, and the window placement is not checked on a real multi-monitor desktop |
| Detail panel | Built (General, Progress, Connections; Selection for several) |
| Status bar and total speed limit chip | Built; the limit applies live and is shared with Settings > Downloads |
| Separate Remove / Delete files actions | Built (`RemoveConfirmationViewModel`) |
| Theme cards, Glass effect, Import theme | Built (`ThemeManager`, Settings > Appearance); dropping a `.json` anywhere also imports |
| Drag-and-drop | Built on the window; untested against a real browser drag in the development environment |
| Ctrl K, Esc, Enter / Ctrl+Enter, paste anywhere | Ctrl K, Esc, Enter / Ctrl+Enter and Ctrl+V on the Downloads page (outside a text field, no dialog open) are built; Ctrl+V adds the clipboard's links like a drop (`MainWindow.OnKeyDown`) |
| Gauge icon on limited rows, "N interrupted · Resume all" chip | Built |

Conflicts:

- **Backdrop blur does not exist in Avalonia.** See section 3, Spacing and shape. The mockups' blur is only an approximation.
- **Title bar as top bar.** Extending into the decorations works on Windows and macOS; on Linux it depends on the compositor (X11 window managers, Wayland client-side decorations), so custom caption buttons and a fallback to system decorations are needed. It interacts with the existing `--minimized` first-render workaround.
- **Linux glass** is honored only by some compositors; the automatic solid fallback and the Glass switch (hint `None`) are required.
- **Fixed 52px rows** need a row-layout rewrite (rows today are content height with a nested items control of cells). User-resizable column widths are kept.
- **Icons:** current icons are filled Material-style geometries; the design wants one 1.8-stroke outline set on a 24 grid. Missing: search, chevron, check, alert, link, copy, clock, gauge, retry.
- **Existing tokens and metrics** (Dark.axaml, Light.axaml, Metrics.axaml) do not match this file (radii 4/6, sizes 20/15/13/11, spacing 4/8/12/20). They are replaced, not extended.
- **UI state names the core does not have:** Interrupted is derived in the UI, Starting is Pending, and the status filter is a UI concept.