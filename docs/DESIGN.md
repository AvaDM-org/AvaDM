# AvaDM design guide

The single source of truth for how AvaDM looks and behaves. Read this before touching any view, style, theme or dialog. If a change is not covered here, follow the principles, then add the decision to this file in the same change.

Rules that apply to every UI change:

1. No raw colors, sizes or radii in views. Everything comes from `Themes/` (colors) and `Styles/` (control themes).
2. Reuse a control style before creating a new one. New controls must be added to the component list below.
3. Every icon-only button needs `AutomationProperties.Name`.
4. Verify with the Avalonia MCP screenshot tool in Dark glass and Frost, with long file names, an empty list and a very long list.

## Status of this document

The mockups (a Claude design canvas called "AvaDM main window") were made in a browser, so widths and blur are approximations of what Avalonia will render. Where something is a proposal rather than something drawn in a mockup, it is marked **(proposed)**. Where the intent is unclear, it is listed under "Open questions" at the end. Anything the codebase can answer (units, existing settings, how notifications are delivered) is for Claude Code to settle by reading the code and then updating this file, not for asking the owner.

## 1. Principles

1. **One accent, and color means something.** Teal (`Accent`) marks the primary action, the running state, progress and selection. Green (`Ok`) is completed, amber (`Warn`) is paused or a warning, red (`Bad`) is failed or destructive. Nothing else is colored. Never use color as the only signal: status always has a word or icon too.
2. **Structure comes from space, not boxes.** Hairline dividers only. No borders around rows. No box inside a box, except grouped settings and the detail panel.
3. **Show what matters, reveal the rest.** Row actions appear on hover or selection. Details live in the bottom panel. Advanced options are collapsed. Never show every option at once.
4. **The control matches the question.** On/off is a switch, never a pair of buttons. One of a few choices is a segmented control. A number is a stepper. A long list is a dropdown. A path is a text field with a folder icon inside.
5. **Everything is a token.** A theme is nothing but a set of color tokens (section 3). Glass is an effect on top of tokens and must have a solid fallback.
6. **Quiet chrome.** The interface should feel calm: FDM's structure, Apple-style restraint, generous whitespace.

References the owner likes: Free Download Manager (layout, bottom detail panel, bulk toolbar, grouped settings), Telegram Music on macOS (quiet chrome, hover actions, accent only for "now playing"), the Cracker dashboard (minimal, whitespace, one accent on action tiles).

## 2. Screens and their mockup boards

Every screen is drawn twice, Dark glass on the left of the canvas and Frost on the right, so both themes can be compared row by row. The canvas is grouped by flow (Main window, Drag and drop, Add and import, Scheduler, Settings, Updates). Light boards use the same file name plus `Light`; the light Main board is the file `Frost`.

| Screen | Dark glass board | Frost board | Notes |
|---|---|---|---|
| Main window, default | Main | Frost | Sorted by status, running download selected, one row hovered |
| Status filter open | Filters | FiltersLight | Dropdown menu with counts |
| Several downloads selected | Selection | SelectionLight | Toolbar switches to bulk actions |
| Completed download selected | Completed | CompletedLight | Detail panel for a finished download, hover actions on another row |
| Dragging a link over the window | Drop | DropLight | Blurred window plus dashed border |
| Dragging something without a link | DropNoLink | DropNoLinkLight | Same, amber, nothing to import |
| Add download | AddDownload | AddDownloadLight | Start now |
| Add download, queue | AddDownloadScheduled | AddDownloadScheduledLight | "Add to queue" plus advanced options |
| Import downloads | ImportDownloads | ImportDownloadsLight | From clipboard, file or drop |
| Scheduler window | Scheduler | SchedulerLight | **Deferred**, see section 9 |
| Settings, General | SettingsGeneral | SettingsGeneralLight | |
| Settings, Downloads | SettingsDownloads | SettingsDownloadsLight | |
| Settings, Appearance | SettingsAppearance | SettingsAppearanceLight | The selected theme card follows the board's theme |
| Settings, About & updates | SettingsAbout | SettingsAboutLight | Update download in progress |
| Update available notification | UpdateNotice | UpdateNoticeLight | Toast with "Update now" |

