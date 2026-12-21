# SignalDesk — Project brief

_Last updated: 17 Dec 2026 · Owner: Narasimha Murthy SN_

## What SignalDesk is

SignalDesk is a standalone portfolio product: an **AI content employee** that

1. researches the latest AI news every morning,
2. shortlists 5–6 ranked topics and sends them as cards (Telegram + web),
3. turns the topic the owner picks into a **content pack**:
   - a plain-text, link-driven **LinkedIn post**,
   - a 45–60 s **technical avatar Short** for **YouTube** and **Instagram**,
   - YouTube title/description/tags and an Instagram caption,
4. fact-checks every claim against a source,
5. publishes **only after approval**, then tracks results and reports weekly.

Live address (from Day 10): **signaldesk.narasimhasn.com**
GitHub: **narasimhasn06/signaldesk** (public)
Local folder: `D:\ws\Projects\Portfolio-Build\signaldesk` — this folder is the reference for everything SignalDesk.

SignalDesk is a separate project from GrowthDesk (it is **not** a GrowthDesk module) so all its features can be shown on their own. It is built in parallel with GrowthDesk and reuses GrowthDesk's stack and building blocks.

## Scenario

| Item | Value |
| --- | --- |
| Client (fictional) | **Dhruvika AI Advisory** — small AI consultancy in Bengaluru. Uniqueness checks passed 17 Dec 2026 (Google, Gemini, domain, MCA). |
| Founder | **Narasimha Murthy SN** |
| AI employee | **Echo** — "AI Content Employee" |
| Echo's job | Track AI news every morning, shortlist stories, draft in the founder's voice, produce avatar Shorts, publish after approval, report weekly |
| Shift | Starts 07:00 IST (collection 06:30); topic cards on Telegram by 07:30 IST; stand-up 18:00 IST; weekly report Monday 09:00 IST |

### Permission levels

| Level | Echo may | Default for |
| --- | --- | --- |
| L1 | Draft only — never publishes | Fictional workspaces with no real channels |
| L2 | Schedule/publish **after owner approval** | Demo default |
| L3 | Auto-post low-risk content (LinkedIn only, all claims verified, topic on allowlist) — anything else falls back to L2 | Optional, Owner switch |

### Workspaces

| Workspace | Type | Channels | Avatar | Shows off |
| --- | --- | --- | --- | --- |
| Dhruvika AI Advisory | Fictional, main story | LinkedIn, YouTube, Instagram (demo/sandbox output) | AI-generated presenter base clip + ElevenLabs voice + lip sync | Full pipeline end to end |
| Narasimha SN | Real, dogfooding | His LinkedIn, YouTube @narasimha-automation, new Instagram professional account | His recorded base clips + his ElevenLabs voice clone + lip sync | Live posts and real metrics |
| Kodu Labs | Fictional dev-tools startup | YouTube, Instagram | Second stock avatar | Second brand voice, Kannada/Hindi Shorts, code-heavy visuals |

### Roles

Owner (approves, publishes, changes permission level) · Editor (edits drafts, requests approval) · Viewer (read-only; the public demo login is a Viewer).

## Stack (summary)

ASP.NET Core (.NET 10) API + Worker · React + Vite + Tailwind web · Postgres (Docker locally, Neon in production) · n8n · Gemini (text, Google Search grounding, embeddings) · ElevenLabs (voice clone, text to speech, Eleven Lipsync on recorded base clips) · FFmpeg (composition) · Cloudflare R2 (media) · Telegram bot (approvals) · Brevo from hello@narasimhasn.com (weekly report) · LinkedIn Posts API, YouTube Data API v3, Instagram Graph API · Render + Vercel + Neon + cron-job.org (hosting).

Full detail: [`plan/12-day-build-plan.md`](plan/12-day-build-plan.md).

### Local ports (beside GrowthDesk and ClaimsDesk)

| Service | Port |
| --- | --- |
| Postgres | 5436 |
| API | 8092 |
| Web (Vite dev) | 5176 |
| n8n | 5682 |
| Mailpit web UI | 8028 |
| Mailpit SMTP | 1028 |

## Working pattern

Same as GrowthDesk:

- One guide per day in `docs/day-guides/day-NN.md`.
- Claude makes the code and settings changes directly in this folder.
- Narasimha runs the PowerShell, `dotnet`, Docker and `npm` commands and does every git commit and push.
- Each day closes with **"validate Day N"** against that day's checklist; the result goes into [`status.md`](status.md).

## Decisions log

| Date | Decision |
| --- | --- |
| 17 Dec 2026 | Separate project, not part of GrowthDesk |
| 17 Dec 2026 | Name **SignalDesk**; employee persona **Echo** |
| 17 Dec 2026 | Fictional client **Dhruvika AI Advisory** (Brightwave dropped — it is a real AI company) |
| 17 Dec 2026 | Founder in the scenario is Narasimha Murthy SN himself |
| 17 Dec 2026 | Two avatar modes: HeyGen stock avatar for Dhruvika, his own digital twin for his personal workspace |
| 19 Dec 2026 | Avatar route changed from HeyGen to **ElevenLabs** (his existing Starter plan): instant voice clone + Eleven Lipsync re-mouths 3–4 base clips he records once. No HeyGen plan bought. Fictional presenters use AI-generated base clips |
| 17 Dec 2026 | Built in parallel with GrowthDesk |
| 17 Dec 2026 | New Instagram professional account for technical/freelance content (separate from YesterOops), matching @narasimha-automation on YouTube |
| 17 Dec 2026 | This folder (`D:\ws\Projects\Portfolio-Build\signaldesk`) is the reference for SignalDesk documents |

### Open decisions

- [x] Avatar route: ElevenLabs instead of HeyGen (decided 19 Dec 2026)
- [ ] ElevenLabs plan size: Starter vs the next tier — decide after the Day 2 lip-sync test shows credits per Short
- [ ] Production orchestration: n8n on Render vs the Worker's own scheduler — decide on Day 10
- [ ] Instagram handle for the new professional account (e.g. @narasimha.automation) — create before Day 2 Step 7

## Links

- Claude Doc (original plan): https://claude.ai/artifact/AsJq2eZMqCvgM9MmTk38H2
- Related projects: GrowthDesk (`D:\ws\Projects\portfolio-build\growthdesk`), ClaimsDesk, ServiceDesk
- YouTube: @narasimha-automation
