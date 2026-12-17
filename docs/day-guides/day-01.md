# SignalDesk — Day 1 guide: repo, skeleton and CI

_Written 17 Dec 2026 · Phase 0 (Foundation) · Plan reference: [Day 1 in the build plan](../plan/12-day-build-plan.md#day-1--repo-skeleton-and-ci)_

**Goal:** a running local stack with three seeded workspaces, sign-in with roles, a working brand-profile screen, and a green CI run on GitHub.

**Time:** about 4–5 hours, best done in two sittings — Sitting 1 = Steps 0–3 (≈20 min, you), then Claude writes the code; Sitting 2 = Steps 12–17 (run, check, push).

**Who does what**

- **You** — run commands in PowerShell, click in GitHub/Docker, do all git commits and pushes.
- **Claude** — writes and edits every file in `D:\ws\Projects\Portfolio-Build\signaldesk`.

**End state of Day 1**

```
signaldesk/
├─ README.md                 LICENSE  .gitignore  .gitattributes  .editorconfig
├─ global.json               Directory.Build.props   SignalDesk.slnx
├─ .env.example              (.env — yours, never committed)
├─ docker-compose.yml        .gitleaks.toml
├─ src/
│  ├─ SignalDesk.Core/            entities, enums, interfaces (no dependencies)
│  ├─ SignalDesk.Infrastructure/  EF Core + Npgsql, migrations, seed, email, hashing
│  ├─ SignalDesk.Api/             endpoints, JWT auth, health, rate limits, headers
│  └─ SignalDesk.Worker/          background host (heartbeat only on Day 1)
├─ tests/SignalDesk.Tests/        xUnit: unit + API integration tests
├─ web/                           React + Vite + TypeScript + Tailwind
├─ scripts/day1-run.ps1
├─ docs/                          brief, plan, day guides, status
└─ .github/ (workflows/ci.yml, dependabot.yml)
```

**Ports** (chosen so SignalDesk runs beside GrowthDesk and ClaimsDesk)

| Service | Port | Container name |
| --- | --- | --- |
| Postgres | 5436 | `signaldesk-db` |
| API | 8092 | `signaldesk-api` |
| Web (Vite dev server) | 5176 | — (runs with `npm run dev`) |
| n8n | 5682 | `signaldesk-n8n` |
| Mailpit UI / SMTP | 8028 / 1028 | `signaldesk-mailpit` |

---

## Sitting 1 — set-up (you)

### Step 0 — Tool check (You)

Open **PowerShell** (not as administrator) and run:

```powershell
dotnet --list-sdks        # must show a 10.x SDK
node -v                   # v20 or newer (v22 LTS is ideal)
npm -v
docker version            # both Client and Server sections must appear (Docker Desktop running)
git --version
dotnet tool list -g       # look for dotnet-ef 10.x
```

If `dotnet-ef` is missing or older than 10:

```powershell
dotnet tool install --global dotnet-ef      # or: dotnet tool update --global dotnet-ef
dotnet ef --version
```

Check that SignalDesk's ports are free (no output = all free):

```powershell
Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
  Where-Object LocalPort -in 5436,8092,5176,5682,8028,1028 |
  Select-Object LocalPort, OwningProcess
```

✅ Done when: SDK 10.x, Node 20+, Docker Server running, dotnet-ef 10.x, ports free. Tell Claude the versions (copy-paste the output is fine).

### Step 1 — Initialise git in this folder (You)

The folder already holds the `docs/` that Claude wrote today — keep them; they become part of the repo.

```powershell
cd D:\ws\Projects\Portfolio-Build\signaldesk
git init -b main
git config user.name     # should print your GitHub name
git config user.email    # should print the email linked to narasimhasn06
```

If either is empty, set it for this repo only:

```powershell
git config user.name  "Narasimha Murthy SN"
git config user.email "<the email on your GitHub account>"
```

Don't commit anything yet — `.gitignore` arrives in Step 4.

### Step 2 — Create the GitHub repo (You)

1. Go to **github.com/new**.
2. Owner **narasimhasn06**, name **signaldesk**, **Public**.
3. Description: `AI content employee: daily AI news → LinkedIn posts + avatar Shorts for YouTube & Instagram, with approval and fact-checking.`
4. **Leave all three boxes unticked** (no README, no .gitignore, no licence) — Claude creates those locally, so the first push won't conflict.
5. Create the repo, then connect it:

```powershell
git remote add origin https://github.com/narasimhasn06/signaldesk.git
git remote -v
```

Don't push yet.

### Step 3 — GrowthDesk building blocks (Claude, nothing for you)

GrowthDesk lives on the other laptop, so Claude takes the shared building blocks from the public repo `narasimhasn06/growthdesk` on GitHub instead of a local folder. No folder access needed; nothing in GrowthDesk changes.

➡️ **Hand-off:** once Steps 0–2 are done, say **"start Day 1 build"**. Claude then does Steps 4–13 in one go and tells you when Sitting 2 can start.

---

## Claude's build (Steps 4–13)

You don't run anything here; this is what Claude writes, so you know what to expect and can review it.

### Step 4 — Repo basics (Claude)

- `LICENSE` — MIT, © 2026 Narasimha Murthy SN.
- `.gitignore` — .NET (`bin/`, `obj/`, `*.user`), Node (`node_modules/`, `dist/`), `.env`, `*.local.txt`, `deploy/secrets*`, `.vs/`, `.vscode/` (except shared settings), `TestResults/`.
- `.gitattributes` — `* text=auto`, `*.sh text eol=lf` (scripts that run in Linux containers must keep LF), `*.ps1 text eol=crlf`.
- `.editorconfig` — 4 spaces for C#, 2 for TS/JSON/YAML.
- `global.json` — `10.0.100` with `rollForward: latestFeature`: any SDK 10.0.x, never 11 (you have SDK 11 installed too).
- `Directory.Build.props` — `net10.0`, nullable on, implicit usings, and GrowthDesk's NuGet audit rule (a package with a known moderate-or-worse vulnerability fails the restore).
- `.dockerignore` — keeps `bin/`, `obj/`, `node_modules/`, `.env`, `web/` and `docs/` out of the API image.
- `README.md` — placeholder: one-paragraph pitch, "built in public, Day 1 of 12", local-run section filled on Day 1.

### Step 5 — Solution scaffold (Claude)

| Project | Type | References | Day 1 contents |
| --- | --- | --- | --- |
| `SignalDesk.Core` | class library | — | `Workspace`, `BrandProfile`, `User`, `WorkspaceMember`, `ActivityLogEntry`; enums `Role` (Owner, Editor, Viewer), `PermissionLevel` (L1, L2, L3) |
| `SignalDesk.Infrastructure` | class library | Core | `SignalDeskDbContext`, entity configs (snake_case tables), seed, password hasher, SMTP email sender |
| `SignalDesk.Api` | ASP.NET Core Web API | Core, Infrastructure | endpoints below, Dockerfile |
| `SignalDesk.Worker` | Worker Service | Core, Infrastructure | `HeartbeatService` that writes one log line a minute (real jobs start Day 3) |
| `SignalDesk.Tests` | xUnit | Api, Core, Infrastructure | unit + `WebApplicationFactory` integration tests against the Docker Postgres |

Solution file: `SignalDesk.slnx` (the .NET 10 default format).

### Step 6 — Shared building blocks from GrowthDesk (Claude)

Copied, renamed to the `SignalDesk.*` namespaces, and trimmed to what Day 1 needs:

- **JWT sign-in** with roles per workspace (Owner, Editor, Viewer); tokens last 8 hours; passwords hashed with ASP.NET Identity's `PasswordHasher`.
- **Serilog** — console logs with the request's correlation id (`X-Correlation-Id`, echoed back on every answer); one line per request.
- **Health** — `GET /health` (liveness, always `{"status":"ok"}`) and `GET /health/ready` (checks Postgres).
- **Problem details** for every error (RFC 9457 shape), no stack traces outside Development.
- **Rate limiting** — sign-in 5 tries/min per address → 429 with `Retry-After: 60`; everything else 120/min per address. Both come from settings, so tests and CI can raise them.
- **Security headers** — CSP, `X-Content-Type-Options`, `Referrer-Policy`, `Permissions-Policy`, HSTS outside Development, COOP/CORP (the GrowthDesk Day 15 ZAP fixes, included from the start).
- **Email sender** — SMTP to Mailpit locally (Brevo comes on Day 11).

Day 1 API endpoints:

| Method + path | Who | Purpose |
| --- | --- | --- |
| `POST /api/auth/login` | anyone | email + password → JWT |
| `GET /api/me` | signed in | user + workspace memberships and roles |
| `GET /api/workspaces` | signed in | workspaces the user belongs to |
| `GET /api/workspaces/{slug}/brand-profile` | member | read brand profile (+ `canEdit`) |
| `PUT /api/workspaces/{slug}/brand-profile` | Owner, Editor | save brand profile (validated, 400 with field errors) |
| `GET /api/workspaces/{slug}/activity` | Owner | last 100 activity-log entries (the workspace's + its members' sign-ins) |
| `POST /api/workspaces/{slug}/test-email` | Owner | sends you a test email (Mailpit locally) |

A workspace you don't belong to answers **404**, not 403, so its existence isn't revealed. Every sign-in (good or bad), brand-profile save and test email writes an `activity_log` row.

### Step 7 — `docker-compose.yml` (Claude)

| Service | Image | Notes |
| --- | --- | --- |
| `db` | `postgres:17` | 5436→5432, volume `signaldesk-pgdata`, healthcheck `pg_isready` |
| `mailpit` | `axllent/mailpit` | 8028 UI, 1028 SMTP |
| `n8n` | `n8nio/n8n` | 5682→5678, `GENERIC_TIMEZONE=Asia/Kolkata`, `N8N_ENCRYPTION_KEY` from `.env`, volume `signaldesk-n8n` — added now, used from Day 3 |
| `api` | built from `src/SignalDesk.Api/Dockerfile` | 8092→8080, waits for `db` healthy, migrates + seeds on start (container name `signaldesk-api-1`) |

All ports are bound to `127.0.0.1`, so nothing is reachable from other devices on your Wi-Fi.

### Step 8 — Database: migration `Day1Workspaces` (Claude writes the model; you generate the migration in Step 12)

| Table | Main columns |
| --- | --- |
| `workspaces` | id, slug (unique), name, kind (`fictional`/`real`), timezone (`Asia/Kolkata`), permission_level (L1/L2/L3), created_at |
| `users` | id, email (unique, lower-case), display_name, password_hash, is_demo, created_at, last_login_at |
| `workspace_members` | workspace_id, user_id, role — one row per user per workspace (lets one person switch workspaces) |
| `brand_profiles` | workspace_id (1:1), voice, audience, tone_formal (0–100), tone_technical (0–100), tone_opinion (0–100), banned_words (text[]), default_hashtags (text[]), languages (text[]), updated_at, updated_by |
| `activity_log` | id, workspace_id, actor (user id or `echo`), action, details (jsonb), request_id, created_at |

> `workspace_members` is one small addition to the plan's table list — it's what makes "switch between three workspaces with one sign-in" work.

### Step 9 — Seed data (Claude)

Passwords come from your `.env` (Step 12), never from code.

| Workspace | Kind | Permission | Brand profile seed |
| --- | --- | --- | --- |
| Dhruvika AI Advisory (`dhruvika`) | fictional | L2 | Voice "clear, practical, slightly opinionated"; audience "SMB founders in India adopting AI"; formal 40 / technical 50 / opinion 65; banned words "revolutionary, game-changer, unleash"; hashtags #AI #AIforBusiness #SMB; languages en |
| Narasimha SN (`narasimha-sn`) | real | L2 | Voice "hands-on builder explaining what changed and how to use it"; audience "founders and developers automating with AI"; formal 35 / technical 75 / opinion 55; hashtags #AIAutomation #n8n #dotnet; languages en |
| Kodu Labs (`kodu-labs`) | fictional | L1 | Voice "developer-to-developer, code first"; audience "Indian developers building with AI tools"; formal 20 / technical 90 / opinion 50; hashtags #DevTools #AIcoding; languages en, kn, hi |

| User | Email | Memberships |
| --- | --- | --- |
| Narasimha Murthy SN | `owner@signaldesk.test` | Owner in all three |
| Riya (Editor, fictional) | `editor@signaldesk.test` | Editor in Dhruvika |
| Kiran (Viewer, fictional) | `viewer@kodulabs.test` | Viewer in Kodu Labs |
| Demo Viewer | `demo@signaldesk.test` | Viewer in Dhruvika and Kodu Labs (never in your real workspace) |

Seeding is idempotent — running it twice changes nothing.

### Step 10 — Web shell (Claude)

React + Vite + TypeScript + Tailwind, React Router, dev server on 5176 proxying `/api` to `localhost:8092`.

- **Sign-in page** with a "Try the demo" button (uses `VITE_DEMO_EMAIL` / `VITE_DEMO_PASSWORD`, demo Viewer only).
- **Top bar:** SignalDesk logo, **workspace switcher** (remembers the last workspace), role badge, sign out.
- **Left nav** with empty "coming on Day N" pages: Today (3), Topics (4), Studio (5–8), Calendar (10), Echo (11), Metrics (12), Settings (today).
- Light/dark theme following the system setting.

### Step 11 — Brand profile screen (Claude)

**Settings → Brand profile** for the current workspace:

- Voice (text, max 300), Audience (text, max 300)
- Three tone sliders: Formal ↔ Casual, Plain ↔ Technical, Neutral ↔ Opinionated
- Banned words and default hashtags as chip inputs (max 30 / 10; hashtags must start with `#`)
- Languages: English, Kannada, Hindi (tick boxes; at least one)
- Save → toast "Brand profile saved"; Viewers see everything read-only with no Save button
- Validation runs on both the web form and the API (the API is the one that counts)

### Step 12 — `.env.example` (Claude) and your `.env` (You, in Sitting 2)

`.env.example` (committed) lists names only:

```
POSTGRES_PASSWORD=
JWT_SIGNING_KEY=
SEED_OWNER_PASSWORD=
SEED_EDITOR_PASSWORD=
SEED_VIEWER_PASSWORD=
SEED_DEMO_PASSWORD=
N8N_ENCRYPTION_KEY=
EMAIL_FROM=Echo <echo@signaldesk.test>
VITE_DEMO_EMAIL=demo@signaldesk.test
VITE_DEMO_PASSWORD=
# optional: LOGIN_LIMIT_PER_MINUTE, REQUEST_LIMIT_PER_MINUTE
# coming on Day 2: AI_PROVIDER, GEMINI_API_KEY, HEYGEN_API_KEY, TELEGRAM_*, LINKEDIN_*, GOOGLE_*, META_*, R2_*
```

The API's connection string is built by Docker Compose from `POSTGRES_PASSWORD`, and the test database string by the run script, so neither goes in `.env`. The web app reads the `VITE_*` lines from this same root `.env`.

### Step 13 — CI and repo config (Claude)

`.github/workflows/ci.yml` — runs on every push and pull request to `main`:

| Job | What it does |
| --- | --- |
| `api` | Postgres service container → `dotnet restore`, `build -c Release`, `test` (results uploaded) |
| `web` | `npm ci`, `npm run lint`, `npm run build` |
| `stack` | `docker compose up -d --build db mailpit api` with throwaway secrets → waits for `/health/ready` → smoke test: demo login returns a token, `/api/me` without a token returns 401 |
| `secrets` | gitleaks scan of the full history |

Also: `.github/dependabot.yml` (NuGet, npm, GitHub Actions, Docker — weekly, grouped minor/patch) and `.gitleaks.toml` (default rules + an allowlist for the fake CI-only values).

`scripts/day1-run.ps1` — one script for Sitting 2 (see Step 14).

➡️ **Hand-off:** Claude says "Day 1 code ready" and lists anything that needs your attention.

---

## Sitting 2 — run, check, push (you)

### Step 14 — Create your `.env` (You)

```powershell
cd D:\ws\Projects\Portfolio-Build\signaldesk
Copy-Item .env.example .env
notepad .env
```

Generate random values in PowerShell (run once per secret, paste each result into `.env`):

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); ($b | ForEach-Object { $_.ToString('x2') }) -join ''
```

| Variable | What to put |
| --- | --- |
| `POSTGRES_PASSWORD` | random value |
| `JWT_SIGNING_KEY` | random value (64 hex characters) |
| `N8N_ENCRYPTION_KEY` | random value — **save it in your password manager now** (n8n credentials can't be decrypted without it; this bit us on GrowthDesk Day 5) |
| `SEED_*_PASSWORD` | four passwords you can type (12+ chars); `SEED_DEMO_PASSWORD` will become public, so use a throwaway one |
| `VITE_DEMO_PASSWORD` | same as `SEED_DEMO_PASSWORD` |

### Step 15 — Run the Day 1 script (You)

```powershell
cd D:\ws\Projects\Portfolio-Build\signaldesk
powershell -ExecutionPolicy Bypass -File .\scripts\day1-run.ps1
```

The script does, in order, and stops at the first failure:

0. Checks `.env` exists and the required values are filled
1. `dotnet restore` + `dotnet build` (0 errors)
2. `dotnet ef migrations add Day1Workspaces` (only if it doesn't exist yet), then builds again
3. `docker compose up -d --build` and waits up to 2 minutes for `http://localhost:8092/health/ready`
4. `dotnet test` against a separate `signaldesk_test` database in the same Postgres (dropped and rebuilt each run) — **expect 40 tests, all green**
5. `web`: `npm ci`, `npm run lint`, `npm run build`
6. Prints a summary with OK / FAIL per stage

