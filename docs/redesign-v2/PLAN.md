# AvaDM UI redesign v2 - plan

Tracking issue: AvaDM-org/AvaDM#38. Source of truth: `docs/DESIGN.md` (wins over mockups in `docs/design-files/`
on any number). Original brief: `prompt.md`. Session pickup: read `STATUS.md` first, then the current stage here.

## Ground rules
- Reskin + a few new UI pieces. **Behavior must not change** (DESIGN.md section 9, "Existing behavior to preserve").
- Workflow (CLAUDE.md): one tracking issue (#38); **one branch + PR per stage**, named `<type>/38-redesign-v2-stage-N-<slug>`,
  branched off up-to-date `master`. Conventional Commits, one small commit per logical step, build + tests before each commit,
  CHANGELOG entry under the current Unreleased section. Never commit to `master`. Do not merge; wait for the owner.
- **Stop after every stage** and wait for the owner's go-ahead.
- No raw colors/sizes/radii in AXAML: resource keys only. Check both themes, glass on and off.
- Unsure about design/scope/naming: research, then ask the owner. Do not guess.
- Out of scope: Scheduler window and "Add to queue" (DESIGN.md section 9).
- Section 12 open questions are settled from code by Claude (not asked), then DESIGN.md is updated.
- Fan out sub-agents for wide code reading; have them write findings to `audit/` (or the stage's notes) so the main context stays small.

## Stages
- [ ] **Stage 0 - audit (no code changes)**: `audit/` notes; map views/styles/themes to DESIGN.md section 2; list features not in
  DESIGN.md and propose placement (add to DESIGN.md); answer section 12 Q1-Q4; report DESIGN.md conflicts with code/Avalonia.
- [ ] **Stage 1 - foundation**: token resources in `Themes/` loaded from the two JSONs (#AARRGGBB, incl. Bar + per-theme Scrim);
  runtime theme switch with Dark-glass per-token fallback; embed Figtree + verify tabular numbers; base control styles in `Styles/`
  (section 8); glass (`TransparencyLevelHint` + fallback list, solid look when `ActualTransparencyLevel` is None, Glass effect
  setting); screenshots of both themes x glass on/off.
- [ ] **Stage 2 - main window**: top bar, column header/rows, selection mode, detail panel, status bar.
- [ ] **Stage 3 - Add download + Import downloads** (no "Add to queue").
- [ ] **Stage 4 - Settings pages** incl. update card + update toast.
- [ ] **Stage 5 - drag-and-drop overlay**.
- [ ] **Stage 6 - theme import, final glass polish**.

Stages 2-6 get a detailed task list here once the previous stage is reviewed.

## Core tracks (plans in this folder, not started)
- Track A: `core-global-speed-limit.md` - global limit beside per-download; owner decisions pending.
- Track B: `core-queues-scheduler.md` - named queues, recurrence, stop time, when-finished action; owner decisions pending.
- Track C (from Stage 0 decisions): persist finish time + connection count for finished downloads (detail panel), needs its own issue.

### Sequencing (proposal, owner to confirm)
Stage 1 (tokens, themes, font, base styles, glass) touches no core code and can proceed first. Tracks A and C are small and should land
before Stage 2 (status-bar limit chip, detail panel stats). Track B is large: Stage 2 can ship without the Scheduler window or queue UI,
and B1-B6 can run in parallel with Stages 3-5; B7 (UI) comes after. Until B lands, Add download keeps today's "Schedule for later".
