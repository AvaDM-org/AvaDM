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
- [ ] 1. Foundation (tokens, theme loader, Figtree, icons, ControlThemes, `--gallery`)
- [ ] 2. Main window
- [ ] 3. Detail panel + confirmations
- [ ] 4. Add download + Import downloads
- [ ] 5. Scheduler window
- [ ] 6. Settings
- [ ] 7. Drag and drop, Glass switch, theme cards, Import theme
- [ ] 8. Final pass

## Decisions and deviations

## Open issues
