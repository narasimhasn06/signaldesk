# SignalDesk — Day 10 guide: Instagram Reels, scheduler and deployment (Gate 3)

_Written 24 Dec 2026 · Phase 3 (publish and deploy) · Plan reference: [Day 10 in the build plan](../plan/12-day-build-plan.md#day-10--instagram-reels-scheduler-and-deployment)_

**Goal:** an approved Short goes to @narasimha.automation as a Reel with its caption, cover and Instagram's AI info label; any channel can be scheduled and the posts show on one calendar; then SignalDesk goes live at `signaldesk.narasimhasn.com`.

Day 10 has two parts:

- **Part A (this guide, ≈40 min):** Instagram Reels, the scheduler and the calendar. You can test all of it on the laptop: Meta fetches the video from R2, which is already public.
- **Part B (deploy, ≈90 min, separate sitting):** Neon, Render, Vercel, production redirect URLs, the Telegram webhook and the keep-awake ping. You'll be in those dashboards, and Claude writes the step-by-step once Part A passes.

**Who does what**

- **Claude:** wrote the code, tests, migration and script. The C# was compiled and all 201 tests ran before handover (Postgres and the .NET 10 SDK in Claude's workspace), and the web app type-checks, lints and builds.
- **You:** the run, connecting Instagram, the first Reel, commit and push.

---

## What's new

| Where | What it does |
| --- | --- |
| **Settings → Channels** | An **Instagram** row. **Connect Instagram** has no sign-in page: it checks the system-user token from `.env` against the account (`INSTAGRAM_ACCESS_TOKEN`, `INSTAGRAM_USER_ID`), then stores an encrypted copy with the @username. Shows "N of 100 API posts used in the last 24 hours". Disconnect forgets SignalDesk's copy; to revoke the token itself, use Meta Business settings |
| **Studio → top card → Instagram row** | Appears once the Short is approved. **Publish now** queues the Reel, and the scheduler publishes it within a minute. **Schedule…** picks a time instead. Tick **Also show in the profile grid** if you want the Reel in the grid as well as the Reels tab (`share_to_feed`). After publishing: **Open the Reel ↗**, the cover used and the AI info label |
| **What's sent** | The MP4 from R2 (`video_url`) and the caption from the Instagram tab (≤ 2,200 characters, ≤ 30 hashtags, ≤ 20 @mentions). The cover is the YouTube thumbnail in the channel's format (`cover_url`). `is_ai_generated=true` adds Instagram's **AI info** label (Meta added this flag on 22 Jun 2026). SignalDesk checks the 24-hour publishing limit before it creates anything |
| **How it publishes** | Meta needs three calls: create a REELS container, wait until its `status_code` is FINISHED (read every 5 s, for up to 10 min), then `media_publish`. The permalink is saved in `publications`. If Meta reports ERROR, the row shows Meta's reason and **Try again** |
| **Studio → LinkedIn** | **Approve and schedule…** sits next to Approve and publish. The post is approved for that time and waits at "Ready to publish · Scheduled: posts on LinkedIn at …" |
| **Studio → YouTube row** | **Upload later…** uploads at a set time, with the privacy you chose. Until the audit passes this is the upload time, not YouTube's own `publishAt` |
| **Scheduler** | Runs inside the API every 30 seconds; Publish now wakes it at once. When a post's time comes it runs that channel's own publish, which checks everything again. If you edited the post or the Short after scheduling (which withdraws the approval), it doesn't go out: Telegram says "Scheduled … post stopped", and the calendar flags it ahead of time. If a restart cuts off a post mid-publish, it's marked failed, never sent twice |
| **Calendar** (sidebar) | Week view, Monday to Sunday, in your browser's time. Shows each channel's scheduled, published, failed and cancelled posts, linked to the pack. **Cancel** on waiting posts. To move one, schedule it again from the Studio; it replaces the old time |
| **Telegram** | "📸 Reel published on Instagram" with the link, "⚠️ Instagram publish failed" with Meta's reason, and "⏰ Scheduled … post stopped/failed" |
| **Privacy page** | Now says what SignalDesk does with the Instagram account |

Not in this cut (from the plan): drag-to-reschedule on the calendar and best-time suggestions. Rescheduling from the Studio covers the first; best times need Day 12's metrics.

---

## Sitting 1 — Part A

### Step 1 — Copy the files and run the Day 10 script (You, ≈12 min)

Claude copies the Day 10 files into `D:\ws\Projects\Portfolio-Build\signaldesk`. Then run, from that folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\day10-run.ps1
```

It builds, starts the stack (the API applies the `Day10Schedule` migration on start), runs the tests, builds the web app, then makes **read-only** checks. It checks the `.env` token straight against Meta (account and publishing limit), checks whether Instagram is connected, reports where the newest pack's Reel stands, and counts this week's calendar. Nothing is published.

**Expected:** every line green. Step 6 reads like `OK  not connected; this pack: NotReady; week: 0 scheduled, 2 published`, and the Meta line above it says `token OK: @narasimha.automation, … posts, 0 of 100 API posts in 24 h`.

### Step 2 — Connect Instagram (≈2 min)

1. `cd web; npm run dev`, then open http://localhost:5176/settings.
2. **Channels → Instagram → Connect Instagram.**
3. **Expected:** "Connected as @narasimha.automation" and "0 of 100 API posts used in the last 24 hours".

### Step 3 — Publish the first Reel (≈8 min)

Use the Claude Sonnet 5.6 pack. Its Short is approved and already on YouTube, so the cover thumbnail exists.

1. Studio → that pack → **Instagram** row ("Ready to publish as a Reel").
2. Check the **Instagram** tab of the drafts first: that caption goes out as it is.
3. Decide on **Also show in the profile grid** (on by default), then **Publish now**. Reels are public, so the button asks first.
4. The row shows Queued, then Publishing…, then **On Instagram** within about a minute. The page refreshes by itself.
5. **Open the Reel ↗** and check on your phone: the caption, the cover (your face and the headline), and **AI info** under @narasimha.automation.
6. Telegram: "📸 Reel published on Instagram".

### Step 4 — Calendar and a dry run of scheduling (≈5 min)

1. Open **Calendar**: today shows the LinkedIn post, the YouTube Short and the Reel as **Published**.
2. On any pack whose LinkedIn post is still waiting, click **Approve and schedule…**, pick a time a day ahead, and confirm. The calendar shows it as Scheduled.
3. **Cancel** it, either from the calendar or from the Studio. The pack goes back to "Waiting for approval", and nothing was posted.

The real timed test ("a LinkedIn post and a Reel scheduled 10 minutes ahead both go out on time") runs on the **live** app in Part B. That way it proves the deployed scheduler, not the laptop.

### Step 5 — Commit and push

```powershell
git status          # no .env, nothing under .local
git add -A
git commit -m "Day 10A: Instagram Reels (Graph API, AI label, cover), scheduler and calendar"
git push
```

Then send the CI screenshot and say **"Day 10 Part A done"**.

---

## API

| Method | Path | Who | What |
| --- | --- | --- | --- |
| POST | `/api/workspaces/{ws}/channels/instagram/connect` | Owner | Checks the `.env` token, stores it encrypted (409 if fictional, L1 or not set) |
| DELETE | `/api/workspaces/{ws}/channels/instagram` | Owner | Forgets the stored token |
| GET | `/api/workspaces/{ws}/channels/instagram/limit` | Any member | `{ used, total, remaining }` from Meta |
| POST | `/api/workspaces/{ws}/packs/{id}/instagram` | Owner | Publish now (queues; `{ shareToFeed }`) |
| POST | `/api/workspaces/{ws}/packs/{id}/schedule` | Owner | `{ channel: linkedin\|youtube\|instagram, at, privacy?, shareToFeed? }`; again moves it |
| DELETE | `/api/workspaces/{ws}/packs/{id}/schedule/{scheduleId}` | Owner | Cancel (LinkedIn: the approval goes back too) |
| GET | `/api/workspaces/{ws}/calendar?week=…&offset=…` or `?from=…&to=…` | Any member | The week's items |

The pack now carries `instagram` (state, reason, link, cover, last error) and `schedules` (waiting posts with any warning). The new table is `scheduled_posts`.

---

## Validate Day 10

- [ ] One approved Reel published to @narasimha.automation with caption, cover and AI info label (Part A)
- [ ] A LinkedIn post and a Reel scheduled 10 minutes ahead both go out on time (Part B, on the live app)
- [ ] Live site opens at signaldesk.narasimhasn.com; demo viewer login works (Part B)
- [ ] Production shift runs and Telegram cards arrive from the live app (Part B)
- [ ] securityheaders.com A or better; CI deploy job green (Part B)

---

## Troubleshooting

| What you see | What to do |
| --- | --- |
| Connect says "Instagram refused the access token (… code 190)" | The system-user token was revoked or regenerated. In Meta Business settings → System users → Generate token (same app, instagram_basic + instagram_content_publish), put it in `.env`, restart the API (`docker compose up -d`), Connect again |
| "Meta could not process the Reel (ERROR: … 2207026)" | Meta couldn't read the video. Open the MP4 link from the video card in a private window: if it doesn't play, R2's public domain is the problem. Otherwise press **Try again** |
| Stays on "Queued" | The scheduler is off: check `SCHEDULER_ENABLED` in `.env` and `docker logs signaldesk-api-1 --tail 40` for "Scheduler" |
| "Instagram's limit of 100 API posts in 24 hours is reached" | Wait; the Settings line shows the count |
| A scheduled post didn't go out | Calendar → its note says why (usually "the post was edited after scheduling"). Approve and schedule it again |