> The C# code was written without a compiler on Claude's side (the .NET SDK can't be downloaded there), so the first build may show a few compile errors. Paste them and Claude fixes them straight away. The web app was built and linted before hand-over.

Paste the summary into chat. If anything is red, paste the error and Claude fixes it.

Then start the web dev server in a **second** PowerShell window and leave it running:

```powershell
cd D:\ws\Projects\Portfolio-Build\signaldesk\web
npm run dev
```

### Step 16 — Screen checks (You, Claude can help in the built-in browser)

Local `http://` pages can't use the secure sign-in card, so you sign in yourself in the built-in browser pane (or your normal browser); after that Claude can click through the checks with you.

| # | Check | Expected |
| --- | --- | --- |
| 1 | Open `http://localhost:8092/health` | `{"status":"ok"}` |
| 2 | Open `http://localhost:8028` | Mailpit inbox opens |
| 3 | Open `http://localhost:5682` | n8n set-up page — **create the owner account now** (your email, a strong password, save it in your password manager) |
| 4 | Open `http://localhost:5176`, sign in as `owner@signaldesk.test` | Lands on Today; role badge **Owner** |
| 5 | Workspace switcher | Shows Dhruvika AI Advisory, Narasimha SN, Kodu Labs; switching changes the brand profile shown |
| 6 | Settings → Brand profile (Dhruvika): change a slider and add a banned word, Save, reload | Change is still there after reload |
| 7 | Sign out, sign in with a wrong password 6 times | 6th try shows "Too many attempts" (429) |
| 8 | Sign out, click **Try the demo** | Viewer badge; only Dhruvika and Kodu Labs in the switcher; brand profile read-only, no Save |
| 9 | Sign in as `editor@signaldesk.test` | Only Dhruvika; can edit and save the brand profile |
| 10 | As owner, Settings → **Send test email** | "Sent to owner@signaldesk.test"; the email shows in Mailpit (localhost:8028) |
| 11 | Ask Claude to read the Dhruvika activity log with you (owner token) | Sign-ins, the brand-profile save and the test email are logged |

