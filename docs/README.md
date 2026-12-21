# SignalDesk — documents

This folder (`D:\ws\Projects\Portfolio-Build\signaldesk\docs`) holds every SignalDesk planning and progress document.

| Document | What's in it |
| --- | --- |
| [project-brief.md](project-brief.md) | What SignalDesk is, scenario (Dhruvika AI Advisory, Echo), workspaces, roles, ports, working pattern, decisions log |
| [plan/12-day-build-plan.md](plan/12-day-build-plan.md) | Full 12-day plan: architecture, data model, accounts, every day's steps and checklists, risks |
| [day-guides/](day-guides/) | Detailed step-by-step guide per day — `day-01.md`, `day-02.md`, … |
| [status.md](status.md) | Where things stand: day-by-day status, open items, validated notes |
| [setup-accounts.md](setup-accounts.md) | Every outside account: `.env` names, where keys are made and rotated, ids to note, known limits |

Coming later in the build: `adr/` (architecture decisions), `case-studies/07-signaldesk.md` (Day 12).

## How a day runs

1. Open `day-guides/day-NN.md`.
2. Do the **You** steps; say the hand-off phrase in chat so Claude does the **Claude** steps.
3. Run the day's script, do the screen checks, commit and push.
4. Say **"validate Day N"** → checklist ticked, note added to `status.md`.

**Today:** Day 2 — start with Step 1 (record base clips + ElevenLabs voice clone) in [day-guides/day-02.md](day-guides/day-02.md).
