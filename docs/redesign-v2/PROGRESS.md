# Redesign v2 - PROGRESS (handoff file)

Branch: `redesign/v2` (long-lived, do not merge until the end). Tracking issue: #38. Brief: `prompt.md`. Spec: `docs/DESIGN.md`.
A fresh session continues from this file + DESIGN.md alone.

## Design files layout (`docs/design-files/`)
- `README.md` - how to read the export.
- `avadm-boards-html-and-themes/dark-glass.theme.json`, `frost.theme.json` - the token files (`#AARRGGBB`). (A copy of each also sits in `docs/`.)
- `avadm-boards-html-and-themes/html/*.dc.html` - 40 original boards, plain HTML/CSS with exact pixel values. Dark: `Main`, `Filters`, `Selection`, `Completed`, `States`,
  `ContextMenu`, `SpeedLimit`, `Drop`, `DropNoLink`, `AddDownload`, `AddDownloadScheduled`, `QueuePicker`, `ImportDownloads`, `Scheduler`, `SettingsGeneral|Downloads|Appearance|Storage|About`, `UpdateNotice`.
  Light = same name + `Light`, except the light Main board which is `Frost.dc.html`.
- `png/dark/` and `png/frost/` - `01-Main` ... `20-UpdateNotice`, 2480x1640 (1240x820 @2x), same names/order in both themes.

## Checklist
- [x] 1. Foundation (tokens, theme loader, Figtree, icons, ControlThemes, `--gallery`)
- [x] 2. Main window
- [x] 3. Detail panel + confirmations
- [x] 4. Add download + Import downloads
- [x] 5. Scheduler window
- [x] 6. Settings
- [x] 7. Drag and drop, Glass switch, theme cards, Import theme
- [x] 8. Final pass

## How to run / screenshot (no Avalonia MCP screenshot tool is connected in this environment)
Debug builds only: `dotnet build src/AvaDM.UI && src/AvaDM.UI/bin/Debug/net10.0/AvaDM.UI <flags>` with
`--gallery` (style gallery), `--theme dark-glass|frost`, `--no-glass`, `--size WxH`, `--shot out.png` (renders the
window over a stand-in wallpaper after `--delay` ms, then exits), `--scroll Y` (gallery). These skip the
single-instance lock. Tests: `dotnet run --project test/AvaDM.UI.Tests` (MTP runner; `dotnet test` is refused on .NET 10 SDK).

## Decisions and deviations
- Step 1: theme JSONs are copied into `src/AvaDM.UI/Assets/Themes/` (embedded); code never reads `docs/`. Static `Themes/DarkGlass.axaml` /
  `Frost.axaml` mirror the JSON (test `StaticAxamlDictionary_MatchesTheThemeJson` keeps them in sync); `ThemeManager` overlays the same keys at runtime.
  Token brush key = token name (`Fg`), color key = `FgColor`. Shadows (`ShadowMenu/Dialog/Window`) live in the per-variant dictionaries.
- Step 1: Figtree shipped as four static instances (400/500/600/700, made with fontTools instancer from the OFL variable font; `tnum` verified present and
  rendering) because a single variable file does not give reliable weights in Avalonia. Inter package removed.
- Step 1: icons are a custom `Icon` control (24 grid, 1.8 stroke scaled with size) over `StreamGeometry` keys `Icon<Name>`; old filled svg assets removed.
- Step 1: `ToggleSwitch` template must contain `PART_MovingKnobs` and a Panel `PART_SwitchKnob` (compile-time required); knob position is driven by `:checked` Margin.
- Step 1: ControlThemes done: Button (+variants), TextBox, CheckBox, ToggleSwitch, ProgressBar, Stepper (new control), ListBox/ListBoxItem, segmented ListBox,
  ContextMenu/MenuFlyoutPresenter/FlyoutPresenter/MenuItem/Separator/ToolTip. Still to style when first used: ComboBox, CalendarDatePicker/TimePicker (step 4), ScrollBar.
- Old Settings/Add/Import/confirmation views are knowingly broken at runtime (old resource keys) until their steps replace them.

- Step 2: core `CancelDownloadAsync` deletes the `.avadm` file, so DESIGN.md (Cancelled "Partial file kept", cancel dialog) was corrected: Cancelled row line 2 is "Progress discarded", its action is "Restart", and the cancel dialog says the download can't be resumed.
- Step 2: custom title bar uses Avalonia 12 `WindowDecorations="None"` + `ExtendClientAreaToDecorationsHint` + `WindowDecorationProperties.ElementRole` (TitleBar, Resize*, caption buttons). Fallback: env `AVADM_SYSTEM_DECORATIONS=1` uses the OS title bar. The window asks for AcrylicBlur/Blur/Transparent; `ActualTransparencyLevel == None` switches the theme to its solid Glass and square corners.
- Step 2: Progress % column removed (merged into the Status cell); "Created" is now "Added"; header text is uppercase via `DownloadColumnViewModel.Header` (menu uses `Title`).
- Step 2: the quick-add box is gone: the clipboard button opens Add download prefilled for one link, Import downloads for several (nothing starts unconfirmed).
- Step 2: Remove / Delete files split lives in `RemoveConfirmationViewModel(rows, deleteFiles)`; the old single/bulk remove VMs and views were deleted.
- Screenshots: no Avalonia MCP screenshot tool is available here, so Debug builds have a harness (`--demo --data <dir> --shot out.png --theme --no-glass --select --show status|type|sort|limit`); real popups are separate surfaces a window render does not capture, so `--show` places the flyout content inline.
- Menus/popovers have no backdrop blur (Avalonia limit); the translucent `Menu` colour lets row text show through slightly.