### Step 17 — First commit and push (You)

```powershell
cd D:\ws\Projects\Portfolio-Build\signaldesk
git status
```

**Stop and check:** `.env`, `logs/`, `bin/`, `obj/`, `node_modules/` must **not** appear. If `.env` shows up, tell Claude before going on.

```powershell
git add .
git commit -m "Day 1: repo skeleton, workspaces, sign-in, brand profiles, CI"
git push -u origin main
```

Open **github.com/narasimhasn06/signaldesk/actions** and wait for the run: all four jobs (`api`, `web`, `stack`, `secrets`) green. If one is red, paste the job log into chat.

### Step 18 — Repo settings (You)

1. **Settings → Advanced Security** (or "Code security"): turn on **Dependabot alerts**, **Dependabot security updates**, **Secret Protection**, **Push protection**.
2. **Repo home → About (⚙️):** description (same as Step 2), website `https://signaldesk.narasimhasn.com`, topics (8): `ai-agents`, `content-automation`, `dotnet`, `react`, `n8n`, `gemini`, `heygen`, `linkedin-api`.
3. **Settings → Rules → Rulesets → New branch ruleset** `main-safety` on `main`: **Restrict deletions** + **Block force pushes** only (you keep committing straight to `main`).

### Step 19 — Close the day

