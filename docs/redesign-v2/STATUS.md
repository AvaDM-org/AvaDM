# Redesign v2 - status (update at the end of every work session)

- Current stage: **0 (audit)** - branch `docs/38-redesign-v2-stage-0-audit`
- Done: issue #38 opened; design files, themes, DESIGN.md and CLAUDE.md UI rules committed.
- Done: 3 audit reports in `audit/`; DESIGN.md section 13 added (answers Q1-Q4, feature placement, conflicts).
- Next: owner answers section 13.6 questions -> record in DESIGN.md; open Stage 0 PR; STOP until go-ahead for Stage 1 (ask about Rider before it).

## Decisions (from the owner)
- Git flow: one tracking issue (#38), one branch + PR per stage.
- Screenshots: Avalonia MCP is not connected in VS Code; the owner may switch to Rider. **Tell the owner before starting Stage 1**
  so they can move; do not guess a capture method.
- Figtree: OK to download from github.com/google/fonts (OFL) into `src/AvaDM.UI/Assets` with its license.

## Open questions for the owner
- Schedule/queues/Scheduler: owner wants a discussion first, possibly core work before UI.
- Speed-limit status-bar chip behavior (no global limiter).

## Owner decisions recorded (DESIGN.md section 13.6)
Remove/Delete files split; settings apply immediately with per-field validation; repository path read-only; persist finish time + connection count in core (separate issue, before Stage 2 detail panel); upload speed dropped.

## Core planning (written, not started)
`core-global-speed-limit.md` and `core-queues-scheduler.md` hold the audit, open owner decisions and task lists. Next: owner answers the
decisions listed in each, then file issues per track. Sequencing proposal is at the end of PLAN.md.

## Core track B (queues/scheduler) progress
Decisions all answered; B1-B3a implemented in stacked, unmerged PRs #47, #49, #51 (docs PR #45). See "Work log" in `core-queues-scheduler.md` for the stack, as-built notes and what is next (B3b blocked on a question, then B4, B6, B7).

## Pause (owner closed the session)
Redesign is **paused after Stage 0** (PR #39 open). Owner will implement core tracks A (global speed limit), C (finish time + connections) and B
(queues/scheduler) with the current UI first; each track's questions are in its `core-*.md`. Resume: read PLAN.md, pick the next unfinished track or
Stage 1. Pending Stage 1 prerequisites: Rider/screenshot question, Figtree download (approved).