Storage settings page is not drawn.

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

Font: Figtree (open license). Embed it as an Avalonia resource, fall back to the system sans-serif. Use tabular figures for anything numeric (sizes, speeds, percentages, dates) so columns don't jitter; check that `FontFeatures="+tnum"` works with the embedded font.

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
- Control heights: 36 (buttons, dropdown triggers, search, stepper), 38 (text fields), 32 (segmented item, inside a 3px padded frame), 30 (small text button), 28 (icon button inside a row or panel), 22 (status-bar chip).
- Elevation: window shadow `0 30 80` at 45% black on Dark glass and `0 30 70` at 25% blue-grey (`#28 3C 5A`) on Frost. Menus, toasts and dialogs use the `Menu` color with a shadow of `0 18 50` at 35% black (dialogs `0 30 80` at 50% black) on Dark glass and the same offsets at 22% and 28% blue-grey on Frost. Shadows are not theme tokens: pick the dark or light set from the theme's `variant`. Dialog scrim is `Scrim` with a 12px blur; the drop overlay uses `Scrim` with a 21px blur. Glass windows, menus and toasts blur what is behind them by 45px.
- Motion **(proposed)**: 120–160 ms ease-out for hover, selection and switches; 200 ms for overlays and dialogs; no motion when the OS asks for reduced motion.

### Glass

- Window background is `Glass` with a blur behind it. In Avalonia set `TransparencyLevelHint` to acrylic/blur with a fallback list, then read `ActualTransparencyLevel`: if it comes back as none, switch to the solid look automatically.
- Solid look: replace `Glass` with the theme's `solidFallback.Glass` value. The other translucent tokens sit on top of it and stay valid.
- The user can turn glass off (Settings > Appearance > Glass effect). On Linux, blur depends on the compositor, so glass must never be required for the UI to be readable.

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

**Status menu**: width 232, radius 14, title "Filter by status", items 36 high: All, Running, Paused, Queued, Failed, Completed. Each item has a check slot on the left, a colored dot (hollow for All and Queued), the label, and a right-aligned count. Single-select **(proposed)**. The Type menu follows the same pattern with All, Video, Audio, Archive, Disk image, Document, Other **(proposed)**.

**Sort menu** values: Newest first (default), Name, Size, Status, Speed **(proposed list)**. Status order is Running, Paused, Queued, Failed, Completed. Clicking a column header also sorts, and the active header turns `Fg` with an arrow; the Sort trigger and header always agree.

Filters and search combine (all must match). Show the count of visible items in the status bar when a filter is active **(proposed)**.

### Selection mode

When one or more rows are ticked, the search, filter and sort controls are replaced by:

`[mixed checkbox] N selected | Resume | Pause | Open folder | Remove (Bad text) | ..flexible.. | Clear selection | Add download | Settings`

Resume and Pause are disabled (40% opacity) when nothing in the selection can use them. **Remove** takes the items out of the list and keeps the files. Deleting files is a separate, confirmed action **(proposed)**. Leaving selection mode restores the normal bar.

### Column header and rows

Column widths (px): checkbox 40, **Name flexible**, Size 84, Status 210, Speed 104, Added 116, actions 96. Header height 36, padding 0 20. List has 12 side padding; each row is 52 high with 1px vertical margin (54 pitch), 8 horizontal padding, radius 10.

Default columns are Name, Size, Status, Speed, Added. The old design also had Progress %, Progress size and Type; keep the existing header context menu (Move left, Move right, Show columns) and offer Type and Progress size there as optional columns. "Created" is now labeled **Added**.

**Name cell**: a 34 x 34 file tile (radius 9) with the extension in 9.5 / 700, then the name (13.5 / 600) with the folder path under it (11.5, `Fg3`). Names truncate in the **middle**: keep the last 14 characters visible so part numbers and extensions never disappear. Long paths truncate at the end.

