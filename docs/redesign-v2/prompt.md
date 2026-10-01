We're doing the full UI redesign now, end to end, in one pass. The app has no users, so there is no
need to keep old views working between steps or to write compatibility shims. Replace old views, styles
and view models outright. What must survive is behavior, not looks: DESIGN.md section 9a
"Existing behavior to preserve" (docs/DESIGN.md). Stage 0 (audit) is done and DESIGN.md is reconciled with the code.

Read first: CLAUDE.md, then docs/DESIGN.md (all of it). The mockups are in docs/design-files/:
png/dark/ and png/frost/ (every screen, 2x, same names and order in both), avadm-boards-html-and-themes/html/
(the original *.dc.html boards; open the matching one for exact sizes and colors), and the two theme JSON
files in avadm-boards-html-and-themes/ (copies also in docs/). Its README.md explains the export.
List the folder first and record the layout in PROGRESS.md. File names: the light Main board is
Frost.dc.html, other light boards end in "Light", and the PNGs are numbered 01-Main ... 20-UpdateNotice.
DESIGN.md is the spec. If a picture and DESIGN.md disagree on a number, DESIGN.md wins. The mockups'
blur is a browser approximation: Avalonia has no backdrop blur (DESIGN.md section 3 and 13).

Process (so nothing gets lost):
- One long-lived branch, redesign/v2. Do not merge to main until the end.
- Create docs/redesign-v2/PROGRESS.md first: the step list below as a checklist, a "Decisions and
  deviations" log, and an "Open issues" list. Update it at the end of every step. It is the handoff
  file: a fresh session must be able to continue from it and DESIGN.md alone.
- Each step = its own commit group with the prefix "redesign(step N): ...". Core/database changes go in
  their own commits ("redesign(core): ...") with tests, never mixed into view commits.
- At the end of each step: build, run all tests, run the app, take Avalonia MCP screenshots of the
  screens in that step in Dark glass and Frost (and glass off for the main window), compare with the
  matching boards, fix differences, then tick the checklist. Keep screenshots out of git except a
  short list of final ones in docs/redesign-v2/shots/.
- Do not wait for me between steps. Keep going unless you hit a real decision that DESIGN.md does not
  answer and that you can't reasonably default. In that case write it in PROGRESS.md "Open issues",
  pick the simplest option, and continue.
- If DESIGN.md is wrong, impossible in Avalonia, or missing something, fix DESIGN.md in the same
  commit and log it under "Decisions and deviations".

Steps, in order:
1. Foundation. Replace Dark.axaml/Light.axaml/Metrics.axaml with the two theme dictionaries (Dark glass,
   Frost) from the theme JSON files, plus shared spacing/radius/height/typography resources. Theme
   loader that parses a theme JSON into the same DynamicResource keys (instant switching, solidFallback
   for Glass; the loader should make the later Glass switch trivial). Keep the stored ThemeVariant
   preference; Dark stays the default. Embed Figtree (check +tnum). One 1.8-stroke icon set on a 24 grid.
   Full ControlThemes for every row of the section 8 component table (keep Fluent as base, replace
   controls one at a time). A debug-only "Style gallery" (--gallery) showing every control and state,
   with the Fg2/Fg3 contrast ratios composited as discussed (text alpha over each surface it sits on,
   solid Glass, Glass+Bar, Glass+Panel, plus a white and black backdrop bound for glass-on; report,
   don't fail).
2. Main window. Top bar (search, Status/Type/Sort dropdowns with counts, clipboard, Add download,
   settings), column header, 52px rows with middle-truncated names and all display statuses (section 4),
   hover/selected row actions, selection mode toolbar, status bar with the speed readout and the
   Speed limit chip + popover (make the total limit apply live via SetGlobalSpeedLimit; keep validation).
   "N interrupted · Resume all" chip. Header and row context menus, tray menu unchanged.
3. Detail panel (General, Progress, Connections tabs; Took/Average speed/Connections from the stored
   stats) and the confirmations: Cancel, Remove (keeps files), Delete files (separate dialog), bulk
   variants. This step needs the Remove / Delete files split in the view models (core call stays
   RemoveDownloadAsync(id, deleteFile)).
4. Add download and Import downloads with the queue picker and the Run once presets
   (ScheduleDownloadAsync), advanced options ("Limit this download"), conflict panel. Probe line and
   free-space hint: build a small probe + free-space helper (HEAD or ranged GET); for Import, per-link
   probe only if it stays simple, otherwise log it in Open issues and skip. "Pick date and time...":
   use a standard date + time picker in a popover styled like the others.
5. Scheduler window (queues, One-time group, recurrence, stop time, cap, when-finished action,
   delete-queue choices). The when-finished countdown and the OS action (quit, sleep, shut down) are
   host work: build them if straightforward (30 s countdown with Cancel), otherwise log and leave the
   QueueFinished event wired.
6. Settings: General, Downloads, Appearance, Storage, About & updates. Settings apply immediately with
   inline validation and the queue re-admit on concurrency change. Update flow: one state enum in the
   view model, the card states from DESIGN.md section 6, the in-app toast restyled. Keep every update
   command and the UpdateService.ApplyUpdateAsync contract.
7. Drag and drop overlay (section 4), Linux drag formats, then the Glass effect switch with automatic
   solid fallback, theme cards, Import theme... .
8. Final pass: both themes x glass on/off x long names x empty list x very long list, keyboard
   focus rings, AutomationProperties on every icon-only button, remove dead styles/views/resources,
   update CLAUDE.md, and finish PROGRESS.md with a summary.

Rules throughout: no raw colors, sizes or radii in views (everything from Themes/ and Styles/);
reuse a control style before creating one and add new ones to the component list in DESIGN.md.
Do not implement fairness between downloads under a total limit, and do not add a per-queue speed
limit. Don't touch AvaDM.Core except where a step above says so or DESIGN.md requires it.

Already settled in an earlier planning round (don't re-ask):
- Control heights: buttons, dropdown triggers, search and stepper 36; text fields 38; the segmented
  control is 40 high outside (32px items + 3px padding + 1px border). The mockups use border-box, so
  these are outer heights. DESIGN.md already has this.
- Uppercase headings: write the text in uppercase in the resources; LetterSpacing 0.66 px at 11px.
- Glass: build Glass as a resource the loader can swap to solidFallback.Glass.
- Contrast: composite the text's own alpha over each surface it sits on (solid Glass, Glass+Bar,
  Glass+Panel, plus Surface and Field on those). For glass-on, also bound it over pure white and pure
  black behind Glass. Show the ratios in the style gallery; report, don't fail the build.
- Base theme: keep Fluent and replace controls one at a time with full ControlThemes (Button, CheckBox,
  ToggleSwitch, ProgressBar, TextBox, and so on). If Fluent's states fight you badly, note it in
  PROGRESS.md; do not switch to the Simple theme unless it's clearly worth it.