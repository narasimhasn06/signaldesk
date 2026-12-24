# SignalDesk — 12-Day Build Plan

> **Update 19 Dec 2026:** the avatar route changed from HeyGen to **ElevenLabs** (voice clone + Eleven Lipsync on base clips you record once). Days 2, 6 and 7 below still describe HeyGen in this copy; the live plan ([Claude Doc](https://claude.ai/artifact/AsJq2eZMqCvgM9MmTk38H2)) and `day-guides/day-02.md` are up to date.

Dec 17, 2026 · Narasimha Murthy SN

> Folder copy of the Claude Doc "SignalDesk — 12-Day Build Plan" (https://claude.ai/artifact/AsJq2eZMqCvgM9MmTk38H2), taken 17 Dec 2026. From now on this folder is the reference; day-by-day guides live in `docs/day-guides/`.

## Overview

SignalDesk is a standalone portfolio product: an AI content employee that researches the latest AI news, shortlists 5–6 topics, and turns the chosen one into a link-driven LinkedIn post plus a technical avatar Short for YouTube and Instagram. Nothing is published without approval. It is built in 12 days and lives at signaldesk.narasimhasn.com.

### Scenario

- **Client (fictional):** Dhruvika AI Advisory, a small AI consultancy in Bengaluru. The name passed the uniqueness checks on 17 Dec 2026 (Google, Gemini, domain, MCA): no IT or AI business uses it.
- **Founder:** Narasimha Murthy SN.
- **AI employee:** Echo. Echo’s job: track AI news every morning, shortlist stories, draft content in the founder’s voice, produce avatar Shorts, publish after approval, and report results weekly.
- **Shift:** starts 07:00 IST; topic cards reach the founder’s Telegram by 07:30.
- **Permission levels:** L1 drafts only, L2 schedules after approval (demo default), L3 auto-posts low-risk content.

### Workspaces

| Workspace | Type | Channels | Avatar | Shows off |
| --- | --- | --- | --- | --- |
| Dhruvika AI Advisory | Fictional, main story | LinkedIn, YouTube, Instagram (demo or sandbox output) | HeyGen stock avatar | Full pipeline end to end |
| Narasimha SN | Real, dogfooding | Your LinkedIn, @narasimha-automation, your Instagram | Your HeyGen digital twin | Live posts and real metrics |
| Kodu Labs | Fictional dev-tools startup | YouTube, Instagram | Second stock avatar | Second brand voice, Kannada/Hindi Shorts, code-heavy visuals |

### Working pattern

The same pattern as GrowthDesk is used: one guide per day in this doc, Claude makes the code and settings changes, you run the PowerShell, dotnet, Docker and npm commands and the git commits, and each day closes with “validate Day N” against its checklist.

## Architecture and stack

SignalDesk reuses the GrowthDesk stack so nothing new has to be learned except the media APIs. n8n triggers Echo’s shift; the .NET API does the work; media files live in Cloudflare R2 so Instagram and YouTube can fetch them by public URL.

| Layer | Choice | Notes |
| --- | --- | --- |
| API | ASP.NET Core (.NET 10), one solution: `SignalDesk.Api`, `SignalDesk.Core`, `SignalDesk.Infrastructure`, `SignalDesk.Worker`, `SignalDesk.Tests` | Worker hosts long jobs (avatar polling, FFmpeg renders, publishing) |
| Web | React + Vite + Tailwind | Screens: Today, Topics, Studio, Calendar, Echo, Metrics, Settings |
| Database | Postgres (local Docker, Neon in production) | EF Core migrations, one per day |
| Orchestration | n8n (local Docker) | Shift cron, error handler, alert workflows |
| AI | Gemini (text + Google Search grounding + embeddings) | Same key style as GrowthDesk (`AI_PROVIDER`, `GEMINI_API_KEY`) |
| Avatar | HeyGen API v3 (`POST /v3/videos`, Avatar 6 engine) | Digital twin for you, stock avatars for fictional workspaces |
| Video | FFmpeg in the Worker container | Split screen, captions, intro/outro, music bed |
| Storage | Cloudflare R2 bucket `signaldesk-media` with a public media subdomain | Public `video_url` needed by Instagram |
| Approvals | Telegram bot (e.g. @SignalDeskEchoBot) | Topic cards and approve buttons |
| Email | Brevo from hello@narasimhasn.com | Weekly report |
| Publish | LinkedIn Posts API, YouTube Data API v3, Instagram Graph API | All behind an approval gate |
| Hosting | Render (API + Worker), Vercel (web), Neon (DB), cron-job.org keep-awake | Web at signaldesk.narasimhasn.com |

### Local ports (beside GrowthDesk and ClaimsDesk)

Postgres 5436 · API gateway 8092 · web 5176 · n8n 5682 · Mailpit 8028.

### Data model (main tables)

- `workspaces`, `brand_profiles` (voice, audience, banned words, hashtags, languages)
- `sources` (RSS feeds, sites, weights), `news_items` (url, title, summary, published\_at, source, hash)
- `topics` (cluster of news items, score, angle, status), `topic_sources`
- `content_packs` (one per picked topic) → `drafts` (linkedin, script, youtube\_meta, instagram\_caption, versioned)
- `claims` (claim text → source url, verified flag)
- `media_assets` (avatar raw, composed final, thumbnail, R2 keys, durations)
- `publications` (channel, external id, url, scheduled\_at, status), `metrics` (views, likes, comments, shares, at)
- `shifts`, `activity_log` (every action Echo takes), `cost_entries` (provider, units, amount), `channel_connections` (encrypted tokens)

### Accounts needed

| Account | Purpose | Day |
| --- | --- | --- |
| GitHub repo narasimhasn06/signaldesk | Code + CI | 1 |
| Gemini API key (new key named signaldesk) | Research, writing, embeddings | 2 |
| HeyGen (plan with API access) | Digital twin, voice, avatar renders | 2 |
| Telegram bot via BotFather | Approvals | 2 |
| LinkedIn developer app | Share on LinkedIn + Sign In with LinkedIn (OpenID Connect) | 2 |
| Google Cloud project SignalDesk | YouTube Data API v3 + OAuth consent | 2 |
| Meta app SignalDesk + Instagram professional account linked to a Facebook Page | Reels publishing | 2 |
| Cloudflare R2 bucket | Media storage | 2 |
| Render, Vercel, Neon projects | Hosting | 10 |

## Phase timeline

| Phase | Days | Gate at the end |
| --- | --- | --- |
| 0 — Foundation | 1–2 | Stack, accounts and keys ready |
| 1 — Radar, topics, writer | 3–5 | Gate 1: a real LinkedIn post (Day 5) |
| 2 — Avatar video | 6–8 | Gate 2: an approved Short (Day 8) |
| 3 — Publish and deploy | 9–10 | Gate 3: live site + a published Reel (Day 10) |
| 4 — Employee layer, metrics, launch | 11–12 | Launch pack published (Day 12) |

Each diamond is a gate: the next phase starts only once its check passes — a real LinkedIn post on Day 5, an approved Short on Day 8, and the live site with a published Reel on Day 10.

## Day 1 — Repo, skeleton and CI

**Goal:** a running local stack with three seeded workspaces, sign-in, and a green CI run on GitHub.

**Steps**

1. Create the folder `D:\ws\Projects\portfolio-build\signaldesk` and the public repo `narasimhasn06/signaldesk` (README placeholder, MIT licence, .gitignore for .NET + Node).
2. Tool check: `dotnet --version` (10.x), `node -v`, `docker version`, `git --version`.
3. Claude scaffolds the solution: `SignalDesk.Api`, `SignalDesk.Core`, `SignalDesk.Infrastructure`, `SignalDesk.Worker`, `SignalDesk.Tests`, plus `web/` (React + Vite + Tailwind).
4. Shared building blocks copied and renamed from GrowthDesk: JWT sign-in with roles (Owner, Editor, Viewer), Serilog, health endpoint, problem-details errors, rate limiting, security headers, Mailpit email sender.
5. `docker-compose.yml`: Postgres 5436, Mailpit 8028, n8n 5682 (n8n is added now, used from Day 3).
6. First migration `Day1Workspaces`: `workspaces`, `brand_profiles`, `users`, `activity_log`.
7. Seed data: Dhruvika AI Advisory (founder Narasimha Murthy SN, Owner), Narasimha SN (you, Owner), Kodu Labs (Owner + a Viewer). Demo viewer login for the public site.
8. Web shell: sign-in page, workspace switcher, empty pages for Today, Topics, Studio, Calendar, Echo, Metrics, Settings.
9. Brand profile screen (Settings): voice, audience, tone sliders, banned words, default hashtags, languages. Seed Dhruvika as “clear, practical, slightly opinionated, for SMB founders”.
10. `.env.example` with every variable name (values only in your local `.env` and user-secrets).
11. CI (`.github/workflows/ci.yml`): api build + tests, web lint + build, docker stack smoke test, gitleaks secrets scan.
12. You run: build, `docker compose up -d`, migration, `npm run dev`, then commit and push.

**Validate Day 1**

- [ ] Stack runs locally (API /health 200, web on 5176, Mailpit and n8n reachable)
- [ ] Sign in as the Dhruvika owner and switch between the three workspaces
- [ ] Brand profile saves and reloads
- [ ] Tests pass locally
- [ ] CI green on GitHub (api, web, stack, secrets)
- [ ] Repo security toggles on (Dependabot, secret protection, push protection) and About box filled

## Day 2 — Accounts and sandboxes

**Goal:** every external account exists, its keys sit in `.env`, and one test call per service succeeds. The HeyGen digital twin starts training today because it takes time to process.

**Steps**

1. **Gemini:** create an API key named `signaldesk`; add `AI_PROVIDER=gemini` and `GEMINI_API_KEY`. Test: one grounded search prompt returns links.
2. **HeyGen digital twin (start first):** record 2–5 minutes of yourself talking to camera — good light, plain background, waist-up, 9:16 if possible, natural pauses. Upload it as a digital twin and complete the consent step. Create a voice clone from the same footage. Note the avatar id and voice id.
3. **HeyGen API:** create an API key; pick two stock avatars and voices for Dhruvika and Kodu Labs. Test: a 10-second 9:16 stock-avatar video via the API.
4. **Telegram:** create the bot with BotFather, get your chat id, add `TELEGRAM_BOT_TOKEN` and `TELEGRAM_OWNER_CHAT_ID`. Test: a “Hello from Echo” message.
5. **LinkedIn:** create a developer app “SignalDesk” (needs a LinkedIn Page as the app’s company — create a small “SignalDesk” or “Narasimha SN” page if needed). Add the products “Share on LinkedIn” and “Sign In with LinkedIn using OpenID Connect”. Redirect URL: `http://localhost:8092/api/channels/linkedin/callback`. Keep client id and secret.
6. **YouTube:** Google Cloud project “SignalDesk”, enable YouTube Data API v3, OAuth consent screen (External, Testing, add narasimha.automation@outlook.com's Google account as a test user), OAuth client (Web) with the local callback. Scope `youtube.upload` + `youtube.readonly`.
7. **Instagram:** convert the Instagram account you will use to a Professional (Creator or Business) account and link it to a Facebook Page. Meta app “SignalDesk” (Business type) with Instagram API; permissions `instagram_basic`, `instagram_content_publish`, `pages_show_list`. Add yourself as app tester. Note the IG user id.
8. **Cloudflare R2:** bucket `signaldesk-media`, public access through a custom domain such as `media.signaldesk.narasimhasn.com`, an API token with read/write on that bucket only.
9. Claude adds typed settings classes and `docs/setup-accounts.md` (what each key is, where to rotate it).
10. You run the build, tests, commit and push.

**Validate Day 2**

- [ ] Gemini grounded test call returns sources
- [ ] HeyGen stock-avatar test video rendered; digital twin submitted (status noted)
- [ ] Telegram hello message received
- [ ] LinkedIn, Google and Meta apps created with redirect URLs set
- [ ] R2 test upload readable at its public URL
- [ ] No secrets in git (gitleaks green)

## Day 3 — News radar (ingestion)

**Goal:** every morning at 06:30 IST, Echo collects the last 48 hours of AI news into `news_items`, with duplicates removed.

**Steps**

1. Migration `Day3Radar`: `sources`, `news_items`, `shifts`.
2. Seed a curated source list per workspace (editable in Settings), each with a weight 1–5:
   - Vendor blogs: OpenAI, Anthropic, Google DeepMind / Google AI, Microsoft AI, Nvidia, Meta AI, Hugging Face
   - News: TechCrunch AI, The Verge AI, VentureBeat AI, MIT Technology Review AI
   - Developer signal: Hacker News front page (official API, AI keywords), GitHub trending (AI topics)
3. `RssCollector`: fetches each feed, normalises title, summary, URL (strip tracking parameters), published time in UTC.
4. `GroundedSearchCollector`: one Gemini call with Google Search grounding — “most important AI developments in the last 48 hours for {audience}” — stores only items that come back with a real source URL.
5. Dedupe: same canonical URL, or title similarity above a threshold within 72 hours → one item, sources merged.
6. Filters: drop items older than 48 hours, sponsored posts, and anything on the workspace’s banned-topic list.
7. API: `POST /api/shifts/start` (starts a shift, runs collectors, logs counts), `GET /api/news?since=`.
8. n8n workflow “Echo morning shift”: cron 06:30 IST → calls the API with a header-auth key → on failure, the error-handler workflow emails Mailpit and messages Telegram.
9. Web: Today page shows the latest shift (started, items found, sources failed); a News page lists raw items with source and age.
10. Tests: URL canonicalisation, dedupe, the 48-hour filter, a collector failure that must not stop the others.

**Validate Day 3**

- [ ] Manual shift run stores 40+ items with no duplicate URLs
- [ ] One broken feed is logged and skipped, the shift still finishes
- [ ] n8n cron workflow published and a test run reaches the API
- [ ] Today page shows the shift summary
- [ ] Tests pass, CI green

## Day 4 — Topic scoring and topic cards

**Goal:** by 07:30 IST the owner gets 5–6 ranked topic cards on Telegram and the Topics page, and can pick one with a tap.

**Steps**

1. Migration `Day4Topics`: `topics`, `topic_sources`.
2. Clustering: Gemini embeddings for each news item; items close in meaning are grouped into one topic (one story reported by several outlets).
3. Score each topic (0–100), weights stored per workspace:
   - Recency (newer = higher)
   - Source weight and number of independent sources
   - Technical depth (an LLM judge rates 1–5 against the brand profile’s audience)
   - Audience fit (keywords and topics in the brand profile)
   - Novelty (penalty if a similar topic was posted in the last 14 days)
4. Topic card generation for the top 6: short title, “what happened” (2 sentences), “why it matters to {audience}”, a suggested angle, 2–3 source links, score and reasons.
5. Telegram message per shift: one card per topic with inline buttons **Pick**, **Skip**, **Combine**. Pick moves the topic to `picked` and starts Day 5’s writer.
6. Webhook endpoint `POST /api/channels/hooks/telegram` with a secret token header; only the owner chat id can act.
7. Web Topics page: cards with score breakdown, source links, Pick/Skip, filter by date.
8. Activity log entries for every card sent and every decision (who, when, from where).
9. Tests: clustering of three copies of one story into one topic, the novelty penalty, the owner-only webhook check.

**Validate Day 4**

- [ ] A shift produces 5–6 cards, each with at least 2 working source links
- [ ] Pick on Telegram changes the topic status within seconds and shows on the web page
- [ ] A message from another chat id is rejected and logged
- [ ] Score reasons are visible on the card
- [ ] Tests pass, CI green

## Day 5 — Writer, fact-check and LinkedIn publishing

**Goal:** a picked topic becomes a full content pack in under 2 minutes, every claim is tied to a source, and the first real LinkedIn post goes out from your workspace after approval.

**Steps**

1. Migration `Day5Content`: `content_packs`, `drafts` (channel, version, body, status), `claims`, `channel_connections` (tokens encrypted with Data Protection).
2. Writer prompt (one call, JSON output) using the topic card + source summaries + brand profile:
   - **LinkedIn:** plain text, hook line, 3–5 short points, source links, one question at the end, 3 hashtags, no emoji unless the brand allows, under 1,300 characters.
   - **Video script:** 45–60 seconds (about 120–150 words) — hook under 3 seconds, three beats, call to action; plus 3–4 on-screen headline lines for the visual half.
   - **YouTube:** title under 70 characters, description with source links, tags.
   - **Instagram:** caption with source names, 5–8 hashtags.
3. Link placement setting per workspace: links in the post body (default) or in the first comment.
4. Fact-check pass (second Gemini call): extract every factual claim, match it to a source URL from the topic, mark unsupported claims. Unsupported claims block approval until edited or removed.
5. LinkedIn OAuth: connect button in Settings → consent → callback stores the member token (about 60 days) and the member URN; expiry warning 7 days before.
6. LinkedIn publisher: Posts API, author = member URN, text only, visibility public; on success store the post URN and URL in `publications`.
7. Approval: Telegram message with the LinkedIn draft and **Approve**, **Edit on web**, **Regenerate**; the web Studio page (basic version today) shows the same.
8. Permission level check: L1 workspaces can never publish; L2 publishes only after Approve.
9. Tests: the pack JSON schema, the unsupported-claim block, the permission rules, token encryption round trip.

**Validate Day 5**

- [ ] Picking a topic creates a pack with all four drafts
- [ ] A deliberately invented claim is flagged and blocks approval
- [ ] LinkedIn connected for the Narasimha SN workspace
- [ ] One approved post appears on your LinkedIn with working links (screenshot saved for the case study)
- [ ] Dhruvika (fictional) stops at “ready to publish” with no real channel connected
- [ ] Tests pass, CI green

## Day 6 — Avatar studio (script to avatar video)

**Goal:** an approved script turns into a 9:16 avatar video of you (or the workspace’s stock avatar), stored in R2, with its cost recorded.

**Steps**

1. Migration `Day6Media`: `media_assets`, `cost_entries`; brand profile gets `avatar_id`, `voice_id`, `avatar_engine`.
2. Confirm the digital twin from Day 2 is ready; record its avatar id and voice id in the Narasimha SN brand profile.
3. `HeyGenClient` in Infrastructure: create video (`POST /v3/videos`, Avatar 6 engine, portrait 9:16, script text, voice id), get status, download URL. Use the turbo engine for drafts and the full engine for the final render.
4. Script preparation: split into sentences, add short pauses after the hook, spell out acronyms the voice mispronounces (a per-workspace pronunciation list: “LLM” → “L L M”, “n8n” → “n eight n”).
5. Worker job `RenderAvatarJob`: submits the render, polls with back-off (or receives HeyGen’s webhook when deployed), downloads the MP4, uploads it to R2 as `raw/{packId}/avatar.mp4`.
6. Record cost per render (seconds × rate from settings) into `cost_entries`; show it on the pack.
7. Failure handling: retry once on a provider error; after that, mark the asset failed and send a Telegram alert with the reason.
8. Studio page: “Render draft” button, status chip (queued, rendering, ready, failed), inline player.
9. Tests: the pronunciation rewrite, the polling back-off, the cost calculation (HeyGen client mocked).

**Validate Day 6**

- [ ] Draft render of your twin plays in the Studio page and sounds like you
- [ ] Dhruvika render uses the stock avatar and its voice
- [ ] File visible in R2 at its public URL
- [ ] Cost entry shown on the pack
- [ ] A forced failure produces a Telegram alert
- [ ] Tests pass, CI green

## Day 7 — Split-screen composer and captions

**Goal:** the raw avatar clip becomes a finished, technical-looking Short: 1080×1920, headline cards on top, avatar below, burned-in captions, branded intro and outro.

**Layout (1080×1920)**

| Zone | Height | Content |
| --- | --- | --- |
| Top bar | 120 px | Workspace logo + “AI news · {date}” |
| Visual panel | 840 px | Headline cards that change with each script beat (headline, key number, source name, optional code or diagram image) |
| Avatar | 840 px | Avatar video, cropped to fill |
| Captions | over the avatar’s lower third | Word-timed, 2 lines max, high contrast |
| End card | last 2 s | “Sources in description” + call to action |

**Steps**

1. Card renderer: .NET with ImageSharp draws each headline card as PNG from the script’s on-screen lines, using the brand’s colours and font (one font file committed under `assets/fonts`).
2. Beat timing: the script beats get start and end times from the avatar audio (word timestamps from HeyGen captions if available, else a Gemini transcription of the audio).
3. Captions: build an `.ass` subtitle file from the word timings (bold current word, brand colour highlight).
4. FFmpeg filter graph in the Worker: stack cards over avatar, overlay captions, add a 1.5 s intro sting and the end card, mix a royalty-free music bed at about -24 dB under the voice, loudness-normalise to -14 LUFS.
5. Output `final/{packId}/short.mp4` (H.264, AAC, 30 fps, -preset veryfast) + a thumbnail PNG (first card) to R2.
6. Worker Dockerfile installs FFmpeg; the job writes its FFmpeg command and duration to the activity log.
7. Kodu Labs variant: script and captions in Kannada or Hindi (Gemini translation + the voice’s language), cards stay in English with the translated hook.
8. Studio page: final player, “Re-compose” button (no new avatar render needed), download link.
9. Tests: caption file generation, beat-to-card mapping, FFmpeg command builder (snapshot test).

**Validate Day 7**

- [ ] Final Short is 1080×1920, 45–60 s, captions in sync, music under the voice
- [ ] Headline cards change on each beat and are readable on a phone
- [ ] Re-compose changes cards without a new HeyGen charge
- [ ] Kodu Labs Kannada or Hindi Short renders
- [ ] Tests pass, CI green

## Day 8 — Studio: review, edit and regenerate

**Goal:** one screen where the owner reviews the whole pack, edits any piece, regenerates only what is wrong, and approves per channel.

**Steps**

1. Studio layout: left = topic card and sources; centre = tabs LinkedIn, Script, YouTube, Instagram; right = video player, claims list, cost so far.
2. Inline editors with character counters (LinkedIn 3,000 limit, Instagram caption 2,200, YouTube title 100) and a live LinkedIn preview.
3. Versions: every edit or regenerate creates a new draft version; a history drawer shows diffs and lets the owner restore one.
4. Regenerate per piece with an instruction box (“shorter hook”, “more technical”, “add the 5.9% figure”); claims are re-checked after each regenerate.
5. Script change → “Re-render avatar” (costs credits, asks for confirmation showing the estimated cost) vs “Re-compose” (free).
6. Per-channel approval toggles: approve LinkedIn now, video later. Approval records who and when.
7. Telegram parity: the approval message links to the Studio page and supports Approve / Regenerate with a reply instruction.
8. Role rules: Viewer read-only, Editor can edit and request approval, Owner approves.
9. Tests: version history, approval per channel, role checks.

**Validate Day 8**

- [ ] Edit the LinkedIn draft, regenerate the hook, restore the first version
- [ ] Script edit offers re-render with a cost estimate; re-compose works without one
- [ ] Approve LinkedIn only; video stays pending
- [ ] Viewer cannot edit or approve (button hidden and API returns 403)
- [ ] Tests pass, CI green

## Day 9 — YouTube Shorts publishing

**Goal:** an approved Short uploads to @narasimha-automation with title, description, tags, AI disclosure and an optional scheduled publish time.

**Steps**

1. YouTube OAuth: connect button → Google consent (your channel’s Google account) → callback stores the refresh token encrypted; scopes `youtube.upload` and `youtube.readonly`.
2. `YouTubePublisher`: resumable upload (`videos.insert`) of the final MP4 from R2; snippet = title, description (with source links and chapters off), tags, category Science & Technology; status = privacy, `publishAt` when scheduled, and the altered/synthetic content disclosure set to true.
3. Shorts rules: vertical, up to 3 minutes (YouTube raised the limit from 60 s), `#Shorts` in the title or description.
4. Thumbnail upload is skipped (custom thumbnails are not available on your channel yet); log that and continue.
5. Unverified-app rule: uploads from an API project that has not passed Google’s audit may be locked private. Plan: upload as private, make it public in YouTube Studio (allowed on 23 Dec 2026); if locked, publish by hand and paste the link into the Studio; apply for the audit after Day 10; scheduling only after the audit. Show this clearly as a channel note in Settings.
6. Store video id and URL in `publications`; post the link back to Telegram (“Short uploaded: …”).
7. Quota guard: one upload costs a large share of the daily API quota, so limit to 3 uploads per day per workspace and show remaining quota.
8. Tests: metadata builder (title length, #Shorts, disclosure flag), the quota guard, token refresh (client mocked).

**Validate Day 9**

- [ ] One approved Short uploaded to @narasimha-automation (private or scheduled), with the AI disclosure visible in YouTube Studio
- [ ] Title, description links and tags correct
- [ ] Made public (in YouTube Studio, or by hand if YouTube locked it); the link saved in `publications`
- [ ] Telegram confirmation received
- [ ] Tests pass, CI green

## Day 10 — Instagram Reels, scheduler and deployment

**Goal:** Reels publish from the app, every channel can be scheduled from one calendar, and SignalDesk is live at signaldesk.narasimhasn.com.

### Part A — Instagram Reels and scheduler

1. Instagram connection: Meta gives new apps only "API setup with Unified login", so SignalDesk uses the system-user token (never expires) and IG user id from `.env`. Connect checks them against the account and stores an encrypted copy per workspace; Settings shows the 24-hour publishing limit (100 API posts).
2. `InstagramPublisher` (three calls): a container with `media_type=REELS`, the public R2 `video_url`, the caption, `share_to_feed`, the channel thumbnail as `cover_url` and `is_ai_generated=true` (Instagram's AI info label) → poll `status_code` every 5 s until `FINISHED` (10 min limit) → `media_publish`. Media id and permalink saved in `publications`; Telegram confirms. Publish now queues the Reel and the scheduler runs it.
3. Check `content_publishing_limit` before creating anything; a full allowance fails cleanly.
4. Scheduler: a `scheduled_posts` table, one open schedule per pack and channel. LinkedIn: "Approve and schedule"; YouTube: "Upload later" (upload time, not `publishAt`, until the API audit passes); Instagram: Publish now or Schedule. Runs inside the API every 30 s and checks the approval again at the time, so an edit stops a scheduled post; a post cut off by a restart is marked failed, never retried blind.
5. Calendar page: week view (Monday–Sunday, browser time) of scheduled, published, failed and cancelled posts per channel, with Cancel and a warning when an edit withdrew the approval. Reschedule = schedule again from the Studio. Drag-to-reschedule and best-time suggestions deferred to Day 12 (they need metrics).
6. Tests: fake Graph API (container polling, ERROR status, limit reached, AI label and cover sent), scheduling rules, scheduler runs only due and still-approved posts, calendar.

### Part B — Deploy

1. Neon project `signaldesk` (Postgres 17, AWS Singapore, direct connection). The laptop database is copied over once with pg_dump/pg_restore, so settings, packs, publications and the encrypted channel connections carry over and no channel needs reconnecting.
2. Render: one Docker web service for everything, rendering and composing included, plan 1c-2g (1 CPU, 2 GB, $25/month, no sleep), Singapore, health check `/health/ready`, auto-deploy off; the CI deploy job calls Render's deploy hook after all jobs pass. Production variables generated into a git-ignored `.local/render.env`, then into the password manager.
3. Base clips and music: the laptop pushes them to a secret R2 folder; the server fetches them on every start (its disk is wiped on restart).
4. Vercel: project from `web/`, `/api` rewrite to `api.signaldesk.narasimhasn.com`, security headers (CSP, HSTS and others) in `vercel.json`, custom domain `signaldesk.narasimhasn.com` (Cloudflare CNAME, DNS only).
5. Production redirect URLs for LinkedIn and Google; Telegram `setWebhook` to the live API; the laptop switched to development only (no Telegram polling, no scheduler).
6. Morning shift: the cloud n8n (narasimha.newgenagents.cloud) calls `/api/shifts/start` at 06:30 IST with the error workflow on Telegram; a timer inside the API is the backup at 06:45 and runs only if no shift has run that day. No keep-awake ping needed on a paid instance.

**Validate Day 10**

- [x] One approved Reel published to your Instagram with caption and AI label (done 23 Dec 2026, CI #28)
- [ ] A LinkedIn post and a Reel scheduled 10 minutes ahead both go out on time
- [ ] Live site opens at signaldesk.narasimhasn.com; demo viewer login works
- [ ] Production shift runs and Telegram cards arrive from the live app
- [ ] securityheaders.com A or better; CI deploy job green

## Day 11 — The employee layer (Echo)

**Goal:** Echo looks and reports like a team member: a profile, a daily stand-up, a timesheet with costs, KPIs and a weekly report email.

**Steps**

1. Echo profile page: photo (avatar still), role “AI Content Employee”, job description, shift time, channels, permission level (L1/L2/L3 switch, Owner only), “reports to” the workspace owner.
2. Shift log: a timeline of today’s actions from `activity_log` — collected 52 items, built 6 topics, sent cards, wrote pack, rendered video, published 2.
3. Daily stand-up at 18:00 IST (Telegram + Today page): “Yesterday / Today / Waiting on you” generated from the log, e.g. “Shortlisted 6, drafted 3, published 2, 1 waiting for approval”.
4. Timesheet: per task, start, end, duration and AI cost (Gemini tokens, HeyGen seconds); weekly totals; cost per published post.
5. KPI cards: posts published per channel, average views per Short, engagement rate, follower change (from Day 12 metrics), approval turnaround time.
6. Weekly report email (Mondays 09:00 IST, Brevo, from hello@narasimhasn.com): top post, totals, costs, next week’s suggested themes.
7. Kill switch: Owner can pause Echo per workspace (all schedules held, Telegram notified).
8. L3 auto-post rules: only LinkedIn, only when every claim is verified and the topic is on the allowlist; everything else falls back to L2.
9. Tests: stand-up generation from a fixed log, timesheet totals, kill switch stops due publications, L3 fallback.

**Validate Day 11**

- [ ] Echo profile shows role, shift and permission level
- [ ] Stand-up arrives on Telegram at 18:00 with correct counts
- [ ] Timesheet totals match the cost entries
- [ ] Weekly report email arrives (test send) and reads well on a phone
- [ ] Pause stops a scheduled post; resume releases it
- [ ] Tests pass, CI green

## Day 12 — Metrics loop, hardening and launch pack

**Goal:** results flow back into topic scoring, the app is safe to leave running, and the portfolio material is ready.

### Part A — Metrics loop

1. Metrics job 48 hours after each publication (and daily for 7 days): YouTube Data API statistics (views, likes, comments); Instagram media insights (plays, reach, likes, comments, shares, saves).
2. LinkedIn: personal-post analytics through the API may need extra product approval; until then a “Log metrics” form on the publication (impressions, reactions, comments) — note this honestly in the case study.
3. Learning: a weekly job compares topic features (source, category, technical depth, hook style) with results and nudges the workspace’s scoring weights within set bounds; changes are logged and shown on the Metrics page.
4. Metrics page: per-channel trend chart, top 5 posts, cost per 1,000 views.

### Part B — Hardening

1. Guardrails: source allowlist per workspace, banned topics, no medical, legal or financial advice in scripts, no real-person impersonation except the account owner’s own twin.
2. Audit: every external call and publication in `activity_log` with request id; admin page to filter it.
3. Secrets: rotate any key used during development; production values only in Render, Vercel and the password manager.
4. Rate limits and retries with jitter on all providers; a circuit breaker per provider.
5. Backups: Neon branch snapshot before each migration; R2 lifecycle rule to delete raw avatar files after 30 days (finals kept).
6. Load and failure drill: provider down, token expired, render failed — each shows a clear status and a Telegram alert.

### Part C — Launch pack

1. README: what it is, architecture diagram, screenshots, live demo link, demo login, tech stack, how to run.
2. Case study `docs/case-studies/07-signaldesk.md`: problem, solution, real numbers from your own workspace.
3. Walkthrough video (same build\_video approach as GrowthDesk) uploaded to @narasimha-automation and added to the Portfolio Projects and AI Integration playlists.
4. Portfolio card on narasimhasn.com, LinkedIn Featured, Upwork portfolio item, Fiverr gig (“AI content employee: daily AI news to LinkedIn + avatar Shorts”).
5. Two proposal templates: “AI content automation” and “AI avatar video pipeline”.

**Validate Day 12**

- [ ] Metrics appear for at least one Short and one Reel
- [ ] Scoring weight change logged after a manual weekly run
- [ ] Failure drill passes for all three cases
- [ ] README, case study and walkthrough video published
- [ ] Portfolio and profiles updated; CI green

## Risks and open decisions

| Risk | Effect | Fallback |
| --- | --- | --- |
| YouTube API project not audited | Uploads may be locked to private | Upload private or scheduled, publish by hand; apply for the audit after launch |
| Digital twin processing is slow or rejected | Day 6 slips | Start it on Day 2; use a photo avatar or stock avatar until it is ready |
| HeyGen credits | Every render costs money | Turbo engine for drafts, full render only after approval, re-compose without re-render |
| LinkedIn analytics API needs extra approval | No automatic LinkedIn metrics | Manual “Log metrics” form |
| Instagram needs a professional account linked to a Page, and a public video URL | Reels fail to publish | Set up on Day 2; R2 public media domain |
| AI news facts are wrong or stale | Credibility damage | Claim-to-source check blocks approval; human approval always required at L2 |
| Render free tier sleeps and has limited CPU for FFmpeg | Slow renders | Keep-awake ping; render at 720p draft, final 1080p; move the Worker to a paid instance if needed |
| Token expiry (LinkedIn about 60 days, Meta long-lived tokens) | Silent publish failures | Expiry warnings 7 days ahead + Telegram alert on failure |

### Open decisions

- [x] Company name: Dhruvika AI Advisory, confirmed 17 Dec 2026
- [x] Founder: Narasimha Murthy SN, confirmed 17 Dec 2026
- [x] Instagram: a new professional account for the Narasimha SN workspace (e.g. @narasimha.automation), separate from YesterOops
- [ ] HeyGen: Creator plan (monthly) for the digital twin and voice clone, plus a small pay-as-you-go API wallet; confirm rates on Day 2
- [x] Start date: in parallel with GrowthDesk, decided 17 Dec 2026
- [ ] Production orchestration: n8n on Render vs the Worker’s own scheduler