**Status cell** by state:

| State | Line 1 | Line 2 |
|---|---|---|
| Running | 6px progress bar in `Accent` plus percentage | "Running" (`Accent`, 600) then "1m 12s left" |
| Paused | 6px bar in `Fg3` plus percentage | "Paused" (`Warn`, 600) |
| Queued | "Queued" (`Fg2`, 600) | "Waiting for a free slot" |
| Failed | alert icon plus "Failed" (`Bad`, 600) | the reason, e.g. "Connection reset by peer" |
| Completed | check icon plus "Completed" (`Ok`, 600) | none |

Speed shows the current speed for running downloads, otherwise an em dash in `Fg3`.

**Row states**: default (transparent), hover (`Hover`), selected/focused (`Sel`, drives the detail panel), ticked (`Sel`, multi-select). Checkboxes are always visible in the first column.

**Row actions** (28 x 28 icon buttons on a `Surface` background, right-aligned, visible only on hover or selection):

| State | Actions |
|---|---|
| Running | Pause, Cancel, Open folder (drawn) |
| Paused | Resume, Cancel, Open folder **(proposed)** |
| Queued | Start now, Cancel (drawn on a hovered queued row as play and x) |
| Failed | Retry, Remove **(proposed)** |
| Completed | Open folder, Remove (drawn) |

Double-clicking a completed row runs the user's setting (Open file or Open folder). Double-clicking any other row opens the detail panel **(proposed)**.

### Detail panel

176 high, top hairline, `Panel` background, closable. Tabs (40 high): General, Progress, Connections; only General is drawn, the others are **(proposed)** to hold the segment map and connection list.

General layout: 64 x 64 tile (radius 16), then a column with title (16 / 700), a path line (folder icon, path, copy button, "·", source host), an 8px progress bar, and a row of stats (label 11 `Fg3`, value 13 / 600, gap 34). A 150-wide action column sits on the right.

| Variant | Progress bar | Stats | Actions (top to bottom) |
|---|---|---|---|
| Running | one bar per connection, 3px gaps, `Accent` | Downloaded, Speed, Remaining, Connections, Added | Pause, Cancel (danger), Open folder (text) |
| Completed | full bar in `Ok` | Size, Average speed, Took, Connections, Added | Open file (primary), Open folder, Remove (text) |
| Multiple selected | full bar in `Ok` when all done | Total size, Status, Location, Added | Open folder, Remove from list, Delete files (danger) |

### Status bar

32 high. Left: download speed, upload speed, "Speed limit: Off" chip (opens the limit). Right: counts such as "1 running · 1 paused · 1 queued · 1 failed · 4 completed", or "3 of 8 selected" in selection mode.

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
4. **Start**: segmented control **Start now / Add to queue**. Add to queue shows a queue picker, the next run time and a "Manage queues…" link (see section 9).
5. **Advanced options** (collapsed by default): Connections stepper (default 5) and Limit speed switch with a MB/s field.

Primary button says "Start download", or "Add to queue" when a queue is chosen.

### Import downloads (640 wide)

Header shows "Found N links in your clipboard" (or file, or drop). A toolbar row shows "X of N selected" with Select all and Select none. The list box (radius 12) shows one row per link: checkbox, derived file name with middle truncation, host, size or error. Unavailable links are unchecked, disabled, and marked in `Bad` (for example "Link expired (404)"). Below: Save to (same field as above). Primary button: "Start N downloads", counting only the checked links.

## 6. Settings

Layout: left navigation (232 wide, `Panel` background) with a back button and the title "Settings", items: General, Downloads, Appearance, Storage, About & updates. The selected item uses `Sel`. Content area padding is 30 56 24. A page has a 24 / 700 title, a one-line description in `Fg3`, then sections.

A section is an uppercase 12 / 700 `Fg3` heading and a group (radius 14, `Surface`, 1px `Hair` border) of rows. A row (min height 52, padding 8 18, hairline between rows) has a 13.5 / 600 title and an optional 12 `Fg3` description on the left and its control on the right.