Say **"validate Day 1"**. Claude checks the list below with you, ticks it here and writes the Day 1 status note into [`../status.md`](../status.md).

---

## Validate Day 1

**Validated 17 Dec 2026, 19:45 IST.**

- [x] Stack runs locally — `/health` 200, web on 5176, Mailpit (8028) and n8n (5682) reachable; n8n owner account created
- [x] Sign in as the owner and switch between the three workspaces
- [x] Brand profile saves and reloads; Viewer sees it read-only; Editor can save
- [x] Wrong sign-ins hit 429; demo viewer sees only Dhruvika AI Advisory and Kodu Labs (never Narasimha SN)
- [x] Tests pass locally (40/40)
- [x] First commit `d080cdd` pushed; CI green on GitHub (api, web, stack, secrets) — CI #1, and #6 on `1f964b7`
- [x] Repo security toggles, About box and `main-safety` ruleset (reported done)
- [ ] `N8N_ENCRYPTION_KEY` and seed passwords saved in the password manager — confirm when done

### Day 1 status note

- **Commits:** `d080cdd` Day 1 skeleton → `5260e97` (Dependabot PR #2, SDK 11, merged by mistake) → `4347aaa` Dependabot rule + `.env` quoting note → `1f964b7` Dockerfile back to the .NET 10 SDK. CI #6 green.
- **What was built:** Core / Infrastructure / Api / Worker / Tests (40 tests), migration `Day1Workspaces`, three seeded workspaces and four users, brand-profile screen, activity log, test email, rate limits, security headers, Docker Compose (db 5436, api 8092, Mailpit 8028/1028, n8n 5682), CI with four jobs, Dependabot, gitleaks.
- **Issues met and fixed:**
  - Windows **Smart App Control** blocked locally built DLLs (0x800711C7) → turned off on this laptop.
  - Demo password contained `#`; Vite's `.env` reader cut it there → quote such values with single quotes (`.env.example` now says so; the run script strips the quotes).
  - Dependabot proposed `dotnet/sdk` and `dotnet/aspnet` 11.0 → the aspnet one broke the stack job (a .NET 10 app can't run on the 11 runtime). PR #1 closed, PR #2 merged then reverted; `dependabot.yml` now ignores major/minor bumps of the .NET images and groups them.
- **Rule from now on:** close, don't merge, any Dependabot PR that moves .NET from 10 to 11.

## Troubleshooting

| Problem | Fix |
| --- | --- |
| `port is already allocated` on `docker compose up` | Another project uses the port — run the Step 0 port check, stop that container, or tell Claude to move the port |
| `Cannot connect to the Docker daemon` | Start Docker Desktop and wait until it says "Engine running" |
| `dotnet ef` version mismatch warning | `dotnet tool update --global dotnet-ef` |
| API container keeps restarting | `docker logs signaldesk-api-1 --tail 60` and paste it — often the database was first created with a different `POSTGRES_PASSWORD` (fix: `docker compose down -v` to start the database fresh, then rerun the script) |
| `npm ci` fails with lock-file mismatch | Run `npm install` once in `web/`, commit the updated `package-lock.json` |
| CI `stack` job fails on a `.sh` file with `\r` errors | `.gitattributes` should prevent it; run `git add --renormalize .`, commit, push |
| gitleaks flags a value | If it's a real secret: tell Claude, rotate it, rewrite before pushing. If it's a fake test value: Claude adds it to the `.gitleaks.toml` allowlist |
| Web shows "Request failed (500/502)" on sign-in | API not running — check `http://localhost:8092/health`; restart with `docker compose up -d api` |
| Tests fail with "Set TEST_DB" | Run the tests through `scripts\day1-run.ps1`, or set `$env:TEST_DB` as the script does |
| `dotnet ef` builds with SDK 11 | Run it from the repo root so `global.json` applies (`dotnet --version` there must show 10.0.x) |

## Get ready for Day 2

Day 2 creates every external account and starts the **HeyGen digital twin**, which takes the longest. To save time, prepare before Day 2:

- Record **2–5 minutes** of yourself talking to camera: good light from the front, plain background, waist-up, phone held **vertical (9:16)**, natural pace with small pauses, no music. Talk about anything — e.g. what you build with n8n and .NET.
- Create the new **Instagram account** for technical content and switch it to **Professional (Creator)**; have a **Facebook Page** ready to link to it.
- Decide the **HeyGen plan** (Creator monthly + API wallet) — Day 2 Step 2 needs it.
