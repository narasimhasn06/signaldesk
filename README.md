# SignalDesk

**An AI content employee.** Every morning Echo, SignalDesk's AI employee, reads the latest AI news and opens the original sources. It sends you only the stories that are well backed up. Pick one, and Echo writes a LinkedIn post and makes a short video for YouTube and Instagram. It checks every claim against the sources and publishes after you approve.

[**Live app**](https://signaldesk.narasimhasn.com) (press **Try the demo** for a read-only look) · [**2-minute walkthrough**](https://youtu.be/SQ6li9jQ6_A) · [**Case study**](docs/case-studies/07-signaldesk.md) · [**Build log**](docs/status.md)

![A topic card with its interest score, trust score and the facts found in the sources](docs/images/topics.png)

## What Echo does in a day

| Time (IST) | Work |
| --- | --- |
| 06:30 | Reads the news sources, groups stories, opens the original pages, scores each topic and sends the good ones to Telegram and by email |
| When you pick a topic | Writes the LinkedIn post, video script, YouTube text and Instagram caption, then checks each claim |
| When you approve the text | Gives the LinkedIn post the next free day at 12:00 and, when the topic suits a Short, starts the video |
| While it makes the video | Records the voice and lip-synced face, adds captions and cards, and finishes the Short |
| When you approve the video | Gives YouTube and Instagram the next free evening at 18:00. Every approval is one tap in Telegram, with an undo; other times are chosen in the Studio |
| 08:00 | Reads views, likes and comments from YouTube and Instagram |
| 18:00 | Sends a stand-up: yesterday, today, next, waiting on you |
| Monday | Reviews its own topic scoring and emails a weekly report |

## Why the content can be trusted

- **Trust score, worked out by code.** Original source read (35), confirmed by another site that adds something of its own (25; a press release reprinted or told again in new words counts for nothing), facts found word for word (25), the outlet's record (10), no contradictions (5). Below your limit, a story does not become a card. A GitHub project earns the first 35 points only by who owns it and how many people use it: nearly empty projects and copies with a borrowed name get none. The score says how well a story is backed up, not that it is certainly true.
- **A final editor reads every pack.** A stronger model reads the drafts as a whole against the full sources: a plan told as done, a figure without its limits or a post of no use is stopped. `scripts/quality-check.ps1` tries it on mistakes that really happened.
- **Claims are checked one by one.** Each sentence in a draft is compared with the source pages. An unsupported claim blocks approval.
- **Nothing is posted without approval** at the default permission level. The owner can pause Echo at any time.
- **AI-made video is labelled** on YouTube and Instagram.

| Studio: drafts with a fact-check beside them | Echo: profile, stand-up and timesheet |
| --- | --- |
| ![Studio page](docs/images/studio.png) | ![Echo page](docs/images/echo.png) |

## Architecture

```mermaid
flowchart LR
  n8n[n8n schedule] -->|06:30| API
  subgraph Render
    API[ASP.NET Core API<br/>radar, scoring, writer, fact-check,<br/>video composer, scheduler]
  end
  Web[React app on Vercel] --> API
  API <--> DB[(Neon Postgres)]
  API <--> R2[(Cloudflare R2<br/>video files)]
  News[News feeds and source pages] --> API
  API <--> Gemini[Gemini<br/>research, writing, checking]
  API --> Eleven[ElevenLabs<br/>voice, lip sync]
  API <--> TG[Telegram<br/>cards, approvals, alerts]
  API --> Out[LinkedIn, YouTube, Instagram]
  API --> Mail[Brevo<br/>weekly report]
```

**Stack:** ASP.NET Core (.NET 10), EF Core, Postgres, React, Vite, Tailwind, FFmpeg, n8n, Docker, GitHub Actions.

## Built to be left running

- Safe calls are retried. A post that was cut off midway is never sent again blindly.
- A service that keeps failing is rested for a while, and the owner gets a Telegram alert.
- Channel tokens are encrypted in the database. Roles: Owner, Editor, Viewer.
- Every action and every outside call is on the Activity page.
- A backup script saves the database, then restores the copy to prove it works.
- CI runs the build, 408 automated tests against a real Postgres with the outside services simulated, a stack check and a secrets scan before each deployment.

![Metrics page with views per channel, AI cost and stories](docs/images/metrics.png)

## Known limits

- LinkedIn does not give small apps the numbers of personal posts, so the owner pastes them in.
- While the Google app is in testing mode, each YouTube channel has to be reconnected once a week.
- Dhruvika AI Advisory and Kodu Labs are fictional demo workspaces. The Narasimha SN workspace, shown above, is real.

## Run it locally

Needs .NET SDK 10, Node 20+ and Docker Desktop.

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

Local sign-ins use the passwords from your own `.env`: `owner@signaldesk.test`, `editor@signaldesk.test`, `viewer@kodulabs.test` and `demo@signaldesk.test` (read-only, fictional workspaces only).

## Project layout

```
src/SignalDesk.Core            domain types and pure rules (scoring, trust, metrics)
src/SignalDesk.Infrastructure  database, news, AI, video, channels, reports
src/SignalDesk.Api             HTTP API and scheduled jobs
tests/SignalDesk.Tests         unit and API tests (real Postgres)
web/                           React app
docs/                          case study, brief, 12-day plan, day guides, status
```

---

Built by [Narasimha Murthy SN](https://narasimhasn.com) · YouTube [@narasimha-automation](https://www.youtube.com/@narasimha-automation) · hello@narasimhasn.com · MIT licence