**Settings apply immediately.** There is no Save button.

| Page | Setting | Control |
|---|---|---|
| General | Launch when I log in | Switch |
| General | Resume unfinished downloads | Switch |
| General | Applications menu shortcut | Button "Add to applications menu" |
| General | Close the window | Segmented: Minimize to tray / Quit AvaDM |
| General | Double-click a finished download | Segmented: Open file / Open folder |
| Downloads | Download folder | Text field, 320 wide, with a folder icon inside that opens the folder picker (same pattern as the dialogs) |
| Downloads | Connections per download | Stepper, default 5 |
| Downloads | Simultaneous downloads | Stepper, default 1 |
| Downloads | Limit speed | MB/s field (disabled while off) plus switch |
| Downloads | Retry attempts | Stepper, default 5 |
| Downloads | Delay before retrying | Stepper with "s", default 1 |
| Downloads | Give up after no data for | Stepper with "s", default 30 |
| Downloads | Retry failed downloads automatically | Stepper, default 10 |
| Appearance | Theme | Theme cards plus "Import theme…" card |
| Appearance | Glass effect | Switch |
| Storage **(not drawn)** | Repository path, Log folder | Text field, "Open" button |
| About & updates | Update download | Card with progress bar, Pause / Resume, Cancel (see "Update flow") |
| About & updates | Check for updates on launch | Switch |
| About & updates | Check now | Button |
| About & updates | Version, project page | Read-only value, "Open GitHub" button |

### Update flow

This already works in the app and must keep working. Only its look changes.

1. On startup the app checks for a newer version (when the setting is on).
2. If there is one, the user gets a notification with an **Update now** button.
3. Pressing it starts the update download and takes the user to Settings.
4. The download shows a basic progress bar with Pause / Resume and Cancel buttons.

New look:

- **Notification** (`UpdateNotice` board): a toast at the bottom right of the window, 344 wide, 20px from the right edge and 20px above the status bar, radius 14, `Menu` color, blurred. It has a 36px accent icon tile, the title "Update available" (13.5 / 700), a line such as "AvaDM 3.2.0 is ready to download" (12.5, `Fg2`), a close button, and a primary **Update now** button (32 high) aligned right. Keep whatever notification mechanism exists today. If it is a system notification, keep it and only style what the app itself draws.
- **Settings destination**: Settings > About & updates (`SettingsAbout` board).
- **Update card** at the top of that page: `Surface` fill, radius 14, padding 18. A 44px accent tile, the title "Downloading AvaDM 3.2.0" (14 / 700), a line "12.4 MB of 32.6 MB · 2.1 MB/s · about 10 s left" (12.5, `Fg3`), and on the right **Pause** (becomes **Resume** while paused) and **Cancel** (danger style). Under it an 8px `Accent` progress bar with the percentage at its right end. The card exists only while there is an update to show.
- Only the downloading state is drawn. Read the current updater for its other states (for example up to date, finished and ready to install, failed) and give each one the same card treatment, then record them here.
- The update settings moved from General to About & updates so the whole update story lives on one page.

## 7. Theme system

