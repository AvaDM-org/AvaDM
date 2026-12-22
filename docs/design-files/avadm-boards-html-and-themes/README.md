# AvaDM design export

- `png/dark/` and `png/frost/`: every screen, same order and names in both themes, 1240x820 at 2x (2480x1640).
  File name = order + screen name. Frost "Main" is `01-Main.png` in `png/frost/`.
- `html/`: the original boards. Each `*.dc.html` is plain HTML and CSS with every pixel value inline,
  so open one in a browser and read the exact sizes, colors and spacing from it. `Frost.dc.html` is the
  light Main board; other light boards end in `Light`.
- `dark-glass.theme.json`, `frost.theme.json`, `cherry-dark.theme.json`, `grape-dark.theme.json`: the token files (colors are #AARRGGBB).

Rules: DESIGN.md is the spec. If a picture and DESIGN.md disagree on a number, DESIGN.md wins.
The blur in these pictures is a browser approximation; Avalonia has no backdrop blur (DESIGN.md section 3).
The wallpaper behind the windows is not part of the app.

- `DESIGN.md`: the merged spec (a copy of `docs/DESIGN.md`). `icons/`: GitHub, heart, globe and external-link icons as SVG and Avalonia `StreamGeometry`.
- `ThemeDesigner` and the current `SettingsAppearance` were drawn in this repo to match the app, not exported from the canvas.
- New screens in this export: `PickDateTime` (date picker), `Countdown` and `CountdownTray` (queue-finished countdown).
