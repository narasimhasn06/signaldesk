# SignalDesk — Day 3 guide: news radar

_Written 22 Dec 2026 · Phase 1 (Echo's morning shift) · Plan reference: [Day 3 in the build plan](../plan/12-day-build-plan.md#day-3--news-radar-ingestion)_

**Goal:** every morning at 06:30 IST, Echo collects the last 48 hours of AI news into `news_items`, with duplicates removed. One broken source never stops the shift.

**Time:** about 1 hour, in two sittings:

- **Sitting 1 (≈35 min):** Step 1 run `day3-run.ps1` (build, migration, stack, tests, web, n8n import, one live shift)
- **Sitting 2 (≈25 min):** Steps 2–4 publish the n8n workflow, look at the Today, News and Settings pages, commit, push — then "validate Day 3"

**Who does what**

- **Claude** — Steps 1–10 of the plan are written (code, tests, n8n workflows, script). Nothing was compiled on Claude's side, so Step 1's build is the first compile.
- **You** — run the script, press Publish in n8n, check the pages, commit and push.

---

## What changed from the plan (checked against the sites today)

| Plan said | Now | Why |
| --- | --- | --- |
| Vendor feeds: OpenAI, Anthropic, Google DeepMind / Google AI, Microsoft AI, Nvidia, Meta AI, Hugging Face | OpenAI, Google DeepMind, Google AI (The Keyword), Hugging Face, NVIDIA (AI stories only), **Engineering at Meta: AI research**. **Anthropic, Meta AI blog and Microsoft AI come through the Gemini grounded search** | Anthropic and the Meta AI blog publish no RSS feed; Microsoft's AI blog feed has had no posts since 2022. The Google AI feed moved to `blog.google/innovation-and-ai/technology/ai/rss/`. |
| News: TechCrunch AI, The Verge AI, VentureBeat AI, MIT Technology Review AI | TechCrunch AI, The Verge AI, MIT Technology Review AI, **Ars Technica AI** | VentureBeat's AI feed has not updated since August 2026. |
| Developer signal: Hacker News, GitHub trending | Hacker News (official API, top 60, AI keywords), **GitHub: new LLM repos** and **new AI agent repos** (GitHub search API, created in the last 2 days, most stars first), plus **Simon Willison's blog** | GitHub has no trending API; the search API is the official way to see new repositories gaining stars. |
| `GET /api/news?since=` | `GET /api/workspaces/{slug}/news?since=` | News belongs to a workspace, like every other SignalDesk endpoint. |
| Banned-topic list | New **Banned topics** field in each brand profile (Settings) | The brand profile's banned *words* are style rules ("revolutionary"); topics are a separate list ("crypto"). |

All of this is editable per workspace in **Settings → News sources**.

---

## Sitting 1

### Step 1 — Run the Day 3 script (You, ≈20 min unattended)

Start Docker Desktop, then from the repo root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day3-run.ps1
```

| Step | What it does |
| --- | --- |
| 0 | Checks `.env`. If `ECHO_SHIFT_KEY` is empty it creates one and writes it into `.env` (never printed). **Copy it into your password manager** afterwards. |
| 1–2 | Builds, then adds the migration `Day3Radar` (`sources`, `news_items`, `shifts`, and `brand_profiles.banned_topics`). |
| 3 | Rebuilds and starts the stack. On start the API migrates and gives each workspace the 15 default sources. |
| 4–5 | Tests (48 earlier + the Day 3 ones), web lint and build. |
| 6 | Imports into n8n: three credentials made from `.env` (**Echo shift key**, **Echo Telegram bot**, **Mailpit (local)**) and the two workflows. The temporary credential file is deleted straight after. |
| 7 | Runs one **real** shift for `narasimha-sn`: reads every source, makes one Gemini grounded search, prints a table per source and checks there are no duplicate links. |

Options: `-SkipLive` skips step 7, `-SkipN8n` skips step 6, `-Workspace dhruvika` runs step 7 for another workspace.

**If step 1 fails to compile:** paste the first red error into the chat. The Day 3 C# was written without a compiler.

**Read the step 7 table.** Feeds change their addresses. A red `failed` row with `HTTP 404` means that feed moved. The shift still finishes, and you can fix or switch off that source in Settings. A yellow `skipped` Gemini row means `GEMINI_API_KEY` is empty in `.env`.

### Step 1b — Your favourite sources (optional)

Add any feed you follow in **Settings → News sources → Add an RSS or Atom feed** (name, feed address, category, weight 1–5). Good candidates: Mistral news `https://mistral.ai/news/rss`, Google Research `https://research.google/blog/rss/`, AWS Machine Learning `https://aws.amazon.com/blogs/machine-learning/feed/`, The Decoder `https://the-decoder.com/feed/`.

---

## Sitting 2

### Step 2 — Publish the morning shift in n8n (You, ≈10 min)

1. Open **http://localhost:5682** and sign in (the n8n owner account from Day 1).
2. **Overview → Credentials:** you should see **Echo shift key**, **Mailpit (local)** and **Echo Telegram bot**.
3. Open **Echo error handler**. Leave it unpublished: n8n runs an error workflow without it.
4. Open **Echo morning shift**:
   - Click **Start Echo's shift** and check its credential is **Echo shift key**. If it shows a warning, pick that credential again from the list.
   - **Workflow settings** (⋯ menu → Settings): Error workflow = **Echo error handler**, Timezone = **Asia/Kolkata**.
   - Click **Execute workflow** once. The HTTP node should turn green after about 1–3 minutes: it runs a shift for all three workspaces. Its output lists one shift per workspace.
   - Click **Publish** (top right; older n8n versions show an **Active** switch instead). From now on it runs every day at 06:30 IST, as long as Docker Desktop is running.
5. **Test the error path (optional, 2 min):** in **Start Echo's shift**, change the URL to `http://api:8080/api/shifts/start-broken`, click **Execute workflow**, and check that an email arrives in Mailpit (http://localhost:8028) and a Telegram message reaches you. Error workflows only fire for published or scheduled runs in some n8n versions; if nothing arrives, open **Echo error handler** and run it with **Execute workflow**. That proves the email and Telegram nodes work. **Then change the URL back.**

### Step 3 — Look at the pages (You, ≈5 min)

`cd web; npm run dev`, then open http://localhost:5176 and sign in as the owner.

- **Today:** the shift card shows the latest shift with its status, new stories, merged duplicates, filtered items and sources failed, plus a **Run a shift now** button.
- **News:** the last 48 hours of stories, each with its sources, age, a search box and a source filter. A story carried by several sources shows them all.
- **Settings:** a **Banned topics** field in the brand profile, and **News sources** with on/off, weight and last result.
- Switch to **Kodu Labs** and sign in as the demo viewer. You can read the news, but there's no Run button and the sources are read-only.

### Step 4 — Commit and push (You)

```powershell
git add -A
git status          # check: no .env, nothing under .local
git commit -m "Day 3: news radar (sources, collectors, dedupe, shifts, n8n morning shift)"
git push
```

Wait for CI (api, web, stack, secrets) to go green, then say **"validate Day 3"**.

---

## How it works

| Part | File |
| --- | --- |
| Tables `sources`, `news_items`, `shifts`; brand profile `banned_topics` | `Core/Domain/Radar.cs`, `Persistence/SignalDeskDbContext.cs`, migration `Day3Radar` |
| Link canonicalisation (https, no `www.`, no tracking parameters, sorted query, no trailing slash) | `Core/Radar/UrlCanonicalizer.cs` |
| Near-duplicate titles (key words, Jaccard ≥ 0.6, within 72 h) | `Core/Radar/TitleSimilarity.cs`, `NewsDeduper.cs` |
| Filters: older than 48 h, sponsored, banned topic, not about AI (for broad sources), no date, broken link | `Core/Radar/NewsFilters.cs` |
| RSS / Atom / RDF parsing | `Core/Radar/FeedParser.cs` |
| Collectors: RSS, Hacker News, GitHub, Gemini grounded search | `Infrastructure/Radar/Collectors.cs` |
| Grounded search keeps only stories whose link matches a real Google Search source | `Core/Radar/GroundedSearchMatcher.cs` |
| The shift: sources in parallel (4 at a time, 25 s each, 150 s for Gemini, which may ask twice), a failure stops only that source | `Infrastructure/Radar/ShiftRunner.cs` |
| Default sources | `Infrastructure/Radar/SourceCatalog.cs` |
| API | `Api/Endpoints/RadarEndpoints.cs` |
| n8n | `n8n/echo-morning-shift.json`, `n8n/echo-error-handler.json` |

**API**

| Endpoint | Who |
| --- | --- |
| `POST /api/shifts/start` (header `X-Echo-Key`, optional `?workspace=slug`) | n8n. Runs every workspace and answers 502 only when none got any news, which triggers the error workflow |
| `POST /api/workspaces/{slug}/shifts` | Owner, by hand (409 while one is running) |
| `GET /api/workspaces/{slug}/shifts?take=10` | Members |
| `GET /api/workspaces/{slug}/news?since=&take=200` | Members (default: last 48 h) |
| `GET / POST /api/workspaces/{slug}/sources`, `PUT / DELETE .../sources/{id}` | Members read; owner changes |

**Cost:** one Gemini grounded call per workspace per shift: 3 a day with the n8n run, plus any manual runs. That is far below the paid tier's free grounding allowance. Everything else is free public feeds and APIs.

---

## Validate Day 3

- [x] Manual shift run stores 40+ items with no duplicate URLs (script step 7: 77 stories, 0 duplicates)
- [x] One broken feed is logged and skipped, and the shift still finishes (the test `Manual_shift_stores_news_skips_the_broken_feed_and_merges_duplicates`, and any red row in step 7)
- [x] n8n cron workflow published and a test run reaches the API (Step 2: Dhruvika shift "Scheduled", 78 new, 0 of 15 failed)
- [x] Today page shows the shift summary (Step 3)
- [x] Tests pass, CI green (Step 4: 99/99, CI #12 green on `277cd74`)

### Day 3 status note

**✅ Validated 22 Dec 2026 — 99 tests, CI #12 green on `277cd74`.**

- **Done:** news radar end to end. 15 default sources per workspace; live run 15/15 sources OK, 77 stories in 48 h for Narasimha SN and 78 for Dhruvika (scheduled via n8n), 0 duplicate links; Today, News and Settings → News sources / Banned topics pages; n8n "Echo morning shift" (06:30 IST) and "Echo error handler" published.
- **Fixed during the run:** migration gave `brand_profiles.banned_topics` no default, so the API failed to start on a database with existing profiles (default `'{}'` added); Gemini answered a "JSON only" request without Google Search, so grounded search now asks to search first, retries in prose and can build stories from grounding supports; the script's duplicate check cut query strings and wrongly flagged distinct Hacker News discussion links.
- **Changed from the plan:** no RSS for Anthropic, Meta AI blog or Microsoft (grounded search covers them); VentureBeat → Ars Technica; GitHub search instead of a trending API; news endpoint is per workspace; banned topics are a new brand-profile field.
- **Carried forward:** Gemini stories have no publish date, so they show as found "now" and sit at the top of News; many GitHub repos (some non-English titles). Day 4 scoring should rank these, or trim them then. The 06:30 run needs the laptop awake with Docker running until Day 10's deployment.

---

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Step 1: C# compile error | Paste the first red error into the chat |
| Step 2: `dotnet ef` not found | `dotnet tool install --global dotnet-ef`, open a new PowerShell window, run again |
| Step 6: `import:credentials` or `import:workflow` fails | Is n8n running (`docker compose ps`)? Paste the error. You can skip it with `-SkipN8n` and import the two JSON files from `n8n/` by hand in the n8n editor (⋯ → Import from file), then create the three credentials by hand |
| Step 7: fewer than 40 stories | Normal on a quiet news day or a weekend. Check the table: several red feeds means the Docker network has no internet. Re-run tomorrow morning, or add more sources (Step 1b) |
| Step 7: Gemini row `failed` with "without grounding sources" | Billing is off for the key's project (Day 2, Step 2) |
| Step 7: Gemini row `failed` with HTTP 429 | Gemini rate limit: wait a minute; the other sources were stored anyway |
| A feed fails with HTTP 403 | Some sites block automated readers. Switch that source off in Settings or replace it |
| n8n: "Missing or wrong X-Echo-Key header" (401) | The **Echo shift key** credential doesn't match `ECHO_SHIFT_KEY` in `.env`. Re-run the script (or `-SkipLive`), which re-imports the credential, and recreate the API (`docker compose up -d api`) if you changed the key |
| n8n: 503 "scheduled shift is switched off" | `ECHO_SHIFT_KEY` was empty when the API started: `docker compose up -d api` |
| n8n: the HTTP node times out | The shift for three workspaces took over 5 minutes. A feed is hanging; check the API log: `docker logs signaldesk-api-1 --tail 80` |
| The 06:30 run didn't happen | The laptop was asleep or Docker Desktop wasn't running at 06:30. Deployment (Day 10) moves this to an always-on server |

## Get ready for Day 4

Day 4 turns the news into **topic cards**: Gemini embeddings group stories about the same thing, each topic is scored (recency, source weight, technical depth, audience fit, novelty), and the top 5–6 go to Telegram with **Pick / Skip / Combine** buttons by 07:30 IST. Nothing to prepare except a few days of news in the table, so let the 06:30 shift run.
