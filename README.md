# SignalDesk

**An AI content employee.** Every morning Echo, SignalDesk's AI employee, reads the latest AI news, shortlists the 5–6 stories that matter, and turns the one you pick into a link-driven LinkedIn post and a technical avatar Short for YouTube and Instagram. It fact-checks every claim against its sources and publishes only after your approval.

> 🚧 Built in public — a 12-day build that started on 17 Dec 2026. Live demo coming at https://signaldesk.narasimhasn.com.

| | |
| --- | --- |
| **Day 1 (now)** | Repo, three workspaces, sign-in with per-workspace roles, brand profiles, CI |
| Next | News radar → topic cards → writer + fact-check → avatar Shorts → publishing → Echo's stand-ups and metrics |

## Stack

ASP.NET Core (.NET 10) API + Worker · Postgres + EF Core · React + Vite + Tailwind · n8n · Docker Compose · GitHub Actions (build, tests, stack smoke test, gitleaks).
Coming: Gemini (research and writing), ElevenLabs (cloned voice + lip sync on recorded base clips), FFmpeg, Cloudflare R2, Telegram approvals, LinkedIn / YouTube / Instagram APIs.

## Run it locally

Needs .NET SDK 10, Node 20+, Docker Desktop.

```powershell
Copy-Item .env.example .env      # then fill in the values (see the comments in the file)
powershell -ExecutionPolicy Bypass -File .\scripts\day1-run.ps1
cd web; npm run dev              # http://localhost:5176
```

| Service | Address |
| --- | --- |
| Web | http://localhost:5176 |
| API | http://localhost:8092 (`/health`, `/health/ready`) |
| Mailpit | http://localhost:8028 |
| n8n | http://localhost:5682 |
| Postgres | localhost:5436 |

Seed sign-ins (passwords from your `.env`): `owner@signaldesk.test` (Owner in all three workspaces), `editor@signaldesk.test`, `viewer@kodulabs.test`, `demo@signaldesk.test` (read-only, fictional workspaces only).

## Project layout

```
src/SignalDesk.Core            domain types and pure rules
src/SignalDesk.Infrastructure  EF Core, migrations, seed data, email, activity log
src/SignalDesk.Api             HTTP API: sign-in, workspaces, brand profiles
src/SignalDesk.Worker          background jobs (Echo's shift, renders, publishing)
tests/SignalDesk.Tests         unit + API integration tests (real Postgres)
web/                           React app
docs/                          brief, 12-day plan, day guides, status
```

## Docs

[Project brief](docs/project-brief.md) · [12-day plan](docs/plan/12-day-build-plan.md) · [Day guides](docs/day-guides/) · [Status](docs/status.md)

---

Built by Narasimha Murthy SN · YouTube [@narasimha-automation](https://www.youtube.com/@narasimha-automation) · MIT licence
