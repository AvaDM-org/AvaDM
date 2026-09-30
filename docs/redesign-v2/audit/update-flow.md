# Audit: update flow (Stage 0)

Source: read-only sub-agent, paths under `src/AvaDM.UI`. Answers DESIGN.md section 12 Q2 and Q3.

## Notice (Q3): drawn in-app, has an action
- `MainWindowViewModel.ShowUpdateAvailableToast` (ViewModels/MainWindowViewModel.cs:78-88) adds a `ToastViewModel`; `MainWindow.axaml:34-66` renders toasts in a bottom-right overlay. Style `Border.toast` (Styles/Toast.axaml:9-15): SurfaceAlt, 1px border, RadiusCard. No blur, icon tile or title today.
- Single line "AvaDM {ver} is available.", primary "Update now", close button. `autoDismiss: false`; other toasts auto-dismiss after 5 s (ToastViewModel.cs:15).
- "Update now": `NavigateToSettings()`, then `_settingsViewModel.InstallUpdateCommand`, then the toast dismisses. Settings is one page today, so no page selection happens.
- Only shown for the silent startup check (SettingsViewModel.cs:443-444); a manual check does not toast.
- Tray menu also has "Update available: {ver}" (Services/TrayIconService.cs:142-148), native, stays as is. (Agent did not open `ShowUpdateSettings`.)

## Updater states (Q2)
No state enum: booleans and strings in SettingsViewModel.cs:131-189 (`IsCheckingForUpdates`, `IsUpdateDownloading`, `IsUpdateDownloadActive`, `IsUpdatePaused`, `UpdateDownloadProgressPercent`, `UpdateDownloadIsIndeterminate`, `UpdateStatusMessage`, `LatestUpdateCheck`). `IsUpdateDownloadActive` is derived by comparing the phase string to "Downloading update..." (line 486): fragile, replace with a state enum.

| State | Text today | Controls today |
|---|---|---|
| Idle | none | Check for Updates |
| Checking (manual) | "Checking for updates..." | Check disabled |
| Up to date (manual) | "You're up to date." | Check |
| Available | "AvaDM X is available." | Check, "Update Now" |
| Check failed (manual) | "Couldn't check for updates: {msg}" | Check |
| Downloading | "Downloading update..." | bar (indeterminate if no total), Pause, Cancel |
| Paused | unchanged text | Resume, Cancel |
| Verifying | "Verifying download..." | Cancel |
| Installing | "Installing update..." | Cancel (honoured only until file swap) |
| Restarting | "Restarting AvaDM..." (AppImage/portable) | none, then app exit |
| Done, manual steps | macOS: drag into Applications; .deb: opened release page; Unknown: opened release page | none |
| Cancelled | "Update cancelled." | back to Available |
| Failed | "Update failed: {msg}"; checksum mismatch; no matching asset; no write access to {dir} | back to Available |

Per channel (UpdateService.cs:137-152): Windows installer/portable, AppImage, Linux portable = full flow. MacOsDmg downloads and verifies but passes null progress/pause (line 431), so no bar and no pause. LinuxDeb and Unknown open the release page. Checksum check skips silently if SHA256SUMS.txt or its line is missing.

## Update settings
Only `AutoUpdateEnabled` (default true, `UiPreferencesRepository.AutoUpdateEnabledKey`), currently two buttons in the "Updates" card (SettingsView.axaml:355-372), read in App.axaml.cs:131. No channel/prerelease/interval settings. Version text "Version {CurrentVersion}" (line 375).

## Data for the card
Available: percent, indeterminate flag, latest/current version, `ReleaseUrl`, `Channel`, `Asset.Name`/`Asset.Size`. `UpdateDownloadProgress(BytesDownloaded, TotalBytes?)` is reported per 80 KB (UpdateService.cs:480) but the VM keeps only percent. **Missing, to add in VM:** bytes text, speed (sliding window), ETA, state enum, structured error, paused text. No release notes (`body` not deserialised).

## Preserve
UI layer does not touch the single-instance lock or relaunch handshake; all in UpdateService.cs (`RelaunchAfterExitAndSignal` 396-414, Windows portable script 367-385, `/AVADMRELAUNCH=1` 285-289). UI coupling: `_requestAppExit()` (SettingsViewModel.cs:498-499) and the SingleInstance toast (App.axaml.cs:113-117). Keep `InstallUpdateCommand`, `PauseUpdateCommand`, `ResumeUpdateCommand`, `CancelUpdateCommand`, `CheckForUpdatesCommand` and the `ApplyUpdateAsync` signature.

## Proposed card per state (to add to DESIGN.md section 6)
Same Surface card for all (radius 14, padding 18, 44px tile, title 14/700, line 12.5 Fg3, buttons right, 8px bar only while transferring). Idle and Up to date need no card.
1. Available: download icon; "AvaDM 3.2.0 is available"; "You have 3.1.0 · 32.6 MB"; primary Update now (.deb/Unknown: Open release page).
2. Downloading: as drawn; Pause, Cancel (danger). Unknown total: indeterminate bar, "Downloading…". macOS: title + indeterminate bar + Cancel only.
3. Paused: "Download paused", "12.4 MB of 32.6 MB", bar in Fg3, Resume + Cancel.
4. Verifying: "Verifying download…", "Checking the checksum", indeterminate, Cancel.
5. Installing: "Installing AvaDM 3.2.0…", "AvaDM will restart in a moment", full bar, Cancel disabled after file swap.
6. Finish updating (macOS/.deb/Unknown): existing instruction text, success tile, Done dismisses.
7. Failed: danger tile, "Update failed", error text (2 lines), Try again + Dismiss.
8. Cancelled: back to Available, no message.
9. Check failed (manual): danger text line beside Check now, not a card.

Notification: keep the in-app toast, restyle per section 6; "Update now" keeps navigate-to-About-&-updates + start install. Auto-check becomes one Switch row "Check for updates on launch".