- A theme is one JSON file (`dark-glass.theme.json` is the reference): `formatVersion`, `id`, `name`, `variant` (Dark or Light, drives Avalonia's `RequestedThemeVariant`), `solidFallback.Glass`, and every token from section 3.
- Built-in themes ship inside the app: Dark glass and Frost. User themes are loaded from a `themes` folder in the app data directory (next to the existing database and logs) **(proposed)**.
- Loading: parse into the same dynamic resources the built-in themes use so switching is instant. A missing or unparsable token falls back to Dark glass for that token. Show a warning in Appearance if `Fg2` or `Fg3` fail 4.5:1 on the theme's own `Glass` or solid fallback.
- Import: "Import theme…" opens a file picker; dropping a `.json` on the Appearance page also works **(proposed)**. Themes never contain code.
- Remember: colors in the files are `#AARRGGBB`.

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
| Segmented control | `Field` frame with 3px padding, items 32 high; selected item has `Surface` fill and a 1px inset `Accent` ring |
| Switch | 38 x 22, knob 16, `Track` off, `Accent` on |
| Checkbox | 16, radius 5, 1.5px `LineStrong`; checked is `Accent` with a check; mixed shows a dash |
| Progress bar | 6px in rows, 8px in the panel, radius half the height, `Track` behind |
| File tile | 34 (rows) or 64 (panel), radius 9 or 16, `Surface`, extension in text |
| Dialog shell | see section 5 |
| Setting row and section | see section 6 |
| Theme card | 236 wide, 8 padding, 128px live preview, radius 16, `Accent` ring when selected |
| Day chip (scheduler) | 56 x 40, radius 10, selected uses `Accent` fill |
| Icons | One stroke icon set, 24px grid, 1.8 stroke, rendered at 12–16px; keep to a single set |

Implementation notes:
- **Drop overlay**: place it over the whole window and drive it from window-level `DragDrop.DragEnter` / `DragOver` / `DragLeave`. Apply Avalonia's `BlurEffect` to the content underneath. `Border` cannot draw a dashed line, so use a `Rectangle` with `StrokeDashArray`. If the overlay does not accept the drop itself, `DragLeave` fires whenever the pointer crosses onto it and the overlay flickers, so let the overlay handle the drop or make it non-hit-testable and track enter/leave at window level.
- **Linux drags**: browsers provide links as `text/uri-list` or `text/plain`, and this varies between X11 and Wayland. Accept both and pull URLs out of plain text.
- **List performance**: virtualize the list. Row heights are fixed on purpose.
- **Long names**: middle truncation needs a custom text control (head with ellipsis, fixed tail). Do not use a single `TextTrimming` setting.

## 9. Scope and staging

Suggested order for Claude Code:

1. Tokens, theme loading and the two built-in themes.
2. Base control styles (section 8).
3. Main window: top bar, list, selection mode, detail panel, status bar.
4. Add download and Import downloads.
5. Settings pages.
6. Drag-and-drop overlay.
7. Glass effect with automatic solid fallback, theme import.

**Scheduler (deferred).** The mockup shows a separate Scheduler window: queues on the left (each with an on/off switch), and on the right the queue name, days of the week (with Every day, Weekdays and Weekends shortcuts), start time, stop time, simultaneous downloads, an optional speed limit, and a when-finished action (do nothing, quit AvaDM, shut down), plus a "Next run" line. It needs real core support: queues with recurrence rules, a stop time, and a when-finished action. Until that exists, ship Add download without the "Add to queue" option and without the Scheduler window; the design stays here for later.

### Existing behavior to preserve

The redesign changes how things look, not what the app does. Before removing or moving any control, check the code and make sure the behavior survives. Known behavior that must remain:

- The update flow in section 6.
- The header context menu on the download list: Move left, Move right, Show columns.
- The double-click action on finished downloads, minimize to tray or quit on close, start with the system, resume on startup, single-instance enforcement.
- Import from clipboard and from a file, per-download connections and speed limit, retry and timeout settings.
- Anything else found in the code that these mockups do not show. Add each such item to this file with its place in the new design.

## 10. Copy and formatting

- Sentence case. No exclamation marks. Actions that need more input end with an ellipsis ("Import theme…", "Manage queues…").
- Status words: Running, Paused, Queued, Failed, Completed.
- Dates: "Today, 22:59", "Yesterday, 20:19", then "Sep 24, 14:50". 24-hour time.
- Sizes with one decimal ("365.5 MB"), speeds like "2.8 MB/s", remaining time like "1m 12s".
- Destructive actions say what they do: "Remove" (from the list), "Delete files" (from disk).

## 11. Accessibility

- Visible keyboard focus: 2px `Accent` ring with a 2px offset on every focusable control.
- Everything reachable by keyboard. Dialogs trap focus, focus the first field, return focus on close.
- Icon-only buttons have accessible names. Status is always text as well as color. Switches expose on/off state; the segmented control exposes which item is selected.
- Row icon buttons are 28 px on desktop; keep at least 4px between them.

## 12. Open questions

For Claude Code: settle these from the code, then update this file. Do not ask the owner.

1. ~~Auto-retry failed downloads~~ **Answered in section 13.1.**
2. ~~Updater states~~ **Answered in section 13.2.**
3. ~~System notification or in-app?~~ **In-app toast** (section 13.2).
4. ~~Missing settings and features~~ **Listed and placed in section 13.3.**

Decided by default; the owner can change these:

5. Folder pickers use a folder icon inside the field everywhere (Add download, Import downloads and Settings > Downloads). There is no separate Browse button anywhere; the mockups now match.
6. The Glass effect setting is new; it was added by the design.
7. The status filter is single-select; multi-select is possible.
8. Not designed yet: Type menu contents, filter empty states, empty list and first run, the Storage page, the Progress and Connections tabs, context menu on rows, tray menu, delete-files confirmation, the Scheduler.
9. Shortcuts shown in the mockups (Ctrl K, Ctrl+Enter) are proposals.

## 13. Stage 0 audit addendum

Findings from reading the code (Stage 0, issue #38). Details and file:line references are in `docs/redesign-v2/audit/`. Items marked **(owner)** wait for an owner decision and are not final.

### 13.1 Setting labels and units (answers Q1)

- **Automatically resume failed downloads**: plain count, default 10, 0 turns it off (range 0-100). After a download ends Failed, AvaDM resumes it automatically up to this many times in a row; a manual resume, cancel or remove resets the count. It is not per chunk. A resumable download continues from its `.avadm` footer; a non-resumable one restarts from byte 0. Helper text: "Times AvaDM automatically resumes a download that has failed. 0 turns it off."
- **Retry attempts**: default 5 (0-20), retries of one failed chunk or whole-file attempt for connection errors, I/O errors, stalls and HTTP 408/429/5xx.
- **Delay before retrying**: seconds before the *first* retry (default 1, decimals allowed, > 0); later retries back off exponentially with jitter. Label it "Delay before first retry".
- **Give up after no data for**: seconds with zero bytes received (default 30, > 0). Reset on every byte; it is not a cap on total time.
- **Connections per download**: default 5, range 1-64.
- **Simultaneous downloads**: code default is **10** (range 1-100), not 1 as section 6 says. Use the real default.
- **Limit speed**: stored as bytes/s (null = off), edited in MB/s with 1 MB = 1,048,576 bytes, min 0.1, max 10000.

### 13.2 Update flow facts (answers Q2, Q3)

- The notice is an **in-app toast** (not an OS notification), bottom right, created for the silent startup check only, never auto-dismissed. "Update now" navigates to Settings and starts the download, as section 6 describes. A native tray item "Update available: X" also exists and stays.
- Updater states (today a set of booleans plus free-text phase strings, to become one state enum in the view model): Idle, Checking (manual), Up to date (manual), Available, Check failed (manual), Downloading, Paused, Verifying, Installing, Restarting, Finish manually (macOS dmg, .deb, unknown channel), Cancelled, Failed. macOS has no progress or pause; .deb and unknown channels only open the release page.
- Card treatment, all on the same `Surface` card (radius 14, padding 18, 44px tile, 14 / 700 title, 12.5 `Fg3` line, buttons right, 8px bar only while transferring). Idle and Up to date need no card.

| State | Title / line | Buttons |
|---|---|---|
| Available | "AvaDM 3.2.0 is available" / "You have 3.1.0 · 32.6 MB" | **Update now** (.deb, unknown: **Open release page**) |
| Downloading | as drawn; unknown total: "Downloading…" with an indeterminate bar; macOS: indeterminate bar, Cancel only | Pause, Cancel (danger) |
| Paused | "Download paused" / "12.4 MB of 32.6 MB", bar in `Fg3` | Resume, Cancel |
| Verifying | "Verifying download…" / "Checking the checksum", indeterminate | Cancel |
| Installing | "Installing AvaDM 3.2.0…" / "AvaDM will restart in a moment", full bar | Cancel, disabled once the file swap starts |
| Finish manually | "Finish updating" / the existing instruction text, success tile | Done |
| Failed | danger tile, "Update failed" / the error (2 lines) | Try again, Dismiss |
| Cancelled | back to Available, no message | |

- Manual check failure is a `Bad` text line next to **Check now**, not a card.
- Update settings: only "Check for updates on launch" exists (default on); it becomes one switch row on About & updates.
- The view model must add bytes text, speed, ETA and an error field (today only percent is kept). Keep `InstallUpdateCommand`, `PauseUpdateCommand`, `ResumeUpdateCommand`, `CancelUpdateCommand`, `CheckForUpdatesCommand` and the `UpdateService.ApplyUpdateAsync` contract; the UI layer does not touch the single-instance lock or relaunch handshake.
- Toast: keep it in-app, restyled per section 6. Generic info and error toasts (already used for "AvaDM is already running.", file-open failures and non-error download log messages) use the same style without the action button.

### 13.3 Existing features DESIGN.md does not show, and where they go

| Existing feature | Proposed place |
|---|---|
| Search also matches the URL (250 ms debounce) | Keep in the new Search field |
| Quick-add link box and the "+" button | Dropped by the design; replaced by Add download, the clipboard button and paste |
| "Resume all interrupted downloads" button | Status-bar chip "N interrupted · Resume all", shown only when there are interrupted rows |
| Delete key removes the selection | Keep |
| Header context menu, column resize grips, persisted order/visibility/sort | Keep (widths still not persisted) |
| Row statuses Interrupted, Scheduled, Cancelled | Add to the status table: Interrupted (`Warn`, line 2 "Not running in this session", action Resume); Scheduled (`Fg2`, line 2 "Starts Sep 24, 14:50", clock icon); Cancelled (`Fg3`) |
| Resume on a Failed row acts as Retry | Keep |
| Row context menu: Open file, Open containing folder, Copy download link, Move up/down in queue, Cancel schedule, Remove | Keep as a `Menu` with the same items; add "Speed limit…" |
| Per-download speed limit flyout | Detail panel stat plus the row menu item "Speed limit…" |
| Conflict panel in Add download (Resume / Overwrite / Rename & retry) | Inline warning block above the dialog footer |
| Schedule for later (date and time picker, exists today) | **(owner)** see 13.6 |
| Import buttons in the Add dialog | The header "Import list" menu (design) |
| Remove confirmation with "Also delete the downloaded file" checkbox | **(owner)** see 13.6 |
| Cancel confirmation ("Keep downloading" / "Cancel download") | Keep, restyled with the dialog shell |
| Log folder and repository path | Storage page; repository path is not persisted today, see 13.5 |
| Linux desktop shortcut: Add **and Remove** | General page, button toggles between the two |
| Start with system (starts minimized to tray) | General, switch; description keeps the tray note |
| GitHub logo link | About & updates, "Open GitHub" button |
| Tray menu (Open AvaDM, update item, per-download Pause/Resume with live progress, Exit) | Native menu, unchanged |

### 13.4 Things in the design that have no backing in the code

| Design item | Status |
|---|---|
| Status and Type filters with counts | New filter state and counts in the list view model; Type needs categories (today only the extension) |
| Sort menu | Bind to the existing column sort; status order needs a custom comparer |
| Upload speed in the status bar | No core support. **Dropped**; show download speed only (sum of running rows) |
| "Speed limit: Off" chip | The global default limit exists in settings but there is no live global limiter; the chip opens that setting **(owner)** |
| Detail panel: Average speed, Took, Connections for a finished download | Finish time and chunk count are not stored; needs core changes or those stats are hidden for finished downloads **(owner)** |
| Start now on a queued row | No manager call yet (queued rows can be paused, cancelled, reordered) |
| Probe line in Add download ("name · size · Supports resume"), free space hint | No public probe API and no free-space helper; new core/UI helpers |
| Import preview host, size, "Link expired (404)" per link | Needs a per-link probe that does not exist |
| Theme cards, Glass effect, Import theme | New (Stage 1 and 6) |
| Drag-and-drop | Nothing exists (Stage 5) |
| Ctrl K, Esc, Enter / Ctrl+Enter, paste anywhere | All new |

### 13.5 Conflicts with the code or with Avalonia

- **Settings apply immediately.** Today the Downloads fields are staged and saved by a Save button, with validation (directory required, delay and timeout > 0, concurrency >= 1) and, on save, a queue re-admit (`EnforceConcurrencyLimitAsync`, `AdmitQueuedDownloadsAsync`). Live apply must keep validation and the re-admit.
- **Repository path is not persisted** (it locates the database, so it cannot live in it). The Storage field has no effect after a restart. Treat it as a read-only value with an "Open" button unless a bootstrap file is added **(owner)**.
- **Backdrop blur does not exist in Avalonia.** `BlurEffect` blurs the element it is on, not what is behind it. Menus and toasts cannot blur the window behind them; they use the translucent `Menu` color. Real glass comes only from the OS (`TransparencyLevelHint`). Dialog and drop scrims blur the content layer beneath with `BlurEffect`, only while the overlay is open (cost on long lists).
- **Window shadow** (`0 30 80`) only works in a fully transparent borderless window and Linux compositors often ignore it. Optional.
- **Title bar as top bar.** Extending into the decorations works on Windows and macOS; on Linux it depends on the compositor (X11 window managers, Wayland client-side decorations), so custom caption buttons and a fallback to system decorations are needed. Interacts with the existing `--minimized` first-render workaround.
- **Linux glass** is honoured only by some compositors; the automatic solid fallback and the Glass switch (hint `None`) are required, as section 3 says.
- **Uppercase and letter-spacing:** Avalonia has no text-transform and `LetterSpacing` is in pixels (0.06em at 11px is about 0.66).
- **Fixed 52px rows** need a row-layout rewrite (rows today are content height, with a nested items control of cells). User-resizable column widths are kept and are not in the design.
- **Icons:** current icons are filled Material-style geometries; the design wants one 1.8-stroke outline set on a 24 grid. A new icon set is part of Stage 1. Missing: search, chevron, check, alert, link, copy, clock.
- **Existing tokens and metrics** (Dark.axaml, Light.axaml, Metrics.axaml) do not match DESIGN.md (radii 4/6, sizes 20/15/13/11, spacing 4/8/12/20). They are replaced, not extended.
- **Section 9 is wrong about scheduling.** The core already has a Scheduled state (one-shot date and time) and queue reordering. What it lacks is named queues, recurrence, stop time and when-finished actions. The deferred part is unchanged: no Scheduler window and no named "Add to queue".

### 13.6 Owner decisions

1. **Schedule for later / queues / Scheduler: undecided.** The owner wants to discuss queues and the scheduler first and may implement core changes before the UI. Until then the Add download dialog keeps today's "Schedule for later" behavior unchanged, and the Start segmented control is not built.
2. **Remove and Delete files are split as in the design.** Remove takes the item out of the list and keeps the files, with no file-delete option. Delete files is a separate action with its own confirmation. (Replaces today's "Also delete the downloaded file" checkbox.)
3. **Settings apply immediately**, validated per field: an invalid value is shown inline and not applied. The queue re-admit (`EnforceConcurrencyLimitAsync`, `AdmitQueuedDownloadsAsync`) runs when the concurrency setting changes.
4. **Storage > Repository path is read-only** with an Open button.
5. **Persist finish time and connection count** in core so the detail panel can show Took, Average speed and Connections for finished downloads. This is a core/database change made before or with Stage 2 (needs its own issue/PR).
6. Still open: what the status-bar "Speed limit" chip does without a global live limiter.
