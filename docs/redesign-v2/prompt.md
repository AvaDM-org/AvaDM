We're starting the UI redesign. Stage 0 (audit) is done and DESIGN.md has been reconciled with the code.

Read first, in this order: CLAUDE.md, DESIGN.md (all of it), then the attached screenshots.
The screenshots are Dark glass and Frost boards of the new design. They are a visual check only.
If a screenshot and DESIGN.md disagree on a number, DESIGN.md wins. The mockups are browser
approximations: Avalonia has no backdrop blur, so menus/toasts use the translucent Menu color
(DESIGN.md section 3 and 13).

Scope: Stage 1 only (DESIGN.md section 9a, steps 1 and 2). Do not touch AvaDM.Core and do not
redesign any screen yet.

1. Tokens and themes
   - Replace Dark.axaml, Light.axaml and Metrics.axaml with one resource dictionary per built-in
     theme (Dark glass, Frost) holding every token from section 3, using the values in
     dark-glass.theme.json and frost.theme.json. Keys are the token names, used via DynamicResource.
   - Add the spacing scale, radii, control heights and typography from section 3 as shared
     resources (not theme-specific).
   - Theme loading: parse a theme JSON into the same dynamic resources so switching is instant;
     built-ins ship embedded. User theme import and the Glass switch are Stage 7. Do not build them,
     but do not design yourself into a corner (solidFallback.Glass, variant -> RequestedThemeVariant).
   - Keep the stored ThemeVariant preference working ("Dark"/"Light"). Dark stays the default.
2. Fonts and icons
   - Embed Figtree, fall back to system sans-serif. Check that FontFeatures="+tnum" works.
   - One 1.8-stroke outline icon set on a 24 grid. Start with the icons the redesign needs
     (DESIGN.md section 13 lists the missing ones: search, chevron, check, alert, link, copy, clock,
     gauge, retry, plus the existing ones). Replace the old filled geometries as controls adopt them.
3. Base control styles in Styles/ (one ControlTheme per row of the component table in section 8):
   buttons (primary, secondary, danger, text), icon button, text field with trailing icon button,
   dropdown trigger, menu, stepper, segmented control, switch, checkbox, progress bar, file tile,
   popover, day chip. Every icon-only button gets AutomationProperties.Name.
4. Proof, not screens: add a debug-only "Style gallery" window (hidden behind a DEBUG flag or a
   --gallery argument) that shows every control in every state. Use it for the screenshots below.
   Do not wire the new styles into the real views yet, except what is needed so nothing breaks.

Rules: no raw colors, sizes or radii in views; everything from Themes/ and Styles/. Follow
DESIGN.md's component specs exactly (heights, radii, fonts). If a spec is missing or wrong,
fix DESIGN.md in the same commit and say so.

Process:
- Work on a branch. First reply with a short plan (files you'll add/remove, anything in DESIGN.md
  that looks wrong or impossible in Avalonia). Then implement without waiting.
- Verify with the Avalonia MCP screenshot tool: the gallery in Dark glass and Frost, glass on and
  glass off, and compare against the attached boards (the AddDownload and SettingsDownloads controls).
  Check Fg2/Fg3 contrast on both Glass and the solid fallback.
- Build and run the existing tests. The app must still start and behave as before.
- Stop at the end of Stage 1. Report: what's done, what differs from the mockups and why, and any
  DESIGN.md changes. Do not start Stage 2.