- Step 3: `DialogShell` control (Controls/DialogShell.cs) is the shared dialog shell: title + close, body, footer with hint and buttons; Esc closes, Enter / Ctrl+Enter confirms. Confirmations: `CancelConfirmationView`, `RemoveConfirmationView` (Remove keeps files; Delete files is its own danger dialog; names listed when several).
- Step 3: detail panel (`DownloadDetailView`): General / Progress / Connections for one download, "Selection" summary for several; Took / Average speed / Connections come from the persisted record. Per-connection bars use `SegmentedProgressBar` (first one rounded bar per connection with 3px gaps; since #124 one bar for the whole file, each connection filling its own part, no gaps).

- Step 4: `LinkProbe` (HEAD, then a one-byte ranged GET) and `DiskSpace` are the probe + free-space helpers; the probe line states are Checking / Ok / Warn (can't resume) / Error (incl. not enough free space). Import downloads probes every link (4 at a time): unusable links (any HTTP status answer) are unticked, disabled and marked in Bad ("Link expired (404)"); network failures just leave the link as is. Probes live in the UI project; the core is untouched.
- Step 4: queue picker = `Button.dropdown` + flyout with two pages (queues / Run once presets, then "Pick date and time…" swaps to a calendar page in the same flyout). Run once presets and picked times go through `ScheduleDownloadAsync`; a named queue through `AddDownloadAsync(..., queueId)`. The stock Avalonia `Calendar` could not be themed from the tokens, so `MonthCalendar` (own control, Monday-first) is used with Steppers for the time.
- Step 4: with a flyout open over the dialog the Menu colour is translucent, so every menu/popover template now has an opaque `SolidGlass` layer under it (no backdrop blur in Avalonia means rows would otherwise show through).
- "Manage queues…" calls `DownloadListViewModel.OpenScheduler` (wired in step 5).

- Step 5: Scheduler = `SchedulerWindow` (modal, 980x640, same borderless glass shell as the main window) + `SchedulerViewModel`. Edits apply after a 350 ms pause through `UpdateQueueAsync`; invalid input (bad HH:mm, start == stop, missing name) is shown inline and not saved. Start / stop are text fields (HH:mm, 24 h) with a clock icon, not a time picker. Opened from "Manage queues…" and from a new "Scheduler" chip in the status bar (not in the mockups; added because otherwise the window is only reachable from inside Add download).
- Step 5: when-finished host side is built; the centered toast was replaced (#66) by the DESIGN.md section 9 countdown: `CountdownViewModel` shared by `CountdownWindow` (bottom-right, no focus steal), a Warn status-bar chip and a tray item/tooltip, length in Settings > Downloads > Queues (default 30 s), no separate OS notification (the window is the notice), shadow not drawn; `PowerActions` runs Sleep / Shut down (systemctl, `shutdown`/rundll32, pmset/osascript) and Quit exits the app. Only one countdown at a time. Not tested against a real suspend/poweroff.

- Step 6: Settings are five pages (`SettingsView`, nav on a Panel). Everything applies at once: switches/segmented controls immediately, Downloads fields after a 400 ms pause, each validated on its own (an invalid folder / MB/s value is shown inline and skipped). Changing "Simultaneous downloads" calls `EnforceConcurrencyLimitAsync` + `AdmitQueuedDownloadsAsync`. "Limit total speed" is the same live limit as the status-bar chip (both follow `GlobalSpeedLimitChanged`). Repository path is read-only with Open folder; a Themes folder row was added to Storage.
- Step 6: updater is one `UpdateState` enum (Idle, Checking, UpToDate, Available, CheckFailed, Downloading, Paused, Verifying, Installing, Restarting, FinishManually, Failed; Cancelled goes straight back to Available). The card shows bytes / speed (smoothed over ~1 s) / ETA; Cancel is disabled while installing; macOS has no Pause; .deb and unknown channels say "Open release page". `InstallUpdateCommand`, `PauseUpdateCommand`, `ResumeUpdateCommand`, `CancelUpdateCommand`, `CheckForUpdatesCommand` and `UpdateService.ApplyUpdateAsync` are unchanged in contract. The update toast ("Update available") opens Settings > About & updates and starts the install.
- Step 6: the Appearance page has theme cards with live previews (drawn from each theme's own tokens), the Glass switch, Import theme… (file picker) and a contrast warning; the theme choice persists as `ThemeId` (legacy `ThemeVariant` is still written, and read as Dark/Light on first run).

- Step 7: drag and drop is handled on the window (`DragDrop` enter / over / leave / drop). `Inspect` accepts `DataFormat.Text`, any text-like platform format (`text/uri-list`, `text/x-moz-url`, `text/plain`, Windows URL) and files, because X11 and Wayland differ; the link count is only shown when the text is readable during the drag. Leave is debounced (150 ms) so the overlay never flickers, and the overlay is not hit-testable. Drop reads links from text and from .txt / .list / .metalink / .xml / .url files (<= 2 MB) with `LinkExtractor`; one link opens Add download, several open Import downloads; a .json file imports a theme. Untested on a real browser drag in this environment (no pointer automation); logic is covered by unit tests only for the link extraction.
- Step 7: Glass switch and the automatic solid fallback were built in steps 2 and 6 (`ThemeManager.SetGlass`, `MainWindow.UpdateGlass`); theme cards and Import theme are on Settings > Appearance.

- Step 8: audit done: every icon-only button has `AutomationProperties.Name` (scripted check); the keyboard focus ring is a 2px Accent ring with a 2px offset on Button, TextBox, CheckBox, ToggleSwitch, Stepper, list items and segmented items (Avalonia's own focus adorner is switched off; the controls must not clip to their bounds or the ring is cut off); Ctrl+V on the Downloads page adds the clipboard's links (this was claimed here but not actually wired until #78); the old `github-logo.png`, `SpeedLimitEditor`, `StatusChip`, the svg icons, the old Dark/Light/Metrics files and the old confirmation / list views are gone. `docs/ui-implementation-plan.md` is marked superseded. CLAUDE.md, DESIGN.md and CHANGELOG.md are updated. Final screenshots are in `docs/redesign-v2/shots/` (stand-in wallpaper behind the glass).

## Summary

The whole UI was rebuilt on branch `redesign/v2` in eight steps (tokens and theme loader; main window; detail panel and confirmations; Add download and Import downloads; Scheduler; Settings; drag and drop; final pass) without touching `AvaDM.Core`. Tests: `dotnet run --project test/AvaDM.UI.Tests` (67 pass); the solution builds in Debug and Release (the gallery / harness is excluded from Release).

## Open issues
- **Not verified on a real desktop session.** All screenshots come from the in-app offscreen renderer in this environment, not from a window on a real compositor. Not exercised by hand: dragging / resizing the borderless window and the resize grips on X11 and Wayland, the real OS blur behind Glass (the solid fallback path is covered by the `--no-glass` captures), a real browser drag onto the window, the sleep / shut down commands, autostart and the applications-menu shortcut buttons, and the update install itself (the card's states were rendered with fake data). `AVADM_SYSTEM_DECORATIONS=1` is the escape hatch if a compositor mishandles the borderless window.
- Menus, popovers and toasts are translucent without backdrop blur (an opaque layer sits underneath so nothing shows through). The mockups' blur cannot be reproduced in Avalonia.
- The window shadow (`ShadowWindow`) is defined but not drawn: it needs a fully transparent window and most Linux compositors ignore it.
- Type filter categories come from a fixed extension list; unknown extensions land in "Other".
- Fairness between downloads under a total limit and a per-queue speed limit are deliberately not implemented (per the brief).
- View models that use `DispatcherTimer` (`DownloadListViewModel`, `SettingsViewModel`, `SchedulerViewModel`, `AddDownloadViewModel`) have no unit tests; the Avalonia headless platform is not set up in the test project. Their pure helpers (status mapping, formatting, link probe / extraction, theme and contrast) are tested.
- Scheduler start / stop times are HH:mm text fields, not a time picker.
- "Pick date and time…" does not let you pick a date in the past, but a time earlier today with today's date is rejected only on submit ("That time has already passed").
- Not verified by hand: the countdown window's placement on a real multi-monitor desktop and under Wayland (compositors may ignore `Position` for an unmanaged window), and its Esc key (it never takes focus unless clicked).
- The tray menu is unchanged (besides the countdown item) and still uses the old wording ("Pause" / "Resume" submenu per running download).
- Fix: on Linux (Wayland session, Avalonia 12.1.1) the borderless window's resize cursor showed but neither the title bar drag nor the resize grips did anything - `ElementRole` alone isn't acted on there. `Controls/WindowChrome` now honours the roles itself (`BeginMoveDrag` / `BeginResizeDrag`, double-click on the title bar maximizes), attached to `MainWindow` and `SchedulerWindow`. Buttons and text boxes in the title bar handle their own press, so they still work. Needs a manual check on X11 and Wayland.
- Fix: column resize grew a column from its left edge (Name, flexible, gave way). Name now has a grip too and becomes fixed-width on the first drag (`DownloadColumnsViewModel.NameGridLength`, min `NameMinWidth` 220), so the dragged edge follows the pointer; header and list sit in one horizontal `ScrollViewer` (`TableScroller`) so growing past the window scrolls. Widths still aren't persisted. Drag itself not exercised in the offscreen renderer - needs a manual check.
