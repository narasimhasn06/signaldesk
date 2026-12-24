# SignalDesk — Day 10 Part B guide: deployment (Gate 3)

_Written 23 Dec 2026 · Part A validated (CI #28, `23f8ad3`) · Plan reference: [Day 10 Part B](../plan/12-day-build-plan.md#part-b--deploy)_

**Goal:** SignalDesk runs at **https://signaldesk.narasimhasn.com**, with the API at **https://api.signaldesk.narasimhasn.com**. The scheduler, Telegram and the 06:30 IST shift all run in the cloud, and the laptop is only for development.

**Decisions (23 Dec):**

- Everything, including rendering and composing Shorts, runs on **one Render web service, plan 1c-2g** (1 CPU, 2 GB, $25/month). Paid plans don't sleep, so no keep-awake ping is needed.
- The **06:30 IST shift** is started by your **cloud n8n** (narasimha.newgenagents.cloud), which calls the live API. A timer inside the API is the backup: at 06:45 it starts the shift only if n8n hasn't.
- **Neon** holds the database, in Singapore next to Render. The laptop's database is copied to Neon once, so the live app starts with your settings, packs, publications and channel connections. Nothing needs reconnecting.
- **Vercel** serves the web app. Its `/api` calls are forwarded to the Render API, so the browser only ever talks to one site.

**Time:** about 90 minutes, in one sitting.

**Who does what**

- **Claude:**
  - the production code: shift timer, base clips and music fetched from R2, client IPs behind the proxy, `web/vercel.json` with routing and security headers, and the CI deploy job;
  - two scripts, `day10-deploy-prep.ps1` and `day10-golive.ps1`;
  - this guide.

  202 tests pass.
- **You:** the Neon, Render, Vercel, Cloudflare, LinkedIn and Google dashboards, and the two scripts.

---

## What's new in the code

| Where | What it does |
| --- | --- |
| **Shift timer** (`Radar__TimerEnabled=true` on Render) | The backup to cloud n8n. Every day at 06:45 Asia/Kolkata (`Radar__DailyAt`), if no scheduled shift has run today, it runs the morning shift for every workspace, scores topics and sends the cards to Telegram, as n8n does locally. If the server was down at 06:30, it catches up within 3 hours. It never runs twice in one day |
| **Base clips and music** | The laptop pushes the base clips your workspaces use, plus every `.mp3`, to a secret R2 folder (`MEDIA_ASSETS_PREFIX`). Render downloads them on every start, because a restart wipes its disk |
| **Proxy** (`Web__TrustProxy=true`) | Reads the real visitor address from `X-Forwarded-For`, so the login limit of 5 per minute applies per person instead of to everyone at once |
| **`web/vercel.json`** | Forwards `/api` to the Render API. Any page address (e.g. `/calendar`) loads the app. Adds the security headers: CSP, HSTS, nosniff, DENY framing, Referrer-Policy, Permissions-Policy. Built assets are cached for a year |
| **CI deploy job** | Runs on `main` after build, tests, web and the secrets scan pass, and calls Render's deploy hook (GitHub secret `RENDER_DEPLOY_HOOK`). Without the secret it skips. Render's own auto-deploy stays off, so a red CI never goes live |
| **`day10-deploy-prep.ps1`** | Adds the generated values to `.env` (production JWT key, Telegram webhook secret, R2 folder name) without printing them. Copies the laptop database to Neon while Neon is still empty. Pushes the clips and music. Writes `.local\render.env` for Render's "Add from .env" |
| **`day10-golive.ps1`** | Checks the live API. Points Telegram at it (`setWebhook` with the secret). Switches the laptop to development only: no Telegram polling and no scheduler, so nothing happens twice. Checks the site, its headers, `/calendar` and `/privacy`, and the demo login |

---

## Step 1 — Neon: the database (≈10 min)

1. Open https://neon.com, **Sign in with GitHub** (narasimhasn06), then **New project**:
   - Name `signaldesk`
   - Postgres **17** (the same version as the laptop)
   - Region **AWS Asia Pacific (Singapore)**
2. **Dashboard → Connect**:
   - Database `neondb`, role `neondb_owner`.
   - Turn **Connection pooling off** (the direct connection, with no `-pooler` in the host name).
   - Copy the `postgresql://…` string.
3. In `.env`, set `NEON_DATABASE_URL=` to that string. Save it in the password manager as well. Don't paste it into the chat.

## Step 2 — Run the prep script (≈10 min)

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day10-deploy-prep.ps1
```

**Expected:**

- `1. Generated values: added to .env: PROD_JWT_SIGNING_KEY, TELEGRAM_WEBHOOK_SECRET, MEDIA_ASSETS_PREFIX`. Copy those three into the password manager.
- `2. Copy the local database to Neon: OK copied; N content packs on Neon`.
- `3. Push base clips and music to R2: OK 6 files, ~290 MB` (base-01 to 03 and three tracks).
- `4. Write .local\render.env: OK ~47 variables`.

Run it **before** creating the Render service. If Render starts first, it creates empty tables, and the copy then skips.

## Step 3 — Render: the API (≈25 min)

1. Open https://dashboard.render.com (sign in with GitHub). Add a payment card under **Billing**, because 1c-2g is a paid plan.
2. **New → Web Service → Git Provider → narasimhasn06/signaldesk** (allow Render access to that one repo).
3. Fill in:

   | Field | Value |
   | --- | --- |
   | Name | `signaldesk-api` |
   | Language | **Docker** |
   | Branch | `main` |
   | Region | **Singapore** |
   | Root Directory | _(empty)_ |
   | Dockerfile Path | `src/SignalDesk.Api/Dockerfile` |
   | Docker Build Context Directory | `.` |
   | Instance type | **1c-2g** (1 CPU, 2 GB) |

4. **Environment Variables → Add from .env**. Open `.local\render.env` in Notepad, copy everything, paste it, then **Add variables**.
5. **Advanced**:
   - **Health Check Path** `/health/ready`
   - **Auto-Deploy: Off** (CI deploys after the checks pass)
6. **Deploy Web Service.** The first build takes about 5–8 minutes. In **Logs**, look for:
   - `Now listening on: http://[::]:8080`
   - `Shift timer on: every day at 06:30 (Asia/Kolkata)`
   - `Media assets ready (6 fetched from R2)`
7. **Settings → Custom Domains → Add**: `api.signaldesk.narasimhasn.com`. Render shows a CNAME target, `signaldesk-api.onrender.com`.
8. **Cloudflare → narasimhasn.com → DNS → Add record**:
   - Type CNAME, name `api.signaldesk`, target the value from Render
   - **Proxy status: DNS only** (grey cloud)

   Back in Render, **Verify**. The certificate follows in a few minutes.
9. **Settings → Deploy Hook**: copy the URL. In **GitHub → signaldesk → Settings → Secrets and variables → Actions → New repository secret**, add `RENDER_DEPLOY_HOOK` = that URL.
10. Delete `.local\render.env` in File Explorer. It holds every secret, and Render now has them.

## Step 4 — Vercel: the web app (≈10 min)

1. Open https://vercel.com (sign in with GitHub), then **Add New → Project → Import narasimhasn06/signaldesk**.
2. **Root Directory: `web`** (Edit → pick `web`). The framework shows as **Vite**.
3. **Environment Variables**:
   - `VITE_DEMO_EMAIL` = `demo@signaldesk.test`
   - `VITE_DEMO_PASSWORD` = your `SEED_DEMO_PASSWORD`. It's the public demo login shown on the sign-in page, so it's fine in the browser.
4. **Deploy**, then **Settings → Domains → Add** `signaldesk.narasimhasn.com`.
5. **Cloudflare DNS**: add the CNAME Vercel shows (name `signaldesk`, target like `cname.vercel-dns.com`), **DNS only**. Wait until Vercel says **Valid Configuration**.

## Step 5 — Production sign-in addresses (≈8 min)

Only needed when you reconnect later. The copied connections already work.

- **LinkedIn** (developer app "SignalDesk"): **Auth → Authorized redirect URLs for your app** → add `https://api.signaldesk.narasimhasn.com/api/channels/linkedin/callback`. Keep the localhost one.
- **Google Cloud** (project with the SignalDesk client):
  - **Clients → the web client → Authorized redirect URIs** → add `https://api.signaldesk.narasimhasn.com/api/channels/youtube/callback`.
  - **Branding**: home page `https://signaldesk.narasimhasn.com`, privacy `https://signaldesk.narasimhasn.com/privacy`, terms `https://signaldesk.narasimhasn.com/terms`; authorized domain `narasimhasn.com`. The audit form needs these.
- **Meta**: nothing to change. The system-user token doesn't use a redirect.

## Step 6 — Go live (≈5 min)

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day10-golive.ps1
```

**Expected:** five green lines: live API, Telegram webhook, laptop development only, site and 6 headers, demo login. Then:

1. Open **http://localhost:5682** (the laptop's n8n) and switch the **Echo morning shift** workflow off.
2. **Cloud n8n** (https://narasimha.newgenagents.cloud):
   - Import `n8n/echo-morning-shift.json` and `n8n/echo-error-handler.json`.
   - Create a **Header Auth** credential "Echo shift key": name `X-Echo-Key`, value your `ECHO_SHIFT_KEY`.
   - In **Echo morning shift**, set the HTTP Request URL to `https://api.signaldesk.narasimhasn.com/api/shifts/start` and pick that credential.
   - In **Echo error handler**, delete the Mailpit node, add a Telegram credential with the bot token, and check the chat id is filled in.
   - In the morning shift's **Settings → Error workflow**, choose Echo error handler. Then **Execute workflow** once: a 200 answer and cards in Telegram. Then **Activate** it.
3. Sign in at **https://signaldesk.narasimhasn.com** as the owner. Settings → Channels should show LinkedIn, YouTube and Instagram connected, because they were copied with the data.
4. In Telegram, send the bot `/start` (or tap a button on an old card). It answers from the live app.

## Step 7 — The timed test (≈20 min, publishes publicly)

This is the Gate 3 check: a LinkedIn post and a Reel scheduled 10 minutes ahead both go out on time, from the live app.

1. Live **Topics** → pick a topic → **Write the pack**.
2. Studio → check the drafts → **Render** → **Compose**. This is the first Short made in the cloud: it uses about 1,900 ElevenLabs credits and takes a few minutes. Then **Approve** the Short.
3. **Approve and schedule…** the LinkedIn post 10 minutes ahead. On the Instagram row, **Schedule…** the Reel for the same time.
4. Open **Calendar**: both appear as Scheduled. At that time, both turn **Published**, and Telegram confirms each.

## Step 8 — Headers, commit, CI deploy

1. https://securityheaders.com → `https://signaldesk.narasimhasn.com` → expect **A** or better.
2. Commit and push the Part B code:
   ```powershell
   git status          # no .env, nothing under .local
   git add -A
   git commit -m "Day 10B: deploy (Render, Neon, Vercel), shift timer, assets from R2, CI deploy job"
   git push
   ```
3. GitHub → Actions: all five jobs go green, including **deploy**. Render shows a new deploy started by the hook.

Tomorrow at 06:30 IST, the topic cards should arrive from the live app with the laptop off: n8n's execution list shows the run. That's the last Gate 3 check.

---

## Validate Day 10

- [x] One approved Reel published with caption and AI label (Part A, 23 Dec)
- [ ] A LinkedIn post and a Reel scheduled 10 minutes ahead both go out on time
- [ ] Live site opens at signaldesk.narasimhasn.com; demo viewer login works
- [ ] Production shift runs and Telegram cards arrive from the live app
- [ ] securityheaders.com A or better; CI deploy job green

---

## Troubleshooting

| What you see | What to do |
| --- | --- |
| Prep step 2 "could not reach Neon" | Check `NEON_DATABASE_URL` is the direct (non-pooler) string and ends with `?sslmode=require` |
| Prep step 2 SKIP "Neon already has N tables" | Render started before the copy. In Neon, **Branches → main → Reset** (or delete and recreate the database), run the prep script again, then **Manual Deploy** in Render |
| Render log `Media assets fetch failed` | `MEDIA_ASSETS_PREFIX` or `R2_PUBLIC_BASE_URL` differs between `.env` and Render; open `R2_PUBLIC_BASE_URL/<prefix>/manifest.txt` in a browser |
| Render deploy fails the health check | Logs: usually the connection string (`SSL Mode=Require`) or a missing `Jwt__SigningKey` |
| Golive step 4 "did not serve the app" | Vercel Root Directory must be `web`; the domain must show Valid Configuration |
| Telegram buttons do nothing | `getWebhookInfo` (printed by golive) shows the last error; usually the secret differs between `.env` and Render's `Telegram__WebhookSecret` |
| Things happen twice | The laptop stack is still running its scheduler or n8n start: run golive step 3 again and switch the n8n workflow off |
