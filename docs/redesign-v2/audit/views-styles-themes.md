# Audit: current views, styles, themes vs DESIGN.md (Stage 0)

Source: read-only sub-agent; paths under `src/AvaDM.UI`. Two points were from memory and unchecked: Avalonia 12 window-decoration API names, and Figtree `tnum` support (both verified in Stage 1).

## 1. Views mapped to DESIGN.md section 2
Single window, no router: MainWindow.axaml:19-29 swaps DataTemplates (DownloadListView, SettingsView). Every dialog is an in-page overlay (DownloadListView.axaml:226-259), each a `Border Background="#99000000"` around a centered view.

| Current | DESIGN counterpart / gap |
|---|---|
| DownloadListView + DownloadRowView (two-bar toolbar, header, ListBox) | Main. Missing: status bar, detail panel, Status/Type/Sort dropdowns, "Ctrl K", filter menu; search is inline |
| Toolbar trash icon on `HasSelection` (:120-126) | Selection mode, partial: no "N selected", Resume, Pause, Open folder |
| AddDownloadView (440 wide) | Add download. Lacks probe line, Start segmented control, folder icon inside field (has Browse, :55), free-space hint |
| "Schedule for later" (AddDownloadView:64-72), ScheduledStartText, Cancel schedule, queue move up/down | Not in DESIGN (Add to queue / Scheduler deferred). Preserve/place |
| Conflict panel (AddDownloadView:108-123) | Not in DESIGN. Keep |
| BulkImportView (520 wide) | Import downloads (640). Lacks host, size, middle truncation, "Found N links in..." header. Import buttons (AddDownloadView:59-62) -> "Import list" menu |
| SettingsView (479 lines, one scroll, Save button :472-475) | Settings: no left nav/pages; Save contradicts "apply immediately" |
| Settings Appearance Dark/Light buttons (:184-200) | Theme cards + Glass + Import theme (no loader, no Glass setting) |
| Settings update row (:372-420) | About & updates update card |
| Toasts (MainWindow.axaml:34-66, Styles/Toast.axaml) | UpdateNotice toast; in-app; also used for "already running" and log messages |
| Remove / Cancel / BulkRemove confirmation views | No counterpart; keep, restyle with dialog shell |
| SpeedLimitEditor + row speed Flyout (DownloadRowView:143-194) | No board; per-download, distinct from status-bar global chip |
| Row + header context menus | Header menu preserved by DESIGN; row menu undesigned |
| Tray (App.axaml:12-16, TrayIconService) | Tray menu undesigned |

DESIGN screens with no counterpart: Status/Type/Sort menus, bulk toolbar, detail panel, status bar, drop overlay (no `DragDrop`/`AllowDrop` anywhere), Scheduler (deferred), Settings nav, Storage page, theme cards, Glass.
In code but not DESIGN (settings): Speed Limit section (:128), Storage paths (:150-172), Desktop Shortcut (:430-450), auto-retry (:111).

## 2. Resources, theme mechanism, styles
- Themes/Dark.axaml, Light.axaml in `ResourceDictionary.ThemeDictionaries` (App.axaml:20-23); Themes/Metrics.axaml, Controls/Icons.axaml merged (:24-29).
- `RequestedThemeVariant="Dark"` static (App.axaml:4), overridden at startup from `ThemeVariantKey` (App.axaml.cs:155-159); Settings switches live; views use DynamicResource. No JSON loader, no Glass/solid fallback, no Frost.
- Keys (same in both): Background, Surface, SurfaceAlt, Border, TextPrimary/Secondary/Disabled, Primary(+Hover/Pressed), OnPrimary, Success, Warning, Danger, Info (Color + Brush each, Dark.axaml:7-40), chip tints (44-50), SelectionBrush (54). Missing vs DESIGN: Glass, Edge, Fg/Fg2/Fg3, Hair, Line, LineStrong, Field, Hover, Bar, Panel, Track, Menu, Scrim, Accent naming.
- Metrics.axaml: spacing 4/8/12/20 and 16 (9-13), RadiusControl 4, RadiusCard 6, RadiusPill (25-27), sizes 20/15/13/11 (33-44), MonoFontFamily (31). Radii/sizes don't match DESIGN (5/8/10/12/14/16/18; 24/18/16/13.5/13/12.5/12/11.5). Spacing 14/16/24 missing.
- Hard-coded: `#99000000` scrim (DownloadListView:227,234,241,248,255); `Background="White"`, `CornerRadius="3"` around GitHub logo (SettingsView:27-28); dialog widths (AddDownload 440, BulkImport 520, Cancel/Remove 380, BulkRemove 400); BulkImportView:34 Height 240; MainWindow 1000x650, min 800x500, MaxWidth 320 toast; SpeedLimitEditor Width 130; SegmentedProgressBar Height 6; DownloadRowView:185 Width 120; icon 18x18 (DownloadListView:87,109,117,125,132); inline paddings (Buttons.axaml:73,99; StatusChip:18); repeated `Duration="0:0:0.15"`; row layout widths (28 checkbox, 160 action strip, `220,...` search); mono font for numbers (DownloadRowView:128,135,146,156,161).
- Styles: plain `<Styles>` with classes (Buttons: primary, secondary, columnHeader, cell, icon, `Path.buttonIcon`; StatusChip; ProgressBar (+`.chunk`); Toast). ListBox `.downloads`, `Border.colGrip` inline in DownloadListView:25-63. One ControlTheme: `ColumnToggleItemTheme` (:14). No custom TextBox/CheckBox/ComboBox/Switch/Menu/ContextMenu/Flyout/NumericUpDown (stock Fluent). CalendarDatePicker one-off retemplate (AddDownloadView:15-25).
- Custom controls: StatusChip, SegmentedProgressBar, SpeedLimitEditor, Icons.axaml. None for middle truncation, segmented control, switch, stepper, dialog shell.

