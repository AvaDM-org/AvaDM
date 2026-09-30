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

### Sequencing (owner decision)
The owner implements the core tracks **before** continuing the redesign, using the current UI, one track at a time (A, C, then B, unless the owner
says otherwise). After each track completes, the redesign continues from where it stopped. Each track's open questions live in its own file
(`core-*.md`); answer them there. Stage 1 (foundation) needs no core code and is next when the redesign resumes; before starting it, ask the owner
whether they are on Rider for the Avalonia screenshot tool. Stage 2 consumes tracks A and C; the Scheduler window / "Add to queue" consume track B (B7).
