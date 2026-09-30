We're redesigning AvaDM's UI. Read DESIGN.md fully first, then dark-glass.theme.json and
frost.theme.json. DESIGN.md is the source of truth for tokens, layout metrics, copy and behavior.
The attached screenshots in design-files are only a visual reference; if they disagree with DESIGN.md on a number, DESIGN.md wins.

This is a reskin plus a few new UI pieces. The app's behavior must not change. Section 9 of
DESIGN.md lists behavior that has to survive, including the update flow.

Work in stages and stop after each one so I can review. Do NOT do everything in one pass.

for this redesign, first specify your tasks and plans in the redesign-v2 directory to allow for continous development in multiple sessions and easy pickup in every session to not distrupt the flow. 

Stage 0, audit (no code changes):
- Map the current views, styles, themes and resource dictionaries to the screens in DESIGN.md section 2.
- List every existing setting, control, menu and feature that DESIGN.md does not show, and say where
  you propose to put each one. Add them to DESIGN.md.
- Answer the open questions in section 12 that the code can answer (updater states, how the update
  notice is delivered, units, existing settings).
- Tell me anything in DESIGN.md that conflicts with the code or with Avalonia's limits.

Stage 1, foundation:
- Create the token resources in Themes/, with Dark glass and Frost loaded from the two JSON files
  (#AARRGGBB order). Include the new Bar token and the per-theme Scrim.
- Theme switching at runtime, with a fallback to Dark glass for any missing token.
- Embed Figtree and check that tabular numbers work.
- Base control styles in Styles/ from section 8.
- Glass with TransparencyLevelHint and a fallback list, switching to the solid look when
  ActualTransparencyLevel is None, plus the Glass effect setting.
- Screenshot both themes, glass on and off, and show me.

Then stop and wait for my go-ahead before Stage 2 (main window), and continue through the
order in DESIGN.md section 9.

Skip the Scheduler window and the "Add to queue" option, as section 9 says.
Follow the UI work rules at the top of DESIGN.md, and keep CLAUDE.md as I updated it.