## 3. Window
Single Window (MainWindow.axaml:1-14): 1000x650, min 800x500, opaque `BackgroundBrush`, native title bar; no TransparencyLevelHint, ExtendClientArea, or decoration handling. OnExplicitShutdown (App.axaml.cs:82). With `--minimized` the window is never assigned as MainWindow (:98-102) because of the Linux first-render bug (Avalonia #2994, #18148) - relevant to transparent/extended windows.

## 4. Packages, fonts, icons
net10.0, compiled bindings default; Avalonia/Desktop/Themes.Fluent/Fonts.Inter 12.1.1; DiagnosticsSupport 2.2.3 (Debug); CommunityToolkit.Mvvm 8.4.0. `.WithInterFont()` (Program.cs:74); no Figtree, no Assets/Fonts. Icons: filled Material/Ant-style StreamGeometry (Icons.axaml), mixed viewboxes (Plus/Setting 1024), sizes 16/18 - not 1.8-stroke outline. No search/chevron/check/alert/link/copy icons. Assets/svg/*-black/white.svg unused; github-logo.png is a bitmap.

## 5. Conflicts between DESIGN.md and Avalonia / code
1. **Blur.** Avalonia has no backdrop-filter; `BlurEffect` blurs the element itself. Menus/toasts "blur 45px" is impossible (translucent `Menu` brush only). Real blur only via OS `TransparencyLevelHint`. Dialog/drop scrim blur = `BlurEffect` on the content layer beneath (cost on long list; apply only while overlay is open) + Scrim border.
2. **Dashed border**: use Rectangle/Path with StrokeDashArray, RadiusX/Y 18 (DESIGN already says so).
3. **Shadows**: BoxShadow works on Border, but the window shadow `0 30 80` only works in a fully transparent borderless window; compositors on Linux ignore it. Treat window shadow as optional.
4. **ExtendClientArea / title bar**: fine on Windows/macOS; Linux is backend/compositor dependent (X11 WMs often no native buttons; Wayland CSD may leave none). Need custom caption buttons, fallback to system decorations, careful test with `--minimized`/first-map bug. API names in Avalonia 12 to verify.
5. **Linux acrylic/blur**: hint list honoured only by some compositors; transparent window may render black/opaque without one. DESIGN's ActualTransparencyLevel -> solidFallback plan is correct and required; Glass-off must set hint None and use opaque background.
6. **tnum**: `FontFeatures="+tnum"` supported; Figtree support must be checked; current code uses a mono font for numbers.
7. **Letter-spacing**: `LetterSpacing` is in px (0.06em at 11px ~ 0.66); no text-transform, so uppercase via converter or pre-uppercased text.
8. **ControlTheme vs Styles**: Fluent Button state templates override Background; Switch, CheckBox (mixed), ListBoxItem, ComboBox, MenuItem, ContextMenu need real templates/ControlThemes BasedOn Fluent. New controls: segmented control, stepper, dropdown trigger, search field, middle-truncation text, theme card.
9. **Runtime themes**: JSON -> Color/SolidColorBrush in a runtime ResourceDictionary (or in-place key swap); `Color.Parse` handles #AARRGGBB; variant still drives RequestedThemeVariant.
10. **Row layout**: DESIGN fixed 52px rows + fixed column widths + virtualization; current rows are content-height with a nested ItemsControl of cells; header widths user-resizable (grips :187-191), not in DESIGN.
11. **Settings**: "apply immediately" conflicts with SaveCommand / staged edits; Primary/Secondary button pairs -> switches/segmented.
12. **Toast**: no blur/shadow/Menu color; 320 vs 344 wide; update action `ActionLabel` exists.
13. **Status bar data**: no aggregate speed source or filter/sort state beyond text search and column sort.
